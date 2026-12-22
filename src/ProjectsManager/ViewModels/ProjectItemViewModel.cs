using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ProjectsManager.Core;
using ProjectsManager.Core.Models;
using ProjectsManager.Services;

namespace ProjectsManager.ViewModels;

/// <summary>One project as shown in the sidebar, on the home screen and as the subject of a project page.</summary>
public sealed partial class ProjectItemViewModel : ObservableObject
{
    private static readonly string[] Palette = ["#7FA2FF", "#F0B553", "#5CC8D6", "#BF95F5", "#F08AA3", "#8FD19E", "#F59F6B", "#9FB4C7"];

    private readonly MainWindowViewModel _shell;

    public ProjectItemViewModel(MainWindowViewModel shell, ProjectInfo info)
    {
        _shell = shell;
        Info = info;
        Accent = new SolidColorBrush(Color.Parse(Palette[(int)((uint)StableHash(info.Path) % Palette.Length)]));
        ReloadConfig();
        RefreshLocalCounts();
    }

    public ProjectInfo Info { get; private set; }
    public ProjectOverride Override => _shell.Settings.GetOverride(Info.Path);
    public string Path => Info.Path;
    public string Customer => Info.Customer;
    public string Name => string.IsNullOrWhiteSpace(Override.DisplayName) ? Info.Name : Override.DisplayName!;
    public string Initial => Name.Length > 0 ? char.ToUpperInvariant(Name[0]).ToString() : "?";
    public IBrush Accent { get; }
    public bool HasSolution => Info.Solutions.Count > 0;
    public bool HasManySolutions => Info.Solutions.Count > 1;
    public string SolutionLabel => HasSolution ? "Visual Studio · " + Info.Solutions[0] : "No solution found";
    public string CodeLabel => "VS Code · " + (Info.Workspaces.Count > 0 ? Info.Workspaces[0] : "folder");

    public bool Favorite
    {
        get => Override.Favorite;
        set
        {
            if (Override.Favorite == value) return;
            Override.Favorite = value;
            _shell.SaveSettings();
            OnPropertyChanged();
            OnPropertyChanged(nameof(FavoriteLabel));
            _shell.RebuildSidebar();
        }
    }

    public string FavoriteLabel => Favorite ? "Unpin" : "Pin to favorites";

