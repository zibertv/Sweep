using System.Diagnostics;
using Sweep.Core.Security;

namespace Sweep.Gui;

internal sealed class SecurityPanel : UserControl
{
    private readonly ListView _list;
    private readonly Button _refresh;
    private readonly Label _summary;
    private bool _loadedOnce;
    private Font? _boldFont;

    public SecurityPanel()
    {
        _list = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            ShowItemToolTips = true,
        };
        _list.Columns.Add("Check", 220);
        _list.Columns.Add("Status", 80);
        _list.Columns.Add("Details", 460);

        _summary = new Label { AutoSize = true, Anchor = AnchorStyles.Left };
        _refresh = new Button { Text = "Refresh", AutoSize = true };
        _refresh.Click += async (_, _) => await RefreshAsync();

        var openSecurity = new LinkLabel { Text = "Open Windows Security", AutoSize = true, Anchor = AnchorStyles.Right };
        openSecurity.LinkClicked += (_, _) => Process.Start(new ProcessStartInfo("windowsdefender:") { UseShellExecute = true });

        var bottom = new TableLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, ColumnCount = 3, Padding = new Padding(0, 8, 0, 0) };
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bottom.Controls.Add(_summary, 0, 0);
        bottom.Controls.Add(openSecurity, 1, 0);
        bottom.Controls.Add(_refresh, 2, 0);

        Controls.Add(_list);
        Controls.Add(bottom);
    }

    protected override async void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Visible && !_loadedOnce)
        {
            _loadedOnce = true;
            await RefreshAsync();
        }
    }

    private async Task RefreshAsync()
    {
        _refresh.Enabled = false;
        _summary.Text = "Checking...";
        UseWaitCursor = true;

        var checks = await Task.Run(SecurityChecks.RunAll);
        if (IsDisposed) return;

        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var check in checks)
        {
            var (label, color) = check.Status switch
            {
                CheckStatus.Ok => ("OK", Color.SeaGreen),
                CheckStatus.Warning => ("Warning", Color.DarkOrange),
                CheckStatus.Bad => ("Problem", Color.Firebrick),
                _ => ("Unknown", SystemColors.GrayText),
            };
            var item = new ListViewItem([check.Name, label, check.Detail]) { UseItemStyleForSubItems = false, ToolTipText = check.Detail };
            item.SubItems[1].ForeColor = color;
            item.SubItems[1].Font = _boldFont ??= new Font(_list.Font, FontStyle.Bold);
            _list.Items.Add(item);
        }
        _list.EndUpdate();

        var problems = checks.Count(c => c.Status is CheckStatus.Warning or CheckStatus.Bad);
        _summary.Text = problems == 0 ? "No problems found." : $"{problems} item(s) need attention.";
        _refresh.Enabled = true;
        UseWaitCursor = false;
    }
}
