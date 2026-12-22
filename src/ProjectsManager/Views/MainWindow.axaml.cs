using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ProjectsManager.Core.Models;
using ProjectsManager.Services;
using ProjectsManager.ViewModels;

namespace ProjectsManager.Views;

public partial class MainWindow : Window
{
    private IntPtr _hwnd;

    public MainWindow()
    {
        InitializeComponent();
        SettingsViewModel.HotkeyChanged += (_, _) => RegisterHotkey();
        // Tunnel, so Ctrl+P works even when a text box has focus.
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        Controls.MarkdownEditor.PaletteRequested += (_, _) => Dispatcher.UIThread.Post(() => OpenPalette(toggle: false));
    }

    private MainWindowViewModel Vm => (MainWindowViewModel)DataContext!;

    /// <summary>Set by the app when Quit is chosen, so closing really closes.</summary>
    public bool AllowClose { get; set; }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (_hwnd != IntPtr.Zero) return;
        _hwnd = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (_hwnd == IntPtr.Zero) return;
        Win32Properties.AddWndProcHookCallback(this, WndProc);
        RegisterHotkey();
    }

    private void RegisterHotkey()
    {
        if (_hwnd == IntPtr.Zero || DataContext is not MainWindowViewModel vm) return;
        var error = HotkeyService.Register(_hwnd, vm.Settings.Hotkey);
        if (error != null) vm.Notify(error, error: true);
    }

    private IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == HotkeyService.WmHotkey && wParam == HotkeyService.HotkeyId)
        {
            handled = true;
            if (IsVisible && IsActive && WindowState != WindowState.Minimized) HideToTray();
            else App.ShowMainWindow();
        }
        return IntPtr.Zero;
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (AllowClose) return;
        switch (Vm.Settings.CloseAction)
        {
            case CloseAction.HideToTray:
                e.Cancel = true;
                HideToTray();
                break;
            case CloseAction.MinimizeToTaskbar:
                e.Cancel = true;
                WindowState = WindowState.Minimized;
                break;
            default:
                e.Cancel = true;
                App.Quit();
                break;
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WindowStateProperty && WindowState == WindowState.Minimized
            && DataContext is MainWindowViewModel { Settings.CloseAction: CloseAction.HideToTray })
        {
            HideToTray();
        }
    }

    public void HideToTray()
    {
        // Save the open note before disappearing.
        if (Vm.CurrentPage is ProjectPageViewModel page) page.Flush();
        Hide();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
    }

    private void HideToTray_Click(object? sender, RoutedEventArgs e) => HideToTray();

    protected override void OnClosed(EventArgs e)
    {
        if (_hwnd != IntPtr.Zero) HotkeyService.Unregister(_hwnd);
        base.OnClosed(e);
    }

    // ---- Ctrl+P command palette ----

    private bool _paletteHooked;

    private DateTime _paletteOpenedAt;

    /// <param name="toggle">Ctrl+P again closes it; the editor's request only opens.</param>
    private void OpenPalette(bool toggle = true)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (!_paletteHooked)
        {
            vm.Palette.HideRequested += (_, _) => HideToTray();
            _paletteHooked = true;
        }
        // The same Ctrl+P can arrive twice (forwarded by the editor and seen by the window): ignore the echo.
        if (DateTime.UtcNow - _paletteOpenedAt < TimeSpan.FromMilliseconds(400)) return;
        if (vm.Palette.IsOpen) { if (toggle) vm.Palette.Close(); return; }
        _paletteOpenedAt = DateTime.UtcNow;
        // The editor (a native child window) may hold the keyboard; give it back to the app window.
        HotkeyService.FocusWindow(_hwnd);
        vm.Palette.Open();
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.P && e.KeyModifiers == KeyModifiers.Control)
        {
            e.Handled = true;
            OpenPalette();
        }
    }

    private void Palette_Opened(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(() => { PaletteBox.Focus(); PaletteBox.SelectAll(); }, DispatcherPriority.Input);

    private void PaletteBox_KeyDown(object? sender, KeyEventArgs e)
    {
        var p = Vm.Palette;
        switch (e.Key)
        {
            case Key.Down: p.Move(1); break;
            case Key.Up: p.Move(-1); break;
            case Key.PageDown: p.Move(8); break;
            case Key.PageUp: p.Move(-8); break;
            case Key.Enter: p.Execute(); break;
            case Key.Escape: p.Close(); break;
            case Key.P when e.KeyModifiers == KeyModifiers.Control: p.Close(); break;
            default: return;
        }
        e.Handled = true;
        if (p.Selected != null) PaletteList.ScrollIntoView(p.Selected);
    }

    private void PaletteList_Tapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Control c && c.DataContext is PaletteCommand cmd) Vm.Palette.Execute(cmd);
    }
}
