using ProjectsManager.Core.Models;

namespace ProjectsManager.Core;

/// <summary>
/// Finds project folders below root folders. A folder is a project when it holds a .slnx/.sln,
/// a .code-workspace or a .git entry; the scanner does not look inside a project once found.
/// The first folder level below a root is the customer (e.g. D:\Projects\Acme\Webshop → Acme).
/// </summary>
public static class ProjectScanner
{
    public static IReadOnlyList<ProjectInfo> Scan(AppSettings settings, CancellationToken ct = default)
    {
        var ignored = new HashSet<string>(settings.IgnoredFolders, StringComparer.OrdinalIgnoreCase);
        var found = new Dictionary<string, ProjectInfo>(StringComparer.OrdinalIgnoreCase);

        foreach (var root in settings.RootFolders.Where(Directory.Exists))
        {
            var rootFull = Path.GetFullPath(root).TrimEnd('\\', '/');
            Walk(rootFull, rootFull, 0, Math.Max(1, settings.ScanDepth), ignored, found, ct);
        }

        foreach (var manual in settings.ManualProjects.Where(Directory.Exists))
        {
            var full = Path.GetFullPath(manual).TrimEnd('\\', '/');
            if (!found.ContainsKey(full))
                found[full] = Describe(full, Path.GetFileName(Path.GetDirectoryName(full)) ?? "");
        }

        foreach (var (path, info) in found.ToList())
        {
            // Personal override first, then the customer in the project's own .projectsmanager.json.
            if (settings.Projects.TryGetValue(path, out var o) && !string.IsNullOrWhiteSpace(o.Customer))
                found[path] = info with { Customer = o.Customer! };
            else if (ProjectConfigService.Load(path).Merged.Customer is { Length: > 0 } c)
                found[path] = info with { Customer = c };
        }

        return found.Values.OrderBy(p => p.Customer, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static void Walk(string root, string dir, int depth, int maxDepth, HashSet<string> ignored,
        Dictionary<string, ProjectInfo> found, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (depth > 0 && IsProject(dir))
        {
            found[dir] = Describe(dir, CustomerFor(root, dir));
            return;
        }
        if (depth >= maxDepth) return;

        IEnumerable<string> children;
        try { children = Directory.EnumerateDirectories(dir); }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException) { return; }

        foreach (var child in children)
        {
            var name = Path.GetFileName(child);
            if (ignored.Contains(name) || name.StartsWith('.')) continue;
            try
            {
                if ((File.GetAttributes(child) & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) != 0) continue;
            }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException) { continue; }
            Walk(root, child, depth + 1, maxDepth, ignored, found, ct);
        }
    }

    internal static string CustomerFor(string root, string projectDir)
    {
        var rel = Path.GetRelativePath(root, projectDir);
        var parts = rel.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        // Directly under the root: use the root folder's own name.
        return parts.Length > 1 ? parts[0] : Path.GetFileName(root);
    }

    public static bool IsGitRepo(string dir) =>
        Directory.Exists(Path.Combine(dir, ".git")) || File.Exists(Path.Combine(dir, ".git"));

    public static bool IsProject(string dir)
    {
        try
        {
            return Directory.Exists(Path.Combine(dir, ".git")) || File.Exists(Path.Combine(dir, ".git"))
                || Directory.EnumerateFiles(dir, "*.slnx").Any()
                || Directory.EnumerateFiles(dir, "*.sln").Any()
                || Directory.EnumerateFiles(dir, "*.code-workspace").Any();
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    public static ProjectInfo Describe(string dir, string customer)
    {
        static List<string> Files(string dir, params string[] patterns)
        {
            try
            {
                return patterns.SelectMany(p => Directory.EnumerateFiles(dir, p))
                    .Select(Path.GetFileName).OfType<string>()
                    // "*.sln" also matches ".slnx" on Windows; keep each once.
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(f => f.EndsWith(".sln", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                    .ThenBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
            }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException) { return []; }
        }

        return new ProjectInfo(
            Name: Path.GetFileName(dir),
            Path: dir,
            Customer: customer,
            Solutions: Files(dir, "*.slnx", "*.sln"),
            Workspaces: Files(dir, "*.code-workspace"),
            HasGit: Directory.Exists(Path.Combine(dir, ".git")) || File.Exists(Path.Combine(dir, ".git")),
            HasClaudeMd: File.Exists(Path.Combine(dir, "CLAUDE.md")));
    }
}
