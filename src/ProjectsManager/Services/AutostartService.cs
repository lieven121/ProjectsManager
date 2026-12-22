using Microsoft.Win32;
using ProjectsManager.Core.Models;

namespace ProjectsManager.Services;

/// <summary>Start with Windows through HKCU\...\Run.</summary>
public static class AutostartService
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "ProjectsManager";

    public static void Apply(StartupMode mode)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true) ?? Registry.CurrentUser.CreateSubKey(RunKey);
        if (mode == StartupMode.DontStart)
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
            return;
        }
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("Cannot find the app's own path.");
        key.SetValue(ValueName, mode == StartupMode.StartInTray ? $"\"{exe}\" --tray" : $"\"{exe}\"");
    }
}
