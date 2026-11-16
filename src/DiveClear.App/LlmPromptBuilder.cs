using System.Globalization;
using System.Text;
using DiveClear.Core;
using static System.FormattableString;

namespace DiveClear.App;

/// <summary>Statistics of one analyzed frame. <paramref name="Seconds"/> is the source time of a video frame and null for a photo.</summary>
internal sealed record LlmPromptFrame(double? Seconds, ImageStatistics Statistics, RestorationOutlook Outlook);

/// <summary>
/// A SeaClear control as the LLM prompt describes it. <paramref name="Minimum"/>, <paramref name="Maximum"/>, and
/// <paramref name="Neutral"/> mirror the matching AdjustmentControl and are null for other controls.
/// </summary>
internal sealed record PromptControl(string Label, string Key, string Range, string NoChange, string Effect,
    double? Minimum = null, double? Maximum = null, double? Neutral = null);

/// <summary>Everything the LLM prompt describes about the current photo or video.</summary>
internal sealed class LlmPromptInput
{
    public required string FileName { get; init; }
    /// <summary>The media summary SeaClear shows, such as the size and camera.</summary>
    public string MediaSummary { get; init; } = "";
    /// <summary>The source size in its displayed orientation, before SeaClear's rotation.</summary>
    public required int SourceWidth { get; init; }
    public required int SourceHeight { get; init; }
    public int RotationDegrees { get; init; }
    public VideoInfo? Video { get; init; }
    public VideoCaptureDetails? VideoDetails { get; init; }
    public PhotoCaptureInfo? PhotoDetails { get; init; }
    public bool PreviouslyEdited { get; init; }
    public bool Feet { get; init; }
    /// <summary>Frames in source order. Their statistics are measured before SeaClear's rotation.</summary>
    public required IReadOnlyList<LlmPromptFrame> Frames { get; init; }
    /// <summary>The index in <see cref="Frames"/> of the frame shown as image A.</summary>
    public int ImageFrame { get; init; }
    /// <summary>The size of the attached image A, after SeaClear's rotation.</summary>
    public required int ImageWidth { get; init; }
    public required int ImageHeight { get; init; }
    /// <summary>The correction SeaClear applies to image A.</summary>
    public required CorrectionSettings Current { get; init; }
    /// <summary>The correction applied when the file opened.</summary>
    public required CorrectionSettings Loaded { get; init; }
    public IReadOnlyList<CorrectionKeyframe> Keyframes { get; init; } = [];
}

internal abstract record PromptBlock;
internal sealed record PromptHeading(int Level, string Text) : PromptBlock;
/// <summary>Text with inline markup: `code` spans and **bold**.</summary>
internal sealed record PromptParagraph(string Text) : PromptBlock;
internal sealed record PromptList(IReadOnlyList<string> Items, bool Numbered = false) : PromptBlock;
internal sealed record PromptCode(string Text) : PromptBlock;
internal sealed record PromptTable(IReadOnlyList<string> Header, IReadOnlyList<IReadOnlyList<string>> Rows) : PromptBlock;
/// <summary>An attached image. Markdown omits it; HTML embeds it as a data URI.</summary>
internal sealed record PromptImage(string Key, string Caption) : PromptBlock;
internal sealed record PromptImageData(string MimeType, byte[] Bytes, int Width, int Height);

internal sealed class PromptDocument(IReadOnlyList<PromptBlock> blocks)
{
    private const int MaximumImageDisplayWidth = 800;

    public IReadOnlyList<PromptBlock> Blocks { get; } = blocks;

    /// <summary>Markdown with "\n" line breaks. Images are omitted.</summary>
    public string ToMarkdown()
    {
        var text = new StringBuilder();
        foreach (var block in Blocks)
        {
            if (block is PromptImage)
                continue;
            if (text.Length > 0)
                text.Append("\n\n");
            switch (block)
            {
                case PromptHeading heading:
                    text.Append('#', heading.Level).Append(' ').Append(heading.Text);
                    break;
                case PromptParagraph paragraph:
                    text.Append(paragraph.Text);
                    break;
                case PromptList list:
                    for (int i = 0; i < list.Items.Count; i++)
                        text.Append(i > 0 ? "\n" : "").Append(list.Numbered ? Invariant($"{i + 1}. ") : "- ").Append(list.Items[i]);
                    break;
                case PromptCode code:
                    text.Append("```\n").Append(code.Text).Append("\n```");
                    break;
                case PromptTable table:
                    AppendRow(table.Header);
                    text.Append('\n').Append('|');
                    foreach (var _ in table.Header)
                        text.Append(" --- |");
                    foreach (var row in table.Rows)
                    {
                        text.Append('\n');
                        AppendRow(row);
                    }
                    break;
                default:
                    throw new NotSupportedException(block.GetType().Name);
            }
        }
        return text.ToString();

        void AppendRow(IReadOnlyList<string> cells)
        {
            text.Append('|');
            foreach (string cell in cells)
                text.Append(' ').Append(cell.Replace("|", "\\|", StringComparison.Ordinal)).Append(" |");
        }
    }

