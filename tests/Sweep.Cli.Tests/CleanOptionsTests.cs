using Sweep.Core.Cleaning;

namespace Sweep.Cli.Tests;

public sealed class CleanOptionsTests
{
    private static CleanOptions ParseOk(params string[] args)
    {
        var (options, error) = CleanOptions.Parse(args);
        Assert.Null(error);
        return Assert.IsType<CleanOptions>(options);
    }

    private static string ParseError(params string[] args)
    {
        var (options, error) = CleanOptions.Parse(args);
        Assert.Null(options);
        return Assert.IsType<string>(error);
    }

    // --- Parsing -------------------------------------------------------------------------

    [Fact]
    public void No_arguments_is_a_dry_run()
    {
        var options = ParseOk();
        Assert.False(options.Apply);
        Assert.False(options.IncludeOptIn);
        Assert.Null(options.Only);
    }

    [Fact]
    public void Flags_are_parsed_in_any_order()
    {
        var options = ParseOk("--all", "--apply");
        Assert.True(options.Apply);
        Assert.True(options.IncludeOptIn);
    }

    [Fact]
    public void Only_splits_trims_and_ignores_case_and_empty_entries()
    {
        var options = ParseOk("--only", " User-Temp ,chrome-cache,,", "--apply");
        Assert.True(options.Apply);
        Assert.Equal(2, options.Only!.Count);
        Assert.Contains("user-temp", options.Only);
        Assert.Contains("CHROME-CACHE", options.Only);
    }

    [Theory]
    [InlineData("--only")]                 // missing value at the end
    [InlineData("--only", "--apply")]      // flag mistaken for the value
    [InlineData("--only", ",, ,")]         // nothing but separators
    public void Only_without_ids_is_an_error(params string[] args) =>
        Assert.Contains("--only needs", ParseError(args));

    [Theory]
    [InlineData("--aply")]
    [InlineData("-apply")]
    [InlineData("apply")]
    public void Unknown_options_are_rejected_rather_than_ignored(string arg)
    {
        // A typo must never silently turn into "dry run" or, worse, "apply".
        Assert.Equal($"Unknown option: {arg}", ParseError(arg));
    }

    // --- Target selection ----------------------------------------------------------------

    private static readonly IReadOnlyList<CleanupTarget> Catalogue =
    [
        Fake("a"), Fake("b"), Fake("opt-in", defaultSelected: false), Fake("c"),
    ];

    private static CleanupTarget Fake(string id, bool defaultSelected = true) => new FolderTarget
    {
        Id = id,
        Name = id,
        Description = id,
        Roots = () => [],
        DefaultSelected = defaultSelected,
    };

    private static string[] Ids(IEnumerable<CleanupTarget> targets) => targets.Select(t => t.Id).ToArray();

    [Fact]
    public void Default_selection_excludes_opt_in_targets()
    {
        var (targets, error) = CleanOptions.Default.SelectTargets(Catalogue);
        Assert.Null(error);
        Assert.Equal(["a", "b", "c"], Ids(targets));
    }

    [Fact]
    public void All_includes_opt_in_targets() =>
        Assert.Equal(["a", "b", "opt-in", "c"], Ids(ParseOk("--all").SelectTargets(Catalogue).Targets));

    [Fact]
    public void Only_selects_exactly_those_in_catalogue_order_including_opt_in() =>
        Assert.Equal(["opt-in", "c"], Ids(ParseOk("--only", "c,OPT-IN").SelectTargets(Catalogue).Targets));

    [Fact]
    public void Only_with_unknown_ids_selects_nothing_and_names_them()
    {
        var (targets, error) = ParseOk("--only", "a,nope,zilch").SelectTargets(Catalogue);
        Assert.Empty(targets); // never clean a partial set when the user made a typo
        Assert.Contains("nope", error);
        Assert.Contains("zilch", error);
        Assert.DoesNotContain("a,", error);
    }

    [Fact]
    public void Real_catalogue_ids_are_unique_and_default_excludes_recycle_bin()
    {
        var ids = CleanupTargets.All.Select(t => t.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.DoesNotContain("recycle-bin", Ids(CleanOptions.Default.SelectTargets(CleanupTargets.All).Targets));
    }
}
