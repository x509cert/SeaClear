using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DiveClear.Core;

namespace DiveClear.App;

public sealed record PhotoFrame(byte[] Pixels, int Width, int Height, double DpiX, double DpiY)
{
    internal WriteableBitmap UpdateBitmap(WriteableBitmap? bitmap)
    {
        if (bitmap is null || bitmap.PixelWidth != Width || bitmap.PixelHeight != Height
            || bitmap.DpiX != DpiX || bitmap.DpiY != DpiY)
            bitmap = new WriteableBitmap(Width, Height, DpiX, DpiY, PixelFormats.Bgra32, null);
        bitmap.WritePixels(new Int32Rect(0, 0, Width, Height), Pixels, Width * 4, 0);
        return bitmap;
    }

    public BitmapSource ToBitmap(int rotationDegrees = 0)
    {
        if (rotationDegrees is not (0 or 90 or 180 or 270))
            throw new ArgumentOutOfRangeException(nameof(rotationDegrees));
        BitmapSource bitmap = BitmapSource.Create(Width, Height, DpiX, DpiY, PixelFormats.Bgra32, null, Pixels, Width * 4);
        if (rotationDegrees != 0)
            bitmap = new TransformedBitmap(bitmap, new RotateTransform(rotationDegrees));
        bitmap.Freeze();
        return bitmap;
    }
}

/// <summary>Capture details of a photo; null fields are unknown.</summary>
internal sealed record PhotoCaptureInfo(int? BitsPerChannel, string? WhiteBalance, bool? FlashFired, string? Software);

public static class PhotoService
{
    public const int PreviewSize = 1600;
    private const long MaximumPixels = 100_000_000;

    public static PhotoFrame Load(string path, bool preview, int maximumEdge = PreviewSize)
    {
        using var stream = File.OpenRead(path);
        var frame = OpenFrame(stream);
        return Decode(stream, frame, frame.Metadata as BitmapMetadata, preview, maximumEdge);
    }

    /// <summary>Decodes a ribbon thumbnail and reads its capture time from the same decoder, so the file is opened once.</summary>
    internal static (PhotoFrame Frame, CaptureTime? Taken) LoadThumbnail(string path, int maximumEdge)
    {
        using var stream = File.OpenRead(path);
        var frame = OpenFrame(stream);
        var metadata = frame.Metadata as BitmapMetadata;
        var taken = TryReadCaptureTime(metadata);
        return (Decode(stream, frame, metadata, true, maximumEdge), taken);
    }

    /// <summary>Decodes the editor preview and reads the header details from the same decoder, so the file is opened once.</summary>
    internal static (PhotoFrame Frame, (string Description, bool PreviouslyEditedBySeaClear, int Width, int Height) Details)
        LoadPreview(string path)
    {
        using var stream = File.OpenRead(path);
        var frame = OpenFrame(stream);
        var metadata = frame.Metadata as BitmapMetadata;
        var details = Describe(frame, metadata);
        return (Decode(stream, frame, metadata, true, PreviewSize), details);
    }

