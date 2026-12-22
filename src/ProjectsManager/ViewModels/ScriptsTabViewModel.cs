using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ProjectsManager.Core;
using ProjectsManager.Core.Models;

namespace ProjectsManager.ViewModels;

/// <summary>Run scripts from .projectsmanager.json(.local): list, add, run in a terminal or inside the app.</summary>
public sealed partial class ScriptsTabViewModel : ObservableObject, IDisposable
{
    private const int MaxOutputLines = 5000;

    private readonly MainWindowViewModel _shell;
    private readonly ProjectItemViewModel _item;
    private FileSystemWatcher? _watcher;
    private readonly DispatcherTimer _reloadDebounce;
    private CancellationTokenSource? _runCts;
    private bool _suggestionsLoaded;

    public ScriptsTabViewModel(MainWindowViewModel shell, ProjectItemViewModel item)
    {
        _shell = shell;
        _item = item;
        _reloadDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _reloadDebounce.Tick += (_, _) => { _reloadDebounce.Stop(); Reload(); };
        Reload();
        Watch();
    }

    public ObservableCollection<ScriptItem> Scripts { get; } = [];
    public ObservableCollection<ScriptItem> Pinned { get; } = [];
    public ObservableCollection<ScriptDef> Suggestions { get; } = [];
    public ObservableCollection<OutputLine> Output { get; } = [];

    public bool HasScripts => Scripts.Count > 0;
    public bool HasPinned => Pinned.Count > 0;
    public bool HasSuggestions => Suggestions.Count > 0;
    public string SuggestionsHeader => $"Found in this project ({Suggestions.Count})";
    public string? ConfigError => _item.ConfigError;
    public bool HasConfigError => _item.ConfigError != null;
    public string TeamFileLabel => _item.HasTeamConfig ? "Open .projectsmanager.json" : "Create .projectsmanager.json";
    public string LocalFileLabel => _item.HasLocalConfig ? "Open .projectsmanager.local.json" : "Create .projectsmanager.local.json";

    /// <summary>Loads the config again (after a change on disk or a save) and rebuilds the lists.</summary>
    public void Reload()
    {
        _item.ReloadConfig();
        Scripts.Clear();
        Pinned.Clear();
        foreach (var s in _item.Config.Scripts)
        {
            var it = new ScriptItem(this, s, ScriptRunner.WorkingDirectory(_item.Path, s));
            Scripts.Add(it);
            if (s.Pinned) Pinned.Add(it);
        }
        OnPropertyChanged(nameof(HasScripts));
        OnPropertyChanged(nameof(HasPinned));
        OnPropertyChanged(nameof(ConfigError));
        OnPropertyChanged(nameof(HasConfigError));
        OnPropertyChanged(nameof(TeamFileLabel));
        OnPropertyChanged(nameof(LocalFileLabel));
        if (_suggestionsLoaded) FilterSuggestions(_allSuggestions);
    }

    private IReadOnlyList<ScriptDef> _allSuggestions = [];

    /// <summary>Scans the project for tools and run targets (once, when the tab is first shown).</summary>
    public async Task LoadSuggestionsAsync()
    {
        if (_suggestionsLoaded) return;
        _suggestionsLoaded = true;
        _allSuggestions = await Task.Run(() => ScriptDetector.Detect(_item.Path));
        FilterSuggestions(_allSuggestions);
    }

    private void FilterSuggestions(IReadOnlyList<ScriptDef> all)
    {
        Suggestions.Clear();
        foreach (var s in all)
        {
            // Hide suggestions already configured (same command in the same folder).
            var exists = _item.Config.Scripts.Any(c => string.Equals(c.Command.Trim(), s.Command, StringComparison.OrdinalIgnoreCase)
                && string.Equals(Norm(c.Cwd), Norm(s.Cwd), StringComparison.OrdinalIgnoreCase));
            if (!exists) Suggestions.Add(s);
        }
        OnPropertyChanged(nameof(HasSuggestions));
        OnPropertyChanged(nameof(SuggestionsHeader));
    }

    private static string Norm(string? cwd) => (cwd ?? "").Replace('/', '\\').Trim('\\', '.', ' ');

