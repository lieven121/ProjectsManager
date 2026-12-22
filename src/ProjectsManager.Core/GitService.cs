using System.Text.RegularExpressions;
using ProjectsManager.Core.Models;

namespace ProjectsManager.Core;

/// <summary>Git operations through the git command line.</summary>
public static partial class GitService
{
    public static string GitExe { get; set; } = "git";

    private static Task<ProcessOutput> Git(string repo, CancellationToken ct, params string[] args) =>
        ProcessRunner.RunAsync(GitExe, args, repo, ct: ct);

    private static Task<ProcessOutput> Git(string repo, TimeSpan timeout, CancellationToken ct, params string[] args) =>
        ProcessRunner.RunAsync(GitExe, args, repo, timeout, ct);

    public static async Task<GitStatus> GetStatusAsync(string repo, CancellationToken ct = default)
    {
        var r = await Git(repo, ct, "status", "--porcelain=v2", "--branch");
        return r.Success ? ParseStatus(r.StdOut) : GitStatus.None;
    }

    internal static GitStatus ParseStatus(string porcelain)
    {
        string? branch = null, upstream = null;
        int ahead = 0, behind = 0, changes = 0;
        foreach (var line in porcelain.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (line.StartsWith("# branch.head "))
            {
                branch = line["# branch.head ".Length..];
                if (branch == "(detached)") branch = "detached HEAD";
            }
            else if (line.StartsWith("# branch.upstream ")) upstream = line["# branch.upstream ".Length..];
            else if (line.StartsWith("# branch.ab "))
            {
                var m = AheadBehind().Match(line);
                if (m.Success)
                {
                    ahead = int.Parse(m.Groups[1].Value);
                    behind = int.Parse(m.Groups[2].Value);
                }
            }
            else if (!line.StartsWith('#')) changes++;
        }
        return new GitStatus(branch, upstream, ahead, behind, changes);
    }

    public static async Task<GitResult> FetchAsync(string repo, CancellationToken ct = default)
    {
        var r = await Git(repo, TimeSpan.FromMinutes(3), ct, "fetch", "--prune", "--quiet");
        return new GitResult(r.Success, Combine(r));
    }

    /// <summary>Fast-forward only: never creates a merge commit or leaves conflicts behind.</summary>
    public static async Task<GitResult> PullAsync(string repo, CancellationToken ct = default)
    {
        var r = await Git(repo, TimeSpan.FromMinutes(5), ct, "pull", "--ff-only");
        return new GitResult(r.Success, Combine(r));
    }

