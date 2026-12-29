using System.Security.Cryptography;
using System.Text.Json;

namespace GPUProcessMonitor.Core;

public enum UpdateMode { Ask, Auto, Tell, Off }

/// <summary>What an update package must be. It counts only together with its signature.</summary>
public sealed record UpdateManifest(string App, string Version, string File, long Size, string Sha256)
{
    public const string AppName = "GPUProcessMonitor", Package = "GPUProcessMonitor-win-x64.zip", FileName = "update.json", SignatureName = "update.json.sig";
    public const int LargestText = 16 << 10;
    public const long LargestPackage = 512L << 20;

    [System.Text.Json.Serialization.JsonIgnore] public Version Number => System.Version.Parse(Version);

    /// <summary>Checks the signature first, so that nothing unsigned is even read.</summary>
    public static UpdateManifest Read(byte[] data, string signature, string publicKey)
    {
        if (string.IsNullOrWhiteSpace(publicKey)) throw new InvalidDataException("This build has no update key, so it cannot check updates.");
        if (data.Length is 0 or > LargestText || signature.Length > LargestText) throw new InvalidDataException("The update information is damaged.");
        bool good;
        try
        {
            using var key = ECDsa.Create();
            key.ImportFromPem(publicKey);
            good = key.VerifyData(data, Convert.FromBase64String(signature.Trim()), HashAlgorithmName.SHA256);
        }
        catch (Exception e) when (e is FormatException or CryptographicException or ArgumentException) { good = false; }
        if (!good) throw new InvalidDataException("The signature of the update is not correct.");
        UpdateManifest? read;
        try { read = JsonSerializer.Deserialize<UpdateManifest>(data); } catch (JsonException) { read = null; }
        if (read is not { App: AppName, File: Package, Size: > 0 and <= LargestPackage, Sha256.Length: 64 } || !read.Sha256.All(Uri.IsHexDigit) ||
            !System.Version.TryParse(read.Version, out var number) || number.ToString(3) != read.Version)
            throw new InvalidDataException("The update is not made for this app.");
        return read;
    }

    public void MustBeNewer(Version current)
    {
        if (Number <= Plain(current)) throw new InvalidDataException($"Version {Version} is not newer than version {current.ToString(3)}.");
    }

    public static Version Plain(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));
}

/// <summary>Only the person who publishes versions uses this.</summary>
public static class UpdateSigning
{
    public static (string Private, string Public) NewKey(string password)
    {
        if (password.Length < 12) throw new ArgumentException("Use at least 12 characters.");
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return (key.ExportEncryptedPkcs8PrivateKeyPem(password, new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 600000)), key.ExportSubjectPublicKeyInfoPem());
    }

    public static (byte[] Manifest, string Signature) Sign(Version version, Stream package, string privateKey, string password)
    {
        using var key = ECDsa.Create();
        key.ImportFromEncryptedPem(privateKey, password);
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(new UpdateManifest(UpdateManifest.AppName, version.ToString(3), UpdateManifest.Package,
            package.Length, Convert.ToHexString(SHA256.HashData(package))));
        return (data, Convert.ToBase64String(key.SignData(data, HashAlgorithmName.SHA256)));
    }
}
