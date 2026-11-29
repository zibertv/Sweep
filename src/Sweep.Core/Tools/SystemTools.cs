using System.Globalization;
using System.Text;

namespace Sweep.Core.Tools;

public sealed record SystemTool(
    string Id,
    string Name,
    string Description,
    bool RequiresAdmin,
    Func<string> FileName,
    string Arguments,
    Func<Encoding?> Encoding)
{
    public Task<int> RunAsync(Action<OutputLine> onLine, CancellationToken ct) =>
        ProcessRunner.RunAsync(FileName(), Arguments, Encoding(), onLine, ct);
}

/// <summary>Built-in Windows scan and repair tools. Nothing here is third-party.</summary>
public static class SystemTools
{
    static SystemTools() => System.Text.Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    private static string System32 => Environment.GetFolderPath(Environment.SpecialFolder.System);

    // Console tools write in the OEM code page when redirected...
    private static Encoding Oem() => System.Text.Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);

    // ...except sfc, which writes raw UTF-16.
    private static Encoding Utf16() => System.Text.Encoding.Unicode;

    public static IReadOnlyList<SystemTool> All { get; } =
    [
        new("defender-update", "Update Defender definitions",
            "Downloads the latest Microsoft Defender malware definitions.",
            RequiresAdmin: false, FindMpCmdRun, "-SignatureUpdate", Oem),
        new("defender-quick", "Defender quick scan",
            "Scans the places malware usually hides (memory, startup items, system folders). A few minutes.",
            RequiresAdmin: false, FindMpCmdRun, "-Scan -ScanType 1", Oem),
        new("defender-full", "Defender full scan",
            "Scans every file on every fixed drive. Can take an hour or more.",
            RequiresAdmin: false, FindMpCmdRun, "-Scan -ScanType 2", Oem),
        new("sfc", "System File Checker",
            "Verifies protected Windows system files and repairs corrupted ones (sfc /scannow). 5–15 minutes.",
            RequiresAdmin: true, () => Path.Combine(System32, "sfc.exe"), "/scannow", Utf16),
        new("dism-scan", "DISM: scan component store",
            "Checks the Windows image that sfc repairs from for corruption. Read-only.",
            RequiresAdmin: true, () => Path.Combine(System32, "dism.exe"), "/Online /Cleanup-Image /ScanHealth", Oem),
        new("dism-restore", "DISM: repair component store",
            "Repairs the Windows image using Windows Update. Run this if sfc can't fix something, then run sfc again.",
            RequiresAdmin: true, () => Path.Combine(System32, "dism.exe"), "/Online /Cleanup-Image /RestoreHealth", Oem),
        new("dism-cleanup", "DISM: clean up old components",
            "Removes superseded Windows update components (WinSxS). Frees space; safe, but slow.",
            RequiresAdmin: true, () => Path.Combine(System32, "dism.exe"), "/Online /Cleanup-Image /StartComponentCleanup", Oem),
    ];

    public static SystemTool? Find(string id) =>
        All.FirstOrDefault(t => t.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Defender updates its platform out-of-band into ProgramData\...\Platform\&lt;version&gt;;
    /// the copy in Program Files can be stale. Prefer the newest platform build.
    /// </summary>
    private static string FindMpCmdRun()
    {
        var platformDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            @"Microsoft\Windows Defender\Platform");

        if (Directory.Exists(platformDir))
        {
            var newest = Directory.EnumerateDirectories(platformDir)
                .Select(dir => (Dir: dir, Version: Version.TryParse(Path.GetFileName(dir).Split('-')[0], out var v) ? v : null))
                .Where(x => x.Version is not null && File.Exists(Path.Combine(x.Dir, "MpCmdRun.exe")))
                .OrderByDescending(x => x.Version)
                .FirstOrDefault();
            if (newest.Dir is not null) return Path.Combine(newest.Dir, "MpCmdRun.exe");
        }

        var fallback = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Windows Defender\MpCmdRun.exe");
        return File.Exists(fallback)
            ? fallback
            : throw new FileNotFoundException("Microsoft Defender (MpCmdRun.exe) was not found.");
    }
}
