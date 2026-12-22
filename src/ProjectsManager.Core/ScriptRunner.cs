using System.Diagnostics;
using System.Text;
using ProjectsManager.Core.Models;

namespace ProjectsManager.Core;

public sealed record ScriptResult(int ExitCode, TimeSpan Duration, bool Cancelled)
{
    public bool Success => ExitCode == 0 && !Cancelled;
}

/// <summary>Runs a script inside the app and streams its output.</summary>
public static class ScriptRunner
{
    public static string WorkingDirectory(string projectPath, ScriptDef script) =>
        string.IsNullOrWhiteSpace(script.Cwd) ? projectPath : Path.GetFullPath(Path.Combine(projectPath, script.Cwd));

    /// <param name="onOutput">Called for each output line; the flag is true for stderr. Called on a background thread.</param>
    public static async Task<ScriptResult> RunAsync(string projectPath, ScriptDef script, Action<string, bool> onOutput, CancellationToken ct = default)
    {
        var dir = WorkingDirectory(projectPath, script);
        if (!Directory.Exists(dir)) throw new DirectoryNotFoundException($"Folder not found: {dir}");

        var psi = new ProcessStartInfo("cmd.exe")
        {
            WorkingDirectory = dir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        // /d: skip AutoRun, /s /c: run the rest of the line as written. chcp keeps tool output in UTF-8.
        psi.Arguments = $"/d /s /c \"chcp 65001 >nul & {script.Command}\"";
        psi.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en";
        psi.Environment["NO_COLOR"] = "1";

        var sw = Stopwatch.StartNew();
        using var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
        p.OutputDataReceived += (_, e) => { if (e.Data != null) onOutput(e.Data, false); };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) onOutput(e.Data, true); };
        p.Start();
        p.StandardInput.Close(); // a script waiting for input ends instead of hanging
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();

        try
        {
            await p.WaitForExitAsync(ct);
            p.WaitForExit(); // flush the async output readers
            return new ScriptResult(p.ExitCode, sw.Elapsed, false);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { /* already exited */ }
            return new ScriptResult(-1, sw.Elapsed, true);
        }
    }
}
