using GPUProcessMonitor.Infrastructure;

namespace GPUProcessMonitor.App;

internal static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if (args is [Helper.Switch]) return Helper.Run();
        if (args is [UpdateInstall.ApplySwitch] or [UpdateInstall.ApplySwitch, "back"]) return UpdateInstall.ApplyReal(args.Length == 2);
        if (args is [UpdateInstall.AfterSwitch]) return UpdateInstall.After();
        if (args.FirstOrDefault() == "--diagnose") return Diagnostics.Run(args);
        if (args is ["--mcp"] or ["--api"]) return AgentApi.Run(args[0] == "--mcp").GetAwaiter().GetResult();
        if(args is ["--light-scan"])
        {
            try { Console.WriteLine(LightScan.Run().GetAwaiter().GetResult()); return 0; }
            catch(Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
        }
        if (args is [AdminClient.Switch, var pipe, var hash]) return Environment.IsPrivilegedProcess ? AdminClient.Serve(pipe, hash) : 2;
        ApplicationConfiguration.Initialize();
        if (args is ["--uninstall"]) return Dashboard.AskUninstall();
        bool checkNetwork = args.FirstOrDefault() == "--check-network";
        if (checkNetwork || args.FirstOrDefault() == "--check-window")
        {
            int seconds = 15;
            if (args.Length > 1 && (!int.TryParse(args[1], out seconds) || seconds is < 5 or > 86400)) return 2;
            using var test = new Dashboard(new WindowsCollector(), modern: !checkNetwork)
            {
                ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new(-15000, -15000)
            };
            if (checkNetwork) test.OpenNetwork();
            using var timeout = new System.Windows.Forms.Timer { Interval = seconds * 1000 };
            bool rendered = false;
            timeout.Tick += (_, _) =>
            {
                timeout.Stop();
                rendered = test.Rendered;
                test.Close();
            };
            test.Shown += (_, _) => timeout.Start();
            Application.Run(test);
            if (checkNetwork && !test.NetworkRatesDisplayed) return 5;
            return rendered ? 0 : 4;
        }
        // The new window is the default. The older switches open views that exist only in the classic window for now.
        bool modern = args.Length == 0 || args is ["--network"];
        using var dashboard = new Dashboard(new WindowsCollector(), SettingsFile.Local(), modern: modern);
        if(args is ["--orbit-all"] or ["--check-multiroute"])
            dashboard.Shown+=async (_,_)=>await dashboard.OpenAllRoutes(args[0]=="--check-multiroute");
        if(args is ["--orbit-ping"] or ["--check-live-routes"])
            dashboard.Shown+=async (_,_)=>await dashboard.OpenLiveRoutes(args[0]=="--check-live-routes");
        if(args is ["--orbit"] or ["--check-orbit"])
            dashboard.Shown+=async (_,_)=>await dashboard.OpenOrbit(args[0]=="--check-orbit");
        if (args is ["--globe"]) dashboard.Shown += (_,_)=>dashboard.OpenGlobe();
        if (args is ["--network"] or ["--classic", "--network"]) dashboard.OpenNetwork();
        if (args is ["--full"] || args is ["--classic"] && SettingsFile.Local().Load().StartFull) dashboard.Shown += (_, _) => dashboard.OpenFullDashboard();
        if (args is ["--map"]) dashboard.Shown += (_, _) =>
        {
            dashboard.OpenCompare();
            dashboard.ShowMap(null);
        };
        if (args is ["--compare"] or ["--all"]) dashboard.Shown += (_, _) => dashboard.OpenCompare(args[0] == "--all");
        Application.Run(dashboard);
        return 0;
    }
}

