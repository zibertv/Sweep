using Sweep.Core.Tools;

namespace Sweep.Core.Tests;

public sealed class ProcessRunnerTests
{
    [Theory]
    [InlineData("Verification 42% complete.", true)]
    [InlineData("[=====                      10.0%                           ]", true)]
    [InlineData("Windows Resource Protection did not find any integrity violations.", false)]
    [InlineData("Scan finished. 100% of files", false)]
    public void Detects_progress_lines(string text, bool expected) =>
        Assert.Equal(expected, ProcessRunner.IsProgressLine(text));

    [Fact]
    public async Task Streams_output_and_returns_exit_code()
    {
        var lines = new List<OutputLine>();
        var code = await ProcessRunner.RunAsync("cmd.exe", "/c echo hello& echo oops 1>&2& exit 3", null, lines.Add, default);

        Assert.Equal(3, code);
        Assert.Contains(lines, l => l is { Text: "hello", IsError: false });
        Assert.Contains(lines, l => l is { Text: "oops", IsError: true });
    }

    [Fact]
    public async Task Cancellation_kills_the_process()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
        var started = DateTime.UtcNow;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ProcessRunner.RunAsync("ping.exe", "-n 30 127.0.0.1", null, _ => { }, cts.Token));

        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(10));
    }
}
