using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ProjectsManager.Core;
using ProjectsManager.Core.Models;

namespace ProjectsManager.ViewModels;

/// <summary>
/// Versions and releases: current version from tags and files, what this branch adds,
/// release-note fragments per branch, and the release wizard (draft, commit + tag, push).
/// </summary>
public sealed partial class ReleaseTabViewModel : ObservableObject
{
    private readonly MainWindowViewModel _shell;
    private readonly ProjectItemViewModel _item;
    private readonly DispatcherTimer _saveTimer;
    private string? _pendingText;
    private string? _savedText;
    private ReleasePlan? _plan;
    private bool _busy;

    public ReleaseTabViewModel(MainWindowViewModel shell, ProjectItemViewModel item)
    {
        _shell = shell;
        _item = item;
        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); SavePending(); };
    }

    public VersionInfo? Info => _item.Version;

    public ObservableCollection<VersionRow> Versions { get; } = [];
    public ObservableCollection<string> Warnings { get; } = [];
    public ObservableCollection<GitCommit> Commits { get; } = [];
    public ObservableCollection<DocRow> Fragments { get; } = [];
    public ObservableCollection<DocRow> ReleaseNotes { get; } = [];
    public ObservableCollection<string> Steps { get; } = [];
    public ObservableCollection<string> Problems { get; } = [];

    [ObservableProperty] public partial string VersionText { get; set; } = "";
    [ObservableProperty] public partial string BranchText { get; set; } = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CommitsHeader))] public partial string CommitsTitle { get; set; } = "";
    [ObservableProperty] public partial bool OnMain { get; set; }
    [ObservableProperty] public partial string CurrentBranch { get; set; } = "";
    [ObservableProperty] public partial bool HasBranchFragment { get; set; }
    [ObservableProperty] public partial string BranchFragmentLabel { get; set; } = "";
    [ObservableProperty] public partial bool Loading { get; set; }

    public bool HasWarnings => Warnings.Count > 0;
    public bool HasCommits => Commits.Count > 0;
    public bool HasFragments => Fragments.Count > 0;
    public bool HasReleaseNotes => ReleaseNotes.Count > 0;
    public string ReleaseNotesTitle => $"Release notes ({ReleaseNotes.Count})";
    public string CommitsHeader => $"{CommitsTitle} ({Commits.Count})";
    public bool HasNotesFolder => Info?.ReleaseNotesFolder != null;
    public bool CanEditBranchNotes => !OnMain && !string.IsNullOrEmpty(CurrentBranch);

    public async Task LoadAsync()
    {
        if (Loading) return;
        Loading = true;
        try
        {
            await _item.RefreshVersionAsync();
            var info = Info;
            OnPropertyChanged(nameof(Info));
            OnPropertyChanged(nameof(HasNotesFolder));
            if (info == null || !info.Applies) return;

            VersionText = info.Display;
            _ = RefreshPushStateAsync();
            OnMain = info.OnMainBranch;
            CurrentBranch = info.CurrentBranch ?? "";
            OnPropertyChanged(nameof(CanEditBranchNotes));

            Versions.Clear();
            Versions.Add(new VersionRow("Latest tag on this branch", info.LatestTag ?? "none", info.LatestTag == null));
            if (info.NewestTagAnywhere != null && info.NewestTagAnywhere != info.LatestTag)
                Versions.Add(new VersionRow("Newest tag in the repository", info.NewestTagAnywhere, true));
            foreach (var f in info.Files)
            {
                var mismatch = f.Version != null && info.LatestVersion != null && SemVersion.TryParse(f.Version) is { } fv && fv.CompareTo(info.LatestVersion) != 0;
                Versions.Add(new VersionRow(f.RelativePath, f.Version ?? (f.Kind == "missing" ? "file not found" : "no version"), mismatch));
            }
            if (info.CommitsSinceTag > 0) Versions.Add(new VersionRow("Commits since " + (info.LatestTag ?? "start"), info.CommitsSinceTag.ToString(), false));

            Warnings.Clear();
            foreach (var w in info.Warnings) Warnings.Add(w);
            OnPropertyChanged(nameof(HasWarnings));

            // What this branch adds: compared to main on a feature branch, since the last tag on main.
            Commits.Clear();
            IReadOnlyList<GitCommit> commits;
            if (!info.OnMainBranch && info.MainBranch != null)
            {
                var baseRef = await GitService.RefExistsAsync(_item.Path, "refs/heads/" + info.MainBranch) ? info.MainBranch : "origin/" + info.MainBranch;
                commits = await GitService.LogAsync(_item.Path, $"{baseRef}..HEAD", 100);
                var files = await GitService.ChangedFilesAsync(_item.Path, baseRef);
                var behind = await GitService.CountCommitsAsync(_item.Path, $"HEAD..{baseRef}");
                BranchText = $"{info.CurrentBranch} has {Plural(commits.Count, "commit")} and {Plural(files, "changed file")} compared to {info.MainBranch}"
                    + (behind > 0 ? $"; {info.MainBranch} has {Plural(behind, "commit")} this branch doesn't have yet." : ".");
                CommitsTitle = $"Commits on {info.CurrentBranch}";
            }
            else
            {
                commits = await GitService.LogAsync(_item.Path, info.LatestTag != null ? $"{info.LatestTag}..HEAD" : "HEAD", 100);
                BranchText = info.LatestTag == null ? "No release yet." :
                    commits.Count == 0 ? $"Nothing new since {info.LatestTag}." : $"{Plural(commits.Count, "commit")} since {info.LatestTag}, not released yet.";
                CommitsTitle = info.LatestTag != null ? $"Unreleased since {info.LatestTag}" : "Commits";
            }
            foreach (var c in commits) Commits.Add(c);
            OnPropertyChanged(nameof(HasCommits));
            OnPropertyChanged(nameof(CommitsHeader));

            Fragments.Clear();
            foreach (var f in info.Unreleased) Fragments.Add(new DocRow(f.Branch, f.RelativePath, f.FullPath));
            if (info.OpenNotesFile != null)
                Fragments.Add(new DocRow(Path.GetFileName(info.OpenNotesFile), Path.GetRelativePath(_item.Path, info.OpenNotesFile), info.OpenNotesFile));
            OnPropertyChanged(nameof(HasFragments));

            var fragPath = info.CurrentBranch != null ? info.FragmentPathFor(info.CurrentBranch) : null;
            HasBranchFragment = fragPath != null && File.Exists(fragPath);
            BranchFragmentLabel = HasBranchFragment ? "Edit this branch's release notes" : "Write release notes for this branch";

            ReleaseNotes.Clear();
            foreach (var n in info.ReleaseNotes) ReleaseNotes.Add(new DocRow(Path.GetFileNameWithoutExtension(n.FullPath), n.RelativePath, n.FullPath));
            OnPropertyChanged(nameof(HasReleaseNotes));
            OnPropertyChanged(nameof(ReleaseNotesTitle));

            var baseVersion = info.LatestVersion ?? new SemVersion(0, 0, 0);
            PatchLabel = "Patch · " + info.TagFor(baseVersion.Bump(ReleaseBump.Patch));
            MinorLabel = "Minor · " + info.TagFor(baseVersion.Bump(ReleaseBump.Minor));
            MajorLabel = "Major · " + info.TagFor(baseVersion.Bump(ReleaseBump.Major));
        }
        catch (Exception e)
        {
            _shell.Notify("Could not read versions: " + e.Message, error: true);
        }
        finally
        {
            Loading = false;
        }
    }

    private static string Plural(int n, string word) => $"{n} {word}{(n == 1 ? "" : "s")}";

    // =====================================================================
    // Editor: a release-notes file, a branch fragment, or the release draft
    // =====================================================================

    /// <summary>The view loads this document into the release editor.</summary>
    public event EventHandler<NoteLoadRequest>? LoadDocRequested;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasDoc))]
    public partial string? DocPath { get; private set; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasDoc))]
    public partial bool IsDraft { get; private set; }

    [ObservableProperty] public partial string DocTitle { get; set; } = "";
    [ObservableProperty] public partial string DocStatus { get; set; } = "";

    public bool HasDoc => DocPath != null || IsDraft;
    private string _draftText = "";

    private void ShowDoc(string? path, string text, string title, bool draft)
    {
        SavePending();
        DocPath = path;
        IsDraft = draft;
        DocTitle = title;
        _savedText = path != null ? text : null;
        DocStatus = draft ? "Draft · not saved until you commit" : "Saved";
        LoadDocRequested?.Invoke(this, new NoteLoadRequest(path ?? "", text, path != null ? Path.GetDirectoryName(path)! : _item.Path));
    }

    /// <summary>The view calls this when the editor is (re)created.</summary>
    public void RequestCurrentDoc()
    {
        if (IsDraft) LoadDocRequested?.Invoke(this, new NoteLoadRequest("", _draftText, _item.Path));
        else if (DocPath != null)
            LoadDocRequested?.Invoke(this, new NoteLoadRequest(DocPath, _pendingText ?? _savedText ?? NotesService.Read(DocPath), Path.GetDirectoryName(DocPath)!));
    }

    [RelayCommand]
    private void OpenDoc(DocRow row)
    {
        if (!File.Exists(row.FullPath)) { _shell.Notify($"{row.RelativePath} no longer exists.", error: true); return; }
        ShowDoc(row.FullPath, NotesService.Read(row.FullPath), row.RelativePath, draft: false);
    }

    [RelayCommand]
    private void EditBranchNotes()
    {
        var info = Info;
        if (info?.CurrentBranch == null || info.OnMainBranch) return;
        var path = info.FragmentPathFor(info.CurrentBranch);
        if (path == null)
        {
            // No release-notes folder yet: start one at the conventional place.
            path = Path.Combine(_item.Path, "ReleaseNotes", info.UnreleasedFolderName, VersionInfo.BranchSlug(info.CurrentBranch) + ".md");
        }
        try
        {
            if (!File.Exists(path))
            {
                var title = info.CurrentBranch.Split('/').Last().Replace('-', ' ');
                title = title.Length > 0 ? char.ToUpperInvariant(title[0]) + title[1..] : info.CurrentBranch;
                FileUtil.WriteAllTextAtomic(path, $"## {title}\n\nWhat changes for users, in a sentence or two.\n");
                HasBranchFragment = true;
                BranchFragmentLabel = "Edit this branch's release notes";
                _ = LoadAsync();
            }
            ShowDoc(path, NotesService.Read(path), Path.GetRelativePath(_item.Path, path), draft: false);
        }
        catch (Exception e)
        {
            _shell.Notify("Could not create the release notes file: " + e.Message, error: true);
        }
    }

    public void OnEditorDirty() => DocStatus = IsDraft ? "Draft · edited" : "Unsaved changes";

    public void OnEditorChanged(string markdown)
    {
        if (IsDraft) { _draftText = markdown; DocStatus = "Draft · edited"; return; }
        _pendingText = markdown;
        DocStatus = "Unsaved changes";
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    public void OnEditorSaveRequested(string markdown)
    {
        if (IsDraft) { _draftText = markdown; return; }
        _pendingText = markdown;
        SavePending();
    }

    private void SavePending()
    {
        _saveTimer.Stop();
        if (_pendingText == null || DocPath == null) return;
        var text = _pendingText.ReplaceLineEndings("\n");
        if (!text.EndsWith('\n')) text += "\n";
        _pendingText = null;
        try
        {
            if (text != _savedText) { NotesService.Save(DocPath, text); _savedText = text; }
            DocStatus = "Saved " + DateTime.Now.ToString("HH:mm");
        }
        catch (Exception e)
        {
            _pendingText = text;
            DocStatus = "Save failed";
            _shell.Notify($"Could not save {DocTitle}: {e.Message}", error: true);
        }
    }

    public void Flush() => SavePending();

    [RelayCommand]
    private void OpenDocInCode()
    {
        if (DocPath == null) return;
        SavePending();
        try { Launcher.OpenInCode(DocPath, _shell.Settings.CodeCommand); }
        catch (Exception e) { _shell.Notify(e.Message, error: true); }
    }

    // =====================================================================
    // Release wizard
    // =====================================================================
    [ObservableProperty] public partial string PatchLabel { get; set; } = "Patch";
    [ObservableProperty] public partial string MinorLabel { get; set; } = "Minor";
    [ObservableProperty] public partial string MajorLabel { get; set; } = "Major";
    [ObservableProperty] public partial bool BumpPatch { get; set; } = true;
    [ObservableProperty] public partial bool BumpMinor { get; set; }
    [ObservableProperty] public partial bool BumpMajor { get; set; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanApply))]
    public partial bool HasPlan { get; set; }

    [ObservableProperty] public partial string PlanTitle { get; set; } = "";
    [ObservableProperty] public partial bool CanPush { get; set; }
    [ObservableProperty] public partial string PushText { get; set; } = "";

    public bool CanApply => HasPlan && _plan?.CanApply == true;
    public bool HasProblems => Problems.Count > 0;

    private ReleaseBump SelectedBump => BumpMajor ? ReleaseBump.Major : BumpMinor ? ReleaseBump.Minor : ReleaseBump.Patch;

    [RelayCommand]
    private async Task PrepareRelease()
    {
        var info = Info;
        if (info == null || _busy) return;
        _busy = true;
        try
        {
            await _item.RefreshGitAsync();
            info = Info!;
            var version = ReleaseService.NextVersion(info, SelectedBump);
            _plan = await ReleaseService.PlanAsync(_item.Path, info, version);
            Steps.Clear();
            foreach (var s in _plan.Steps()) Steps.Add(s);
            Problems.Clear();
            foreach (var p in _plan.Problems) Problems.Add(p);
            OnPropertyChanged(nameof(HasProblems));
            PlanTitle = $"Release {_plan.Tag}";
            HasPlan = true;
            OnPropertyChanged(nameof(CanApply));
            _draftText = await ReleaseService.DraftNotesAsync(_item.Path, info, version);
            ShowDoc(null, _draftText, $"Draft · {_plan.NotesFile}", draft: true);
        }
        catch (Exception e)
        {
            _shell.Notify("Could not prepare the release: " + e.Message, error: true);
        }
        finally { _busy = false; }
    }

    [RelayCommand]
    private void CancelRelease()
    {
        _plan = null;
        HasPlan = false;
        Steps.Clear();
        Problems.Clear();
        OnPropertyChanged(nameof(HasProblems));
        if (IsDraft) { IsDraft = false; DocTitle = ""; DocStatus = ""; LoadDocRequested?.Invoke(this, new NoteLoadRequest("", "", _item.Path)); }
    }

    /// <summary>The view reads the editor's latest text before this runs, so the last keystrokes are included.</summary>
    public void SetDraftText(string? text)
    {
        if (IsDraft && text != null) _draftText = text;
    }

    [RelayCommand]
    private async Task ApplyRelease()
    {
        if (_plan == null || _busy) return;
        _busy = true;
        try
        {
            // Check again: the tree may have changed since the plan was made.
            var info = Info!;
            var fresh = await ReleaseService.PlanAsync(_item.Path, info, _plan.Version);
            if (!fresh.CanApply)
            {
                Problems.Clear();
                foreach (var p in fresh.Problems) Problems.Add(p);
                OnPropertyChanged(nameof(HasProblems));
                OnPropertyChanged(nameof(CanApply));
                _shell.Notify("The release can't be made: " + string.Join(" ", fresh.Problems), error: true);
                return;
            }
            var result = await ReleaseService.ApplyAsync(_item.Path, fresh, _draftText);
            if (!result.Success)
            {
                _shell.Notify("Release failed: " + result.Message, error: true);
                return;
            }
            var notesPath = Path.Combine(_item.Path, fresh.NotesFile);
            _plan = null;
            HasPlan = false;
            IsDraft = false;
            _shell.Notify(result.Message);
            await _item.RefreshGitAsync();
            _shell.OnGitChanged();
            await LoadAsync();
            if (File.Exists(notesPath)) ShowDoc(notesPath, NotesService.Read(notesPath), fresh.NotesFile, draft: false);
        }
        finally { _busy = false; }
    }

    [RelayCommand]
    private async Task Push()
    {
        if (_busy) return;
        _busy = true;
        _item.GitBusy = true;
        try
        {
            var r = await GitService.PushAsync(_item.Path, publish: _item.Git.Upstream == null);
            if (r.Success) { CanPush = false; _shell.Notify("Pushed the release and its tags."); }
            else _shell.Notify("Push failed: " + r.Output, error: true);
            await _item.RefreshGitAsync();
            _shell.OnGitChanged();
        }
        finally { _busy = false; _item.GitBusy = false; }
        await RefreshPushStateAsync();
    }

    /// <summary>
    /// Offers Push when there are commits or version tags that origin doesn't have,
    /// also for releases made outside the app (scripts/release.ps1).
    /// </summary>
    private async Task RefreshPushStateAsync()
    {
        if (!_item.Info.HasGit) { CanPush = false; return; }
        var tags = await GitService.UnpushedTagsAsync(_item.Path);
        var prefix = _item.Version?.TagPrefix ?? "v";
        var versionTags = tags.Where(t => t.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && t.Length > prefix.Length && char.IsDigit(t[prefix.Length])).ToList();
        var ahead = _item.Git.Ahead;
        var parts = new List<string>();
        if (ahead > 0) parts.Add($"{ahead} commit{(ahead == 1 ? "" : "s")}");
        if (versionTags.Count > 0) parts.Add($"tag{(versionTags.Count == 1 ? "" : "s")} {string.Join(", ", versionTags)}");
        CanPush = parts.Count > 0;
        PushText = CanPush ? $"Not on the remote yet: {string.Join(" and ", parts)}. Push to share the release." : "";
    }
}

public sealed record VersionRow(string Source, string Value, bool Attention);

public sealed record DocRow(string Label, string RelativePath, string FullPath);