    /// <summary>An ASCII-only HTML fragment. Non-ASCII characters become character references and images become data URIs.</summary>
    public string ToHtml(IReadOnlyDictionary<string, PromptImageData> images)
    {
        ArgumentNullException.ThrowIfNull(images);
        var html = new StringBuilder();
        foreach (var block in Blocks)
        {
            switch (block)
            {
                case PromptHeading heading:
                    html.Append(Invariant($"<h{heading.Level}>"));
                    AppendInline(html, heading.Text);
                    html.Append(Invariant($"</h{heading.Level}>\r\n"));
                    break;
                case PromptParagraph paragraph:
                    html.Append("<p>");
                    AppendInline(html, paragraph.Text);
                    html.Append("</p>\r\n");
                    break;
                case PromptList list:
                    html.Append(list.Numbered ? "<ol>\r\n" : "<ul>\r\n");
                    foreach (string item in list.Items)
                    {
                        html.Append("<li>");
                        AppendInline(html, item);
                        html.Append("</li>\r\n");
                    }
                    html.Append(list.Numbered ? "</ol>\r\n" : "</ul>\r\n");
                    break;
                case PromptCode code:
                    html.Append("<pre>");
                    AppendEscaped(html, code.Text);
                    html.Append("</pre>\r\n");
                    break;
                case PromptTable table:
                    html.Append("<table border=\"1\" cellpadding=\"4\" style=\"border-collapse:collapse\">\r\n");
                    AppendCells(table.Header, "th");
                    foreach (var row in table.Rows)
                        AppendCells(row, "td");
                    html.Append("</table>\r\n");
                    break;
                case PromptImage image:
                    if (!images.TryGetValue(image.Key, out var data))
                        break;
                    html.Append("<p><img src=\"data:").Append(data.MimeType).Append(";base64,").Append(Convert.ToBase64String(data.Bytes))
                        .Append(Invariant($"\" width=\"{Math.Min(data.Width, MaximumImageDisplayWidth)}\" alt=\""));
                    AppendEscaped(html, image.Caption);
                    html.Append("\"><br><i>");
                    AppendInline(html, image.Caption);
                    html.Append("</i></p>\r\n");
                    break;
                default:
                    throw new NotSupportedException(block.GetType().Name);
            }
        }
        return html.ToString();

        void AppendCells(IReadOnlyList<string> cells, string tag)
        {
            html.Append("<tr>");
            foreach (string cell in cells)
            {
                html.Append('<').Append(tag).Append('>');
                AppendInline(html, cell);
                html.Append("</").Append(tag).Append('>');
            }
            html.Append("</tr>\r\n");
        }
    }

    /// <summary>Wraps an ASCII HTML fragment in the Windows CF_HTML clipboard format, whose offsets count bytes.</summary>
    public static string ToClipboardHtml(string fragment)
    {
        ArgumentNullException.ThrowIfNull(fragment);
        if (!Ascii.IsValid(fragment))
            throw new ArgumentException("The HTML fragment must be ASCII so that character and byte offsets match.", nameof(fragment));
        const string prefix = "<html><head><meta charset=\"utf-8\"></head><body>\r\n<!--StartFragment-->";
        const string suffix = "<!--EndFragment-->\r\n</body>\r\n</html>";
        int startHtml = Header(0, 0, 0, 0).Length;
        int startFragment = startHtml + prefix.Length;
        int endFragment = startFragment + fragment.Length;
        int endHtml = endFragment + suffix.Length;
        return Header(startHtml, endHtml, startFragment, endFragment) + prefix + fragment + suffix;

        static string Header(int startHtml, int endHtml, int startFragment, int endFragment)
            => Invariant($"Version:0.9\r\nStartHTML:{startHtml:D10}\r\nEndHTML:{endHtml:D10}\r\nStartFragment:{startFragment:D10}\r\nEndFragment:{endFragment:D10}\r\n");
    }

