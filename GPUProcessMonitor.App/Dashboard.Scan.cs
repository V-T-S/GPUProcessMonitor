using System.Diagnostics;
using System.Security.Cryptography;
using GPUProcessMonitor.Core;
using static GPUProcessMonitor.App.Theme;

namespace GPUProcessMonitor.App;

internal sealed record ScanRow(string Program, string Result, string Why, string By, string? About, string? Link, string? File)
{
    private const string Signatures = "https://learn.microsoft.com/en-us/powershell/module/microsoft.powershell.security/get-authenticodesignature";

    internal static ScanRow From(LightScan.Flagged item)
    {
        string[] parts = item.Flag.Split(" - ", 2);
        string why = parts[^1];
        ScanRow Row(string text, string by, string? about = null, string? link = null) => new(item.Name, parts[0], text, by, about, link, item.Path);
        if (why.StartsWith("miner")) return Row("Miner-like executable name", "This app's list of miner names", "About hidden mining (MITRE ATT&CK)", "https://attack.mitre.org/techniques/T1496/");
        if (why.StartsWith("system name")) return Row("Windows program name outside the Windows folders", "This app's check of Windows names", "About false names (MITRE ATT&CK)", "https://attack.mitre.org/techniques/T1036/005/");
        return Row(why switch
        {
            "signature hash mismatch" => "The file was changed after it was signed",
            "unsigned executable in Temp or Downloads" => "Not signed, and in Temp or Downloads",
            "signature status NotSigned" => "Not signed",
            "signature status Unavailable" => "The signature could not be checked",
            _ => "Windows does not trust the signature"
        }, "Windows signature check", "About signature checks (Microsoft)", Signatures);
    }

    internal static ScanRow From(DefenderHistory.Detection item) => new(Path.GetFileName(item.File), "Detected", $"{item.Threat}, {item.Time.LocalDateTime:g}", "Microsoft Defender",
        "Look up this threat (Microsoft)", "https://www.microsoft.com/en-us/wdsi/threats/threat-search", item.File);

    internal static ScanRow From(Finding item, string? file) => item.Reason == "Miner-like executable name"
        ? From(new LightScan.Flagged(item.Name, item.Pid, file, "Suspicious - miner-like executable name"))
        : new(item.Name, "Suspicious", item.Reason, "This app's live checks", null, null, file);
}

// The Scan & update screen. Nothing about a file leaves this PC until the user clicks its link.
public sealed partial class Dashboard
{
    // Tests replace these.
    private Func<Task<LightScan.Result>> scanPrograms = LightScan.Scan;
    private Action<string> openLink = address => Process.Start(new ProcessStartInfo(address) { UseShellExecute = true })?.Dispose();
    private Action refreshScan = () => { };
    private LightScan.Result? lastScan;
    private Task<int>? defenderScan;
    private bool checking;
    private string scanStatus = "Defender idle";

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetPackagesByPackageFamily(string family, ref uint count, IntPtr names, ref uint length, IntPtr buffer);

    private static bool StoreInstalled()
    {
        uint count = 0, length = 0;
        return GetPackagesByPackageFamily("Microsoft.WindowsStore_8wekyb3d8bbwe", ref count, IntPtr.Zero, ref length, IntPtr.Zero) == 122 && count > 0;
    }

