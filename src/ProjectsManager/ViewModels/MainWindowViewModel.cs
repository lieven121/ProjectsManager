using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ProjectsManager.Core;
using ProjectsManager.Core.Models;

namespace ProjectsManager.ViewModels;

public sealed record SidebarGroup(string Label, IReadOnlyList<ProjectItemViewModel> Items);

public sealed partial class MainWindowViewModel : ObservableObject
{
    private readonly SettingsStore _store;
    private readonly DispatcherTimer _toastTimer;
    private readonly DispatcherTimer _fetchTimer;
    private int _scanVersion;

    public MainWindowViewModel(SettingsStore store)
    {
        _store = store;
        Settings = store.Load();
        Home = new HomeViewModel(this);
        CurrentPage = Home;
        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); Toast = null; };
        _fetchTimer = new DispatcherTimer();
        _fetchTimer.Tick += async (_, _) => await FetchAllAsync(silent: true);
        ApplyFetchInterval();
    }

    public AppSettings Settings { get; private set; }
    public ObservableCollection<ProjectItemViewModel> Projects { get; } = [];
    public ObservableCollection<SidebarGroup> Groups { get; } = [];
    public HomeViewModel Home { get; }

    /// <summary>Raised when projects fall behind or catch up, so the tray can update.</summary>
    public event EventHandler? GitStateChanged;

    [ObservableProperty]
    public partial object CurrentPage { get; set; }

    [ObservableProperty]
    public partial string SearchText { get; set; } = "";

    [ObservableProperty]
    public partial string? Toast { get; set; }

    [ObservableProperty]
    public partial bool ToastIsError { get; set; }

    [ObservableProperty]
    public partial bool ToastIsWarning { get; set; }

    [ObservableProperty]
    public partial bool IsScanning { get; set; }

    [ObservableProperty]
    public partial bool IsFetching { get; set; }

    public bool IsHome => CurrentPage is HomeViewModel;
    public int BehindCount => Projects.Count(p => p.IsBehind);
    public bool AnyBehind => BehindCount > 0;
    public string BehindLabel => $"{BehindCount} behind";

    partial void OnSearchTextChanged(string value) => RebuildSidebar();

    partial void OnCurrentPageChanged(object oldValue, object newValue)
    {
        if (oldValue is ProjectPageViewModel old && !ReferenceEquals(old, newValue)) old.Leave();
        foreach (var p in Projects) p.IsSelected = newValue is ProjectPageViewModel page && ReferenceEquals(page.Item, p);
        OnPropertyChanged(nameof(IsHome));
    }

    public void SaveSettings()
    {
        try { _store.Save(Settings); }
        catch (Exception e) { Notify("Could not save settings: " + e.Message, error: true); }
    }

    public void Notify(string message, bool error = false, bool warning = false)
    {
        Toast = message;
        ToastIsError = error;
        ToastIsWarning = warning && !error;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    [RelayCommand]
    private void DismissToast() => Toast = null;

    public async Task InitializeAsync()
    {
        await RescanAsync(notify: false);
        await FetchAllAsync(silent: true);
    }

    [RelayCommand]
    private Task Rescan() => RescanAsync(notify: true);

    public async Task RescanAsync(bool notify)
    {
        var version = ++_scanVersion;
        IsScanning = true;
        try
        {
            var settings = Settings;
            var found = await Task.Run(() => ProjectScanner.Scan(settings));
            if (version != _scanVersion) return;

            var existing = Projects.ToDictionary(p => p.Path, StringComparer.OrdinalIgnoreCase);
            var before = existing.Count;
            var added = 0;
            Projects.Clear();
            foreach (var info in found)
            {
                if (existing.TryGetValue(info.Path, out var vm)) vm.UpdateInfo(info);
                else { vm = new ProjectItemViewModel(this, info); added++; }
                Projects.Add(vm);
            }
            var removed = before + added - Projects.Count;
            RebuildSidebar();
            Home.Refresh();

            // Counts and git status load in the background.
            _ = Task.Run(() => { foreach (var p in Projects.ToList()) Dispatcher.UIThread.Post(p.RefreshLocalCounts); });
            await RefreshAllGitAsync(fetch: false);

            if (notify) Notify($"Found {Projects.Count} projects in {Settings.RootFolders.Count} root folder{(Settings.RootFolders.Count == 1 ? "" : "s")} · {added} new · {Math.Max(0, removed)} removed.");
        }
        catch (Exception e)
        {
            Notify("Scan failed: " + e.Message, error: true);
        }
        finally
        {
            IsScanning = false;
        }
    }

    [RelayCommand]
    private Task FetchAll() => FetchAllAsync(silent: false);

    public async Task FetchAllAsync(bool silent)
    {
        if (IsFetching) return;
        IsFetching = true;
        var behindBefore = Projects.Where(p => p.IsBehind).Select(p => p.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        try
        {
            await RefreshAllGitAsync(fetch: true);
            var newlyBehind = Projects.Where(p => p.IsBehind && !behindBefore.Contains(p.Path)).ToList();
            if (!silent || newlyBehind.Count > 0)
            {
                var msg = BehindCount == 0 ? "Fetched all repositories. Everything is up to date."
                    : $"Fetched all repositories. Behind: {string.Join(", ", Projects.Where(p => p.IsBehind).Select(p => $"{p.Name} ↓{p.Git.Behind}"))}.";
                Notify(msg, warning: BehindCount > 0);
            }
        }
        finally
        {
            IsFetching = false;
        }
    }

    private async Task RefreshAllGitAsync(bool fetch)
    {
        using var gate = new SemaphoreSlim(4);
        var tasks = Projects.Where(p => p.Info.HasGit).ToList().Select(async p =>
        {
            await gate.WaitAsync();
            try { await p.RefreshGitAsync(fetch); }
            catch (Exception) { /* one broken repo should not stop the others */ }
            finally { gate.Release(); }
        });
        await Task.WhenAll(tasks);
        OnGitChanged();
    }

    public void OnGitChanged()
    {
        OnPropertyChanged(nameof(BehindCount));
        OnPropertyChanged(nameof(AnyBehind));
        OnPropertyChanged(nameof(BehindLabel));
        Home.RefreshSummary();
        GitStateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ApplyFetchInterval()
    {
        _fetchTimer.Stop();
        if (Settings.AutoFetchMinutes > 0)
        {
            _fetchTimer.Interval = TimeSpan.FromMinutes(Settings.AutoFetchMinutes);
            _fetchTimer.Start();
        }
    }

    public void RebuildSidebar()
    {
        var q = SearchText.Trim();
        bool Match(ProjectItemViewModel p) => q.Length == 0
            || p.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
            || p.Customer.Contains(q, StringComparison.OrdinalIgnoreCase);

        var visible = Projects.Where(p => !p.Override.Hidden && Match(p)).ToList();
        Groups.Clear();
        var favorites = visible.Where(p => p.Favorite).OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
        if (favorites.Count > 0) Groups.Add(new SidebarGroup("Favorites", favorites));
        foreach (var g in visible.Where(p => !p.Favorite).GroupBy(p => p.Customer, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
            Groups.Add(new SidebarGroup(g.Key, g.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList()));
        Home.Refresh();
    }

    /// <summary>Pinned projects first, then the most recently opened: for the tray menu.</summary>
    public IReadOnlyList<ProjectItemViewModel> RecentProjects(int count) =>
        Projects.Where(p => !p.Override.Hidden)
            .OrderByDescending(p => p.Favorite)
            .ThenByDescending(p => p.Override.LastOpened ?? DateTimeOffset.MinValue)
            .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Take(count).ToList();

    public void MarkOpened(ProjectItemViewModel p)
    {
        p.Override.LastOpened = DateTimeOffset.Now;
        SaveSettings();
        GitStateChanged?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void GoHome() => CurrentPage = Home;

    /// <summary>The Ctrl+P command palette.</summary>
    public CommandPaletteViewModel Palette => _palette ??= new CommandPaletteViewModel(this);
    private CommandPaletteViewModel? _palette;

    [RelayCommand]
    private void OpenPalette() => Palette.Open();

    [RelayCommand]
    private void OpenSettings() => CurrentPage = new SettingsViewModel(this);

    public void OpenProject(ProjectItemViewModel item, int tab = 0)
    {
        if (CurrentPage is ProjectPageViewModel page && ReferenceEquals(page.Item, item))
        {
            page.SelectedTab = tab;
            return;
        }
        CurrentPage = new ProjectPageViewModel(this, item) { SelectedTab = tab };
        MarkOpened(item);
    }

    public void ReplaceSettings(AppSettings settings)
    {
        Settings = settings;
        SaveSettings();
        ApplyFetchInterval();
    }
}
