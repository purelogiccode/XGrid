using System;
using XGrid.Frontend.Avalonia.Services.Covers;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>Pins catalog validation boundaries, matching and URI resolution.</summary>
public sealed class CoverCatalogEdgeTests
{
    private static readonly string Id = new('a', 64);

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void LoadJson_RejectsAnEmptyDocument(string json)
    {
        CoverCatalogLoadResult result = CoverCatalogIndex.LoadJson(json);

        Assert.Null(result.Index);
        Assert.Contains("empty", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void LoadJson_RejectsANullDocument()
    {
        CoverCatalogLoadResult result = CoverCatalogIndex.LoadJson("null");

        Assert.Null(result.Index);
        Assert.Contains("empty", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void LoadJson_RejectsMissingCovers()
    {
        CoverCatalogLoadResult result = CoverCatalogIndex.LoadJson("""{"schemaVersion":1}""");

        Assert.Null(result.Index);
        Assert.Contains("no covers", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void LoadJson_RejectsANullCoverEntry()
    {
        CoverCatalogLoadResult result = CoverCatalogIndex.LoadJson(
            """{"schemaVersion":1,"covers":[null]}""");

        Assert.Null(result.Index);
        Assert.Contains("without an id", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void LoadJson_RejectsABlankId()
    {
        CoverCatalogLoadResult result = CoverCatalogIndex.LoadJson(Catalog(
            """{ "id": "   ", "file": "a.webp", "name": "A" }"""));

        Assert.Null(result.Index);
        Assert.Contains("without an id", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz")]
    public void LoadJson_RejectsANonHashId(string id)
    {
        CoverCatalogLoadResult result = CoverCatalogIndex.LoadJson(Catalog(
            $$"""{ "id": "{{id}}", "file": "{{id}}.webp", "name": "A" }"""));

        Assert.Null(result.Index);
        Assert.Contains("SHA-256", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void LoadJson_AcceptsCommentsAndTrailingCommas()
    {
        CoverCatalogLoadResult result = CoverCatalogIndex.LoadJson(
            $$"""
              {
                // The catalog is edited by hand during a pack update.
                "schemaVersion": 1,
                "covers": [
                  { "id": "{{Id}}", "file": "{{Id}}.webp", "name": "A" },
                ],
              }
              """);

        Assert.NotNull(result.Index);
        Assert.Null(result.Error);
    }

    [Fact]
    public void FindByGameId_IsCaseInsensitiveAndRejectsBlankInput()
    {
        CoverCatalogLoadResult result = CoverCatalogIndex.LoadJson(Catalog(
            $$"""{ "id": "{{Id}}", "file": "{{Id}}.webp", "name": "A", "gameIds": ["4D530002"] }"""));

        Assert.NotNull(result.Index);
        Assert.Equal(Id, result.Index.FindByGameId("4d530002")?.Id);
        Assert.Null(result.Index.FindByGameId(" "));
    }

    [Fact]
    public void FindByTitle_MatchesAnAlias()
    {
        CoverCatalogLoadResult result = CoverCatalogIndex.LoadJson(Catalog(
            $$"""{ "id": "{{Id}}", "file": "{{Id}}.webp", "name": "A", "aliases": ["A (USA)"] }"""));

        CoverCatalogMatch? match = result.Index!.FindByTitle(
            "A (USA)",
            null,
            0.85,
            fuzzy: true,
            regions: null,
            year: null);

        Assert.NotNull(match);
        Assert.Equal(1.0, match.Score);
    }

    [Fact]
    public void FindByTitle_WithoutFuzzyDoesNotAcceptATypo()
    {
        CoverCatalogLoadResult result = CoverCatalogIndex.LoadJson(Catalog(
            $$"""{ "id": "{{Id}}", "file": "{{Id}}.webp", "name": "Panzer Dragoon Orta" }"""));

        Assert.Null(result.Index!.FindByTitle(
            "Panzer Dragoon Ort",
            null,
            0.70,
            fuzzy: false,
            regions: null,
            year: null));
    }

    [Fact]
    public void FindByTitle_FuzzyMatchingFindsATypo()
    {
        CoverCatalogLoadResult result = CoverCatalogIndex.LoadJson(Catalog(
            $$"""{ "id": "{{Id}}", "file": "{{Id}}.webp", "name": "Panzer Dragoon Orta" }"""));

        CoverCatalogMatch? match = result.Index!.FindByTitle(
            "Panzer Dragoon Ort",
            null,
            0.70,
            fuzzy: true,
            regions: null,
            year: null);

        Assert.NotNull(match);
        Assert.Equal(Id, match.Entry.Id);
    }

    [Fact]
    public void ResolveRelativeUri_AcceptsAnAbsoluteImageUrl()
    {
        Uri uri = CoverCatalogIndex.ResolveRelativeUri(
            new Uri("https://example.test/v1/catalog.json"),
            "https://cdn.example.test/a.webp");

        Assert.Equal("https://cdn.example.test/a.webp", uri.AbsoluteUri);
    }

    [Fact]
    public void ResolveImageUri_UsesImagesBase()
    {
        var catalog = new CoverCatalog { ImagesBase = "packs/v1/images/" };
        var entry = new CoverCatalogEntry { Id = Id, File = Id + ".webp" };

        Uri uri = CoverCatalogIndex.ResolveImageUri(
            new Uri("https://example.test/catalog.json"),
            catalog,
            entry);

        Assert.Equal("https://example.test/packs/v1/images/" + Id + ".webp", uri.AbsoluteUri);
    }

    private static string Catalog(string entry)
    {
        return $$"""
                 {
                   "schemaVersion": 1,
                   "covers": [{{entry}}]
                 }
                 """;
    }
}
