using System.IO.Compression;
using System.Text.Json;
using ProjectsManager.Core.Models;

namespace ProjectsManager.Core;

/// <summary>A folder left out of the zip because it can be rebuilt (node_modules, bin, obj, …).</summary>
public sealed record ArchiveSkip(string RelativePath, long Bytes, int Files);

/// <summary>What archiving a project would put in the zip and leave out. Made by <see cref="ArchiveService.PlanAsync"/>.</summary>
public sealed record ArchivePlan(
    string ProjectPath,
    IReadOnlyList<string> Files,
    IReadOnlyList<string> EmptyFolders,
    long Bytes,
    IReadOnlyList<ArchiveSkip> Skipped,
    IReadOnlyList<string> Links,
    IReadOnlyList<string> ExcludedNames)
{
    public long SkippedBytes => Skipped.Sum(s => s.Bytes);
}

/// <summary>Stored as JSON in the zip comment, so the zip says where it came from.</summary>
public sealed record ArchiveMetadata(
    string Customer,
    string Project,
    string? OriginalPath,
    DateTimeOffset ArchivedAt,
    int Files,
    long Bytes,
    string? Branch)
{
    public int Version { get; init; } = 1;
}

/// <summary>A zip in the archive folder.</summary>
public sealed record ArchiveEntry(string ZipPath, ArchiveMetadata Meta, long ZipBytes);

public sealed record ArchiveProgress(string Phase, double Fraction);

/// <param name="LeftoverFolder">Set when the zip is complete but the project folder could not be fully deleted.</param>
public sealed record ArchiveResult(string ZipPath, string? LeftoverFolder, string? LeftoverError);

public sealed class ArchiveException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Archives a project: zips the folder without rebuildable folders (node_modules, bin, obj, …),
/// checks the zip, then deletes the folder. Restores a zip back to its folder.
/// Nothing is deleted until the zip has been written and read back.
/// </summary>
public static class ArchiveService
{
    public static readonly string[] DefaultExcluded =
        ["node_modules", "bin", "obj", ".vs", ".angular", ".next", ".nuxt", ".turbo", ".parcel-cache", "TestResults", "__pycache__", ".pytest_cache"];

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>{Customer}.{Project}.zip, or {Project}.zip without a customer.</summary>
    public static string ZipName(string customer, string project) =>
        FileUtil.SafeName(string.IsNullOrWhiteSpace(customer) ? project : $"{customer}.{project}") + ".zip";

    /// <summary>The configured archive folder, or _Archive in the first root folder.</summary>
    public static string ResolveFolder(AppSettings settings)
    {
        if (!string.IsNullOrWhiteSpace(settings.ArchiveFolder)) return Environment.ExpandEnvironmentVariables(settings.ArchiveFolder.Trim());
        var root = settings.RootFolders.FirstOrDefault();
        return root != null
            ? Path.Combine(root, "_Archive")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Projects Archive");
    }

    // =====================================================================
    // Plan
    // =====================================================================

