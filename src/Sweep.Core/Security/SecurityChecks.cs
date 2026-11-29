using System.Management;
using System.Security.Principal;
using Microsoft.Win32;

namespace Sweep.Core.Security;

public enum CheckStatus { Ok, Warning, Bad, Unknown }

public sealed record SecurityCheck(string Name, CheckStatus Status, string Detail);

/// <summary>Read-only security posture checks using only built-in Windows sources (WMI + registry).</summary>
public static class SecurityChecks
{
    private const uint NeverScanned = uint.MaxValue;

    public static IReadOnlyList<SecurityCheck> RunAll()
    {
        var results = new List<SecurityCheck>();
        results.Add(Guard("Antivirus registered", AntivirusProducts));
        results.AddRange(GuardMany("Microsoft Defender", DefenderStatus));
        results.Add(Guard("Recent threat detections", RecentThreats));
        results.Add(Guard("Firewall", Firewall));
        results.Add(Guard("User Account Control", Uac));
        results.Add(Guard("Secure Boot", SecureBoot));
        results.Add(Guard("Local administrators", LocalAdministrators));
        return results;
    }

    private static SecurityCheck Guard(string name, Func<SecurityCheck> check)
    {
        try { return check(); }
        catch (Exception e) { return new SecurityCheck(name, CheckStatus.Unknown, Describe(e)); }
    }

    private static IEnumerable<SecurityCheck> GuardMany(string name, Func<IReadOnlyList<SecurityCheck>> checks)
    {
        try { return checks(); }
        catch (Exception e) { return [new SecurityCheck(name, CheckStatus.Unknown, Describe(e))]; }
    }

    private static string Describe(Exception e) => e switch
    {
        ManagementException { ErrorCode: ManagementStatus.AccessDenied } or UnauthorizedAccessException
            => "Access denied — run as administrator to see this",
        ManagementException { ErrorCode: ManagementStatus.InvalidNamespace or ManagementStatus.InvalidClass }
            => "Not available on this system",
        _ => e.Message,
    };

    private static List<ManagementBaseObject> Query(string scope, string wql)
    {
        using var searcher = new ManagementObjectSearcher(scope, wql);
        using var results = searcher.Get();
        return results.Cast<ManagementBaseObject>().ToList();
    }

    // --- Antivirus / Defender ------------------------------------------------------------

    private static SecurityCheck AntivirusProducts()
    {
        var names = Query(@"root\SecurityCenter2", "SELECT displayName FROM AntiVirusProduct")
            .Select(o => o["displayName"]?.ToString())
            .OfType<string>()
            .Distinct()
            .ToList();

        return names.Count > 0
            ? new SecurityCheck("Antivirus registered", CheckStatus.Ok, string.Join(", ", names))
            : new SecurityCheck("Antivirus registered", CheckStatus.Bad, "No antivirus product registered with Windows Security Center");
    }

    private static IReadOnlyList<SecurityCheck> DefenderStatus()
    {
        var status = Query(@"root\Microsoft\Windows\Defender", "SELECT * FROM MSFT_MpComputerStatus").FirstOrDefault()
            ?? throw new InvalidOperationException("Defender status unavailable");

        var checks = new List<SecurityCheck>();
        var mode = status["AMRunningMode"]?.ToString() ?? "";
        var passive = mode.Contains("Passive", StringComparison.OrdinalIgnoreCase);

        var realTime = status["RealTimeProtectionEnabled"] as bool? == true;
        checks.Add(passive
            ? new SecurityCheck("Defender real-time protection", CheckStatus.Ok, $"Passive mode ({mode}) — another antivirus is primary")
            : realTime
                ? new SecurityCheck("Defender real-time protection", CheckStatus.Ok, "On")
                : new SecurityCheck("Defender real-time protection", CheckStatus.Bad, "Off"));

        var sigAge = Convert.ToUInt32(status["AntivirusSignatureAge"] ?? NeverScanned);
        var sigUpdated = status["AntivirusSignatureLastUpdated"]?.ToString() is { } s ? ManagementDateTimeConverter.ToDateTime(s) : (DateTime?)null;
        var sigDetail = sigUpdated is { } d ? $"Updated {d:yyyy-MM-dd HH:mm} ({AgeText(sigAge)})" : AgeText(sigAge);
        checks.Add(new SecurityCheck("Defender definitions",
            sigAge <= 1 ? CheckStatus.Ok : sigAge <= 7 ? CheckStatus.Warning : CheckStatus.Bad, sigDetail));

        var quickAge = Convert.ToUInt32(status["QuickScanAge"] ?? NeverScanned);
        var fullAge = Convert.ToUInt32(status["FullScanAge"] ?? NeverScanned);
        checks.Add(new SecurityCheck("Last Defender scan",
            Math.Min(quickAge, fullAge) <= 7 ? CheckStatus.Ok : CheckStatus.Warning,
            $"Quick: {AgeText(quickAge)} · Full: {AgeText(fullAge)}"));

        if (status["IsTamperProtected"] is bool tamper)
        {
            checks.Add(tamper
                ? new SecurityCheck("Tamper protection", CheckStatus.Ok, "On")
                : new SecurityCheck("Tamper protection", CheckStatus.Warning, "Off — malware can disable Defender settings more easily"));
        }
        return checks;
    }

