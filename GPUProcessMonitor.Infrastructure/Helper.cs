using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using GPUProcessMonitor.Core;
using Microsoft.Win32.SafeHandles;

namespace GPUProcessMonitor.Infrastructure;

/// <summary>Passes blocked connections on to the signed-in user. The only request it accepts is a newer version of this app with a correct signature.</summary>
/// <param name="install">Checks and installs an update. It gets the content itself, never a path, so nobody can make the service open a file.</param>
public sealed class HelperServer(string name, Func<NamedPipeServerStream, string?>? reader = null, Func<byte[], string, Stream, CancellationToken, Task>? install = null)
{
    [DllImport("kernel32", SetLastError = true)] private static extern bool GetNamedPipeClientSessionId(SafePipeHandle pipe, out uint session);
    [DllImport("wtsapi32", SetLastError = true)] private static extern bool WTSQuerySessionInformationW(nint server, uint session, int info, out nint data, out int size);
    [DllImport("wtsapi32")] private static extern void WTSFreeMemory(nint data);

    private const int Clients = 8;
    private readonly Func<NamedPipeServerStream, string?> reader = reader ?? User;
    private readonly ConcurrentDictionary<BlockingCollection<BlockedConnection>, string> clients = new();
    private readonly Dictionary<string, long> sent = [];
    private readonly SemaphoreSlim updating = new(1, 1);

    public void Send(BlockedEvent item)
    {
        var c = item.Connection;
        lock (sent)
        {
            // A program that keeps trying is told about once in ten seconds.
            long now = Environment.TickCount64;
            string key = c.Program + "|" + item.User;
            if (sent.TryGetValue(key, out long last) && now - last < 10000) return;
            if (sent.Count > 2000) sent.Clear();
            sent[key] = now;
        }
        foreach (var (queue, user) in clients)
            if (item.User == null || item.User == user || item.User is "S-1-5-18" or "S-1-5-19" or "S-1-5-20") queue.TryAdd(c);
    }

    public async Task Run(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = Create();
                await pipe.WaitForConnectionAsync(stop);
                var client = pipe;
                pipe = null;
                _ = Task.Run(() => Serve(client, stop), CancellationToken.None);
            }
            catch (OperationCanceledException) { }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { await Task.Delay(1000, CancellationToken.None); }
            finally { pipe?.Dispose(); }
        }
    }

    private NamedPipeServerStream Create()
    {
        var rights = new PipeSecurity();
        rights.AddAccessRule(new(WindowsIdentity.GetCurrent().User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        rights.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        rights.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.InteractiveSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, Clients, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, rights);
    }

    private async Task Serve(NamedPipeServerStream pipe, CancellationToken stop)
    {
        using var queue = new BlockingCollection<BlockedConnection>(200);
        var first = new byte[1];
        using (pipe)
            try
            {
                // Windows tells who the client is only after one byte was read.
                using (var limit = CancellationTokenSource.CreateLinkedTokenSource(stop))
                {
                    limit.CancelAfter(5000);
                    await pipe.ReadExactlyAsync(first, limit.Token);
                }
                if (reader(pipe) is not { } user) return;
                if (first[0] == 1) { await Update(pipe, stop); return; }
                clients[queue] = user;
                while (!stop.IsCancellationRequested)
                {
                    // An empty line shows that the connection still works.
                    string text = queue.TryTake(out var item, 5000, stop) && Active(pipe) ? JsonSerializer.Serialize(item) : "";
                    await pipe.WriteAsync(System.Text.Encoding.UTF8.GetBytes(text + "\n"), stop);
                }
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or InvalidOperationException or UnauthorizedAccessException) { }
            finally { clients.TryRemove(queue, out _); }
    }

    private async Task Update(NamedPipeServerStream pipe, CancellationToken stop)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(TimeSpan.FromMinutes(5));
        AdminResult result;
        if (install == null) result = new(false, "Updates are not available.");
        else if (!updating.Wait(0)) result = new(false, "Another update is already being installed.");
        else
            try
            {
                byte[] data = await Part(pipe, limit.Token), signature = await Part(pipe, limit.Token);
                await install(data, System.Text.Encoding.ASCII.GetString(signature), pipe, limit.Token);
                result = new(true);
            }
            catch (Exception e) { result = new(false, e is OperationCanceledException ? "The update took too long." : e.Message); }
            finally { updating.Release(); }
        await pipe.WriteAsync(System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(result) + "\n"), limit.Token);
        await Task.Run(pipe.WaitForPipeDrain, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None).ContinueWith(_ => { }, CancellationToken.None);
    }

    private static async Task<byte[]> Part(Stream pipe, CancellationToken stop)
    {
        var size = new byte[4];
        await pipe.ReadExactlyAsync(size, stop);
        int length = BitConverter.ToInt32(size);
        if (length is <= 0 or > UpdateManifest.LargestText) throw new InvalidDataException("The update information is damaged.");
        var data = new byte[length];
        await pipe.ReadExactlyAsync(data, stop);
        return data;
    }

    private static string? User(NamedPipeServerStream pipe)
    {
        string? user = null;
        pipe.RunAsClient(() => { using var identity = WindowsIdentity.GetCurrent(TokenAccessLevels.Query); user = identity.User?.Value; });
        return user;
    }

    // Somebody who switched to another account does not get messages meanwhile.
    private static bool Active(NamedPipeServerStream pipe)
    {
        if (!GetNamedPipeClientSessionId(pipe.SafePipeHandle, out uint session) || !WTSQuerySessionInformationW(0, session, 8, out nint data, out _)) return false;
        try { return Marshal.ReadInt32(data) == 0; } finally { WTSFreeMemory(data); }
    }
}