    // `code` spans are literal; ** toggles bold outside them. An unmatched backtick is literal text.
    private static void AppendInline(StringBuilder html, string text)
    {
        bool bold = false;
        int start = 0, i = 0;
        while (i < text.Length)
        {
            int end;
            if (text[i] == '`' && (end = text.IndexOf('`', i + 1)) > i)
            {
                AppendEscaped(html, text[start..i]);
                html.Append("<code>");
                AppendEscaped(html, text[(i + 1)..end]);
                html.Append("</code>");
                i = start = end + 1;
            }
            else if (text[i] == '*' && i + 1 < text.Length && text[i + 1] == '*')
            {
                AppendEscaped(html, text[start..i]);
                html.Append(bold ? "</b>" : "<b>");
                bold = !bold;
                i = start = i + 2;
            }
            else
                i++;
        }
        AppendEscaped(html, text[start..]);
        if (bold)
            html.Append("</b>");
    }

    private static void AppendEscaped(StringBuilder html, string text)
    {
        foreach (var rune in text.EnumerateRunes())
        {
            switch (rune.Value)
            {
                case '&': html.Append("&amp;"); break;
                case '<': html.Append("&lt;"); break;
                case '>': html.Append("&gt;"); break;
                case '"': html.Append("&quot;"); break;
                case '\'': html.Append("&#39;"); break;
                case '\n' or '\r' or '\t': html.Append((char)rune.Value); break;
                case < 0x20 or 0x7F: html.Append(' '); break;
                case < 0x80: html.Append((char)rune.Value); break;
                default: html.Append(Invariant($"&#x{rune.Value:X};")); break;
            }
        }
    }
}

/// <summary>
/// Builds the color-correction prompt for an LLM: the restoration outlook first, then the attached images, the advisor's role,
/// the measured inputs, SeaClear's current state, an exact description of SeaClear's controls, and the JSON response format.
/// </summary>
internal static class LlmPromptBuilder
{
    public const int MaximumListedKeyframes = 24;

    private const double DefaultDepthMeters = 15, DefaultDistanceMeters = 2;
    private static readonly double[] PathMeters = [5, 10, 17, 25, 40, 75];

    /// <summary>SeaClear's adjustments in the order the Adjustments pane shows them.</summary>
    public static IReadOnlyList<PromptControl> Controls { get; } =
    [
        new("Depth", "depth_m", "0 to 60 m (a slider labeled in ft and m)", "none; no effect alone",
            "Shooting depth. With Subject distance and Dive light / strobe it sets the light path that scales Color recovery and Apply Red Filter."),
        new("Water type", "water_type", "Blue / open ocean (`\"blue\"`) or Green / coastal water (`\"green\"`)", "none; no effect alone",
            "Selects the blue- or green-water constants of steps 2 and 3 and the default Red source: green (70 in blue water, 30 in green)."),
        new("Red (%)", "rgb_gain.r", "0 to 200", "100", "Red gain in linear light after grading (step 7).", 0, 200, 100),
        new("Green (%)", "rgb_gain.g", "0 to 200", "100", "Green gain in linear light after grading (step 7).", 0, 200, 100),
        new("Blue (%)", "rgb_gain.b", "0 to 200", "100", "Blue gain in linear light after grading (step 7).", 0, 200, 100),
        new("Protect highlights", "protect_highlights", "a checkbox (`true` or `false`)", "`false`",
            "Rolls bright values off smoothly instead of clipping them (step 8). Auto RGB turns it on."),
        new("Red luminosity (%)", "rgb_luminosity.r", "-100 to 100", "0",
            "Red offset in linear light after gain (step 7). Small values lift shadows strongly.", -100, 100, 0),
        new("Green luminosity (%)", "rgb_luminosity.g", "-100 to 100", "0",
            "Green offset in linear light after gain (step 7).", -100, 100, 0),
        new("Blue luminosity (%)", "rgb_luminosity.b", "-100 to 100", "0",
            "Blue offset in linear light after gain (step 7).", -100, 100, 0),
        new("Color recovery (%)", "color_recovery", "0 to 100", "0",
            "Depth-based red boost with a blue (or green) cut, scaled by the light path; keeps brightness (step 3).", 0, 100, 0),
        new("Subject distance (ft or m)", "subject_distance_m", "0 to 15 m; the label shows the display unit", "none; no effect alone",
            "Water between the camera and the subject; adds to the light path.", 0, 15, 0),
        new("Dive light / strobe (%)", "dive_light", "0 to 100", "0",
            "Share of artificial light. Reduces the depth part of the light path and the Apply Red Filter strength.", 0, 100, 0),
        new("Apply Red Filter (%)", "apply_red_filter", "0 to 100", "0",
            "Rebuilds missing red from green and blue (step 2). Only raises red where it is below the estimate; the color is estimated, not recovered.",
            0, 100, 0),
        new("Red source: green (%)", "red_source_green", "0 to 100, or `null` to follow Water type", "`null`",
            "Green share of the Apply Red Filter estimate; blue supplies the rest. No effect while Apply Red Filter is 0.", 0, 100),
        new("Warmth", "warmth", "-100 to 100", "0", "Positive is warmer (red up, blue down), negative cooler; keeps brightness (step 3).", -100, 100, 0),
        new("Tint", "tint", "-100 to 100", "0", "Positive is magenta, negative green; keeps brightness (step 3).", -100, 100, 0),
        new("Saturation", "saturation", "-100 to 100", "0", "Color intensity around luma (step 5); -100 is grayscale.", -100, 100, 0),
        new("Exposure (EV)", "exposure_ev", "-3 to 3", "0", "Brightness in stops (step 6).", -3, 3, 0),
        new("Contrast", "contrast", "-100 to 100", "0", "Tonal separation around linear 0.18, mid gray (step 6).", -100, 100, 0),
        new("Haze reduction (%)", "haze_reduction", "0 to 50", "0",
            "Subtracts a blue-green veil and restretches each channel (step 4). Does not remove backscatter particles.", 0, 50, 0)
    ];

