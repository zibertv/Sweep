using Sweep.Core;
using Sweep.Core.Cleaning;
using Sweep.Core.Security;
using Sweep.Core.Tools;

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    // First Ctrl+C: stop gracefully (kills any child tool). Second: let the runtime terminate.
    if (cts.IsCancellationRequested) return;
    e.Cancel = true;
    cts.Cancel();
    Console.Error.WriteLine("\nCancelling...");
};

try
{
    return args switch
    {
        [] or ["help" or "-h" or "--help" or "/?"] => Help(),
        ["list"] => ListTargets(),
        ["clean", .. var rest] => Clean(rest, cts.Token),
        ["check"] => Check(),
        ["tools"] => ListTools(),
        ["run", var id] => await RunTool(id, cts.Token),
        _ => Usage($"Unknown command: {string.Join(' ', args)}"),
    };
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine("Cancelled.");
    return 130;
}

static int Help()
{
    Console.WriteLine("""
        sweep — lightweight cleanup & security toolbox. Runs, does its job, exits.

        Usage:
          sweep list                         List cleanup targets
          sweep clean [options]              Show what would be cleaned (dry run)
            --apply                            Actually delete
            --only <id,id,...>                 Only these targets
            --all                              Include opt-in targets (recycle bin, thumbnails)
          sweep check                        Security status checks
          sweep tools                        List scan & repair tools
          sweep run <tool-id>                Run a tool, e.g. `sweep run defender-quick`

        Targets/tools marked [admin] need an elevated terminal.
        """);
    return 0;
}

static int Usage(string error)
{
    Console.Error.WriteLine(error);
    Console.Error.WriteLine("Run `sweep help` for usage.");
    return 1;
}

static int ListTargets()
{
    foreach (var t in CleanupTargets.All)
    {
        var tags = (t.RequiresAdmin ? " [admin]" : "") + (t.DefaultSelected ? "" : " [opt-in]");
        Console.WriteLine($"  {t.Id,-22} {t.Name}{tags}");
        WriteDim($"  {"",-22} {t.Description}");
    }
    return 0;
}

static int Clean(string[] options, CancellationToken ct)
{
    var apply = false;
    var all = false;
    HashSet<string>? only = null;

    for (var i = 0; i < options.Length; i++)
    {
        switch (options[i])
        {
            case "--apply": apply = true; break;
            case "--all": all = true; break;
            case "--only" when i + 1 < options.Length:
                only = options[++i].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                break;
            default: return Usage($"Unknown option: {options[i]}");
        }
    }

    if (only is not null && only.FirstOrDefault(id => CleanupTargets.Find(id) is null) is { } bad)
        return Usage($"Unknown target: {bad} (see `sweep list`)");

    var targets = CleanupTargets.All
        .Where(t => only?.Contains(t.Id) ?? (all || t.DefaultSelected))
        .ToList();

    Console.WriteLine(apply ? "Cleaning...\n" : "Dry run — nothing will be deleted. Add --apply to clean.\n");

    long total = 0;
    foreach (var target in targets)
    {
        ct.ThrowIfCancellationRequested();
        var analysis = target.Analyze(ct);

        if (analysis.Skipped)
        {
            WriteDim($"  {target.Name,-36} skipped: {analysis.SkipReason}");
            continue;
        }

        if (!apply)
        {
            Console.WriteLine($"  {target.Name,-36} {Format.Bytes(analysis.Bytes),10}  ({analysis.ItemCount} items)");
            total += analysis.Bytes;
            continue;
        }

        var result = target.Clean(analysis, ct);
        var failed = result.Failed > 0 ? $", {result.Failed} in use/skipped" : "";
        var note = result.SkipReason is { } r ? $"  ({r})" : "";
        Console.WriteLine($"  {target.Name,-36} {Format.Bytes(result.BytesFreed),10}  ({result.Deleted} deleted{failed}){note}");
        total += result.BytesFreed;
    }

    Console.WriteLine();
    Console.WriteLine(apply ? $"Freed {Format.Bytes(total)}." : $"Would free about {Format.Bytes(total)}.");
    if (!Elevation.IsElevated && targets.Any(t => t.RequiresAdmin))
        WriteDim("Some targets were skipped. Run from an elevated terminal to include them.");
    return 0;
}

static int Check()
{
    Console.WriteLine("Checking security status...\n");
    foreach (var check in SecurityChecks.RunAll())
    {
        var (label, color) = check.Status switch
        {
            CheckStatus.Ok => ("  OK  ", ConsoleColor.Green),
            CheckStatus.Warning => (" WARN ", ConsoleColor.Yellow),
            CheckStatus.Bad => (" FAIL ", ConsoleColor.Red),
            _ => ("  ??  ", ConsoleColor.DarkGray),
        };
        Console.Write("[");
        WriteColored(label, color);
        Console.WriteLine($"] {check.Name}");
        WriteDim($"         {check.Detail}");
    }
    if (!Elevation.IsElevated)
        WriteDim("\nSome checks show more detail from an elevated terminal.");
    return 0;
}

static int ListTools()
{
    foreach (var tool in SystemTools.All)
    {
        Console.WriteLine($"  {tool.Id,-18} {tool.Name}{(tool.RequiresAdmin ? " [admin]" : "")}");
        WriteDim($"  {"",-18} {tool.Description}");
    }
    return 0;
}

static async Task<int> RunTool(string id, CancellationToken ct)
{
    if (SystemTools.Find(id) is not { } tool)
        return Usage($"Unknown tool: {id} (see `sweep tools`)");
    if (tool.RequiresAdmin && !Elevation.IsElevated)
        return Usage($"{tool.Name} requires an elevated (administrator) terminal.");

    Console.WriteLine($"Running {tool.Name}... (Ctrl+C to cancel)\n");
    var lastWasProgress = false;
    var exitCode = await tool.RunAsync(line =>
    {
        if (line.IsProgress)
        {
            Console.Write($"\r{line.Text,-79}");
            lastWasProgress = true;
            return;
        }
        if (lastWasProgress) Console.WriteLine();
        lastWasProgress = false;
        if (line.IsError) WriteColored(line.Text + Environment.NewLine, ConsoleColor.Red);
        else Console.WriteLine(line.Text);
    }, ct);

    if (lastWasProgress) Console.WriteLine();
    Console.WriteLine($"\nExited with code {exitCode}.");
    return exitCode == 0 ? 0 : 2;
}

static void WriteDim(string text) => WriteColored(text + Environment.NewLine, ConsoleColor.DarkGray);

static void WriteColored(string text, ConsoleColor color)
{
    var previous = Console.ForegroundColor;
    Console.ForegroundColor = color;
    Console.Write(text);
    Console.ForegroundColor = previous;
}