    /// <summary>
    /// Lists what goes in the zip. A folder with an excluded name is left out, except inside .git
    /// and except when git tracks files in it (a committed bin/ folder with scripts stays).
    /// Links (junctions, symlinks) are not followed and not archived.
    /// </summary>
    /// <param name="measureSkipped">Add up the size of left-out folders (for showing; slow for a big node_modules).</param>
    public static async Task<ArchivePlan> PlanAsync(string projectPath, IEnumerable<string> excludedNames, CancellationToken ct = default, bool measureSkipped = true)
    {
        var root = Path.GetFullPath(projectPath).TrimEnd('\\', '/');
        if (!Directory.Exists(root)) throw new ArchiveException($"The folder {root} does not exist.");
        var names = excludedNames.Where(n => n.Length > 0).ToList();
        var excluded = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
        var tracked = ProjectScanner.IsGitRepo(root) ? await TrackedFoldersAsync(root, ct) : null;

        return await Task.Run(() =>
        {
            var files = new List<string>();
            var empty = new List<string>();
            var skipped = new List<ArchiveSkip>();
            var links = new List<string>();
            long bytes = 0;

            void Walk(DirectoryInfo dir, string rel, bool inGit)
            {
                ct.ThrowIfCancellationRequested();
                var any = false;
                foreach (var e in dir.EnumerateFileSystemInfos("*", Enumerate))
                {
                    any = true;
                    var childRel = rel.Length == 0 ? e.Name : rel + "\\" + e.Name;
                    // Folder links (junctions, symlinks) are not followed. File reparse points (OneDrive
                    // placeholders, file symlinks) are read like normal files, so their content is kept.
                    if (e is DirectoryInfo && (e.Attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        links.Add(childRel);
                        continue;
                    }
                    if (e is DirectoryInfo d)
                    {
                        var isGit = inGit || (rel.Length == 0 && d.Name.Equals(".git", StringComparison.OrdinalIgnoreCase));
                        if (!isGit && excluded.Contains(d.Name) && !(tracked?.Contains(childRel) ?? false))
                        {
                            var (b, n) = measureSkipped ? Measure(d, ct) : (0, 0);
                            skipped.Add(new ArchiveSkip(childRel, b, n));
                            continue;
                        }
                        Walk(d, childRel, isGit);
                    }
                    else if (e is FileInfo f)
                    {
                        files.Add(childRel);
                        bytes += f.Length;
                    }
                }
                if (!any && rel.Length > 0) empty.Add(rel);
            }

            Walk(new DirectoryInfo(root), "", false);
            return new ArchivePlan(root, files, empty, bytes, skipped, links, names);
        }, ct);
    }

    private static readonly EnumerationOptions Enumerate = new()
    {
        AttributesToSkip = 0,
        IgnoreInaccessible = false,
        RecurseSubdirectories = false,
        ReturnSpecialDirectories = false,
    };

    private static (long Bytes, int Files) Measure(DirectoryInfo dir, CancellationToken ct)
    {
        long bytes = 0;
        var files = 0;
        var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true, RecurseSubdirectories = true };
        foreach (var f in dir.EnumerateFiles("*", options))
        {
            ct.ThrowIfCancellationRequested();
            bytes += f.Length;
            files++;
        }
        return (bytes, files);
    }

