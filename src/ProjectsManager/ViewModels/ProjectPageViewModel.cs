using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ProjectsManager.Core;
using ProjectsManager.Core.Models;

namespace ProjectsManager.ViewModels;

public sealed partial class ProjectPageViewModel : ObservableObject
{
    public const int NotesTab = 0, GitTab = 1, ClaudeTab = 2, ScriptsTab = 3, ReleaseTab = 4, SettingsTab = 5;

    private readonly MainWindowViewModel _shell;
    private readonly DispatcherTimer _saveTimer;
    private FileSystemWatcher? _watcher;
    private readonly DispatcherTimer _watchDebounce;
    private string? _pendingMarkdown;
    private string? _lastSavedText;
    private bool _gitLoaded, _claudeLoaded;

    public ProjectPageViewModel(MainWindowViewModel shell, ProjectItemViewModel item)
    {
        _shell = shell;
        Item = item;
        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); SavePending(); };
        _watchDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _watchDebounce.Tick += (_, _) => { _watchDebounce.Stop(); OnNotesFolderChanged(); };

        _useCustomNotes = !string.IsNullOrWhiteSpace(item.Override.NotesPath);
        _customNotesPath = item.Override.NotesPath ?? "docs\\notes";
        _displayName = item.Override.DisplayName ?? "";
        _customer = item.Override.Customer ?? "";

        Scripts = new ScriptsTabViewModel(shell, item);
        Scripts.RunStarted += (_, _) => SelectedTab = ScriptsTab;
        Release = new ReleaseTabViewModel(shell, item);
        Archive = new ProjectArchiveViewModel(shell, item);
        item.PropertyChanged += OnItemPropertyChanged;

        LoadNotes(selectReadme: true);
        _ = Item.RefreshGitAsync();
    }

    public ProjectItemViewModel Item { get; }
    public ScriptsTabViewModel Scripts { get; }
    public ReleaseTabViewModel Release { get; }
    public ProjectArchiveViewModel Archive { get; }

    private void OnItemPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ProjectItemViewModel.Git))
        {
            OnPropertyChanged(nameof(BranchNoteLabel));
            OnPropertyChanged(nameof(ShowBranchNote));
        }
        else if (e.PropertyName == nameof(ProjectItemViewModel.Version))
        {
            OnPropertyChanged(nameof(ShowBranchNote));
            // The Release tab disappears for projects without versions; don't leave it selected.
            if (SelectedTab == ReleaseTab && !Item.HasVersion) SelectedTab = NotesTab;
        }
    }

    /// <summary>The view loads this note into the editor.</summary>
    public event EventHandler<NoteLoadRequest>? LoadNoteRequested;

    [ObservableProperty]
    public partial int SelectedTab { get; set; }

    partial void OnSelectedTabChanged(int value)
    {
        if (value == GitTab && !_gitLoaded) _ = LoadGitAsync();
        if (value == ClaudeTab && !_claudeLoaded) LoadSessions();
        if (value == ScriptsTab) _ = Scripts.LoadSuggestionsAsync();
        if (value == ReleaseTab) _ = Release.LoadAsync();
        if (value != NotesTab) SavePending();
        if (value != ReleaseTab) Release.Flush();
    }

    // =====================================================================
    // Branch note (private, in the notes folder)
    // =====================================================================
    private string? MainBranch => Item.Version?.MainBranch ?? (Item.Branch is "main" or "master" ? Item.Branch : null);

    /// <summary>On a feature branch (not main/master, not detached).</summary>
    public bool ShowBranchNote => Item.Info.HasGit && Item.Git.Branch is { } b && b != MainBranch && b is not ("main" or "master");

    public string BranchNoteLabel => Item.Git.Branch is { } b
        ? (File.Exists(NotesService.BranchNotePath(NotesFolder, b)) ? "My notes for " : "Start notes for ") + b
        : "";

    [RelayCommand]
    private void OpenBranchNote()
    {
        if (Item.Git.Branch is not { } branch) return;
        try
        {
            SavePending();
            var path = NotesService.EnsureBranchNote(NotesFolder, branch);
            NoteSearch = "";
            LoadNotes(selectReadme: false, select: path);
            OnPropertyChanged(nameof(BranchNoteLabel));
        }
        catch (Exception e)
        {
            _shell.Notify("Could not create the branch note: " + e.Message, error: true);
        }
    }

    // =====================================================================
    // Notes
    // =====================================================================

    /// <summary>The notes shown in the list (all notes, or the ones matching the search).</summary>
    public ObservableCollection<NoteFile> Notes { get; } = [];

    private List<NoteFile> _allNotes = [];

    public string NotesFolder => Item.NotesFolder;

    [ObservableProperty]
    public partial string NoteSearch { get; set; } = "";

    partial void OnNoteSearchChanged(string value) => ApplyNoteFilter();

    public bool NoSearchResults => Notes.Count == 0 && NoteSearch.Trim().Length > 0;

    /// <summary>
    /// The list's selection. Filtering can clear it without closing the open note,
    /// so it only drives <see cref="SelectedNote"/> when the user picks a note.
    /// </summary>
    public NoteFile? ListSelectedNote
    {
        get => _listSelectedNote;
        set
        {
            if (!SetProperty(ref _listSelectedNote, value)) return;
            if (value != null && !Equals(value, SelectedNote)) SelectedNote = value;
        }
    }

    private NoteFile? _listSelectedNote;

    private void ApplyNoteFilter()
    {
        var q = NoteSearch.Trim();
        var matches = q.Length == 0 ? _allNotes : _allNotes.Where(n => NoteMatches(n, q)).ToList();
        Notes.Clear();
        foreach (var n in matches) Notes.Add(n);
        _listSelectedNote = SelectedNote != null && Notes.Contains(SelectedNote) ? SelectedNote : null;
        OnPropertyChanged(nameof(ListSelectedNote));
        OnPropertyChanged(nameof(NoSearchResults));
    }

    /// <summary>Matches the file name or path, or the text of the note.</summary>
    private static bool NoteMatches(NoteFile n, string q)
    {
        if (n.RelativePath.Contains(q, StringComparison.OrdinalIgnoreCase)) return true;
        try { return File.ReadAllText(n.FullPath).Contains(q, StringComparison.OrdinalIgnoreCase); }
        catch (IOException) { return false; }
    }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasNote), nameof(NoteTitle), nameof(CanDeleteNote), nameof(DeleteTip))]
    public partial NoteFile? SelectedNote { get; set; }

    [ObservableProperty]
    public partial string SaveStatus { get; set; } = "";

    [ObservableProperty]
    public partial bool IsDirty { get; set; }

    [ObservableProperty]
    public partial string NewNoteName { get; set; } = "";

    [ObservableProperty]
    public partial string RenameText { get; set; } = "";

    [ObservableProperty]
    public partial bool IsRenaming { get; set; }

    public bool HasNote => SelectedNote != null;

    /// <summary>Readme.md is recreated when missing, so it can't be deleted.</summary>
    public bool CanDeleteNote => SelectedNote is { IsReadme: false };
    public string DeleteTip => CanDeleteNote ? "Move this note to the Recycle Bin" : "Readme.md is the main note and is always kept";
    public string NoteTitle => SelectedNote?.RelativePath ?? "";

    partial void OnSelectedNoteChanging(NoteFile? oldValue, NoteFile? newValue)
    {
        // Save the note being left before the editor switches.
        if (oldValue != null) SavePending();
    }

    partial void OnSelectedNoteChanged(NoteFile? value)
    {
        IsRenaming = false;
        _listSelectedNote = value != null && Notes.Contains(value) ? value : null;
        OnPropertyChanged(nameof(ListSelectedNote));
        if (value == null) return;
        _lastSavedText = NotesService.Read(value.FullPath);
        IsDirty = false;
        SaveStatus = "Saved";
        LoadNoteRequested?.Invoke(this, new NoteLoadRequest(value.FullPath, _lastSavedText, NotesFolder));
    }

    /// <summary>The view calls this when the editor is (re)created, to show the current note again.</summary>
    public void RequestCurrentNote()
    {
        if (SelectedNote is { } n)
            LoadNoteRequested?.Invoke(this, new NoteLoadRequest(n.FullPath, _pendingMarkdown ?? _lastSavedText ?? NotesService.Read(n.FullPath), NotesFolder));
    }

    private void LoadNotes(bool selectReadme, string? select = null)
    {
        try
        {
            Directory.CreateDirectory(NotesFolder);
            NotesService.EnsureReadme(NotesFolder, Item.Info);
        }
        catch (Exception e)
        {
            _shell.Notify($"Cannot use notes folder {NotesFolder}: {e.Message}", error: true);
        }

        var keep = select ?? SelectedNote?.FullPath;
        var notes = NotesService.List(NotesFolder);
        _allNotes = [.. notes];
        Item.NotesCount = _allNotes.Count;

        var target = (!selectReadme && keep != null ? _allNotes.FirstOrDefault(n => n.FullPath.Equals(keep, StringComparison.OrdinalIgnoreCase)) : null)
            ?? _allNotes.FirstOrDefault(n => n.IsReadme) ?? _allNotes.FirstOrDefault();
        if (!Equals(target, SelectedNote)) SelectedNote = target;
        ApplyNoteFilter();
        WatchNotesFolder();
    }

    private void WatchNotesFolder()
    {
        _watcher?.Dispose();
        _watcher = null;
        if (!Directory.Exists(NotesFolder)) return;
        _watcher = new FileSystemWatcher(NotesFolder)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
        };
        FileSystemEventHandler h = (_, e) =>
        {
            if (e.FullPath.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) return;
            Dispatcher.UIThread.Post(() => { _watchDebounce.Stop(); _watchDebounce.Start(); });
        };
        _watcher.Changed += h;
        _watcher.Created += h;
        _watcher.Deleted += h;
        _watcher.Renamed += (s, e) => h(s, e);
        _watcher.EnableRaisingEvents = true;
    }

    private void OnNotesFolderChanged()
    {
        // New, deleted or renamed files: refresh the list.
        var paths = NotesService.List(NotesFolder).Select(n => n.FullPath).ToList();
        if (!paths.SequenceEqual(_allNotes.Select(n => n.FullPath), StringComparer.OrdinalIgnoreCase))
            LoadNotes(selectReadme: false);

        // The open note changed outside the app: reload it unless there are unsaved edits.
        if (SelectedNote is { } note && File.Exists(note.FullPath))
        {
            var disk = NotesService.Read(note.FullPath);
            if (disk != _lastSavedText && _pendingMarkdown == null)
            {
                _lastSavedText = disk;
                LoadNoteRequested?.Invoke(this, new NoteLoadRequest(note.FullPath, disk, NotesFolder));
                SaveStatus = "Reloaded: changed outside the app";
            }
        }
    }

    /// <summary>The editor reports typing has started.</summary>
    public void OnEditorDirty()
    {
        IsDirty = true;
        SaveStatus = "Unsaved changes";
    }

    /// <summary>The editor sends the full markdown a moment after typing stops.</summary>
    public void OnEditorChanged(string markdown)
    {
        _pendingMarkdown = markdown;
        IsDirty = true;
        SaveStatus = "Unsaved changes";
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    public void OnEditorSaveRequested(string markdown)
    {
        _pendingMarkdown = markdown;
        SavePending();
    }

    private void SavePending()
    {
        _saveTimer.Stop();
        if (_pendingMarkdown == null || SelectedNote == null)
        {
            if (IsDirty && _pendingMarkdown == null) { IsDirty = false; SaveStatus = "Saved"; }
            return;
        }
        var text = Normalize(_pendingMarkdown);
        _pendingMarkdown = null;
        try
        {
            if (text != _lastSavedText)
            {
                NotesService.Save(SelectedNote.FullPath, text);
                _lastSavedText = text;
            }
            IsDirty = false;
            SaveStatus = "Saved " + DateTime.Now.ToString("HH:mm");
        }
        catch (Exception e)
        {
            _pendingMarkdown = text;
            SaveStatus = "Save failed";
            _shell.Notify($"Could not save {SelectedNote.Name}: {e.Message}", error: true);
        }
    }

    private static string Normalize(string md)
    {
        md = md.ReplaceLineEndings("\n");
        return md.EndsWith('\n') ? md : md + "\n";
    }

    public string SaveImage(string fileName, byte[] data) => NotesService.SaveImage(NotesFolder, fileName, data);

    [RelayCommand]
    private void NewNote()
    {
        var name = string.IsNullOrWhiteSpace(NewNoteName) ? "Untitled" : NewNoteName.Trim();
        string? sub = null;
        var slash = name.LastIndexOfAny(['\\', '/']);
        if (slash > 0) { sub = name[..slash]; name = name[(slash + 1)..]; }
        try
        {
            SavePending();
            var path = NotesService.Create(NotesFolder, name, sub);
            NoteSearch = "";
            NewNoteName = "";
            LoadNotes(selectReadme: false, select: path);
        }
        catch (Exception e)
        {
            _shell.Notify("Could not create the note: " + e.Message, error: true);
        }
    }

    [RelayCommand]
    private void StartRename()
    {
        if (SelectedNote == null) return;
        RenameText = Path.GetFileNameWithoutExtension(SelectedNote.Name);
        IsRenaming = true;
    }

    [RelayCommand]
    private void CancelRename() => IsRenaming = false;

    [RelayCommand]
    private void ConfirmRename()
    {
        if (SelectedNote == null || string.IsNullOrWhiteSpace(RenameText)) return;
        try
        {
            SavePending();
            var path = NotesService.Rename(SelectedNote.FullPath, RenameText);
            IsRenaming = false;
            LoadNotes(selectReadme: false, select: path);
        }
        catch (Exception e)
        {
            _shell.Notify("Could not rename: " + e.Message, error: true);
        }
    }

    [RelayCommand]
    private void DeleteNote()
    {
        if (SelectedNote == null) return;
        var note = SelectedNote;
        try
        {
            _pendingMarkdown = null;
            _saveTimer.Stop();
            // Send it to the Recycle Bin, not a permanent delete.
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(note.FullPath,
                Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            SelectedNote = null;
            LoadNotes(selectReadme: true);
            _shell.Notify($"Moved {note.Name} to the Recycle Bin.");
        }
        catch (Exception e)
        {
            _shell.Notify("Could not delete: " + e.Message, error: true);
        }
    }

    [RelayCommand]
    private void OpenNotesFolder()
    {
        try { Launcher.OpenInExplorer(NotesFolder); }
        catch (Exception e) { _shell.Notify(e.Message, error: true); }
    }

    [RelayCommand]
    private void OpenNoteInCode()
    {
        if (SelectedNote == null) return;
        SavePending();
        try { Launcher.OpenInCode(SelectedNote.FullPath, _shell.Settings.CodeCommand); }
        catch (Exception e) { _shell.Notify(e.Message, error: true); }
    }

    /// <summary>Saves pending edits now (before hiding the window or quitting).</summary>
    public void Flush()
    {
        SavePending();
        Release.Flush();
    }

    /// <summary>Called when the page is closed: flush edits and stop watching.</summary>
    public void Leave()
    {
        Flush();
        _watcher?.Dispose();
        _watcher = null;
        Scripts.Dispose();
        Item.PropertyChanged -= OnItemPropertyChanged;
    }

    // =====================================================================
    // Git
    // =====================================================================
    public ObservableCollection<GitBranch> Branches { get; } = [];
    public ObservableCollection<GitCommit> Incoming { get; } = [];

    [ObservableProperty]
    public partial string NewBranchName { get; set; } = "";

    [ObservableProperty]
    public partial string GitInfo { get; set; } = "";

    public bool HasIncoming => Incoming.Count > 0;

    private async Task LoadGitAsync()
    {
        _gitLoaded = true;
        if (!Item.Info.HasGit)
        {
            GitInfo = "This folder is not a git repository.";
            return;
        }
        await Item.RefreshGitAsync();
        var branches = await GitService.GetBranchesAsync(Item.Path);
        var incoming = await GitService.GetIncomingAsync(Item.Path);
        Branches.Clear();
        foreach (var b in branches) Branches.Add(b);
        Incoming.Clear();
        foreach (var c in incoming) Incoming.Add(c);
        OnPropertyChanged(nameof(HasIncoming));
        GitInfo = Item.Git.Upstream == null ? $"On {Item.Branch}, no upstream branch." : $"On {Item.Branch}, tracking {Item.Git.Upstream}.";
        _shell.OnGitChanged();
    }

    [RelayCommand]
    private async Task Fetch()
    {
        Item.GitBusy = true;
        try
        {
            var r = await GitService.FetchAsync(Item.Path);
            if (!r.Success) _shell.Notify("Fetch failed: " + r.Output, error: true);
            await LoadGitAsync();
            if (r.Success) _shell.Notify(Item.IsBehind ? $"Fetched. {Item.BehindTitle}." : "Fetched. Nothing new.", warning: Item.IsBehind);
        }
        finally { Item.GitBusy = false; }
    }

    [RelayCommand]
    private async Task Pull()
    {
        await Item.PullCommand.ExecuteAsync(null);
        await LoadGitAsync();
    }

    [RelayCommand]
    private async Task Checkout(GitBranch? branch)
    {
        if (branch == null || branch.IsCurrent) return;
        Item.GitBusy = true;
        try
        {
            var r = await GitService.CheckoutAsync(Item.Path, branch);
            if (r.Success) _shell.Notify($"Switched to {branch.Name.Split('/', 2).Last()}.");
            else _shell.Notify("Checkout failed: " + r.Output, error: true);
            await LoadGitAsync();
        }
        finally { Item.GitBusy = false; }
    }

    [RelayCommand]
    private async Task CreateBranch()
    {
        var name = NewBranchName.Trim();
        if (name.Length == 0) return;
        var r = await GitService.CreateBranchAsync(Item.Path, name);
        if (r.Success) { NewBranchName = ""; _shell.Notify($"Created and switched to {name}."); }
        else _shell.Notify("Could not create the branch: " + r.Output, error: true);
        await LoadGitAsync();
    }

    [RelayCommand]
    private void GoToGit() => SelectedTab = GitTab;

    // =====================================================================
    // Claude Code
    // =====================================================================
    public ObservableCollection<ClaudeSessionItem> Sessions { get; } = [];

    public bool NoSessions => Sessions.Count == 0;

    public string SessionFolder => ClaudeSessionService.SessionFolder(Item.Path);

    [RelayCommand]
    private void LoadSessions()
    {
        _claudeLoaded = true;
        Sessions.Clear();
        try
        {
            foreach (var s in ClaudeSessionService.List(Item.Path, 30)) Sessions.Add(new ClaudeSessionItem(s, Item));
        }
        catch (Exception e)
        {
            _shell.Notify("Could not read Claude sessions: " + e.Message, error: true);
        }
        Item.SessionCount = ClaudeSessionService.Count(Item.Path);
        OnPropertyChanged(nameof(NoSessions));
    }

    // =====================================================================
    // Project settings
    // =====================================================================
    private bool _useCustomNotes;
    private string _customNotesPath;
    private string _displayName;
    private string _customer;

    public bool UseDefaultNotes
    {
        get => !_useCustomNotes;
        set { if (value) UseCustomNotes = false; }
    }

    public bool UseCustomNotes
    {
        get => _useCustomNotes;
        set
        {
            if (!SetProperty(ref _useCustomNotes, value)) return;
            OnPropertyChanged(nameof(UseDefaultNotes));
            ApplyNotesLocation();
        }
    }

    public string CustomNotesPath
    {
        get => _customNotesPath;
        set { if (SetProperty(ref _customNotesPath, value) && _useCustomNotes) ApplyNotesLocation(); }
    }

    public string DefaultNotesFolder => NotesService.DefaultFolder(Item.Info, _shell.Settings);

    public string DisplayName
    {
        get => _displayName;
        set
        {
            if (!SetProperty(ref _displayName, value)) return;
            Item.Override.DisplayName = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            _shell.SaveSettings();
            Item.NotifyNameChanged();
            _shell.RebuildSidebar();
        }
    }

    public string Customer
    {
        get => _customer;
        set
        {
            if (!SetProperty(ref _customer, value)) return;
            Item.Override.Customer = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            _shell.SaveSettings();
        }
    }

    public bool Hidden
    {
        get => Item.Override.Hidden;
        set
        {
            if (Item.Override.Hidden == value) return;
            Item.Override.Hidden = value;
            _shell.SaveSettings();
            OnPropertyChanged();
            _shell.RebuildSidebar();
        }
    }

    public IReadOnlyList<string> FoundFiles =>
        [.. Item.Info.Solutions, .. Item.Info.Workspaces, .. Item.Info.HasGit ? [".git"] : Array.Empty<string>(), .. Item.Info.HasClaudeMd ? ["CLAUDE.md"] : Array.Empty<string>()];

    private void ApplyNotesLocation()
    {
        SavePending();
        Item.Override.NotesPath = _useCustomNotes && !string.IsNullOrWhiteSpace(_customNotesPath) ? _customNotesPath.Trim() : null;
        _shell.SaveSettings();
        OnPropertyChanged(nameof(NotesFolder));
        SelectedNote = null;
        LoadNotes(selectReadme: true);
    }
}

public sealed record NoteLoadRequest(string FilePath, string Markdown, string NotesFolder);

public sealed partial class ClaudeSessionItem(ClaudeSession session, ProjectItemViewModel project) : ObservableObject
{
    public ClaudeSession Session { get; } = session;
    public string Title => Session.Title;
    public string? LastPrompt => Session.LastPrompt;
    public bool HasLastPrompt => !string.IsNullOrEmpty(Session.LastPrompt) && Session.LastPrompt != Session.Title;
    public string Meta => string.Join(" · ", new[]
    {
        Relative(Session.LastActivity),
        $"{Session.Prompts} prompt{(Session.Prompts == 1 ? "" : "s")}",
        Session.Branch,
        Session.Id[..Math.Min(8, Session.Id.Length)],
    }.Where(s => !string.IsNullOrEmpty(s)));

    [RelayCommand]
    private void Resume() => project.ClaudeResume(Session);

    private static string Relative(DateTime t)
    {
        var d = DateTime.Now - t;
        if (d.TotalMinutes < 1) return "just now";
        if (d.TotalMinutes < 60) return $"{(int)d.TotalMinutes} min ago";
        if (d.TotalHours < 24) return $"{(int)d.TotalHours} h ago";
        if (d.TotalDays < 2) return "yesterday";
        if (d.TotalDays < 7) return $"{(int)d.TotalDays} days ago";
        return t.ToString("d MMM yyyy");
    }
}
