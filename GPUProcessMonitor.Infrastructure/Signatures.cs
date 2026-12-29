using System.Diagnostics;
using System.Text;

namespace GPUProcessMonitor.Infrastructure;

public static class Signatures
{
    // The path reaches the script only as data. Windows also finds signatures that are kept in its catalogs.
    private const string Script = """
        $ErrorActionPreference='Stop'
        $p=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String([Console]::In.ReadLine()))
        $s=Get-AuthenticodeSignature -LiteralPath $p
        if($s.Status -eq 'Valid'){ $n=$s.SignerCertificate.GetNameInfo('SimpleName',$false); [Console]::Out.Write([Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($n))) }
        """;

    /// <returns>The publisher, or null when the file is not signed or Windows does not trust the signature.</returns>
    public static string? Publisher(string file)
    {
        if (!File.Exists(file)) return null;
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe")) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, WorkingDirectory = Environment.SystemDirectory };
        foreach (string part in new[] { "-NoProfile", "-NonInteractive", "-Command", Script }) start.ArgumentList.Add(part);
        start.Environment["PSModulePath"] = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\Modules");
        using var process = Process.Start(start);
        if (process == null) return null;
        process.StandardInput.WriteLine(Convert.ToBase64String(Encoding.UTF8.GetBytes(file)));
        process.StandardInput.Close();
        var text = process.StandardOutput.ReadToEndAsync();
        if (!process.WaitForExit(30000)) { process.Kill(true); return null; }
        string name = process.ExitCode == 0 ? Encoding.UTF8.GetString(Convert.FromBase64String(text.Result.Trim())) : "";
        return name.Length == 0 ? null : name;
    }
}
