using CommunityToolkit.Mvvm.Input;

namespace XGrid.Frontend.Avalonia.ViewModels;

/// <summary>Game view: the live console picture and its transport header.</summary>
public sealed partial class GameViewModel : PageViewModel
{
    /// <summary>Creates the game view.</summary>
    public GameViewModel(MainWindowViewModel shell)
        : base(shell)
    {
    }

    /// <summary>Public command: returns to the game library.</summary>
    [RelayCommand]
    private void ShowLibrary()
    {
        Shell.NavigateTo(PageKind.Library);
    }
}
