namespace ProjectsManager.Core.Models;

/// <summary>A project folder found on disk.</summary>
public sealed record ProjectInfo(
    string Name,
    string Path,
    string Customer,
    IReadOnlyList<string> Solutions,
    IReadOnlyList<string> Workspaces,
    bool HasGit,
    bool HasClaudeMd);

public sealed record GitStatus(
    string? Branch,
    string? Upstream,
    int Ahead,
    int Behind,
    int Changes)
{
    public static readonly GitStatus None = new(null, null, 0, 0, 0);
    public bool IsBehind => Behind > 0;
}

public sealed record GitBranch(string Name, bool IsCurrent, bool IsRemoteOnly, string? Upstream, int Ahead, int Behind, bool UpstreamGone)
{
    public bool HasAhead => Ahead > 0;
    public bool HasBehind => Behind > 0;
}

public sealed record GitCommit(string Sha, string Subject, string Author, string When);

public sealed record GitResult(bool Success, string Output)
{
    public static GitResult Fail(string message) => new(false, message);
}

public sealed record ClaudeSession(
    string Id,
    string Title,
    string? LastPrompt,
    DateTime LastActivity,
    int Prompts,
    string? Branch);

public sealed record NoteFile(string RelativePath, string FullPath)
{
    public string Name => System.IO.Path.GetFileName(RelativePath);
    public string? Folder => System.IO.Path.GetDirectoryName(RelativePath) is { Length: > 0 } d ? d : null;
    public bool IsReadme => string.Equals(RelativePath, NotesService.ReadmeName, StringComparison.OrdinalIgnoreCase);
}
