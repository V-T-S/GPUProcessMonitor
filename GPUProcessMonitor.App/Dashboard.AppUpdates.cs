using System.Runtime.InteropServices;
using System.Text.Json;
using GPUProcessMonitor.Core;
using GPUProcessMonitor.Infrastructure;
using static GPUProcessMonitor.App.Theme;

namespace GPUProcessMonitor.App;

// Updates of this app from its GitHub page.
public sealed partial class Dashboard
{
    internal enum UpdateStep { Current, Checking, Downloading, Found, Ready, Installing, Offline, Bad, Done }
    private sealed record UpdateMemory(DateTimeOffset Checked = default, string? Skipped = null, DateTime Seen = default);
    [StructLayout(LayoutKind.Sequential)] private struct LastInput { public uint Size, Time; }
    [DllImport("user32")] private static extern bool GetLastInputInfo(ref LastInput info);

    // Tests replace these.
    private UpdateFeed feed = new();
    private string updateKey = UpdateKey.Public;
    private Func<bool> installedCopy = () => Installation.RunsFromTarget;
    private Func<string, bool, Task<AdminResult>> installUpdate = null!;
    private Action afterUpdate = UpdateInstall.LaunchAfter;
    private Func<TimeSpan> idle = () =>
    {
        var info = new LastInput { Size = 8 };
        return GetLastInputInfo(ref info) ? TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - info.Time)) : TimeSpan.Zero;
    };
    private string updateFolder = Path.Combine(MonitorStorage.Root, "Updates");

    private UpdateStep updateStep;
    private string updateNote = "";
    private FoundUpdate? newest;
    private UpdateMemory memory = new();
    private DateTimeOffset nextUpdateTry;
    private Action showUpdate = () => { };
    private readonly RoundButton updateHint = new("Update ready", look: ButtonLook.Primary) { Dock = DockStyle.Top, Height = 34, Visible = false };
    private readonly System.Windows.Forms.Timer updateTimer = new() { Interval = 60000 };

    private string MemoryFile => Path.Combine(updateFolder, "state.json");

    private void StartUpdates()
    {
        installUpdate = SendUpdate;
        try { memory = JsonSerializer.Deserialize<UpdateMemory>(File.ReadAllText(MemoryFile)) ?? new(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        updateTimer.Tick += async (_, _) => await UpdateTick();
        Disposed += (_, _) => updateTimer.Dispose();
        Shown += (_, _) =>
        {
            if (!installedCopy()) return;
            string result = Path.Combine(UpdateInstall.Real.Staged, UpdateInstall.ResultName);
            if (UpdateInstall.LastResult() is { } last && File.GetLastWriteTimeUtc(result) is var time && time != memory.Seen)
            {
                Remember(memory with { Seen = time });
                Say(last.Done ? UpdateStep.Done : UpdateStep.Bad, last.Done ? last.Back ? "You went back to this version. The newer one is not offered again." : "Your previous version is kept in case you want to go back." : last.Problem ?? "");
            }
        };
        updateTimer.Start();
    }

    private void Remember(UpdateMemory next)
    {
        memory = next;
        try
        {
            Directory.CreateDirectory(updateFolder);
            File.WriteAllText(MemoryFile, JsonSerializer.Serialize(memory));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private void Say(UpdateStep step, string note = "")
    {
        updateStep = step;
        updateNote = note;
        if (IsDisposed) return;
        updateHint.Text = step == UpdateStep.Found ? "Update available" : "Update ready";
        updateHint.Visible = step is UpdateStep.Ready or UpdateStep.Found;
        showUpdate();
    }

    private bool UpdateBusy => updateStep is UpdateStep.Checking or UpdateStep.Downloading or UpdateStep.Installing;

    private async Task UpdateTick()
    {
        if (UpdateBusy || updateKey.Length == 0) return;
        if (updateStep == UpdateStep.Ready)
        {
            // Without the helper Windows would ask for approval while nobody is there.
            if (preferences.Updates == UpdateMode.Auto && helperProcess() > 0 && idle() > TimeSpan.FromMinutes(10) && !NewProgramNotice.ScreenBusy && !OwnedForms.Any(f => f.Modal)) await InstallUpdate();
            return;
        }
        var now = DateTimeOffset.UtcNow;
        if (preferences.Updates != UpdateMode.Off && now >= nextUpdateTry && (now - memory.Checked).Duration() >= TimeSpan.FromDays(preferences.UpdateDays))
        {
            await CheckUpdate(false);
            if (IsDisposed || !tray.Visible || updateStep is not (UpdateStep.Ready or UpdateStep.Found)) return;
            openAlerts = false;
            tray.ShowBalloonTip(5000, "GPU Process Monitor", $"Version {newest!.Manifest.Version} is {(updateStep == UpdateStep.Ready ? "ready to install" : "available")}. See Settings.", ToolTipIcon.Info);
        }
    }

    private async Task CheckUpdate(bool asked)
    {
        if (UpdateBusy) return;
        nextUpdateTry = DateTimeOffset.UtcNow.AddHours(1);
        Say(UpdateStep.Checking);
        try
        {
            newest = await feed.Newest(CancellationToken.None);
            Remember(memory with { Checked = DateTimeOffset.UtcNow });
            if (newest == null || newest.Manifest.Number <= UpdateInstall.Current || !asked && newest.Manifest.Version == memory.Skipped)
            {
                Say(UpdateStep.Current, newest == null ? "No version is published on GitHub yet." : "");
                return;
            }
            if (!installedCopy() || preferences.Updates is UpdateMode.Tell or UpdateMode.Off) Say(UpdateStep.Found);
            else await DownloadUpdate();
        }
        catch (Exception e) { UpdateFailed(e); }
    }

    private void UpdateFailed(Exception e)
    {
        if (e is InvalidDataException)
        {
            ClearPackage();
            Say(UpdateStep.Bad, e.Message);
        }
        else Say(UpdateStep.Offline, e.Message);
    }

    // Only the three files this app puts there.
    private void ClearPackage()
    {
        foreach (string name in new[] { UpdateManifest.Package, UpdateManifest.FileName, UpdateManifest.SignatureName })
            try { File.Delete(Path.Combine(updateFolder, name)); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private async Task DownloadUpdate()
    {
        if (newest is not { } found) return;
        try
        {
            Say(UpdateStep.Downloading);
            bool here = false;
            try { here = (await Task.Run(() => UpdateInstall.Check(updateFolder, updateKey, UpdateInstall.Current))).Sha256 == found.Manifest.Sha256; }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { }
            if (!here)
            {
                ClearPackage();
                await feed.Download(found, updateFolder, new Progress<int>(p => { if (updateStep == UpdateStep.Downloading) Say(UpdateStep.Downloading, $"{p}%"); }), CancellationToken.None);
            }
            Say(UpdateStep.Ready);
        }
        catch (Exception e) { UpdateFailed(e); }
    }

    private async Task InstallUpdate(string? folder = null)
    {
        folder ??= updateFolder;
        try
        {
            if (!installedCopy()) throw new InvalidOperationException("Updates need the installed copy. Install the monitor in Program Files first (Settings, App).");
            Say(UpdateStep.Installing);
            var result = await installUpdate(folder, helperProcess() > 0);
            if (!result.Done) { Say(UpdateStep.Bad, result.Problem ?? ""); return; }
            afterUpdate();
            Close();
        }
        catch (Exception e) { Say(UpdateStep.Bad, e.Message); }
    }

    private async Task<AdminResult> SendUpdate(string folder, bool helper)
    {
        if (!helper) return await sendAdmin(new(AdminAction.Update, Folder: folder));
        var (data, signature) = UpdateInstall.Papers(folder);
        return await Task.Run(() => HelperClient.Update(Helper.Pipe, () => helperProcess() ?? 0, data, signature, Path.Combine(folder, UpdateManifest.Package)));
    }

    private async void InstallZip()
    {
        try
        {
            if (!installedCopy()) throw new InvalidOperationException("Updates need the installed copy. Install the monitor in Program Files first (Settings, App).");
            using var picker = new OpenFileDialog { Title = "Choose an update of GPU Process Monitor", Filter = $"Update package|{UpdateManifest.Package}" };
            if (picker.ShowDialog(this) != DialogResult.OK) return;
            string folder = Path.GetDirectoryName(picker.FileName)!;
            var manifest = await Task.Run(() => UpdateInstall.Check(folder, updateKey, UpdateInstall.Current));
            if (ConfirmDialog.Ask(this, $"Install version {manifest.Version}?", "Monitoring stops for a few seconds while the monitor restarts. The new version may behave differently.",
                "The signature and checksum are correct. Your settings, rules and history are kept. You can go back to the present version under Settings.", "Install")) await InstallUpdate(folder);
        }
        catch (Exception e) { ShowError(e); }
    }

    private async void GoBack()
    {
        try
        {
            if (!ConfirmDialog.Ask(this, $"Go back to version {UpdateInstall.PreviousVersion?.ToString(3)}?", "Fixes that came with the present version are lost, including security fixes. Settings that the older version does not know are ignored.",
                NeedsRights + $" Version {UpdateInstall.Current.ToString(3)} is not offered again by itself. Check now still finds it.", "Go back")) return;
            var result = await sendAdmin(new(AdminAction.GoBack));
            if (!result.Done) throw new InvalidOperationException(result.Problem);
            Remember(memory with { Skipped = UpdateInstall.Current.ToString(3) });
            afterUpdate();
            Close();
        }
        catch (Exception e) { ShowError(e); }
    }

    private Control UpdatesCard()
    {
        var card = new Card([-1], 26, 48, 132, 40, -1) { AccessibleName = "App updates" };
        card.Controls.Add(Label("App updates", 11, true));
        var top = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = 2, RowCount = 1 };
        top.ColumnStyles.Add(new(SizeType.Percent, 100));
        top.ColumnStyles.Add(new(SizeType.AutoSize));
        var status = Label("", 10);
        status.AccessibleName = "Update status";
        var actions = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Right, Margin = Padding.Empty };
        RoundButton Add(FlowLayoutPanel flow, string text, Action act, ButtonLook look = ButtonLook.Normal)
        {
            var button = new RoundButton(text, act, look) { AutoSize = true };
            flow.Controls.Add(button);
            return button;
        }
        var install = Add(actions, "Restart and update", async () => await InstallUpdate(), ButtonLook.Primary);
        var download = Add(actions, "Download", async () => await DownloadUpdate(), ButtonLook.Primary);
        var later = Add(actions, "Later", () => Say(UpdateStep.Current, "The update stays available. Use Check now when you want it."));
        var allow = Add(actions, "Allow through firewall…", () => _ = ChangeNetwork(false, Environment.ProcessPath, null, "GPU Process Monitor"));
        var check = Add(actions, "Check now", async () => await CheckUpdate(true));
        top.Controls.Add(status);
        top.Controls.Add(actions);
        card.Controls.Add(top);

        var modes = Theme.Layout([-1, -1], -1, -1);
        foreach (var (mode, name, text) in new[] {
            (UpdateMode.Ask, "Download, then ask", "Downloads and verifies new versions, then asks before restarting."),
            (UpdateMode.Auto, "Fully automatic", "Installs and restarts by itself when you are not using the PC. Needs the background helper."),
            (UpdateMode.Tell, "Only tell me", "Shows a message. Nothing downloads until you choose to."),
            (UpdateMode.Off, "Off", "Never checks by itself. You can still use Check now.") })
        {
            var row = new RadioButton { Text = name + "\n" + text, AccessibleName = name, Checked = preferences.Updates == mode, Dock = DockStyle.Fill, ForeColor = Ink, Font = Face(9.5f), UseMnemonic = false, Tag = mode };
            row.CheckedChanged += (_, _) => { if (row.Checked && Save(preferences with { Updates = mode })) showUpdate(); };
            modes.Controls.Add(row);
        }
        card.Controls.Add(modes);

        var rest = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        var often = Combo("How often to check", "Every day", "Every week");
        often.Width = LogicalToDeviceUnits(120);
        often.Margin = new(0, 1, 8, 0);
        often.SelectedIndexChanged += (_, _) => Save(preferences with { UpdateDays = often.SelectedIndex == 1 ? 7 : 1 });
        rest.Controls.Add(often);
        Add(rest, "Install from a ZIP…", InstallZip);
        var back = Add(rest, "Go back to the previous version", GoBack);
        Add(rest, "All versions on GitHub", () => { try { openLink(UpdateFeed.Page); } catch (Exception e) { ShowError(e); } });
        card.Controls.Add(rest);
        var note = Label("An update installs only if it comes with this app's signature and both the signature and the checksum are correct. Your settings, rules and history are kept, and your blocks stay active while it restarts. " +
            "Checking contacts GitHub, which sees your internet address; nothing about your PC's activity is sent.", 9);
        note.ForeColor = Soft;
        card.Controls.Add(note);

        showUpdate = () =>
        {
            syncing = true;
            foreach (RadioButton row in modes.Controls) row.Checked = (UpdateMode)row.Tag! == preferences.Updates;
            often.SelectedIndex = preferences.UpdateDays == 7 ? 1 : 0;
            syncing = false;
            string have = UpdateInstall.Current.ToString(3), next = newest?.Manifest.Version ?? "";
            bool usable = updateKey.Length > 0, own = installedCopy();
            string last = memory.Checked == default ? "Not checked yet." : $"Last checked {memory.Checked.LocalDateTime:g}.";
            var (title, text) = updateStep switch
            {
                UpdateStep.Checking => ("Checking for updates…", $"You have version {have}."),
                UpdateStep.Downloading => ($"Downloading version {next}… {updateNote}", $"You have version {have}."),
                UpdateStep.Found => ($"Version {next} is available", own ? $"You have {have}. Nothing has been downloaded." : $"You have {have}. This copy is not the installed one, so get the new version from the GitHub page."),
                UpdateStep.Ready => ($"Version {next} is ready to install", $"Downloaded and verified. You have {have}. Monitoring stops for a few seconds while it restarts."),
                UpdateStep.Installing => ("Installing the update…", "The monitor restarts by itself."),
                UpdateStep.Offline => ("GitHub could not be reached", $"Your firewall may be blocking this app. You still have version {have}."),
                UpdateStep.Bad => ("The update was not installed", $"{updateNote} You still have version {have}."),
                UpdateStep.Done => ($"You now have version {have}", updateNote),
                _ => ($"Version {have}", !usable ? "This build has no update key yet, so it cannot check for updates." : updateNote.Length > 0 ? updateNote : preferences.Updates == UpdateMode.Off ? "Automatic checks are off." : last)
            };
            status.Text = title + "\n" + text;
            hints.SetToolTip(status, updateStep == UpdateStep.Offline ? updateNote : text);
            install.Visible = updateStep == UpdateStep.Ready;
            download.Visible = updateStep == UpdateStep.Found && own;
            later.Visible = updateStep is UpdateStep.Ready or UpdateStep.Found;
            allow.Visible = updateStep == UpdateStep.Offline;
            check.Visible = !later.Visible;
            check.Enabled = usable && !UpdateBusy;
            often.Enabled = preferences.Updates != UpdateMode.Off;
            back.Enabled = own && UpdateInstall.Real.CanGoBack && !UpdateBusy;
        };
        return card;
    }
}
