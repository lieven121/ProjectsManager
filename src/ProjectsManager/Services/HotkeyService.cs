using System.Runtime.InteropServices;

namespace ProjectsManager.Services;

/// <summary>A system-wide hotkey (RegisterHotKey) delivered to a window's message loop.</summary>
public static partial class HotkeyService
{
    public const int WmHotkey = 0x0312;
    public const int HotkeyId = 0x5050;

    private const uint ModAlt = 0x1, ModControl = 0x2, ModShift = 0x4, ModWin = 0x8, ModNoRepeat = 0x4000;

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnregisterHotKey(IntPtr hWnd, int id);

    [LibraryImport("user32.dll")]
    private static partial IntPtr SetFocus(IntPtr hWnd);

    /// <summary>Takes Win32 keyboard focus back from a child window (the WebView2 editor).</summary>
    public static void FocusWindow(IntPtr hwnd)
    {
        if (hwnd != IntPtr.Zero) SetFocus(hwnd);
    }

    /// <summary>Registers e.g. "Ctrl+Alt+P". Returns an error text, or null on success.</summary>
    public static string? Register(IntPtr hwnd, string? text)
    {
        UnregisterHotKey(hwnd, HotkeyId);
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (!TryParse(text, out var mods, out var vk)) return $"Could not read the hotkey '{text}'. Use a form like Ctrl+Alt+P.";
        return RegisterHotKey(hwnd, HotkeyId, mods | ModNoRepeat, vk) ? null : $"The hotkey {text} is already used by another program.";
    }

    public static void Unregister(IntPtr hwnd) => UnregisterHotKey(hwnd, HotkeyId);

    internal static bool TryParse(string text, out uint mods, out uint vk)
    {
        mods = 0;
        vk = 0;
        foreach (var raw in text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (raw.ToLowerInvariant())
            {
                case "ctrl" or "control": mods |= ModControl; break;
                case "alt": mods |= ModAlt; break;
                case "shift": mods |= ModShift; break;
                case "win" or "windows": mods |= ModWin; break;
                default:
                    var k = raw.ToUpperInvariant();
                    if (k.Length == 1 && char.IsAsciiLetterOrDigit(k[0])) vk = k[0];
                    else if (k.StartsWith('F') && int.TryParse(k[1..], out var f) && f is >= 1 and <= 24) vk = (uint)(0x70 + f - 1);
                    else if (k == "SPACE") vk = 0x20;
                    else return false;
                    break;
            }
        }
        return vk != 0 && mods != 0;
    }
}
