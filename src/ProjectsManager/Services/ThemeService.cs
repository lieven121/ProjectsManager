using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
using ProjectsManager.Core.Models;

namespace ProjectsManager.Services;

/// <summary>Applies the theme setting and gives code access to the current theme's brushes.</summary>
public static class ThemeService
{
    private static bool _hooked;

    /// <summary>Raised when the effective theme changes (setting changed, or Windows switched with "System").</summary>
    public static event EventHandler? Changed;

    public static void Apply(AppTheme theme)
    {
        var app = Application.Current;
        if (app == null) return;
        if (!_hooked)
        {
            app.ActualThemeVariantChanged += (_, _) => Changed?.Invoke(null, EventArgs.Empty);
            _hooked = true;
        }
        app.RequestedThemeVariant = theme switch
        {
            AppTheme.Light => ThemeVariant.Light,
            AppTheme.Dark => ThemeVariant.Dark,
            _ => ThemeVariant.Default, // follows Windows
        };
    }

    public static bool IsDark => Application.Current?.ActualThemeVariant != ThemeVariant.Light;

    public static IBrush Brush(string key)
    {
        var app = Application.Current;
        if (app != null && app.TryGetResource(key, app.ActualThemeVariant, out var value) && value is IBrush b) return b;
        return Brushes.Gray;
    }
}
