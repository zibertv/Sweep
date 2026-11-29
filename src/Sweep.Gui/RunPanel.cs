using Sweep.Core;
using Sweep.Core.Cleaning;
using Sweep.Core.Jobs;

namespace Sweep.Gui;

/// <summary>
/// Tick the jobs you want (clean, security check, scans, repairs) and run them in order.
/// Jobs that need admin are greyed out and can't be ticked unless Sweep is elevated.
/// </summary>
internal sealed class RunPanel : UserControl
{
    private static readonly HashSet<string> DefaultChecked = ["clean", "check", "defender-update"];

    private readonly CancellationToken _lifetime;
    private readonly Func<IReadOnlyList<CleanupTarget>> _cleanSelection;
    private readonly ListView _jobs;
    private readonly Label _description;
    private readonly TextBox _output;
    private readonly Label _progress;
    private readonly Button _run;
    private readonly Button _cancel;
    private CancellationTokenSource? _runCts;

    public RunPanel(Func<IReadOnlyList<CleanupTarget>> cleanSelection, CancellationToken lifetime)
    {
        _cleanSelection = cleanSelection;
        _lifetime = lifetime;

        _description = new Label { Dock = DockStyle.Bottom, Height = 76, Padding = new Padding(0, 8, 0, 0) };

        _jobs = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            CheckBoxes = true,
            FullRowSelect = true,
            HeaderStyle = ColumnHeaderStyle.None,
            MultiSelect = false,
            ShowItemToolTips = true,
        };
        _jobs.Columns.Add("Job", 230);
        _jobs.Columns.Add("Result", 80);
        // Job column takes whatever width the Result column doesn't need.
        _jobs.ClientSizeChanged += (_, _) =>
            _jobs.Columns[0].Width = Math.Max(120, _jobs.ClientSize.Width - _jobs.Columns[1].Width);

        foreach (var job in Jobs.All(_cleanSelection))
        {
            _jobs.Items.Add(new ListViewItem([job.Name + (job.RequiresAdmin ? "  (admin)" : ""), ""])
            {
                Tag = job,
                Checked = job.CanRun && DefaultChecked.Contains(job.Id),
                ForeColor = job.CanRun ? SystemColors.WindowText : SystemColors.GrayText,
                ToolTipText = job.Description,
                UseItemStyleForSubItems = false,
            });
        }
        _jobs.ItemCheck += (_, e) =>
        {
            var job = (Job)_jobs.Items[e.Index].Tag!;
            if (!job.CanRun || _runCts is not null) e.NewValue = e.CurrentValue;
        };
        _jobs.ItemChecked += (_, _) => UpdateRunButton();
        _jobs.SelectedIndexChanged += (_, _) => ShowDescription();

        _run = new Button { Text = "Run selected", AutoSize = true };
        _cancel = new Button { Text = "Cancel", AutoSize = true, Enabled = false };
        _run.Click += async (_, _) => await RunSelectedAsync();
        _cancel.Click += (_, _) => _runCts?.Cancel();

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
        buttons.Controls.Add(_cancel);
        buttons.Controls.Add(_run);

        var left = new Panel { Dock = DockStyle.Left, Width = 360, Padding = new Padding(0, 0, 10, 0) };
        left.Controls.Add(_jobs);
        left.Controls.Add(_description);
        left.Controls.Add(buttons);

