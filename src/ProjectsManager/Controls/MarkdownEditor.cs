using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;

namespace ProjectsManager.Controls;

/// <summary>
/// The Milkdown WYSIWYG editor (EditorAssets/index.html) inside a native WebView2.
/// Messages from the page are JSON: ready, dirty, changed, save, upload, openLink.
/// </summary>
public sealed class MarkdownEditor : ContentControl
{
    private readonly NativeWebView _web;
    private bool _ready;
    private (string Markdown, string BaseUrl)? _pending;

    public MarkdownEditor()
    {
        _web = new NativeWebView { Background = Services.ThemeService.Brush("EditorBg") };
        _web.EnvironmentRequested += OnEnvironmentRequested;
        _web.WebMessageReceived += OnWebMessage;
        _web.NavigationStarted += OnNavigationStarted;
        _web.NewWindowRequested += OnNewWindowRequested;
        _web.AdapterCreated += (_, _) => Dispatcher.UIThread.Post(Navigate);
        Content = _web;
        AttachedToVisualTree += (_, _) => Services.ThemeService.Changed += OnThemeChanged;
        DetachedFromVisualTree += (_, _) => Services.ThemeService.Changed -= OnThemeChanged;
    }

    /// <summary>The editor page is loaded and can take a note. Raised again if the web view is recreated.</summary>
    public event EventHandler? Ready;
    /// <summary>Ctrl+P was pressed inside the editor (WebView2 keeps the keys, so the page forwards it).</summary>
    public static event EventHandler? PaletteRequested;

    public event EventHandler? Dirty;
    public event EventHandler<string>? MarkdownChanged;
    public event EventHandler<string>? SaveRequested;
    /// <summary>An image was pasted or dropped; the handler stores it and returns the relative path.</summary>
    public Func<string, byte[], string>? SaveImage { get; set; }

    private static string EditorPage => Path.Combine(AppContext.BaseDirectory, "EditorAssets", "index.html");

    private void Navigate()
    {
        _ready = false;
        _web.Navigate(new Uri(EditorPage));
    }

    /// <summary>Shows a note. Image paths are resolved against the notes folder.</summary>
    public void Show(string markdown, string notesFolder)
    {
        var baseUrl = new Uri(notesFolder.TrimEnd('\\') + "\\").AbsoluteUri;
        _pending = (markdown, baseUrl);
        if (_ready) _ = FlushAsync();
    }

    private async Task FlushAsync()
    {
        if (_pending is not { } p) return;
        _pending = null;
        try
        {
            await _web.InvokeScript($"window.pm.load({JsonSerializer.Serialize(p.Markdown)}, {JsonSerializer.Serialize(p.BaseUrl)})");
        }
        catch (Exception)
        {
            // Not ready after all (the page reloaded): keep it for the next ready message.
            _pending ??= p;
        }
    }


    private void OnThemeChanged(object? sender, EventArgs e)
    {
        _web.Background = Services.ThemeService.Brush("EditorBg");
        _ = ApplyThemeAsync();
    }

    private async Task ApplyThemeAsync()
    {
        if (!_ready) return;
        try { await _web.InvokeScript($"window.pm.setTheme('{(Services.ThemeService.IsDark ? "dark" : "light")}')"); }
        catch (Exception) { /* page is reloading; the next ready message applies it */ }
    }

    /// <summary>Reads the editor's current markdown, for saving before leaving a note.</summary>
    public async Task<string?> GetMarkdownAsync()
    {
        if (!_ready) return null;
        try
        {
            var raw = await _web.InvokeScript("window.pm.getMarkdown()");
            if (raw == null) return null;
            // WebView2 returns script results as JSON.
            return raw.StartsWith('"') ? JsonSerializer.Deserialize<string>(raw) : raw;
        }
        catch (Exception) { return null; }
    }

    private void OnEnvironmentRequested(object? sender, WebViewEnvironmentRequestedEventArgs e)
    {
#if DEBUG
        e.EnableDevTools = true;
#endif
        if (e is WindowsWebView2EnvironmentRequestedEventArgs w)
        {
            // A test run with its own settings file (PROJECTSMANAGER_SETTINGS) also gets its own browser data.
            var custom = Environment.GetEnvironmentVariable("PROJECTSMANAGER_SETTINGS");
            w.UserDataFolder = !string.IsNullOrEmpty(custom)
                ? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(custom))!, "WebView2")
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ProjectsManager", "WebView2");
        }
    }

    private void OnWebMessage(object? sender, WebMessageReceivedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.Body)) return;
        JsonDocument doc;
        try { doc = JsonDocument.Parse(e.Body); }
        catch (JsonException) { return; }
        using (doc)
        {
            var m = doc.RootElement;
            var type = m.TryGetProperty("type", out var t) ? t.GetString() : null;
            switch (type)
            {
                case "ready":
                    _ready = true;
                    _ = ApplyThemeAsync();
                    if (_pending != null) _ = FlushAsync();
                    Ready?.Invoke(this, EventArgs.Empty);
                    break;
                case "palette":
                    PaletteRequested?.Invoke(this, EventArgs.Empty);
                    break;
                case "dirty":
                    Dirty?.Invoke(this, EventArgs.Empty);
                    break;
                case "changed":
                    MarkdownChanged?.Invoke(this, m.GetProperty("markdown").GetString() ?? "");
                    break;
                case "save":
                    SaveRequested?.Invoke(this, m.GetProperty("markdown").GetString() ?? "");
                    break;
                case "upload":
                    HandleUpload(m.GetProperty("id").GetString() ?? "", m.GetProperty("name").GetString() ?? "image.png", m.GetProperty("data").GetString() ?? "");
                    break;
                case "openLink":
                    OpenExternal(m.GetProperty("href").GetString());
                    break;
            }
        }
    }

    private void HandleUpload(string id, string name, string base64)
    {
        string url = "";
        try
        {
            if (SaveImage != null) url = SaveImage(name, Convert.FromBase64String(base64));
        }
        catch (Exception) { url = ""; }
        _ = _web.InvokeScript($"window.pm.uploaded({JsonSerializer.Serialize(id)}, {JsonSerializer.Serialize(url)})");
    }

    private void OnNavigationStarted(object? sender, WebViewNavigationStartingEventArgs e)
    {
        // Only the editor page itself may load inside the view; links go to the browser.
        if (e.Request is { } uri && !(uri.IsFile && string.Equals(uri.LocalPath, EditorPage, StringComparison.OrdinalIgnoreCase))
            && uri.Scheme is "http" or "https" or "mailto" or "file")
        {
            e.Cancel = true;
            OpenExternal(uri.ToString());
        }
    }

    private void OnNewWindowRequested(object? sender, WebViewNewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        OpenExternal(e.Request?.ToString());
    }

    private static void OpenExternal(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri)) return;
        if (uri.Scheme is not ("http" or "https" or "mailto")) return;
        try { Core.Launcher.OpenUrl(uri.ToString()); } catch (Exception) { /* no browser */ }
    }
}
