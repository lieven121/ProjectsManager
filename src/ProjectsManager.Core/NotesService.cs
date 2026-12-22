using ProjectsManager.Core.Models;

namespace ProjectsManager.Core;

/// <summary>Markdown notes per project: where they live, listing, reading and saving.</summary>
public static class NotesService
{
    public const string ReadmeName = "Readme.md";
    public const string AssetsFolder = "assets";

    public const string BranchesFolder = "branches";

    /// <summary>
    /// The project's notes folder: the personal override in the app settings, else notesPath in
    /// .projectsmanager.json, else NotesRoot\{Customer}.{Project}.
    /// </summary>
    public static string ResolveFolder(ProjectInfo project, AppSettings settings, ProjectConfig? config = null)
    {
        string? custom = null;
        if (settings.Projects.TryGetValue(project.Path, out var o) && !string.IsNullOrWhiteSpace(o.NotesPath)) custom = o.NotesPath;
        else if (!string.IsNullOrWhiteSpace(config?.NotesPath)) custom = config.NotesPath;
        if (custom != null)
        {
            custom = Environment.ExpandEnvironmentVariables(custom);
            return Path.IsPathRooted(custom) ? custom : Path.GetFullPath(Path.Combine(project.Path, custom));
        }
        return DefaultFolder(project, settings);
    }

    /// <summary>Private notes for a git branch: branches\feature-x.md in the notes folder.</summary>
    public static string BranchNotePath(string folder, string branch) =>
        Path.Combine(folder, BranchesFolder, VersionInfo.BranchSlug(branch) + ".md");

    public static string EnsureBranchNote(string folder, string branch)
    {
        var path = BranchNotePath(folder, branch);
        if (!File.Exists(path))
            FileUtil.WriteAllTextAtomic(path, $"# {branch}\n\n## Goal\n\n## To do\n\n- [ ] \n\n## Notes\n\n");
        return path;
    }

    public static string DefaultFolder(ProjectInfo project, AppSettings settings)
    {
        var pattern = string.IsNullOrWhiteSpace(settings.NotesFolderPattern) ? "{Customer}.{Project}" : settings.NotesFolderPattern;
        var name = pattern.Replace("{Customer}", project.Customer, StringComparison.OrdinalIgnoreCase)
                          .Replace("{Project}", project.Name, StringComparison.OrdinalIgnoreCase);
        var root = string.IsNullOrWhiteSpace(settings.NotesRoot) ? AppSettings.CreateDefault().NotesRoot : settings.NotesRoot;
        return Path.Combine(Environment.ExpandEnvironmentVariables(root), FileUtil.SafeName(name));
    }

    /// <summary>All .md files under the folder, Readme.md first, then by folder and name.</summary>
    public static IReadOnlyList<NoteFile> List(string folder)
    {
        if (!Directory.Exists(folder)) return [];
        return Directory.EnumerateFiles(folder, "*.md", SearchOption.AllDirectories)
            .Where(f => !IsInHiddenFolder(folder, f))
            .Select(f => new NoteFile(Path.GetRelativePath(folder, f), f))
            .OrderBy(n => n.IsReadme ? 0 : 1)
            .ThenBy(n => n.Folder ?? "", StringComparer.OrdinalIgnoreCase)
            .ThenBy(n => n.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static bool IsInHiddenFolder(string root, string file)
    {
        var rel = Path.GetRelativePath(root, file);
        return rel.Split(['\\', '/']).SkipLast(1).Any(p => p.StartsWith('.') || p.Equals("node_modules", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Creates Readme.md from a short template when the folder has none.</summary>
    public static string EnsureReadme(string folder, ProjectInfo project)
    {
        var path = Path.Combine(folder, ReadmeName);
        var existing = Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder, "*.md").FirstOrDefault(f => Path.GetFileName(f).Equals(ReadmeName, StringComparison.OrdinalIgnoreCase))
            : null;
        if (existing != null) return existing;

        var template = $"""
            # {project.Name}

            Customer: {project.Customer}

            Project folder: `{project.Path}`

            ## Overview

            What this project is and what it is for.

            ## Run locally

            ## Links

            """;
        FileUtil.WriteAllTextAtomic(path, template.ReplaceLineEndings("\n"));
        return path;
    }

    public static string Read(string path) => File.Exists(path) ? File.ReadAllText(path) : "";

    public static void Save(string path, string markdown) => FileUtil.WriteAllTextAtomic(path, markdown);

    /// <summary>Creates a new note and returns its path; adds a number when the name is taken.</summary>
    public static string Create(string folder, string name, string? subfolder = null)
    {
        var dir = string.IsNullOrWhiteSpace(subfolder) ? folder : Path.Combine(folder, subfolder);
        Directory.CreateDirectory(dir);
        var baseName = FileUtil.SafeName(Path.GetFileNameWithoutExtension(name.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ? name : name + ".md"));
        var path = Path.Combine(dir, baseName + ".md");
        for (var i = 2; File.Exists(path); i++) path = Path.Combine(dir, $"{baseName} {i}.md");
        FileUtil.WriteAllTextAtomic(path, $"# {Path.GetFileNameWithoutExtension(path)}\n\n");
        return path;
    }

    public static string Rename(string path, string newName)
    {
        var name = FileUtil.SafeName(newName);
        if (!name.EndsWith(".md", StringComparison.OrdinalIgnoreCase)) name += ".md";
        var target = Path.Combine(Path.GetDirectoryName(path)!, name);
        if (string.Equals(target, path, StringComparison.Ordinal)) return path;
        if (File.Exists(target) && !string.Equals(target, path, StringComparison.OrdinalIgnoreCase))
            throw new IOException($"A note named {name} already exists.");
        File.Move(path, target);
        return target;
    }

    /// <summary>Saves a pasted or dropped image in the notes' assets folder and returns its relative markdown path.</summary>
    public static string SaveImage(string folder, string fileName, byte[] data)
    {
        var assets = Path.Combine(folder, AssetsFolder);
        Directory.CreateDirectory(assets);
        var ext = Path.GetExtension(fileName);
        if (string.IsNullOrEmpty(ext)) ext = ".png";
        var stem = FileUtil.SafeName(Path.GetFileNameWithoutExtension(fileName));
        if (stem is "image" or "untitled") stem = "image-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var path = Path.Combine(assets, stem + ext);
        for (var i = 2; File.Exists(path); i++) path = Path.Combine(assets, $"{stem}-{i}{ext}");
        File.WriteAllBytes(path, data);
        return AssetsFolder + "/" + Path.GetFileName(path);
    }
}