        _output = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            WordWrap = true,
            Font = new Font("Consolas", 9.5f),
            BackColor = SystemColors.Window,
            Text = "Tick what you want to run, then click \"Run selected\". Jobs run one after another, top to bottom." + Environment.NewLine,
        };
        _progress = new Label { Dock = DockStyle.Bottom, Height = 22, Padding = new Padding(0, 5, 0, 0), AutoEllipsis = true };

        var right = new Panel { Dock = DockStyle.Fill };
        right.Controls.Add(_output);
        right.Controls.Add(_progress);

        Controls.Add(right);
        Controls.Add(left);

        ShowDescription();
        UpdateRunButton();
    }

    private List<(ListViewItem Item, Job Job)> CheckedJobs =>
        _jobs.CheckedItems.Cast<ListViewItem>().Select(i => (i, (Job)i.Tag!)).ToList();

    private void ShowDescription()
    {
        if (_jobs.SelectedItems.Count == 0)
        {
            _description.Text = Elevation.IsElevated ? "" : "Greyed-out items need administrator — use \"Restart as administrator\" above.";
            return;
        }
        var job = (Job)_jobs.SelectedItems[0].Tag!;
        _description.Text = job.Description + (job.CanRun ? "" : "\n\nRequires administrator.");
    }

    private void UpdateRunButton() => _run.Enabled = _runCts is null && _jobs.CheckedItems.Count > 0;

    private async Task RunSelectedAsync()
    {
        var selected = CheckedJobs;
        if (selected.Count == 0) return;
        if (!ConfirmDestructive(selected.Select(s => s.Job))) return;

        _runCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime);
        _run.Enabled = false;
        _cancel.Enabled = true;
        _output.Clear();
        foreach (var (item, _) in selected) SetResult(item, "Queued", SystemColors.GrayText);

        var ctx = new JobContext(
            Log: text => PostToUi(() => Append(text)),
            Progress: text => PostToUi(() => _progress.Text = text),
            Ct: _runCts.Token);

        int succeeded = 0, failed = 0;
        try
        {
            foreach (var (item, job) in selected)
            {
                _runCts.Token.ThrowIfCancellationRequested();
                SetResult(item, "Running", SystemColors.Highlight);
                Append($"=== {job.Name} ===");

                bool ok;
                try
                {
                    ok = await job.Run(ctx);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    Append($"  Error: {e.Message}");
                    ok = false;
                }

                if (IsDisposed) return;
                _progress.Text = "";
                if (ok) { succeeded++; SetResult(item, "Done", Color.SeaGreen); }
                else { failed++; SetResult(item, "Failed", Color.Firebrick); }
                Append("");
            }
            Append($"Finished: {succeeded} succeeded" + (failed > 0 ? $", {failed} failed." : "."));
        }
        catch (OperationCanceledException)
        {
            if (IsDisposed) return;
            foreach (var (item, _) in selected)
                if (item.SubItems[1].Text is "Queued" or "Running") SetResult(item, "Cancelled", SystemColors.GrayText);
            Append("Cancelled.");
        }
        finally
        {
            _runCts.Dispose();
            _runCts = null;
            if (!IsDisposed)
            {
                _cancel.Enabled = false;
                _progress.Text = "";
                UpdateRunButton();
            }
        }
    }

    private bool ConfirmDestructive(IEnumerable<Job> jobs)
    {
        if (!jobs.Any(j => j.Destructive)) return true;

        var targets = _cleanSelection().Where(t => !t.RequiresAdmin || Elevation.IsElevated).Select(t => "  • " + t.Name).ToList();
        var list = targets.Count > 0 ? string.Join("\n", targets) : "  (nothing selected on the Clean tab)";
        return MessageBox.Show(this,
            $"\"Clean junk files\" will permanently delete files from:\n\n{list}\n\nChange the selection on the Clean tab. Continue?",
            "Sweep", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.OK;
    }

    private static void SetResult(ListViewItem item, string text, Color color)
    {
        item.SubItems[1].Text = text;
        item.SubItems[1].ForeColor = color;
    }

    /// <summary>Marshal to the UI thread; drop output that arrives after the window is gone.</summary>
    private void PostToUi(Action action)
    {
        if (IsDisposed || !IsHandleCreated) return;
        if (!InvokeRequired) { action(); return; }
        try
        {
            BeginInvoke(action);
        }
        catch (Exception e) when (e is InvalidOperationException or ObjectDisposedException)
        {
            // window closing
        }
    }

    private void Append(string text)
    {
        if (IsDisposed) return;
        _output.AppendText(text + Environment.NewLine);
    }
}
