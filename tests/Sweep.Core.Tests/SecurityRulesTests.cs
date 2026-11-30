using Sweep.Core.Security;

namespace Sweep.Core.Tests;

public sealed class SecurityRulesTests
{
    private static DefenderStatus Healthy() => new(
        RunningMode: "Normal",
        RealTimeProtection: true,
        SignatureAgeDays: 0,
        SignatureUpdated: new DateTime(2026, 11, 29, 10, 46, 0),
        QuickScanAgeDays: 0,
        FullScanAgeDays: SecurityRules.Never,
        TamperProtected: true);

    private static SecurityCheck Find(IEnumerable<SecurityCheck> checks, string name) => checks.Single(c => c.Name == name);

    // --- Antivirus -----------------------------------------------------------------------

    [Fact]
    public void Antivirus_ok_lists_distinct_products()
    {
        var check = SecurityRules.Antivirus(["Windows Defender", "Windows Defender", "Bitdefender"]);
        Assert.Equal(CheckStatus.Ok, check.Status);
        Assert.Equal("Windows Defender, Bitdefender", check.Detail);
    }

    [Fact]
    public void Antivirus_none_registered_is_bad() =>
        Assert.Equal(CheckStatus.Bad, SecurityRules.Antivirus(["", "  "]).Status);

    // --- Defender ------------------------------------------------------------------------

    [Fact]
    public void Defender_healthy_machine_is_all_ok()
    {
        var checks = SecurityRules.Defender(Healthy());
        Assert.All(checks, c => Assert.Equal(CheckStatus.Ok, c.Status));
        Assert.Contains("Full: never", Find(checks, "Last Defender scan").Detail);
    }

    [Fact]
    public void Defender_realtime_off_is_bad() =>
        Assert.Equal(CheckStatus.Bad,
            Find(SecurityRules.Defender(Healthy() with { RealTimeProtection = false }), "Defender real-time protection").Status);

    [Fact]
    public void Defender_realtime_not_reported_is_unknown_not_bad() =>
        Assert.Equal(CheckStatus.Unknown,
            Find(SecurityRules.Defender(Healthy() with { RealTimeProtection = null }), "Defender real-time protection").Status);

    [Fact]
    public void Defender_passive_mode_is_ok_even_with_realtime_off()
    {
        // With a third-party AV installed, Defender goes passive and reports real-time off. That's expected, not a problem.
        var check = Find(SecurityRules.Defender(Healthy() with { RunningMode = "Passive Mode", RealTimeProtection = false }),
            "Defender real-time protection");
        Assert.Equal(CheckStatus.Ok, check.Status);
        Assert.Contains("another antivirus", check.Detail);
    }

    [Theory]
    [InlineData(0u, CheckStatus.Ok)]
    [InlineData(1u, CheckStatus.Ok)]
    [InlineData(2u, CheckStatus.Warning)]
    [InlineData(7u, CheckStatus.Warning)]
    [InlineData(8u, CheckStatus.Bad)]
    [InlineData(SecurityRules.Never, CheckStatus.Bad)]
    public void Defender_definition_age_thresholds(uint ageDays, CheckStatus expected) =>
        Assert.Equal(expected,
            Find(SecurityRules.Defender(Healthy() with { SignatureAgeDays = ageDays }), "Defender definitions").Status);

    [Theory]
    [InlineData(0u, SecurityRules.Never, CheckStatus.Ok)]       // quick scan today, never a full scan: fine
    [InlineData(SecurityRules.Never, 3u, CheckStatus.Ok)]       // full scan counts too
    [InlineData(8u, 30u, CheckStatus.Warning)]
    [InlineData(SecurityRules.Never, SecurityRules.Never, CheckStatus.Warning)]
    public void Defender_scan_recency_uses_the_newest_scan(uint quick, uint full, CheckStatus expected) =>
        Assert.Equal(expected,
            Find(SecurityRules.Defender(Healthy() with { QuickScanAgeDays = quick, FullScanAgeDays = full }), "Last Defender scan").Status);

    [Fact]
    public void Defender_tamper_protection_off_warns_and_unreported_is_omitted()
    {
        Assert.Equal(CheckStatus.Warning,
            Find(SecurityRules.Defender(Healthy() with { TamperProtected = false }), "Tamper protection").Status);
        Assert.DoesNotContain(SecurityRules.Defender(Healthy() with { TamperProtected = null }), c => c.Name == "Tamper protection");
    }

    // --- Threats -------------------------------------------------------------------------

    [Fact]
    public void RecentThreats_only_counts_detections_inside_the_window()
    {
        var now = new DateTime(2026, 11, 29);
        var check = SecurityRules.RecentThreats(
            [now.AddDays(-1), now.AddDays(-29), now.AddDays(-31), now.AddDays(-400)], now);

        Assert.Equal(CheckStatus.Warning, check.Status);
        Assert.StartsWith("2 in the last 30 days", check.Detail);
    }

