using System.IO;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;

namespace DiveClear.App;

internal sealed record ChatGptAccount(string Id, string Label);

internal sealed partial class ChatGptSignIn
{
    private sealed record Credentials(string Access, string? Refresh, string IdToken, string Scopes, DateTimeOffset Expires)
    {
        internal bool HasPermission => Scopes.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains(PlanScope);
    }

    private sealed record Registration(string ClientId, string Subject, string? Email, string Label, Guid Revision, Credentials? Session)
    {
        public ChatGptAccount Display() => new(ClientId, Label);
    }

    private sealed record Registrations(string Host, Dictionary<string, Registration> Accounts)
    {
        public Registration Find(string id) => Accounts.TryGetValue(id, out var value) ? value :
            throw new InvalidOperationException("The selected ChatGPT registration was not found. Sign in again.");
    }

    private readonly string storePath = Path.Combine(Path.GetFullPath(directory), "chatgpt-accounts.dat");
    private const int StoreLimit = 8 * 1024 * 1024;

    internal IReadOnlyList<ChatGptAccount> Accounts() =>
        Load()?.Accounts.Values.Select(x => x.Display()).ToArray() ?? [];

    internal async Task ForgetAccountsAsync(CancellationToken token)
    {
        using var writeLock = await LockAsync(token).ConfigureAwait(false);
        if (Load() is { Accounts.Count: > 0 } state)
            Save(state with { Accounts = [] });
    }

    private Registrations? Load()
    {
        try
        {
            // Readers can see the last complete snapshot while another process renews a grant.
            using var input = new FileStream(storePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (input.Length is <= 0 or > StoreLimit)
                throw new InvalidDataException("The local ChatGPT credential store has an invalid size.");
            var ciphertext = new byte[(int)input.Length];
            input.ReadExactly(ciphertext);
            byte[] data = ProtectedData.Unprotect(ciphertext, null, DataProtectionScope.CurrentUser);
            try
            {
                return JsonSerializer.Deserialize<Registrations>(data) is { Host.Length: > 0, Accounts: not null } saved
                    ? saved : throw new InvalidDataException("The local ChatGPT credential store is invalid.");
            }
            finally { CryptographicOperations.ZeroMemory(data); }
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private void Save(Registrations state)
    {
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(state);
        byte[] ciphertext;
        try { ciphertext = ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser); }
        finally { CryptographicOperations.ZeroMemory(data); }
        if (ciphertext.Length > StoreLimit)
            throw new InvalidDataException("The local ChatGPT credential store is full.");

        using var identity = WindowsIdentity.GetCurrent();
        var security = new FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(identity.User!, FileSystemRights.FullControl, AccessControlType.Allow));
        var temporary = new FileInfo(storePath + "." + Guid.NewGuid().ToString("N"));
        var output = temporary.Create(FileMode.CreateNew, FileSystemRights.Write, FileShare.None, 4096, FileOptions.None, security);
        try
        {
            using (output)
            {
                output.Write(ciphertext);
                output.Flush(flushToDisk: true);
            }
            File.Move(temporary.FullName, storePath, overwrite: true);
        }
        finally { File.Delete(temporary.FullName); }
    }

    private async Task<FileStream> LockAsync(CancellationToken token)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(storePath)!);
        // FileShare.None coordinates async callers and other SeaClear processes. A crash releases the handle.
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try { return new FileStream(storePath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33)
            {
                await Task.Delay(50, token).ConfigureAwait(false);
            }
        }
    }
}
