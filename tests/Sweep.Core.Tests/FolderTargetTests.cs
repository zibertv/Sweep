using System.Diagnostics;
using Sweep.Core.Cleaning;

namespace Sweep.Core.Tests;

public sealed class FolderTargetTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sweep-tests-" + Guid.NewGuid().ToString("N"));
    private readonly string _outside = Path.Combine(Path.GetTempPath(), "sweep-tests-outside-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTime Now = new(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);

    public FolderTargetTests()
    {
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_outside);
    }

    public void Dispose()
    {
        // Remove the junction first so cleanup can never recurse into _outside through it.
        foreach (var dir in Directory.EnumerateDirectories(_root, "*", SearchOption.AllDirectories).Reverse())
            if (new DirectoryInfo(dir).Attributes.HasFlag(FileAttributes.ReparsePoint)) Directory.Delete(dir);
        Directory.Delete(_root, recursive: true);
        Directory.Delete(_outside, recursive: true);
    }

    private FolderTarget Target(TimeSpan minAge = default, string pattern = "*") => new()
    {
        Id = "test",
        Name = "Test",
        Description = "Test",
        Roots = () => [_root],
        MinAge = minAge,
        SearchPattern = pattern,
        UtcNow = () => Now,
    };

    private static string MakeFile(string path, TimeSpan age, int bytes = 10)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[bytes]);
        File.SetLastWriteTimeUtc(path, Now - age);
        return path;
    }

    [Fact]
    public void Analyze_only_includes_files_older_than_MinAge()
    {
        var old = MakeFile(Path.Combine(_root, "old.tmp"), TimeSpan.FromDays(3), bytes: 100);
        MakeFile(Path.Combine(_root, "new.tmp"), TimeSpan.FromHours(1));

        var result = Target(TimeSpan.FromDays(1)).Analyze();

        Assert.Equal([old], result.Files);
        Assert.Equal(100, result.Bytes);
    }

    [Fact]
    public void Analyze_respects_search_pattern()
    {
        var match = MakeFile(Path.Combine(_root, "thumbcache_256.db"), TimeSpan.FromDays(1));
        MakeFile(Path.Combine(_root, "iconcache_256.db"), TimeSpan.FromDays(1));

        Assert.Equal([match], Target(pattern: "thumbcache_*.db").Analyze().Files);
    }

    [Fact]
    public void Junctions_are_never_followed_or_cleaned_through()
    {
        var precious = MakeFile(Path.Combine(_outside, "precious.txt"), TimeSpan.FromDays(30));
        var junction = Path.Combine(_root, "link");
        CreateJunction(junction, _outside);

        var target = Target();
        var analysis = target.Analyze();
        target.Clean(analysis);

        Assert.DoesNotContain(analysis.Files, f => f.Contains("precious", StringComparison.OrdinalIgnoreCase));
        Assert.True(File.Exists(precious));
        Assert.True(Directory.Exists(junction), "the junction itself should be left alone too");
    }

    [Fact]
    public void Clean_deletes_files_including_read_only_and_removes_empty_dirs_but_keeps_root()
    {
        var nested = MakeFile(Path.Combine(_root, "a", "b", "file.tmp"), TimeSpan.FromDays(2));
        var readOnly = MakeFile(Path.Combine(_root, "ro.tmp"), TimeSpan.FromDays(2));
        File.SetAttributes(readOnly, FileAttributes.ReadOnly);
        Directory.SetLastWriteTimeUtc(Path.Combine(_root, "a", "b"), Now - TimeSpan.FromDays(2));
        Directory.SetLastWriteTimeUtc(Path.Combine(_root, "a"), Now - TimeSpan.FromDays(2));

        var target = Target(TimeSpan.FromDays(1));
        var result = target.Clean(target.Analyze());

        Assert.Equal(2, result.Deleted);
        Assert.False(File.Exists(nested));
        Assert.False(File.Exists(readOnly));
        Assert.False(Directory.Exists(Path.Combine(_root, "a")));
        Assert.True(Directory.Exists(_root));
    }

    [Fact]
    public void Clean_skips_files_modified_after_analysis()
    {
        var file = MakeFile(Path.Combine(_root, "busy.tmp"), TimeSpan.FromDays(2));
        var target = Target(TimeSpan.FromDays(1));
        var analysis = target.Analyze();

        File.SetLastWriteTimeUtc(file, Now); // an app touched it in the meantime

        var result = target.Clean(analysis);
        Assert.Equal(0, result.Deleted);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void Clean_counts_locked_files_as_failed_instead_of_throwing()
    {
        var file = MakeFile(Path.Combine(_root, "locked.tmp"), TimeSpan.FromDays(2));
        var target = Target();
        var analysis = target.Analyze();

        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var result = target.Clean(analysis);
            Assert.Equal(1, result.Failed);
        }
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void Missing_root_is_not_an_error()
    {
        var target = new FolderTarget
        {
            Id = "x", Name = "x", Description = "x",
            Roots = () => [Path.Combine(_root, "does-not-exist")],
        };
        Assert.Equal(0, target.Analyze().ItemCount);
    }

    private static void CreateJunction(string link, string target)
    {
        // Junctions (unlike symlinks) don't need admin or Developer Mode.
        using var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
        })!;
        p.WaitForExit();
        Assert.True(Directory.Exists(link), "failed to create junction for test");
    }
}