    [Fact]
    public void RecentThreats_none_is_ok() =>
        Assert.Equal(CheckStatus.Ok, SecurityRules.RecentThreats([], DateTime.Now).Status);

    // --- Firewall ------------------------------------------------------------------------

    [Fact]
    public void Firewall_all_on_is_ok()
    {
        var check = SecurityRules.Firewall([new("Domain", null, 1), new("Private", null, 1), new("Public", null, 1)]);
        Assert.Equal(CheckStatus.Ok, check.Status);
        Assert.Equal("Domain: on · Private: on · Public: on", check.Detail);
    }

    [Fact]
    public void Firewall_any_profile_off_is_bad() =>
        Assert.Equal(CheckStatus.Bad,
            SecurityRules.Firewall([new("Domain", null, 1), new("Public", null, 0)]).Status);

    [Fact]
    public void Firewall_group_policy_overrides_local_setting()
    {
        // Locally off, but forced on by policy: on.
        Assert.Equal(CheckStatus.Ok, SecurityRules.Firewall([new("Public", PolicyEnabled: 1, LocalEnabled: 0)]).Status);
        // Locally on, but forced off by policy: off.
        Assert.Equal(CheckStatus.Bad, SecurityRules.Firewall([new("Public", PolicyEnabled: 0, LocalEnabled: 1)]).Status);
    }

    [Fact]
    public void Firewall_missing_values_are_unknown_not_ok() =>
        Assert.Equal(CheckStatus.Unknown,
            SecurityRules.Firewall([new("Domain", null, 1), new("Public", null, null)]).Status);

    // --- UAC / Secure Boot ---------------------------------------------------------------

    [Theory]
    [InlineData(1, 5, CheckStatus.Ok)]       // Windows default
    [InlineData(1, 2, CheckStatus.Ok)]       // "Always notify"
    [InlineData(1, null, CheckStatus.Ok)]
    [InlineData(1, 0, CheckStatus.Warning)]  // "Never notify" — what this PC had
    [InlineData(0, 5, CheckStatus.Bad)]      // UAC disabled entirely
    [InlineData(0, 0, CheckStatus.Bad)]      // disabled wins over the prompt setting
    public void Uac(int? enableLua, int? consent, CheckStatus expected) =>
        Assert.Equal(expected, SecurityRules.Uac(enableLua, consent).Status);

    [Theory]
    [InlineData(1, CheckStatus.Ok)]
    [InlineData(0, CheckStatus.Warning)]
    [InlineData(null, CheckStatus.Unknown)]
    public void SecureBoot(int? value, CheckStatus expected) =>
        Assert.Equal(expected, SecurityRules.SecureBoot(value).Status);

    // --- Local administrators ------------------------------------------------------------

    private static readonly AdminMember BuiltIn = new("Administrator", "PC", Disabled: true);
    private static readonly AdminMember Vincent = new("Vincent", "PC", Disabled: false);

    [Fact]
    public void Admins_ok_when_current_user_is_an_enabled_member()
    {
        var check = SecurityRules.LocalAdministrators([BuiltIn, Vincent], "vincent", "pc");
        Assert.Equal(CheckStatus.Ok, check.Status);
        Assert.Equal("Administrator (disabled), Vincent", check.Detail);
    }

    [Fact]
    public void Admins_warns_when_current_user_was_removed()
    {
        // The Nov 23 netplwiz scenario, seen from an account that still has admin elsewhere.
        var check = SecurityRules.LocalAdministrators([BuiltIn, new("Helpdesk", "PC", false)], "Vincent", "PC");
        Assert.Equal(CheckStatus.Warning, check.Status);
        Assert.Contains("You (Vincent) are not an administrator", check.Detail);
    }

    [Fact]
    public void Admins_bad_when_no_enabled_admin_exists()
    {
        // The exact Nov 23 lockout: only the disabled built-in Administrator left.
        var check = SecurityRules.LocalAdministrators([BuiltIn], "Vincent", "PC");
        Assert.Equal(CheckStatus.Bad, check.Status);
        Assert.Contains("locked out", check.Detail);
    }

    [Fact]
    public void Admins_same_name_in_another_domain_is_not_me() =>
        Assert.Equal(CheckStatus.Warning,
            SecurityRules.LocalAdministrators([new("Vincent", "CORP", false)], "Vincent", "PC").Status);

    [Theory]
    [InlineData(0u, "today")]
    [InlineData(1u, "1 day ago")]
    [InlineData(12u, "12 days ago")]
    [InlineData(SecurityRules.Never, "never")]
    public void AgeText(uint days, string expected) => Assert.Equal(expected, SecurityRules.AgeText(days));
}