    private Control ScanScreen()
    {
        var page = Theme.Layout([-1], 44, -1, 88);
        page.Controls.Add(Label("Scan & update", 17, true));
        var card = new Card([-1], 26, 38, 24, 26, -1, 76);
        page.Controls.Add(card);
        FlowLayoutPanel Flow() => new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
        void Try(Action act) { try { act(); } catch (Exception e) { ShowError(e); } }
        RoundButton Add(FlowLayoutPanel flow, string text, Action act, ButtonLook look = ButtonLook.Normal)
        {
            var button = new RoundButton(text, () => Try(act), look) { AutoSize = true };
            flow.Controls.Add(button);
            return button;
        }
        card.Controls.Add(Label("Scan", 11, true));
        var tools = Flow();
        card.Controls.Add(tools);
        var state = Label("", 9.5f);
        state.ForeColor = Soft;
        card.Controls.Add(state);
        card.Controls.Add(Label("Results", 11, true));

        var grid = new ThemedGrid { Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false, RowHeadersVisible = false,
            MultiSelect = false, SelectionMode = DataGridViewSelectionMode.CellSelect, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, BorderStyle = BorderStyle.None,
            BackgroundColor = Theme.Panel, GridColor = Raised, EnableHeadersVisualStyles = false, CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
            ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None, ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing, ColumnHeadersHeight = 30,
            AccessibleName = "Scan results", Margin = Padding.Empty };
        grid.ColumnHeadersDefaultCellStyle = new() { BackColor = Theme.Panel, ForeColor = Soft, SelectionBackColor = Theme.Panel, Font = Face(9) };
        grid.DefaultCellStyle = new() { BackColor = Theme.Panel, ForeColor = Ink, SelectionBackColor = Selected, SelectionForeColor = Ink, Font = Face(9.5f) };
        grid.RowTemplate.Height = LogicalToDeviceUnits(30);
        foreach (var (text, share) in new[] { ("Program", 15f), ("Result", 10f), ("Why", 23f), ("Identified by", 19f), ("More about it", 18f), ("Second opinion", 18f) })
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = text, FillWeight = share, MinimumWidth = 70, SortMode = DataGridViewColumnSortMode.NotSortable });
        card.Controls.Add(grid);
        const int About = 4;
        bool IsLink(int row, int column) => row >= 0 && column >= About && grid[column, row].Value is string { Length: > 0 };
        var under = new Font(Face(9.5f), FontStyle.Underline);
        grid.Disposed += (_, _) => under.Dispose();
        // Colors are chosen while drawing, so they follow the theme.
        grid.CellFormatting += (_, e) =>
        {
            if (IsLink(e.RowIndex, e.ColumnIndex)) (e.CellStyle!.ForeColor, e.CellStyle.SelectionForeColor, e.CellStyle.Font) = (Blue, Blue, under);
            else if (e.ColumnIndex == 1 && e.Value is "Suspicious" or "Detected") e.CellStyle!.ForeColor = e.CellStyle.SelectionForeColor = Orange;
        };
        grid.CellMouseMove += (_, e) => grid.Cursor = IsLink(e.RowIndex, e.ColumnIndex) ? Cursors.Hand : Cursors.Default;
        async void Open(int row, int column)
        {
            if (!IsLink(row, column) || grid.Rows[row].Tag is not ScanRow item) return;
            try
            {
                if (column == About) { openLink(item.Link!); return; }
                if (!File.Exists(item.File)) throw new FileNotFoundException("The file is no longer there, so its fingerprint cannot be calculated.");
                string hash = await Task.Run(() =>
                {
                    using var file = new FileStream(item.File, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    return Convert.ToHexString(SHA256.HashData(file)).ToLowerInvariant();
                });
                openLink("https://www.virustotal.com/gui/file/" + hash);
            }
            catch (Exception e) { ShowError(e); }
        }
        grid.CellClick += (_, e) => Open(e.RowIndex, e.ColumnIndex);
        grid.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter || grid.CurrentCell is not { } cell) return;
            e.Handled = true;
            Open(cell.RowIndex, cell.ColumnIndex);
        };

        var foot = Theme.Layout([-1, 190], -1);
        var about = Label("Flags are leads, not confirmed infections. No flags does not prove the PC is clean.\nVirusTotal opens in your browser and looks up the file's fingerprint (SHA-256). The file stays on your PC, and nothing is sent until you click. " +
            "If there is no report, you can upload the file yourself. Uploaded files are shared with security companies, so do not upload anything private.", 9);
        about.ForeColor = Soft;
        foot.Controls.Add(about);
        foot.Controls.Add(new RoundButton("Open VirusTotal upload", () => Try(() => openLink("https://www.virustotal.com/gui/home/upload"))) { Dock = DockStyle.Top, Height = LogicalToDeviceUnits(30), Margin = new(8, 8, 0, 0) });
        card.Controls.Add(foot);

        var light = Add(tools, "Light scan", StartLight, ButtonLook.Primary);
        var quick = Add(tools, "Defender quick scan", () => RunDefender(1));
        var full = Add(tools, "Defender full scan", () => RunDefender(2));
        Add(tools, "Protection history", () => openLink("windowsdefender://history"));

        var updates = new Card([-1], 26, -1);
        updates.Controls.Add(Label("Updates", 11, true));
        var more = Flow();
        updates.Controls.Add(more);
        var definitions = Add(more, "Update antivirus", () => RunDefender(0));
        Add(more, "Windows patches", () => openLink("ms-settings:windowsupdate"));
        bool store = StoreInstalled();
        Add(more, store ? "Store app upgrades" : "Get Microsoft Store", () => openLink(store ? "ms-windows-store://downloadsandupdates" : "https://apps.microsoft.com/detail/9wzdncrfjbmp"));
        page.Controls.Add(updates);

        string shown = "";
        void Fill()
        {
            light.Enabled = !checking;
            definitions.Enabled = quick.Enabled = full.Enabled = defenderScan == null;
            // Protected processes would bury the results, so they are only counted.
            static bool Unseen(LightScan.Flagged f) => f.Flag.Contains("path unavailable");
            int unseen = lastScan?.Flags.Count(Unseen) ?? 0;
            string note = checking ? "Checking running programs and their signatures…" : lastScan is { } done ? $"Checked {done.Started:t}: {done.Programs} programs, {done.Flags.Length - unseen} flagged." + (unseen == 0 ? "" : $" Windows does not show the files of {unseen} more" + (Environment.IsPrivilegedProcess ? "." : "; restart as administrator to check most of them.")) :
                scanProblem ?? "Light scan checks running programs and their signatures.";
            state.Text = note + (scanStatus.StartsWith("Defender idle") ? "" : "  " + scanStatus);
            var files = snapshot?.Adapters.SelectMany(a => a.Processes).Where(p => p.Info.Path != null).GroupBy(p => p.Info.Key.Pid).ToDictionary(g => g.Key, g => g.First().Info.Path) ?? [];
            ScanRow[] rows = [.. defender.Detections.Select(ScanRow.From), .. findings.GroupBy(f => f.Pid).Select(g => ScanRow.From(g.First(), files.GetValueOrDefault(g.Key))), .. lastScan?.Flags.Where(f => !Unseen(f)).Select(ScanRow.From) ?? []];
            // The live checks and the scan can name the same program.
            rows = [.. rows.DistinctBy(r => (r.Program, r.Result, r.Why)).OrderBy(r => r.Result switch { "Detected" => 0, "Suspicious" => 1, _ => 2 })];
            string now = string.Join("\n", rows.Select(r => r.ToString()));
            if (now == shown) return;
            shown = now;
            var at = grid.CurrentCellAddress;
            int first = grid.FirstDisplayedScrollingRowIndex;
            grid.Rows.Clear();
            foreach (var r in rows)
            {
                int i = grid.Rows.Add(r.Program, r.Result, r.Why, r.By, r.About ?? "", r.File == null ? "" : "Check on VirusTotal");
                grid.Rows[i].Tag = r;
                grid[0, i].ToolTipText = r.File ?? "";
                grid[2, i].ToolTipText = r.Why;
            }
            if (at.Y >= 0 && at.Y < rows.Length) grid.CurrentCell = grid[at.X, at.Y];
            if (first >= 0 && first < rows.Length) grid.FirstDisplayedScrollingRowIndex = first;
        }
        refreshScan = Fill;
        page.VisibleChanged += (_, _) => { if (page.Visible) Fill(); };
        return page;
    }

    private string? scanProblem;

    private async void StartLight()
    {
        if (checking) return;
        checking = true;
        refreshScan();
        try { lastScan = await scanPrograms(); scanProblem = null; }
        catch (Exception e) { lastScan = null; scanProblem = "The scan is incomplete. " + e.Message; }
        checking = false;
        if (!IsDisposed) refreshScan();
    }

    private async void RunDefender(int mode)
    {
        if (defenderScan != null) return;
        try
        {
            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Windows Defender", "MpCmdRun.exe");
            using var process = Process.Start(new ProcessStartInfo(path, mode == 0 ? "-SignatureUpdate" : $"-Scan -ScanType {mode}") { UseShellExecute = false, CreateNoWindow = true })
                ?? throw new InvalidOperationException("Defender did not start.");
            async Task<int> Finish() { await process.WaitForExitAsync(); return process.ExitCode; }
            defenderScan = Finish();
            scanStatus = mode == 0 ? "Updating Defender definitions…" : "Microsoft Defender is scanning…";
            refreshScan();
            int code = await defenderScan;
            scanStatus = code != 0 ? $"Defender returned 0x{code:X8}. Check Protection history." : mode == 0 ? "The Defender update check is complete." : "The Defender scan is complete. Check Protection history for actions.";
            defender.Refresh();
        }
        catch (Exception e) { scanStatus = e.Message; }
        defenderScan = null;
        if (!IsDisposed) refreshScan();
    }
}
