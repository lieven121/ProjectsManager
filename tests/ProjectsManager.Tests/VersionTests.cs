using ProjectsManager.Core;
using ProjectsManager.Core.Models;
using static ProjectsManager.Tests.GitTestRepo;

namespace ProjectsManager.Tests;

public class VersionTests
{
    [Theory]
    [InlineData("V1.0.6", "1.0.6")]
    [InlineData("v2.1.0-rc.1", "2.1.0-rc.1")]
    [InlineData("3.0.0+build.5", "3.0.0")]
    [InlineData("staging", null)]
    [InlineData("deploy-2022-08-01", null)]
    [InlineData("v1.2", null)]
    public void Parses_version_tags(string tag, string? expected) =>
        Assert.Equal(expected, SemVersion.FromTag(tag)?.ToString());

    [Fact]
    public void Orders_and_bumps()
    {
        var v = SemVersion.TryParse("1.0.6")!;
        Assert.True(SemVersion.TryParse("1.0.10")!.CompareTo(v) > 0);
        Assert.True(SemVersion.TryParse("1.1.0-rc.1")!.CompareTo(SemVersion.TryParse("1.1.0")) < 0);
        Assert.Equal("1.0.7", v.Bump(ReleaseBump.Patch).ToString());
        Assert.Equal("1.1.0", v.Bump(ReleaseBump.Minor).ToString());
        Assert.Equal("2.0.0", v.Bump(ReleaseBump.Major).ToString());
        Assert.Equal("1.1.0", SemVersion.TryParse("1.1.0-rc.2")!.Bump(ReleaseBump.Patch).ToString());
    }

    [Fact]
    public void Writes_versions_keeping_formatting()
    {
        using var t = new TempDir();
        t.File(@"Client\package.json", "{\n    \"name\": \"client\",\n    \"version\": \"1.0.6\",\n    \"dependencies\": { \"x\": { \"version\": \"9.9.9\" } }\n}\n");
        t.File(@"Client\package-lock.json", "{\n  \"name\": \"client\",\n  \"version\": \"1.0.6\",\n  \"lockfileVersion\": 3,\n  \"packages\": {\n    \"\": { \"name\": \"client\", \"version\": \"1.0.6\" },\n    \"node_modules/x\": { \"version\": \"9.9.9\" }\n  }\n}\n");
        t.File("Directory.Build.props", "<Project>\n  <PropertyGroup>\n    <VersionPrefix>1.0.6</VersionPrefix>\n  </PropertyGroup>\n</Project>\n");

        var v = SemVersion.TryParse("1.0.7")!;
        var changed = VersionService.WriteVersion(t.Path, @"Client\package.json", v).Concat(VersionService.WriteVersion(t.Path, "Directory.Build.props", v)).ToList();

        Assert.Equal([@"Client\package.json", @"Client\package-lock.json", "Directory.Build.props"], changed);
        var pkg = File.ReadAllText(Path.Combine(t.Path, @"Client\package.json"));
        Assert.Equal("{\n    \"name\": \"client\",\n    \"version\": \"1.0.7\",\n    \"dependencies\": { \"x\": { \"version\": \"9.9.9\" } }\n}\n", pkg);
        var lockText = File.ReadAllText(Path.Combine(t.Path, @"Client\package-lock.json"));
        Assert.Equal(2, lockText.Split("\"1.0.7\"").Length - 1);
        Assert.Contains("\"version\": \"9.9.9\"", lockText);
        Assert.Contains("<VersionPrefix>1.0.7</VersionPrefix>", File.ReadAllText(Path.Combine(t.Path, "Directory.Build.props")));
    }

    [Fact]
    public async Task Not_applicable_without_tags_or_release_notes()
    {
        using var t = new TempDir();
        var (_, work) = GitTestRepo.Create(t);
        File.WriteAllText(Path.Combine(work, "package.json"), """{ "version": "0.0.0" }""");
        var info = await VersionService.GetAsync(work, null);
        Assert.False(info.Applies);
    }

