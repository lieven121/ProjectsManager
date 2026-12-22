using ProjectsManager.Core;
using ProjectsManager.Core.Models;

namespace ProjectsManager.Tests;

public class ScriptTests
{
    [Fact]
    public void Detects_dotnet_tools_dbupdate_apphost_and_npm_scripts()
    {
        using var t = new TempDir();
        t.File(@"Inventory.Data\.config\dotnet-tools.json", """
            { "version": 1, "isRoot": true, "tools": { "nswag.consolecore": { "version": "4.0.5", "commands": [ "nswag" ] } } }
            """);
        t.File(@"Data\Webshop.DbUpdate\Webshop.DbUpdate.csproj", "<Project />");
        t.File(@"Webshop.AppHost\Webshop.AppHost.csproj", "<Project />");
        t.File(@"Webshop.Client\package.json", """{ "scripts": { "start": "ng serve", "prebuild": "x", "build": "ng build" } }""");
        t.File(@"Webshop.Client\node_modules\lib\package.json", """{ "scripts": { "nope": "x" } }""");

        var found = ScriptDetector.Detect(t.Path);

        var codegen = Assert.Single(found, s => s.Command == "dotnet tool run nswag");
        Assert.Equal("Inventory.Data", codegen.Cwd);
        Assert.Equal(ScriptOutput.App, codegen.Output);
        Assert.Equal("nswag (Inventory.Data)", codegen.Name);

        var db = Assert.Single(found, s => s.Name.StartsWith("DB update"));
        Assert.Equal("dotnet run --project Webshop.DbUpdate.csproj", db.Command);
        Assert.Equal(@"Data\Webshop.DbUpdate", db.Cwd);
        Assert.True(db.Confirm);

        Assert.Contains(found, s => s.Command == "dotnet run --project Webshop.AppHost.csproj");
        Assert.Equal(["npm run build", "npm run start"], found.Where(s => s.Command.StartsWith("npm")).Select(s => s.Command).Order());
    }

    [Fact]
    public async Task Runner_streams_output_and_exit_code()
    {
        using var t = new TempDir();
        t.Dir("sub");
        var lines = new List<(string, bool)>();
        var r = await ScriptRunner.RunAsync(t.Path, new ScriptDef { Command = "echo hello & echo oops 1>&2 & exit /b 3", Cwd = "sub" },
            (l, err) => { lock (lines) lines.Add((l.Trim(), err)); });

        Assert.Equal(3, r.ExitCode);
        Assert.False(r.Success);
        Assert.Contains(("hello", false), lines);
        Assert.Contains(("oops", true), lines);
    }

    [Fact]
    public async Task Runner_can_be_stopped()
    {
        using var t = new TempDir();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(700));
        var r = await ScriptRunner.RunAsync(t.Path, new ScriptDef { Command = "ping -n 30 127.0.0.1" }, (_, _) => { }, cts.Token);
        Assert.True(r.Cancelled);
        Assert.True(r.Duration < TimeSpan.FromSeconds(10));
    }
}
