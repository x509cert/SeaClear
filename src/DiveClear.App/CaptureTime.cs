using System.Globalization;

namespace DiveClear.App;

/// <summary>When a photo or video was captured, and whether the clock time is known to be UTC or only probably UTC.</summary>
internal readonly record struct CaptureTime(DateTime Value, bool IsUtc)
{
    internal const string TakenPrefix = "Taken ";
    internal const string Unknown = "Date unknown";

    public override string ToString()
    {
        string text = TakenPrefix + Value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        return IsUtc ? text + " UTC" : text + " UTC (probable)";
    }

    internal static string Describe(CaptureTime? time) => time?.ToString() ?? Unknown;

    internal static bool IsLabel(string part) => part == Unknown || part.StartsWith(TakenPrefix, StringComparison.Ordinal);

    /// <summary>MP4 and QuickTime store creation_time in UTC; unset clocks read as 1904 or 1970.</summary>
    internal static CaptureTime? FromVideoTag(string? text) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
            && parsed.UtcDateTime.Year > 1970
            ? new CaptureTime(parsed.UtcDateTime, true) : null;

    /// <summary>EXIF dates are camera clock time; an EXIF offset tag converts them to UTC, otherwise the clock is assumed to be UTC.</summary>
    internal static CaptureTime? FromExif(string? date, string? offset)
    {
        if (!DateTime.TryParseExact(date?.Trim('\0', ' '), "yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var local))
            return null;
        if (TryParseOffset(offset, out var span))
            return new CaptureTime(new DateTimeOffset(local, span).UtcDateTime, true);
        return new CaptureTime(local, false);
    }

    private static bool TryParseOffset(string? text, out TimeSpan offset)
    {
        offset = default;
        text = text?.Trim('\0', ' ');
        if (text is not { Length: 6 } || text[0] is not ('+' or '-') || text[3] != ':'
            || !int.TryParse(text.AsSpan(1, 2), NumberStyles.None, CultureInfo.InvariantCulture, out int hours)
            || !int.TryParse(text.AsSpan(4, 2), NumberStyles.None, CultureInfo.InvariantCulture, out int minutes)
            || minutes >= 60 || hours * 60 + minutes > 14 * 60)
            return false;
        offset = new TimeSpan(hours, minutes, 0);
        if (text[0] == '-')
            offset = -offset;
        return true;
    }
}
