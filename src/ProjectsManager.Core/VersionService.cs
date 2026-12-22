using System.Text.Json;
using System.Text.RegularExpressions;
using ProjectsManager.Core.Models;

namespace ProjectsManager.Core;

/// <summary>A semantic version (major.minor.patch[-prerelease]); build metadata is ignored.</summary>
public sealed partial record SemVersion(int Major, int Minor, int Patch, string? Prerelease = null) : IComparable<SemVersion>
{
    public static SemVersion? TryParse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var m = Pattern().Match(text.Trim());
        if (!m.Success) return null;
        return new SemVersion(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value),
            m.Groups[4].Success ? m.Groups[4].Value : null);
    }

    /// <summary>Parses a tag such as V1.0.6 or v2.1.0-rc.1; returns null for tags like "staging".</summary>
    public static SemVersion? FromTag(string tag) =>
        tag.Length > 1 && (tag[0] is 'v' or 'V') ? TryParse(tag[1..]) : TryParse(tag);

    public bool IsPrerelease => Prerelease != null;

    public SemVersion Bump(ReleaseBump bump) => bump switch
    {
        ReleaseBump.Major => new(Major + 1, 0, 0),
        ReleaseBump.Minor => new(Major, Minor + 1, 0),
        // A prerelease of x.y.z is released as x.y.z itself.
        _ => IsPrerelease ? new(Major, Minor, Patch) : new(Major, Minor, Patch + 1),
    };

    public int CompareTo(SemVersion? other)
    {
        if (other is null) return 1;
        var c = Major.CompareTo(other.Major);
        if (c == 0) c = Minor.CompareTo(other.Minor);
        if (c == 0) c = Patch.CompareTo(other.Patch);
        if (c != 0) return c;
        if (Prerelease == other.Prerelease) return 0;
        if (Prerelease == null) return 1;  // 1.0.0 > 1.0.0-rc.1
        if (other.Prerelease == null) return -1;
        return string.CompareOrdinal(Prerelease, other.Prerelease);
    }

    public override string ToString() => Prerelease == null ? $"{Major}.{Minor}.{Patch}" : $"{Major}.{Minor}.{Patch}-{Prerelease}";

    [GeneratedRegex(@"^(\d+)\.(\d+)\.(\d+)(?:-([0-9A-Za-z.-]+))?(?:\+[0-9A-Za-z.-]+)?$")]
    private static partial Regex Pattern();
}

public enum ReleaseBump
{
    Patch,
    Minor,
    Major,
}

public sealed record VersionFile(string RelativePath, string? Version, string Kind);

public sealed record ReleaseNoteFile(string RelativePath, string FullPath, SemVersion? Version);

public sealed record UnreleasedFragment(string Branch, string RelativePath, string FullPath);

public sealed record VersionInfo
{
    public bool Applies { get; init; }
    public string TagPrefix { get; init; } = "v";
    public string? MainBranch { get; init; }
    public string? CurrentBranch { get; init; }
    public bool OnMainBranch => CurrentBranch != null && string.Equals(CurrentBranch, MainBranch, StringComparison.Ordinal);

    /// <summary>The newest version tag reachable from HEAD.</summary>
    public string? LatestTag { get; init; }
    public SemVersion? LatestVersion { get; init; }
    public int CommitsSinceTag { get; init; }

    /// <summary>The newest version tag in the whole repository (may be on another branch).</summary>
    public string? NewestTagAnywhere { get; init; }

    public IReadOnlyList<VersionFile> Files { get; init; } = [];
    public string? ReleaseNotesFolder { get; init; }
    public string ReleaseNotesFileName { get; init; } = "{tag}.md";
    public string UnreleasedFolderName { get; init; } = "unreleased";
    public IReadOnlyList<ReleaseNoteFile> ReleaseNotes { get; init; } = [];
    public IReadOnlyList<UnreleasedFragment> Unreleased { get; init; } = [];

