using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using ProjectsManager.ViewModels;

namespace ProjectsManager.Views;

public partial class SettingsView : UserControl
{
    public SettingsView() => InitializeComponent();

    private SettingsViewModel? Vm => DataContext as SettingsViewModel;

    private async Task<string?> PickFolderAsync(string title)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top == null) return null;
        var result = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
        return result.Count > 0 ? result[0].TryGetLocalPath() : null;
    }

    private async void AddRoot_Click(object? sender, RoutedEventArgs e)
    {
        if (await PickFolderAsync("Add a root folder to scan") is { } path) Vm?.AddRoot(path);
    }

    private async void AddProject_Click(object? sender, RoutedEventArgs e)
    {
        if (await PickFolderAsync("Add a project folder") is { } path) Vm?.AddManualProject(path);
    }

    private async void BrowseNotes_Click(object? sender, RoutedEventArgs e)
    {
        if (await PickFolderAsync("Choose the notes folder") is { } path && Vm != null) Vm.NotesRoot = path;
    }

    private async void BrowseArchive_Click(object? sender, RoutedEventArgs e)
    {
        if (await PickFolderAsync("Choose the archive folder") is { } path && Vm != null) Vm.ArchiveFolder = path;
    }
}
