using System.Diagnostics;
using static GPUProcessMonitor.App.Theme;

namespace GPUProcessMonitor.App;

public sealed partial class Dashboard
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode,ExactSpelling=true)]
    private static extern int GetPackagesByPackageFamily(string family,ref uint count,IntPtr names,ref uint length,IntPtr buffer);

    private static bool StoreInstalled()
    {
        uint count=0,length=0;
        int result=GetPackagesByPackageFamily("Microsoft.WindowsStore_8wekyb3d8bbwe",ref count,IntPtr.Zero,ref length,IntPtr.Zero);
        return result==122 && count>0;
    }

    private Task<int>? defenderScan;
    private string report="Choose Light scan to review running programs and their signatures.";
    private bool checking;
    private string scanStatus="Defender idle. Light scan results appear above.";

    private void ShowSecurity()
    {
        using var dialog=new Form { Text="AV-Scan - Malware and miner review", BackColor=Background, ForeColor=Ink,
            StartPosition=FormStartPosition.CenterParent, ClientSize=new(920,620), MinimumSize=new(810,490),
            Font=Face(10), Padding=new(14) };
        var layout=Theme.Layout([-1],42,55,-1,36,48,48,45,50);
        dialog.Controls.Add(layout);
        layout.Controls.Add(Label("AV-Scan - Malware and miner review",16,true));
        var summary=Label("",10);
        layout.Controls.Add(summary);
        var list=new TextBox { Dock=DockStyle.Fill,BackColor=Theme.Panel,ForeColor=Ink,
            ReadOnly=true,Multiline=true,ScrollBars=ScrollBars.Vertical,BorderStyle=BorderStyle.None };
        ThemedGrid.DarkScroll(list);
        layout.Controls.Add(list);
        var state=Label("",10);
        state.ForeColor=Mint;
        layout.Controls.Add(state);
        var tools=Theme.Layout([-1,-1,-1,-1],-1);
        layout.Controls.Add(tools);
        var quick=Button("Defender quick scan");
        var full=Button("Defender full scan");
        var history=Button("Protection history");
        var light=Button("Light scan");
        tools.Controls.Add(light);
        tools.Controls.Add(quick);
        tools.Controls.Add(full);
        tools.Controls.Add(history);
        var updates=Theme.Layout([-1,-1,-1],-1);
        layout.Controls.Add(updates);
        var definitions=Button("Update antivirus");
        var windows=Button("Windows patches");
        var store=Button("Store app upgrades");
        updates.Controls.Add(definitions);
        updates.Controls.Add(windows);
        updates.Controls.Add(store);
        void Open(string uri)
        {
            try { Process.Start(new ProcessStartInfo(uri){UseShellExecute=true}); }
            catch(Exception ex) { MessageBox.Show(dialog,ex.Message); }
        }
        windows.Click+=(_,_)=>Open("ms-settings:windowsupdate");
        using var storeProtocol=Microsoft.Win32.Registry.ClassesRoot.OpenSubKey("ms-windows-store");
        bool hasStore=storeProtocol!=null && StoreInstalled();
        if(!hasStore) store.Text="Get Microsoft Store";
        store.Click+=(_,_)=>Open(hasStore?"ms-windows-store://downloadsandupdates":"https://apps.microsoft.com/detail/9wzdncrfjbmp");
        definitions.Click+=(_,_)=>Scan(0);
        light.Click+=async (_,_)=>{
            if(checking) return;
            checking=true;
            report="Checking process paths and signatures…";
            UpdateView();
            try { report=await LightScan.Run(); }
            catch(Exception ex) { report="Scan incomplete. "+ex.Message; }
            finally { checking=false; if(!dialog.IsDisposed) UpdateView(); }
        };
        var behaviorButton = Button("Activity & evidence…");
        behaviorButton.Click += (_, _) => { dialog.Close(); OpenBehavior(); };
        layout.Controls.Add(behaviorButton);
        layout.Controls.Add(Label("Indicators can have legitimate causes. No findings cannot rule out malware. Defender may quarantine threats according to Windows settings.",9));
        void UpdateView()
        {
            summary.Text=defender.Status+Environment.NewLine+"Live process names, paths and sustained GPU load";
            string text=findings.Length==0?"No current process indicators.":string.Join(Environment.NewLine+Environment.NewLine,
                findings.Select(f=>$"{f.Name}   PID {f.Pid}   {f.Adapter}   {Rate(f.Percent)}{Environment.NewLine}{f.Reason}"));
            text=report+Environment.NewLine+Environment.NewLine+"LIVE GPU AND PROCESS INDICATORS"+Environment.NewLine+text;
            light.Enabled=!checking;
            if(list.Text!=text) list.Text=text;
            state.Text=scanStatus;
            definitions.Enabled=quick.Enabled=full.Enabled=defenderScan==null;
        }
        async void Scan(int mode)
        {
            if(defenderScan!=null) return;
            try
            {
                string path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Windows Defender","MpCmdRun.exe");
                using var proc=Process.Start(new ProcessStartInfo(path,mode==0?"-SignatureUpdate":$"-Scan -ScanType {mode}") {UseShellExecute=false,CreateNoWindow=true})
                    ??throw new InvalidOperationException("Defender did not start.");
                async Task<int> Finish() { await proc.WaitForExitAsync(); return proc.ExitCode; }
                defenderScan=Finish();
                scanStatus=mode==0?"Updating Defender definitions…":"Microsoft Defender is scanning…";
                UpdateView();
                int code=await defenderScan;
                scanStatus=code==0?(mode==0?"Defender update check completed.":"Scan completed. Check Protection history for actions."):$"Defender returned 0x{code:X8}. Check Protection history.";
                defender.Refresh();
            }
            catch(Exception ex) { scanStatus=ex.Message; }
            finally { defenderScan=null; }
        }
        quick.Click+=(_,_)=>Scan(1);
        full.Click+=(_,_)=>Scan(2);
        history.Click+=(_,_)=>{
            try { Process.Start(new ProcessStartInfo("windowsdefender://history"){UseShellExecute=true}); }
            catch(Exception ex) { MessageBox.Show(dialog,ex.Message); }
        };
        using var refresh=new System.Windows.Forms.Timer{Interval=1000};
        refresh.Tick+=(_,_)=>UpdateView();
        dialog.Shown+=(_,_)=>{ DarkTitle(dialog); UpdateView(); refresh.Start(); };
        dialog.ShowDialog(this);
    }
}



