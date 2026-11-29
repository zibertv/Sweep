using System.Runtime.InteropServices;

namespace Sweep.Core.Cleaning;

/// <summary>Empties the Recycle Bin on all drives via the shell API.</summary>
public sealed class RecycleBinTarget : CleanupTarget
{
    public override AnalysisResult Analyze(CancellationToken ct = default)
    {
        if (GetSkipReason() is { } reason) return AnalysisResult.Skip(this, reason);

        var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
        var hr = SHQueryRecycleBin(null, ref info);
        if (hr != 0) return AnalysisResult.Skip(this, $"Couldn't query Recycle Bin (0x{hr:X8})");

        return new AnalysisResult(this, info.i64Size, (int)Math.Min(info.i64NumItems, int.MaxValue), [], null);
    }

    public override CleanResult Clean(AnalysisResult analysis, CancellationToken ct = default)
    {
        if (analysis.Skipped) return new CleanResult(this, 0, 0, 0, analysis.SkipReason);
        if (analysis.ItemCount == 0) return new CleanResult(this, 0, 0, 0);

        const uint flags = SHERB_NOCONFIRMATION | SHERB_NOPROGRESSUI | SHERB_NOSOUND;
        var hr = SHEmptyRecycleBin(IntPtr.Zero, null, flags);
        return hr == 0
            ? new CleanResult(this, analysis.Bytes, analysis.ItemCount, 0)
            : new CleanResult(this, 0, 0, analysis.ItemCount, $"Empty failed (0x{hr:X8})");
    }

    private const uint SHERB_NOCONFIRMATION = 0x1;
    private const uint SHERB_NOPROGRESSUI = 0x2;
    private const uint SHERB_NOSOUND = 0x4;

    [StructLayout(LayoutKind.Sequential)]
    private struct SHQUERYRBINFO
    {
        public int cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string? pszRootPath, ref SHQUERYRBINFO pSHQueryRBInfo);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? pszRootPath, uint dwFlags);
}
