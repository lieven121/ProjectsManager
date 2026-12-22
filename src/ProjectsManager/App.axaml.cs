using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Threading;
using ProjectsManager.Core;
using ProjectsManager.ViewModels;
using ProjectsManager.Views;

namespace ProjectsManager;

public partial class App : Application
{
    private static MainWindow? _window;
    private static MainWindowViewModel? _vm;
    private static IClassicDesktopStyleApplicationLifetime? _lifetime;
    private TrayIcon? _tray;
    private WindowIcon? _icon, _iconBehind;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _lifetime = desktop;
            _vm = new MainWindowViewModel(new SettingsStore(SettingsStore.DefaultPath));
            Services.ThemeService.Apply(_vm.Settings.Theme);
            Services.ThemeService.Changed += (_, _) => { foreach (var p in _vm.Projects) p.NotifyThemeChanged(); };
            _window = new MainWindow { DataContext = _vm };

            SetUpTray();
            _vm.GitStateChanged += (_, _) => UpdateTray();
            ListenForSecondInstance();

            if (!Program.StartInTray) _window.Show();
            _ = _vm.InitializeAsync();
        }
        base.OnFrameworkInitializationCompleted();
    }

    public static void ShowMainWindow()
    {
        if (_window == null) return;
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
        _window.Topmost = true;   // bring to front even when another app has focus
        _window.Topmost = false;
    }

    public static void Quit()
    {
        if (_vm?.CurrentPage is ProjectPageViewModel page) page.Leave();
        if (_window != null) _window.AllowClose = true;
        _lifetime?.Shutdown();
    }

    private void SetUpTray()
    {
        _icon = new WindowIcon(AssetLoader.Open(new Uri("avares://ProjectsManager/Assets/app.ico")));
        _iconBehind = new WindowIcon(AssetLoader.Open(new Uri("avares://ProjectsManager/Assets/app-behind.ico")));
        _tray = new TrayIcon { Icon = _icon, ToolTipText = "ProjectsManager", IsVisible = true };
        _tray.Clicked += (_, _) => ShowMainWindow();
        TrayIcon.SetIcons(this, [_tray]);
        UpdateTray();
    }

    private void UpdateTray()
    {
        if (_tray == null || _vm == null) return;
        var behind = _vm.Projects.Where(p => p.IsBehind).ToList();
        _tray.Icon = behind.Count > 0 ? _iconBehind : _icon;
        _tray.ToolTipText = behind.Count == 0
            ? "ProjectsManager · everything up to date"
            : "ProjectsManager · behind: " + string.Join(", ", behind.Take(4).Select(p => $"{p.Name} ↓{p.Git.Behind}")) + (behind.Count > 4 ? "…" : "");

        var menu = new NativeMenu();
        var open = new NativeMenuItem("Open ProjectsManager");
        open.Click += (_, _) => ShowMainWindow();
        menu.Items.Add(open);
        menu.Items.Add(new NativeMenuItemSeparator());

        foreach (var p in _vm.RecentProjects(6))
        {
            var label = p.IsBehind ? $"{p.Name}    ↓{p.Git.Behind}" : p.Name;
            var item = new NativeMenuItem(label);
            var project = p;
            item.Click += (_, _) => { ShowMainWindow(); _vm.OpenProject(project); };
            menu.Items.Add(item);
        }

        menu.Items.Add(new NativeMenuItemSeparator());
        var fetch = new NativeMenuItem("Fetch all now");
        fetch.Click += async (_, _) => await _vm.FetchAllAsync(silent: false);
        menu.Items.Add(fetch);
        var quit = new NativeMenuItem("Quit");
        quit.Click += (_, _) => Quit();
        menu.Items.Add(quit);
        _tray.Menu = menu;
    }

    /// <summary>A second start of the app signals this event; show the window.</summary>
    private static void ListenForSecondInstance()
    {
        var show = new EventWaitHandle(false, EventResetMode.AutoReset, Program.ShowEventName);
        var thread = new Thread(() =>
        {
            while (show.WaitOne()) Dispatcher.UIThread.Post(ShowMainWindow);
        }) { IsBackground = true, Name = "SingleInstanceListener" };
        thread.Start();

        // ProjectsManager.exe --quit (the installer) asks this instance to save and exit.
        var quit = new EventWaitHandle(false, EventResetMode.AutoReset, Program.QuitEventName);
        var quitThread = new Thread(() =>
        {
            if (quit.WaitOne()) Dispatcher.UIThread.Post(Quit);
        }) { IsBackground = true, Name = "QuitListener" };
        quitThread.Start();
    }
}
