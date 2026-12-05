using Android.App;
using Android.Content;
using Android.OS;
using Android.Provider;
using Uri = Android.Net.Uri;

namespace SeaClear.Pocket;

public partial class MainActivity
{
    private const int MaxTrashRequest = 2000;
    private const string TrashPrefix = "item:";
    private bool folderTrashBusy, folderVerifying;
    private ISharedPreferences FolderPendingTrash => GetSharedPreferences("pocket.pending-trash", FileCreationMode.Private)!;

    private void ShowMarkedDocuments()
    {
        if (folderTree is not { } tree || folderTrashBusy || folderMarked.Count == 0) return;
        var rows = folderMarked.OrderBy(p => p.Value, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.Key, StringComparer.Ordinal).ToArray();
        var present = folderItems.ToDictionary(i => i.DocumentId, StringComparer.Ordinal);
        var labels = rows.Select(r => r.Value + (present.ContainsKey(r.Key) ? "" : " (unavailable)")).ToArray();
        bool[] chosen = Enumerable.Repeat(true, rows.Length).ToArray();
        var dialog = new AlertDialog.Builder(this);
        dialog.SetTitle($"Flagged for removal ({rows.Length})");
        dialog.SetMultiChoiceItems(labels, chosen, (_, e) => chosen[e.Which] = e.IsChecked);
        dialog.SetNegativeButton("Cancel", (_, _) => { });
        dialog.SetNeutralButton("Unflag selected", (_, _) =>
        {
            if (!Equals(folderTree, tree)) return;
            var editor = FolderPreferences(tree).Edit()!;
            for (int i = 0; i < rows.Length; i++)
            {
                if (!chosen[i]) continue;
                string id = rows[i].Key;
                folderMarked.Remove(id);
                editor.Remove(FlagPrefix + id);
                if (present.TryGetValue(id, out var item)) item.Flagged = false;
            }
            editor.Apply();
            UpdateFolderRows();
        });
        dialog.SetPositiveButton("Request trash", (_, _) =>
        {
            if (!Equals(folderTree, tree)) return;
            var selected = rows.Where((_, i) => chosen[i]).Select(r => r.Key).ToArray();
            if (selected.Length != 0)
                RequestFolderTrash(tree, selected.Where(present.ContainsKey).Select(id => present[id]).ToArray(), selected.Length);
        });
        dialog.Show();
    }

    private async void RequestFolderTrash(Uri tree, PocketItem[] candidates, int selectedCount)
    {
        if (folderTrashBusy || folderThumbLifetime is null) return;
        var lifecycle = folderThumbLifetime.Token;
        folderTrashBusy = true;
        bool launched = false;
        folderNotice = "Checking which flagged files Android can trash…";
        UpdateFolderRows();
        try
        {
            var eligible = await Task.Run(() =>
            {
                var mapped = new Dictionary<string, Uri>(StringComparer.Ordinal);
                foreach (var item in candidates)
                {
                    lifecycle.ThrowIfCancellationRequested();
                    try
                    {
                        // Only Android may translate a document identity; never guess a media ID from a path or a filename.
                        if (MediaStore.GetMediaUri(this, item.Uri) is { } media && media.Scheme == "content"
                            && media.Authority == MediaStore.Authority && ContentUris.ParseId(media) >= 0)
                            mapped.Add(item.DocumentId, media);
                    }
                    catch (Exception) when (!lifecycle.IsCancellationRequested) { /* Not an eligible MediaStore item. */ }
                    if (mapped.Count == MaxTrashRequest) break;
                }
                return mapped;
            }, lifecycle);
            lifecycle.ThrowIfCancellationRequested();
            if (!Equals(folderTree, tree) || !folderVisible) return;
            // User may have removed a flag before the conversion finished.
            foreach (string id in eligible.Keys.Where(id => !folderMarked.ContainsKey(id)).ToArray())
                eligible.Remove(id);
            if (eligible.Count == 0)
            {
                folderNotice = "None of the selected files are available for Android system trash. Flags were retained.";
                return;
            }
            using var request = MediaStore.CreateTrashRequest(ContentResolver!, eligible.Values.Distinct().ToArray(), true);
            var pending = FolderPendingTrash.Edit()!.Clear()!;
            pending.PutString("request", Guid.NewGuid().ToString("N"));
            pending.PutString("tree", tree.ToString());
            pending.PutInt("selected", selectedCount);
            foreach (var (id, uri) in eligible) pending.PutString(TrashPrefix + id, uri.ToString());
            if (!pending.Commit())
                throw new IOException("Cannot record the requested files on this device.");
            StartIntentSenderForResult(request.IntentSender, TrashMediaRequest, null, 0, 0, 0);
            launched = true;
        }
        catch (Exception) when (lifecycle.IsCancellationRequested)
        {
            folderNotice = "Trash request interrupted. Flags were retained.";
        }
        catch (Exception ex)
        {
            FolderPendingTrash.Edit()!.Clear()!.Apply();
            folderNotice = $"Android could not request trash. Flags were retained. {ex.Message}";
        }
        finally
        {
            if (!launched) folderTrashBusy = false;
            UpdateFolderRows();
        }
    }

