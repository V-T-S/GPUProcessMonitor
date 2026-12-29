using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using GPUProcessMonitor.Core;

// Used only by the person who publishes versions. The password is typed here and never stored.
// Start it in the project folder: dotnet run --project GPUProcessMonitor.ReleaseTool -- new-key   (or: sign)
try
{
    string usual = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "GPUProcessMonitor-update-key", "update-signing.key"),
        inApp = Path.Combine("GPUProcessMonitor.Infrastructure", "update-key.txt");
    if (args is ["new-key"] or ["sign"] or ["sign", _])
    {
        if (!File.Exists(inApp)) throw new InvalidOperationException("Start this in the project folder.");
        args = args[0] == "sign" ? ["sign", args.Length == 2 ? args[1] : Path.Combine("artifacts", UpdateManifest.Package), usual, inApp] : ["new-key", usual, inApp];
    }
    switch (args)
    {
        case ["new-key", var secret, var open]:
        {
            if (File.Exists(secret)) throw new InvalidOperationException($"{secret} already exists. Nothing was changed. Without the present key, installed copies accept no updates.");
            if (File.Exists(open) && File.ReadAllText(open).Contains("BEGIN PUBLIC KEY")) throw new InvalidOperationException("The app already has an update key. Nothing was changed.");
            Console.WriteLine("Choose a password for the update signing key (at least 12 characters). It is not shown while you type.");
            string password = Ask("Password: ");
            if (password != Ask("Again:    ")) throw new InvalidOperationException("The passwords are different. Nothing was created.");
            var (hidden, known) = UpdateSigning.NewKey(password);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(secret))!);
            using (var file = new StreamWriter(new FileStream(secret, FileMode.CreateNew))) file.WriteLine(hidden);
            File.WriteAllText(open, known + Environment.NewLine);
            Console.WriteLine($"\nCreated: {Path.GetFullPath(secret)}\nCopy this file to a safe place, such as a USB stick, and keep the password in your password manager.\nNever put the file on GitHub, and never send it to anybody.");
            return 0;
        }
        case ["sign", var package, var secret, var open]:
        {
            if (Path.GetFileName(package) != UpdateManifest.Package) throw new InvalidOperationException($"The package must be named {UpdateManifest.Package}.");
            using var stream = File.OpenRead(package);
            var version = Inside(stream);
            stream.Position = 0;
            Console.WriteLine($"Signing version {version.ToString(3)}.");
            var (data, signature) = UpdateSigning.Sign(version, stream, File.ReadAllText(secret), Ask("Password: "));
            UpdateManifest.Read(data, signature, File.ReadAllText(open));
            string folder = Path.GetDirectoryName(Path.GetFullPath(package))!;
            File.WriteAllBytes(Path.Combine(folder, UpdateManifest.FileName), data);
            File.WriteAllText(Path.Combine(folder, UpdateManifest.SignatureName), signature);
            Console.WriteLine($"\nCreated {UpdateManifest.FileName} and {UpdateManifest.SignatureName} next to the package.");
            return 0;
        }
        default:
            Console.Error.WriteLine("new-key [secret file] [public file]   |   sign [package] [secret file] [public file]");
            return 2;
    }
}
catch (System.Security.Cryptography.CryptographicException) { Console.Error.WriteLine("\nThe password is wrong or the key file is damaged. Nothing was signed."); return 1; }
catch (Exception e) { Console.Error.WriteLine("\n" + e.Message); return 1; }

static string Ask(string text)
{
    if (Console.IsInputRedirected) throw new InvalidOperationException("Type the password yourself in a terminal window.");
    Console.Write(text);
    var typed = new System.Text.StringBuilder();
    while (Console.ReadKey(true) is var key && key.Key != ConsoleKey.Enter)
        if (key.Key == ConsoleKey.Backspace) { if (typed.Length > 0) typed.Length--; }
        else if (!char.IsControl(key.KeyChar)) typed.Append(key.KeyChar);
    Console.WriteLine();
    return typed.ToString();
}

static Version Inside(Stream package)
{
    using var zip = new ZipArchive(package, ZipArchiveMode.Read, true);
    var entry = zip.Entries.FirstOrDefault(e => e.FullName.TrimStart('.', '/') == "GPUProcessMonitor.Infrastructure.dll") ?? throw new InvalidOperationException("This is not a complete build.");
    using var copy = new MemoryStream();
    using (var from = entry.Open()) from.CopyTo(copy);
    copy.Position = 0;
    using var file = new PEReader(copy);
    return UpdateManifest.Plain(file.GetMetadataReader().GetAssemblyDefinition().Version);
}