    /// <summary>A loose "open.md" with notes for the next release (a common convention).</summary>
    public string? OpenNotesFile { get; init; }

    public IReadOnlyList<string> Warnings { get; init; } = [];

    public string Display => LatestTag == null ? "no version tag" : CommitsSinceTag > 0 ? $"{LatestTag} +{CommitsSinceTag}" : LatestTag;

    public string TagFor(SemVersion v) => TagPrefix + v;

    public string NotesFileNameFor(SemVersion v) =>
        ReleaseNotesFileName.Replace("{tag}", TagFor(v)).Replace("{version}", v.ToString());

    public string? FragmentPathFor(string branch) =>
        ReleaseNotesFolder == null ? null : Path.Combine(ReleaseNotesFolder, UnreleasedFolderName, BranchSlug(branch) + ".md");

    public static string BranchSlug(string branch) => FileUtil.SafeName(branch.Replace('/', '-').Replace('\\', '-'));
}

/// <summary>Reads version information from git tags, version files and release-note folders.</summary>
public static partial class VersionService
{
    private static readonly string[] NotesFolderNames = ["ReleaseNotes", "Release Notes", "release-notes", "releasenotes", "Changelog"];

    public static async Task<VersionInfo> GetAsync(string projectPath, ProjectConfig? config, CancellationToken ct = default)
    {
        var cfg = config?.Version;
        if (cfg?.Disabled == true) return new VersionInfo { Applies = false };
        var isGit = ProjectScanner.IsGitRepo(projectPath);

        // ---- Tags ----
        IReadOnlyList<string> allTags = isGit ? await GitService.ListTagsAsync(projectPath, ct) : [];
        var versionTags = allTags.Select(t => (Tag: t, Version: SemVersion.FromTag(t))).Where(t => t.Version != null).ToList();
        var prefix = cfg?.TagPrefix ?? InferPrefix(versionTags.Select(t => t.Tag));
        string? latestTag = null;
        SemVersion? latest = null;
        var commitsSince = 0;
        if (versionTags.Count > 0)
        {
            var merged = new HashSet<string>(await GitService.ListMergedTagsAsync(projectPath, ct));
            var best = versionTags.Where(t => merged.Contains(t.Tag)).OrderByDescending(t => t.Version).FirstOrDefault();
            if (best.Tag != null)
            {
                latestTag = best.Tag;
                latest = best.Version;
                commitsSince = await GitService.CountCommitsAsync(projectPath, $"{best.Tag}..HEAD", ct);
            }
        }
        var newestAnywhere = versionTags.OrderByDescending(t => t.Version).Select(t => t.Tag).FirstOrDefault();

        // ---- Release notes ----
        var notesFolder = cfg?.ReleaseNotes?.Folder is { Length: > 0 } f ? Path.GetFullPath(Path.Combine(projectPath, f)) : FindNotesFolder(projectPath);
        if (notesFolder != null && !Directory.Exists(notesFolder) && cfg?.ReleaseNotes?.Folder == null) notesFolder = null;
        var unreleasedName = cfg?.ReleaseNotes?.Unreleased ?? "unreleased";
        var notes = new List<ReleaseNoteFile>();
        var fragments = new List<UnreleasedFragment>();
        string? openFile = null;
        if (notesFolder != null && Directory.Exists(notesFolder))
        {
            foreach (var file in Directory.EnumerateFiles(notesFolder, "*.md"))
            {
                var name = Path.GetFileNameWithoutExtension(file);
                var v = SemVersion.FromTag(name);
                if (v != null) notes.Add(new ReleaseNoteFile(Path.GetRelativePath(projectPath, file), file, v));
                else if (name.Equals("open", StringComparison.OrdinalIgnoreCase) || name.Equals("unreleased", StringComparison.OrdinalIgnoreCase)) openFile = file;
            }
            var fragDir = Path.Combine(notesFolder, unreleasedName);
            if (Directory.Exists(fragDir))
            {
                fragments.AddRange(Directory.EnumerateFiles(fragDir, "*.md")
                    .Select(p => new UnreleasedFragment(Path.GetFileNameWithoutExtension(p), Path.GetRelativePath(projectPath, p), p)));
            }
        }
        notes.Sort((a, b) => Comparer<SemVersion?>.Default.Compare(b.Version, a.Version));
        var fileNamePattern = cfg?.ReleaseNotes?.FileName ?? InferNotesPattern(notes, prefix);

        // Projects without a version section, version tags or a release-notes folder don't use versions.
        var applies = cfg != null || versionTags.Count > 0 || notesFolder != null;
        if (!applies) return new VersionInfo { Applies = false };

        // ---- Version files ----
        var fileList = cfg?.Files ?? DetectVersionFiles(projectPath);
        var files = fileList.Select(rel => ReadVersionFile(projectPath, rel)).ToList();

        // ---- Branches ----
        string? main = null, current = null;
        if (isGit)
        {
            main = await GitService.DetectMainBranchAsync(projectPath, cfg?.MainBranch, ct);
            current = (await GitService.GetStatusAsync(projectPath, ct)).Branch;
        }

        var warnings = new List<string>();
        if (latest != null)
        {
            foreach (var vf in files.Where(x => x.Version != null))
            {
                var fv = SemVersion.TryParse(vf.Version);
                if (fv == null) continue;
                if (fv.CompareTo(latest) < 0) warnings.Add($"{vf.RelativePath} says {vf.Version}, older than tag {latestTag}.");
                else if (fv.CompareTo(latest) > 0 && commitsSince == 0) warnings.Add($"{vf.RelativePath} says {vf.Version}, but HEAD is tagged {latestTag}.");
            }
            if (notesFolder != null && notes.All(n => n.Version?.CompareTo(latest) != 0))
                warnings.Add($"No release notes file for {latestTag}.");
        }
        if (newestAnywhere != null && latestTag != null && newestAnywhere != latestTag && current != main)
            warnings.Add($"This branch is based on {latestTag}; the newest release is {newestAnywhere}.");

        return new VersionInfo
        {
            Applies = true,
            TagPrefix = prefix,
            MainBranch = main,
            CurrentBranch = current,
            LatestTag = latestTag,
            LatestVersion = latest,
            CommitsSinceTag = commitsSince,
            NewestTagAnywhere = newestAnywhere,
            Files = files,
            ReleaseNotesFolder = notesFolder,
            ReleaseNotesFileName = fileNamePattern,
            UnreleasedFolderName = unreleasedName,
            ReleaseNotes = notes,
            Unreleased = fragments,
            OpenNotesFile = openFile,
            Warnings = warnings,
        };
    }

