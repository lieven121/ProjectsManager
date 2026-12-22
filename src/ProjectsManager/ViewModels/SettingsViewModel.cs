using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ProjectsManager.Core.Models;
using ProjectsManager.Services;

namespace ProjectsManager.ViewModels;

/// <summary>Edits a copy of the settings; Save applies them.</summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    /// <summary>"Version 0.1.0 · C:\…\ProjectsManager.exe", shown under the Settings title.</summary>
    public string AppVersionText { get; } =
        $"Version {System.Reflection.Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "?"} · {Environment.ProcessPath}";

    private readonly MainWindowViewModel _shell;
    private readonly AppSettings _draft;

    public SettingsViewModel(MainWindowViewModel shell)
    {
        _shell = shell;
        _draft = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(shell.Settings))!;
        _draft.Projects = new Dictionary<string, ProjectOverride>(shell.Settings.Projects, StringComparer.OrdinalIgnoreCase);
        Roots = new ObservableCollection<string>(_draft.RootFolders);
        ManualProjects = new ObservableCollection<string>(_draft.ManualProjects);
        NotesRoot = _draft.NotesRoot;
        NotesFolderPattern = _draft.NotesFolderPattern;
        ScanDepth = _draft.ScanDepth;
        IgnoredFolders = string.Join(", ", _draft.IgnoredFolders);
        ArchiveFolder = _draft.ArchiveFolder;
        ArchiveExcluded = string.Join(", ", _draft.ArchiveExcludedFolders);
        ArchiveFolderDefault = ProjectsManager.Core.ArchiveService.ResolveFolder(new AppSettings { RootFolders = _draft.RootFolders });
        AutoFetchIndex = Array.IndexOf(FetchMinutes, _draft.AutoFetchMinutes) is var i and >= 0 ? i : 2;
        ThemeIndex = (int)_draft.Theme;
        CloseActionIndex = (int)_draft.CloseAction;
        StartupIndex = (int)_draft.Startup;
        Hotkey = _draft.Hotkey;
        CodeCommand = _draft.CodeCommand;
        ClaudeCommand = _draft.ClaudeCommand;
        ClaudeEnabled = _draft.ClaudeEnabled;
        HiddenProjects = new ObservableCollection<string>(_draft.Projects.Where(p => p.Value.Hidden).Select(p => p.Key).Order());
    }

    private static readonly int[] FetchMinutes = [0, 5, 15, 30, 60];

    public string[] FetchOptions { get; } = ["Off", "Every 5 minutes", "Every 15 minutes", "Every 30 minutes", "Every hour"];
    public string[] ThemeOptions { get; } = ["Follow Windows", "Light", "Dark"];
    public string[] CloseOptions { get; } = ["Hide to tray", "Minimize to taskbar", "Quit the app"];
    public string[] StartupOptions { get; } = ["Don't start", "Start in the tray", "Start and show the window"];
    public int[] DepthOptions { get; } = [1, 2, 3, 4, 5];

    public ObservableCollection<string> Roots { get; }
    public ObservableCollection<string> ManualProjects { get; }
    public ObservableCollection<string> HiddenProjects { get; }

    [ObservableProperty] public partial string NotesRoot { get; set; }
    [ObservableProperty] public partial string NotesFolderPattern { get; set; }
    [ObservableProperty] public partial int ScanDepth { get; set; }
    [ObservableProperty] public partial string IgnoredFolders { get; set; }
    [ObservableProperty] public partial string ArchiveFolder { get; set; }
    [ObservableProperty] public partial string ArchiveExcluded { get; set; }
    public string ArchiveFolderDefault { get; }
    [ObservableProperty] public partial int AutoFetchIndex { get; set; }
    [ObservableProperty] public partial int ThemeIndex { get; set; }
    [ObservableProperty] public partial int CloseActionIndex { get; set; }

    // Preview the theme right away; Cancel puts the saved one back.
    partial void OnThemeIndexChanged(int value) => ThemeService.Apply((AppTheme)Math.Clamp(value, 0, 2));
    [ObservableProperty] public partial int StartupIndex { get; set; }
    [ObservableProperty] public partial string Hotkey { get; set; }
    [ObservableProperty] public partial string CodeCommand { get; set; }
    [ObservableProperty] public partial string ClaudeCommand { get; set; }
    [ObservableProperty] public partial bool ClaudeEnabled { get; set; }


    public void AddRoot(string path)
    {
        if (!Roots.Contains(path, StringComparer.OrdinalIgnoreCase)) Roots.Add(path);
    }

    public void AddManualProject(string path)
    {
        if (!ManualProjects.Contains(path, StringComparer.OrdinalIgnoreCase)) ManualProjects.Add(path);
    }

    [RelayCommand]
    private void RemoveRoot(string path) => Roots.Remove(path);

    [RelayCommand]
    private void RemoveManualProject(string path) => ManualProjects.Remove(path);

    [RelayCommand]
    private void UnhideProject(string path)
    {
        if (_draft.Projects.TryGetValue(path, out var o)) o.Hidden = false;
        HiddenProjects.Remove(path);
    }

    [RelayCommand]
    private void Cancel()
    {
        ThemeService.Apply(_shell.Settings.Theme);
        _shell.GoHomeCommand.Execute(null);
    }

    [RelayCommand]
    private async Task Save()
    {
        var oldHotkey = _shell.Settings.Hotkey;
        var rescanNeeded = !Roots.SequenceEqual(_shell.Settings.RootFolders) || !ManualProjects.SequenceEqual(_shell.Settings.ManualProjects)
            || ScanDepth != _shell.Settings.ScanDepth || IgnoredFolders != string.Join(", ", _shell.Settings.IgnoredFolders);

        _draft.RootFolders = [.. Roots];
        _draft.ManualProjects = [.. ManualProjects];
        _draft.NotesRoot = NotesRoot.Trim();
        _draft.NotesFolderPattern = string.IsNullOrWhiteSpace(NotesFolderPattern) ? "{Customer}.{Project}" : NotesFolderPattern.Trim();
        _draft.ScanDepth = ScanDepth;
        _draft.IgnoredFolders = [.. IgnoredFolders.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
        _draft.AutoFetchMinutes = FetchMinutes[Math.Clamp(AutoFetchIndex, 0, FetchMinutes.Length - 1)];
        _draft.Theme = (AppTheme)Math.Clamp(ThemeIndex, 0, 2);
        _draft.CloseAction = (CloseAction)CloseActionIndex;
        _draft.Startup = (StartupMode)StartupIndex;
        _draft.Hotkey = Hotkey.Trim();
        _draft.CodeCommand = string.IsNullOrWhiteSpace(CodeCommand) ? "code" : CodeCommand.Trim();
        _draft.ClaudeCommand = string.IsNullOrWhiteSpace(ClaudeCommand) ? "claude" : ClaudeCommand.Trim();
        _draft.ClaudeEnabled = ClaudeEnabled;
        _draft.ArchiveFolder = ArchiveFolder.Trim();
        _draft.ArchiveExcludedFolders = [.. ArchiveExcluded.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

        _shell.ReplaceSettings(_draft);

        try { AutostartService.Apply(_draft.Startup); }
        catch (Exception e) { _shell.Notify("Could not update Windows sign-in setting: " + e.Message, error: true); }

        if (oldHotkey != _draft.Hotkey) HotkeyChanged?.Invoke(this, EventArgs.Empty);

        _shell.Notify("Settings saved.");
        _shell.GoHomeCommand.Execute(null);
        foreach (var p in _shell.Projects) p.NotifySettingsChanged();
        if (rescanNeeded) await _shell.RescanAsync(notify: true);
        else { _shell.RebuildSidebar(); foreach (var p in _shell.Projects) p.RefreshLocalCounts(); await _shell.RefreshArchivesAsync(); }
    }

    /// <summary>Raised when the hotkey text changes so the window can re-register it.</summary>
    public static event EventHandler? HotkeyChanged;
}
