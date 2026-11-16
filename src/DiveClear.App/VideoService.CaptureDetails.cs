using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DiveClear.App;

/// <summary>Encoding details of a video's first video stream, for describing the source to an LLM.</summary>
internal sealed record VideoCaptureDetails(string Codec, string Profile, string PixelFormat, int BitsPerChannel, long? BitRate,
    string ColorRange, string ColorSpace, string ColorPrimaries, string ColorTransfer, string Container,
    IReadOnlyList<KeyValuePair<string, string>> Tags);

public static partial class VideoService
{
    // Only device and encoder tags; location, GPS, and creation-time tags are never read.
    private static readonly HashSet<string> CaptureTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "make", "model", "software", "encoder", "firmware", "handler_name",
        "com.apple.quicktime.make", "com.apple.quicktime.model", "com.apple.quicktime.software",
        "com.android.manufacturer", "com.android.model", "com.android.version"
    };

    /// <summary>Returns null when the details cannot be read; cancellation still throws.</summary>
    internal static async Task<VideoCaptureDetails?> ProbeCaptureDetailsAsync(string path, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            using var process = Start("ffprobe",
            [
                "-v", "error", "-select_streams", "v:0", "-show_entries",
                "stream=codec_name,profile,pix_fmt,bit_rate,bits_per_raw_sample,color_range,color_space,color_primaries,color_transfer:stream_tags:format=bit_rate,format_name:format_tags",
                "-of", "json", "-i", Path.GetFullPath(path)
            ]);
            using var cancellation = token.Register(() => Stop(process));
            var errors = ReadToEndOffPoolAsync(process.StandardError);
            var output = ReadToEndOffPoolAsync(process.StandardOutput);
            try
            {
                string json = await output;
                await process.WaitForExitAsync(token);
                CheckExit(process, await errors, token);
                return ParseCaptureDetails(json);
            }
            finally { await StopAsync(process); }
        }
        catch (Exception ex) when (!token.IsCancellationRequested && ex is IOException or InvalidDataException or JsonException
            or InvalidOperationException or KeyNotFoundException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    internal static VideoCaptureDetails? ParseCaptureDetails(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (!root.TryGetProperty("streams", out var streams) || streams.GetArrayLength() == 0)
            return null;
        var stream = streams[0];
        root.TryGetProperty("format", out var format);
        string pixelFormat = Text(stream, "pix_fmt");
        int bits = int.TryParse(Text(stream, "bits_per_raw_sample"), NumberStyles.None, CultureInfo.InvariantCulture, out int raw)
            && raw is >= 1 and <= 32 ? raw : BitsPerChannel(pixelFormat);
        long? bitRate = long.TryParse(Text(stream, "bit_rate"), NumberStyles.None, CultureInfo.InvariantCulture, out long rate) && rate > 0
            ? rate
            : format.ValueKind == JsonValueKind.Object
                && long.TryParse(Text(format, "bit_rate"), NumberStyles.None, CultureInfo.InvariantCulture, out rate) && rate > 0
                ? rate : null;
        var tags = new List<KeyValuePair<string, string>>();
        foreach (var owner in new[] { stream, format })
        {
            if (owner.ValueKind != JsonValueKind.Object || !owner.TryGetProperty("tags", out var values)
                || values.ValueKind != JsonValueKind.Object)
                continue;
            foreach (var tag in values.EnumerateObject())
            {
                string value = tag.Value.ToString().Trim();
                if (CaptureTags.Contains(tag.Name) && value.Length > 0 && !tags.Any(existing =>
                    existing.Key.Equals(tag.Name, StringComparison.OrdinalIgnoreCase) && existing.Value == value))
                    tags.Add(new(tag.Name.ToLowerInvariant(), value));
            }
        }
        return new(Text(stream, "codec_name"), Text(stream, "profile"), pixelFormat, bits, bitRate,
            Text(stream, "color_range"), Text(stream, "color_space"), Text(stream, "color_primaries"), Text(stream, "color_transfer"),
            format.ValueKind == JsonValueKind.Object ? Text(format, "format_name") : "", tags);
    }

    // FFmpeg names deep formats by their bits per component (yuv420p10le, p010le) or per pixel (rgb48le, rgba64le).
    internal static int BitsPerChannel(string pixelFormat)
    {
        var match = Regex.Match(pixelFormat, @"(\d+)(?:le|be)$", RegexOptions.CultureInvariant);
        if (!match.Success || !int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int bits))
            return 8;
        return bits switch
        {
            >= 9 and <= 16 => bits,
            48 or 64 => 16,
            _ => 8
        };
    }
}
