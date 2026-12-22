using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ProjectsManager.ViewModels;

public sealed partial class HomeViewModel(MainWindowViewModel shell) : ObservableObject
{
    public MainWindowViewModel Shell { get; } = shell;

    public ObservableCollection<ProjectItemViewModel> Cards { get; } = [];

    /// <summary>Archived projects matching the search.</summary>
    public ObservableCollection<ArchiveItemViewModel> Archives { get; } = [];

    public bool HasArchives => Archives.Count > 0;
    public string ArchivesHeader => $"Archived projects ({Archives.Count})";

    [ObservableProperty]
    public partial string Summary { get; set; } = "Scanning…";

    public void Refresh()
    {
        var q = Shell.SearchText.Trim();
        var list = Shell.Projects
            .Where(p => !p.Override.Hidden)
            .Where(p => q.Length == 0 || p.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || p.Customer.Contains(q, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(p => p.Favorite)
            .ThenBy(p => p.Customer, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        Cards.Clear();
        foreach (var p in list) Cards.Add(p);

        Archives.Clear();
        foreach (var a in Shell.Archives.Where(a => a.Matches(q))) Archives.Add(a);
        OnPropertyChanged(nameof(HasArchives));
        OnPropertyChanged(nameof(ArchivesHeader));
        RefreshSummary();
    }

    public void RefreshSummary()
    {
        var all = Shell.Projects.Where(p => !p.Override.Hidden).ToList();
        if (all.Count == 0)
        {
            Summary = Shell.IsScanning ? "Scanning…" : "No projects found. Add a root folder in Settings.";
            return;
        }
        var behind = all.Count(p => p.IsBehind);
        var dirty = all.Count(p => p.HasChanges);
        Summary = $"{all.Count} projects · {behind} behind their remote · {dirty} with uncommitted changes";
    }
}