    public static PromptDocument Build(LlmPromptInput input, string? templatePath = null)
    {
        Validate(input);
        var values = new Dictionary<string, string>
        {
            ["file_name"] = Name(input.FileName),
            ["image_a_description"] = ImageDescription(input),
            ["frame_count"] = Invariant($"{input.Frames.Count}"),
            ["frame_word"] = input.Frames.Count == 1 ? "frame" : "frames",
            ["loaded_frame"] = input.Video is null ? "it" : "its first frame",
            ["gain_level_001"] = Invariant($"{Level(0.001)}"),
            ["gain_level_005"] = Invariant($"{Level(0.005)}"),
            ["gain_level_01"] = Invariant($"{Level(0.01)}"),
            ["highlight_start"] = Number(Decode(230), 3),
            ["highlight_limit"] = Number(Decode(250), 3),
            ["analysis_interval"] = Number(ClipAnalysis.SampleIntervalSeconds, 0),
            ["analysis_samples"] = Invariant($"{ClipAnalysis.MaximumSamples}"),
            ["analysis_minutes"] = Number((ClipAnalysis.MaximumSamples - 1) * ClipAnalysis.SampleIntervalSeconds / 60, 0),
            ["display_unit"] = input.Feet ? "feet" : "meters",
            ["depth_example"] = input.Feet ? "Set Depth to 49.2 ft (15 m)" : "Set Depth to 15 m"
        };
        var sections = new Dictionary<string, IReadOnlyList<PromptBlock>>
        {
            ["{{restoration_outlook}}"] = Section(AddOutlook),
            ["{{inputs}}"] = Section(AddInputs),
            ["{{current_state}}"] = Section(AddState),
            ["{{light_path_table}}"] = Section(AddLightPathTable),
            ["{{controls_table}}"] = [new PromptTable(["SeaClear control", "JSON key", "Range", "No change", "What it does"],
                [.. Controls.Select(control => (IReadOnlyList<string>)[control.Label, $"`{control.Key}`", control.Range, control.NoChange, control.Effect])])],
            ["{{images}}"] = [new PromptImage("a", ImageACaption(input)), new PromptImage("b", ImageBCaption)]
        };
        return LlmPromptTemplate.Load(templatePath ?? LlmPromptTemplate.FilePath, values, sections, input.Video is not null);

        IReadOnlyList<PromptBlock> Section(Action<List<PromptBlock>, LlmPromptInput> add)
        {
            var blocks = new List<PromptBlock>();
            add(blocks, input);
            return blocks;
        }
    }

    public static string RestorationSummary(LlmPromptInput input)
    {
        Validate(input);
        var blocks = new List<PromptBlock>();
        AddOutlook(blocks, input);
        return new PromptDocument(blocks).ToMarkdown().Replace("**", "", StringComparison.Ordinal);
    }

    /// <summary>A one-line summary of the outlook for the prompt window.</summary>
    public static string Headline(LlmPromptInput input)
    {
        Validate(input);
        var a = input.Frames[input.ImageFrame];
        string text = Invariant($"Restoration likelihood {a.Outlook.Likelihood}% ({Verdict(a.Outlook.Verdict)})");
        if (input.Video is not null && input.Frames.Count > 1)
        {
            int low = input.Frames.Min(frame => frame.Outlook.Likelihood), high = input.Frames.Max(frame => frame.Outlook.Likelihood);
            text += low == high ? " for image A" : Invariant($" for image A; {low}-{high}% across {input.Frames.Count} sampled frames");
        }
        return text + $" | red {State(a.Statistics.RedState)}, {CastText(a.Statistics.Cast)}";
    }

