using System.IO.Compression;
using ProjectsManager.Core;
using ProjectsManager.Core.Models;
using static ProjectsManager.Tests.GitTestRepo;

namespace ProjectsManager.Tests;

public class ArchiveTests
{
    private static string MakeProject(TempDir t)
    {
        var project = t.Dir("Projects", "Acme", "Webshop");
        Git(project, "init", "-q", "-b", "main");
        t.File(@"Projects\Acme\Webshop\src\App.cs", "class App {}");
        t.File(@"Projects\Acme\Webshop\tools\bin\build.cmd", "echo build"); // committed bin folder: kept
        Commit(project, "Initial commit");
        t.File(@"Projects\Acme\Webshop\.env", "SECRET=1");                  // untracked: kept
        t.File(@"Projects\Acme\Webshop\node_modules\left-pad\index.js", new string('x', 5000));
        t.File(@"Projects\Acme\Webshop\src\bin\Debug\App.dll", "dll");
        t.File(@"Projects\Acme\Webshop\src\obj\project.assets.json", "{}");
        t.Dir("Projects", "Acme", "Webshop", "empty");
        return project;
    }

    [Fact]
    public async Task Plan_leaves_out_rebuildable_folders_but_keeps_tracked_ones()
    {
        using var t = new TempDir();
        var project = MakeProject(t);

        var plan = await ArchiveService.PlanAsync(project, ArchiveService.DefaultExcluded);

        Assert.Contains(@"src\App.cs", plan.Files);
        Assert.Contains(@"tools\bin\build.cmd", plan.Files);
        Assert.Contains(".env", plan.Files);
        Assert.Contains(plan.Files, f => f.StartsWith(@".git\", StringComparison.Ordinal));
        Assert.DoesNotContain(plan.Files, f => f.Contains("node_modules") || f.Contains(@"src\bin") || f.Contains(@"src\obj"));
        Assert.Equal(["node_modules", @"src\bin", @"src\obj"], plan.Skipped.Select(s => s.RelativePath).Order());
        Assert.Equal(5000, plan.Skipped.Single(s => s.RelativePath == "node_modules").Bytes);
        Assert.Contains("empty", plan.EmptyFolders);
    }

    [Fact]
    public async Task Archive_then_restore_round_trips_the_project()
    {
        using var t = new TempDir();
        var project = MakeProject(t);
        var archive = Path.Combine(t.Path, "Archive");

        var plan = await ArchiveService.PlanAsync(project, ArchiveService.DefaultExcluded);
        var result = await ArchiveService.ArchiveAsync(plan, archive, new ArchiveMetadata("Acme", "Webshop", null, DateTimeOffset.Now, 0, 0, "main"));

        Assert.Null(result.LeftoverFolder);
        Assert.Equal(Path.Combine(archive, "Acme.Webshop.zip"), result.ZipPath);
        Assert.False(Directory.Exists(project));
        Assert.Empty(Directory.GetDirectories(Path.GetDirectoryName(project)!)); // no leftover temp folder
        Assert.Empty(Directory.GetFiles(archive, "*.partial"));

        var entry = Assert.Single(ArchiveService.List(archive));
        Assert.Equal("Acme", entry.Meta.Customer);
        Assert.Equal("Webshop", entry.Meta.Project);
        Assert.Equal(project, entry.Meta.OriginalPath);
        Assert.Equal(plan.Files.Count, entry.Meta.Files);

        var settings = new AppSettings { RootFolders = [Path.Combine(t.Path, "Projects")] };
        var target = ArchiveService.RestoreTarget(entry, settings);
        Assert.Equal(project, target);
        await ArchiveService.RestoreAsync(entry, target);

        Assert.Equal("class App {}", File.ReadAllText(Path.Combine(project, "src", "App.cs")));
        Assert.Equal("SECRET=1", File.ReadAllText(Path.Combine(project, ".env")));
        Assert.True(Directory.Exists(Path.Combine(project, "empty")));
        Assert.False(Directory.Exists(Path.Combine(project, "node_modules")));
        Assert.Contains("Initial commit", Git(project, "log", "--oneline"));
        Assert.Equal("", Git(project, "status", "--porcelain", "--untracked-files=no").Trim());
    }

    [Fact]
    public async Task Archive_leaves_the_project_alone_when_a_file_is_in_use()
    {
        using var t = new TempDir();
        var project = MakeProject(t);
        var archive = Path.Combine(t.Path, "Archive");
        var plan = await ArchiveService.PlanAsync(project, ArchiveService.DefaultExcluded);

        using (new FileStream(Path.Combine(project, "src", "App.cs"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await Assert.ThrowsAsync<ArchiveException>(() =>
                ArchiveService.ArchiveAsync(plan, archive, new ArchiveMetadata("Acme", "Webshop", null, DateTimeOffset.Now, 0, 0, null)));
        }

        Assert.True(File.Exists(Path.Combine(project, "src", "App.cs")));
        Assert.True(File.Exists(Path.Combine(project, "node_modules", "left-pad", "index.js")));
        Assert.Empty(Directory.GetFiles(archive));
    }

    [Fact]
    public async Task Archive_refuses_when_files_appeared_after_planning()
    {
        using var t = new TempDir();
        var project = MakeProject(t);
        var archive = Path.Combine(t.Path, "Archive");
        var plan = await ArchiveService.PlanAsync(project, ArchiveService.DefaultExcluded);
        t.File(@"Projects\Acme\Webshop\src\New.cs", "new work");

        await Assert.ThrowsAsync<ArchiveException>(() =>
            ArchiveService.ArchiveAsync(plan, archive, new ArchiveMetadata("Acme", "Webshop", null, DateTimeOffset.Now, 0, 0, null)));

        Assert.Equal("new work", File.ReadAllText(Path.Combine(project, "src", "New.cs")));
        Assert.Empty(Directory.GetFiles(archive));
        Assert.Single(Directory.GetDirectories(Path.GetDirectoryName(project)!));
    }

    [Fact]
    public async Task Restore_refuses_an_existing_folder_and_a_second_archive_gets_a_new_name()
    {
        using var t = new TempDir();
        var archive = t.Dir("Archive");
        var first = t.Dir("a", "Acme", "Webshop");
        t.File(@"a\Acme\Webshop\readme.md", "one");
        var plan = await ArchiveService.PlanAsync(first, []);
        var meta = new ArchiveMetadata("Acme", "Webshop", null, DateTimeOffset.Now, 0, 0, null);
        await ArchiveService.ArchiveAsync(plan, archive, meta);

        var second = t.Dir("b", "Acme", "Webshop");
        t.File(@"b\Acme\Webshop\readme.md", "two");
        var r = await ArchiveService.ArchiveAsync(await ArchiveService.PlanAsync(second, []), archive, meta);
        Assert.Equal("Acme.Webshop (2).zip", Path.GetFileName(r.ZipPath));

        var entry = ArchiveService.Read(r.ZipPath);
        t.Dir("b", "Acme", "Webshop");
        await Assert.ThrowsAsync<ArchiveException>(() => ArchiveService.RestoreAsync(entry, second));
    }

    [Fact]
    public void Zips_made_elsewhere_are_named_from_the_file()
    {
        using var t = new TempDir();
        var zip = Path.Combine(t.Path, "Globex.Planner.Api.zip");
        using (var z = ZipFile.Open(zip, ZipArchiveMode.Create)) z.CreateEntry("readme.md");

        var entry = ArchiveService.Read(zip);

        Assert.Equal("Globex", entry.Meta.Customer);
        Assert.Equal("Planner.Api", entry.Meta.Project);
        Assert.Null(entry.Meta.OriginalPath);
        var target = ArchiveService.RestoreTarget(entry, new AppSettings { RootFolders = [@"D:\Projects"] });
        Assert.Equal(@"D:\Projects\Globex\Planner.Api", target);
    }
}
