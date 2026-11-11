using System.Windows.Media.Imaging;

namespace DiveClear.App;

internal static class ExportMetadata
{
    private static readonly string Software = $"SeaClear {typeof(ExportMetadata).Assembly.GetName().Version!.ToString(3)}";

    internal static string CreateComment() => $"Edited by {Software}; exported UTC {DateTime.UtcNow:O}";

    internal static bool IsSeaClearEdit(string? comment, string? software = null)
        => HasPrefix(comment, "Edited by SeaClear") || HasPrefix(software, "SeaClear");

    private static bool HasPrefix(string? text, string prefix)
    {
        text = text?.Trim();
        return text?.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) == true
            && (text.Length == prefix.Length || char.IsWhiteSpace(text[prefix.Length]) || text[prefix.Length] == ';');
    }

    internal static bool ReadPhotoAttribution(BitmapMetadata? metadata)
    {
        if (metadata is null)
            return false;
        try
        {
            if (metadata.Format != "png")
                return IsSeaClearEdit(metadata.Comment, metadata.ApplicationName);
            foreach (string query in metadata)
                if (query.EndsWith("tEXt", StringComparison.Ordinal)
                    && IsSeaClearEdit(metadata.GetQuery($"{query}/{{str=Comment}}") as string,
                        metadata.GetQuery($"{query}/{{str=Software}}") as string))
                    return true;
        }
        catch (Exception ex) when (ex is NotSupportedException or ArgumentException or FormatException or InvalidOperationException
            or System.Runtime.InteropServices.COMException)
        {
            // Optional attribution must not prevent opening a decodable photo.
        }
        return false;
    }

    internal static BitmapMetadata CreatePhoto(bool jpeg)
    {
        string comment = CreateComment();
        if (jpeg)
            return new BitmapMetadata("jpg") { ApplicationName = Software, Comment = comment };
        var metadata = new BitmapMetadata("png");
        // Unindexed PNG text queries overwrite the same chunk instead of adding another.
        metadata.SetQuery("/[0]tEXt/{str=Software}", Software);
        metadata.SetQuery("/[1]tEXt/{str=Comment}", comment);
        return metadata;
    }
}
