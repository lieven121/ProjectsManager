using System.Diagnostics;
using ProjectsManager.Core;

namespace ProjectsManager.Tests;

public class GitServiceTests
{
    [Fact]
    public void Parses_porcelain_v2_status()
    {
        var s = GitService.ParseStatus("""
            # branch.oid 0123456789abcdef
            # branch.head feature/scheduling
            # branch.upstream origin/feature/scheduling
            # branch.ab +2 -3
            1 .M N... 100644 100644 100644 abc abc src/a.cs
            ? new.txt
            """);
        Assert.Equal("feature/scheduling", s.Branch);
        Assert.Equal("origin/feature/scheduling", s.Upstream);
        Assert.Equal(2, s.Ahead);
        Assert.Equal(3, s.Behind);
        Assert.Equal(2, s.Changes);
        Assert.True(s.IsBehind);
    }

    [Theory]
    [InlineData("ahead 1, behind 2", 1, 2, false)]
    [InlineData("behind 5", 0, 5, false)]
    [InlineData("gone", 0, 0, true)]
    [InlineData("", 0, 0, false)]
    public void Parses_branch_tracking(string track, int ahead, int behind, bool gone)
    {
        Assert.Equal((ahead, behind, gone), GitService.ParseTrack(track));
    }

    /// <summary>End to end against real git: a clone that falls behind, sees incoming commits, pulls and checks out a remote branch.</summary>
    [Fact]
    public async Task Detects_behind_and_pulls()
    {
        using var t = new TempDir();
        var origin = t.Dir("origin");
        var work = t.Path + "\\work";
        var other = t.Path + "\\other";

        Git(origin, "init", "-q", "--bare", "-b", "main");
        Git(t.Path, "clone", "-q", origin, other);
        Git(other, "switch", "-q", "-c", "main");
        File.WriteAllText(Path.Combine(other, "a.txt"), "1");
        Git(other, "add", ".");
        Git(other, "commit", "-q", "-m", "first");
        Git(other, "push", "-q", "-u", "origin", "main");
        Git(t.Path, "clone", "-q", origin, work);

        File.WriteAllText(Path.Combine(other, "b.txt"), "2");
        Git(other, "add", ".");
        Git(other, "commit", "-q", "-m", "second");
        Git(other, "push", "-q", "origin", "main");
        Git(other, "push", "-q", "origin", "main:feature/x");

        Assert.Equal(0, (await GitService.GetStatusAsync(work)).Behind);
        Assert.True((await GitService.FetchAsync(work)).Success);

        var status = await GitService.GetStatusAsync(work);
        Assert.Equal("main", status.Branch);
        Assert.Equal(1, status.Behind);
        var incoming = Assert.Single(await GitService.GetIncomingAsync(work));
        Assert.Equal("second", incoming.Subject);

        var branches = await GitService.GetBranchesAsync(work);
        Assert.Contains(branches, b => b is { Name: "main", IsCurrent: true, Behind: 1 });
        var remote = Assert.Single(branches, b => b.IsRemoteOnly);
        Assert.Equal("origin/feature/x", remote.Name);

        Assert.True((await GitService.PullAsync(work)).Success);
        Assert.Equal(0, (await GitService.GetStatusAsync(work)).Behind);

        Assert.True((await GitService.CheckoutAsync(work, remote)).Success);
        Assert.Equal("feature/x", (await GitService.GetStatusAsync(work)).Branch);

        Assert.False((await GitService.CreateBranchAsync(work, "bad name..")).Success);
        Assert.True((await GitService.CreateBranchAsync(work, "feature/new")).Success);
    }

    private static void Git(string dir, params string[] args)
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = dir, RedirectStandardError = true, RedirectStandardOutput = true };
        psi.Environment["GIT_AUTHOR_NAME"] = psi.Environment["GIT_COMMITTER_NAME"] = "Test";
        psi.Environment["GIT_AUTHOR_EMAIL"] = psi.Environment["GIT_COMMITTER_EMAIL"] = "test@example.invalid";
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var err = p.StandardError.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, $"git {string.Join(' ', args)} failed: {err}");
    }
}
