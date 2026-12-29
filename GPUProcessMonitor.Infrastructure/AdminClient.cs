using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using GPUProcessMonitor.Core;

namespace GPUProcessMonitor.Infrastructure;

/// <summary>Asks Windows for approval of one change. The command line names the exact request, so it cannot be exchanged afterwards.</summary>
public static class AdminClient
{
    public const string Switch = "--admin-change";
    private const int Largest = 4 << 20;

    public static async Task<AdminResult> Send(AdminRequest request)
    {
        if (Environment.IsPrivilegedProcess) return await Task.Run(() => AdminWork.Run(request));
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(request);
        string name = "GPUProcessMonitor-" + Guid.NewGuid().ToString("N");
        var rights = new PipeSecurity();
        rights.AddAccessRule(new(WindowsIdentity.GetCurrent().User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        // Another administrator account can approve the change.
        rights.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        using var pipe = NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 0, 0, rights);
        Process? process;
        try
        {
            process = await Task.Run(() => Process.Start(new ProcessStartInfo(Environment.ProcessPath!, $"{Switch} {name} {Hash(data)}")
                { UseShellExecute = true, Verb = "runas", WorkingDirectory = Environment.SystemDirectory }));
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223) { return new(false, "Nothing was changed, because the request was not approved."); }
        if (process == null) return new(false, "Windows did not start the change.");
        using (process)
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(request.Action == AdminAction.Restore ? 60 : 5));
            var connected = pipe.WaitForConnectionAsync(limit.Token);
            try
            {
                if (await Task.WhenAny(connected, process.WaitForExitAsync(limit.Token)) != connected) return new(false, "The change stopped before it started. Nothing was changed.");
                await connected;
                await Write(pipe, data, limit.Token);
                return JsonSerializer.Deserialize<AdminResult>(await Read(pipe, limit.Token)) ?? new(false, "No answer.");
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or JsonException)
            {
                return new(false, "The change did not report a result. Read the rules again to see what is there now.");
            }
        }
    }

    /// <summary>The administrator side.</summary>
    public static int Serve(string name, string hash, Func<AdminRequest, AdminResult>? work = null)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
            pipe.Connect(15000);
            byte[] data = Read(pipe, CancellationToken.None).GetAwaiter().GetResult();
            var result = Hash(data) != hash ? new AdminResult(false, "The request is not the one you approved. Nothing was changed.") :
                JsonSerializer.Deserialize<AdminRequest>(data) is { } request ? (work ?? AdminWork.Run)(request) : new(false, "The request cannot be read.");
            Write(pipe, JsonSerializer.SerializeToUtf8Bytes(result), CancellationToken.None).GetAwaiter().GetResult();
            pipe.WaitForPipeDrain();
            return result.Done ? 0 : 1;
        }
        catch (Exception e) when (e is IOException or TimeoutException or JsonException or UnauthorizedAccessException) { return 2; }
    }

    internal static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));
    private static async Task Write(Stream stream, byte[] data, CancellationToken stop)
    {
        await stream.WriteAsync(BitConverter.GetBytes(data.Length), stop);
        await stream.WriteAsync(data, stop);
        await stream.FlushAsync(stop);
    }
    private static async Task<byte[]> Read(Stream stream, CancellationToken stop)
    {
        var size = new byte[4];
        await stream.ReadExactlyAsync(size, stop);
        int length = BitConverter.ToInt32(size);
        if (length is <= 0 or > Largest) throw new IOException("Unexpected size.");
        var data = new byte[length];
        await stream.ReadExactlyAsync(data, stop);
        return data;
    }
}
