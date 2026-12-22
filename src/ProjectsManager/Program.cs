using Avalonia;

namespace ProjectsManager;

internal static class Program
{
    // Debug builds in different folders may run side by side (e.g. a test build next to the daily one).
#if DEBUG
    private static readonly string Suffix = "." + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(AppContext.BaseDirectory.ToLowerInvariant())))[..12];
#else
    private const string Suffix = "";
#endif
    private static readonly string MutexName = @"Local\ProjectsManager.SingleInstance" + Suffix;
    internal static readonly string ShowEventName = @"Local\ProjectsManager.Show" + Suffix;
    internal static readonly string QuitEventName = @"Local\ProjectsManager.Quit" + Suffix;

    /// <summary>True when started with --tray (Windows sign-in): start hidden in the tray.</summary>
    public static bool StartInTray { get; private set; }

    [STAThread]
    public static int Main(string[] args)
    {
        StartInTray = args.Contains("--tray", StringComparer.OrdinalIgnoreCase);

        if (args.Contains("--quit", StringComparer.OrdinalIgnoreCase)) return QuitRunningInstance();

        using var mutex = new Mutex(initiallyOwned: true, MutexName, out var isFirst);
        if (!isFirst)
        {
            // Already running: ask that instance to show its window, then leave.
            try
            {
                using var show = EventWaitHandle.OpenExisting(ShowEventName);
                show.Set();
            }
            catch (WaitHandleCannotBeOpenedException) { /* the other instance is still starting */ }
            return 0;
        }

        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, Avalonia.Controls.ShutdownMode.OnExplicitShutdown);
    }

    /// <summary>
    /// --quit (used by the installer): ask the running instance to save and exit, and wait until it has.
    /// Exit code 0 when nothing is running any more, 1 when it did not stop within 15 seconds.
    /// </summary>
    private static int QuitRunningInstance()
    {
        try
        {
            using var quit = EventWaitHandle.OpenExisting(QuitEventName);
            quit.Set();
        }
        catch (WaitHandleCannotBeOpenedException) { return 0; }   // not running

        using var mutex = new Mutex(false, MutexName);
        try
        {
            if (!mutex.WaitOne(TimeSpan.FromSeconds(15))) return 1;
            mutex.ReleaseMutex();
        }
        catch (AbandonedMutexException) { /* it exited without releasing: also gone */ }
        return 0;
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