/// <summary>Receives messages from the helper in the monitor, after checking that the sender is the real service.</summary>
public sealed class HelperClient(string name, Func<uint> expected, Action<BlockedConnection> found) : IDisposable
{
    [DllImport("kernel32", SetLastError = true)] private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint process);
    private readonly CancellationTokenSource stop = new();
    public bool Connected { get; private set; }

    public HelperClient Start() { _ = Task.Run(Run); return this; }

    private async Task Run()
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
                await pipe.ConnectAsync(2000, stop.Token);
                if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint id) || id == 0 || id != expected()) throw new IOException("Not the helper.");
                await pipe.WriteAsync(new byte[1], stop.Token);
                Connected = true;
                using var lines = new StreamReader(pipe);
                while (await lines.ReadLineAsync(stop.Token) is { } line)
                    if (line.Length is > 0 and < 70000 && JsonSerializer.Deserialize<BlockedConnection>(line) is { Program: not null, Address: not null } item) found(item);
            }
            catch (Exception e) when (e is IOException or TimeoutException or OperationCanceledException or UnauthorizedAccessException or JsonException) { }
            Connected = false;
            try { await Task.Delay(3000, stop.Token); } catch (OperationCanceledException) { }
        }
    }

    public void Dispose() => stop.Cancel();

    /// <summary>Hands a downloaded update to the helper, which checks it again before it installs anything.</summary>
    public static async Task<AdminResult> Update(string name, Func<uint> expected, byte[] data, string signature, string package)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        try
        {
            using var file = File.OpenRead(package);
            using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
            await pipe.ConnectAsync(5000, limit.Token);
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint id) || id == 0 || id != expected()) return new(false, "The background helper did not answer.");
            var answer = new StreamReader(pipe).ReadLineAsync(limit.Token).AsTask();
            async Task Send()
            {
                await pipe.WriteAsync(new byte[] { 1 }, limit.Token);
                foreach (byte[] part in new[] { data, System.Text.Encoding.ASCII.GetBytes(signature) })
                {
                    await pipe.WriteAsync(BitConverter.GetBytes(part.Length), limit.Token);
                    await pipe.WriteAsync(part, limit.Token);
                }
                await file.CopyToAsync(pipe, limit.Token);
            }
            var send = Send();
            // A refused package is answered before all of it was sent.
            _ = send.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            return await answer is { } line ? JsonSerializer.Deserialize<AdminResult>(line) ?? new(false, "No answer.") : new(false, "The helper stopped before the update was installed.");
        }
        catch (Exception e) when (e is IOException or TimeoutException or OperationCanceledException or UnauthorizedAccessException or JsonException)
        {
            return new(false, "The background helper did not answer: " + e.Message);
        }
    }
}