    public static async Task<IReadOnlyList<GitCommit>> GetIncomingAsync(string repo, int max = 50, CancellationToken ct = default)
    {
        var r = await Git(repo, ct, "log", $"--max-count={max}", "--format=%h%x1f%s%x1f%an%x1f%cr", "HEAD..@{u}");
        if (!r.Success) return [];
        return r.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.TrimEnd('\r').Split('\x1f'))
            .Where(p => p.Length == 4)
            .Select(p => new GitCommit(p[0], p[1], p[2], p[3]))
            .ToList();
    }

    public static async Task<IReadOnlyList<GitBranch>> GetBranchesAsync(string repo, CancellationToken ct = default)
    {
        var local = await Git(repo, ct, "for-each-ref", "--format=%(HEAD)%1f%(refname:short)%1f%(upstream:short)%1f%(upstream:track,nobracket)", "refs/heads");
        var remote = await Git(repo, ct, "for-each-ref", "--format=%(refname:short)%1f%(symref)", "refs/remotes");
        var result = new List<GitBranch>();
        var tracked = new HashSet<string>(StringComparer.Ordinal);

        if (local.Success)
        {
            foreach (var line in local.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var p = line.TrimEnd('\r').Split('\x1f');
                if (p.Length < 4) continue;
                var (ahead, behind, gone) = ParseTrack(p[3]);
                var upstream = p[2].Length > 0 ? p[2] : null;
                if (upstream != null) tracked.Add(upstream);
                tracked.Add("origin/" + p[1]);
                result.Add(new GitBranch(p[1], p[0] == "*", false, upstream, ahead, behind, gone));
            }
        }
        if (remote.Success)
        {
            foreach (var line in remote.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var p = line.TrimEnd('\r').Split('\x1f');
                // Skip symbolic refs such as origin/HEAD, and remotes with a local branch.
                if (p.Length < 2 || p[1].Length > 0 || !p[0].Contains('/') || tracked.Contains(p[0])) continue;
                result.Add(new GitBranch(p[0], false, true, null, 0, 0, false));
            }
        }
        return result.OrderByDescending(b => b.IsCurrent).ThenBy(b => b.IsRemoteOnly).ThenBy(b => b.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    internal static (int Ahead, int Behind, bool Gone) ParseTrack(string track)
    {
        if (track.Contains("gone")) return (0, 0, true);
        int ahead = 0, behind = 0;
        var a = Regex.Match(track, @"ahead (\d+)");
        var b = Regex.Match(track, @"behind (\d+)");
        if (a.Success) ahead = int.Parse(a.Groups[1].Value);
        if (b.Success) behind = int.Parse(b.Groups[1].Value);
        return (ahead, behind, false);
    }

    /// <summary>Switches branch. A remote-only branch (origin/x) gets a local tracking branch x.</summary>
    public static async Task<GitResult> CheckoutAsync(string repo, GitBranch branch, CancellationToken ct = default)
    {
        ProcessOutput r;
        if (branch.IsRemoteOnly)
        {
            var local = branch.Name[(branch.Name.IndexOf('/') + 1)..];
            r = await Git(repo, ct, "switch", "--track", "-c", local, branch.Name);
        }
        else
        {
            r = await Git(repo, ct, "switch", branch.Name);
        }
        return new GitResult(r.Success, Combine(r));
    }

    public static async Task<GitResult> CreateBranchAsync(string repo, string name, CancellationToken ct = default)
    {
        var check = await Git(repo, ct, "check-ref-format", "--branch", name);
        if (!check.Success) return GitResult.Fail($"'{name}' is not a valid branch name.");
        var r = await Git(repo, ct, "switch", "-c", name);
        return new GitResult(r.Success, Combine(r));
    }

    // ---- Used by versions, releases and the project file ----

    public static async Task<IReadOnlyList<string>> ListTagsAsync(string repo, CancellationToken ct = default)
    {
        var r = await Git(repo, ct, "tag", "--list");
        return r.Success ? Lines(r.StdOut) : [];
    }

    /// <summary>Tags pointing at commits reachable from HEAD.</summary>
    public static async Task<IReadOnlyList<string>> ListMergedTagsAsync(string repo, CancellationToken ct = default)
    {
        var r = await Git(repo, ct, "tag", "--merged", "HEAD");
        return r.Success ? Lines(r.StdOut) : [];
    }

    public static async Task<int> CountCommitsAsync(string repo, string range, CancellationToken ct = default)
    {
        var r = await Git(repo, ct, "rev-list", "--count", range);
        return r.Success && int.TryParse(r.StdOut.Trim(), out var n) ? n : 0;
    }

    public static async Task<IReadOnlyList<GitCommit>> LogAsync(string repo, string range, int max = 200, CancellationToken ct = default)
    {
        var r = await Git(repo, ct, "log", $"--max-count={max}", "--no-merges", "--format=%h%x1f%s%x1f%an%x1f%cr", range);
        if (!r.Success) return [];
        return Lines(r.StdOut).Select(l => l.Split('\x1f')).Where(p => p.Length == 4)
            .Select(p => new GitCommit(p[0], p[1], p[2], p[3])).ToList();
    }

    /// <summary>Files changed between the merge base of <paramref name="baseRef"/> and HEAD.</summary>
    public static async Task<int> ChangedFilesAsync(string repo, string baseRef, CancellationToken ct = default)
    {
        var r = await Git(repo, ct, "diff", "--name-only", $"{baseRef}...HEAD");
        return r.Success ? Lines(r.StdOut).Count : 0;
    }

    public static async Task<bool> RefExistsAsync(string repo, string reference, CancellationToken ct = default) =>
        (await Git(repo, ct, "rev-parse", "--verify", "--quiet", reference)).Success;

    /// <summary>The configured main branch, else main, else master (local or on origin).</summary>
    public static async Task<string?> DetectMainBranchAsync(string repo, string? configured = null, CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(configured)) return configured;
        foreach (var name in new[] { "main", "master" })
        {
            if (await RefExistsAsync(repo, "refs/heads/" + name, ct) || await RefExistsAsync(repo, "refs/remotes/origin/" + name, ct))
                return name;
        }
        return null;
    }

    public static async Task<bool> IsIgnoredAsync(string repo, string relativePath, CancellationToken ct = default) =>
        (await Git(repo, ct, "check-ignore", "-q", relativePath)).ExitCode == 0;

    /// <summary>Full path of a file inside the git directory (works for worktrees too).</summary>
    public static async Task<string?> GitPathAsync(string repo, string gitPath, CancellationToken ct = default)
    {
        var r = await Git(repo, ct, "rev-parse", "--git-path", gitPath);
        if (!r.Success) return null;
        var p = r.StdOut.Trim();
        return Path.IsPathRooted(p) ? p : Path.GetFullPath(Path.Combine(repo, p));
    }

    /// <summary>Stages the given paths (including deletions) and commits only those.</summary>
    public static async Task<GitResult> CommitPathsAsync(string repo, IEnumerable<string> relativePaths, string message, CancellationToken ct = default)
    {
        var paths = relativePaths.ToList();
        var add = await Git(repo, ct, ["add", "-A", "--", .. paths]);
        if (!add.Success) return new GitResult(false, Combine(add));
        var commit = await Git(repo, ct, ["commit", "-m", message, "--", .. paths]);
        return new GitResult(commit.Success, Combine(commit));
    }

    public static async Task<GitResult> CreateTagAsync(string repo, string name, string message, CancellationToken ct = default)
    {
        var r = await Git(repo, ct, "tag", "-a", name, "-m", message);
        return new GitResult(r.Success, Combine(r));
    }

    /// <summary>Pushes the current branch and its annotated tags.</summary>
    public static Task<GitResult> PushWithTagsAsync(string repo, CancellationToken ct = default) => PushAsync(repo, publish: false, ct);

    /// <summary>
    /// Pushes the current branch and the annotated tags on it (release tags).
    /// With <paramref name="publish"/> the branch has no upstream yet: push it to origin and track it.
    /// </summary>
    public static async Task<GitResult> PushAsync(string repo, bool publish, CancellationToken ct = default)
    {
        string[] args = publish ? ["push", "--follow-tags", "-u", "origin", "HEAD"] : ["push", "--follow-tags"];
        var r = await Git(repo, TimeSpan.FromMinutes(5), ct, args);
        return new GitResult(r.Success, Combine(r));
    }

    /// <summary>Local tags that origin doesn't have. Empty when origin can't be reached.</summary>
    public static async Task<IReadOnlyList<string>> UnpushedTagsAsync(string repo, CancellationToken ct = default)
    {
        var local = await ListTagsAsync(repo, ct);
        if (local.Count == 0) return [];
        var r = await Git(repo, TimeSpan.FromSeconds(30), ct, "ls-remote", "--tags", "--refs", "origin");
        if (!r.Success) return [];
        var remote = Lines(r.StdOut)
            .Select(l => l.Split('\t') is [_, var name] ? name.Replace("refs/tags/", "") : null)
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);
        return local.Where(t => !remote.Contains(t)).ToList();
    }

    private static List<string> Lines(string s) =>
        s.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).ToList();

    private static string Combine(ProcessOutput r)
    {
        var text = string.Join("\n", new[] { r.StdOut.Trim(), r.StdErr.Trim() }.Where(s => s.Length > 0));
        return text.Length > 0 ? text : (r.Success ? "Done." : $"git exited with code {r.ExitCode}.");
    }

    [GeneratedRegex(@"\+(\d+) -(\d+)")]
    private static partial Regex AheadBehind();
}