    public static string ImageACaption(LlmPromptInput input)
    {
        Validate(input);
        string what = input.Video is null ? "original photo" : $"original frame at {Clock(input.Frames[input.ImageFrame].Seconds ?? 0)}";
        return Invariant($"Image A: {what}, {input.ImageWidth} x {input.ImageHeight}");
    }

    public const string ImageBCaption = "Image B: RGB parade of image A (red, green, and blue panels; level 0 at the bottom, 255 at the top)";

    /// <summary>One-line JSON of the settings, in the units and keys of the response format.</summary>
    public static string SettingsJson(CorrectionSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return "{" + string.Join(", ",
            $"\"depth_m\": {Number(settings.DepthMeters, 1)}",
            $"\"water_type\": \"{WaterName(settings.Water)}\"",
            $"\"subject_distance_m\": {Number(settings.DistanceMeters, 2)}",
            $"\"color_recovery\": {Number(settings.Strength * 100, 1)}",
            $"\"dive_light\": {Number(settings.ArtificialLight * 100, 1)}",
            $"\"apply_red_filter\": {Number(settings.RedReconstruction * 100, 1)}",
            $"\"red_source_green\": {(settings.RedSourceGreen is { } green ? Number(green * 100, 1) : "null")}",
            $"\"warmth\": {Number(settings.Warmth * 100, 1)}",
            $"\"tint\": {Number(settings.Tint * 100, 1)}",
            $"\"saturation\": {Number(settings.Saturation * 100, 1)}",
            $"\"exposure_ev\": {Number(settings.Exposure, 2)}",
            $"\"contrast\": {Number(settings.Contrast * 100, 1)}",
            $"\"haze_reduction\": {Number(settings.Dehaze * 100, 1)}",
            $"\"rgb_gain\": {{\"r\": {Number(settings.RedGain * 100, 2)}, \"g\": {Number(settings.GreenGain * 100, 2)}, \"b\": {Number(settings.BlueGain * 100, 2)}}}",
            $"\"rgb_luminosity\": {{\"r\": {Number(settings.RedLuminosity * 100, 3)}, \"g\": {Number(settings.GreenLuminosity * 100, 3)}, \"b\": {Number(settings.BlueLuminosity * 100, 3)}}}",
            $"\"protect_highlights\": {(settings.ProtectHighlights ? "true" : "false")}") + "}";
    }