    private void Watch()
    {
        if (!Directory.Exists(_item.Path)) return;
        try
        {
            _watcher = new FileSystemWatcher(_item.Path, ".projectsmanager*.json")
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
            };
            FileSystemEventHandler h = (_, _) => Dispatcher.UIThread.Post(() => { _reloadDebounce.Stop(); _reloadDebounce.Start(); });
            _watcher.Changed += h;
            _watcher.Created += h;
            _watcher.Deleted += h;
            _watcher.Renamed += (s, e) => h(s, e);
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception) { /* not watchable (network share): reload happens on save */ }
    }

    // =====================================================================
    // Add / edit form
    // =====================================================================
    [ObservableProperty] public partial string FormName { get; set; } = "";
    [ObservableProperty] public partial string FormCommand { get; set; } = "";
    [ObservableProperty] public partial string FormCwd { get; set; } = "";
    [ObservableProperty] public partial bool FormInApp { get; set; }
    [ObservableProperty] public partial bool FormConfirm { get; set; }
    [ObservableProperty] public partial bool FormPinned { get; set; }
    [ObservableProperty] public partial bool IsFormOpen { get; set; }

    [RelayCommand]
    private void NewScript() => OpenForm(new ScriptDef());

    [RelayCommand]
    private void UseSuggestion(ScriptDef s) => OpenForm(s);

    public void Edit(ScriptDef s) => OpenForm(s);

    private void OpenForm(ScriptDef s)
    {
        FormName = s.Name;
        FormCommand = s.Command;
        FormCwd = s.Cwd ?? "";
        FormInApp = s.Output == ScriptOutput.App;
        FormConfirm = s.Confirm;
        FormPinned = s.Pinned;
        IsFormOpen = true;
    }

    [RelayCommand]
    private void CancelForm() => IsFormOpen = false;

    [RelayCommand]
    private Task SaveForTeam() => SaveForm(local: false);

    [RelayCommand]
    private Task SaveForMe() => SaveForm(local: true);

    private async Task SaveForm(bool local)
    {
        if (string.IsNullOrWhiteSpace(FormName) || string.IsNullOrWhiteSpace(FormCommand))
        {
            _shell.Notify("A script needs a name and a command.", error: true);
            return;
        }
        var cwd = FormCwd.Trim().Trim('\\', '/');
        if (cwd.Length > 0 && !Directory.Exists(Path.Combine(_item.Path, cwd)))
        {
            _shell.Notify($"Folder {cwd} does not exist in this project.", error: true);
            return;
        }
        var def = new ScriptDef
        {
            Name = FormName.Trim(),
            Command = FormCommand.Trim(),
            Cwd = cwd.Length == 0 ? null : cwd.Replace('\\', '/'),
            Output = FormInApp ? ScriptOutput.App : ScriptOutput.Terminal,
            Confirm = FormConfirm,
            Pinned = FormPinned,
        };
        try
        {
            await ProjectConfigService.AddScriptAsync(_item.Path, def, local);
            IsFormOpen = false;
            Reload();
            _shell.Notify(local
                ? $"Saved \"{def.Name}\" in .projectsmanager.local.json (just for you, kept out of git)."
                : $"Saved \"{def.Name}\" in .projectsmanager.json. Commit it to share it with the team.");
        }
        catch (Exception e)
        {
            _shell.Notify("Could not save the script: " + e.Message, error: true);
        }
    }

    public async Task RemoveAsync(ScriptItem s)
    {
        try
        {
            await ProjectConfigService.RemoveScriptAsync(_item.Path, s.Def.Name, s.Def.Local);
            Reload();
            _shell.Notify($"Removed \"{s.Def.Name}\".");
        }
        catch (Exception e)
        {
            _shell.Notify("Could not remove the script: " + e.Message, error: true);
        }
    }

    [RelayCommand]
    private Task OpenTeamFile() => OpenConfigFile(local: false);

    [RelayCommand]
    private Task OpenLocalFile() => OpenConfigFile(local: true);

    private async Task OpenConfigFile(bool local)
    {
        var path = local ? ProjectConfigService.LocalFile(_item.Path) : ProjectConfigService.TeamFile(_item.Path);
        try
        {
            if (!File.Exists(path))
            {
                await ProjectConfigService.SaveAsync(_item.Path, new ProjectConfig(), local);
                Reload();
            }
            Launcher.OpenInCode(path, _shell.Settings.CodeCommand);
        }
        catch (Exception e)
        {
            _shell.Notify(e.Message, error: true);
        }
    }

    // =====================================================================
    // Running
    // =====================================================================

    /// <summary>A script waiting for "Run" on the confirmation bar.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasPendingConfirm), nameof(ConfirmText))]
    public partial ScriptItem? PendingConfirm { get; set; }

    public bool HasPendingConfirm => PendingConfirm != null;
    public string ConfirmText => PendingConfirm == null ? "" : $"Run \"{PendingConfirm.Def.Name}\"?  {PendingConfirm.Def.Command}  in  {PendingConfirm.FolderLabel}";

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsRunning), nameof(HasOutput))]
    public partial ScriptItem? Running { get; set; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasOutput))]
    public partial string RunTitle { get; set; } = "";

    [ObservableProperty]
    public partial string RunStatus { get; set; } = "";

    [ObservableProperty]
    public partial bool RunFailed { get; set; }

    public bool IsRunning => Running != null;
    public bool HasOutput => RunTitle.Length > 0;

    /// <summary>Raised when a run starts, so the page can switch to the Scripts tab.</summary>
    public event EventHandler? RunStarted;

    public void Request(ScriptItem s)
    {
        if (s.Def.Confirm)
        {
            PendingConfirm = s;
            RunStarted?.Invoke(this, EventArgs.Empty); // show the confirmation bar
            return;
        }
        _ = RunAsync(s);
    }

    [RelayCommand]
    private void ConfirmRun()
    {
        var s = PendingConfirm;
        PendingConfirm = null;
        if (s != null) _ = RunAsync(s);
    }

    [RelayCommand]
    private void CancelConfirm() => PendingConfirm = null;

    private async Task RunAsync(ScriptItem s)
    {
        if (!Directory.Exists(s.WorkingDirectory))
        {
            _shell.Notify($"Folder not found: {s.WorkingDirectory}", error: true);
            return;
        }
        if (_item.IsBehind) _shell.Notify($"Heads-up: {_item.BehindTitle}. Running \"{s.Def.Name}\" anyway.", warning: true);

        if (s.Def.Output == ScriptOutput.Terminal)
        {
            try
            {
                Launcher.OpenTerminal(s.WorkingDirectory, s.Def.Command, $"{_item.Name} · {s.Def.Name}");
                if (!_item.IsBehind) _shell.Notify($"Started \"{s.Def.Name}\" in a terminal.");
            }
            catch (Exception e) { _shell.Notify($"Could not start \"{s.Def.Name}\": {e.Message}", error: true); }
            return;
        }

        if (IsRunning)
        {
            _shell.Notify($"\"{Running!.Def.Name}\" is still running. Stop it first.", warning: true);
            return;
        }

        Output.Clear();
        Running = s;
        RunTitle = $"{s.Def.Name}  ·  {s.Def.Command}  ·  {s.FolderLabel}";
        RunStatus = "Running…";
        RunFailed = false;
        RunStarted?.Invoke(this, EventArgs.Empty);
        _runCts = new CancellationTokenSource();

        // Output arrives on worker threads; batch it onto the UI thread.
        var buffer = new List<OutputLine>();
        var flush = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        flush.Tick += (_, _) => FlushOutput(buffer);
        flush.Start();
        try
        {
            var result = await ScriptRunner.RunAsync(_item.Path, s.Def, (line, err) => { lock (buffer) buffer.Add(new OutputLine(line, err)); }, _runCts.Token);
            FlushOutput(buffer);
            var time = result.Duration.TotalSeconds < 60 ? $"{result.Duration.TotalSeconds:0.0} s" : $"{(int)result.Duration.TotalMinutes} min {result.Duration.Seconds} s";
            RunFailed = !result.Success;
            RunStatus = result.Cancelled ? $"Stopped after {time}" : result.Success ? $"Finished in {time}" : $"Failed with exit code {result.ExitCode} after {time}";
            _shell.Notify($"{s.Def.Name}: {RunStatus.ToLowerInvariant()}.", error: !result.Success && !result.Cancelled);
        }
        catch (Exception e)
        {
            RunFailed = true;
            RunStatus = "Could not start: " + e.Message;
            _shell.Notify($"Could not start \"{s.Def.Name}\": {e.Message}", error: true);
        }
        finally
        {
            flush.Stop();
            Running = null;
            _runCts?.Dispose();
            _runCts = null;
        }
    }

    private void FlushOutput(List<OutputLine> buffer)
    {
        OutputLine[] lines;
        lock (buffer)
        {
            if (buffer.Count == 0) return;
            lines = [.. buffer];
            buffer.Clear();
        }
        foreach (var l in lines) Output.Add(l);
        while (Output.Count > MaxOutputLines) Output.RemoveAt(0);
        OutputAppended?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Raised after new output lines, so the view can scroll to the end.</summary>
    public event EventHandler? OutputAppended;

    [RelayCommand]
    private void Stop() => _runCts?.Cancel();

    [RelayCommand]
    private void ClearOutput()
    {
        if (IsRunning) return;
        Output.Clear();
        RunTitle = "";
        RunStatus = "";
    }

    [RelayCommand]
    private void CopyOutput()
    {
        var text = string.Join(Environment.NewLine, Output.Select(o => o.Text));
        CopyRequested?.Invoke(this, text);
    }

    /// <summary>The view puts the text on the clipboard.</summary>
    public event EventHandler<string>? CopyRequested;

    public void Dispose()
    {
        _runCts?.Cancel();
        _watcher?.Dispose();
        _watcher = null;
    }
}

public sealed partial class ScriptItem(ScriptsTabViewModel owner, ScriptDef def, string workingDirectory) : ObservableObject
{
    public ScriptDef Def { get; } = def;
    public string WorkingDirectory { get; } = workingDirectory;
    public string Name => Def.Name;
    public string Command => Def.Command;
    public string FolderLabel => string.IsNullOrEmpty(Def.Cwd) ? "project root" : Def.Cwd!;
    public string Where => Def.Output == ScriptOutput.App ? "in app" : "terminal";
    public bool IsLocal => Def.Local;
    public bool NeedsConfirm => Def.Confirm;
    public bool FolderMissing => !Directory.Exists(WorkingDirectory);

    [RelayCommand]
    private void Run() => owner.Request(this);

    [RelayCommand]
    private void Edit() => owner.Edit(Def);

    [RelayCommand]
    private Task Remove() => owner.RemoveAsync(this);

    [RelayCommand]
    private void OpenFolder()
    {
        try { Launcher.OpenInExplorer(WorkingDirectory); }
        catch (Exception e) { Debug.WriteLine(e); }
    }
}

public sealed record OutputLine(string Text, bool IsError);
