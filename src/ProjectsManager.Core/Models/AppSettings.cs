namespace ProjectsManager.Core.Models;

public enum CloseAction
{
    HideToTray,
    MinimizeToTaskbar,
    Quit,
}

public enum StartupMode
{
    DontStart,
    StartInTray,
    StartAndShow,
}

public enum AppTheme
{
    System,
    Light,
    Dark,
}

public sealed class AppSettings
{
    public AppTheme Theme { get; set; } = AppTheme.Dark;

    /// <summary>Folders scanned for projects. The first folder level below a root is the customer.</summary>
    public List<string> RootFolders { get; set; } = [];

    /// <summary>Projects added by hand, outside the scanned roots.</summary>
    public List<string> ManualProjects { get; set; } = [];

    public int ScanDepth { get; set; } = 3;

    public List<string> IgnoredFolders { get; set; } = ["node_modules", "bin", "obj", ".git", ".vs", ".idea", "packages", "dist"];

    /// <summary>Root folder for notes; each project gets a subfolder named by <see cref="NotesFolderPattern"/>.</summary>
    public string NotesRoot { get; set; } = "";

    /// <summary>Folder name per project. Supports {Customer} and {Project}.</summary>
    public string NotesFolderPattern { get; set; } = "{Customer}.{Project}";

    /// <summary>Where archived projects go as {Customer}.{Project}.zip. Empty means _Archive in the first root folder.</summary>
    public string ArchiveFolder { get; set; } = "";

    /// <summary>Folder names left out of archives because they can be rebuilt. Folders git tracks are always kept.</summary>
    public List<string> ArchiveExcludedFolders { get; set; } = [.. ArchiveService.DefaultExcluded];

    /// <summary>Minutes between background git fetches; 0 turns it off.</summary>
    public int AutoFetchMinutes { get; set; } = 15;

    public CloseAction CloseAction { get; set; } = CloseAction.HideToTray;

    public StartupMode Startup { get; set; } = StartupMode.DontStart;

    public string Hotkey { get; set; } = "Ctrl+Alt+P";

    public string CodeCommand { get; set; } = "code";

    /// <summary>Show Claude Code buttons, session counts and the Claude sessions tab.</summary>
    public bool ClaudeEnabled { get; set; } = true;

    public string ClaudeCommand { get; set; } = "claude";

    /// <summary>Per-project settings keyed by the project's full path (case-insensitive).</summary>
    public Dictionary<string, ProjectOverride> Projects { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public ProjectOverride GetOverride(string path)
    {
        if (!Projects.TryGetValue(path, out var o))
        {
            o = new ProjectOverride();
            Projects[path] = o;
        }
        return o;
    }

    public static AppSettings CreateDefault()
    {
        var s = new AppSettings();
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (Directory.Exists(@"D:\Projects")) s.RootFolders.Add(@"D:\Projects");
        else if (Directory.Exists(Path.Combine(profile, "source", "repos"))) s.RootFolders.Add(Path.Combine(profile, "source", "repos"));
        s.NotesRoot = Directory.Exists(@"D:\") ? @"D:\Notes" : Path.Combine(profile, "Notes");
        return s;
    }
}

public sealed class ProjectOverride
{
    public string? DisplayName { get; set; }

    /// <summary>Custom notes folder; null means the default under <see cref="AppSettings.NotesRoot"/>.</summary>
    public string? NotesPath { get; set; }

    public string? Customer { get; set; }

    public bool Favorite { get; set; }

    public bool Hidden { get; set; }

    public DateTimeOffset? LastOpened { get; set; }
}
