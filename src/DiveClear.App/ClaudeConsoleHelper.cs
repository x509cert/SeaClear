using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace DiveClear.App;

internal sealed record ClaudeConsoleHelper(string Arch, string ArchiveHash, string ExeHash)
{
    private const string Version = "2.16.0";
    private static readonly HttpClient Downloads = new() { MaxResponseContentBufferSize = 20 * 1024 * 1024 };

    internal static ClaudeConsoleHelper ForWindows() => RuntimeInformation.OSArchitecture switch
    {
        Architecture.X64 => new("amd64", "BB99ACB711B5F5B71D551B99C3A0B48A9305C0AEF36EA71396EEC1A111ED6DA8",
            "AA5E0531AE199EF806428C4D089D67FF1859B6E926457E79D0133B0633830828"),
        Architecture.Arm64 => new("arm64", "86174E9201A24845BD51BDE650CD41D493A56EADD61BCAC9A73814848767B001",
            "4A759C9FFC697CB89DFB43B0FE612614E0AA9E7D32B98A5ED86F851F493F93CF"),
        _ => throw new InvalidOperationException("Claude browser sign-in requires Windows x64 or ARM64. You can still enter an API key.")
    };

    internal async Task<string> PrepareAsync(string directory, CancellationToken token, HttpClient? client = null)
    {
        string folder = Path.Combine(directory, "Tools", $"ant-{Version}-{Arch}");
        string exe = Path.Combine(folder, "ant.exe");
        if (File.Exists(exe))
        {
            using var existing = File.OpenRead(exe);
            if (Convert.ToHexString(await SHA256.HashDataAsync(existing, token).ConfigureAwait(false)) == ExeHash)
                return exe;
        }

        string url = $"https://github.com/anthropics/anthropic-cli/releases/download/v{Version}/ant_{Version}_windows_{Arch}.zip";
        byte[] archive;
        try { archive = await (client ?? Downloads).GetByteArrayAsync(url, token).ConfigureAwait(false); }
        catch (HttpRequestException ex)
        {
            throw new InvalidOperationException("Could not download Anthropic's sign-in helper. Check your connection to GitHub or enter a Claude API key.", ex);
        }
        if (Convert.ToHexString(SHA256.HashData(archive)) != ArchiveHash)
            throw new InvalidDataException("The download did not match Anthropic's release checksum. SeaClear did not start the helper.");

        using var zip = new ZipArchive(new MemoryStream(archive, writable: false), ZipArchiveMode.Read);
        var entry = zip.GetEntry("ant.exe") ?? throw new InvalidDataException("The Anthropic release does not contain the Windows sign-in helper.");
        Directory.CreateDirectory(folder);
        string temporary = Path.Combine(folder, Path.GetRandomFileName());
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var input = entry.Open())
                await input.CopyToAsync(output, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            File.Move(temporary, exe, overwrite: true);
            return exe;
        }
        finally { File.Delete(temporary); }
    }
}
