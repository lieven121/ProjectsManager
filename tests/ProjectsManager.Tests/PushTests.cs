using ProjectsManager.Core;
using static ProjectsManager.Tests.GitTestRepo;

namespace ProjectsManager.Tests;

public class PushTests
{
    [Fact]
    public async Task Push_sends_commits_and_release_tags_and_unpushed_tags_are_found()
    {
        using var t = new TempDir();
        var (origin, work) = Create(t, "main");
        File.WriteAllText(Path.Combine(work, "readme.txt"), "release");
        Commit(work, "Release v1.0.0");
        Git(work, "tag", "-a", "v1.0.0", "-m", "Release v1.0.0");

        Assert.Equal(["v1.0.0"], await GitService.UnpushedTagsAsync(work));
        Assert.Equal(1, (await GitService.GetStatusAsync(work)).Ahead);

        var r = await GitService.PushAsync(work, publish: false);

        Assert.True(r.Success, r.Output);
        Assert.Equal(0, (await GitService.GetStatusAsync(work)).Ahead);
        Assert.Empty(await GitService.UnpushedTagsAsync(work));
        Assert.Contains("v1.0.0", Git(origin, "tag", "--list"));
    }

    [Fact]
    public async Task Push_publishes_a_new_branch_and_tracks_it()
    {
        using var t = new TempDir();
        var (origin, work) = Create(t, "main");
        Git(work, "switch", "-q", "-c", "feature/x");
        File.WriteAllText(Path.Combine(work, "x.txt"), "x");
        Commit(work, "Add x");
        Assert.Null((await GitService.GetStatusAsync(work)).Upstream);

        var r = await GitService.PushAsync(work, publish: true);

        Assert.True(r.Success, r.Output);
        Assert.Equal("origin/feature/x", (await GitService.GetStatusAsync(work)).Upstream);
        Assert.Contains("feature/x", Git(origin, "branch", "--list"));
    }
}
