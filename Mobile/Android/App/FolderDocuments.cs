using System.Security.Cryptography;
using System.Text;
using Android.App;
using Android.Content;
using Android.OS;
using Android.Provider;
using Uri = Android.Net.Uri;

namespace SeaClear.Pocket;

public partial class MainActivity
{
    private const int PickTreeRequest = 4301, TrashMediaRequest = 4302;
    private const string FlagPrefix = "flag:";
    private bool folderEnumerated, folderProviderLoading;
    private CancellationTokenSource? folderScan;
    private readonly SemaphoreSlim folderScanSlot = new(1);
    private bool folderScanComplete, folderScanFailed, folderGroupsKnown;

    private ISharedPreferences FolderAppPreferences => GetSharedPreferences("pocket.folders", FileCreationMode.Private)!;

    private ISharedPreferences FolderPreferences(Uri tree)
    {
        string identity = tree.Authority + "\n" + DocumentsContract.GetTreeDocumentId(tree);
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
        return GetSharedPreferences("pocket.folder." + hash, FileCreationMode.Private)!;
    }

    private void ChooseFolder()
    {
        try
        {
            var picker = new Intent(Intent.ActionOpenDocumentTree);
            picker.AddFlags(ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantPersistableUriPermission
                | ActivityFlags.GrantPrefixUriPermission);
            StartActivityForResult(picker, PickTreeRequest);
        }
        catch (Exception ex)
        {
            folderNotice = $"Cannot open the folder picker: {ex.Message}";
            UpdateFolderRows();
        }
    }

    private void OpenSavedFolder()
    {
        if (!folderVisible) ShowFolder();
        if (FolderAppPreferences.GetString("tree", null) is not { } saved)
            return;
        try
        {
            if (Uri.Parse(saved) is { } tree && DocumentsContract.IsTreeUri(tree))
                UseFolder(tree);
            VerifyFolderTrash();
        }
        catch (Exception ex)
        {
            folderNotice = $"Cannot reopen the saved folder. Choose it again. {ex.Message}";
            UpdateFolderRows();
        }
    }

    private bool HandleFolderResult(int requestCode, Result resultCode, Intent? data)
    {
        if (requestCode == TrashMediaRequest)
        {
            FinishFolderTrash(resultCode);
            return true;
        }
        if (requestCode != PickTreeRequest)
            return false;
        if (resultCode != Result.Ok || data?.Data is not { } tree)
            return true;
        try
        {
            if (!DocumentsContract.IsTreeUri(tree) || (data.Flags & ActivityFlags.GrantReadUriPermission) == 0)
                throw new InvalidOperationException("The provider did not grant folder read access.");
            // Original documents are never opened for writing; system trash has separate, per-item consent.
            ContentResolver!.TakePersistableUriPermission(tree, ActivityFlags.GrantReadUriPermission);
            var previous = folderTree;
            UseFolder(tree);
            FolderAppPreferences.Edit()!.PutString("tree", tree.ToString())!.Apply();
            if (previous is not null && !previous.Equals(tree))
            {
                try { ContentResolver.ReleasePersistableUriPermission(previous, ActivityFlags.GrantReadUriPermission); }
                catch (Java.Lang.SecurityException) { /* Permission was already revoked. */ }
            }
        }
        catch (Exception ex)
        {
            folderNotice = $"Cannot use this folder: {ex.Message}";
            UpdateFolderRows();
        }
        return true;
    }

    private void UseFolder(Uri tree)
    {
        var prefs = FolderPreferences(tree);
        folderTree = tree;
        folderLastDocument = prefs.GetString("last", null);
        folderMarked = ReadFolderMarks(prefs);
        folderTitle = "Selected folder";
        folderNotice = "";
        folderFilter = FolderFilter.All;
        RefreshFolder();
    }

