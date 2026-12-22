using System.Diagnostics;

namespace ProjectsManager.Tests;

/// <summary>Runs git for test setup with a fixed identity.</summary>
internal static class GitTestRepo
{
    public static string Git(string dir, params string[] args)
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = dir, RedirectStandardError = true, RedirectStandardOutput = true };
        psi.Environment["GIT_AUTHOR_NAME"] = psi.Environment["GIT_COMMITTER_NAME"] = "Test";
        psi.Environment["GIT_AUTHOR_EMAIL"] = psi.Environment["GIT_COMMITTER_EMAIL"] = "test@example.invalid";
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEnd();
        var err = p.StandardError.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, $"git {string.Join(' ', args)} failed: {err}");
        return output;
    }

    /// <summary>A bare origin plus a clone with one commit on <paramref name="branch"/>, pushed.</summary>
    public static (string Origin, string Work) Create(TempDir t, string branch = "master")
    {
        var origin = t.Dir("origin.git");
        Git(origin, "init", "-q", "--bare", "-b", branch);
        var work = Path.Combine(t.Path, "work");
        Git(t.Path, "clone", "-q", origin, work);
        Git(work, "switch", "-q", "-c", branch);
        File.WriteAllText(Path.Combine(work, "readme.txt"), "start");
        Commit(work, "Initial commit");
        Git(work, "push", "-q", "-u", "origin", branch);
        return (origin, work);
    }

    public static void Commit(string work, string message)
    {
        Git(work, "add", "-A");
        Git(work, "commit", "-q", "-m", message);
    }
}
