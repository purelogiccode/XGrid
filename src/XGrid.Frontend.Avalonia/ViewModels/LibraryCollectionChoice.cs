namespace XGrid.Frontend.Avalonia.ViewModels;

/// <summary>One entry in the library's collection filter box.</summary>
/// <remarks>Creates a collection filter choice.</remarks>
/// <param name="id">Collection id, or a sentinel for all/uncategorized.</param>
/// <param name="name">Display name.</param>
public sealed class LibraryCollectionChoice(string id, string name)
{
    /// <summary>Gets the collection id or sentinel.</summary>
    public string Id { get; } = id;

    /// <summary>Gets the display name.</summary>
    public string Name { get; } = name;
}
