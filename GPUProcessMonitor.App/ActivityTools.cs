using System.Diagnostics;
using System.Globalization;
using GPUProcessMonitor.Core;
using GPUProcessMonitor.Infrastructure;
using static GPUProcessMonitor.App.Theme;

namespace GPUProcessMonitor.App;

// Shared by the activity screen and the classic activity window.
internal static class ActivityTools
{
    public static string Describe(OperationEvent e) =>
        $"Event: {e.Id}\r\nUTC: {e.Time.UtcDateTime:O}\r\nProcess: {e.Process}\r\nPID: {e.Pid}\r\nLifetime FILETIME: {e.CreatedFileTime?.ToString() ?? "unverified"}\r\nProvider: {e.Source}\r\nCategory: {e.Category}\r\nOperation: {e.Operation}\r\nAssessment: {e.Severity}\r\nReason: {e.Reason ?? "None"}\r\n\r\n{e.Evidence}\r\n\r\nOriginal event channel: {e.RecordChannel ?? "Not an Event Log event"}\r\nRecord ID: {e.RecordId?.ToString() ?? "—"}\r\n\r\nNo raw credential values, memory contents or packet bodies collected.";

    public static bool HasRecord(OperationEvent e) =>
        e.RecordChannel is "Microsoft-Windows-Sysmon/Operational" or "Security" or "System" or "Microsoft-Windows-CAPI2/Operational";

    public static void OpenChannel(OperationEvent e)
    {
        var args = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "eventvwr.exe")) { UseShellExecute = true };
        args.ArgumentList.Add("/c:" + e.RecordChannel);
        Process.Start(args)?.Dispose();
    }

    public static async Task Export(IWin32Window owner, OperationEvent[] data, bool markdown)
    {
        using var dialog = new SaveFileDialog { Filter = markdown ? "Markdown (*.md)|*.md" : "CSV (*.csv)|*.csv",
            FileName = $"activity-{DateTime.Now:yyyyMMdd-HHmmss}", AddExtension = true };
        if (dialog.ShowDialog(owner) != DialogResult.OK) return;
        await File.WriteAllTextAsync(dialog.FileName, markdown ? BehaviorRules.Markdown(data) : BehaviorRules.Csv(data));
    }

    public static readonly (OperationCategory Value, string Name)[] Categories = [
        (OperationCategory.ProcessThread, "Process and thread operations"), (OperationCategory.Memory, "Memory allocation and protection"),
        (OperationCategory.CrossProcess, "Cross-process memory access"), (OperationCategory.CpuSystem, "CPU and system information"),
        (OperationCategory.Network, "Network and socket operations"), (OperationCategory.File, "File system operations"),
        (OperationCategory.Registry, "Registry operations"), (OperationCategory.Module, "DLL and module loading"),
        (OperationCategory.Privilege, "Security tokens and privileges"), (OperationCategory.Service, "Windows services"),
        (OperationCategory.Crypto, "Cryptographic operations"), (OperationCategory.Device, "Device and driver operations")];
}

internal static class MemoryReport
{
    public static async Task<Control> Read(BehaviorMonitor monitor, Snapshot? sample, ProcessKey key)
    {
        var ram = sample?.Ram?.Processes.FirstOrDefault(p => p.Key == key);
        var net = sample?.Network.FirstOrDefault(p => p.Info.Key == key);
        var result = monitor.Options.Enabled(OperationCategory.Memory)
            ? await Task.Run(() => MemoryRegions.Read(key)) : new MemoryRegionResult("Memory category disabled.", []);
        var report = new TextBox { Dock = DockStyle.Fill, ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Both,
            WordWrap = false, BackColor = Theme.Panel, ForeColor = Ink,
            Text = $"CPU: {ram?.Cpu:0.##}%   Kernel: {ram?.KernelCpu:0.##}%   User: {ram?.UserCpu:0.##}%   Threads: {ram?.Threads}   Handles: {ram?.Handles}\r\n" +
                $"Working set: {ram?.WorkingSet:N0} bytes\r\n" +
                string.Join("\r\n", net?.Peers.Select(p => $"{p.Protocol} {p.Ip}:{p.Port} {p.DnsCandidates}") ?? []) +
                $"\r\n\r\n{result.Status}\r\nMemory map metadata only; not actual read/write targets.\r\n\r\n" +
                string.Join("\r\n", result.Regions.Select(r => r.Describe)) };
        ThemedGrid.DarkScroll(report);
        var layout = Theme.Layout([-1], -1, 48);
        layout.Controls.Add(report);
        var export = Button("Export memory / CPU report");
        export.Click += async (_, _) =>
        {
            var owner = layout.FindForm();
            using var output = new SaveFileDialog { Filter = "Markdown (*.md)|*.md|CSV (*.csv)|*.csv",
                FileName = $"memory-pid-{key.Pid}-{DateTime.Now:yyyyMMdd-HHmmss}", AddExtension = true };
            if (output.ShowDialog(owner) != DialogResult.OK) return;
            try
            {
                static string? Number(double? n) => n?.ToString(CultureInfo.InvariantCulture);
                string text = output.FilterIndex == 2
                    ? "PID,Base,SizeBytes,State,Protection,Type,WritableExecutable,CPUPercent,KernelCpuPercent,UserCpuPercent,Threads,Handles\r\n" +
                        string.Join("\r\n", result.Regions.Select(r => string.Join(",", new string?[] {
                            key.Pid.ToString(), $"0x{r.Base:X16}", r.Size.ToString(), $"0x{r.State:X}", $"0x{r.Protection:X}",
                            $"0x{r.Type:X}", r.WritableExecutable.ToString(), Number(ram?.Cpu), Number(ram?.KernelCpu), Number(ram?.UserCpu),
                            ram?.Threads.ToString(), ram?.Handles.ToString() }.Select(BehaviorRules.CsvCell))))
                    : "# Memory and CPU snapshot\n\n" + string.Join("\n", report.Text.Split("\r\n").Select(line => "    " + line));
                await File.WriteAllTextAsync(output.FileName, text);
            }
            catch (Exception ex) { MessageBox.Show(owner, ex.Message); }
        };
        layout.Controls.Add(export);
        return layout;
    }
}

