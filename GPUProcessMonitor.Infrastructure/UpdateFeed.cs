using System.Net;
using System.Security.Cryptography;
using GPUProcessMonitor.Core;

namespace GPUProcessMonitor.Infrastructure;

public sealed record FoundUpdate(UpdateManifest Manifest, byte[] Data, string Signature);

/// <summary>Reads the releases page of this app on GitHub. Sends nothing about this PC.</summary>
public sealed class UpdateFeed(HttpMessageHandler? handler = null, string? key = null)
{
    public const string Page = "https://github.com/V-T-S/GPUProcessMonitor/releases";
    private readonly HttpClient web = new(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(15) })
        { Timeout = Timeout.InfiniteTimeSpan, DefaultRequestHeaders = { { "User-Agent", "GPUProcessMonitor" } } };
    private readonly string key = key ?? UpdateKey.Public;

    private static bool Trusted(Uri uri) => uri.Scheme == "https" && uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
        (uri.Host == "github.com" || uri.Host.EndsWith(".githubusercontent.com", StringComparison.Ordinal));

    // Follows only redirects that stay with GitHub.
    private async Task<HttpResponseMessage> Get(string address, CancellationToken stop)
    {
        var uri = new Uri(address);
        for (int i = 0; i < 6; i++)
        {
            if (!Trusted(uri)) throw new InvalidDataException("GitHub pointed to an unknown address.");
            var answer = await web.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, stop);
            if ((int)answer.StatusCode is not (301 or 302 or 303 or 307 or 308) || answer.Headers.Location is not { } next) return answer;
            answer.Dispose();
            uri = new Uri(uri, next);
        }
        throw new HttpRequestException("Too many redirects.");
    }

    private async Task<byte[]?> Small(string address, CancellationToken stop)
    {
        using var answer = await Get(address, stop);
        if (answer.StatusCode == HttpStatusCode.NotFound) return null;
        answer.EnsureSuccessStatusCode();
        using var from = await answer.Content.ReadAsStreamAsync(stop);
        var data = new byte[UpdateManifest.LargestText + 1];
        int size = await from.ReadAtLeastAsync(data, data.Length, false, stop);
        return size < data.Length ? data[..size] : throw new InvalidDataException("The update information is too large.");
    }

    /// <returns>The newest published version, or null when none is published yet.</returns>
    public async Task<FoundUpdate?> Newest(CancellationToken stop)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(TimeSpan.FromSeconds(60));
        var data = await Small($"{Page}/latest/download/{UpdateManifest.FileName}", limit.Token);
        if (data == null) return null;
        var signature = await Small($"{Page}/latest/download/{UpdateManifest.SignatureName}", limit.Token) ?? throw new InvalidDataException("The update has no signature.");
        string text = System.Text.Encoding.ASCII.GetString(signature);
        return new(UpdateManifest.Read(data, text, key), data, text);
    }

    /// <summary>Saves the package and both small files in the folder, and deletes them again if anything is wrong.</summary>
    public async Task Download(FoundUpdate update, string folder, IProgress<int>? progress, CancellationToken stop)
    {
        var m = update.Manifest;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(TimeSpan.FromHours(1));
        Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, m.File), part = file + ".part";
        try
        {
            using (var answer = await Get($"{Page}/download/v{m.Version}/{m.File}", limit.Token))
            {
                answer.EnsureSuccessStatusCode();
                using var from = await answer.Content.ReadAsStreamAsync(limit.Token);
                using var to = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None);
                await PackageCopy.Copy(from, to, m, progress, limit.Token);
            }
            File.Move(part, file, true);
            await File.WriteAllBytesAsync(Path.Combine(folder, UpdateManifest.FileName), update.Data, limit.Token);
            await File.WriteAllTextAsync(Path.Combine(folder, UpdateManifest.SignatureName), update.Signature, limit.Token);
        }
        finally { File.Delete(part); }
    }
}

/// <summary>The key that belongs to this app. Its secret half never comes near the source.</summary>
public static class UpdateKey
{
    public static string Public { get; } = Load();
    private static string Load()
    {
        using var stream = typeof(UpdateKey).Assembly.GetManifestResourceStream("update-key.txt");
        using var reader = stream == null ? null : new StreamReader(stream);
        string text = reader?.ReadToEnd() ?? "";
        return text.Contains("BEGIN PUBLIC KEY") ? text : "";
    }
}

internal static class PackageCopy
{
    /// <summary>Reads exactly the promised number of bytes and compares the checksum.</summary>
    public static async Task Copy(Stream from, Stream to, UpdateManifest manifest, IProgress<int>? progress, CancellationToken stop)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[128 << 10];
        long left = manifest.Size;
        int told = -1;
        while (left > 0)
        {
            int read = await from.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, left)), stop);
            if (read == 0) throw new InvalidDataException("The update package is incomplete.");
            hash.AppendData(buffer, 0, read);
            await to.WriteAsync(buffer.AsMemory(0, read), stop);
            left -= read;
            int percent = (int)(100 - left * 100 / manifest.Size);
            if (percent != told) progress?.Report(told = percent);
        }
        if (!Convert.ToHexString(hash.GetHashAndReset()).Equals(manifest.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("The checksum of the update package is not correct.");
    }
}
