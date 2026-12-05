using Android.Content;
using Android.Provider;

namespace SeaClear.Pocket;

internal static class EditedCopies
{
    private static readonly Lock StagingLock = new();
    private static string? stagingDirectory;

    internal static string NewTemporaryPath(Context context, string extension)
    {
        lock (StagingLock)
        {
            if (stagingDirectory is null)
            {
                var folder = Directory.CreateDirectory(Path.Combine(context.CacheDir!.AbsolutePath, "pocket-exports"));
                // This private directory contains only unpublished encoder and audio scratch files.
                foreach (var leftover in folder.EnumerateFiles())
                    leftover.Delete();
                stagingDirectory = folder.FullName;
            }
            return Path.Combine(stagingDirectory, Guid.NewGuid().ToString("N") + extension);
        }
    }

    internal static async Task<string> PublishAsync(Context context, string temporary, string name, string mime, CancellationToken token)
    {
        bool video = mime.StartsWith("video/", StringComparison.Ordinal);
        var resolver = context.ContentResolver!;
        string folder = video ? "Movies/SeaClear" : "Pictures/SeaClear";
        string unique = $"{Path.GetFileNameWithoutExtension(name)}-edited-{Guid.NewGuid():N}{Path.GetExtension(temporary)}";
        using var values = new ContentValues();
        values.Put("_display_name", unique);
        values.Put("mime_type", mime);
        values.Put("relative_path", folder);
        values.Put("is_pending", 1);
        var collection = video ? MediaStore.Video.Media.GetContentUri(MediaStore.VolumeExternalPrimary)
            : MediaStore.Images.Media.GetContentUri(MediaStore.VolumeExternalPrimary);
        token.ThrowIfCancellationRequested();
        using var uri = resolver.Insert(collection!, values) ?? throw new IOException("Unable to create an edited copy.");
        bool published = false;
        try
        {
            using var input = File.OpenRead(temporary);
            if (input.Length == 0)
                throw new IOException("The encoded file is empty.");
            await using (var output = resolver.OpenOutputStream(uri) ?? throw new IOException("Unable to write the edited copy."))
                await input.CopyToAsync(output, token);
            using var descriptor = resolver.OpenFileDescriptor(uri, "r");
            if (descriptor is null || descriptor.StatSize != input.Length)
                throw new IOException("The saved copy has an unexpected size.");
            token.ThrowIfCancellationRequested();
            values.Clear();
            values.Put("is_pending", 0);
            if (resolver.Update(uri, values, null, null) != 1)
                throw new IOException("The edited copy could not be published.");
            published = true;
            return folder + "/" + unique;
        }
        finally
        {
            // Only this newly inserted, unpublished output can be removed here.
            if (!published)
                resolver.Delete(uri, null, null);
        }
    }
}
