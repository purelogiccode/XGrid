using System;
using System.IO;
using System.Text.Json;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>Pins the versioned library state, migration and collection rules.</summary>
public sealed class LibraryStateStoreTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "xgrid-library-state-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Load_WhenTheFileIsMissing_ReturnsAnEmptyCurrentState()
    {
        var store = new LibraryStateStore(_directory);

        Assert.False(store.ExistedAtLoad);
        Assert.Empty(store.State.Collections);
        Assert.Empty(store.State.Games);
        Assert.Equal(LibraryState.CurrentSchemaVersion, store.State.SchemaVersion);
    }

    [Fact]
    public void Save_AndReload_PreservesGamesCollectionsAndView()
    {
        var store = new LibraryStateStore(_directory);
        LibraryState state = store.State;
        GameSet? collection = state.CreateCollection("Couch co-op");
        Assert.NotNull(collection);
        LibraryGameState game = state.EnsureGame("title:4D530002", DateTime.UtcNow);
        game.CustomTitle = "Halo";
        game.Notes = "Bring a second pad.";
        game.Hidden = true;
        game.Completed = true;
        game.Broken = false;
        game.CustomCoverPath = Path.Combine(_directory, "covers", "4D530002.png");
        Assert.True(state.AddToCollection(collection.Id, "title:4D530002"));
        state.View.ShowHidden = true;
        state.View.CollectionId = collection.Id;
        store.Save();

        var reloaded = new LibraryStateStore(_directory);

        Assert.True(reloaded.ExistedAtLoad);
        Assert.Equal("Couch co-op", reloaded.State.Collections[0].Name);
        LibraryGameState loaded = reloaded.State.FindGame("title:4D530002")!;
        Assert.Equal("Halo", loaded.CustomTitle);
        Assert.Equal("Bring a second pad.", loaded.Notes);
        Assert.True(loaded.Hidden);
        Assert.True(loaded.Completed);
        Assert.True(reloaded.State.Collections[0].Contains("title:4D530002"));
        Assert.True(reloaded.State.View.ShowHidden);
        Assert.Equal(collection.Id, reloaded.State.View.CollectionId);
    }

    [Fact]
    public void Load_MigratesAnUnversionedFileAndRepairsNamesAndKeys()
    {
        _ = Directory.CreateDirectory(_directory);
        File.WriteAllText(
            Path.Combine(_directory, "library-state.json"),
            """
            {
              "collections": [
                { "id": "", "name": "  Co-op  ", "order": 9, "games": ["title:ABCDEF01", "TITLE:abcdef01"] }
              ],
              "games": {
                "title:ABCDEF01": { "customTitle": "  Shared  ", "notes": null }
              }
            }
            """);

        var store = new LibraryStateStore(_directory);

        Assert.Equal(LibraryState.CurrentSchemaVersion, store.State.SchemaVersion);
        Assert.Single(store.State.Collections);
        GameSet collection = store.State.Collections[0];
        Assert.Equal("Co-op", collection.Name);
        Assert.False(string.IsNullOrWhiteSpace(collection.Id));
        Assert.Single(collection.Games);
        Assert.Equal("Shared", store.State.FindGame("title:abcdef01")!.CustomTitle);
    }

    [Fact]
    public void Load_WithCorruptJson_BacksUpAndUsesAnEmptyState()
    {
        _ = Directory.CreateDirectory(_directory);
        string path = Path.Combine(_directory, "library-state.json");
        File.WriteAllText(path, "{ not valid json");

        var store = new LibraryStateStore(_directory);

        Assert.True(File.Exists(path + ".bak"));
        Assert.Contains("not valid JSON", store.LastLoadProblem, StringComparison.Ordinal);
        Assert.Empty(store.State.Games);
    }

    [Fact]
    public void Load_WithANewerSchema_BacksUpAndDoesNotGuess()
    {
        _ = Directory.CreateDirectory(_directory);
        string path = Path.Combine(_directory, "library-state.json");
        File.WriteAllText(path, """{"SchemaVersion":99,"Games":{"title:ABCDEF01":{"CustomTitle":"New"}}}""");

        var store = new LibraryStateStore(_directory);

        Assert.True(File.Exists(path + ".newer"));
        Assert.Contains("newer schema", store.LastLoadProblem, StringComparison.Ordinal);
        Assert.Empty(store.State.Games);
    }

    [Fact]
    public void Load_KeepsStateForGamesThatAreNoLongerInTheFolder()
    {
        var store = new LibraryStateStore(_directory);
        store.State.EnsureGame("title:DEADBEEF", DateTime.UtcNow).CustomTitle = "Missing game";
        store.Save();

        var reloaded = new LibraryStateStore(_directory);

        Assert.NotNull(reloaded.State.FindGame("title:DEADBEEF"));
        Assert.Equal("Missing game", reloaded.State.FindGame("title:DEADBEEF")!.CustomTitle);
    }

    [Fact]
    public void Collections_RejectDuplicateNamesAndKeepOrderAndMembership()
    {
        var state = new LibraryState();
        GameSet? first = state.CreateCollection("RPG");
        GameSet? second = state.CreateCollection("Arcade");
        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Null(state.CreateCollection(" rpg "));

        Assert.True(state.AddToCollection(first.Id, "title:AAAA0001"));
        Assert.False(state.AddToCollection(first.Id, "TITLE:aaaa0001"));
        Assert.True(state.AddToCollection(second.Id, "title:AAAA0001"));
        Assert.Equal(2, state.CollectionsFor("title:AAAA0001").Count);

        Assert.True(state.MoveCollection(second.Id, -1));
        Assert.Equal("Arcade", state.Collections[0].Name);
        Assert.True(state.RenameCollection(first.Id, "Role-playing"));
        Assert.Equal("Role-playing", state.FindCollection(first.Id)!.Name);
        Assert.True(state.DeleteCollection(second.Id));
        Assert.Single(state.Collections);
        Assert.False(state.DeleteCollection(second.Id));
    }

    [Fact]
    public void MigrateGameKey_MovesCurationAndCollectionMembership()
    {
        var state = new LibraryState();
        GameSet? collection = state.CreateCollection("Keep");
        Assert.NotNull(collection);
        state.EnsureGame("C:\\Games\\halo.iso", DateTime.UtcNow).Notes = "old key";
        Assert.True(state.AddToCollection(collection.Id, "C:\\Games\\halo.iso"));

        state.MigrateGameKey("C:\\Games\\halo.iso", "title:4D530002");

        Assert.Null(state.FindGame("C:\\Games\\halo.iso"));
        Assert.Equal("old key", state.FindGame("title:4D530002")!.Notes);
        Assert.True(collection.Contains("title:4D530002"));
        Assert.False(collection.Contains("C:\\Games\\halo.iso"));
    }

    [Fact]
    public void MigrateGameKey_MergesWhenTheTargetAlreadyExists()
    {
        var state = new LibraryState();
        GameSet? collection = state.CreateCollection("Keep");
        Assert.NotNull(collection);
        LibraryGameState source = state.EnsureGame("C:\\Games\\halo.iso", DateTime.UtcNow);
        source.Notes = "from the path key";
        source.Hidden = true;
        source.CustomTitle = "Halo (path)";
        LibraryGameState target = state.EnsureGame("title:4D530002", DateTime.UtcNow);
        target.Completed = true;
        Assert.True(state.AddToCollection(collection.Id, "C:\\Games\\halo.iso"));

        state.MigrateGameKey("C:\\Games\\halo.iso", "title:4D530002");

        Assert.Null(state.FindGame("C:\\Games\\halo.iso"));
        LibraryGameState merged = state.FindGame("title:4D530002")!;
        Assert.Equal("from the path key", merged.Notes);
        Assert.Equal("Halo (path)", merged.CustomTitle);
        Assert.True(merged.Hidden);
        Assert.True(merged.Completed);
        Assert.True(collection.Contains("title:4D530002"));
        Assert.False(collection.Contains("C:\\Games\\halo.iso"));
    }

    [Fact]
    public void Load_WhenTheFileCannotBeRead_IsReadOnlyAndDoesNotOverwriteIt()
    {
        _ = Directory.CreateDirectory(_directory);
        string path = Path.Combine(_directory, "library-state.json");
        File.WriteAllText(
            path,
            """{"SchemaVersion":1,"Games":{"title:4D530002":{"Notes":"keep me"}}}""");

        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var store = new LibraryStateStore(_directory);

            Assert.True(store.IsReadOnly);
            Assert.Empty(store.State.Games);
            store.State.EnsureGame("title:NEW", DateTime.UtcNow).Notes = "must not persist";
            store.Save();
            Assert.False(string.IsNullOrWhiteSpace(store.LastSaveProblem));
        }

        var reloaded = new LibraryStateStore(_directory);
        Assert.False(reloaded.IsReadOnly);
        Assert.Equal("keep me", reloaded.State.FindGame("title:4D530002")!.Notes);
        Assert.Null(reloaded.State.FindGame("title:NEW"));
    }

    [Fact]
    public void Save_RepairsAnOutOfRangeSchemaVersion()
    {
        var store = new LibraryStateStore(_directory);
        store.State.SchemaVersion = 0;
        store.State.Collections.Add(new GameSet { Id = "", Name = "  ", Games = [""] });
        store.Save();

        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(store.FilePath));
        Assert.Equal(
            LibraryState.CurrentSchemaVersion,
            document.RootElement.GetProperty("SchemaVersion").GetInt32());
        Assert.Equal(0, document.RootElement.GetProperty("Collections").GetArrayLength());
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp folder must not fail a test run.
        }
    }
}
