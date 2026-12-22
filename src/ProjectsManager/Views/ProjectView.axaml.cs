using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ProjectsManager.ViewModels;

namespace ProjectsManager.Views;

public partial class ProjectView : UserControl
{
    private ProjectPageViewModel? _vm;

    public ProjectView()
    {
        InitializeComponent();
        Editor.Ready += (_, _) => _vm?.RequestCurrentNote();
        Editor.Dirty += (_, _) => _vm?.OnEditorDirty();
        Editor.MarkdownChanged += (_, md) => _vm?.OnEditorChanged(md);
        Editor.SaveRequested += (_, md) => _vm?.OnEditorSaveRequested(md);
        Editor.SaveImage = (name, data) => _vm?.SaveImage(name, data) ?? "";

        ReleaseEditor.Ready += (_, _) => _vm?.Release.RequestCurrentDoc();
        ReleaseEditor.Dirty += (_, _) => _vm?.Release.OnEditorDirty();
        ReleaseEditor.MarkdownChanged += (_, md) => _vm?.Release.OnEditorChanged(md);
        ReleaseEditor.SaveRequested += (_, md) => _vm?.Release.OnEditorSaveRequested(md);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm != null)
        {
            _vm.LoadNoteRequested -= OnLoadNote;
            _vm.Release.LoadDocRequested -= OnLoadReleaseDoc;
            _vm.Scripts.OutputAppended -= OnOutputAppended;
            _vm.Scripts.CopyRequested -= OnCopyRequested;
            _vm.Archive.PropertyChanged -= OnArchiveChanged;
        }
        _vm = DataContext as ProjectPageViewModel;
        if (_vm != null)
        {
            _vm.LoadNoteRequested += OnLoadNote;
            _vm.Release.LoadDocRequested += OnLoadReleaseDoc;
            _vm.Scripts.OutputAppended += OnOutputAppended;
            _vm.Scripts.CopyRequested += OnCopyRequested;
            _vm.Archive.PropertyChanged += OnArchiveChanged;
            _vm.RequestCurrentNote();
            _vm.Release.RequestCurrentDoc();
        }
    }

    /// <summary>The archive confirmation sits at the bottom of the settings tab: scroll it into view.</summary>
    private void OnArchiveChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ProjectArchiveViewModel.HasPlan) && _vm?.Archive.HasPlan == true)
            Avalonia.Threading.Dispatcher.UIThread.Post(() => ArchiveConfirm.BringIntoView(), Avalonia.Threading.DispatcherPriority.Background);
    }

    private void OnLoadNote(object? sender, NoteLoadRequest r) => Editor.Show(r.Markdown, r.NotesFolder);

    private void OnLoadReleaseDoc(object? sender, NoteLoadRequest r) => ReleaseEditor.Show(r.Markdown, r.NotesFolder);

    private void OnOutputAppended(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(() => OutputScroll.ScrollToEnd(), DispatcherPriority.Background);

    private async void OnCopyRequested(object? sender, string text)
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard != null) await clipboard.SetTextAsync(text);
    }

    private void ReleaseRefresh_Click(object? sender, RoutedEventArgs e) => _ = _vm?.Release.LoadAsync();

    private async void ApplyRelease_Click(object? sender, RoutedEventArgs e)
    {
        ApplyReleaseButton.Flyout?.Hide();
        if (_vm == null) return;
        // Take the editor's latest text, including keystrokes not yet reported.
        _vm.Release.SetDraftText(await ReleaseEditor.GetMarkdownAsync());
        await _vm.Release.ApplyReleaseCommand.ExecuteAsync(null);
    }

    private void Solutions_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm == null || sender is not Control anchor) return;
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        foreach (var file in _vm.Item.Info.Solutions)
            menu.Items.Add(new MenuItem { Header = file, Command = _vm.Item.OpenSolutionCommand, CommandParameter = file });
        menu.ShowAt(anchor);
    }

    private void NewNote_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { _vm?.NewNoteCommand.Execute(null); e.Handled = true; }
    }

    private void NoteSearch_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _vm != null) { _vm.NoteSearch = ""; e.Handled = true; }
    }

    private void Rename_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { _vm?.ConfirmRenameCommand.Execute(null); e.Handled = true; }
        else if (e.Key == Key.Escape) { _vm?.CancelRenameCommand.Execute(null); e.Handled = true; }
    }

    private void DeleteConfirm_Click(object? sender, RoutedEventArgs e)
    {
        // Closing the flyout detaches its content, so run the command from here rather than binding it.
        DeleteButton.Flyout?.Hide();
        _vm?.DeleteNoteCommand.Execute(null);
    }
}