    private static Dictionary<string, string> ReadFolderMarks(ISharedPreferences prefs)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string key in prefs.All!.Keys)
            if (key.StartsWith(FlagPrefix, StringComparison.Ordinal))
                result[key[FlagPrefix.Length..]] = prefs.GetString(key, null) ?? "(unavailable)";
        return result;
    }

    private void RefreshFolder()
    {
        if (folderTree is null) return;
        StopFolderWork();
        ClearFolderThumbnails();
        folderItems = [];
        folderById.Clear();
        folderBlurry = folderVideos = 0;
        folderScrollToLast = true;
        folderEnumerated = folderScanComplete = folderScanFailed = folderGroupsKnown = false;
        folderProgress = "Opening folder…";
        UpdateFolderRows();
        ResumeFolderWork();
    }

    private void StopFolderWork()
    {
        folderScan?.Cancel();
        folderScan = null;
        StopFolderThumbnails();
    }

    private void ResumeFolderWork()
    {
        StartFolderThumbnails();
        if ((!folderVisible && (folderGroupsKnown || !folderEnumerated || folderProviderLoading))
            || folderScan is not null || folderScanComplete || folderScanFailed || folderTree is not { } tree)
            return;
        folderScan = new CancellationTokenSource();
        RunFolderScan(tree, folderScan);
    }

    private async void RunFolderScan(Uri tree, CancellationTokenSource owner)
    {
        var token = owner.Token;
        bool acquired = false;
        try
        {
            // An uncancelable image decode in a previous scan must finish before another starts.
            await folderScanSlot.WaitAsync(token);
            acquired = true;
            if (!folderEnumerated)
            {
                var snapshot = await Task.Run(() => ListFolder(tree, token), token);
                token.ThrowIfCancellationRequested();
                folderItems = snapshot.Items;
                folderById = folderItems.ToDictionary(i => i.DocumentId, StringComparer.Ordinal);
                folderVideos = folderItems.Count(i => i.IsVideo);
                folderTitle = snapshot.Name;
                folderProviderLoading = snapshot.Loading;
                foreach (var item in folderItems)
                    item.Flagged = folderMarked.ContainsKey(item.DocumentId);
                folderEnumerated = true;
                UpdateFolderRows();
            }
            await AnalyzeFolderPhotos(token);
            token.ThrowIfCancellationRequested();
            if (!folderVisible && folderItems.Any(i => i.IsVideo ? !i.ClipChecked : !i.BlurChecked)) return;
            folderProgress = folderProviderLoading ? "The provider is still loading files. Refresh to check again."
                : folderItems.Count == 0 ? "No photos or videos in this folder." : "";
            folderScanComplete = true;
            UpdateFolderRows();
        }
        catch (Exception) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            folderScanFailed = true;
            folderProgress = $"Folder unavailable. Reconnect the drive and refresh, or choose the folder again. {ex.Message}";
            UpdateFolderRows();
        }
        finally
        {
            if (acquired) folderScanSlot.Release();
            if (ReferenceEquals(folderScan, owner)) folderScan = null;
            owner.Dispose();
        }
    }

    private (string Name, List<PocketItem> Items, bool Loading) ListFolder(Uri tree, CancellationToken token)
    {
        var resolver = ContentResolver!;
        using var signal = new CancellationSignal();
        using var registration = token.Register(signal.Cancel);
        string rootId = DocumentsContract.GetTreeDocumentId(tree)!;
        var root = DocumentsContract.BuildDocumentUriUsingTree(tree, rootId)!;
        using var header = resolver.Query(root, [DocumentsContract.Document.ColumnDisplayName], null, null, null, signal);
        if (header?.MoveToFirst() != true)
            throw new IOException("The provider cannot find the selected folder.");
        string title = header.GetString(0) ?? "Selected folder";
        var children = DocumentsContract.BuildChildDocumentsUriUsingTree(tree, rootId)!;
        using var cursor = resolver.Query(children,
            [DocumentsContract.Document.ColumnDocumentId, DocumentsContract.Document.ColumnDisplayName,
             DocumentsContract.Document.ColumnMimeType, DocumentsContract.Document.ColumnFlags], null, null, null, signal)
            ?? throw new IOException("The provider did not return a file list.");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var items = new List<PocketItem>();
        while (cursor.MoveToNext())
        {
            token.ThrowIfCancellationRequested();
            if (((DocumentContractFlags)cursor.GetInt(3) & DocumentContractFlags.Partial) != 0) continue;
            string? id = cursor.GetString(0), name = cursor.GetString(1);
            if (id is null || name is null || ClassifyMedia(cursor.GetString(2), name) is not { } video || !seen.Add(id))
                continue;
            items.Add(new(DocumentsContract.BuildDocumentUriUsingTree(tree, id)!, id, name, video));
        }
        items.Sort((a, b) =>
        {
            int byName = StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
            return byName != 0 ? byName : StringComparer.Ordinal.Compare(a.DocumentId, b.DocumentId);
        });
        return (title, items, cursor.Extras?.GetBoolean(DocumentsContract.ExtraLoading) == true);
    }

    private static bool? ClassifyMedia(string? mime, string name)
    {
        if (mime?.StartsWith("video/", StringComparison.OrdinalIgnoreCase) == true) return true;
        if (mime?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) == true) return false;
        if (mime == DocumentsContract.Document.MimeTypeDir) return null;
        return Path.GetExtension(name).ToLowerInvariant() switch
        {
            ".mp4" or ".mov" or ".m4v" or ".avi" or ".mkv" or ".mts" or ".m2ts" or ".webm" or ".3gp" or ".lrv" => true,
            ".jpg" or ".jpeg" or ".png" or ".webp" or ".heic" or ".heif" or ".avif" or ".gif" or ".bmp"
                or ".tif" or ".tiff" or ".dng" or ".gpr" or ".cr2" or ".cr3" or ".nef" or ".arw" or ".orf" or ".rw2" => false,
            _ => null
        };
    }
}
