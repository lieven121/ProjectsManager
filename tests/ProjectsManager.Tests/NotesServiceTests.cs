using ProjectsManager.Core;
using ProjectsManager.Core.Models;

namespace ProjectsManager.Tests;

public class NotesServiceTests
{
    private static ProjectInfo Project(string path = @"D:\Projects\Acme\Webshop") =>
        new("Webshop", path, "Acme", [], [], true, false);

    [Fact]
    public void Default_folder_is_notes_root_with_customer_dot_project()
    {
        var s = new AppSettings { NotesRoot = @"D:\Notes" };
        Assert.Equal(@"D:\Notes\Acme.Webshop", NotesService.ResolveFolder(Project(), s));
    }

    [Fact]
    public void Custom_pattern_and_relative_override()
    {
        var s = new AppSettings { NotesRoot = @"D:\Notes", NotesFolderPattern = "{Project} ({Customer})" };
        Assert.Equal(@"D:\Notes\Webshop (Acme)", NotesService.ResolveFolder(Project(), s));

        s.GetOverride(@"D:\Projects\Acme\Webshop").NotesPath = @"docs\notes";
        Assert.Equal(@"D:\Projects\Acme\Webshop\docs\notes", NotesService.ResolveFolder(Project(), s));

        s.GetOverride(@"D:\Projects\Acme\Webshop").NotesPath = @"E:\Other";
        Assert.Equal(@"E:\Other", NotesService.ResolveFolder(Project(), s));
    }

    [Fact]
    public void Readme_is_created_once_and_listed_first()
    {
        using var t = new TempDir();
        t.File(@"Alpha.md", "# a");
        t.File(@"Ideas\Beta.md", "# b");
        t.File(@".obsidian\hidden.md", "x");

        var readme = NotesService.EnsureReadme(t.Path, Project());
        Assert.Contains("# Webshop", File.ReadAllText(readme));
        File.WriteAllText(readme, "mine");
        NotesService.EnsureReadme(t.Path, Project());
        Assert.Equal("mine", File.ReadAllText(readme));

        var list = NotesService.List(t.Path);
        Assert.Equal(["Readme.md", "Alpha.md", @"Ideas\Beta.md"], list.Select(n => n.RelativePath));
        Assert.True(list[0].IsReadme);
        Assert.Equal("Ideas", list[2].Folder);
    }

    [Fact]
    public void Existing_readme_in_other_case_is_kept()
    {
        using var t = new TempDir();
        var existing = t.File("README.md", "keep");
        Assert.Equal(existing, NotesService.EnsureReadme(t.Path, Project()));
        Assert.Single(Directory.GetFiles(t.Path));
    }

    [Fact]
    public void Save_is_atomic_and_create_rename_avoid_clashes()
    {
        using var t = new TempDir();
        var a = NotesService.Create(t.Path, "Plan");
        var b = NotesService.Create(t.Path, "Plan.md");
        Assert.EndsWith("Plan.md", a);
        Assert.EndsWith("Plan 2.md", b);

        NotesService.Save(a, "# Plan\n\nhello\n");
        Assert.Equal("# Plan\n\nhello\n", File.ReadAllText(a));
        Assert.False(File.Exists(a + ".tmp"));

        var renamed = NotesService.Rename(a, "Roadmap");
        Assert.EndsWith("Roadmap.md", renamed);
        Assert.Throws<IOException>(() => NotesService.Rename(renamed, "Plan 2"));
    }

    [Fact]
    public void Images_go_to_assets_with_relative_path()
    {
        using var t = new TempDir();
        var rel1 = NotesService.SaveImage(t.Path, "diagram.png", [1, 2, 3]);
        var rel2 = NotesService.SaveImage(t.Path, "diagram.png", [4]);
        Assert.Equal("assets/diagram.png", rel1);
        Assert.Equal("assets/diagram-2.png", rel2);
        Assert.Equal([1, 2, 3], File.ReadAllBytes(Path.Combine(t.Path, "assets", "diagram.png")));
    }
}