    internal static string InferPrefix(IEnumerable<string> versionTags)
    {
        int upper = 0, lower = 0, none = 0;
        foreach (var t in versionTags)
        {
            if (t.StartsWith('V')) upper++;
            else if (t.StartsWith('v')) lower++;
            else none++;
        }
        if (upper == 0 && lower == 0 && none == 0) return "v";
        if (none > upper && none > lower) return "";
        return upper > lower ? "V" : "v";
    }

    private static string InferNotesPattern(List<ReleaseNoteFile> notes, string prefix)
    {
        var sample = notes.FirstOrDefault();
        if (sample == null) return "{tag}.md";
        var name = Path.GetFileNameWithoutExtension(sample.RelativePath);
        if (name.Length > 0 && char.IsDigit(name[0])) return "{version}.md";
        return name.StartsWith(prefix, StringComparison.Ordinal) ? "{tag}.md" : name[0] + "{version}.md";
    }

    private static string? FindNotesFolder(string projectPath)
    {
        foreach (var n in NotesFolderNames)
        {
            var p = Path.Combine(projectPath, n);
            if (Directory.Exists(p)) return p;
        }
        return null;
    }

    /// <summary>Directory.Build.props with a version, and package.json files with a version near the root.</summary>
    internal static List<string> DetectVersionFiles(string projectPath)
    {
        var list = new List<string>();
        var props = Path.Combine(projectPath, "Directory.Build.props");
        if (File.Exists(props) && ReadMsBuildVersion(props) != null) list.Add("Directory.Build.props");

        var candidates = new List<string> { Path.Combine(projectPath, "package.json") };
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(projectPath))
            {
                var n = Path.GetFileName(dir);
                if (n.StartsWith('.') || n is "node_modules" or "bin" or "obj") continue;
                candidates.Add(Path.Combine(dir, "package.json"));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }

