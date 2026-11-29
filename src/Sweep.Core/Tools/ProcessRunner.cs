using System.Diagnostics;
using System.Text;

namespace Sweep.Core.Tools;

/// <param name="IsProgress">A progress line (e.g. "Verification 42% complete") that should overwrite the previous one.</param>
public sealed record OutputLine(string Text, bool IsProgress, bool IsError);

public static class ProcessRunner
{
    /// <summary>
    /// Runs a console process, streaming its output line by line. Splits on both \r and \n so
    /// tools that redraw progress with \r (sfc, DISM) produce separate progress lines.
    /// Cancelling kills the whole process tree.
    /// </summary>
    public static async Task<int> RunAsync(
        string fileName, string arguments, Encoding? encoding, Action<OutputLine> onLine, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(fileName, arguments)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        if (encoding is not null)
        {
            psi.StandardOutputEncoding = encoding;
            psi.StandardErrorEncoding = encoding;
        }

        using var process = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start {fileName}");
        using var _ = ct.Register(() =>
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { /* already exited */ }
        });

        var gate = new object();
        void Emit(OutputLine line) { lock (gate) onLine(line); }

        await Task.WhenAll(
            PumpAsync(process.StandardOutput, isError: false, Emit),
            PumpAsync(process.StandardError, isError: true, Emit));
        await process.WaitForExitAsync(CancellationToken.None);

        ct.ThrowIfCancellationRequested();
        return process.ExitCode;
    }

    private static async Task PumpAsync(StreamReader reader, bool isError, Action<OutputLine> emit)
    {
        var buffer = new char[4096];
        var line = new StringBuilder();
        int read;
        while ((read = await reader.ReadAsync(buffer)) > 0)
        {
            for (var i = 0; i < read; i++)
            {
                var c = buffer[i];
                if (c is '\r' or '\n')
                {
                    Flush();
                }
                else if (c != '\0')
                {
                    line.Append(c);
                }
            }
        }
        Flush();

        void Flush()
        {
            if (line.Length == 0) return;
            var text = line.ToString();
            line.Clear();
            if (string.IsNullOrWhiteSpace(text)) return;
            emit(new OutputLine(text.TrimEnd(), IsProgressLine(text), isError));
        }
    }

    internal static bool IsProgressLine(string text) =>
        text.Contains('%') && text.Length < 120 &&
        (text.Contains("complete", StringComparison.OrdinalIgnoreCase) || text.TrimStart().StartsWith('['));
}
