using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace DiveClear.App;

internal sealed record MarineLifeItem(string Name, IReadOnlyList<Rect> Bounds, int HeadingLine);

internal static class MarineLifeResponse
{
    private static readonly Regex Heading = new(@"^(#{1,6})\s+(.+)$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex Item = new(@"^(?:[-+*]|(?<number>[0-9]{1,9})[.)])\s+(?<text>.+)$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex InlineMarkup = new(
        @"\*\*(?<bold>.+?)\*\*|__(?<bold>.+?)__|`(?<code>[^`]+)`|\*(?<italic>[^*]+)\*|_(?<italic>[^_]+)_",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex BoxField = new(@"\bbounding\s+box(?:es)?(?:\s*\((?<unit>[^)]*)\))?\s*:\s*(?<rest>.*)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex BoxValues = new(@"\[(?<values>[^\]\r\n]*)\]",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex PixelUnit = new(@"\b(?:pixels?|px)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex IdentificationField = new(@"\b(?:position|confidence|scientific name|bounding box(?:es)?)(?:\s*\([^)]*\))?\s*:",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal static IReadOnlyList<MarineLifeItem> ParseItems(string response)
    {
        var items = new List<MarineLifeItem>();
        string? name = null;
        int headingLine = -1;
        var body = new List<string>();
        bool code = false;
        string[] lines = response.ReplaceLineEndings("\n").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (line.StartsWith("```", StringComparison.Ordinal))
            {
                code = !code;
                continue;
            }
            if (code)
                continue;
            if (Heading.Match(line) is { Success: true } heading)
            {
                string title = PlainText(heading.Groups[2].Value).Trim().TrimEnd(':');
                if (IsFieldHeading(title))
                {
                    body.Add(title + ":");
                    continue;
                }
                Finish();
                name = IsNarrativeHeading(title) ? null : title;
                headingLine = i;
            }
            else
                body.Add(PlainText(line));
        }
        Finish();
        return items;

        void Finish()
        {
            string text = string.Join("\n", body);
            var field = IdentificationField.Match(text);
            if (field.Success && (name is not null || headingLine < 0))
            {
                string label = name ?? text[..field.Index].Trim().Trim('-', '.', ':').Trim();
                if (label.Length > 0)
                {
                    items.Add(new MarineLifeItem(label, ParseBounds(body), headingLine));
                }
            }
            body.Clear();
        }
    }

    private static IReadOnlyList<Rect> ParseBounds(IEnumerable<string> lines)
    {
        var bounds = new List<Rect>();
        bool inBoxes = false;
        foreach (string line in lines)
        {
            string coordinates = line;
            var field = BoxField.Match(line);
            if (field.Success)
            {
                inBoxes = field.Groups["unit"].Value.Trim().ToLowerInvariant() is "" or "%" or "percent" or "percentage" or "percentages";
                coordinates = field.Groups["rest"].Value;
            }
            else if (IdentificationField.IsMatch(line) || (line.Length > 0 && !BoxValues.IsMatch(line)))
                inBoxes = false;
            if (!inBoxes || PixelUnit.IsMatch(coordinates))
                continue;
            foreach (Match box in BoxValues.Matches(coordinates))
            {
                string[] values = box.Groups["values"].Value.Split(',');
                var numbers = new double[4];
                if (values.Length == 4 && values.Select((value, index) =>
                    double.TryParse(value.Trim().TrimEnd('%'), System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out numbers[index])
                    && double.IsFinite(numbers[index]) && numbers[index] is >= 0 and <= 100).All(valid => valid)
                    && numbers[0] < numbers[2] && numbers[1] < numbers[3])
                    bounds.Add(new Rect(numbers[0] / 100, numbers[1] / 100, (numbers[2] - numbers[0]) / 100, (numbers[3] - numbers[1]) / 100));
            }
        }
        return bounds;
    }

    internal static Rect MapBounds(Rect bounds, double width, double height, double imageWidth, double imageHeight)
    {
        if (width <= 0 || height <= 0 || imageWidth <= 0 || imageHeight <= 0)
            return Rect.Empty;
        double scale = Math.Min(width / imageWidth, height / imageHeight);
        double shownWidth = imageWidth * scale, shownHeight = imageHeight * scale;
        return new Rect((width - shownWidth) / 2 + bounds.X * shownWidth, (height - shownHeight) / 2 + bounds.Y * shownHeight,
            bounds.Width * shownWidth, bounds.Height * shownHeight);
    }

    private static string PlainText(string text) => InlineMarkup.Replace(text, match =>
        match.Groups["bold"].Success ? match.Groups["bold"].Value
            : match.Groups["italic"].Success ? match.Groups["italic"].Value : match.Groups["code"].Value);

    private static bool IsFieldHeading(string title) => BoxField.Match(title + ":") is { Success: true, Index: 0 } || title.ToLowerInvariant() is
        "position" or "confidence" or "scientific name" or "common name"
        or "supporting features" or "visible features" or "look-alikes" or "behavior" or "diver notes";

    private static bool IsNarrativeHeading(string title) => title.ToLowerInvariant() is
        "summary" or "main subject" or "marine life" or "marine life identification" or "uncertain" or "uncertainties" or "notes";

    // Model text is never interpreted as HTML, XAML, or an external resource.
    internal static FlowDocument CreateDocument(string response, Action<MarineLifeItem>? select = null)
    {
        var items = select is null ? [] : ParseItems(response);
        var document = new FlowDocument
        {
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 14,
            Foreground = new SolidColorBrush(Color.FromRgb(232, 240, 244)),
            PagePadding = new Thickness(0),
            LineHeight = 21
        };
        string[] lines = response.ReplaceLineEndings("\n").Split('\n');
        for (int i = 0; i < lines.Length;)
        {
            string line = lines[i++].Trim();
            if (line.Length == 0 || IsDivider(line))
                continue;
            if (line.StartsWith("```", StringComparison.Ordinal))
            {
                var code = new List<string>();
                while (i < lines.Length && !lines[i].Trim().StartsWith("```", StringComparison.Ordinal))
                    code.Add(lines[i++]);
                if (i < lines.Length)
                    i++;
                document.Blocks.Add(new Paragraph(new Run(string.Join(Environment.NewLine, code)))
                {
                    FontFamily = new FontFamily("Consolas"),
                    FontSize = 12,
                    Background = new SolidColorBrush(Color.FromRgb(16, 32, 41)),
                    Padding = new Thickness(8),
                    Margin = new Thickness(0, 0, 0, 10)
                });
            }
            else if (Heading.Match(line) is { Success: true } heading)
            {
                var paragraph = Paragraph(heading.Groups[2].Value);
                paragraph.FontSize = heading.Groups[1].Length <= 2 ? 19 : 16;
                paragraph.FontWeight = FontWeights.SemiBold;
                paragraph.Foreground = new SolidColorBrush(Color.FromRgb(77, 220, 195));
                paragraph.Margin = new Thickness(0, 8, 0, 8);
                if (select is not null && items.FirstOrDefault(item => item.HeadingLine == i - 1) is { } identified)
                {
                    var inlines = paragraph.Inlines.ToArray();
                    paragraph.Inlines.Clear();
                    var link = new Hyperlink { Foreground = paragraph.Foreground };
                    link.Inlines.AddRange(inlines);
                    link.ToolTip = "Show this organism's approximate position in the image";
                    link.Click += (_, _) => select(identified);
                    paragraph.Inlines.Add(link);
                }
                document.Blocks.Add(paragraph);
            }
            else if (Item.Match(line) is { Success: true } item)
            {
                bool numbered = item.Groups["number"].Success;
                var list = new System.Windows.Documents.List
                {
                    MarkerStyle = numbered ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc,
                    StartIndex = numbered ? Math.Max(1, int.Parse(item.Groups["number"].Value, System.Globalization.CultureInfo.InvariantCulture)) : 1,
                    Padding = new Thickness(22, 0, 0, 0),
                    Margin = new Thickness(0, 0, 0, 10)
                };
                while (true)
                {
                    var paragraph = Paragraph(item.Groups["text"].Value);
                    paragraph.Margin = new Thickness(0, 0, 0, 4);
                    list.ListItems.Add(new ListItem(paragraph));
                    if (i >= lines.Length || Item.Match(lines[i].Trim()) is not { Success: true } next
                        || next.Groups["number"].Success != numbered)
                        break;
                    item = next;
                    i++;
                }
                document.Blocks.Add(list);
            }
            else
            {
                var text = new List<string> { line };
                while (i < lines.Length && lines[i].Trim() is { Length: > 0 } next
                    && !Heading.IsMatch(next) && !Item.IsMatch(next) && !IsDivider(next)
                    && !next.StartsWith("```", StringComparison.Ordinal))
                    text.Add(lines[i++].Trim());
                document.Blocks.Add(Paragraph(string.Join(Environment.NewLine, text)));
            }
        }
        return document;
    }

    private static bool IsDivider(string line) => line is "---" or "***" or "___";

    private static Paragraph Paragraph(string text)
    {
        var paragraph = new Paragraph { Margin = new Thickness(0, 0, 0, 10) };
        int start = 0;
        foreach (Match match in InlineMarkup.Matches(text))
        {
            paragraph.Inlines.Add(new Run(text[start..match.Index]));
            if (match.Groups["bold"].Success)
                paragraph.Inlines.Add(new Bold(new Run(match.Groups["bold"].Value)));
            else if (match.Groups["italic"].Success)
                paragraph.Inlines.Add(new Italic(new Run(match.Groups["italic"].Value)));
            else
                paragraph.Inlines.Add(new Run(match.Groups["code"].Value) { FontFamily = new FontFamily("Consolas") });
            start = match.Index + match.Length;
        }
        paragraph.Inlines.Add(new Run(text[start..]));
        return paragraph;
    }
}