/// <summary>The Windows service around the server. Nothing here can change a firewall rule.</summary>
public static class Helper
{
    public const string Service = "GPUProcessMonitorHelper", Pipe = "GPUProcessMonitor.Helper", Switch = "--helper";
    [StructLayout(LayoutKind.Sequential)] private struct Status { public uint Type, State, Controls, Exit, Specific, Point, Wait; }
    [StructLayout(LayoutKind.Sequential)] private struct FullStatus { public Status Basic; public uint Process, Flags; }
    [StructLayout(LayoutKind.Sequential)] private struct Entry { public nint Name, Main; }
    private delegate void MainCall(uint count, nint arguments);
    private delegate uint Handler(uint control, uint type, nint data, nint context);
    [DllImport("advapi32", SetLastError = true)] private static extern bool StartServiceCtrlDispatcherW([In] Entry[] table);
    [DllImport("advapi32", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint RegisterServiceCtrlHandlerExW(string name, Handler handler, nint context);
    [DllImport("advapi32", SetLastError = true)] private static extern bool SetServiceStatus(nint handle, in Status status);
    [DllImport("advapi32", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint OpenSCManagerW(string? machine, string? database, uint access);
    [DllImport("advapi32", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint OpenServiceW(nint manager, string name, uint access);
    [DllImport("advapi32", SetLastError = true)] private static extern bool QueryServiceStatusEx(nint service, int level, out FullStatus status, int size, out int needed);
    [DllImport("advapi32")] private static extern bool CloseServiceHandle(nint handle);

    private static readonly CancellationTokenSource stop = new();
    private static readonly MainCall main = Work;
    private static readonly Handler handler = (control, _, _, _) => { if (control is 1 or 5) stop.Cancel(); return control is 1 or 4 or 5 ? 0u : 120u; };

    /// <summary>Started by Windows only.</summary>
    public static int Run()
    {
        nint name = Marshal.StringToHGlobalUni(Service);
        return StartServiceCtrlDispatcherW([new() { Name = name, Main = Marshal.GetFunctionPointerForDelegate(main) }, default]) ? 0 : 2;
    }

    private static void Work(uint count, nint arguments)
    {
        nint handle = RegisterServiceCtrlHandlerExW(Service, handler, 0);
        void Tell(uint state, uint exit = 0) => SetServiceStatus(handle, new() { Type = 16, State = state, Controls = state == 4 ? 5u : 0, Exit = exit, Wait = state is 2 or 3 ? 10000u : 0 });
        Tell(2);
        try
        {
            var server = new HelperServer(Pipe, install: async (data, signature, package, cancel) =>
            {
                await UpdateInstall.Real.Stage(data, signature, package, cancel);
                UpdateInstall.Real.Launch();
            });
            using var watch = new BlockedWatch(server.Send);
            var run = server.Run(stop.Token);
            Tell(4);
            run.Wait();
            Tell(1);
        }
        catch (Exception e) { Tell(1, (uint)((e as Win32Exception)?.NativeErrorCode ?? 1064)); }
    }

    /// <returns>Null when it is not installed, else the process number, which is 0 while it is stopped.</returns>
    public static uint? Process()
    {
        nint manager = OpenSCManagerW(null, null, 1);
        if (manager == 0) return null;
        nint service = OpenServiceW(manager, Service, 4);
        try { return service == 0 ? null : QueryServiceStatusEx(service, 0, out var s, Marshal.SizeOf<FullStatus>(), out _) && s.Basic.State == 4 ? s.Process : 0; }
        finally { if (service != 0) CloseServiceHandle(service); CloseServiceHandle(manager); }
    }

    private static int Command(params string[] parts)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "sc.exe")) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        foreach (string part in parts) start.ArgumentList.Add(part);
        using var process = System.Diagnostics.Process.Start(start) ?? throw new IOException("The Windows service command did not start.");
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return process.ExitCode;
    }

    private static bool Wait(Func<bool> ready)
    {
        for (int i = 0; i < 100; i++) { if (ready()) return true; Thread.Sleep(200); }
        return false;
    }

    public static void Install()
    {
        // Another place could be changed by any program, which would then run with the rights of Windows.
        if (!Installation.Installed) throw new InvalidOperationException("Install the monitor in Program Files first (Settings, App).");
        if (Process() == null)
        {
            int error = Command("create", Service, "binPath=", $"\"{Installation.Executable}\" {Switch}", "start=", "auto", "DisplayName=", "GPU Process Monitor helper");
            if (error != 0) throw new Win32Exception(error);
            Command("description", Service, "Tells GPU Process Monitor when Windows Firewall blocks a program, and installs its signed updates. It never changes firewall rules.");
            Command("privs", Service, "SeChangeNotifyPrivilege/SeImpersonatePrivilege");
            Command("failure", Service, "reset=", "86400", "actions=", "restart/60000/restart/60000//0");
        }
        try { Start(); }
        catch { Remove(); throw; }
    }

    public static void Start()
    {
        if (Process() > 0) return;
        int error = Command("start", Service);
        if (error != 0 && error != 1056) throw new Win32Exception(error);
        if (!Wait(() => Process() > 0)) throw new InvalidOperationException("The helper did not start.");
        // It can still find out that Windows does not let it listen.
        Thread.Sleep(1500);
        if (Process() is null or 0) throw new InvalidOperationException("The helper stopped right after it started.");
    }

    public static void Stop()
    {
        if (Process() is not > 0u) return;
        Command("stop", Service);
        if (!Wait(() => Process() is null or 0)) throw new InvalidOperationException("The helper did not stop.");
        Thread.Sleep(1000);
    }

    public static void Remove()
    {
        if (Process() == null) return;
        Stop();
        int error = Command("delete", Service);
        if (error != 0) throw new Win32Exception(error);
    }
}