        foreach (var c in candidates.Where(File.Exists))
        {
            var v = ReadPackageJsonVersion(c);
            // 0.0.0 is a placeholder (Angular/Vite templates), not a product version.
            if (v != null && v != "0.0.0") list.Add(Path.GetRelativePath(projectPath, c));
        }
        return list;
    }

    internal static VersionFile ReadVersionFile(string projectPath, string relativePath)
    {
        var full = Path.GetFullPath(Path.Combine(projectPath, relativePath));
        if (!File.Exists(full)) return new VersionFile(relativePath, null, "missing");
        return Path.GetFileName(full).Equals("package.json", StringComparison.OrdinalIgnoreCase)
            ? new VersionFile(relativePath, ReadPackageJsonVersion(full), "package.json")
            : new VersionFile(relativePath, ReadMsBuildVersion(full), "msbuild");
    }

    internal static string? ReadPackageJsonVersion(string file)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            return doc.RootElement.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        }
        catch (Exception e) when (e is JsonException or IOException) { return null; }
    }

    internal static string? ReadMsBuildVersion(string file)
    {
        try
        {
            var text = File.ReadAllText(file);
            var m = MsBuildVersion().Match(text);
            return m.Success ? m.Groups[2].Value.Trim() : null;
        }
        catch (IOException) { return null; }
    }

    // ---- Writing versions, keeping the rest of the file as it is ----

    /// <summary>Sets the version in a package.json (and its package-lock.json) or an MSBuild file. Returns the files changed.</summary>
    public static IReadOnlyList<string> WriteVersion(string projectPath, string relativePath, SemVersion version)
    {
        var full = Path.GetFullPath(Path.Combine(projectPath, relativePath));
        var changed = new List<string>();
        if (!File.Exists(full)) return changed;
        var text = File.ReadAllText(full);
        string updated;
        if (Path.GetFileName(full).Equals("package.json", StringComparison.OrdinalIgnoreCase))
        {
            updated = ReplaceJsonVersion(text, version.ToString(), maxCount: 1);
            var lockFile = Path.Combine(Path.GetDirectoryName(full)!, "package-lock.json");
            if (File.Exists(lockFile))
            {
                // Root "version" and packages[""].version are the first two "version" keys.
                var lockText = File.ReadAllText(lockFile);
                var lockUpdated = ReplaceJsonVersion(lockText, version.ToString(), maxCount: 2);
                if (lockUpdated != lockText)
                {
                    File.WriteAllText(lockFile, lockUpdated);
                    changed.Add(Path.GetRelativePath(projectPath, lockFile));
                }
            }
        }
        else
        {
            updated = MsBuildVersion().Replace(text, m => $"<{m.Groups[1].Value}>{version}</{m.Groups[1].Value}>", 1);
        }
        if (updated != text)
        {
            File.WriteAllText(full, updated);
            changed.Insert(0, relativePath);
        }
        return changed;
    }

    internal static string ReplaceJsonVersion(string json, string version, int maxCount)
    {
        var count = 0;
        return JsonVersion().Replace(json, m => count++ < maxCount ? $"{m.Groups[1].Value}{version}\"" : m.Value);
    }

    [GeneratedRegex(@"<(Version|VersionPrefix)>\s*([^<]+?)\s*</\1>")]
    private static partial Regex MsBuildVersion();

    [GeneratedRegex(@"(""version""\s*:\s*"")[^""]*""")]
    private static partial Regex JsonVersion();
}
