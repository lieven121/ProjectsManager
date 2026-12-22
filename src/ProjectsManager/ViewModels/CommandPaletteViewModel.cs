using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ProjectsManager.ViewModels;

/// <summary>One entry in the Ctrl+P palette.</summary>
public sealed record PaletteCommand(string Group, string Title, string? Detail, Action Run, int Rank = 0)
{
    public bool HasDetail => !string.IsNullOrEmpty(Detail);
    internal string SearchText { get; } = $"{Group} {Title} {Detail}";
}

/// <summary>
/// Ctrl+P: type to find a command. Go to a project, pull, open in VS Code/Visual Studio/Claude,
/// switch tabs, run a script, and app commands. Words may match in any order.
/// </summary>
public sealed partial class CommandPaletteViewModel : ObservableObject
{
    private const int MaxResults = 60;

    private readonly MainWindowViewModel _shell;
    private List<PaletteCommand> _all = [];

    public CommandPaletteViewModel(MainWindowViewModel shell) => _shell = shell;

    public ObservableCollection<PaletteCommand> Results { get; } = [];

    [ObservableProperty]
    public partial string Query { get; set; } = "";

    [ObservableProperty]
    public partial PaletteCommand? Selected { get; set; }

    [ObservableProperty]
    public partial bool IsOpen { get; set; }

    partial void OnQueryChanged(string value) => Filter();

    public void Open()
    {
        _all = Build();
        Query = "";
        Filter();
        IsOpen = true;
    }

    public void Close() => IsOpen = false;

    public void Move(int delta)
    {
        if (Results.Count == 0) return;
        var i = Selected == null ? -1 : Results.IndexOf(Selected);
        Selected = Results[Math.Clamp(i + delta, 0, Results.Count - 1)];
    }

    public void Execute(PaletteCommand? command = null)
    {
        command ??= Selected;
        if (command == null) return;
        Close();
        try { command.Run(); }
        catch (Exception e) { _shell.Notify($"{command.Title} failed: {e.Message}", error: true); }
    }

