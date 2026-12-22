using System.Diagnostics;

namespace ProjectsManager.Core;

/// <summary>Starts outside programs: Visual Studio, VS Code, Explorer, terminals and Claude Code.</summary>
public static class Launcher
{
    /// <summary>Opens a file with its default program (a .slnx opens in Visual Studio).</summary>
    public static void OpenWithDefault(string path) =>
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();

    public static void OpenInExplorer(string path) =>
        Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { path }, UseShellExecute = false })?.Dispose();

    public static void OpenUrl(string url) =>
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();

    /// <summary>Opens a folder or a .code-workspace in VS Code.</summary>
    public static void OpenInCode(string target, string codeCommand = "code")
    {
        var exe = FindCode(codeCommand);
        var dir = Directory.Exists(target) ? target : Path.GetDirectoryName(target)!;
        if (exe.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase))
        {
            // code.cmd is a batch file; run it through cmd without a visible window.
            var psi = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = dir };
            psi.ArgumentList.Add("/c");
            psi.ArgumentList.Add(exe);
            psi.ArgumentList.Add(target);
            Process.Start(psi)?.Dispose();
        }
        else
        {
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = dir };
            psi.ArgumentList.Add(target);
            Process.Start(psi)?.Dispose();
        }
    }

    /// <summary>Opens a terminal in the folder, optionally running a command that stays open.</summary>
    public static void OpenTerminal(string folder, string? command = null, string? title = null)
    {
        var wt = FindOnPath("wt.exe");
        if (wt != null)
        {
            var psi = new ProcessStartInfo(wt) { UseShellExecute = false };
            if (title != null) { psi.ArgumentList.Add("--title"); psi.ArgumentList.Add(title); }
            psi.ArgumentList.Add("-d");
            psi.ArgumentList.Add(folder);
            if (command != null)
            {
                // Run inside PowerShell so the tab stays usable after the command ends.
                psi.ArgumentList.Add(FindOnPath("pwsh.exe") ?? "powershell.exe");
                psi.ArgumentList.Add("-NoExit");
                psi.ArgumentList.Add("-Command");
                // wt splits its command line into tabs at ';'; escape it so "a; b" stays one command.
                psi.ArgumentList.Add(command.Replace(";", "\\;"));
            }
            Process.Start(psi)?.Dispose();
            return;
        }

        var cmd = new ProcessStartInfo("cmd.exe") { UseShellExecute = true, WorkingDirectory = folder };
        cmd.Arguments = command == null ? "/k" : "/k " + command;
        Process.Start(cmd)?.Dispose();
    }

    public static void StartClaude(string folder, string claudeCommand, string? args, string title) =>
        OpenTerminal(folder, string.IsNullOrWhiteSpace(args) ? claudeCommand : $"{claudeCommand} {args}", title);

    public static string FindCode(string codeCommand)
    {
        if (Path.IsPathRooted(codeCommand) && File.Exists(codeCommand)) return codeCommand;
        var onPath = FindOnPath(codeCommand + ".cmd") ?? FindOnPath(codeCommand + ".exe");
        if (onPath != null) return onPath;
        var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs", "Microsoft VS Code", "bin", "code.cmd");
        return File.Exists(local) ? local : codeCommand;
    }

    public static string? FindOnPath(string fileName)
    {
        var paths = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        foreach (var p in paths)
        {
            try
            {
                var full = Path.Combine(p.Trim('"'), fileName);
                if (File.Exists(full)) return full;
            }
            catch (ArgumentException) { /* bad PATH entry */ }
        }
        return null;
    }
}