    private static void Validate(LlmPromptInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Frames.Count == 0 || input.ImageFrame < 0 || input.ImageFrame >= input.Frames.Count)
            throw new ArgumentException("Provide statistics for at least one frame, including image A.", nameof(input));
    }

    private static void AddOutlook(List<PromptBlock> blocks, LlmPromptInput input)
    {
        var frames = input.Frames;
        var a = frames[input.ImageFrame];
        var outlook = a.Outlook;
        string likelihood = Invariant($"{outlook.Likelihood}% ({Verdict(outlook.Verdict)})");
        if (input.Video is not null)
        {
            likelihood += $" for image A, the frame at {Clock(a.Seconds ?? 0)}";
            if (frames.Count > 1)
            {
                int low = frames.Min(frame => frame.Outlook.Likelihood), high = frames.Max(frame => frame.Outlook.Likelihood);
                likelihood += low == high
                    ? Invariant($", and the same for all {frames.Count} sampled frames")
                    : Invariant($", and {low}% to {high}% across the {frames.Count} sampled frames");
            }
        }
        blocks.Add(new PromptParagraph($"**Likelihood that post-processing can produce a good, natural-looking result: {likelihood}.**"));
        blocks.Add(new PromptParagraph("SeaClear's findings for image A:"));
        blocks.Add(new PromptList(outlook.Reasons));
        if (input.Video is not null)
        {
            int weakest = 0;
            for (int i = 1; i < frames.Count; i++)
            {
                if (frames[i].Outlook.Likelihood < frames[weakest].Outlook.Likelihood)
                    weakest = i;
            }
            var frame = frames[weakest];
            if (frame.Outlook.Likelihood < outlook.Likelihood)
            {
                blocks.Add(new PromptParagraph(Invariant(
                    $"Weakest sampled frame, {weakest + 1} of {frames.Count} at {Clock(frame.Seconds ?? 0)}: {frame.Outlook.Likelihood}% ({Verdict(frame.Outlook.Verdict)}):")));
                blocks.Add(new PromptList(frame.Outlook.Reasons));
            }
        }
        if (outlook.Notes.Count > 0)
        {
            blocks.Add(new PromptParagraph("Notes:"));
            blocks.Add(new PromptList(outlook.Notes));
        }
    }

    private static string ImageDescription(LlmPromptInput input)
    {
        var a = input.Frames[input.ImageFrame];
        bool downscaled = Math.Max(input.ImageWidth, input.ImageHeight) < Math.Max(input.SourceWidth, input.SourceHeight);
        string size = Invariant($"{input.ImageWidth} x {input.ImageHeight} pixels")
            + (downscaled ? Invariant($", downscaled from the {input.SourceWidth} x {input.SourceHeight} source") : ", full resolution");
        string imageA;
        if (input.Video is { } video)
        {
            double seconds = a.Seconds ?? 0;
            imageA = $"**Image A** is the original, uncorrected frame at {Clock(seconds)} ({Number(seconds, 3)} s from the start of the source), "
                + $"the middle of the retained range {Clock(video.TrimStartSeconds)} to {Clock(video.LastFrameSeconds)}: 8-bit sRGB, {size}.";
        }
        else
            imageA = $"**Image A** is the original, uncorrected photo: 8-bit sRGB, {size}.";
        if (input.RotationDegrees != 0)
            imageA += Invariant($" SeaClear rotates this file {input.RotationDegrees} degrees clockwise; images A and B are shown that way, and exports apply it. The source file is not rotated.");
        return imageA;
    }

    private static void AddInputs(List<PromptBlock> blocks, LlmPromptInput input)
    {
        var current = input.Current;
        var seen = input.Keyframes.Select(keyframe => keyframe.Settings).Append(current).ToList();
        string Known(Func<CorrectionSettings, double> value, double unset, int decimals)
        {
            if (seen.All(settings => value(settings) == unset))
                return "unknown";
            string text = Number(value(current), decimals);
            double low = seen.Min(value), high = seen.Max(value);
            return low == high
                ? text + " (set by the user in SeaClear)"
                : $"{text} at image A ({Number(low, decimals)} to {Number(high, decimals)} across SeaClear keyframes, set by the user)";
        }

        double light = current.ArtificialLight;
        var photo = input.PhotoDetails;
        string lighting = light >= 0.95 ? $"ARTIFICIAL (Dive light / strobe is {Number(light * 100, 0)}% in SeaClear)"
            : light > 0 ? $"MIXED (Dive light / strobe is {Number(light * 100, 0)}% in SeaClear)"
            : photo?.FlashFired == true ? "MIXED (EXIF says the flash fired; check whether it lit the subject)"
            : photo?.FlashFired == false ? "unknown (EXIF says the camera flash did not fire; external strobes are not recorded)"
            : "unknown";
        blocks.Add(new PromptCode(string.Join("\n",
            "<metadata>",
            $"depth_m: {Known(settings => settings.DepthMeters, DefaultDepthMeters, 1)}",
            $"subject_distance_m: {Known(settings => settings.DistanceMeters, DefaultDistanceMeters, 1)}",
            $"lighting: {lighting}",
            $"camera_white_balance: {(photo?.WhiteBalance is { } balance ? $"{balance} (EXIF)" : "unknown")}",
            $"media_type: {(input.Video is null ? "IMAGE" : "VIDEO")}",
            "</metadata>")));

        var details = new List<string>();
        string summary = Summary(input);
        if (summary.Length > 0)
            details.Add($"SeaClear's media summary: `{summary}`");
        if (input.Video is { } video)
        {
            if (input.VideoDetails is { } stream)
            {
                var parts = new List<string>();
                string codec = Clean(stream.Codec);
                if (codec.Length > 0)
                    parts.Add(Clean(stream.Profile) is { Length: > 0 } profile ? $"{codec} ({profile})" : codec);
                if (Clean(stream.PixelFormat) is { Length: > 0 } format)
                    parts.Add(format);
                parts.Add(Invariant($"{stream.BitsPerChannel} bits per channel"));
                if (stream.BitRate is { } rate)
                    parts.Add($"{Number(rate / 1e6, 1)} Mbit/s");
                foreach (var (label, value) in new[]
                {
                    ("color range", stream.ColorRange), ("color space", stream.ColorSpace),
                    ("primaries", stream.ColorPrimaries), ("transfer", stream.ColorTransfer), ("container", stream.Container)
                })
                {
                    if (Clean(value) is { Length: > 0 } text)
                        parts.Add($"{label} {text}");
                }
                details.Add($"Video stream: {string.Join(", ", parts)}.");
                if (stream.Tags.Count > 0)
                    details.Add($"Device and encoder tags: {string.Join("; ", stream.Tags.Select(tag => $"{Clean(tag.Key)} = {Clean(tag.Value)}"))}.");
            }
            string frameCount = video.FrameCount is { } total ? Invariant($", {total} frames") : "";
            details.Add($"Duration {Clock(video.DurationSeconds)} at {video.RateText} fps{frameCount}.");
            if (video.IsTrimmed)
                details.Add($"Trimmed in SeaClear: exports keep only {Clock(video.TrimStartSeconds)} to {Clock(video.EndSeconds)}.");
            int bits = input.VideoDetails?.BitsPerChannel ?? 8;
            details.Add("SeaClear decodes frames to 8-bit sRGB for preview, statistics, correction, and export."
                + (bits > 8 ? Invariant($" The source has {bits} bits per channel, so SeaClear's result has less tonal precision than the source.") : ""));
        }
        else if (photo is not null)
        {
            if (photo.BitsPerChannel is { } bits)
                details.Add(Invariant($"Source: {bits} bits per channel.") + (bits > 8 ? " SeaClear edits and exports 8 bits per channel." : ""));
            if (photo.WhiteBalance is { } whiteBalance)
                details.Add($"Camera white balance (EXIF): {whiteBalance}.");
            if (photo.FlashFired is { } fired)
                details.Add(fired ? "Flash fired (EXIF)." : "Flash did not fire (EXIF); external strobes are not recorded.");
            if (Clean(photo.Software) is { Length: > 0 } software)
                details.Add($"Software (EXIF): {software}.");
        }
        if (input.PreviouslyEdited)
            details.Add("This file was already exported by SeaClear, so it already carries a correction.");
        if (details.Count > 0)
        {
            blocks.Add(new PromptParagraph("Capture details:"));
            blocks.Add(new PromptList(details));
        }

        var stats = new StringBuilder("<channel_stats>");
        for (int i = 0; i < input.Frames.Count; i++)
        {
            var frame = input.Frames[i];
            var s = frame.Statistics;
            var (width, height) = input.RotationDegrees is 90 or 270 ? (s.Height, s.Width) : (s.Width, s.Height);
            stats.Append('\n').Append(Invariant(
                $"frame {i + 1}/{input.Frames.Count}{(i == input.ImageFrame ? " (image A)" : "")}: timestamp_s={Number(frame.Seconds ?? 0, 3)} measured_at={width}x{height} pixels={s.PixelCount}"));
            Channel("R", s.Red, s.RedNoise);
            Channel("G", s.Green, s.GreenNoise);
            Channel("B", s.Blue, s.BlueNoise);
            var luma = s.Luma;
            stats.Append('\n').Append(Invariant(
                $"  luma: mean={luma.Mean:0.0} sd={luma.StandardDeviation:0.0} p1={luma.P1} p5={luma.P5} p50={luma.P50} p95={luma.P95} p99={luma.P99} clip_pct={luma.ClippedPercent:0.00} crushed_pct={s.CrushedPercent:0.00}"));
            stats.Append('\n').Append(
                $"  ratios: r_to_g={Ratio(s.RedToGreen)} b_to_g={Ratio(s.BlueToGreen)} corr_rg={Ratio(s.RedGreenCorrelation)} corr_rb={Ratio(s.RedBlueCorrelation)} corr_gb={Ratio(s.GreenBlueCorrelation)} red_dominant_pct={Number(s.RedDominantPercent, 2)}");
            stats.Append('\n').Append(Invariant(
                $"  seaclear_reading: red_channel={State(s.RedState)} cast={s.Cast.ToString().ToLowerInvariant()} outlook={frame.Outlook.Likelihood}% ({Verdict(frame.Outlook.Verdict)})"));
        }
        stats.Append("\n</channel_stats>");
        blocks.Add(new PromptCode(stats.ToString()));

        void Channel(string name, ChannelStatistics c, double noise)
            => stats.Append('\n').Append(Invariant(
                $"  {name}: mean={c.Mean:0.0} sd={c.StandardDeviation:0.0} p1={c.P1} p5={c.P5} p50={c.P50} p95={c.P95} p99={c.P99} clip_pct={c.ClippedPercent:0.00} zero_pct={c.ZeroPercent:0.00} noise_sigma={(double.IsFinite(noise) ? Number(noise, 2) : "n/a")}"));
    }

    private static void AddState(List<PromptBlock> blocks, LlmPromptInput input)
    {
        var current = input.Current;
        var items = new List<string>
        {
            $"Loaded correction: `{SettingsJson(input.Loaded)}`",
            current == input.Loaded ? "At image A: the same as the loaded correction." : $"At image A: `{SettingsJson(current)}`"
        };
        double light = current.ArtificialLight;
        double path = current.DepthMeters * (1 - light) + current.DistanceMeters;
        items.Add($"Light path at image A: `{Number(current.DepthMeters, 1)} * (1 - {Number(light, 2)}) + {Number(current.DistanceMeters, 1)} = {Number(path, 1)}` m.");
        items.Add(input.Feet
            ? "Display unit: feet. Depth shows feet with meters beside it, and Subject distance shows feet (1 m = 3.281 ft). Give `depth_m` and "
                + "`subject_distance_m` in meters, and write `seaclear_steps` in feet with meters in parentheses."
            : "Display unit: meters. Give `depth_m` and `subject_distance_m` in meters.");
        if (input.Video is not null && input.Keyframes.Count == 0)
            items.Add("Correction keyframes: none, so one correction applies to the whole video.");
        blocks.Add(new PromptList(items));
        if (input.Video is null || input.Keyframes.Count == 0)
            return;
        blocks.Add(new PromptParagraph(Invariant($"Correction keyframes ({input.Keyframes.Count}, at source times):")));
        var keyframes = input.Keyframes.Take(MaximumListedKeyframes)
            .Select(keyframe => $"`{Number(keyframe.Seconds, 3)} s`: `{SettingsJson(keyframe.Settings)}`").ToList();
        if (input.Keyframes.Count > MaximumListedKeyframes)
            keyframes.Add(Invariant($"... and {input.Keyframes.Count - MaximumListedKeyframes} more, up to {Number(input.Keyframes[^1].Seconds, 3)} s."));
        blocks.Add(new PromptList(keyframes));
    }

    private static void AddLightPathTable(List<PromptBlock> blocks, LlmPromptInput input)
    {
        var rows = new List<IReadOnlyList<string>>();
        foreach (double path in PathMeters)
        {
            double a = 1 - Math.Exp(-path / 18);
            rows.Add(
            [
                Number(path, 0), Number(Math.Exp(1.45 * a), 2),
                Number(Math.Exp(0.16 * a), 2), Number(Math.Exp(-0.13 * a), 2),
                Number(Math.Exp(-0.16 * a), 2), Number(Math.Exp(-0.02 * a), 2),
                Number(1 - Math.Exp(-path / 18), 2), Number(1 - Math.Exp(-path / 12), 2)
            ]);
        }
        blocks.Add(new PromptTable(
            ["Light path (m)", "R x", "G x, blue water", "B x, blue water", "G x, green water", "B x, green water", "Red Filter k, blue water", "Red Filter k, green water"],
            rows));

    }

    private static string Summary(LlmPromptInput input)
    {
        // The capture date does not help color advice, so it stays out of the prompt.
        var parts = Clean(input.MediaSummary).Replace('`', '\'').Split(" | ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(part => !part.StartsWith("Taken ", StringComparison.Ordinal));
        return string.Join(" | ", parts);
    }

    internal static string Name(string fileName) => Clean(fileName).Replace('`', '\'');

    // Control characters would break the Markdown and the HTML fragment.
    private static string Clean(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return "";
        var builder = new StringBuilder(text.Length);
        foreach (char c in text)
            builder.Append(char.IsControl(c) ? ' ' : c);
        string clean = builder.ToString().Trim();
        return clean.Length <= 200 ? clean : clean[..200] + "...";
    }

    internal static string Clock(double seconds)
        => TimeSpan.FromMilliseconds(Math.Round(Math.Max(0, seconds) * 1000, MidpointRounding.AwayFromZero))
            .ToString(@"hh\:mm\:ss\.fff", CultureInfo.InvariantCulture);

    /// <summary>Rounds half away from zero and drops trailing zeros, without a negative zero.</summary>
    internal static string Number(double value, int decimals)
    {
        double rounded = Math.Round(value, decimals, MidpointRounding.AwayFromZero);
        if (rounded == 0)
            rounded = 0;
        return rounded.ToString(decimals == 0 ? "0" : "0." + new string('#', decimals), CultureInfo.InvariantCulture);
    }

    private static string Ratio(double value) => double.IsFinite(value) ? Number(value, 3) : "n/a";

    private static string Verdict(RestorationVerdict verdict) => verdict switch
    {
        RestorationVerdict.Good => "good",
        RestorationVerdict.Fair => "fair",
        RestorationVerdict.Poor => "poor",
        _ => "very poor"
    };

    private static string State(RedChannelState state) => state.ToString().ToLowerInvariant();

    private static string CastText(ColorCast cast) => cast == ColorCast.None ? "no strong cast" : $"{cast.ToString().ToLowerInvariant()} cast";

    private static string WaterName(WaterType water) => water == WaterType.Green ? "green" : "blue";

    private static double Decode(int level)
    {
        double value = level / 255.0;
        return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
    }

    // The 8-bit level a linear value encodes to.
    private static int Level(double linear)
    {
        double encoded = linear <= 0.0031308 ? linear * 12.92 : 1.055 * Math.Pow(linear, 1 / 2.4) - 0.055;
        return (int)Math.Round(Math.Clamp(encoded, 0, 1) * 255, MidpointRounding.AwayFromZero);
    }
}
