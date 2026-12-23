using System;
using System.IO;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Serilog;
using XGrid.Frontend.Avalonia.Services;
using XGrid.Frontend.Avalonia.ViewModels;

namespace XGrid.Frontend.Avalonia.Views;

/// <summary>Offers a verified download or the release page for a newer build.</summary>
public partial class UpdatePromptWindow : Window
{
    /// <summary>Creates the window. Required by the XAML loader.</summary>
    public UpdatePromptWindow()
    {
        InitializeComponent();
    }

    /// <summary>Creates the window with the release text and download state.</summary>
    /// <param name="viewModel">The update description.</param>
    public UpdatePromptWindow(UpdatePromptViewModel viewModel)
        : this()
    {
        DataContext = viewModel;
    }

    private void OnOpen(object? sender, RoutedEventArgs e)
    {
        Close(true);
    }

    private void OnLater(object? sender, RoutedEventArgs e)
    {
        Close(false);
    }

    private void OnInstallNow(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not UpdatePromptViewModel viewModel)
        {
            return;
        }

        viewModel.InstallNowCommand.Execute(null);
        if (viewModel.InstallStarted)
        {
            Close(false);
        }
    }

    private void OnSkip(object? sender, RoutedEventArgs e)
    {
        if (DataContext is UpdatePromptViewModel viewModel)
        {
            viewModel.SkipVersionCommand.Execute(null);
        }

        Close(false);
    }

    private void OnOpenDownload(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not UpdatePromptViewModel { DownloadedPath: { Length: > 0 } path } viewModel)
        {
            return;
        }

        try
        {
            if (viewModel.DownloadIsArchive)
            {
                FolderLauncher.Open(Path.GetDirectoryName(path) ?? path);
            }
            else
            {
                FolderLauncher.OpenFile(path);
            }
        }
        catch (Exception exception)
        {
            // Opening the verified file is a convenience; the file stays on
            // disk and the download folder can be opened by hand.
            Log.Warning(exception, "The verified update could not be opened");
        }

        Close(false);
    }
}
