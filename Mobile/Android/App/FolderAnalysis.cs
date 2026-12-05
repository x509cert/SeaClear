using System.Globalization;
using System.Runtime.CompilerServices;
using Android.Graphics;
using Android.Media;
using Android.OS;
using Android.Widget;
using DiveClear.Core;
using Uri = Android.Net.Uri;

namespace SeaClear.Pocket;

public partial class MainActivity
{
    private async Task AnalyzeFolderPhotos(CancellationToken token)
    {
        var photos = folderItems.Where(i => !i.IsVideo).ToArray();
        if (!folderProviderLoading && photos.Any(i => !i.MetadataChecked))
        {
            folderProgress = "Reading capture dates…";
            UpdateFolderRows();
            foreach (var batch in photos.Where(i => !i.MetadataChecked).Chunk(16))
            {
                var dates = await Task.Run(() => batch.Select(item =>
                {
                    token.ThrowIfCancellationRequested();
                    return ReadFolderCapture(item.Uri);
                }).ToArray(), token);
                token.ThrowIfCancellationRequested();
                for (int i = 0; i < batch.Length; i++)
                {
                    batch[i].Capture = dates[i];
                    batch[i].MetadataChecked = true;
                }
            }
            GroupFolderBursts();
            folderGroupsKnown = true;
            RefreshFolderBurstStrip();
        }
        foreach (var item in folderItems.Where(i => i.IsVideo && !i.ClipChecked))
        {
            if (!folderVisible) return;
            var reason = await Task.Run(() =>
            {
                try
                {
                    PocketVideo.CheckSupported(this, item.Uri);
                    return (string?)null;
                }
                catch (Exception ex) when (!token.IsCancellationRequested && ex is not OutOfMemoryException)
                {
                    return ex.Message;
                }
            }, token);
            token.ThrowIfCancellationRequested();
            item.UnsupportedReason = reason;
            item.ClipChecked = true;
            if (reason is not null) UpdateFolderRows(false);
        }
        int checkedPhotos = photos.Count(i => i.BlurChecked);
        foreach (var batch in photos.Where(i => !i.BlurChecked).Chunk(4))
        {
            if (!folderVisible) return;
            folderProgress = $"Checking photo sharpness: {checkedPhotos} of {photos.Length}…";
            UpdateFolderRows(false);
            var results = await Task.Run(() => batch.Select(item =>
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var frame = PhotoCodec.Read(this, item.Uri, 800);
                    return (bool?)PhotoBlurDetector.Analyze(frame.Pixels, frame.Width, frame.Height,
                        cancellationToken: token).IsBlurry;
                }
                catch (Exception) when (!token.IsCancellationRequested) { return null; }
            }).ToArray(), token);
            token.ThrowIfCancellationRequested();
            for (int i = 0; i < batch.Length; i++)
            {
                batch[i].BlurChecked = true;
                batch[i].Blurry = results[i];
                if (results[i] == true) folderBlurry++;
            }
            checkedPhotos += batch.Length;
            if (folderFilter == FolderFilter.Blurry && results.Contains(true)) UpdateFolderRows();
        }
    }

    private (DateTime Value, bool Utc)? ReadFolderCapture(Uri uri)
    {
        try
        {
            using var stream = ContentResolver!.OpenInputStream(uri);
            if (stream is null) return null;
            using var exif = new ExifInterface(stream);
            foreach (var (dateTag, offsetTag) in CaptureTags)
            {
                if (!DateTime.TryParseExact(exif.GetAttribute(dateTag)?.Trim(' ', '\0'), "yyyy:MM:dd HH:mm:ss",
                        CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
                    continue;
                string? offset = exif.GetAttribute(offsetTag)?.Trim(' ', '\0');
                if (offset is { Length: 6 } && offset[0] is '+' or '-' && offset[3] == ':'
                    && int.TryParse(offset.AsSpan(1, 2), NumberStyles.None, CultureInfo.InvariantCulture, out int hours)
                    && int.TryParse(offset.AsSpan(4, 2), NumberStyles.None, CultureInfo.InvariantCulture, out int minutes)
                    && minutes < 60 && 60 * hours + minutes <= 14 * 60)
                {
                    var span = new TimeSpan(hours, minutes, 0);
                    return (new DateTimeOffset(time, offset[0] == '-' ? -span : span).UtcDateTime, true);
                }
                return (time, false);
            }
        }
        catch (Exception) { /* An unreadable or undated photo is a burst boundary. */ }
        return null;
    }

    private static readonly (string, string)[] CaptureTags =
        [("DateTimeOriginal", "OffsetTimeOriginal"), ("DateTimeDigitized", "OffsetTimeDigitized"), ("DateTime", "OffsetTime")];

    private void GroupFolderBursts()
    {
        int start = 0;
        for (int end = 1; end <= folderItems.Count; end++)
        {
            if (end < folderItems.Count && folderItems[end - 1].Capture is { } a && folderItems[end].Capture is { } b
                && BurstTiming.AreNeighbors(a.Value, a.Utc, b.Value, b.Utc))
                continue;
            if (end - start > 1)
            {
                var group = folderItems.GetRange(start, end - start);
                foreach (var item in group) item.Burst = group;
            }
            start = end;
        }
    }

    private const int ThumbEdge = 128, ThumbCapacity = 64;
    private readonly SemaphoreSlim folderThumbSlots = new(2);
    private readonly ConditionalWeakTable<ImageView, ThumbBinding> folderBindings = new();
    private readonly Dictionary<string, LinkedListNode<(string Key, Bitmap Image)>> folderThumbnails = new(StringComparer.Ordinal);
    private readonly LinkedList<(string Key, Bitmap Image)> folderThumbLru = new();
    private CancellationTokenSource? folderThumbLifetime = new();

    private sealed class ThumbBinding
    {
        internal string? Key;
        internal CancellationTokenSource? Request, Lifetime;
    }

    private void StartFolderThumbnails()
    {
        if (folderThumbLifetime is not null) return;
        folderThumbLifetime = new CancellationTokenSource();
        if (folderVisible) folderAdapter?.NotifyDataSetChanged();
        else RefreshFolderBurstStrip();
    }

    private void StopFolderThumbnails()
    {
        folderThumbLifetime?.Cancel();
        folderThumbLifetime?.Dispose();
        folderThumbLifetime = null;
    }

    private void ClearFolderThumbnails()
    {
        folderThumbnails.Clear();
        folderThumbLru.Clear();
    }

    private async void BindFolderThumbnail(ImageView view, PocketItem item)
    {
        string key = item.Uri.ToString()!;
        var lifetime = folderThumbLifetime;
        if (lifetime is null) return;
        var binding = folderBindings.GetOrCreateValue(view);
        if (binding.Key == key && ReferenceEquals(binding.Lifetime, lifetime)) return;
        binding.Request?.Cancel();
        binding.Key = key;
        binding.Lifetime = lifetime;
        view.SetImageDrawable(null);
        if (folderThumbnails.TryGetValue(key, out var hit))
        {
            folderThumbLru.Remove(hit);
            folderThumbLru.AddFirst(hit);
            view.SetImageBitmap(hit.Value.Image);
            return;
        }

        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        binding.Request = request;
        bool acquired = false;
        Bitmap? image = null;
        try
        {
            var token = request.Token;
            await folderThumbSlots.WaitAsync(token);
            acquired = true;
            image = await Task.Run(() =>
            {
                using var signal = new CancellationSignal();
                using var registration = token.Register(signal.Cancel);
                try { return ContentResolver!.LoadThumbnail(item.Uri, new Android.Util.Size(ThumbEdge, ThumbEdge), signal); }
                catch (Exception) when (!item.IsVideo && !token.IsCancellationRequested)
                {
                    return PhotoCodec.BitmapFrom(PhotoCodec.Read(this, item.Uri, ThumbEdge));
                }
            }, token);
            token.ThrowIfCancellationRequested();
            view.SetImageBitmap(image);
            if (!folderThumbnails.ContainsKey(key))
            {
                folderThumbnails[key] = folderThumbLru.AddFirst((key, image));
                if (folderThumbLru.Count > ThumbCapacity)
                {
                    folderThumbnails.Remove(folderThumbLru.Last!.Value.Key);
                    folderThumbLru.RemoveLast();
                }
            }
            image = null; // A row or the cache still owns this bitmap.
        }
        catch (Exception) { /* Keep the filename visible if the provider has no thumbnail. */ }
        finally
        {
            image?.Dispose();
            if (acquired) folderThumbSlots.Release();
            if (ReferenceEquals(binding.Request, request)) binding.Request = null;
        }
    }
}
