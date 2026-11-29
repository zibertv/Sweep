using System.Runtime.InteropServices;
using Sweep.Core;

namespace Sweep.Gui;

/// <summary>
/// Single window, no tray icon, no background work after close. Closing the window cancels
/// anything in flight (including child scan processes) and exits.
/// </summary>
internal sealed class MainForm : Form
{
    private readonly CancellationTokenSource _lifetime = new();

    public MainForm()
    {
        Text = Elevation.IsElevated ? "Sweep (Administrator)" : "Sweep";
        Font = SystemFonts.MessageBoxFont ?? Font;
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(760, 520);
        Size = new Size(900, 620);
        Icon = LoadAppIcon();

        var clean = new CleanPanel(_lifetime.Token);
        var tabs = new TabControl { Dock = DockStyle.Fill, Padding = new Point(14, 5) };
        tabs.TabPages.Add(Page("Run", new RunPanel(() => clean.SelectedTargets, _lifetime.Token)));
        tabs.TabPages.Add(Page("Clean", clean));
        tabs.TabPages.Add(Page("Security", new SecurityPanel()));

        Controls.Add(tabs);
        Controls.Add(BuildHeader());
    }

    private static Icon LoadAppIcon()
    {
        using var stream = typeof(MainForm).Assembly.GetManifestResourceStream("Sweep.ico");
        return stream is null ? SystemIcons.Application : new Icon(stream);
    }

    private static TabPage Page(string title, Control content)
    {
        content.Dock = DockStyle.Fill;
        var page = new TabPage(title) { Padding = new Padding(10), UseVisualStyleBackColor = true };
        page.Controls.Add(content);
        return page;
    }

    private Control BuildHeader()
    {
        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 2,
            Padding = new Padding(10, 8, 10, 8),
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var status = new Label
        {
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Text = Elevation.IsElevated
                ? "Running as administrator — all items available."
                : "Running as a standard user — admin-only items are disabled.",
        };
        header.Controls.Add(status, 0, 0);

        if (!Elevation.IsElevated)
        {
            var elevate = new Button { Text = "Restart as administrator", AutoSize = true, FlatStyle = FlatStyle.System };
            elevate.HandleCreated += (_, _) => ShowUacShield(elevate);
            elevate.Click += (_, _) =>
            {
                if (Elevation.TryRelaunchElevated()) Close();
            };
            header.Controls.Add(elevate, 1, 0);
        }
        return header;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _lifetime.Cancel();
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _lifetime.Dispose();
        base.Dispose(disposing);
    }

    private const int BCM_SETSHIELD = 0x160C;

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    private static void ShowUacShield(Button button) =>
        SendMessage(button.Handle, BCM_SETSHIELD, IntPtr.Zero, new IntPtr(1));
}
