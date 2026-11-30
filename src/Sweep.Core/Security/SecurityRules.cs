namespace Sweep.Core.Security;

/// <summary>Raw Defender values as read from MSFT_MpComputerStatus. Ages are in days; uint.MaxValue means "never".</summary>
public sealed record DefenderStatus(
    string? RunningMode,
    bool? RealTimeProtection,
    uint SignatureAgeDays,
    DateTime? SignatureUpdated,
    uint QuickScanAgeDays,
    uint FullScanAgeDays,
    bool? TamperProtected);

/// <param name="PolicyEnabled">EnableFirewall from Group Policy (wins if present).</param>
/// <param name="LocalEnabled">EnableFirewall from the local firewall settings.</param>
public sealed record FirewallProfile(string Label, int? PolicyEnabled, int? LocalEnabled);

public sealed record AdminMember(string Name, string Domain, bool Disabled);

/// <summary>
/// Pure decision logic for <see cref="SecurityChecks"/>: values in, verdict out.
/// No WMI, registry or clock access here, so every rule is unit-testable.
/// </summary>
public static class SecurityRules
{
    public const uint Never = uint.MaxValue;

    public static SecurityCheck Antivirus(IEnumerable<string> registeredProducts)
    {
        var names = registeredProducts.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct().ToList();
        return names.Count > 0
            ? new("Antivirus registered", CheckStatus.Ok, string.Join(", ", names))
            : new("Antivirus registered", CheckStatus.Bad, "No antivirus product registered with Windows Security Center");
    }

    public static IReadOnlyList<SecurityCheck> Defender(DefenderStatus s)
    {
        var checks = new List<SecurityCheck>();

        var passive = s.RunningMode?.Contains("Passive", StringComparison.OrdinalIgnoreCase) == true;
        checks.Add((passive, s.RealTimeProtection) switch
        {
            (true, _) => new("Defender real-time protection", CheckStatus.Ok, $"Passive mode ({s.RunningMode}) — another antivirus is primary"),
            (_, true) => new("Defender real-time protection", CheckStatus.Ok, "On"),
            (_, false) => new("Defender real-time protection", CheckStatus.Bad, "Off"),
            (_, null) => new("Defender real-time protection", CheckStatus.Unknown, "Not reported"),
        });

        var sigDetail = s.SignatureUpdated is { } updated
            ? $"Updated {updated:yyyy-MM-dd HH:mm} ({AgeText(s.SignatureAgeDays)})"
            : AgeText(s.SignatureAgeDays);
        checks.Add(new("Defender definitions",
            s.SignatureAgeDays <= 1 ? CheckStatus.Ok : s.SignatureAgeDays <= 7 ? CheckStatus.Warning : CheckStatus.Bad,
            sigDetail));

        var newestScan = Math.Min(s.QuickScanAgeDays, s.FullScanAgeDays);
        checks.Add(new("Last Defender scan",
            newestScan <= 7 ? CheckStatus.Ok : CheckStatus.Warning,
            $"Quick: {AgeText(s.QuickScanAgeDays)} · Full: {AgeText(s.FullScanAgeDays)}"));

        if (s.TamperProtected is { } tamper)
        {
            checks.Add(tamper
                ? new("Tamper protection", CheckStatus.Ok, "On")
                : new("Tamper protection", CheckStatus.Warning, "Off — malware can disable Defender settings more easily"));
        }
        return checks;
    }

    public static SecurityCheck RecentThreats(IEnumerable<DateTime> detectionTimes, DateTime now, int windowDays = 30)
    {
        var since = now.AddDays(-windowDays);
        var count = detectionTimes.Count(t => t >= since && t <= now);
        return count == 0
            ? new("Recent threat detections", CheckStatus.Ok, $"None in the last {windowDays} days")
            : new("Recent threat detections", CheckStatus.Warning,
                $"{count} in the last {windowDays} days — review in Windows Security → Protection history");
    }

    public static SecurityCheck Firewall(IReadOnlyList<FirewallProfile> profiles)
    {
        // Group Policy overrides the local setting when present.
        var states = profiles
            .Select(p => (p.Label, Enabled: (p.PolicyEnabled ?? p.LocalEnabled) is { } v ? v != 0 : (bool?)null))
            .ToList();

        var detail = string.Join(" · ", states.Select(s => $"{s.Label}: {(s.Enabled switch { true => "on", false => "OFF", null => "?" })}"));
        var status = states.Any(s => s.Enabled == false) ? CheckStatus.Bad
            : states.Any(s => s.Enabled is null) ? CheckStatus.Unknown
            : CheckStatus.Ok;
        return new("Firewall", status, detail);
    }

    /// <param name="enableLua">EnableLUA: 0 disables UAC entirely.</param>
    /// <param name="consentPromptBehaviorAdmin">0 = elevate without prompting ("Never notify"); 5 is the Windows default.</param>
    public static SecurityCheck Uac(int? enableLua, int? consentPromptBehaviorAdmin)
    {
        if (enableLua == 0)
            return new("User Account Control", CheckStatus.Bad, "Disabled — every program runs with full admin rights");
        if (consentPromptBehaviorAdmin == 0)
            return new("User Account Control", CheckStatus.Warning, "On, but admins are elevated without any prompt (\"Never notify\")");
        return new("User Account Control", CheckStatus.Ok, "On");
    }

    public static SecurityCheck SecureBoot(int? uefiSecureBootEnabled) => uefiSecureBootEnabled switch
    {
        1 => new("Secure Boot", CheckStatus.Ok, "On"),
        0 => new("Secure Boot", CheckStatus.Warning, "Off — enable it in UEFI firmware settings"),
        _ => new("Secure Boot", CheckStatus.Unknown, "Not reported (legacy BIOS boot?)"),
    };

    public static SecurityCheck LocalAdministrators(IReadOnlyList<AdminMember> members, string userName, string userDomain)
    {
        var iAmMember = members.Any(m => m.Name.Equals(userName, StringComparison.OrdinalIgnoreCase)
                                         && m.Domain.Equals(userDomain, StringComparison.OrdinalIgnoreCase));
        var detail = string.Join(", ", members.Select(m => m.Disabled ? $"{m.Name} (disabled)" : m.Name));

        if (!members.Any(m => !m.Disabled))
            return new("Local administrators", CheckStatus.Bad, $"No enabled admin accounts — you could be locked out. Members: {detail}");
        if (!iAmMember)
            return new("Local administrators", CheckStatus.Warning, $"You ({userName}) are not an administrator. Members: {detail}");
        return new("Local administrators", CheckStatus.Ok, detail);
    }

    public static string AgeText(uint days) => days switch
    {
        Never => "never",
        0 => "today",
        1 => "1 day ago",
        _ => $"{days} days ago",
    };
}
