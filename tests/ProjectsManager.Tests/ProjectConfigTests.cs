using ProjectsManager.Core;
using ProjectsManager.Core.Models;
using static ProjectsManager.Tests.GitTestRepo;

namespace ProjectsManager.Tests;

public class ProjectConfigTests
{
    [Fact]
    public void Reads_team_file_with_comments_and_version_false()
    {
        using var t = new TempDir();
        t.File(".projectsmanager.json", """
            {
              // team settings
              "scripts": [ { "name": "Codegen", "command": "dotnet tool run nswag", "cwd": "Inventory.Data", "output": "app", "pinned": true } ],
              "version": false,
              "customer": "Acme",
            }
            """);
        var r = ProjectConfigService.Load(t.Path);
        Assert.Null(r.Error);
        var s = Assert.Single(r.Merged.Scripts);
        Assert.Equal(ScriptOutput.App, s.Output);
        Assert.True(s.Pinned);
        Assert.True(r.Merged.Version!.Disabled);
        Assert.Equal("Acme", r.Merged.Customer);
    }

    [Fact]
    public void Local_file_overrides_team_file()
    {
        using var t = new TempDir();
        t.File(".projectsmanager.json", """
            { "scripts": [ { "name": "DB update", "command": "dotnet run" }, { "name": "Build", "command": "dotnet build" } ],
              "version": { "tagPrefix": "V", "files": ["Client/package.json"] } }
            """);
        t.File(".projectsmanager.local.json", """
            { "scripts": [ { "name": "db update", "command": "dotnet run -- --dev", "confirm": true }, { "name": "Mine", "command": "echo hi" } ],
              "version": { "mainBranch": "master" }, "notesPath": "E:\\MyNotes" }
            """);
        var m = ProjectConfigService.Load(t.Path).Merged;

        Assert.Equal(["db update", "Build", "Mine"], m.Scripts.Select(s => s.Name));
        Assert.Equal("dotnet run -- --dev", m.Scripts[0].Command);
        Assert.True(m.Scripts[0].Local);
        Assert.False(m.Scripts[1].Local);
        Assert.Equal("V", m.Version!.TagPrefix);
        Assert.Equal("master", m.Version.MainBranch);
        Assert.Equal(["Client/package.json"], m.Version.Files);
        Assert.Equal(@"E:\MyNotes", m.NotesPath);
    }

    [Fact]
    public void Broken_file_reports_error()
    {
        using var t = new TempDir();
        t.File(".projectsmanager.json", "{ nope");
        var r = ProjectConfigService.Load(t.Path);
        Assert.NotNull(r.Error);
        Assert.Empty(r.Merged.Scripts);
    }

    [Fact]
    public async Task Saving_local_file_adds_it_to_git_info_exclude_once()
    {
        using var t = new TempDir();
        var (_, work) = GitTestRepo.Create(t);

        await ProjectConfigService.AddScriptAsync(work, new ScriptDef { Name = "Run", Command = "dotnet run" }, local: true);
        await ProjectConfigService.AddScriptAsync(work, new ScriptDef { Name = "Run", Command = "dotnet run -c Release" }, local: true);

        var exclude = File.ReadAllText(Path.Combine(work, ".git", "info", "exclude"));
        Assert.Single(exclude.Split('\n'), l => l.Trim() == "/.projectsmanager.local.json");
        Assert.Equal("", Git(work, "status", "--porcelain").Trim());
        Assert.Equal("dotnet run -c Release", Assert.Single(ProjectConfigService.Load(work).Merged.Scripts).Command);
    }

    [Fact]
    public void Team_file_round_trips_without_local_flag()
    {
        var c = new ProjectConfig { Scripts = [new ScriptDef { Name = "A", Command = "x", Local = true }], Version = new VersionConfig { Disabled = true } };
        var json = ProjectConfigService.Serialize(c);
        Assert.DoesNotContain("local", json, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"version\": false", json);
        Assert.Contains("\"output\": \"terminal\"", json);
    }

    [Fact]
    public void Serialize_keeps_the_file_readable()
    {
        var json = ProjectConfigService.Serialize(new ProjectConfig { Scripts = [new ScriptDef { Name = "Release & install", Command = "a > b" }] });

        Assert.Contains("\"Release & install\"", json);
        Assert.Contains("\"a > b\"", json);
        Assert.DoesNotContain("isEmpty", json, StringComparison.OrdinalIgnoreCase);
    }
}
