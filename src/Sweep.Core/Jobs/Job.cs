using Sweep.Core.Cleaning;
using Sweep.Core.Security;
using Sweep.Core.Tools;

namespace Sweep.Core.Jobs;

public sealed record JobContext(Action<string> Log, Action<string> Progress, CancellationToken Ct);

/// <summary>One checkable unit of work in a batch run. Returns true if it completed successfully.</summary>
public sealed record Job(
    string Id,
    string Name,
    string Description,
    bool RequiresAdmin,
    bool Destructive,
    Func<JobContext, Task<bool>> Run)
{
    public bool CanRun => !RequiresAdmin || Elevation.IsElevated;
}

public static class Jobs
{
    /// <summary>All jobs in run order: clean first, then checks, then scans/repairs.</summary>
    /// <param name="cleanTargets">Which cleanup targets the Clean job should use (read when the job starts).</param>
    public static IReadOnlyList<Job> All(Func<IReadOnlyList<CleanupTarget>> cleanTargets) =>
    [
        new("clean", "Clean junk files",
            "Deletes the items selected on the Clean tab. Admin-only items are skipped unless running as administrator.",
            RequiresAdmin: false, Destructive: true, ctx => CleanAsync(cleanTargets(), ctx)),
        new("check", "Security check",
            "Reviews Defender, firewall, UAC, Secure Boot and local administrators. Read-only.",
            RequiresAdmin: false, Destructive: false, CheckAsync),
        .. SystemTools.All.Select(tool => new Job(tool.Id, tool.Name, tool.Description, tool.RequiresAdmin, Destructive: false,
            ctx => ToolAsync(tool, ctx))),
    ];

    private static async Task<bool> CleanAsync(IReadOnlyList<CleanupTarget> targets, JobContext ctx)
    {
        if (targets.Count == 0)
        {
            ctx.Log("Nothing selected on the Clean tab.");
            return true;
        }

        long total = 0;
        foreach (var target in targets)
        {
            ctx.Ct.ThrowIfCancellationRequested();
            ctx.Progress($"Cleaning {target.Name}...");

            var result = await Task.Run(() =>
            {
                var analysis = target.Analyze(ctx.Ct);
                return target.Clean(analysis, ctx.Ct);
            }, ctx.Ct);

            if (result.SkipReason is { } reason)
            {
                ctx.Log($"  {target.Name}: skipped ({reason})");
                continue;
            }
            var failed = result.Failed > 0 ? $", {result.Failed:N0} in use" : "";
            ctx.Log($"  {target.Name}: {Format.Bytes(result.BytesFreed)} ({result.Deleted:N0} deleted{failed})");
            total += result.BytesFreed;
        }
        ctx.Log($"Freed {Format.Bytes(total)}.");
        return true;
    }

    private static async Task<bool> CheckAsync(JobContext ctx)
    {
        ctx.Progress("Checking security status...");
        var checks = await Task.Run(SecurityChecks.RunAll, ctx.Ct);
        foreach (var check in checks)
        {
            var label = check.Status switch
            {
                CheckStatus.Ok => "OK  ",
                CheckStatus.Warning => "WARN",
                CheckStatus.Bad => "FAIL",
                _ => "??  ",
            };
            ctx.Log($"  [{label}] {check.Name}: {check.Detail}");
        }

        var problems = checks.Count(c => c.Status is CheckStatus.Warning or CheckStatus.Bad);
        ctx.Log(problems == 0 ? "No problems found." : $"{problems} item(s) need attention — see the Security tab.");
        return true; // the check itself succeeded, even if it found problems
    }

    private static async Task<bool> ToolAsync(SystemTool tool, JobContext ctx)
    {
        var exitCode = await tool.RunAsync(line =>
        {
            if (line.IsProgress) ctx.Progress(line.Text);
            else ctx.Log("  " + line.Text);
        }, ctx.Ct);
        if (exitCode != 0) ctx.Log($"Exited with code {exitCode}.");
        return exitCode == 0;
    }
}
