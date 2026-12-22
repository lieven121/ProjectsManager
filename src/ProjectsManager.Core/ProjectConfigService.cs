using System.Text.Json;
using System.Text.Json.Serialization;
using ProjectsManager.Core.Models;

namespace ProjectsManager.Core;

/// <summary>Reads and writes .projectsmanager.json and .projectsmanager.local.json in a project's root.</summary>
public static class ProjectConfigService
{
    public const string TeamFileName = ".projectsmanager.json";
    public const string LocalFileName = ".projectsmanager.local.json";

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        // Keep & and < readable in a file people edit by hand.
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static string TeamFile(string projectPath) => Path.Combine(projectPath, TeamFileName);
    public static string LocalFile(string projectPath) => Path.Combine(projectPath, LocalFileName);

    public sealed record LoadResult(ProjectConfig Merged, ProjectConfig? Team, ProjectConfig? Local, string? Error);

    public static LoadResult Load(string projectPath)
    {
        string? error = null;
        var team = Read(TeamFile(projectPath), ref error);
        var local = Read(LocalFile(projectPath), ref error);
        return new LoadResult(ProjectConfig.Merge(team, local), team, local, error);
    }

    private static ProjectConfig? Read(string path, ref string? error)
    {
        if (!File.Exists(path)) return null;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return JsonSerializer.Deserialize<ProjectConfig>(fs, Options) ?? new ProjectConfig();
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            error = $"{Path.GetFileName(path)}: {e.Message}";
            return null;
        }
    }

    public static string Serialize(ProjectConfig config) => JsonSerializer.Serialize(config, Options) + "\n";

    /// <summary>Saves the team or local file. The local file is added to .git/info/exclude when git does not ignore it yet.</summary>
    public static async Task SaveAsync(string projectPath, ProjectConfig config, bool local, CancellationToken ct = default)
    {
        var path = local ? LocalFile(projectPath) : TeamFile(projectPath);
        FileUtil.WriteAllTextAtomic(path, Serialize(config));
        if (local) await EnsureIgnoredAsync(projectPath, LocalFileName, ct);
    }

    /// <summary>Adds a script to the team or local file, replacing one with the same name.</summary>
    public static async Task AddScriptAsync(string projectPath, ScriptDef script, bool local, CancellationToken ct = default)
    {
        var loaded = Load(projectPath);
        var target = (local ? loaded.Local : loaded.Team) ?? new ProjectConfig();
        target.Scripts.RemoveAll(s => string.Equals(s.Name, script.Name, StringComparison.OrdinalIgnoreCase));
        target.Scripts.Add(script with { Local = false });
        await SaveAsync(projectPath, target, local, ct);
    }

    public static async Task RemoveScriptAsync(string projectPath, string name, bool local, CancellationToken ct = default)
    {
        var loaded = Load(projectPath);
        var target = local ? loaded.Local : loaded.Team;
        if (target == null) return;
        if (target.Scripts.RemoveAll(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase)) > 0)
            await SaveAsync(projectPath, target, local, ct);
    }

    /// <summary>Keeps a personal file out of git through .git/info/exclude (local to this clone, unlike .gitignore).</summary>
    public static async Task<bool> EnsureIgnoredAsync(string projectPath, string fileName, CancellationToken ct = default)
    {
        if (!ProjectScanner.IsGitRepo(projectPath)) return false;
        if (await GitService.IsIgnoredAsync(projectPath, fileName, ct)) return false;
        var exclude = await GitService.GitPathAsync(projectPath, "info/exclude", ct);
        if (exclude == null) return false;
        Directory.CreateDirectory(Path.GetDirectoryName(exclude)!);
        var existing = File.Exists(exclude) ? await File.ReadAllTextAsync(exclude, ct) : "";
        var line = "/" + fileName;
        if (existing.Split('\n').Any(l => l.Trim() == line)) return false;
        var prefix = existing.Length > 0 && !existing.EndsWith('\n') ? "\n" : "";
        await File.AppendAllTextAsync(exclude, $"{prefix}# ProjectsManager personal settings\n{line}\n", ct);
        return true;
    }
}
