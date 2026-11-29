using Sweep.Core;
using Sweep.Core.Cleaning;

namespace Sweep.Gui;

internal sealed class CleanPanel : UserControl
{
    private readonly CancellationToken _ct;
    private readonly ListView _list;
    private readonly Button _analyze;
    private readonly Button _clean;
    private readonly Label _summary;
    private readonly Label _description;
    private readonly Dictionary<CleanupTarget, AnalysisResult> _analysis = new();

    public CleanPanel(CancellationToken ct)
    {
        _ct = ct;
        _description = new Label { Dock = DockStyle.Fill, AutoEllipsis = true, ForeColor = SystemColors.GrayText };

        _list = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            CheckBoxes = true,
            FullRowSelect = true,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
        };
        _list.Columns.Add("Item", 280);
        _list.Columns.Add("Size", 90, HorizontalAlignment.Right);
        _list.Columns.Add("Files", 70, HorizontalAlignment.Right);
        _list.Columns.Add("Status", 300);

        foreach (var target in CleanupTargets.All)
        {
            var unavailable = target.RequiresAdmin && !Elevation.IsElevated;
            var item = new ListViewItem([target.Name + (target.RequiresAdmin ? "  (admin)" : ""), "", "", unavailable ? "Requires administrator" : ""])
            {
                Tag = target,
                Checked = target.DefaultSelected && !unavailable,
                ForeColor = unavailable ? SystemColors.GrayText : SystemColors.WindowText,
                ToolTipText = target.Description,
            };
            _list.Items.Add(item);
        }
        _list.ShowItemToolTips = true;
        _list.ItemCheck += (_, e) =>
        {
            var target = (CleanupTarget)_list.Items[e.Index].Tag!;
            if (target.RequiresAdmin && !Elevation.IsElevated) e.NewValue = CheckState.Unchecked;
        };
        _list.SelectedIndexChanged += (_, _) =>
            _description.Text = _list.SelectedItems.Count > 0 ? ((CleanupTarget)_list.SelectedItems[0].Tag!).Description : "";

        _summary = new Label { AutoSize = true, Anchor = AnchorStyles.Left, Text = "Click Analyze to see how much space can be freed." };
        _analyze = new Button { Text = "Analyze", AutoSize = true };
        _clean = new Button { Text = "Clean selected", AutoSize = true, Enabled = false };
        _analyze.Click += async (_, _) => await AnalyzeAsync();
        _clean.Click += async (_, _) => await CleanAsync();

        var bottom = new TableLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, ColumnCount = 3, Padding = new Padding(0, 8, 0, 0) };
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bottom.Controls.Add(_summary, 0, 0);
        bottom.Controls.Add(_analyze, 1, 0);
        bottom.Controls.Add(_clean, 2, 0);

        var descriptionHost = new Panel { Dock = DockStyle.Bottom, Height = 24, Padding = new Padding(2, 6, 0, 0) };
        descriptionHost.Controls.Add(_description);

        Controls.Add(_list);
        Controls.Add(descriptionHost);
        Controls.Add(bottom);
    }

    private IEnumerable<ListViewItem> CheckedItems => _list.CheckedItems.Cast<ListViewItem>().ToList();

    /// <summary>Targets currently ticked on this tab. Used by the Run tab's "Clean" job. Call on the UI thread.</summary>
    public IReadOnlyList<CleanupTarget> SelectedTargets =>
        CheckedItems.Select(item => (CleanupTarget)item.Tag!).ToList();

    private async Task AnalyzeAsync()
    {
        SetBusy(true, "Analyzing...");
        _analysis.Clear();
        try
        {
            foreach (ListViewItem item in _list.Items)
            {
                if (!item.Checked) { SetRow(item, "", "", ""); continue; }
                var target = (CleanupTarget)item.Tag!;
                SetRow(item, "", "", "Analyzing...");

                var result = await Task.Run(() => target.Analyze(_ct), _ct);
                _analysis[target] = result;
                if (result.Skipped) SetRow(item, "—", "—", result.SkipReason!);
                else SetRow(item, Format.Bytes(result.Bytes), result.ItemCount.ToString("N0"), "Ready");
            }

            var total = _analysis.Values.Where(a => !a.Skipped).Sum(a => a.Bytes);
            SetBusy(false, $"Can free about {Format.Bytes(total)}.");
            _clean.Enabled = _analysis.Values.Any(a => !a.Skipped && a.ItemCount > 0);
        }
        catch (OperationCanceledException)
        {
            // window closing
        }
    }

    private async Task CleanAsync()
    {
        var toClean = CheckedItems
            .Select(item => (Item: item, Analysis: _analysis.GetValueOrDefault((CleanupTarget)item.Tag!)))
            .Where(x => x.Analysis is { Skipped: false, ItemCount: > 0 })
            .ToList();
        if (toClean.Count == 0) return;

        var bytes = toClean.Sum(x => x.Analysis!.Bytes);
        var count = toClean.Sum(x => x.Analysis!.ItemCount);
        var confirm = MessageBox.Show(this,
            $"Permanently delete {count:N0} items ({Format.Bytes(bytes)})?\n\nThis can't be undone.",
            "Sweep", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
        if (confirm != DialogResult.OK) return;

        SetBusy(true, "Cleaning...");
        long freed = 0;
        try
        {
            foreach (var (item, analysis) in toClean)
            {
                SetRow(item, item.SubItems[1].Text, item.SubItems[2].Text, "Cleaning...");
                var result = await Task.Run(() => analysis!.Target.Clean(analysis, _ct), _ct);
                freed += result.BytesFreed;

                var status = result.SkipReason
                    ?? (result.Failed > 0 ? $"Done — {result.Failed:N0} in use, skipped" : "Done");
                SetRow(item, Format.Bytes(result.BytesFreed), result.Deleted.ToString("N0"), status);
            }
            _analysis.Clear();
            SetBusy(false, $"Freed {Format.Bytes(freed)}.");
            _clean.Enabled = false;
        }
        catch (OperationCanceledException)
        {
            // window closing
        }
    }

    private void SetBusy(bool busy, string message)
    {
        _summary.Text = message;
        _analyze.Enabled = !busy;
        _list.Enabled = !busy;
        if (busy) _clean.Enabled = false;
        UseWaitCursor = busy;
    }

    private static void SetRow(ListViewItem item, string size, string files, string status)
    {
        item.SubItems[1].Text = size;
        item.SubItems[2].Text = files;
        item.SubItems[3].Text = status;
    }
}
