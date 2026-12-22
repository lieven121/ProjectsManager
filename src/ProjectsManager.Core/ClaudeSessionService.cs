using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using ProjectsManager.Core.Models;

namespace ProjectsManager.Core;

/// <summary>Reads Claude Code's session files in %USERPROFILE%\.claude\projects\&lt;encoded path&gt;\*.jsonl (or under CLAUDE_CONFIG_DIR when set, as Claude Code does).</summary>
public static partial class ClaudeSessionService
{
    private static readonly ConcurrentDictionary<string, (DateTime Stamp, long Size, ClaudeSession Session)> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static string ProjectsRoot { get; set; } = Path.Combine(
        Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") is { Length: > 0 } configDir
            ? configDir
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude"),
        "projects");

    /// <summary>Claude Code's folder name for a project path: every character that is not a letter or digit becomes '-'.</summary>
    public static string EncodePath(string projectPath) => NonAlphanumeric().Replace(projectPath.TrimEnd('\\', '/'), "-");

    public static string SessionFolder(string projectPath) => Path.Combine(ProjectsRoot, EncodePath(projectPath));

    public static int Count(string projectPath)
    {
        var dir = SessionFolder(projectPath);
        return Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "*.jsonl").Count(f => !Path.GetFileName(f).StartsWith("agent-")) : 0;
    }

    public static IReadOnlyList<ClaudeSession> List(string projectPath, int max = 20)
    {
        var dir = SessionFolder(projectPath);
        if (!Directory.Exists(dir)) return [];
        return new DirectoryInfo(dir).EnumerateFiles("*.jsonl")
            .Where(f => !f.Name.StartsWith("agent-"))
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .Take(max)
            .Select(Read)
            .OfType<ClaudeSession>()
            .ToList();
    }

    private static ClaudeSession? Read(FileInfo file)
    {
        if (Cache.TryGetValue(file.FullName, out var c) && c.Stamp == file.LastWriteTimeUtc && c.Size == file.Length)
            return c.Session;
        try
        {
            var session = Parse(Path.GetFileNameWithoutExtension(file.Name), file.LastWriteTime, ReadLines(file.FullName));
            Cache[file.FullName] = (file.LastWriteTimeUtc, file.Length, session);
            return session;
        }
        catch (IOException) { return null; }
    }

    private static IEnumerable<string> ReadLines(string path)
    {
        // The file is being written by a running session; open it shared.
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(fs);
        while (reader.ReadLine() is { } line) yield return line;
    }

    internal static ClaudeSession Parse(string id, DateTime lastWrite, IEnumerable<string> lines)
    {
        string? customTitle = null, aiTitle = null, summary = null, firstPrompt = null, lastPrompt = null, branch = null;
        var prompts = 0;

        foreach (var line in lines)
        {
            // Cheap filter before parsing: most lines are tool results and API bookkeeping.
            if (!line.Contains("\"type\":\"user\"") && !line.Contains("title\"") && !line.Contains("\"summary\"")
                && !line.Contains("\"last-prompt\"")) continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                var type = root.TryGetProperty("type", out var t) ? t.GetString() : null;
                switch (type)
                {
                    case "custom-title":
                        customTitle = Str(root, "customTitle") ?? Str(root, "title") ?? customTitle;
                        break;
                    case "ai-title":
                        aiTitle = Str(root, "aiTitle") ?? aiTitle;
                        break;
                    case "summary":
                        summary = Str(root, "summary") ?? summary;
                        break;
                    case "last-prompt":
                        lastPrompt = Str(root, "lastPrompt") ?? lastPrompt;
                        break;
                    case "user":
                        // "HEAD" is what Claude Code records in a repo without commits or with a detached head.
                        if (Str(root, "gitBranch") is { Length: > 0 } b && b != "HEAD") branch = b;
                        if (root.TryGetProperty("isSidechain", out var side) && side.ValueKind == JsonValueKind.True) break;
                        var text = PromptText(root);
                        if (text == null) break;
                        prompts++;
                        firstPrompt ??= text;
                        lastPrompt = text;
                        break;
                }
            }
            catch (JsonException) { /* a line still being written */ }
        }

        var title = customTitle ?? aiTitle ?? summary ?? firstPrompt ?? "(empty session)";
        return new ClaudeSession(id, OneLine(title, 160), lastPrompt == null ? null : OneLine(lastPrompt, 200), lastWrite, prompts, branch);
    }

    /// <summary>The text of a prompt the person typed; null for tool results and system-injected messages.</summary>
    private static string? PromptText(JsonElement root)
    {
        if (!root.TryGetProperty("message", out var msg) || !msg.TryGetProperty("content", out var content)) return null;
        string? text = content.ValueKind switch
        {
            JsonValueKind.String => content.GetString(),
            JsonValueKind.Array => content.EnumerateArray()
                .Where(e => e.TryGetProperty("type", out var ty) && ty.GetString() == "text")
                .Select(e => Str(e, "text")).FirstOrDefault(s => s != null),
            _ => null,
        };
        if (string.IsNullOrWhiteSpace(text)) return null;
        var trimmed = text.TrimStart();
        if (trimmed.StartsWith('<') || trimmed.StartsWith("Caveat:")) return null;
        return text;
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static string OneLine(string text, int max)
    {
        var s = Whitespace().Replace(text, " ").Trim();
        return s.Length <= max ? s : s[..(max - 1)].TrimEnd() + "…";
    }

    [GeneratedRegex("[^a-zA-Z0-9]")]
    private static partial Regex NonAlphanumeric();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