    private static BitmapFrame OpenFrame(Stream stream)
    {
        var decoder = BitmapDecoder.Create(stream,
            BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
        var frame = decoder.Frames[0];
        if ((long)frame.PixelWidth * frame.PixelHeight > MaximumPixels)
            throw new InvalidDataException("This image exceeds the 100-megapixel limit.");
        return frame;
    }

    private static PhotoFrame Decode(Stream stream, BitmapFrame frame, BitmapMetadata? metadata, bool preview, int maximumEdge)
    {
        int orientation = ReadOrientation(metadata);
        BitmapSource bitmap;
        if (preview && Math.Max(frame.PixelWidth, frame.PixelHeight) > maximumEdge)
        {
            stream.Position = 0;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            image.StreamSource = stream;
            if (frame.PixelWidth >= frame.PixelHeight)
                image.DecodePixelWidth = maximumEdge;
            else
                image.DecodePixelHeight = maximumEdge;
            image.EndInit();
            bitmap = image;
        }
        else
        {
            bitmap = frame;
        }
        if (frame.ColorContexts is { Count: > 0 } contexts)
            bitmap = new ColorConvertedBitmap(bitmap, contexts[0], new ColorContext(PixelFormats.Bgra32), PixelFormats.Bgra32);
        bitmap = Orient(bitmap, orientation);
        var converted = new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
        // CopyPixels overwrites every byte, so zeroing the buffer first is wasted work.
        byte[] pixels = GC.AllocateUninitializedArray<byte>(checked(converted.PixelWidth * converted.PixelHeight * 4));
        converted.CopyPixels(pixels, converted.PixelWidth * 4, 0);
        return new(pixels, converted.PixelWidth, converted.PixelHeight,
            converted.DpiX > 0 ? converted.DpiX : 96, converted.DpiY > 0 ? converted.DpiY : 96);
    }

    public static PhotoFrame Correct(PhotoFrame frame, CorrectionSettings settings, CancellationToken token = default)
        => frame with { Pixels = ColorProcessor.Process(frame.Pixels, frame.Width, frame.Height, settings, token) };

    internal static PhotoFrame CorrectInto(PhotoFrame frame, byte[] destination, CorrectionSettings settings,
        CancellationToken token = default)
    {
        ColorProcessor.ProcessInto(frame.Pixels, destination, frame.Width, frame.Height, settings, token);
        return frame with { Pixels = destination };
    }

    public static string ReadMetadata(string path) => ReadDetails(path).Description;

    internal static (string Description, bool PreviouslyEditedBySeaClear, int Width, int Height) ReadDetails(string path)
    {
        using var stream = File.OpenRead(path);
        var decoder = BitmapDecoder.Create(stream,
            BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
        var frame = decoder.Frames[0];
        return Describe(frame, frame.Metadata as BitmapMetadata);
    }

    private static (string Description, bool PreviouslyEditedBySeaClear, int Width, int Height) Describe(
        BitmapFrame frame, BitmapMetadata? metadata)
    {
        int orientation = ReadOrientation(metadata);
        var (width, height) = orientation >= 5
            ? (frame.PixelHeight, frame.PixelWidth) : (frame.PixelWidth, frame.PixelHeight);
        var parts = new List<string> { $"{width:N0} x {height:N0}", $"{frame.Format.BitsPerPixel}-bit" };
        parts.Add(CaptureTime.Describe(TryReadCaptureTime(metadata)));
        if (metadata is not null)
        {
            try
            {
                string camera = $"{metadata.CameraManufacturer} {metadata.CameraModel}".Trim();
                if (camera.Length > 0)
                    parts.Add(camera);
                foreach (var (tag, label, rational) in new[]
                {
                    (33434, "Exposure", true), (33437, "Aperture", true),
                    (34855, "ISO", false), (37386, "Focal length", true)
                })
                {
                    object? value = null;
                    foreach (string prefix in new[] { "/app1/ifd/exif", "/ifd/exif" })
                    {
                        string query = $"{prefix}/{{ushort={tag}}}";
                        if (metadata.ContainsQuery(query))
                            value = metadata.GetQuery(query);
                        if (value is not null)
                            break;
                    }
                    if (rational && value is ulong packed && (packed >> 32) != 0)
                    {
                        double number = (uint)packed / (double)(packed >> 32);
                        parts.Add(tag switch
                        {
                            33434 => number is > 0 and < 1 ? $"1/{1 / number:0.#} s" : $"{number:0.###} s",
                            33437 => $"f/{number:0.#}",
                            _ => $"{number:0.#} mm"
                        });
                    }
                    else if (!rational && value is ushort iso)
                        parts.Add($"{label} {iso}");
                }
            }
            catch (Exception ex) when (ex is NotSupportedException or ArgumentException or FormatException or InvalidOperationException
                or System.Runtime.InteropServices.COMException)
            {
                // Optional EXIF fields must not prevent opening an otherwise decodable photo.
            }
        }
        return (string.Join(" | ", parts), ExportMetadata.ReadPhotoAttribution(metadata), width, height);
    }

    /// <summary>Capture details for describing the source to an LLM. Location and GPS tags are never read.</summary>
    internal static PhotoCaptureInfo ReadCaptureInfo(string path)
    {
        using var stream = File.OpenRead(path);
        var decoder = BitmapDecoder.Create(stream,
            BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
        var frame = decoder.Frames[0];
        int? bits = null;
        string? whiteBalance = null, software = null;
        bool? flashFired = null;
        try
        {
            var masks = frame.Format.Masks;
            if (masks.Count > 0)
                bits = masks[0].Mask.Sum(value => System.Numerics.BitOperations.PopCount(value));
            if (frame.Metadata is BitmapMetadata metadata)
            {
                object? Query(params string[] queries)
                {
                    foreach (string query in queries)
                    {
                        if (metadata.ContainsQuery(query) && metadata.GetQuery(query) is { } value)
                            return value;
                    }
                    return null;
                }
                if (Query("/app1/ifd/exif/{ushort=41987}", "/ifd/exif/{ushort=41987}") is ushort balance)
                    whiteBalance = balance switch { 0 => "auto", 1 => "manual", _ => null };
                if (Query("/app1/ifd/exif/{ushort=37385}", "/ifd/exif/{ushort=37385}") is ushort flash)
                    flashFired = (flash & 1) != 0;
                if (Query("/app1/ifd/{ushort=305}", "/ifd/{ushort=305}") is string name && !string.IsNullOrWhiteSpace(name))
                    software = name.Trim();
            }
        }
        catch (Exception ex) when (ex is NotSupportedException or ArgumentException or FormatException or InvalidOperationException
            or System.Runtime.InteropServices.COMException)
        {
            // Optional EXIF fields must not prevent describing an otherwise decodable photo.
        }
        return new(bits, whiteBalance, flashFired, software);
    }

    public static void Export(string sourcePath, string destinationPath, CorrectionSettings settings,
        CancellationToken token = default, int rotationDegrees = 0)
    {
        if (string.Equals(Path.GetFullPath(sourcePath), Path.GetFullPath(destinationPath), StringComparison.OrdinalIgnoreCase))
            throw new IOException("Choose a different file name to keep your original photo unchanged.");
        token.ThrowIfCancellationRequested();
        var frame = Load(sourcePath, preview: false);
        frame = Correct(frame, settings, token);
        BitmapEncoder encoder = Path.GetExtension(destinationPath).ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => new JpegBitmapEncoder { QualityLevel = 95 },
            ".png" => new PngBitmapEncoder(),
            _ => throw new NotSupportedException("Export supports JPEG (.jpg) and PNG (.png).")
        };
        encoder.Frames.Add(BitmapFrame.Create(frame.ToBitmap(rotationDegrees), null,
            ExportMetadata.CreatePhoto(encoder is JpegBitmapEncoder),
            new ReadOnlyCollection<ColorContext>([new ColorContext(PixelFormats.Bgra32)])));
        // Encode next to the destination and replace only after a successful write.
        string temporary = destinationPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
                encoder.Save(stream);
            token.ThrowIfCancellationRequested();
            File.Move(temporary, destinationPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    // Used to group bursts; an unreadable date is treated as unknown.
    internal static CaptureTime? ReadCaptureTime(string path)
    {
        using var stream = File.OpenRead(path);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
        return TryReadCaptureTime(decoder.Frames[0].Metadata as BitmapMetadata);
    }

    private static CaptureTime? TryReadCaptureTime(BitmapMetadata? metadata)
    {
        if (metadata is null)
            return null;
        try
        {
            return ReadCaptureTime(metadata);
        }
        catch (Exception ex) when (ex is NotSupportedException or ArgumentException or FormatException or InvalidOperationException
            or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }

    private static CaptureTime? ReadCaptureTime(BitmapMetadata metadata)
    {
        string? Text(string ifd, int tag)
        {
            foreach (string prefix in new[] { "/app1" + ifd, ifd })
            {
                string query = $"{prefix}/{{ushort={tag}}}";
                if (metadata.ContainsQuery(query) && metadata.GetQuery(query) is string value)
                    return value;
            }
            return null;
        }
        // DateTimeOriginal, DateTimeDigitized, then DateTime, each with its EXIF offset tag.
        foreach (var (ifd, date, offset) in new[] { ("/ifd/exif", 36867, 36881), ("/ifd/exif", 36868, 36882), ("/ifd", 306, 36880) })
        {
            if (CaptureTime.FromExif(Text(ifd, date), Text("/ifd/exif", offset)) is { } time)
                return time;
        }
        // Other containers (for example XMP) only expose the date through the shell property, already in local camera time.
        return DateTime.TryParse(metadata.DateTaken, CultureInfo.CurrentCulture, DateTimeStyles.None, out var taken)
            ? new CaptureTime(taken, false) : null;
    }

    private static int ReadOrientation(BitmapMetadata? metadata)
    {
        if (metadata is null)
            return 1;
        foreach (string query in new[] { "/app1/ifd/{ushort=274}", "/ifd/{ushort=274}" })
        {
            if (metadata.ContainsQuery(query) && metadata.GetQuery(query) is ushort value && value is >= 1 and <= 8)
                return value;
        }
        return 1;
    }

    private static BitmapSource Orient(BitmapSource bitmap, int orientation)
    {
        var matrix = orientation switch
        {
            2 => new Matrix(-1, 0, 0, 1, 0, 0),
            3 => new Matrix(-1, 0, 0, -1, 0, 0),
            4 => new Matrix(1, 0, 0, -1, 0, 0),
            5 => new Matrix(0, 1, 1, 0, 0, 0),
            6 => new Matrix(0, 1, -1, 0, 0, 0),
            7 => new Matrix(0, -1, -1, 0, 0, 0),
            8 => new Matrix(0, -1, 1, 0, 0, 0),
            _ => Matrix.Identity
        };
        return matrix.IsIdentity ? bitmap : new TransformedBitmap(bitmap, new MatrixTransform(matrix));
    }
}
