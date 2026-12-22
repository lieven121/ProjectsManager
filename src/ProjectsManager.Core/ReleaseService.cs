using System.Text;
using ProjectsManager.Core.Models;

namespace ProjectsManager.Core;

public sealed record ReleasePlan(
    SemVersion Version,
    string Tag,
    string NotesFile,
    IReadOnlyList<string> VersionFiles,
    IReadOnlyList<UnreleasedFragment> FragmentsToRemove,
    string? OpenNotesToClear,
    IReadOnlyList<string> Problems)
{
    public bool CanApply => Problems.Count == 0;

    public IEnumerable<string> Steps()
    {
        yield return $"Write release notes to {NotesFile}";
        foreach (var f in VersionFiles) yield return $"Set version {Version} in {f}";
        foreach (var f in FragmentsToRemove) yield return $"Remove merged fragment {f.RelativePath}";
        if (OpenNotesToClear != null) yield return $"Empty {OpenNotesToClear}";
        yield return $"Commit \"Release {Tag}\"";
        yield return $"Create annotated tag {Tag}";
    }
}

public sealed record ReleaseResult(bool Success, string Message, IReadOnlyList<string> Log);

/// <summary>Prepares and applies a release: notes, version files, commit and tag. Pushing is separate.</summary>
public static class ReleaseService
{
    public static SemVersion NextVersion(VersionInfo info, ReleaseBump bump) =>
        (info.LatestVersion ?? new SemVersion(0, 0, 0)).Bump(bump);

    public static async Task<ReleasePlan> PlanAsync(string projectPath, VersionInfo info, SemVersion version, CancellationToken ct = default)
    {
        var problems = new List<string>();
        var tag = info.TagFor(version);
        if (!info.OnMainBranch)
            problems.Add($"Releases are made on {info.MainBranch ?? "the main branch"}; you are on {info.CurrentBranch ?? "no branch"}.");
        var status = await GitService.GetStatusAsync(projectPath, ct);
        if (status.Changes > 0) problems.Add($"There are {status.Changes} uncommitted changes. Commit or stash them first.");
        if (status.Behind > 0) problems.Add($"The branch is {status.Behind} commits behind {status.Upstream}. Pull first.");
        if ((await GitService.ListTagsAsync(projectPath, ct)).Contains(tag)) problems.Add($"Tag {tag} already exists.");
        if (info.LatestVersion != null && version.CompareTo(info.LatestVersion) <= 0) problems.Add($"{version} is not newer than {info.LatestTag}.");

        var folder = info.ReleaseNotesFolder ?? Path.Combine(projectPath, "ReleaseNotes");
        var notesFile = Path.GetRelativePath(projectPath, Path.Combine(folder, info.NotesFileNameFor(version)));
        var open = info.OpenNotesFile != null && new FileInfo(info.OpenNotesFile).Length > 0 ? Path.GetRelativePath(projectPath, info.OpenNotesFile) : null;
        return new ReleasePlan(version, tag, notesFile, info.Files.Where(f => f.Version != null).Select(f => f.RelativePath).ToList(),
            info.Unreleased, open, problems);
    }

    /// <summary>A first draft: date, the branch fragments, the open notes and the commits since the last tag.</summary>
    public static async Task<string> DraftNotesAsync(string projectPath, VersionInfo info, SemVersion version, CancellationToken ct = default)
    {
        var sb = new StringBuilder();
        sb.Append("# ").Append(info.TagFor(version)).Append("\n\n");
        sb.Append(DateTime.Now.ToString("yyyy/MM/dd")).Append("\n\n");

        if (info.Unreleased.Count > 0)
        {
            sb.Append("## Highlights\n\n");
            foreach (var f in info.Unreleased)
            {
                var text = (await File.ReadAllTextAsync(f.FullPath, ct)).ReplaceLineEndings("\n").Trim();
                if (text.Length == 0) continue;
                sb.Append(DemoteHeadings(text)).Append("\n\n");
            }
        }

        if (info.OpenNotesFile != null && File.Exists(info.OpenNotesFile))
        {
            var open = (await File.ReadAllTextAsync(info.OpenNotesFile, ct)).ReplaceLineEndings("\n").Trim();
            if (open.Length > 0) sb.Append("## Deployment notes\n\n").Append(open).Append("\n\n");
        }

        var range = info.LatestTag != null ? $"{info.LatestTag}..HEAD" : "HEAD";
        var commits = await GitService.LogAsync(projectPath, range, 100, ct);
        if (commits.Count > 0)
        {
            sb.Append("## Commits\n\n");
            foreach (var c in commits) sb.Append("- ").Append(c.Subject).Append(" (").Append(c.Sha).Append(")\n");
            sb.Append('\n');
        }
        return sb.ToString().TrimEnd() + "\n";
    }

    /// <summary>Headings in a fragment move two levels down so they sit under "## Highlights".</summary>
    internal static string DemoteHeadings(string markdown) =>
        string.Join("\n", markdown.Split('\n').Select(l => l.StartsWith('#') ? "##" + l : l));

    public static async Task<ReleaseResult> ApplyAsync(string projectPath, ReleasePlan plan, string notesMarkdown, CancellationToken ct = default)
    {
        var log = new List<string>();
        if (!plan.CanApply) return new ReleaseResult(false, string.Join(" ", plan.Problems), log);
        var touched = new List<string>();
        try
        {
            var notesFull = Path.Combine(projectPath, plan.NotesFile);
            FileUtil.WriteAllTextAtomic(notesFull, notesMarkdown.ReplaceLineEndings("\n"));
            touched.Add(plan.NotesFile);
            log.Add($"Wrote {plan.NotesFile}");

            foreach (var f in plan.VersionFiles)
            {
                var changed = VersionService.WriteVersion(projectPath, f, plan.Version);
                touched.AddRange(changed);
                log.Add(changed.Count > 0 ? $"Set {plan.Version} in {string.Join(", ", changed)}" : $"{f} already at {plan.Version}");
            }

            foreach (var frag in plan.FragmentsToRemove)
            {
                if (!File.Exists(frag.FullPath)) continue;
                File.Delete(frag.FullPath);
                touched.Add(frag.RelativePath);
                log.Add($"Removed {frag.RelativePath}");
            }

            if (plan.OpenNotesToClear != null)
            {
                File.WriteAllText(Path.Combine(projectPath, plan.OpenNotesToClear), "");
                touched.Add(plan.OpenNotesToClear);
                log.Add($"Emptied {plan.OpenNotesToClear}");
            }

            var commit = await GitService.CommitPathsAsync(projectPath, touched.Distinct(StringComparer.OrdinalIgnoreCase), $"Release {plan.Tag}", ct);
            if (!commit.Success) return new ReleaseResult(false, "Commit failed: " + commit.Output + " The files are changed but nothing was committed.", log);
            log.Add($"Committed \"Release {plan.Tag}\"");

            var tag = await GitService.CreateTagAsync(projectPath, plan.Tag, $"Release {plan.Tag}", ct);
            if (!tag.Success) return new ReleaseResult(false, "Tag failed: " + tag.Output, log);
            log.Add($"Tagged {plan.Tag}");
            return new ReleaseResult(true, $"Released {plan.Tag} locally. Push to share it.", log);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new ReleaseResult(false, e.Message, log);
        }
    }
}
