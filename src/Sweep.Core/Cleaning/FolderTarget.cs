using System.IO.Enumeration;

namespace Sweep.Core.Cleaning;

/// <summary>
/// Deletes files under one or more root folders.
/// Safety rules: never follows junctions/symlinks, never deletes the roots themselves,
/// and re-checks each file's age at delete time (it may have been touched since analysis).
/// </summary>
public sealed class FolderTarget : CleanupTarget
{
    public required Func<IEnumerable<string>> Roots { get; init; }
    public string SearchPattern { get; init; } = "*";
    public bool Recursive { get; init; } = true;
    public TimeSpan MinAge { get; init; } = TimeSpan.Zero;
    public bool RemoveEmptyDirectories { get; init; } = true;

    /// <summary>Clock seam for tests.</summary>
    internal Func<DateTime> UtcNow { get; init; } = () => DateTime.UtcNow;

    private DateTime Cutoff => UtcNow() - MinAge;

    public override AnalysisResult Analyze(CancellationToken ct = default)
    {
        if (GetSkipReason() is { } reason) return AnalysisResult.Skip(this, reason);

        var cutoff = Cutoff;
        var files = new List<string>();
        long bytes = 0;

        foreach (var root in DistinctRoots())
        {
            foreach (var file in EnumerateFiles(root, ct))
            {
                if (file.LastWriteTimeUtc > cutoff) continue;
                files.Add(file.FullName);
                bytes += file.Length;
            }
        }
        return new AnalysisResult(this, bytes, files.Count, files, null);
    }

    public override CleanResult Clean(AnalysisResult analysis, CancellationToken ct = default)
    {
        if (analysis.Skipped) return new CleanResult(this, 0, 0, 0, analysis.SkipReason);
        if (GetSkipReason() is { } reason) return new CleanResult(this, 0, 0, 0, reason);

        var cutoff = Cutoff;
        int deleted = 0, failed = 0;
        long freed = 0;

        foreach (var path in analysis.Files)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var file = new FileInfo(path);
                if (!file.Exists) continue;
                if (file.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                if (file.LastWriteTimeUtc > cutoff) continue; // modified since analysis: leave it

                var length = file.Length;
                if (file.IsReadOnly) file.IsReadOnly = false;
                file.Delete();
                freed += length;
                deleted++;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                failed++; // typically "file in use" — expected for temp folders
            }
        }

        if (RemoveEmptyDirectories && Recursive)
        {
            foreach (var root in DistinctRoots())
            {
                var dir = new DirectoryInfo(root);
                if (dir.Exists && !dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    RemoveEmptySubdirectories(dir, isRoot: true, cutoff);
            }
        }

        return new CleanResult(this, freed, deleted, failed);
    }

    private IEnumerable<string> DistinctRoots() =>
        Roots()
            .Select(r => Path.GetFullPath(r).TrimEnd(Path.DirectorySeparatorChar))
            .Distinct(StringComparer.OrdinalIgnoreCase);

    private IEnumerable<FileInfo> EnumerateFiles(string root, CancellationToken ct)
    {
        var rootDir = new DirectoryInfo(root);
        if (!rootDir.Exists || rootDir.Attributes.HasFlag(FileAttributes.ReparsePoint)) yield break;

        var pending = new Stack<DirectoryInfo>();
        pending.Push(rootDir);

        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var dir = pending.Pop();

            FileSystemInfo[] entries;
            try
            {
                entries = dir.GetFileSystemInfos();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var entry in entries)
            {
                // Never follow junctions or symlinks: a link inside %TEMP% could point anywhere.
                if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;

                if (entry is DirectoryInfo sub)
                {
                    if (Recursive) pending.Push(sub);
                }
                else if (entry is FileInfo file && FileSystemName.MatchesSimpleExpression(SearchPattern, file.Name))
                {
                    yield return file;
                }
            }
        }
    }

    private static void RemoveEmptySubdirectories(DirectoryInfo dir, bool isRoot, DateTime cutoff)
    {
        // Capture age before recursing: deleting children bumps this directory's LastWriteTime.
        var oldEnough = dir.LastWriteTimeUtc <= cutoff;

        DirectoryInfo[] subdirs;
        try
        {
            subdirs = dir.GetDirectories();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return;
        }

        foreach (var sub in subdirs)
        {
            if (!sub.Attributes.HasFlag(FileAttributes.ReparsePoint))
                RemoveEmptySubdirectories(sub, isRoot: false, cutoff);
        }

        if (isRoot || !oldEnough) return;
        try
        {
            if (!dir.EnumerateFileSystemInfos().Any()) dir.Delete();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // in use or protected — leave it
        }
    }
}