    private static SecurityCheck RecentThreats()
    {
        var since = DateTime.Now.AddDays(-30);
        var count = Query(@"root\Microsoft\Windows\Defender", "SELECT InitialDetectionTime FROM MSFT_MpThreatDetection")
            .Count(o => o["InitialDetectionTime"]?.ToString() is { } t && ManagementDateTimeConverter.ToDateTime(t) >= since);

        return count == 0
            ? new SecurityCheck("Recent threat detections", CheckStatus.Ok, "None in the last 30 days")
            : new SecurityCheck("Recent threat detections", CheckStatus.Warning,
                $"{count} in the last 30 days — review in Windows Security → Protection history");
    }

    private static string AgeText(uint days) => days switch
    {
        NeverScanned => "never",
        0 => "today",
        1 => "1 day ago",
        _ => $"{days} days ago",
    };

    // --- Firewall / UAC / Secure Boot ----------------------------------------------------

    private static SecurityCheck Firewall()
    {
        (string Label, string Key)[] profiles =
        [
            ("Domain", "DomainProfile"),
            ("Private", "StandardProfile"),
            ("Public", "PublicProfile"),
        ];

        var states = profiles.Select(p => (p.Label, Enabled: FirewallEnabled(p.Key))).ToList();
        var detail = string.Join(" · ", states.Select(s => $"{s.Label}: {(s.Enabled switch { true => "on", false => "OFF", null => "?" })}"));

        var status = states.Any(s => s.Enabled == false) ? CheckStatus.Bad
            : states.Any(s => s.Enabled is null) ? CheckStatus.Unknown
            : CheckStatus.Ok;
        return new SecurityCheck("Firewall", status, detail);
    }

    private static bool? FirewallEnabled(string profileKey)
    {
        // Group Policy overrides local settings, so check it first.
        var policyName = profileKey == "StandardProfile" ? "PrivateProfile" : profileKey;
        var policy = ReadDword($@"SOFTWARE\Policies\Microsoft\WindowsFirewall\{policyName}", "EnableFirewall");
        if (policy is not null) return policy != 0;

        var local = ReadDword($@"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\{profileKey}", "EnableFirewall");
        return local is null ? null : local != 0;
    }

    private static SecurityCheck Uac()
    {
        const string key = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System";
        var enableLua = ReadDword(key, "EnableLUA");
        var consent = ReadDword(key, "ConsentPromptBehaviorAdmin");

        if (enableLua == 0)
            return new SecurityCheck("User Account Control", CheckStatus.Bad, "Disabled — every program runs with full admin rights");
        if (consent == 0)
            return new SecurityCheck("User Account Control", CheckStatus.Warning, "On, but admins are elevated without any prompt");
        return new SecurityCheck("User Account Control", CheckStatus.Ok, "On");
    }

    private static SecurityCheck SecureBoot()
    {
        var value = ReadDword(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State", "UEFISecureBootEnabled");
        return value switch
        {
            1 => new SecurityCheck("Secure Boot", CheckStatus.Ok, "On"),
            0 => new SecurityCheck("Secure Boot", CheckStatus.Warning, "Off — enable it in UEFI firmware settings"),
            _ => new SecurityCheck("Secure Boot", CheckStatus.Unknown, "Not reported (legacy BIOS boot?)"),
        };
    }

    // --- Local administrators ------------------------------------------------------------

    private static SecurityCheck LocalAdministrators()
    {
        // Resolve by well-known SID so this works on non-English Windows too.
        var groupName = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null)
            .Translate(typeof(NTAccount)).Value.Split('\\').Last();
        var machine = Environment.MachineName;

        var members = Query(@"root\cimv2",
                $"ASSOCIATORS OF {{Win32_Group.Domain='{machine}',Name='{groupName}'}} WHERE AssocClass=Win32_GroupUser Role=GroupComponent")
            .Select(o => new
            {
                Name = o["Name"]?.ToString() ?? "?",
                Domain = o["Domain"]?.ToString() ?? "",
                // Groups (e.g. domain admins) have no Disabled property.
                Disabled = o.Properties.Cast<PropertyData>().Any(p => p.Name == "Disabled") && o["Disabled"] as bool? == true,
            })
            .ToList();

        var me = Environment.UserName;
        var iAmMember = members.Any(m => m.Name.Equals(me, StringComparison.OrdinalIgnoreCase)
                                         && m.Domain.Equals(Environment.UserDomainName, StringComparison.OrdinalIgnoreCase));
        var enabledCount = members.Count(m => !m.Disabled);
        var detail = string.Join(", ", members.Select(m => m.Disabled ? $"{m.Name} (disabled)" : m.Name));

        if (enabledCount == 0)
            return new SecurityCheck("Local administrators", CheckStatus.Bad, $"No enabled admin accounts — you could be locked out. Members: {detail}");
        if (!iAmMember)
            return new SecurityCheck("Local administrators", CheckStatus.Warning, $"You ({me}) are not an administrator. Members: {detail}");
        return new SecurityCheck("Local administrators", CheckStatus.Ok, detail);
    }

    private static int? ReadDword(string subKey, string valueName)
    {
        using var key = Registry.LocalMachine.OpenSubKey(subKey);
        return key?.GetValue(valueName) is int i ? i : null;
    }
}
