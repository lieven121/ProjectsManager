using System.Text.Json;
using ProjectsManager.Core.Models;

namespace ProjectsManager.Core;

/// <summary>Suggests run scripts from what is in the project: dotnet tools, DbUpdate and AppHost projects, npm scripts.</summary>
public static class ScriptDetector
{
    private static readonly HashSet<string> Skip = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", "bin", "obj", ".git", ".vs", ".idea", "packages", "dist", "vendor", "wwwroot", "TestResults",
    };

    public static IReadOnlyList<ScriptDef> Detect(string projectPath, int maxDepth = 4)
    {
        var found = new List<ScriptDef>();
        Walk(projectPath, projectPath, 0, maxDepth, found);
        // Same command in the same folder only once.
        return found
            .GroupBy(s => (s.Command.ToLowerInvariant(), (s.Cwd ?? "").ToLowerInvariant()))
            .Select(g => g.First())
            .OrderBy(s => Order(s))
            .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static int Order(ScriptDef s) =>
        s.Command.StartsWith("dotnet tool", StringComparison.OrdinalIgnoreCase) ? 0
        : s.Command.StartsWith("dotnet run", StringComparison.OrdinalIgnoreCase) ? 1
        : 2;

    private static void Walk(string root, string dir, int depth, int maxDepth, List<ScriptDef> found)
    {
        string rel = Path.GetRelativePath(root, dir);
        if (rel == ".") rel = "";
        var label = rel.Length == 0 ? Path.GetFileName(root) : Path.GetFileName(dir);

        try
        {
            var tools = Path.Combine(dir, ".config", "dotnet-tools.json");
            if (File.Exists(tools)) found.AddRange(DotnetTools(tools, rel, label));

            foreach (var csproj in Directory.EnumerateFiles(dir, "*.csproj"))
            {
                var name = Path.GetFileNameWithoutExtension(csproj);
                var file = Path.GetFileName(csproj);
                if (name.Contains("DbUpdate", StringComparison.OrdinalIgnoreCase))
                    found.Add(new ScriptDef { Name = $"DB update ({name})", Command = $"dotnet run --project {Quote(file)}", Cwd = rel, Output = ScriptOutput.Terminal, Confirm = true });
                else if (name.EndsWith(".AppHost", StringComparison.OrdinalIgnoreCase))
                    found.Add(new ScriptDef { Name = $"Run {name}", Command = $"dotnet run --project {Quote(file)}", Cwd = rel, Output = ScriptOutput.Terminal });
            }

            var pkg = Path.Combine(dir, "package.json");
            if (File.Exists(pkg)) found.AddRange(NpmScripts(pkg, rel, label));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }

        if (depth >= maxDepth) return;
        IEnumerable<string> children;
        try { children = Directory.EnumerateDirectories(dir); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
        foreach (var child in children)
        {
            var n = Path.GetFileName(child);
            if (Skip.Contains(n) || (n.StartsWith('.') && n != ".config")) continue;
            if (n == ".config") continue; // read above through its parent
            Walk(root, child, depth + 1, maxDepth, found);
        }
    }

    private static IEnumerable<ScriptDef> DotnetTools(string file, string rel, string label)
    {
        using var doc = TryParse(file);
        if (doc == null || !doc.RootElement.TryGetProperty("tools", out var tools) || tools.ValueKind != JsonValueKind.Object) return [];
        var list = new List<ScriptDef>();
        foreach (var tool in tools.EnumerateObject())
        {
            if (!tool.Value.TryGetProperty("commands", out var commands) || commands.ValueKind != JsonValueKind.Array) continue;
            foreach (var c in commands.EnumerateArray())
            {
                var cmd = c.GetString();
                if (string.IsNullOrWhiteSpace(cmd)) continue;
                list.Add(new ScriptDef { Name = $"{cmd} ({label})", Command = $"dotnet tool run {cmd}", Cwd = rel, Output = ScriptOutput.App });
            }
        }
        return list;
    }

    private static IEnumerable<ScriptDef> NpmScripts(string file, string rel, string label)
    {
        using var doc = TryParse(file);
        if (doc == null || !doc.RootElement.TryGetProperty("scripts", out var scripts) || scripts.ValueKind != JsonValueKind.Object) return [];
        return scripts.EnumerateObject()
            .Where(p => !p.Name.StartsWith("pre") && !p.Name.StartsWith("post"))
            .Select(p => new ScriptDef { Name = $"npm {p.Name} ({label})", Command = $"npm run {p.Name}", Cwd = rel, Output = ScriptOutput.Terminal })
            .ToList();
    }

    private static JsonDocument? TryParse(string file)
    {
        try
        {
            return JsonDocument.Parse(File.ReadAllText(file), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        }
        catch (Exception e) when (e is JsonException or IOException) { return null; }
    }

    private static string Quote(string s) => s.Contains(' ') ? $"\"{s}\"" : s;
}
