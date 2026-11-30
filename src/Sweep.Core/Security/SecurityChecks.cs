using System.Management;
using System.Security.Principal;
using Microsoft.Win32;

namespace Sweep.Core.Security;

public enum CheckStatus { Ok, Warning, Bad, Unknown }

public sealed record SecurityCheck(string Name, CheckStatus Status, string Detail);

/// <summary>
/// Reads security state from built-in Windows sources (WMI + registry) and hands the raw
/// values to <see cref="SecurityRules"/> for the verdict. Read-only.
/// </summary>
public static class SecurityChecks
{
    private const string DefenderScope = @"root\Microsoft\Windows\Defender";

    public static IReadOnlyList<SecurityCheck> RunAll()
    {
        var results = new List<SecurityCheck>();
        results.Add(Guard("Antivirus registered", () => SecurityRules.Antivirus(ReadAntivirusProducts())));
        results.AddRange(GuardMany("Microsoft Defender", () => SecurityRules.Defender(ReadDefenderStatus())));
        results.Add(Guard("Recent threat detections", () => SecurityRules.RecentThreats(ReadThreatDetectionTimes(), DateTime.Now)));
        results.Add(Guard("Firewall", () => SecurityRules.Firewall(ReadFirewallProfiles())));
        results.Add(Guard("User Account Control", ReadUac));
        results.Add(Guard("Secure Boot", () => SecurityRules.SecureBoot(
            ReadDword(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State", "UEFISecureBootEnabled"))));
        results.Add(Guard("Local administrators", () => SecurityRules.LocalAdministrators(
            ReadLocalAdministrators(), Environment.UserName, Environment.UserDomainName)));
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

    // --- Readers -------------------------------------------------------------------------

    private static List<ManagementBaseObject> Query(string scope, string wql)
    {
        using var searcher = new ManagementObjectSearcher(scope, wql);
        using var results = searcher.Get();
        return results.Cast<ManagementBaseObject>().ToList();
    }

    private static IEnumerable<string> ReadAntivirusProducts() =>
        Query(@"root\SecurityCenter2", "SELECT displayName FROM AntiVirusProduct")
            .Select(o => o["displayName"]?.ToString())
            .OfType<string>();

    private static DefenderStatus ReadDefenderStatus()
    {
        var s = Query(DefenderScope, "SELECT * FROM MSFT_MpComputerStatus").FirstOrDefault()
            ?? throw new InvalidOperationException("Defender status unavailable");

        return new DefenderStatus(
            RunningMode: s["AMRunningMode"]?.ToString(),
            RealTimeProtection: s["RealTimeProtectionEnabled"] as bool?,
            SignatureAgeDays: Convert.ToUInt32(s["AntivirusSignatureAge"] ?? SecurityRules.Never),
            SignatureUpdated: s["AntivirusSignatureLastUpdated"]?.ToString() is { } d ? ManagementDateTimeConverter.ToDateTime(d) : null,
            QuickScanAgeDays: Convert.ToUInt32(s["QuickScanAge"] ?? SecurityRules.Never),
            FullScanAgeDays: Convert.ToUInt32(s["FullScanAge"] ?? SecurityRules.Never),
            TamperProtected: s["IsTamperProtected"] as bool?);
    }

    private static IEnumerable<DateTime> ReadThreatDetectionTimes() =>
        Query(DefenderScope, "SELECT InitialDetectionTime FROM MSFT_MpThreatDetection")
            .Select(o => o["InitialDetectionTime"]?.ToString())
            .OfType<string>()
            .Select(ManagementDateTimeConverter.ToDateTime);

    private static IReadOnlyList<FirewallProfile> ReadFirewallProfiles()
    {
        (string Label, string LocalKey, string PolicyKey)[] profiles =
        [
            ("Domain", "DomainProfile", "DomainProfile"),
            ("Private", "StandardProfile", "PrivateProfile"),
            ("Public", "PublicProfile", "PublicProfile"),
        ];
        return profiles.Select(p => new FirewallProfile(
                p.Label,
                PolicyEnabled: ReadDword($@"SOFTWARE\Policies\Microsoft\WindowsFirewall\{p.PolicyKey}", "EnableFirewall"),
                LocalEnabled: ReadDword($@"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\{p.LocalKey}", "EnableFirewall")))
            .ToList();
    }

    private static SecurityCheck ReadUac()
    {
        const string key = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System";
        return SecurityRules.Uac(ReadDword(key, "EnableLUA"), ReadDword(key, "ConsentPromptBehaviorAdmin"));
    }

    private static IReadOnlyList<AdminMember> ReadLocalAdministrators()
    {
        // Resolve by well-known SID so this works on non-English Windows too.
        var groupName = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null)
            .Translate(typeof(NTAccount)).Value.Split('\\').Last();

        return Query(@"root\cimv2",
                $"ASSOCIATORS OF {{Win32_Group.Domain='{Environment.MachineName}',Name='{groupName}'}} WHERE AssocClass=Win32_GroupUser Role=GroupComponent")
            .Select(o => new AdminMember(
                Name: o["Name"]?.ToString() ?? "?",
                Domain: o["Domain"]?.ToString() ?? "",
                // Nested groups (e.g. domain admins) have no Disabled property.
                Disabled: o.Properties.Cast<PropertyData>().Any(p => p.Name == "Disabled") && o["Disabled"] as bool? == true))
            .ToList();
    }

    private static int? ReadDword(string subKey, string valueName)
    {
        using var key = Registry.LocalMachine.OpenSubKey(subKey);
        return key?.GetValue(valueName) is int i ? i : null;
    }
}