    private void FinishFolderTrash(Result result)
    {
        if (result == Result.Ok)
        {
            if (!FolderPendingTrash.Contains("request"))
            {
                folderTrashBusy = false;
                folderNotice = "The original trash selection is unavailable. Flags were retained.";
                UpdateFolderRows();
                return;
            }
            FolderPendingTrash.Edit()!.PutBoolean("approved", true)!.Apply();
            VerifyFolderTrash();
            return;
        }
        FolderPendingTrash.Edit()!.Clear()!.Apply();
        folderTrashBusy = false;
        folderNotice = "Android did not approve trash. Flags were retained.";
        UpdateFolderRows();
    }

    private async void VerifyFolderTrash()
    {
        var pending = FolderPendingTrash;
        if (folderVerifying || !pending.GetBoolean("approved", false)) return;
        folderVerifying = folderTrashBusy = true;
        try
        {
            string? requestId = pending.GetString("request", null);
            var tree = Uri.Parse(pending.GetString("tree", null) ?? "")!;
            if (!DocumentsContract.IsTreeUri(tree))
                throw new IOException("The original selection is unavailable.");
            var entries = pending.All!.Keys.Where(k => k.StartsWith(TrashPrefix, StringComparison.Ordinal))
                .Select(k => (Id: k[TrashPrefix.Length..], Media: pending.GetString(k, null))).ToArray();
            int selected = pending.GetInt("selected", entries.Length);
            var verified = await Task.Run(() =>
            {
                using var args = new Bundle();
                args.PutInt(MediaStore.QueryArgMatchTrashed, (int)MediaStoreMatchBehavior.Include);
                var confirmed = new List<string>();
                foreach (var (id, media) in entries)
                {
                    try
                    {
                        if (media is null || Uri.Parse(media) is not { } uri || uri.Authority != MediaStore.Authority) continue;
                        using var cursor = ContentResolver!.Query(uri, ["is_trashed"], args, null);
                        if (cursor?.MoveToFirst() == true && cursor.GetInt(0) == 1) confirmed.Add(id);
                    }
                    catch (Exception) { /* A missing or inaccessible row is not proof of trash. */ }
                }
                return confirmed;
            });
            if (requestId != pending.GetString("request", null)) return;
            var prefs = FolderPreferences(tree);
            var edit = prefs.Edit()!;
            foreach (string id in verified) edit.Remove(FlagPrefix + id);
            if (!edit.Commit())
                throw new IOException("The confirmed file list could not be saved.");
            pending.Edit()!.Clear()!.Apply();
            if (Equals(tree, folderTree))
            {
                folderMarked = ReadFolderMarks(prefs);
                folderNotice = $"Confirmed in system trash: {verified.Count} of {selected}.";
                if (selected > verified.Count)
                    folderNotice += $" Kept flags for {selected - verified.Count} unavailable, unsubmitted, or unverified files.";
                RefreshFolder();
            }
        }
        catch (Exception ex)
        {
            folderNotice = $"Could not confirm the trash result. Unconfirmed flags are retained. {ex.Message}";
        }
        finally
        {
            folderVerifying = folderTrashBusy = false;
            UpdateFolderRows();
        }
    }
}