    /// <summary>Every folder that holds a file git tracks, relative to the repo, with backslashes.</summary>
    private static async Task<HashSet<string>?> TrackedFoldersAsync(string repo, CancellationToken ct)
    {
        var r = await ProcessRunner.RunAsync(GitService.GitExe, ["-c", "core.quotepath=off", "ls-files", "-z"], repo, TimeSpan.FromMinutes(2), ct);
        if (!r.Success) return null;
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in r.StdOut.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var path = file.Replace('/', '\\');
            for (var i = path.LastIndexOf('\\'); i > 0; i = path.LastIndexOf('\\', i - 1))
                if (!set.Add(path[..i])) break;
        }
        return set;
    }

    // =====================================================================
    // Archive
    // =====================================================================

    /// <summary>
    /// Writes the zip next to the final name, reads it back, renames the project folder out of the way
    /// (this fails when a program still has it open, and then nothing is deleted), moves the zip into
    /// place and deletes the folder. Cancelling works until the folder is renamed.
    /// </summary>
    public static async Task<ArchiveResult> ArchiveAsync(ArchivePlan plan, string archiveFolder, ArchiveMetadata meta,
        IProgress<ArchiveProgress>? progress = null, CancellationToken ct = default)
    {
        return await Task.Run(() =>
        {
            Directory.CreateDirectory(archiveFolder);
            var zipPath = UniquePath(Path.Combine(archiveFolder, ZipName(meta.Customer, meta.Project)));
            var partial = zipPath + ".partial";
            meta = meta with { OriginalPath = plan.ProjectPath, Files = plan.Files.Count, Bytes = plan.Bytes };

            long verifiedBytes;
            try
            {
                WriteZip(plan, partial, meta, progress, ct);
                progress?.Report(new ArchiveProgress("Checking the zip", 0));
                verifiedBytes = Verify(plan, partial, progress, ct);
            }
            catch (Exception e)
            {
                TryDeleteFile(partial);
                if (e is OperationCanceledException) throw;
                throw new ArchiveException("Could not write the archive: " + e.Message, e);
            }

            // Rename first: if anything has a file open (Visual Studio, a terminal in the folder), this fails
            // and the project is left exactly as it was.
            progress?.Report(new ArchiveProgress("Removing the project folder", 0));
            var parent = Path.GetDirectoryName(plan.ProjectPath)!;
            var doomed = Path.Combine(parent, $".{Path.GetFileName(plan.ProjectPath)}.archived-{Guid.NewGuid().ToString("N")[..6]}");
            try
            {
                MoveFolder(plan.ProjectPath, doomed, TimeSpan.FromSeconds(2));
            }
            catch (Exception e)
            {
                TryDeleteFile(partial);
                throw new ArchiveException($"The project folder is in use, so nothing was archived. Close Visual Studio, VS Code and terminals that use it, then try again. ({e.Message})", e);
            }

            // Nothing may have changed between zipping and the rename: list the folder again.
            string? problem = null;
            try
            {
                var again = PlanAsync(doomed, plan.ExcludedNames, CancellationToken.None, measureSkipped: false).GetAwaiter().GetResult();
                var before = new HashSet<string>(plan.Files, StringComparer.OrdinalIgnoreCase);
                if (again.Files.Count != before.Count || !again.Files.All(before.Contains) || again.Bytes != verifiedBytes)
                    problem = "Files in the project changed while it was being archived, so nothing was archived. Try again.";
            }
            catch (Exception e)
            {
                problem = "Could not check the project folder after zipping, so nothing was archived: " + e.Message;
            }

            if (problem == null)
            {
                try { File.Move(partial, zipPath); }
                catch (Exception e) { problem = "Could not finish the archive: " + e.Message; }
            }

            if (problem != null)
            {
                // Put the project back; the zip is not used.
                try { MoveFolder(doomed, plan.ProjectPath, TimeSpan.FromSeconds(10)); }
                catch (Exception e) { problem += $" The project folder is now at {doomed}; rename it back. ({e.Message})"; }
                TryDeleteFile(partial);
                throw new ArchiveException(problem);
            }

            try
            {
                DeleteFolder(doomed);
                return new ArchiveResult(zipPath, null, null);
            }
            catch (Exception e)
            {
                return new ArchiveResult(zipPath, doomed, e.Message);
            }
        }, CancellationToken.None);
    }

    private static void WriteZip(ArchivePlan plan, string zipPath, ArchiveMetadata meta, IProgress<ArchiveProgress>? progress, CancellationToken ct)
    {
        using var stream = new FileStream(zipPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1 << 16);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
        zip.Comment = JsonSerializer.Serialize(meta, Json);

        long done = 0;
        var lastReport = Environment.TickCount64;
        var buffer = new byte[1 << 16];
        foreach (var rel in plan.Files)
        {
            ct.ThrowIfCancellationRequested();
            var full = Path.Combine(plan.ProjectPath, rel);
            var info = new FileInfo(full);
            var entry = zip.CreateEntry(rel.Replace('\\', '/'), CompressionFor(rel));
            entry.LastWriteTime = ClampZipTime(info.LastWriteTime);
            using (var src = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16))
            using (var dst = entry.Open())
            {
                int n;
                while ((n = src.Read(buffer)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    dst.Write(buffer, 0, n);
                    done += n;
                    if (Environment.TickCount64 - lastReport > 150)
                    {
                        lastReport = Environment.TickCount64;
                        progress?.Report(new ArchiveProgress("Zipping", plan.Bytes == 0 ? 0 : (double)done / plan.Bytes));
                    }
                }
            }
        }
        foreach (var rel in plan.EmptyFolders)
            zip.CreateEntry(rel.Replace('\\', '/') + "/");
    }

    /// <summary>Already-compressed files are stored, which is much faster and no bigger.</summary>
    private static CompressionLevel CompressionFor(string rel)
    {
        var ext = Path.GetExtension(rel).ToLowerInvariant();
        if (ext is ".zip" or ".7z" or ".gz" or ".rar" or ".nupkg" or ".jpg" or ".jpeg" or ".png" or ".gif" or ".webp" or ".mp4" or ".mp3" or ".pack" or ".woff" or ".woff2")
            return CompressionLevel.NoCompression;
        return CompressionLevel.Optimal;
    }

    private static DateTimeOffset ClampZipTime(DateTime t)
    {
        var min = new DateTime(1980, 1, 2);
        var max = new DateTime(2107, 12, 30);
        return t < min ? min : t > max ? max : t;
    }

    /// <summary>Reads every entry back to the end and compares names and sizes with the plan.</summary>
    /// <returns>The total size of the files, as read back from the zip.</returns>
    private static long Verify(ArchivePlan plan, string zipPath, IProgress<ArchiveProgress>? progress, CancellationToken ct)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        var expected = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var rel in plan.Files) expected[rel.Replace('\\', '/')] = new FileInfo(Path.Combine(plan.ProjectPath, rel)).Length;

        var seen = 0;
        long done = 0;
        var lastReport = Environment.TickCount64;
        var buffer = new byte[1 << 16];
        foreach (var entry in zip.Entries)
        {
            ct.ThrowIfCancellationRequested();
            if (entry.FullName.EndsWith('/')) continue;
            if (!expected.TryGetValue(entry.FullName, out var size))
                throw new ArchiveException($"Unexpected entry {entry.FullName} in the zip.");
            long read = 0;
            using (var s = entry.Open())
            {
                int n;
                while ((n = s.Read(buffer)) > 0) read += n;
            }
            if (read != size || entry.Length != size)
                throw new ArchiveException($"{entry.FullName} changed while it was being zipped ({size} bytes on disk, {read} in the zip).");
            seen++;
            done += read;
            if (Environment.TickCount64 - lastReport > 150)
            {
                lastReport = Environment.TickCount64;
                progress?.Report(new ArchiveProgress("Checking the zip", plan.Bytes == 0 ? 0 : (double)done / plan.Bytes));
            }
        }
        if (seen != expected.Count)
            throw new ArchiveException($"The zip holds {seen} files, expected {expected.Count}.");
        return done;
    }

    // =====================================================================
    // List and restore
    // =====================================================================

    public static IReadOnlyList<ArchiveEntry> List(string archiveFolder)
    {
        if (!Directory.Exists(archiveFolder)) return [];
        var list = new List<ArchiveEntry>();
        foreach (var path in Directory.EnumerateFiles(archiveFolder, "*.zip"))
        {
            try { list.Add(Read(path)); }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { /* not a readable zip */ }
        }
        return list.OrderBy(e => e.Meta.Customer, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.Meta.Project, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Reads the metadata from the zip comment; zips made elsewhere fall back to the file name.</summary>
    public static ArchiveEntry Read(string zipPath)
    {
        var info = new FileInfo(zipPath);
        ArchiveMetadata? meta = null;
        using (var zip = ZipFile.OpenRead(zipPath))
        {
            if (zip.Comment is { Length: > 0 } c && c.TrimStart().StartsWith('{'))
            {
                try { meta = JsonSerializer.Deserialize<ArchiveMetadata>(c, Json); }
                catch (JsonException) { }
            }
            if (meta == null)
            {
                var name = Path.GetFileNameWithoutExtension(zipPath);
                var dot = name.IndexOf('.');
                meta = new ArchiveMetadata(dot > 0 ? name[..dot] : "", dot > 0 ? name[(dot + 1)..] : name, null,
                    info.LastWriteTime, zip.Entries.Count(e => !e.FullName.EndsWith('/')), zip.Entries.Sum(e => e.Length), null);
            }
        }
        return new ArchiveEntry(zipPath, meta, info.Length);
    }

    /// <summary>
    /// Where a restore goes: the original folder when its drive still exists,
    /// otherwise {first root}\{Customer}\{Project}.
    /// </summary>
    public static string RestoreTarget(ArchiveEntry entry, AppSettings settings)
    {
        if (entry.Meta.OriginalPath is { Length: > 0 } original && Path.GetPathRoot(original) is { } drive && Directory.Exists(drive))
            return original;
        var root = settings.RootFolders.FirstOrDefault() ?? Path.GetDirectoryName(Path.GetDirectoryName(entry.ZipPath)!)!;
        return string.IsNullOrWhiteSpace(entry.Meta.Customer)
            ? Path.Combine(root, FileUtil.SafeName(entry.Meta.Project))
            : Path.Combine(root, FileUtil.SafeName(entry.Meta.Customer), FileUtil.SafeName(entry.Meta.Project));
    }

    /// <summary>
    /// Extracts into a hidden folder next to the target, then renames it into place, so a failed restore
    /// never leaves half a project. The zip itself is left alone; the caller decides what happens to it.
    /// </summary>
    public static async Task RestoreAsync(ArchiveEntry entry, string target, IProgress<ArchiveProgress>? progress = null, CancellationToken ct = default)
    {
        target = Path.GetFullPath(target).TrimEnd('\\', '/');
        if (Directory.Exists(target) || File.Exists(target))
            throw new ArchiveException($"{target} already exists. Move or rename it first.");

        await Task.Run(() =>
        {
            var parent = Path.GetDirectoryName(target)!;
            Directory.CreateDirectory(parent);
            var temp = Path.Combine(parent, $".{Path.GetFileName(target)}.restoring-{Guid.NewGuid().ToString("N")[..6]}");
            var tempRoot = Path.GetFullPath(temp) + Path.DirectorySeparatorChar;
            try
            {
                using (var zip = ZipFile.OpenRead(entry.ZipPath))
                {
                    var total = Math.Max(1, zip.Entries.Sum(e => e.Length));
                    long done = 0;
                    var lastReport = Environment.TickCount64;
                    Directory.CreateDirectory(temp);
                    foreach (var e in zip.Entries)
                    {
                        ct.ThrowIfCancellationRequested();
                        var dest = Path.GetFullPath(Path.Combine(temp, e.FullName.Replace('/', Path.DirectorySeparatorChar)));
                        if (!dest.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase))
                            throw new ArchiveException($"The zip entry {e.FullName} points outside the project folder.");
                        if (e.FullName.EndsWith('/'))
                        {
                            Directory.CreateDirectory(dest);
                            continue;
                        }
                        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                        e.ExtractToFile(dest, overwrite: false);
                        done += e.Length;
                        if (Environment.TickCount64 - lastReport > 150)
                        {
                            lastReport = Environment.TickCount64;
                            progress?.Report(new ArchiveProgress("Unzipping", (double)done / total));
                        }
                    }
                }
                MoveFolder(temp, target, TimeSpan.FromSeconds(10));
            }
            catch (Exception e)
            {
                try { DeleteFolder(temp); } catch { /* best effort */ }
                if (e is OperationCanceledException or ArchiveException) throw;
                throw new ArchiveException("Could not restore the archive: " + e.Message, e);
            }
        }, CancellationToken.None);
    }

    // =====================================================================
    // Helpers
    // =====================================================================

    private static string UniquePath(string path)
    {
        if (!File.Exists(path)) return path;
        var dir = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        for (var i = 2; ; i++)
        {
            var candidate = Path.Combine(dir, $"{name} ({i}).zip");
            if (!File.Exists(candidate)) return candidate;
        }
    }

    /// <summary>Deletes a folder tree, clearing read-only flags (git marks its objects read-only). Links are removed, not followed.</summary>
    internal static void DeleteFolder(string path)
    {
        if (!Directory.Exists(path)) return;
        var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true, RecurseSubdirectories = true };
        foreach (var f in Directory.EnumerateFiles(path, "*", options))
        {
            try
            {
                if ((File.GetAttributes(f) & FileAttributes.ReadOnly) != 0) File.SetAttributes(f, FileAttributes.Normal);
            }
            catch (IOException) { }
        }
        Directory.Delete(path, recursive: true);
    }

    /// <summary>
    /// Renames a folder, retrying for a while: right after files are written, antivirus or the
    /// search indexer often holds them open for a moment, which makes the rename fail.
    /// </summary>
    internal static void MoveFolder(string from, string to, TimeSpan patience)
    {
        var deadline = Environment.TickCount64 + (long)patience.TotalMilliseconds;
        var wait = 50;
        while (true)
        {
            try
            {
                Directory.Move(from, to);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && Environment.TickCount64 < deadline && Directory.Exists(from) && !Directory.Exists(to))
            {
                Thread.Sleep(wait);
                wait = Math.Min(wait * 2, 500);
            }
        }
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* best effort */ }
    }

    public static string FormatBytes(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0} KB",
        < 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024):0.#} MB",
        _ => $"{bytes / (1024.0 * 1024 * 1024):0.##} GB",
    };
}
