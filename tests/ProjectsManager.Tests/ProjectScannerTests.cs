using ProjectsManager.Core;
using ProjectsManager.Core.Models;

namespace ProjectsManager.Tests;

public class ProjectScannerTests
{
    [Fact]
    public void Finds_projects_with_customer_from_first_folder_level()
    {
        using var t = new TempDir();
        t.File(@"Acme\Webshop\Webshop.slnx");
        t.Dir(@"Globex\Planner\.git");
        t.File(@"Globex\Planner\Planner.slnx");
        t.File(@"Globex\Planner\Tools\Tools.slnx");          // inside a project: not a separate project
        t.File(@"Personal\HomeLab\homelab.code-workspace");
        t.File(@"Personal\node_modules\pkg\x.sln");               // ignored folder
        t.File(@"Personal\NotAProject\readme.txt");

        var found = ProjectScanner.Scan(new AppSettings { RootFolders = [t.Path], ScanDepth = 3 });

        Assert.Equal(["Webshop", "Planner", "HomeLab"], found.Select(p => p.Name));
        var globex = found.Single(p => p.Name == "Planner");
        Assert.Equal("Globex", globex.Customer);
        Assert.True(globex.HasGit);
        Assert.Equal(["Planner.slnx"], globex.Solutions);
        Assert.Equal("Personal", found.Single(p => p.Name == "HomeLab").Customer);
        Assert.Equal(["homelab.code-workspace"], found.Single(p => p.Name == "HomeLab").Workspaces);
    }

    [Fact]
    public void Project_directly_under_root_uses_root_name_as_customer()
    {
        using var t = new TempDir();
        t.File(@"Solo\Solo.sln");
        var found = ProjectScanner.Scan(new AppSettings { RootFolders = [t.Path] });
        Assert.Equal(System.IO.Path.GetFileName(t.Path), Assert.Single(found).Customer);
    }

    [Fact]
    public void Lists_slnx_before_sln_and_each_once()
    {
        using var t = new TempDir();
        t.File(@"C\App\App.sln");
        t.File(@"C\App\App.slnx");
        var p = Assert.Single(ProjectScanner.Scan(new AppSettings { RootFolders = [t.Path] }));
        Assert.Equal(["App.slnx", "App.sln"], p.Solutions);
    }

    [Fact]
    public void Respects_scan_depth()
    {
        using var t = new TempDir();
        t.File(@"A\B\C\Deep\Deep.slnx");
        Assert.Empty(ProjectScanner.Scan(new AppSettings { RootFolders = [t.Path], ScanDepth = 3 }));
        Assert.Single(ProjectScanner.Scan(new AppSettings { RootFolders = [t.Path], ScanDepth = 4 }));
    }

    [Fact]
    public void Customer_override_and_manual_projects()
    {
        using var t = new TempDir();
        var webshop = System.IO.Path.GetDirectoryName(t.File(@"Acme\Webshop\Webshop.slnx"))!;
        var outside = t.Dir(@"Elsewhere\Tool");
        var settings = new AppSettings { RootFolders = [System.IO.Path.Combine(t.Path, "Acme", "..")], ManualProjects = [outside] };
        settings.GetOverride(webshop).Customer = "AcmeGroup";

        var found = ProjectScanner.Scan(settings);

        Assert.Equal("AcmeGroup", found.Single(p => p.Name == "Webshop").Customer);
        Assert.Equal("Elsewhere", found.Single(p => p.Name == "Tool").Customer);
    }
}
