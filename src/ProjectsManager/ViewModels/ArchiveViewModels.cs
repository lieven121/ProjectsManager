using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ProjectsManager.Core;

namespace ProjectsManager.ViewModels;

/// <summary>One zip in the archive folder, as listed on the home screen and in the palette.</summary>
public sealed partial class ArchiveItemViewModel(MainWindowViewModel shell, ArchiveEntry entry) : ObservableObject
{
    public ArchiveEntry Entry { get; } = entry;
    public string Name => Entry.Meta.Project;
    public string Customer => Entry.Meta.Customer;
    public string FileName => System.IO.Path.GetFileName(Entry.ZipPath);
    public string Target => ArchiveService.RestoreTarget(Entry, shell.Settings);

    public string Details => string.Join(" · ", new[]
    {
        "Archived " + Entry.Meta.ArchivedAt.LocalDateTime.ToString("d MMM yyyy"),
        $"{Entry.Meta.Files:N0} files",
        ArchiveService.FormatBytes(Entry.ZipBytes) + " zip",
        Entry.Meta.Branch,
    }.Where(s => !string.IsNullOrEmpty(s)));

    public string RestoreTip => "Unzip to " + Target;

    public bool Matches(string q) => q.Length == 0
        || Name.Contains(q, StringComparison.OrdinalIgnoreCase)
        || Customer.Contains(q, StringComparison.OrdinalIgnoreCase);

    [RelayCommand]
    private Task Restore() => shell.RestoreArchiveAsync(this);

    [RelayCommand]
    private void ShowInExplorer()
    {
        try { System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{Entry.ZipPath}\""); }
        catch (Exception e) { shell.Notify("Could not open Explorer: " + e.Message, error: true); }
    }
}

/// <summary>The "Archive project" section of the project settings tab: plan, confirm, go.</summary>
public sealed partial class ProjectArchiveViewModel(MainWindowViewModel shell, ProjectItemViewModel item) : ObservableObject
{
    private CancellationTokenSource? _planCts;

    public ProjectItemViewModel Item { get; } = item;

    public string ArchiveFolder => ArchiveService.ResolveFolder(shell.Settings);
    public string ZipPath => System.IO.Path.Combine(ArchiveFolder, ArchiveService.ZipName(Item.Customer, Item.Info.Name));
    public string Intro => $"Zips the project to {ZipPath} and deletes the folder. Folders that can be rebuilt (node_modules, bin, obj, …) are left out. Notes, settings and Claude sessions stay. Restore it from the home screen.";

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasPlan))]
    public partial ArchivePlan? Plan { get; private set; }

    [ObservableProperty]
    public partial bool IsPlanning { get; private set; }

    public bool HasPlan => Plan != null;

    public string PlanSummary => Plan == null ? "" :
        $"{Plan.Files.Count:N0} files ({ArchiveService.FormatBytes(Plan.Bytes)}) go in the zip, then {Item.Path} is deleted.";

    public ObservableCollection<string> SkippedLines { get; } = [];
    public bool HasSkipped => SkippedLines.Count > 0;
    public string SkippedHeader => Plan == null ? "" : $"Left out: {ArchiveService.FormatBytes(Plan.SkippedBytes)} that can be rebuilt";

    public ObservableCollection<string> Warnings { get; } = [];
    public bool HasWarnings => Warnings.Count > 0;

    [RelayCommand]
    private async Task Prepare()
    {
        _planCts?.Cancel();
        _planCts = new CancellationTokenSource();
        var ct = _planCts.Token;
        IsPlanning = true;
        Plan = null;
        try
        {
            if (Item.Info.HasGit) await Item.RefreshGitAsync();
            var plan = await ArchiveService.PlanAsync(Item.Path, shell.Settings.ArchiveExcludedFolders, ct);
            if (ct.IsCancellationRequested) return;

            SkippedLines.Clear();
            foreach (var s in plan.Skipped.OrderByDescending(s => s.Bytes).Take(12))
                SkippedLines.Add($"{s.RelativePath}  ·  {ArchiveService.FormatBytes(s.Bytes)}");
            if (plan.Skipped.Count > 12) SkippedLines.Add($"… and {plan.Skipped.Count - 12} more folders");

            Warnings.Clear();
            if (Item.Git.Changes > 0) Warnings.Add($"{Item.Git.Changes} uncommitted change{(Item.Git.Changes == 1 ? "" : "s")}. They are kept in the zip, but not on the remote.");
            if (Item.Git.Ahead > 0) Warnings.Add($"{Item.Git.Ahead} commit{(Item.Git.Ahead == 1 ? "" : "s")} not pushed. They are kept in the zip (with .git), but not on the remote.");
            if (Item.Info.HasGit && Item.Git.Branch != null && Item.Git.Upstream == null) Warnings.Add($"Branch {Item.Git.Branch} has no remote branch.");
            if (plan.Links.Count > 0) Warnings.Add($"Folder links are not archived (only the link is removed): {string.Join(", ", plan.Links.Take(5))}{(plan.Links.Count > 5 ? ", …" : "")}");

            Plan = plan;
            OnPropertyChanged(nameof(PlanSummary));
            OnPropertyChanged(nameof(HasSkipped));
            OnPropertyChanged(nameof(SkippedHeader));
            OnPropertyChanged(nameof(HasWarnings));
            OnPropertyChanged(nameof(ZipPath));
            OnPropertyChanged(nameof(Intro));
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            shell.Notify("Could not look at the project folder: " + e.Message, error: true);
        }
        finally
        {
            if (!ct.IsCancellationRequested) IsPlanning = false;
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        _planCts?.Cancel();
        IsPlanning = false;
        Plan = null;
    }

    [RelayCommand]
    private async Task Archive()
    {
        if (Plan is not { } plan) return;
        Plan = null;
        await shell.ArchiveProjectAsync(Item, plan);
    }
}
