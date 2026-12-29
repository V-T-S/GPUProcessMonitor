using System.Diagnostics;
using System.Text;
using System.Text.Json;
using GPUProcessMonitor.Core;

namespace GPUProcessMonitor.App;

internal static class LightScan
{
    // Snapshot once. Never interpolate process-controlled strings into a command.
    private const string Script = """
        $ErrorActionPreference='Stop'
        [Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
        Import-Module "$PSHOME\Modules\Microsoft.PowerShell.Security\Microsoft.PowerShell.Security.psd1"
        $cache=@{}
        try {
            $items=Get-CimInstance Win32_Process -Property Name,ProcessId,ExecutablePath
        } catch {
            $items=Get-Process | ForEach-Object {
                $file=$null
                try { $file=$_.Path } catch {}
                [pscustomobject]@{Name=$_.ProcessName+'.exe';ProcessId=$_.Id;ExecutablePath=$file}
            }
        }
        $rows=@($items | ForEach-Object {
            $p=$_
            $file=$null
            $file=$p.ExecutablePath
            $status='Unavailable'
            if($file -and $file -match '^[A-Za-z]:\\'){
                if(!$cache.ContainsKey($file)){
                    try { $cache[$file]=(Get-AuthenticodeSignature -LiteralPath $file).Status.ToString() }
                    catch { $cache[$file]='Unavailable' }
                }
                $status=$cache[$file]
            }
            [pscustomobject]@{Name=$p.Name;Pid=$p.ProcessId;Path=$file;Signature=$status}
        })
        ConvertTo-Json -InputObject $rows -Compress
        """;

    private record Entry(string Name,int Pid,string? Path,string Signature);

    internal sealed record Flagged(string Name,int Pid,string? Path,string Flag);
    internal sealed record Result(DateTime Started,int Programs,Flagged[] Flags);

    internal static async Task<string> Run()
    {
        var scan=await Scan();
        int suspicious=scan.Flags.Count(x=>x.Flag.StartsWith("Suspicious",StringComparison.Ordinal));
        var report=new StringBuilder().AppendLine($"Snapshot {scan.Started:G}   |   {scan.Programs} processes   |   {suspicious} suspicious   |   {scan.Flags.Length-suspicious} unidentified");
        foreach(var entry in scan.Flags)
            report.AppendLine().AppendLine($"{entry.Name}   PID {entry.Pid}   |   {entry.Flag}").AppendLine(entry.Path);
        return report.ToString();
    }

    internal static async Task<Result> Scan()
    {
        var started=DateTime.Now;
        var info=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe")){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,StandardOutputEncoding=Encoding.UTF8,
            RedirectStandardError=true,WorkingDirectory=Environment.SystemDirectory,
            ArgumentList={"-NoProfile","-NonInteractive","-Command",Script}
        };
        info.Environment["PSModulePath"]=Path.Combine(info.WorkingDirectory,@"WindowsPowerShell\v1.0\Modules");
        using var process=Process.Start(info) ?? throw new InvalidOperationException("Signature scan failed to start.");
        var output=process.StandardOutput.ReadToEndAsync();
        var error=process.StandardError.ReadToEndAsync();
        using var limit=new CancellationTokenSource(TimeSpan.FromMinutes(3));
        try { await process.WaitForExitAsync(limit.Token).ConfigureAwait(false); }
        catch(OperationCanceledException) {
            if(!process.HasExited) process.Kill();
            throw new TimeoutException("Signature scan timed out. Results unavailable.");
        }
        if(process.ExitCode!=0) throw new InvalidOperationException("Signature scan failed. "+await error);
        var entries=JsonSerializer.Deserialize<Entry[]>(await output);
        if(entries is not {Length:>0}) throw new InvalidOperationException("No processes returned.");
        if(entries.All(e=>e.Signature=="Unavailable"))
            throw new InvalidOperationException("No executable signatures could be checked. Check access to Windows PowerShell and process paths.");
        return new(started,entries.Length,[..entries.Select(e=>(Process:e,Flag:GpuReview.Flag(e.Name,e.Path,e.Signature)))
            .Where(x=>x.Flag!=null).OrderBy(x=>x.Flag).ThenBy(x=>x.Process.Name).Select(x=>new Flagged(x.Process.Name,x.Process.Pid,x.Process.Path,x.Flag!))]);
    }
}


