using System.Diagnostics;
using System.Text;
using System.Text.Json;
using GPUProcessMonitor.Core;
using Microsoft.Win32;

namespace GPUProcessMonitor.Infrastructure;

/// <summary>The firewall, as far as this monitor changes it. Tests use one that is only in memory.</summary>
public interface IFirewall
{
    /// <summary>The stored local rules by ID.</summary>
    Dictionary<string, string> Rules();
    void Add(NewRule rule);
    void Edit(string id, RuleEdit edit);
    void Switch(string id, bool on);
    void Remove(params string[] ids);
    /// <summary>Creates rules again as they were stored, in place of what is there under the same ID.</summary>
    void Recreate(IReadOnlyDictionary<string, string> rules);
    void Schedule(NewRule rule);
    void Unschedule(string id);
    void Export(string file);
}

/// <summary>Uses only Windows' own firewall and task commands. Every change needs administrator rights.</summary>
public sealed class WindowsFirewall : IFirewall
{
    public const string TaskFolder = @"\GPU Process Monitor\";
    private static string Tool(string name) => Path.Combine(Environment.SystemDirectory, name);

    public Dictionary<string, string> Rules()
    {
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = machine.OpenSubKey(FirewallReader.LocalRules) ?? throw new IOException("The Windows Firewall rules cannot be found.");
        return key.GetValueNames().Select(id => (id, Raw: key.GetValue(id, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string))
            .Where(r => r.Raw != null).ToDictionary(r => r.id, r => r.Raw!, StringComparer.OrdinalIgnoreCase);
    }

    // The script never changes. Names, paths and addresses reach it only as data.
    private const string Script = """
        $ErrorActionPreference='Stop'; $ProgressPreference='SilentlyContinue'
        try {
        $d=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String([Console]::In.ReadLine()))|ConvertFrom-Json
        switch($d.Op){
        'add' { $a=@{Name=$d.Id;DisplayName=$d.Title;Group='GPU Process Monitor';Description=$d.Note;Direction='Outbound';Action=$d.Action;Enabled='True';Profile='Any'}
          if($d.Program){$a.Program=$d.Program}; if($d.Address){$a.RemoteAddress=$d.Address}
          New-NetFirewallRule @a|Out-Null }
        'edit' { $a=@{Name=$d.Id}; if($d.Action){$a.Action=$d.Action}; if($d.Program){$a.Program=$d.Program}
          if($null -ne $d.Addresses){ if(@($d.Addresses).Count){$a.RemoteAddress=[string[]]@($d.Addresses)}else{$a.RemoteAddress='Any'} }
          Set-NetFirewallRule @a }
        'switch' { if($d.On){Enable-NetFirewallRule -Name $d.Id}else{Disable-NetFirewallRule -Name $d.Id} }
        'remove' { Remove-NetFirewallRule -Name ([string[]]@($d.Ids)) }
        'recreate' { $bad=@()
          function Splat($o){ $h=@{}; foreach($q in $o.PSObject.Properties){ $h[$q.Name]=if($q.Value -is [array]){[string[]]$q.Value}else{[string]$q.Value} }; $h }
          foreach($i in @($d.Rules)){ $n=Splat $i.New; $gone=$false
            try { if($i.Old){ Remove-NetFirewallRule -Name $n.Name; $gone=$true }; New-NetFirewallRule @n|Out-Null }
            catch { $bad+=$n.DisplayName+': '+$_.Exception.Message; if($gone){ $o=Splat $i.Old; New-NetFirewallRule @o|Out-Null } } }
          if($bad.Count){ throw ([string]$bad.Count+' of the rules: '+(($bad|Select-Object -First 3) -join ' ')) } }
        'schedule' { $t=New-ScheduledTaskTrigger -Once -At ([datetime]::Now); $t.StartBoundary=$d.Until
          $x=@((New-ScheduledTaskAction -Execute $d.Netsh -Argument ('advfirewall firewall delete rule name="'+$d.Title+'"')),
            (New-ScheduledTaskAction -Execute $d.Schtasks -Argument ('/Delete /F /TN "'+$d.Folder+$d.Id+'"')))
          $s=New-ScheduledTaskSettingsSet -StartWhenAvailable -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries
          Register-ScheduledTask -TaskPath $d.Folder -TaskName $d.Id -Trigger $t -Action $x -Settings $s -User 'S-1-5-18' -RunLevel Highest -Description 'Ends a timed rule of GPU Process Monitor.' -Force|Out-Null }
        'unschedule' { Get-ScheduledTask -TaskPath $d.Folder -ErrorAction SilentlyContinue|Where-Object TaskName -eq $d.Id|Unregister-ScheduledTask -Confirm:$false }
        default { throw 'Unknown operation' } }
        } catch { [Console]::Out.Write($_.Exception.Message); exit 1 }
        """;

    private static void Run(object data, int seconds = 60)
    {
        var start = new ProcessStartInfo(Tool(@"WindowsPowerShell\v1.0\powershell.exe")) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, WorkingDirectory = Environment.SystemDirectory };
        foreach (string part in new[] { "-NoProfile", "-NonInteractive", "-Command", Script }) start.ArgumentList.Add(part);
        // Only Windows' own modules, never ones from a user folder.
        start.Environment["PSModulePath"] = Tool(@"WindowsPowerShell\v1.0\Modules");
        using var process = Process.Start(start) ?? throw new IOException("Windows PowerShell did not start.");
        process.StandardInput.WriteLine(Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(data))));
        process.StandardInput.Close();
        Finish(process, "Windows did not accept the change", seconds);
    }

    private static void Netsh(params string[] parts)
    {
        var start = new ProcessStartInfo(Tool("netsh.exe")) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, WorkingDirectory = Environment.SystemDirectory };
        foreach (string part in parts) start.ArgumentList.Add(part);
        using var process = Process.Start(start) ?? throw new IOException("The Windows firewall command did not start.");
        Finish(process, "The Windows firewall command failed");
    }

    private static void Finish(Process process, string problem, int seconds = 60)
    {
        var text = process.StandardOutput.ReadToEndAsync();
        if (!process.WaitForExit(seconds * 1000))
        {
            process.Kill(true);
            throw new IOException(problem + ": no answer in time.");
        }
        if (process.ExitCode != 0) throw new IOException($"{problem}: {text.Result.Trim()}");
    }

    public void Add(NewRule r) => Run(new { Op = "add", r.Id, r.Title, r.Note, Action = r.Block ? "Block" : "Allow", r.Program, r.Address });
    public void Edit(string id, RuleEdit e) => Run(new { Op = "edit", Id = id, e.Action, e.Program, e.Addresses });
    public void Switch(string id, bool on) => Run(new { Op = "switch", Id = id, On = on });
    public void Remove(params string[] ids) => Run(new { Op = "remove", Ids = ids }, 60 + ids.Length);
    public void Recreate(IReadOnlyDictionary<string, string> rules)
    {
        var now = Rules();
        Run(new { Op = "recreate", Rules = rules.Select(r => new { New = RuleCopy.Options(r.Key, r.Value), Old = now.TryGetValue(r.Key, out var old) ? RuleCopy.Options(r.Key, old) : null }) }, 60 + rules.Count);
    }
    public void Schedule(NewRule r) => Run(new { Op = "schedule", r.Id, r.Title, Until = r.Until!.Value.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture),
        Netsh = Tool("netsh.exe"), Schtasks = Tool("schtasks.exe"), Folder = TaskFolder });
    public void Unschedule(string id) => Run(new { Op = "unschedule", Id = id, Folder = TaskFolder });
    public void Export(string file) => Netsh("advfirewall", "export", file);
}