    [Fact]
    public async Task Reads_inventory_style_repository()
    {
        using var t = new TempDir();
        var (_, work) = GitTestRepo.Create(t);
        Directory.CreateDirectory(Path.Combine(work, "Inventory.Client"));
        File.WriteAllText(Path.Combine(work, "Inventory.Client", "package.json"), """{ "name": "c", "version": "1.0.6" }""");
        Directory.CreateDirectory(Path.Combine(work, "ReleaseNotes", "unreleased"));
        File.WriteAllText(Path.Combine(work, "ReleaseNotes", "V1.0.5.md"), "# V1.0.5");
        File.WriteAllText(Path.Combine(work, "ReleaseNotes", "open.md"), "Add a config key");
        File.WriteAllText(Path.Combine(work, "ReleaseNotes", "unreleased", "feature-login.md"), "New login");
        Commit(work, "c1");
        Git(work, "tag", "staging");
        Git(work, "tag", "-a", "V1.0.6", "-m", "r");
        File.WriteAllText(Path.Combine(work, "x.txt"), "x");
        Commit(work, "c2");

        var info = await VersionService.GetAsync(work, null);

        Assert.True(info.Applies);
        Assert.Equal("V", info.TagPrefix);
        Assert.Equal("V1.0.6", info.LatestTag);
        Assert.Equal(1, info.CommitsSinceTag);
        Assert.Equal("V1.0.6 +1", info.Display);
        Assert.Equal("master", info.MainBranch);
        Assert.True(info.OnMainBranch);
        Assert.Equal(@"Inventory.Client\package.json", Assert.Single(info.Files).RelativePath);
        Assert.Equal("1.0.6", info.Files[0].Version);
        Assert.Equal("V1.0.7.md", info.NotesFileNameFor(SemVersion.TryParse("1.0.7")!));
        Assert.Equal("feature-login", Assert.Single(info.Unreleased).Branch);
        Assert.NotNull(info.OpenNotesFile);
        Assert.Contains(info.Warnings, w => w.Contains("No release notes file for V1.0.6"));
        Assert.Equal(Path.Combine(work, "ReleaseNotes", "unreleased", "feature-x.md"), info.FragmentPathFor("feature/x"));
    }

    [Fact]
    public async Task Release_end_to_end_with_push()
    {
        using var t = new TempDir();
        var (origin, work) = GitTestRepo.Create(t);
        Directory.CreateDirectory(Path.Combine(work, "Client"));
        File.WriteAllText(Path.Combine(work, "Client", "package.json"), "{\n  \"version\": \"1.0.0\"\n}\n");
        Directory.CreateDirectory(Path.Combine(work, "ReleaseNotes", "unreleased"));
        File.WriteAllText(Path.Combine(work, "ReleaseNotes", "V1.0.0.md"), "# V1.0.0\n");
        Commit(work, "Set up");
        Git(work, "tag", "-a", "V1.0.0", "-m", "Release V1.0.0");

        // A feature branch adds its fragment and is merged.
        Git(work, "switch", "-q", "-c", "feature/export");
        File.WriteAllText(Path.Combine(work, "ReleaseNotes", "unreleased", "feature-export.md"), "# Export\n\nExport to Excel.\n");
        File.WriteAllText(Path.Combine(work, "export.cs"), "//");
        Commit(work, "Add export");
        var onBranch = await VersionService.GetAsync(work, null);
        Assert.False(onBranch.OnMainBranch);
        Assert.Contains("must", string.Join(" ", (await ReleaseService.PlanAsync(work, onBranch, SemVersion.TryParse("1.0.1")!)).Problems).Replace("Releases are made on", "must"));
        Git(work, "switch", "-q", "master");
        Git(work, "merge", "-q", "--no-ff", "feature/export", "-m", "Merge export");

        var info = await VersionService.GetAsync(work, null);
        var next = ReleaseService.NextVersion(info, ReleaseBump.Minor);
        Assert.Equal("1.1.0", next.ToString());
        var plan = await ReleaseService.PlanAsync(work, info, next);
        Assert.True(plan.CanApply, string.Join(" ", plan.Problems));
        Assert.Equal(@"ReleaseNotes\V1.1.0.md", plan.NotesFile);

        var draft = await ReleaseService.DraftNotesAsync(work, info, next);
        Assert.StartsWith("# V1.1.0\n\n", draft);
        Assert.Contains("### Export", draft);
        Assert.Contains("- Add export (", draft);

        var result = await ReleaseService.ApplyAsync(work, plan, draft);
        Assert.True(result.Success, result.Message);

        Assert.Equal("", Git(work, "status", "--porcelain").Trim());
        Assert.Contains("\"version\": \"1.1.0\"", File.ReadAllText(Path.Combine(work, "Client", "package.json")));
        Assert.False(File.Exists(Path.Combine(work, "ReleaseNotes", "unreleased", "feature-export.md")));
        Assert.Equal("V1.1.0", Git(work, "describe", "--tags", "--exact-match").Trim());
        Assert.Equal("Release V1.1.0", Git(work, "log", "-1", "--format=%s").Trim());

        var after = await VersionService.GetAsync(work, null);
        Assert.Equal("V1.1.0", after.Display);
        Assert.Empty(after.Warnings);

        Assert.True((await GitService.PushWithTagsAsync(work)).Success);
        Assert.Contains("V1.1.0", Git(origin, "tag", "--list"));
    }
}
