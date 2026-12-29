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
            using var test = new Dashboard(new WindowsCollector())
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
        using var dashboard = new Dashboard(new WindowsCollector(), SettingsFile.Local());
        if (args is ["--network"]) dashboard.OpenNetwork();
        if (args is ["--map"] or ["--globe"] or ["--orbit"] or ["--orbit-ping"] or ["--orbit-all"]) dashboard.Shown += (_, _) => dashboard.StartMap(args[0]);
        if (args is ["--compare"] or ["--all"]) dashboard.Shown += (_, _) => dashboard.OpenCompare(args[0] == "--all");
        Application.Run(dashboard);
        return 0;
    }
}