    // ---- Git state ----
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Meta), nameof(Branch), nameof(GitLabel), nameof(GitShort), nameof(GitBrush), nameof(GitBackground), nameof(IsBehind), nameof(BehindText), nameof(BehindTitle), nameof(ChangesText), nameof(HasChanges), nameof(AheadText), nameof(CanPush), nameof(HasCommitsToPush), nameof(PushLabel), nameof(PushTip))]
    public partial GitStatus Git { get; set; } = GitStatus.None;

    [ObservableProperty]
    public partial bool GitBusy { get; set; }

    public string Branch => Git.Branch ?? (Info.HasGit ? "…" : "no git");
    public bool IsBehind => Git.Behind > 0;
    public bool HasChanges => Git.Changes > 0;
    public string BehindText => "↓" + Git.Behind;
    public string AheadText => Git.Ahead.ToString();
    public string ChangesText => Git.Changes + " uncommitted";
    public string BehindTitle => $"{Git.Branch} is {Git.Behind} commit{(Git.Behind == 1 ? "" : "s")} behind {Git.Upstream}";

    public string GitLabel => !Info.HasGit ? "No git"
        : Git.Branch == null ? "Checking…"
        : Git.Upstream == null ? "No upstream"
        : Git.Behind > 0 ? $"{Git.Behind} behind"
        : Git.Ahead > 0 ? $"{Git.Ahead} to push"
        : "Up to date";

    public string GitShort => !Info.HasGit || Git.Upstream == null ? "" : Git.Behind > 0 ? "↓" + Git.Behind : Git.Ahead > 0 ? "↑" + Git.Ahead : "✓";

    public IBrush GitBrush => ThemeService.Brush(Git.Behind > 0 ? "AmberInk" : Git.Ahead > 0 ? "AccentInk" : Git.Upstream != null ? "GoodInk" : "Muted");
    public IBrush GitBackground => ThemeService.Brush(Git.Behind > 0 ? "AmberBg" : Git.Ahead > 0 ? "AccentBg" : Git.Upstream != null ? "GoodBg" : "Pill");

    public void NotifyThemeChanged()
    {
        OnPropertyChanged(nameof(GitBrush));
        OnPropertyChanged(nameof(GitBackground));
    }

    // ---- Counts ----
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Meta), nameof(Stats))]
    public partial int NotesCount { get; set; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Stats), nameof(HasSessions), nameof(SessionCountText))]
    public partial int SessionCount { get; set; }

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    public bool ClaudeEnabled => _shell.Settings.ClaudeEnabled;
    public bool HasSessions => ClaudeEnabled && SessionCount > 0;
    public string SessionCountText => SessionCount.ToString();
    public string Meta => Info.HasGit ? $"{Branch} · {NotesCount} notes" : $"{NotesCount} notes";
    public string Stats => ClaudeEnabled ? $"{NotesCount} notes · {SessionCount} Claude sessions" : $"{NotesCount} notes";

    /// <summary>After the app settings change.</summary>
    public void NotifySettingsChanged()
    {
        OnPropertyChanged(nameof(ClaudeEnabled));
        OnPropertyChanged(nameof(HasSessions));
        OnPropertyChanged(nameof(Stats));
    }
    public string CustomerAndPath => $"{Customer} · {Path}";

    public string NotesFolder => NotesService.ResolveFolder(Info, _shell.Settings, Config);

    // ---- .projectsmanager.json ----
    [ObservableProperty]
    public partial ProjectConfig Config { get; private set; } = new();

    [ObservableProperty]
    public partial string? ConfigError { get; private set; }

    public bool HasTeamConfig => File.Exists(ProjectConfigService.TeamFile(Path));
    public bool HasLocalConfig => File.Exists(ProjectConfigService.LocalFile(Path));

    public void ReloadConfig()
    {
        var r = ProjectConfigService.Load(Path);
        Config = r.Merged;
        ConfigError = r.Error;
        OnPropertyChanged(nameof(HasTeamConfig));
        OnPropertyChanged(nameof(HasLocalConfig));
        OnPropertyChanged(nameof(NotesFolder));
    }

    // ---- Version (only for projects that use versions) ----
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasVersion), nameof(VersionText), nameof(VersionWarning), nameof(HasVersionWarning))]
    public partial VersionInfo? Version { get; private set; }

    public bool HasVersion => Version?.Applies == true;
    public string VersionText => Version?.Display ?? "";
    public bool HasVersionWarning => Version?.Warnings.Count > 0;
    public string? VersionWarning => HasVersionWarning ? string.Join("\n", Version!.Warnings) : null;

    public async Task RefreshVersionAsync()
    {
        try { Version = await VersionService.GetAsync(Path, Config); }
        catch (Exception) { Version = null; }
    }

    public void RefreshLocalCounts()
    {
        try { NotesCount = NotesService.List(NotesFolder).Count; } catch (Exception) { NotesCount = 0; }
        if (!ClaudeEnabled) SessionCount = 0;
        else try { SessionCount = ClaudeSessionService.Count(Path); } catch (Exception) { SessionCount = 0; }
    }

    public void UpdateInfo(ProjectInfo info)
    {
        Info = info;
        OnPropertyChanged(string.Empty);
    }

    public void NotifyNameChanged()
    {
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(Initial));
    }

    public async Task RefreshGitAsync(bool fetch = false)
    {
        if (!Info.HasGit) return;
        GitBusy = true;
        try
        {
            if (fetch) await GitService.FetchAsync(Path);
            Git = await GitService.GetStatusAsync(Path);
            await RefreshVersionAsync();
        }
        finally
        {
            GitBusy = false;
        }
    }

    // ---- Actions shared by the home cards, the project page and the tray ----
    [RelayCommand]
    private void Open() => _shell.OpenProject(this);

    [RelayCommand]
    private async Task Pull()
    {
        if (!Info.HasGit) return;
        GitBusy = true;
        try
        {
            var behind = Git.Behind;
            var r = await GitService.PullAsync(Path);
            Git = await GitService.GetStatusAsync(Path);
            if (r.Success) _shell.Notify(behind > 0 ? $"Pulled {behind} commit{(behind == 1 ? "" : "s")} into {Name}. Up to date." : $"{Name} was already up to date.");
            else _shell.Notify($"Pull failed for {Name}: {r.Output}", error: true);
        }
        finally
        {
            GitBusy = false;
            _shell.OnGitChanged();
        }
    }

    /// <summary>Commits to push, or a branch that isn't on the remote yet.</summary>
    /// <summary>Commits waiting for an existing upstream: for the home card and the palette.</summary>
    public bool HasCommitsToPush => Info.HasGit && Git.Upstream != null && Git.Ahead > 0;
    public bool CanPush => Info.HasGit && Git.Branch != null && (Git.Ahead > 0 || Git.Upstream == null);
    public string PushLabel => Git.Upstream == null ? "Publish branch" : $"Push ↑{Git.Ahead}";
    public string PushTip => Git.Upstream == null
        ? $"Push {Git.Branch} to origin and track it"
        : $"Push {Git.Ahead} commit{(Git.Ahead == 1 ? "" : "s")} and release tags to {Git.Upstream}";

    [RelayCommand]
    private async Task Push()
    {
        if (!Info.HasGit || Git.Branch == null) return;
        GitBusy = true;
        try
        {
            var ahead = Git.Ahead;
            var publish = Git.Upstream == null;
            var r = await GitService.PushAsync(Path, publish);
            Git = await GitService.GetStatusAsync(Path);
            if (r.Success)
                _shell.Notify(publish ? $"Published {Git.Branch} of {Name} to origin."
                    : ahead > 0 ? $"Pushed {ahead} commit{(ahead == 1 ? "" : "s")} of {Name}." : $"Pushed {Name}'s tags.");
            else
                _shell.Notify($"Push failed for {Name}: {r.Output}", error: true);
        }
        finally
        {
            GitBusy = false;
            _shell.OnGitChanged();
        }
    }

    [RelayCommand]
    private void OpenSolution(string? file)
    {
        file ??= Info.Solutions.FirstOrDefault();
        if (file == null) return;
        Run($"Opening {file}", () => Launcher.OpenWithDefault(System.IO.Path.Combine(Path, file)));
    }

    [RelayCommand]
    private void OpenCode()
    {
        var target = Info.Workspaces.Count > 0 ? System.IO.Path.Combine(Path, Info.Workspaces[0]) : Path;
        Run("Opening in VS Code", () => Launcher.OpenInCode(target, _shell.Settings.CodeCommand));
    }

    [RelayCommand]
    private void OpenExplorer() => Run("Opening in Explorer", () => Launcher.OpenInExplorer(Path));

    [RelayCommand]
    private void OpenTerminal() => Run("Opening a terminal", () => Launcher.OpenTerminal(Path, title: Name));

    [RelayCommand]
    private void ClaudeNew() => Run("Starting Claude Code", () => Launcher.StartClaude(Path, _shell.Settings.ClaudeCommand, null, "Claude · " + Name));

    [RelayCommand]
    private void ClaudeContinue() => Run("Continuing the last Claude Code session", () => Launcher.StartClaude(Path, _shell.Settings.ClaudeCommand, "--continue", "Claude · " + Name));

    public void ClaudeResume(ClaudeSession s) =>
        Run("Resuming Claude Code session", () => Launcher.StartClaude(Path, _shell.Settings.ClaudeCommand, "--resume " + s.Id, "Claude · " + Name));

    private void Run(string what, Action action)
    {
        try
        {
            action();
            _shell.Notify(IsBehind ? $"Heads-up: {Name} is {Git.Behind} commit{(Git.Behind == 1 ? "" : "s")} behind {Git.Upstream}. {what}…" : what + "…", warning: IsBehind);
            _shell.MarkOpened(this);
        }
        catch (Exception e)
        {
            _shell.Notify($"{what} failed: {e.Message}", error: true);
        }
    }


    private static int StableHash(string s)
    {
        unchecked
        {
            var h = 23;
            foreach (var c in s.ToLowerInvariant()) h = h * 31 + c;
            return h;
        }
    }
}
