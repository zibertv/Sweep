using Sweep.Core.Cleaning;

namespace Sweep.Cli;

/// <summary>Options for <c>sweep clean</c>. Dry run unless <see cref="Apply"/> is set.</summary>
public sealed record CleanOptions(bool Apply, bool IncludeOptIn, IReadOnlySet<string>? Only)
{
    public static CleanOptions Default { get; } = new(Apply: false, IncludeOptIn: false, Only: null);

    /// <summary>Parses the arguments after <c>clean</c>. Returns an error message instead of throwing.</summary>
    public static (CleanOptions? Options, string? Error) Parse(IReadOnlyList<string> args)
    {
        var options = Default;
        for (var i = 0; i < args.Count; i++)
        {
            switch (args[i])
            {
                case "--apply":
                    options = options with { Apply = true };
                    break;
                case "--all":
                    options = options with { IncludeOptIn = true };
                    break;
                case "--only":
                    if (i + 1 >= args.Count || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                        return (null, "--only needs a comma-separated list of target ids (see `sweep list`)");
                    var ids = args[++i]
                        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);
                    if (ids.Count == 0)
                        return (null, "--only needs at least one target id (see `sweep list`)");
                    options = options with { Only = ids };
                    break;
                default:
                    return (null, $"Unknown option: {args[i]}");
            }
        }
        return (options, null);
    }

    /// <summary>
    /// Picks targets: <see cref="Only"/> if given (any target, opt-in or not), otherwise
    /// the default-selected ones, plus opt-in targets with <see cref="IncludeOptIn"/>.
    /// Preserves the catalogue order so output is stable.
    /// </summary>
    public (IReadOnlyList<CleanupTarget> Targets, string? Error) SelectTargets(IReadOnlyList<CleanupTarget> catalogue)
    {
        if (Only is not null)
        {
            var unknown = Only.Where(id => !catalogue.Any(t => t.Id.Equals(id, StringComparison.OrdinalIgnoreCase))).ToList();
            if (unknown.Count > 0)
                return ([], $"Unknown target{(unknown.Count > 1 ? "s" : "")}: {string.Join(", ", unknown)} (see `sweep list`)");
            return (catalogue.Where(t => Only.Contains(t.Id)).ToList(), null);
        }
        return (catalogue.Where(t => IncludeOptIn || t.DefaultSelected).ToList(), null);
    }
}