    private void Filter()
    {
        var terms = Query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        IEnumerable<PaletteCommand> matches = _all.OrderByDescending(c => c.Rank);
        if (terms.Length > 0)
        {
            matches = _all
                .Where(c => terms.All(t => c.SearchText.Contains(t, StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(c => Score(c, terms))
                .ThenByDescending(c => c.Rank);
        }
        Results.Clear();
        foreach (var c in matches.Take(MaxResults)) Results.Add(c);
        Selected = Results.FirstOrDefault();
    }

    /// <summary>Title matches beat group/detail matches; a title starting with the first word scores highest.</summary>
    private static int Score(PaletteCommand c, string[] terms)
    {
        var s = 0;
        foreach (var t in terms)
        {
            if (c.Title.StartsWith(t, StringComparison.OrdinalIgnoreCase)) s += 4;
            else if (c.Title.Contains(" " + t, StringComparison.OrdinalIgnoreCase)) s += 3;
            else if (c.Title.Contains(t, StringComparison.OrdinalIgnoreCase)) s += 2;
            else if (c.Group.StartsWith(t, StringComparison.OrdinalIgnoreCase)) s += 2;
        }
        return s;
    }

    private List<PaletteCommand> Build()
    {
        var list = new List<PaletteCommand>();
        var claude = _shell.Settings.ClaudeEnabled;

        // The open project's own commands come first.
        if (_shell.CurrentPage is ProjectPageViewModel page)
        {
            var p = page.Item;
            const string g = "This project";
            list.Add(new(g, "Notes", p.Name, () => page.SelectedTab = ProjectPageViewModel.NotesTab, 90));
            if (p.Info.HasGit)
            {
                list.Add(new(g, "Git", p.Name, () => page.SelectedTab = ProjectPageViewModel.GitTab, 89));
                list.Add(new(g, "Git pull", p.IsBehind ? $"{p.Name} · {p.BehindText} behind" : p.Name, () => page.PullCommand.Execute(null), 95));
                list.Add(new(g, "Git push", p.CanPush ? $"{p.Name} · {p.PushTip}" : $"{p.Name} · nothing to push", () => p.PushCommand.Execute(null), p.CanPush ? 94 : 80));
                list.Add(new(g, "Git fetch", p.Name, () => page.FetchCommand.Execute(null), 88));
            }
            if (claude) list.Add(new(g, "Claude sessions", p.Name, () => page.SelectedTab = ProjectPageViewModel.ClaudeTab, 87));
            list.Add(new(g, "Scripts", p.Name, () => page.SelectedTab = ProjectPageViewModel.ScriptsTab, 86));
            if (p.HasVersion) list.Add(new(g, "Release", $"{p.Name} · {p.VersionText}", () => page.SelectedTab = ProjectPageViewModel.ReleaseTab, 85));
            list.Add(new(g, "Project settings", p.Name, () => page.SelectedTab = ProjectPageViewModel.SettingsTab, 84));
            list.Add(new(g, "Archive project…", $"{p.Name} · zip it and delete the folder", () => { page.SelectedTab = ProjectPageViewModel.SettingsTab; page.Archive.PrepareCommand.Execute(null); }, 60));
            if (page.ShowBranchNote) list.Add(new(g, "Branch notes", page.BranchNoteLabel, () => { page.SelectedTab = ProjectPageViewModel.NotesTab; page.OpenBranchNoteCommand.Execute(null); }, 83));
            foreach (var s in page.Scripts.Scripts)
                list.Add(new("Run script", s.Name, $"{s.Command} · {s.FolderLabel}", () => s.RunCommand.Execute(null), 92));
        }

        // Every visible project, most recently used first.
        var projects = _shell.RecentProjects(int.MaxValue);
        var rank = projects.Count;
        foreach (var p in projects)
        {
            var where = p.Info.HasGit ? $"{p.Customer} · {p.Branch}" : p.Customer;
            list.Add(new("Go to", p.Name, where, () => _shell.OpenProject(p), 50 + rank));
            if (p.Info.HasGit)
                list.Add(new("Git pull", p.Name, p.IsBehind ? $"{p.BehindText} behind · {where}" : where, () => p.PullCommand.Execute(null), (p.IsBehind ? 40 : 20) + rank));
            if (p.HasCommitsToPush)
                list.Add(new("Git push", p.Name, $"{p.PushLabel} · {where}", () => p.PushCommand.Execute(null), 35 + rank));
            if (p.HasSolution)
                list.Add(new("Visual Studio", p.Name, p.Info.Solutions[0], () => p.OpenSolutionCommand.Execute(null), 10 + rank));
            list.Add(new("VS Code", p.Name, p.Info.Workspaces.FirstOrDefault() ?? "folder", () => p.OpenCodeCommand.Execute(null), 10 + rank));
            if (claude)
            {
                list.Add(new("Claude", p.Name, "New session", () => p.ClaudeNewCommand.Execute(null), 10 + rank));
                list.Add(new("Claude", p.Name, "Continue last session", () => p.ClaudeContinueCommand.Execute(null), 5 + rank));
            }
            list.Add(new("Terminal", p.Name, p.Path, () => p.OpenTerminalCommand.Execute(null), 5 + rank));
            list.Add(new("Explorer", p.Name, p.Path, () => p.OpenExplorerCommand.Execute(null), 5 + rank));
            rank--;
        }

        foreach (var a in _shell.Archives)
            list.Add(new("Restore", a.Name, $"{a.Customer} · archived · {a.FileName}", () => a.RestoreCommand.Execute(null), 15));

        const string app = "App";
        list.Add(new(app, "All projects", "Home", () => _shell.GoHomeCommand.Execute(null), 30));
        list.Add(new(app, "Fetch all", "git fetch every repository", () => _shell.FetchAllCommand.Execute(null), 30));
        list.Add(new(app, "Rescan folders", null, () => _shell.RescanCommand.Execute(null), 25));
        list.Add(new(app, "Settings", null, () => _shell.OpenSettingsCommand.Execute(null), 25));
        list.Add(new(app, "Hide to tray", null, () => HideRequested?.Invoke(this, EventArgs.Empty), 20));
        return list;
    }

    /// <summary>The window hides itself to the tray.</summary>
    public event EventHandler? HideRequested;
}