internal sealed class MonitoringOptions : TableLayoutPanel
{
    private readonly CheckedListBox categories = new() { Dock = DockStyle.Fill, CheckOnClick = true, BackColor = Theme.Panel, ForeColor = Ink,
        BorderStyle = BorderStyle.FixedSingle };
    private readonly CheckBox persist = new() { Text = "Persist metadata locally (4 × 16 MiB rotating files)", Dock = DockStyle.Fill, ForeColor = Ink };
    private readonly CheckBox auto = new() { Text = "Automatic Defender scan for verified high-risk executable", Dock = DockStyle.Fill, ForeColor = Ink };
    private readonly TextBox ips = Box(), resources = Box();

    private static TextBox Box() => new() { Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Vertical, BackColor = Theme.Panel, ForeColor = Ink,
        BorderStyle = BorderStyle.FixedSingle };

    private readonly BehaviorOptions old;

    /// <param name="lists">The classic window edits the restricted lists here. The new window has alert rules instead.</param>
    public MonitoringOptions(BehaviorOptions options, bool lists = true)
    {
        old = options;
        Dock = DockStyle.Fill;
        ColumnCount = 1;
        ColumnStyles.Add(new(SizeType.Percent, 100));
        foreach (float h in lists ? new[] { 30f, -1, 34, 34, 28, 60, 28, 60 } : [30f, 150, 34, 34, -1]) RowStyles.Add(new(h < 0 ? SizeType.Percent : SizeType.Absolute, Math.Abs(h)));
        RowCount = RowStyles.Count;
        foreach (var (value, name) in ActivityTools.Categories) categories.Items.Add(name, options.Enabled(value));
        persist.Checked = options.Persist;
        auto.Checked = options.AutomaticProtection;
        if (!lists)
        {
            categories.MultiColumn = true;
            categories.ColumnWidth = LogicalToDeviceUnits(270);
            categories.BorderStyle = BorderStyle.None;
            persist.Text = "Keep activity history on this PC (up to 64 MiB; no passwords or contents)";
        }
        if (!lists) auto.Text = "Automatic Defender scan of a program after a high alert (at most one every 10 minutes; may quarantine files)";
        ips.Text = options.RestrictedIps;
        resources.Text = options.RestrictedResources;
        ips.AccessibleName = "Restricted destination IPs";
        resources.AccessibleName = "Restricted resource paths";
        foreach (Control c in new Control[] { categories, ips, resources }) ThemedGrid.DarkScroll(c);
        Controls.Add(Theme.Label(lists ? "Categories (capture filter applied at runtime)" : "What to monitor", 11, true));
        Controls.Add(categories);
        Controls.Add(persist);
        Controls.Add(auto);
        if (!lists) return;
        Controls.Add(Theme.Label("Restricted destination IPs (comma or line separated; alerts, not firewall blocks)", 9));
        Controls.Add(ips);
        Controls.Add(Theme.Label("Restricted resource paths (as reported by provider; one per line)", 9));
        Controls.Add(resources);
    }

    public BehaviorOptions Read() => new(categories.CheckedIndices.Cast<int>().Aggregate(OperationCategory.None,
        (all, i) => all | ActivityTools.Categories[i].Value), persist.Checked, auto.Checked, Controls.Contains(ips) ? ips.Text : old.RestrictedIps, Controls.Contains(resources) ? resources.Text : old.RestrictedResources);
}
