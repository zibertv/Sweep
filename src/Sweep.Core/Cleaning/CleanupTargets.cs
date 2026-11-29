namespace Sweep.Core.Cleaning;

public static class CleanupTargets
{
    private static string LocalAppData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static string WindowsDir => Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    private static string ProgramData => Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

    private static readonly TimeSpan OneDay = TimeSpan.FromDays(1);

    public static IReadOnlyList<CleanupTarget> All { get; } =
    [
        new FolderTarget
        {
            Id = "user-temp",
            Name = "User temp files",
            Description = "Your %TEMP% folder (files older than 24 hours).",
            Roots = () => [Path.GetTempPath()],
            MinAge = OneDay,
        },
        new FolderTarget
        {
            Id = "windows-temp",
            Name = "Windows temp files",
            Description = @"C:\Windows\Temp (files older than 24 hours).",
            Roots = () => [Path.Combine(WindowsDir, "Temp")],
            MinAge = OneDay,
            RequiresAdmin = true,
        },
        new FolderTarget
        {
            Id = "crash-dumps",
            Name = "App crash dumps & error reports",
            Description = "Your crash dumps and queued/archived Windows Error Reports.",
            Roots = () =>
            [
                Path.Combine(LocalAppData, "CrashDumps"),
                Path.Combine(LocalAppData, @"Microsoft\Windows\WER\ReportArchive"),
                Path.Combine(LocalAppData, @"Microsoft\Windows\WER\ReportQueue"),
            ],
        },
        new FolderTarget
        {
            Id = "system-crash-dumps",
            Name = "System crash dumps & error reports",
            Description = "Minidumps, live kernel reports and system-wide Windows Error Reports.",
            Roots = () =>
            [
                Path.Combine(WindowsDir, "Minidump"),
                Path.Combine(WindowsDir, "LiveKernelReports"),
                Path.Combine(ProgramData, @"Microsoft\Windows\WER\ReportArchive"),
                Path.Combine(ProgramData, @"Microsoft\Windows\WER\ReportQueue"),
            ],
            RequiresAdmin = true,
        },
        new FolderTarget
        {
            Id = "windows-update-cache",
            Name = "Windows Update download cache",
            Description = "Already-downloaded update packages. Windows re-downloads anything it still needs.",
            Roots = () => [Path.Combine(WindowsDir, @"SoftwareDistribution\Download")],
            MinAge = OneDay,
            RequiresAdmin = true,
        },
        new FolderTarget
        {
            Id = "chrome-cache",
            Name = "Chrome cache",
            Description = "Cached web content for all Chrome profiles. Logins, history and cookies are untouched.",
            Roots = () => ChromiumCacheDirs(Path.Combine(LocalAppData, @"Google\Chrome\User Data")),
            BlockingProcesses = ["chrome"],
        },
        new FolderTarget
        {
            Id = "edge-cache",
            Name = "Edge cache",
            Description = "Cached web content for all Edge profiles. Logins, history and cookies are untouched.",
            Roots = () => ChromiumCacheDirs(Path.Combine(LocalAppData, @"Microsoft\Edge\User Data")),
            BlockingProcesses = ["msedge"],
        },
        new FolderTarget
        {
            Id = "firefox-cache",
            Name = "Firefox cache",
            Description = "Cached web content for all Firefox profiles.",
            Roots = () => SubdirsNamed(Path.Combine(LocalAppData, @"Mozilla\Firefox\Profiles"), "cache2"),
            BlockingProcesses = ["firefox"],
        },
        new FolderTarget
        {
            Id = "thumbnail-cache",
            Name = "Thumbnail cache",
            Description = "Explorer thumbnail databases. Explorer keeps most of these locked, so expect skips.",
            Roots = () => [Path.Combine(LocalAppData, @"Microsoft\Windows\Explorer")],
            SearchPattern = "thumbcache_*.db",
            Recursive = false,
            RemoveEmptyDirectories = false,
            DefaultSelected = false,
        },
        new RecycleBinTarget
        {
            Id = "recycle-bin",
            Name = "Recycle Bin",
            Description = "Permanently deletes everything in the Recycle Bin on all drives.",
            DefaultSelected = false,
        },
    ];

    public static CleanupTarget? Find(string id) =>
        All.FirstOrDefault(t => t.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    private static IEnumerable<string> ChromiumCacheDirs(string userDataDir)
    {
        if (!Directory.Exists(userDataDir)) yield break;
        foreach (var profile in Directory.EnumerateDirectories(userDataDir))
        {
            var name = Path.GetFileName(profile);
            if (name != "Default" && !name.StartsWith("Profile ", StringComparison.Ordinal)) continue;
            yield return Path.Combine(profile, "Cache");
            yield return Path.Combine(profile, "Code Cache");
            yield return Path.Combine(profile, "GPUCache");
        }
    }

    private static IEnumerable<string> SubdirsNamed(string parent, string child)
    {
        if (!Directory.Exists(parent)) yield break;
        foreach (var dir in Directory.EnumerateDirectories(parent))
            yield return Path.Combine(dir, child);
    }
}
