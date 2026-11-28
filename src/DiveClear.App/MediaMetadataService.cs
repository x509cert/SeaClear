using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows.Media.Imaging;

namespace DiveClear.App;

/// <summary>One metadata field: the section it belongs to, its name, and its value as text.</summary>
public sealed record MetadataEntry(string Group, string Name, string Value);

/// <summary>Reads every metadata field SeaClear can see in a photo (WIC: EXIF, GPS, XMP, IPTC, PNG text) or a video (ffprobe).</summary>
internal static class MediaMetadataService
{
    internal const string FileGroup = "File", ImageGroup = "Image", GpsGroup = "GPS";
    private const int MaximumArrayItems = 32, MaximumHexBytes = 32, MaximumTextBytes = 4096, MaximumDepth = 12;

    public static async Task<IReadOnlyList<MetadataEntry>> ReadAsync(string path, CancellationToken token = default)
    {
        var entries = new List<MetadataEntry>();
        AddFile(entries, path);
        if (VideoService.IsVideo(path))
            entries.AddRange(FromProbeJson(await VideoService.ReadAllMetadataJsonAsync(path, token)));
        else
            entries.AddRange(await Task.Run(() => ReadPhoto(path, token), token));
        return entries;
    }

    private static void AddFile(List<MetadataEntry> entries, string path)
    {
        var file = new FileInfo(path);
        entries.Add(new(FileGroup, "Name", file.Name));
        entries.Add(new(FileGroup, "Folder", file.DirectoryName ?? ""));
        entries.Add(new(FileGroup, "Size", $"{file.Length:N0} bytes ({file.Length / 1048576.0:0.0} MB)"));
        entries.Add(new(FileGroup, "Created", file.CreationTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)));
        entries.Add(new(FileGroup, "Modified", file.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)));
        if (StarStore.IsStarred(path))
            entries.Add(new(FileGroup, "SeaClear star", "Starred"));
    }

    internal static IReadOnlyList<MetadataEntry> ReadPhoto(string path, CancellationToken token = default)
    {
        using var stream = File.OpenRead(path);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.DelayCreation,
            BitmapCacheOption.None);
        var frame = decoder.Frames[0];
        var entries = new List<MetadataEntry>
        {
            new(ImageGroup, "Format", decoder.CodecInfo?.FriendlyName ?? Path.GetExtension(path)),
            new(ImageGroup, "Dimensions", $"{frame.PixelWidth:N0} x {frame.PixelHeight:N0} (as stored, before EXIF orientation)"),
            new(ImageGroup, "Pixel format", $"{frame.Format} ({frame.Format.BitsPerPixel} bits per pixel)"),
            new(ImageGroup, "Resolution", $"{frame.DpiX:0.##} x {frame.DpiY:0.##} dpi"),
            new(ImageGroup, "Frames", decoder.Frames.Count.ToString(CultureInfo.InvariantCulture)),
            new(ImageGroup, "Embedded color profiles", (frame.ColorContexts?.Count ?? 0).ToString(CultureInfo.InvariantCulture))
        };
        BitmapMetadata? metadata;
        try
        {
            metadata = frame.Metadata as BitmapMetadata;
        }
        catch (NotSupportedException)
        {
            metadata = null;
        }
        if (metadata is null)
        {
            entries.Add(new(ImageGroup, "Metadata", "This format stores no metadata."));
            return entries;
        }
        var gps = new Dictionary<int, object>();
        // TIFF frames are rooted at /ifd rather than /; keep that context for grouping.
        string root = metadata.Location is { Length: > 1 } location ? location : "";
        Walk(metadata, root, entries, gps, 0, token);
        if (GpsPosition(gps) is { } position)
            entries.Add(new(GpsGroup, "Position (decimal degrees)", position));
        return entries;
    }

    private static void Walk(BitmapMetadata metadata, string prefix, List<MetadataEntry> entries, Dictionary<int, object> gps, int depth,
        CancellationToken token)
    {
        if (depth > MaximumDepth)
            return;
        List<string> queries;
        try
        {
            queries = metadata.ToList();
        }
        catch (Exception ex) when (IsMetadataError(ex))
        {
            return;
        }
        foreach (string query in queries)
        {
            token.ThrowIfCancellationRequested();
            string full = prefix + query;
            object? value;
            try
            {
                value = metadata.GetQuery(query);
            }
            catch (Exception ex) when (IsMetadataError(ex))
            {
                entries.Add(new(Group(full), Name(full), $"(unreadable: {ex.Message})"));
                continue;
            }
            if (value is BitmapMetadata child)
            {
                Walk(child, full, entries, gps, depth + 1, token);
                continue;
            }
            string group = Group(full);
            if (group == GpsGroup && Tag(full) is { } gpsTag && value is not null)
                gps[gpsTag] = value;
            entries.Add(new(group, Name(full), Format(value)));
        }
    }

    private static bool IsMetadataError(Exception ex) => ex is NotSupportedException or ArgumentException or FormatException
        or InvalidOperationException or IOException or System.Runtime.InteropServices.COMException;

    private static string Group(string query)
    {
        // WIC enumerates IFD pointers numerically (/app1/{ushort=0}/{ushort=34853}); written queries use names (/app1/ifd/gps).
        // The innermost container decides the group; the last segment is the field itself.
        string group = "Other metadata";
        string[] segments = query.ToLowerInvariant().Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < segments.Length - 1; i++)
        {
            string previous = i > 0 ? segments[i - 1] : "";
            group = segments[i] switch
            {
                "app0" => "JFIF",
                "ifd" => "EXIF image (IFD0)",
                "{ushort=0}" when previous == "app1" => "EXIF image (IFD0)",
                "thumb" => "EXIF thumbnail",
                "{ushort=1}" when previous == "app1" => "EXIF thumbnail",
                "exif" or "{ushort=34665}" => "EXIF",
                "gps" or "{ushort=34853}" => GpsGroup,
                "interop" or "{ushort=40965}" => "EXIF interoperability",
                "xmp" or "{ushort=700}" => "XMP",
                "app13" or "irb" or "8bimiptc" or "iptc" or "{ushort=33723}" => "IPTC / Photoshop",
                "luminance" or "chrominance" => "JPEG quantization tables",
                "text" or "itxt" or "ztxt" => "PNG text",
                _ => group
            };
        }
        return group;
    }

    private static int? Tag(string query)
    {
        int start = query.LastIndexOf("/{ushort=", StringComparison.OrdinalIgnoreCase);
        if (start < 0 || !query.EndsWith('}'))
            return null;
        start += "/{ushort=".Length;
        return int.TryParse(query.AsSpan(start, query.Length - start - 1), NumberStyles.None, CultureInfo.InvariantCulture, out int tag)
            ? tag : null;
    }

    private static string Name(string query)
    {
        if (Tag(query) is { } tag)
        {
            var names = Group(query) switch
            {
                GpsGroup => GpsTags,
                "EXIF interoperability" => InteropTags,
                "JFIF" => JfifTags,
                _ => ExifTags
            };
            return names.TryGetValue(tag, out string? name) ? name : $"Tag 0x{tag:X4}";
        }
        int slash = query.LastIndexOf('/');
        string last = slash >= 0 ? query[(slash + 1)..] : query;
        // Nested XMP structures and arrays name their items by index or field; keep the parent for context.
        if (last.StartsWith('{') && slash > 0)
        {
            int parent = query.LastIndexOf('/', slash - 1);
            last = query[(parent + 1)..slash] + " " + last;
        }
        return last;
    }

    internal static string Format(object? value) => value switch
    {
        null => "",
        string text => text.Trim('\0', ' '),
        BitmapMetadataBlob blob => Bytes(blob.GetBlobValue()),
        byte[] bytes => Bytes(bytes),
        ulong packed => Rational(packed & 0xFFFFFFFF, packed >> 32, packed),
        long packed => Rational((int)(packed & 0xFFFFFFFF), (int)(packed >> 32), packed),
        Array array => Join(array),
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? ""
    };

    private static string Rational(double numerator, double denominator, object raw)
    {
        if (denominator == 0)
            return Convert.ToString(raw, CultureInfo.InvariantCulture) ?? "";
        if (denominator == 1)
            return numerator.ToString(CultureInfo.InvariantCulture);
        return string.Create(CultureInfo.InvariantCulture, $"{numerator}/{denominator} ({numerator / denominator:0.######})");
    }

    private static string Join(Array array)
    {
        if (array is byte[] bytes)
            return Bytes(bytes);
        var items = array.Cast<object?>().Take(MaximumArrayItems).Select(Format);
        string text = string.Join(", ", items);
        return array.Length > MaximumArrayItems ? $"{text}, ... ({array.Length} values)" : text;
    }

    private static string Bytes(byte[] bytes)
    {
        if (bytes.Length == 0)
            return "(empty)";
        if (bytes.Length <= MaximumTextBytes && bytes.All(b => b is 0 or 9 or 10 or 13 or (>= 32 and < 127)))
        {
            string text = Encoding.ASCII.GetString(bytes).Replace('\0', ' ').Trim();
            if (text.Length > 0)
                return text;
        }
        string hex = Convert.ToHexString(bytes, 0, Math.Min(bytes.Length, MaximumHexBytes));
        var spaced = new StringBuilder();
        for (int i = 0; i < hex.Length; i += 2)
            spaced.Append(i > 0 ? " " : "").Append(hex, i, 2);
        return bytes.Length > MaximumHexBytes ? $"{spaced} ... ({bytes.Length:N0} bytes)" : $"{spaced} ({bytes.Length:N0} bytes)";
    }

    private static string? GpsPosition(Dictionary<int, object> gps)
    {
        double? latitude = Degrees(gps, 2, 1, "S"), longitude = Degrees(gps, 4, 3, "W");
        return latitude is { } lat && longitude is { } lon
            ? string.Create(CultureInfo.InvariantCulture, $"{lat:0.000000}, {lon:0.000000}") : null;
    }

    private static double? Degrees(Dictionary<int, object> gps, int valueTag, int referenceTag, string negative)
    {
        if (!gps.TryGetValue(valueTag, out object? value) || value is not ulong[] { Length: 3 } parts)
            return null;
        double total = 0, scale = 1;
        foreach (ulong part in parts)
        {
            ulong denominator = part >> 32;
            if (denominator == 0)
                return null;
            total += (part & 0xFFFFFFFF) / (double)denominator / scale;
            scale *= 60;
        }
        return gps.TryGetValue(referenceTag, out object? reference) && reference is string text
            && text.Trim('\0', ' ').Equals(negative, StringComparison.OrdinalIgnoreCase) ? -total : total;
    }

    /// <summary>Flattens ffprobe's JSON: the container, each stream, and each chapter become groups; nested objects prefix their names.</summary>
    internal static IReadOnlyList<MetadataEntry> FromProbeJson(string json)
    {
        var entries = new List<MetadataEntry>();
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.TryGetProperty("format", out var format))
            Flatten(entries, "Container", "", format);
        if (root.TryGetProperty("streams", out var streams))
        {
            foreach (var stream in streams.EnumerateArray())
            {
                string index = stream.TryGetProperty("index", out var number) ? number.ToString() : "?";
                string kind = stream.TryGetProperty("codec_type", out var type) ? type.ToString() : "stream";
                Flatten(entries, $"Stream {index} ({kind})", "", stream);
            }
        }
        if (root.TryGetProperty("chapters", out var chapters))
        {
            int chapter = 0;
            foreach (var item in chapters.EnumerateArray())
                Flatten(entries, $"Chapter {++chapter}", "", item);
        }
        return entries;
    }

    private static void Flatten(List<MetadataEntry> entries, string group, string prefix, JsonElement element)
    {
        foreach (var property in element.EnumerateObject())
        {
            string name = prefix + property.Name;
            switch (property.Value.ValueKind)
            {
                case JsonValueKind.Object:
                    Flatten(entries, group, name + " / ", property.Value);
                    break;
                case JsonValueKind.Array:
                    int i = 0;
                    foreach (var item in property.Value.EnumerateArray())
                    {
                        string itemName = $"{name} [{i++}]";
                        if (item.ValueKind == JsonValueKind.Object)
                            Flatten(entries, group, itemName + " / ", item);
                        else
                            entries.Add(new(group, itemName, item.ToString()));
                    }
                    break;
                default:
                    entries.Add(new(group, name, property.Value.ToString()));
                    break;
            }
        }
    }

    private static readonly Dictionary<int, string> ExifTags = new()
    {
        [0x0100] = "ImageWidth",
        [0x0101] = "ImageLength",
        [0x0102] = "BitsPerSample",
        [0x0103] = "Compression",
        [0x0106] = "PhotometricInterpretation",
        [0x010E] = "ImageDescription",
        [0x010F] = "Make",
        [0x0110] = "Model",
        [0x0112] = "Orientation",
        [0x0115] = "SamplesPerPixel",
        [0x011A] = "XResolution",
        [0x011B] = "YResolution",
        [0x011C] = "PlanarConfiguration",
        [0x0128] = "ResolutionUnit",
        [0x0131] = "Software",
        [0x0132] = "DateTime",
        [0x013B] = "Artist",
        [0x013E] = "WhitePoint",
        [0x013F] = "PrimaryChromaticities",
        [0x0201] = "JPEGInterchangeFormat",
        [0x0202] = "JPEGInterchangeFormatLength",
        [0x0211] = "YCbCrCoefficients",
        [0x0213] = "YCbCrPositioning",
        [0x4746] = "Rating",
        [0x4749] = "RatingPercent",
        [0x8298] = "Copyright",
        [0x8769] = "ExifOffset",
        [0x8825] = "GPSInfoOffset",
        [0x829A] = "ExposureTime",
        [0x829D] = "FNumber",
        [0x8822] = "ExposureProgram",
        [0x8827] = "ISOSpeedRatings",
        [0x8830] = "SensitivityType",
        [0x8832] = "RecommendedExposureIndex",
        [0x9000] = "ExifVersion",
        [0x9003] = "DateTimeOriginal",
        [0x9004] = "DateTimeDigitized",
        [0x9010] = "OffsetTime",
        [0x9011] = "OffsetTimeOriginal",
        [0x9012] = "OffsetTimeDigitized",
        [0x9101] = "ComponentsConfiguration",
        [0x9102] = "CompressedBitsPerPixel",
        [0x9201] = "ShutterSpeedValue",
        [0x9202] = "ApertureValue",
        [0x9203] = "BrightnessValue",
        [0x9204] = "ExposureBiasValue",
        [0x9205] = "MaxApertureValue",
        [0x9206] = "SubjectDistance",
        [0x9207] = "MeteringMode",
        [0x9208] = "LightSource",
        [0x9209] = "Flash",
        [0x920A] = "FocalLength",
        [0x9214] = "SubjectArea",
        [0x927C] = "MakerNote",
        [0x9286] = "UserComment",
        [0x9290] = "SubSecTime",
        [0x9291] = "SubSecTimeOriginal",
        [0x9292] = "SubSecTimeDigitized",
        [0xA000] = "FlashpixVersion",
        [0xA001] = "ColorSpace",
        [0xA002] = "PixelXDimension",
        [0xA003] = "PixelYDimension",
        [0xA005] = "InteroperabilityOffset",
        [0xA20E] = "FocalPlaneXResolution",
        [0xA20F] = "FocalPlaneYResolution",
        [0xA210] = "FocalPlaneResolutionUnit",
        [0xA215] = "ExposureIndex",
        [0xA217] = "SensingMethod",
        [0xA300] = "FileSource",
        [0xA301] = "SceneType",
        [0xA302] = "CFAPattern",
        [0xA401] = "CustomRendered",
        [0xA402] = "ExposureMode",
        [0xA403] = "WhiteBalance",
        [0xA404] = "DigitalZoomRatio",
        [0xA405] = "FocalLengthIn35mmFilm",
        [0xA406] = "SceneCaptureType",
        [0xA407] = "GainControl",
        [0xA408] = "Contrast",
        [0xA409] = "Saturation",
        [0xA40A] = "Sharpness",
        [0xA40C] = "SubjectDistanceRange",
        [0xA420] = "ImageUniqueID",
        [0xA430] = "CameraOwnerName",
        [0xA431] = "BodySerialNumber",
        [0xA432] = "LensSpecification",
        [0xA433] = "LensMake",
        [0xA434] = "LensModel",
        [0xA435] = "LensSerialNumber"
    };

    private static readonly Dictionary<int, string> GpsTags = new()
    {
        [0] = "GPSVersionID",
        [1] = "GPSLatitudeRef",
        [2] = "GPSLatitude",
        [3] = "GPSLongitudeRef",
        [4] = "GPSLongitude",
        [5] = "GPSAltitudeRef",
        [6] = "GPSAltitude",
        [7] = "GPSTimeStamp",
        [8] = "GPSSatellites",
        [9] = "GPSStatus",
        [10] = "GPSMeasureMode",
        [11] = "GPSDOP",
        [12] = "GPSSpeedRef",
        [13] = "GPSSpeed",
        [14] = "GPSTrackRef",
        [15] = "GPSTrack",
        [16] = "GPSImgDirectionRef",
        [17] = "GPSImgDirection",
        [18] = "GPSMapDatum",
        [27] = "GPSProcessingMethod",
        [29] = "GPSDateStamp",
        [30] = "GPSDifferential",
        [31] = "GPSHPositioningError"
    };

    private static readonly Dictionary<int, string> InteropTags = new()
    {
        [1] = "InteroperabilityIndex",
        [2] = "InteroperabilityVersion"
    };

    private static readonly Dictionary<int, string> JfifTags = new()
    {
        [0] = "Version",
        [1] = "DensityUnits",
        [2] = "XDensity",
        [3] = "YDensity",
        [4] = "ThumbnailWidth",
        [5] = "ThumbnailHeight",
        [6] = "ThumbnailData"
    };
}
