using System.Diagnostics;

namespace Sweep.Core.Cleaning;

public sealed record AnalysisResult(
    CleanupTarget Target,
    long Bytes,
    int ItemCount,
    IReadOnlyList<string> Files,
    string? SkipReason)
{
    public bool Skipped => SkipReason is not null;

    public static AnalysisResult Skip(CleanupTarget target, string reason) => new(target, 0, 0, [], reason);
}

public sealed record CleanResult(CleanupTarget Target, long BytesFreed, int Deleted, int Failed, string? SkipReason = null);

public abstract class CleanupTarget
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Description { get; init; }
    public bool RequiresAdmin { get; init; }

    /// <summary>Included when the user doesn't pick targets explicitly.</summary>
    public bool DefaultSelected { get; init; } = true;

    /// <summary>Process names (no .exe) that must not be running, e.g. a browser whose cache we'd clear.</summary>
    public IReadOnlyList<string> BlockingProcesses { get; init; } = [];

    public abstract AnalysisResult Analyze(CancellationToken ct = default);
    public abstract CleanResult Clean(AnalysisResult analysis, CancellationToken ct = default);

    /// <summary>Why this target can't run right now, or null if it can.</summary>
    public string? GetSkipReason()
    {
        if (RequiresAdmin && !Elevation.IsElevated)
            return "Requires administrator";

        foreach (var name in BlockingProcesses)
        {
            var procs = Process.GetProcessesByName(name);
            var running = procs.Length > 0;
            foreach (var p in procs) p.Dispose();
            if (running) return $"{name}.exe is running — close it first";
        }
        return null;
    }
}
