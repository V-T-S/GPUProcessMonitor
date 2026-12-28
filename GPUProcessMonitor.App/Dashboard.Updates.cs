using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using static GPUProcessMonitor.App.Theme;

namespace GPUProcessMonitor.App;

public sealed partial class Dashboard
{
    private void InstallPackage(Form owner)
    {
        using var picker=new OpenFileDialog {Title="Select a trusted GPU Monitor upgrade or patch",Filter="Full portable build (*.zip)|*.zip"};
        if(picker.ShowDialog(owner)!=DialogResult.OK) return;
        using var prompt=Dialog("Upgrade or patch GPU Monitor",620,310);
        var grid=Theme.Layout([-1],40,74,42,54,48);
        prompt.Controls.Add(grid);
        grid.Controls.Add(Label(Path.GetFileName(picker.FileName),11,true));
        grid.Controls.Add(Label("Use a complete portable build from a trusted source. Paste the SHA-256 from your trusted build record. A checksum supplied by an unknown publisher cannot establish trust.",10));
        var hash=new TextBox {Dock=DockStyle.Fill,BackColor=Raised,ForeColor=Ink};
        grid.Controls.Add(hash);
        var status=Label("Installs a separate copy in your data folder. Your current copy remains available for rollback.",10);
        grid.Controls.Add(status);
        var install=Button("Verify and install side by side");
        grid.Controls.Add(install);
        bool busy=false;
        prompt.FormClosing+=(_,e)=>e.Cancel=busy;
        install.Click+=async (_,_)=>{
            var expected=hash.Text.Trim();
            busy=true;
            install.Enabled=hash.Enabled=false;
            status.Text="Checking package and installing…";
            try {
                var target=await Task.Run(()=>InstallVerifiedPackage(picker.FileName,expected));
                busy=false;
                prompt.Close();
                MessageBox.Show(owner,"Installed at "+target+Environment.NewLine+"Close the current monitor and start GPUProcessMonitor.App.exe in the new folder. Update any shortcuts you use.","Installation complete");
                Process.Start(new ProcessStartInfo(target){UseShellExecute=true})?.Dispose();
            } catch(Exception ex) {
                busy=false;
                if(!prompt.IsDisposed) {
                    install.Enabled=hash.Enabled=true;
                    status.Text=ex.Message;
                } else ShowError(ex);
            }
        };
        prompt.ShowDialog(owner);
    }

    internal static string InstallVerifiedPackage(string file,string expected,string? testRoot=null)
    {
        if(expected.Length!=64 || !expected.All(Uri.IsHexDigit))
            throw new InvalidDataException("Enter a 64-character SHA-256 checksum.");
        using var input=File.OpenRead(file);
        if(!Convert.ToHexString(SHA256.HashData(input)).Equals(expected,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Checksum mismatch. Nothing installed.");
        input.Position=0;
        using var zip=new ZipArchive(input,ZipArchiveMode.Read);
        var names=zip.Entries.Select(e=>e.FullName.StartsWith("./")?e.FullName[2..]:e.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        string[] required=["GPUProcessMonitor.App.exe","GPUProcessMonitor.App.dll","GPUProcessMonitor.App.deps.json",
            "GPUProcessMonitor.App.runtimeconfig.json","GPUProcessMonitor.Core.dll","GPUProcessMonitor.Infrastructure.dll","coreclr.dll"];
        if(!required.All(names.Contains) || zip.Entries.Count>5000 || zip.Entries.Sum(e=>e.Length)>1024L*1024*1024 ||
            zip.Entries.Any(e=>e.FullName.Contains(':') || e.FullName.Replace('\\','/').Split('/').Contains("..")))
            throw new InvalidDataException("Expected a complete GPU Monitor portable ZIP with safe paths.");
        var root=testRoot??Path.Combine(GPUProcessMonitor.Core.MonitorStorage.Root,"Versions");
        Directory.CreateDirectory(root);
        var target=Path.Combine(root,expected[..16].ToUpperInvariant());
        var staging=Path.Combine(root,Guid.NewGuid().ToString("N"));
        try {
            zip.ExtractToDirectory(staging);
            if(GPUProcessMonitor.Core.MonitorStorage.Pocket)
                File.WriteAllText(Path.Combine(staging,"pocket.mode"),"Portable");
            Directory.Move(staging,target);
            return target;
        } finally {
            if(Directory.Exists(staging)) Directory.Delete(staging,true);
        }
    }
}



