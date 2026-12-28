using System.Diagnostics;
using GPUProcessMonitor.Core;
using GPUProcessMonitor.Infrastructure;
using static GPUProcessMonitor.App.Theme;

namespace GPUProcessMonitor.App;

internal sealed class BehaviorWindow : Form
{
    private readonly BehaviorMonitor monitor;
    private readonly Func<Snapshot?> snapshot;
    private readonly Action<BehaviorOptions> saveOptions;
    private readonly DataGridView grid = new() { Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false,
        AllowUserToDeleteRows = false, AutoGenerateColumns = true, MultiSelect = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill };
    private readonly TextBox filter = new() { Dock = DockStyle.Fill, PlaceholderText = "PID, process, operation or evidence" };
    private readonly CheckBox alerts = new() { Text = "Alerts only", Dock = DockStyle.Fill };
    private readonly CheckBox history = new() { Text = "Saved history", Dock = DockStyle.Fill };
    private readonly Label status = Theme.Label("", 9);
    private readonly System.Windows.Forms.Timer refresh = new() { Interval = 1500 };
    private OperationEvent[] displayed = [], historical = [];
    private ProcessKey? process;
    private bool loading;
    private Guid? selectedId;
    private long lastHistoryRefresh;
    private sealed record Row(string Time, int PID, string Process, string Category, string Operation, string Severity,
        string Source, string Evidence, [property: System.ComponentModel.Browsable(false)] Guid Id);
    public BehaviorWindow(BehaviorMonitor monitor, Func<Snapshot?> snapshot, Action<BehaviorOptions> saveOptions)
    {
        this.monitor = monitor; this.snapshot = snapshot; this.saveOptions = saveOptions;
        Text = "Process activity & evidence";
        MinimumSize = new(900, 580); ClientSize = new(1180, 740);
        StartPosition = FormStartPosition.CenterParent; Font = Face(10);
        BackColor = Background; ForeColor = Ink; Padding = new(12);
        var root = Theme.Layout([-1], 42, 44, -1, 56, 45);
        Controls.Add(root);
        var title = Theme.Label("Process activity & evidence", 16, true);
        root.Controls.Add(title);
        var controls = Theme.Layout([-1,110,120,145,145], -1);
        controls.Controls.Add(filter); controls.Controls.Add(alerts); controls.Controls.Add(history);
        var categories = Button("Monitoring settings");
        categories.Click += (_, _) => Settings();
        controls.Controls.Add(categories);
        var coverage = Button("Coverage / losses");
        coverage.Click += (_, _) => MessageBox.Show(this, monitor.Coverage, "Telemetry coverage");
        controls.Controls.Add(coverage); root.Controls.Add(controls);
        grid.BackgroundColor = Theme.Panel; grid.DefaultCellStyle.BackColor = Theme.Panel; grid.DefaultCellStyle.ForeColor = Ink;
        grid.DefaultCellStyle.SelectionBackColor = Raised; grid.DefaultCellStyle.SelectionForeColor = Ink;
        grid.EnableHeadersVisualStyles = false; grid.ColumnHeadersDefaultCellStyle.BackColor = Raised; grid.ColumnHeadersDefaultCellStyle.ForeColor = Ink;
        grid.RowHeadersVisible = false;
        root.Controls.Add(grid);
        root.Controls.Add(status);
        var buttons = Theme.Layout([155,155,150,155,-1,120], -1);
        var evidence = Button("View evidence"); evidence.Click += (_, _) => OpenEvidence();
        var memory = Button("Memory / CPU"); memory.Click += async (_, _) => await OpenMemory();
        var exportCsv = Button("Export CSV"); exportCsv.Click += async (_, _) => await Export(false);
        var exportMd = Button("Export Markdown"); exportMd.Click += async (_, _) => await Export(true);
        var clear = Button("All processes"); clear.Click += (_, _) => FocusProcess(null);
        buttons.Controls.Add(evidence); buttons.Controls.Add(memory); buttons.Controls.Add(exportCsv);
        buttons.Controls.Add(exportMd); buttons.Controls.Add(clear, 5, 0);
        root.Controls.Add(buttons);
        grid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0) OpenEvidence(); };
        filter.TextChanged += (_, _) => Present();
        alerts.CheckedChanged += (_, _) => Present();
        history.CheckedChanged += async (_, _) => { if (history.Checked) await LoadHistory(); else Present(); };
        refresh.Tick += async (_, _) =>
        {
            if (history.Checked && Environment.TickCount64 - lastHistoryRefresh > 15000) await LoadHistory();
            else Present();
        };
        Shown += (_, _) => { DarkTitle(this); refresh.Start(); Present(); };
        FormClosed += (_, _) => refresh.Dispose();
    }

    public void FocusProcess(ProcessKey? key)
    {
        process = key; filter.Text = ""; Present();
    }
    private OperationEvent? Selected() => grid.CurrentRow?.DataBoundItem is Row r ? displayed.FirstOrDefault(e => e.Id == r.Id) : null;
    private async Task LoadHistory()
    {
        if (loading) return;
        loading = true; lastHistoryRefresh = Environment.TickCount64;
        try { historical = await Task.Run(monitor.ReadHistory); }
        finally { loading = false; if (!IsDisposed) Present(); }
    }
    private void Present()
    {
        if (IsDisposed) return;
        var live = monitor.SnapshotEvents();
        IEnumerable<OperationEvent> items = history.Checked ? live.Concat(historical).DistinctBy(e => e.Id).OrderByDescending(e => e.Time) : live;
        if (process is { } key) items = items.Where(e => key.Verified ? e.Key == key : e.Pid == key.Pid && !e.Key.Verified);
        if (alerts.Checked) items = items.Where(e => e.Alert);
        string term = filter.Text.Trim();
        if (term.Length > 0) items = items.Where(e => (e.Pid.ToString() == term) ||
            (e.Process + " " + e.Operation + " " + e.Evidence + " " + e.Category + " " + e.Source).Contains(term, StringComparison.OrdinalIgnoreCase));
        var next = items.Take(6000).ToArray();
        status.Text = $"{next.Length:N0} displayed (up to 6,000)  •  Session alerts {monitor.AlertCount:N0}  •  Dropped {monitor.Dropped:N0}  •  " +
            (process is { } p ? $"PID {p.Pid}, {(p.Verified ? "verified lifetime" : "unverified identity")}" : "All processes") +
            "\r\nTelemetry is partial. Evidence is metadata, not proof of an API call, unauthorized access or secret disclosure.";
        if (next.Select(e => e.Id).SequenceEqual(displayed.Select(e => e.Id))) return;
        selectedId = Selected()?.Id;
        displayed = next;
        grid.DataSource = displayed.Select(e => new Row(e.Time.LocalDateTime.ToString("HH:mm:ss.fff"), e.Pid,
            e.Process, e.Category.ToString(), e.Operation, e.Severity, e.Source, e.Evidence, e.Id)).ToArray();
        if (selectedId is Guid id)
            foreach (DataGridViewRow row in grid.Rows)
                if (row.DataBoundItem is Row r && r.Id == id) { grid.CurrentCell = row.Cells[0]; break; }
    }
    private void OpenEvidence()
    {
        if (Selected() is not { } e) return;
        using var form = new Form { Text = $"Evidence · {e.Id}", StartPosition = FormStartPosition.CenterParent,
            Size = new(790, 500), BackColor = Background, ForeColor = Ink, Font = Face(10), Padding = new(12) };
        var layout = Theme.Layout([-1], -1, 48);
        form.Controls.Add(layout);
        var details = new TextBox { Dock = DockStyle.Fill, ReadOnly = true, Multiline = true,
            ScrollBars = ScrollBars.Both, BackColor = Theme.Panel, ForeColor = Ink, WordWrap = true,
            Text = $"Event: {e.Id}\r\nUTC: {e.Time.UtcDateTime:O}\r\nProcess: {e.Process}\r\nPID: {e.Pid}\r\nLifetime FILETIME: {e.CreatedFileTime?.ToString() ?? "unverified"}\r\nProvider: {e.Source}\r\nCategory: {e.Category}\r\nOperation: {e.Operation}\r\nAssessment: {e.Severity}\r\nReason: {e.Reason ?? "None"}\r\n\r\n{e.Evidence}\r\n\r\nOriginal event channel: {e.RecordChannel ?? "Not an Event Log event"}\r\nRecord ID: {e.RecordId?.ToString() ?? "—"}\r\n\r\nNo raw credential values, memory contents or packet bodies collected." };
        layout.Controls.Add(details);
        var bottom = Theme.Layout([145,180,-1], -1);
        var copy = Button("Copy evidence"); copy.Click += (_, _) => Clipboard.SetText(details.Text);
        var source = Button("Open event channel");
        source.Enabled = e.RecordChannel is "Microsoft-Windows-Sysmon/Operational" or "Security" or "System" or "Microsoft-Windows-CAPI2/Operational";
        source.Click += (_, _) =>
        {
            try
            {
                var args = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "eventvwr.exe")) { UseShellExecute = true };
                args.ArgumentList.Add("/c:" + e.RecordChannel);
                Process.Start(args)?.Dispose();
            }
            catch (Exception ex) { MessageBox.Show(form, ex.Message); }
        };
        var verify = Button("Verify original record");
        verify.Enabled = source.Enabled;
        verify.Click += async (_, _) =>
        {
            string result = await Task.Run(() => BehaviorMonitor.VerifyOriginal(e));
            if (!form.IsDisposed) details.AppendText("\r\n\r\n" + result);
        };
        bottom.Controls.Add(copy); bottom.Controls.Add(verify); bottom.Controls.Add(source); layout.Controls.Add(bottom);
        form.ShowDialog(this);
    }
    private async Task OpenMemory()
    {
        var key = process ?? Selected()?.Key;
        if (key is not { Verified: true } verified)
        { MessageBox.Show(this, "Select an event with a verified process lifetime, or open Activity & evidence from a process's details."); return; }
        var sample = snapshot();
        var ram = sample?.Ram?.Processes.FirstOrDefault(p => p.Key == verified);
        var net = sample?.Network.FirstOrDefault(p => p.Info.Key == verified);
        var result = monitor.Options.Enabled(OperationCategory.Memory)
            ? await Task.Run(() => MemoryRegions.Read(verified)) : new MemoryRegionResult("Memory category disabled.", []);
        if (IsDisposed) return;
        using var form = new Form { Text = $"Memory and CPU · PID {verified.Pid}", Size = new(900, 650),
            StartPosition = FormStartPosition.CenterParent, BackColor = Background, ForeColor = Ink, Font = Face(10) };
        var report = new TextBox { Dock = DockStyle.Fill, ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Both,
            WordWrap = false, BackColor = Theme.Panel, ForeColor = Ink,
            Text = $"CPU: {ram?.Cpu:0.##}%   Kernel: {ram?.KernelCpu:0.##}%   User: {ram?.UserCpu:0.##}%   Threads: {ram?.Threads}   Handles: {ram?.Handles}\r\n" +
                $"Working set: {ram?.WorkingSet:N0} bytes\r\n" +
                string.Join("\r\n", net?.Peers.Select(p => $"{p.Protocol} {p.Ip}:{p.Port} {p.DnsCandidates}") ?? []) +
                $"\r\n\r\n{result.Status}\r\nMemory map metadata only; not actual read/write targets.\r\n\r\n" +
                string.Join("\r\n", result.Regions.Select(r => r.Describe)) };
        var layout = Theme.Layout([-1], -1, 48);
        layout.Controls.Add(report);
        var export = Button("Export memory / CPU report");
        export.Click += async (_, _) =>
        {
            using var output = new SaveFileDialog { Filter = "Markdown (*.md)|*.md|CSV (*.csv)|*.csv",
                FileName = $"memory-pid-{verified.Pid}-{DateTime.Now:yyyyMMdd-HHmmss}", AddExtension = true };
            if (output.ShowDialog(form) != DialogResult.OK) return;
            try
            {
                string text = output.FilterIndex == 2
                    ? "PID,Base,SizeBytes,State,Protection,Type,WritableExecutable,CPUPercent,KernelCpuPercent,UserCpuPercent,Threads,Handles\r\n" +
                        string.Join("\r\n", result.Regions.Select(r => string.Join(",", new string?[] {
                            verified.Pid.ToString(), $"0x{r.Base:X16}", r.Size.ToString(), $"0x{r.State:X}", $"0x{r.Protection:X}",
                            $"0x{r.Type:X}", r.WritableExecutable.ToString(), ram?.Cpu?.ToString(System.Globalization.CultureInfo.InvariantCulture),
                            ram?.KernelCpu?.ToString(System.Globalization.CultureInfo.InvariantCulture), ram?.UserCpu?.ToString(System.Globalization.CultureInfo.InvariantCulture),
                            ram?.Threads.ToString(), ram?.Handles.ToString() }.Select(BehaviorRules.CsvCell))))
                    : "# Memory and CPU snapshot\n\n" + string.Join("\n", report.Text.Split(new[] { "\r\n" }, StringSplitOptions.None).Select(line => "    " + line));
                await File.WriteAllTextAsync(output.FileName, text);
            }
            catch (Exception ex) { MessageBox.Show(form, ex.Message); }
        };
        layout.Controls.Add(export);
        form.Controls.Add(layout);
        form.ShowDialog(this);
    }
    private async Task Export(bool markdown)
    {
        var data = displayed.ToArray();
        using var dialog = new SaveFileDialog { Filter = markdown ? "Markdown (*.md)|*.md" : "CSV (*.csv)|*.csv",
            FileName = $"activity-{DateTime.Now:yyyyMMdd-HHmmss}", AddExtension = true };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try { await File.WriteAllTextAsync(dialog.FileName, markdown ? BehaviorRules.Markdown(data) : BehaviorRules.Csv(data)); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message); }
    }
    private void Settings()
    {
        using var form = new Form { Text = "Monitoring settings", Size = new(620, 710), StartPosition = FormStartPosition.CenterParent,
            BackColor = Background, ForeColor = Ink, Font = Face(10), Padding = new(12) };
        var opts = monitor.Options;
        var layout = Theme.Layout([-1], 30, -1, 38, 38, 34, 65, 34, 70, 48);
        form.Controls.Add(layout);
        layout.Controls.Add(Theme.Label("Categories (capture filter applied at runtime)", 11, true));
        var categories = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true, BackColor = Theme.Panel, ForeColor = Ink };
        OperationCategory[] values = [OperationCategory.ProcessThread, OperationCategory.Memory, OperationCategory.CrossProcess,
            OperationCategory.CpuSystem, OperationCategory.Network, OperationCategory.File, OperationCategory.Registry,
            OperationCategory.Module, OperationCategory.Privilege, OperationCategory.Service, OperationCategory.Crypto, OperationCategory.Device];
        string[] labels = ["Process and thread operations", "Memory allocation and protection", "Cross-process memory access",
            "CPU and system information", "Network and socket operations", "File system operations", "Registry operations",
            "DLL and module loading", "Security tokens and privileges", "Windows services", "Cryptographic operations", "Device and driver operations"];
        for (int i = 0; i < values.Length; ++i) categories.Items.Add(labels[i], opts.Enabled(values[i]));
        layout.Controls.Add(categories);
        var persist = new CheckBox { Text = "Persist metadata locally (4 × 16 MiB rotating files)", Checked = opts.Persist, Dock = DockStyle.Fill };
        var auto = new CheckBox { Text = "Automatic Defender scan for verified high-risk executable", Checked = opts.AutomaticProtection, Dock = DockStyle.Fill };
        layout.Controls.Add(persist); layout.Controls.Add(auto);
        layout.Controls.Add(Theme.Label("Restricted destination IPs (comma or line separated; alerts, not firewall blocks)", 9));
        var ips = new TextBox { Dock = DockStyle.Fill, Multiline = true, Text = opts.RestrictedIps, BackColor = Theme.Panel, ForeColor = Ink };
        layout.Controls.Add(ips);
        layout.Controls.Add(Theme.Label("Restricted resource paths (as reported by provider; one per line)", 9));
        var resources = new TextBox { Dock = DockStyle.Fill, Multiline = true, Text = opts.RestrictedResources, BackColor = Theme.Panel, ForeColor = Ink };
        layout.Controls.Add(resources);
        var save = Button("Apply"); save.DialogResult = DialogResult.OK; layout.Controls.Add(save); form.AcceptButton = save;
        if (form.ShowDialog(this) != DialogResult.OK) return;
        var selected = OperationCategory.None;
        for (int i = 0; i < values.Length; i++) if (categories.GetItemChecked(i)) selected |= values[i];
        saveOptions(new(selected, persist.Checked, auto.Checked, ips.Text, resources.Text));
        Present();
    }
}
