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

    public static PromptDocument Build(LlmPromptInput input)
    {
        Validate(input);
        var blocks = new List<PromptBlock> { new PromptHeading(1, $"SeaClear color-correction request: `{Name(input.FileName)}`") };
        AddOutlook(blocks, input);
        AddImages(blocks, input);
        AddRole(blocks, input);
        AddInputs(blocks, input);
        AddState(blocks, input);
        AddCapabilities(blocks, input);
        AddResponseFormat(blocks, input);
        return new(blocks);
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
        blocks.Add(new PromptHeading(2, "Restoration outlook (read this first)"));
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
        blocks.Add(new PromptParagraph(
            "This likelihood is SeaClear's heuristic from the channel statistics in Inputs, not a measurement of a corrected result. "
            + "It starts at 100 and subtracts 40 if red is absent or 20 if it is weak; 10 for an 8-bit source whose red is not usable; "
            + "10 or 20 when any channel is clipped at 255 in more than 2% or 10% of pixels; 10 when more than 5% of pixels are crushed to black "
            + "(luma 3 or less); 10 or 20 when mean luma is below 40 or 20, or 10 when it is above 200; 10 or 20 when the luma 1st-99th "
            + "percentile spread is below 80 or 50 levels; and 10 when red noise exceeds 8% of red's spread. The result is clamped to 5-95%: "
            + "good is 75 or more, fair 55-74, poor 35-54, and very poor below 35. It cannot see focus, motion blur, backscatter, framing, "
            + "or the subject; judge those from image A."));
        blocks.Add(new PromptParagraph(
            "Give your own estimate in the `outlook` object of your response: confirm or revise this likelihood after looking at the images, "
            + "and list what limits the result."));
    }

    private static void AddImages(List<PromptBlock> blocks, LlmPromptInput input)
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
        string imageB = "**Image B** is SeaClear's RGB parade of image A: three panels, red, green, and blue from left to right. In each panel, x is "
            + "the horizontal position in image A from left to right (96 columns), and y is the 8-bit level from 0 at the bottom to 255 at the top, "
            + "with gridlines at 64, 128, and 191. Brightness shows the log of the number of pixels at that position and level. A red trace squashed "
            + "near the bottom while green and blue reach high means red is missing; traces pressed flat against the top are clipped; traces that "
            + "sit high with little vertical spread mean haze or low contrast.";
        blocks.Add(new PromptHeading(2, "Attached images"));
        blocks.Add(new PromptList([imageA, imageB]));
        blocks.Add(new PromptParagraph(
            "The images may arrive as separate attachments or combined into one picture with A above B. If you cannot see them, say so in "
            + "`outlook.limiting_factors`, rely on the statistics, and lower `confidence`."));
        blocks.Add(new PromptImage("a", ImageACaption(input)));
        blocks.Add(new PromptImage("b", ImageBCaption));
    }

    private static void AddRole(List<PromptBlock> blocks, LlmPromptInput input)
    {
        blocks.Add(new PromptHeading(2, "Your role"));
        blocks.Add(new PromptParagraph(
            "You are a color-correction advisor for underwater photography and video. You will be given a dive image, or a set of frames "
            + "sampled from a dive video, plus measured channel statistics and any known capture metadata. Your job is to recommend correction "
            + "parameters that restore natural color lost to water absorption. A separate program applies your parameters, so your output must "
            + "be machine-parseable and you never modify pixels yourself."));
        int count = input.Frames.Count;
        blocks.Add(new PromptParagraph(input.Video is null
            ? "This request is for a photo."
            : count == 1
                ? "This request is for a video. Image A is the middle frame of its retained range, and Inputs has its statistics."
                : Invariant($"This request is for a video. Image A is the middle frame of its retained range, and Inputs has statistics for {count} frames sampled across that range. Only image A is attached; judge the other frames from their statistics.")));
        blocks.Add(new PromptParagraph(
            "That program is SeaClear, and a person types your values into it. Express every value in SeaClear's own controls and units, "
            + "described in What SeaClear can do and Response format, and list the clicks and values in `seaclear_steps`."));
        blocks.Add(new PromptParagraph("Background you should reason from:"));
        blocks.Add(new PromptList(
        [
            "Water absorbs long wavelengths first. Red is largely gone by about 5 m, orange by about 10 m, yellow by about 20 m. The loss depends "
                + "on the total light path (depth plus camera-to-subject distance), so distant subjects are more degraded than near ones at the same depth.",
            "Blue (open ocean) water leaves a blue cast; green (coastal, plankton-rich) water leaves a green cast and needs a different tint correction.",
            "If the red channel still holds real signal, gain can restore it. If it is near zero or mostly noise, gain only amplifies noise, so red "
                + "must instead be partly rebuilt from the green and blue channels.",
            "Subjects lit by strobes or video lights already have red. A global correction sized for the ambient-lit background will turn them "
                + "orange or magenta, so mixed-light scenes need a weaker global correction or a foreground protection flag.",
            "Open water in the background should stay blue or green. Pushing it toward neutral gray or purple is the most common sign of "
                + "overcorrection, along with magenta highlights and clipped red in sand or bright skin.",
            "For video, parameters must change smoothly. Abrupt shifts between frames read as flicker, so only vary values when depth or lighting really changes."
        ]));
        var mapping = new List<string>
        {
            "Light path: SeaClear uses `path = depth_m * (1 - dive_light / 100) + subject_distance_m`. Depth, Water type, Subject distance, and "
                + "Dive light / strobe only set how strongly Color recovery and Apply Red Filter act; with both of those at 0 they change nothing.",
            "Usable red: restore it with Color recovery and Red (%) gain. Weak or absent red: rebuild it first with Apply Red Filter, choosing the "
                + "source with Red source: green, because gain on a nearly empty channel only amplifies noise.",
            "Mixed light: SeaClear has no masks. Dive light / strobe weakens the depth compensation for the whole frame; it cannot protect a lit "
                + "foreground alone. Choose global values that keep lit subjects natural, and report the `protect` flags as advice.",
            "Overcorrection: watch for open water turning gray or purple, magenta highlights, and clipped red. Protect highlights rolls values "
                + "above level 230 off toward level 250 instead of clipping them."
        };
        if (input.Video is not null)
            mapping.Add("Video: numeric settings blend linearly between correction keyframes, and Water type and Protect highlights change when the "
                + "next keyframe is reached, so a gradual change needs only a few keyframes.");
        blocks.Add(new PromptParagraph("How these map to SeaClear:"));
        blocks.Add(new PromptList(mapping));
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
        blocks.Add(new PromptHeading(2, "Inputs"));
        blocks.Add(new PromptParagraph("Inputs (any field may be missing; treat missing as unknown, not as zero):"));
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
        blocks.Add(new PromptParagraph("How to read the statistics:"));
        blocks.Add(new PromptList(
        [
            "Values are 8-bit encoded sRGB levels (0-255) of the visible pixels of the original, uncorrected frame. p1-p99 are percentiles, "
                + "clip_pct is the percent of pixels at 255, zero_pct the percent at 0, luma is Rec. 709 Y' of the encoded values, and crushed_pct "
                + "is the percent with luma 3 or less. timestamp_s is seconds from the start of the source (0 for a photo).",
            "noise_sigma is a robust noise estimate in levels from a 3x3 Laplacian; compression and in-camera noise reduction hide some noise. "
                + "Compare it with the channel's p1-p99 spread.",
            "corr_rg, corr_rb, and corr_gb are Pearson correlations between channels. A high corr_rg means red still follows the scene's detail; "
                + "weak red with a low corr_rg is mostly noise and should be rebuilt from green and blue.",
            "red_dominant_pct is the percent of pixels whose red exceeds both green and blue by more than 16 levels. Above about 1% suggests "
                + "subjects lit by a strobe or dive light, or warm subjects close to the camera.",
            "seaclear_reading.red_channel is absent when R p99 <= 16 or its p1-p99 spread <= 8; weak when R p99 < 0.35 x the larger of the G and "
                + "B p99, R mean < 0.25 x the larger of the G and B means, or the spread <= 40; otherwise usable. cast is none when R mean >= 0.8 x "
                + "the larger of the G and B means, blue when B mean >= 1.05 x G mean, green when G mean >= 1.15 x B mean, and otherwise cyan."
        ]));
        blocks.Add(new PromptParagraph(
            "Trust the channel statistics over your visual impression for numeric decisions, and use the image itself to judge scene content: "
            + "water type, lighting, what is foreground versus water column, and where neutral references (sand, slate, tank, white fins) exist."));

        void Channel(string name, ChannelStatistics c, double noise)
            => stats.Append('\n').Append(Invariant(
                $"  {name}: mean={c.Mean:0.0} sd={c.StandardDeviation:0.0} p1={c.P1} p5={c.P5} p50={c.P50} p95={c.P95} p99={c.P99} clip_pct={c.ClippedPercent:0.00} zero_pct={c.ZeroPercent:0.00} noise_sigma={(double.IsFinite(noise) ? Number(noise, 2) : "n/a")}"));
    }

    private static void AddState(List<PromptBlock> blocks, LlmPromptInput input)
    {
        var current = input.Current;
        blocks.Add(new PromptHeading(2, "Current SeaClear state"));
        blocks.Add(new PromptParagraph(
            "SeaClear opened this file with neutral grading (Color recovery, Contrast, Saturation, and Haze reduction at 0) and ran Auto RGB on "
            + (input.Video is null ? "it" : "its first frame") + ". The settings below use the keys and units of Response format."));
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

    private static void AddCapabilities(List<PromptBlock> blocks, LlmPromptInput input)
    {
        blocks.Add(new PromptHeading(2, "What SeaClear can do"));
        blocks.Add(new PromptParagraph(
            "SeaClear applies one global correction to every pixel of 8-bit sRGB frames; it has no masks or local adjustments. "
            + (input.Video is null ? "" : "Keyframes change the correction over time. ")
            + "For each pixel, in linear light and in this order:"));
        blocks.Add(new PromptList(
        [
            "Decode sRGB to linear light. Every step below works on linear R, G, and B.",
            "**Apply Red Filter** (skipped at 0): `estimate = s * G + (1 - s) * B` with `s` = Red source: green / 100; then "
                + "`R = R + max(0, estimate - R) * k`, where `k = filter * (1 - exp(-path / L)) * (1 - light)`, `filter` = Apply Red Filter / 100, "
                + "`light` = Dive light / strobe / 100, `L` = 18 m in blue water or 12 m in green water, and "
                + "`path = depth_m * (1 - light) + subject_distance_m`. Red only rises where it is below the estimate.",
            "**Color recovery, Warmth, and Tint**: `a = recovery * (1 - exp(-path / 18))` with `recovery` = Color recovery / 100, `w` = Warmth / 100, "
                + "and `t` = Tint / 100. Blue water: `R *= exp(1.45a + 0.35w + 0.12t)`, `G *= exp(0.16a - 0.24t)`, `B *= exp(-0.13a - 0.35w)`. "
                + "Green water: `R *= exp(1.45a + 0.35w + 0.12t)`, `G *= exp(-0.16a - 0.24t)`, `B *= exp(-0.02a - 0.35w)`. Then all three "
                + "channels are scaled so the pixel's Rec. 709 luma equals its luma before this step, so this step shifts color, not brightness.",
            "**Haze reduction**: `R = max(0, (R - 0.07h) / (1 - h))`, `G = max(0, (G - 0.18h) / (1 - h))`, and `B = max(0, (B - 0.22h) / (1 - h))` "
                + "with `h` = Haze reduction / 100, at most 0.5.",
            "**Saturation**: `C = Y + (C - Y) * (1 + sat)` for each channel `C`, with `Y` the Rec. 709 luma and `sat` = Saturation / 100.",
            "**Exposure and Contrast**: `C = max(0, (C * 2^EV - 0.18) * 2^c + 0.18)` with `EV` = Exposure (EV) and `c` = Contrast / 100, "
                + "pivoting at linear 0.18 (mid gray).",
            "**RGB channel gain and luminosity**: `C = C * gain + offset` with `gain` = Red/Green/Blue (%) / 100 and `offset` = "
                + "Red/Green/Blue luminosity (%) / 100. Offsets are strong in the shadows: on black, "
                + $"+0.1% gives about level {Level(0.001)}, +0.5% about level {Level(0.005)}, and +1% about level {Level(0.01)}.",
            $"**Protect highlights** (when on): values above linear {Number(Decode(230), 3)} (level 230) roll off smoothly toward linear "
                + $"{Number(Decode(250), 3)} (level 250) instead of clipping.",
            "Encode to sRGB and clip each channel to 0-255."
        ], Numbered: true));

        blocks.Add(new PromptParagraph(
            "How the light path sets the strength of Color recovery (channel multipliers at Color recovery 100, Warmth 0, and Tint 0, before "
            + "the luma rescale) and of Apply Red Filter (`k` at 100 with no dive light):"));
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

        blocks.Add(new PromptParagraph(
            "The Adjustments pane groups the controls into collapsible sections; clicking a section's title expands or collapses it. "
            + "Dive conditions has Depth (with an ft / m unit list) and Water type. RGB channel gain has Pick neutral, Auto RGB, the three gains, "
            + "Link RGB, and Protect highlights. RGB channel luminosity has Link RGB and the three luminosities. Color and detail has the rest."));
        blocks.Add(new PromptParagraph("Controls, in the order the Adjustments pane shows them (the JSON keys are those of Response format):"));
        blocks.Add(new PromptTable(["SeaClear control", "JSON key", "Range", "No change", "What it does"],
            [.. Controls.Select(control => (IReadOnlyList<string>)[control.Label, $"`{control.Key}`", control.Range, control.NoChange, control.Effect])]));

        var tools = new List<string>
        {
            "**Auto RGB** (button in the RGB channel gain section) also runs automatically when a file opens, on neutral grading. It measures each "
                + "channel's 99.5th-percentile highlight in the displayed frame after steps 1-6 and sets Red, Green, and Blue (%) so the three "
                + "highlights meet at one level, as high as possible without any channel's brightest pixel passing about level 242 (95%) after "
                + "Protect highlights. A channel that cannot reach that level even at 200% gets 200%. If a channel's darkest pixel would land below "
                + "level 8 (about 3%), it raises that channel's luminosity to lift it to level 8 and lowers the gain so the highlight stays in place; "
                + "otherwise it sets the luminosity to 0. A channel that is black everywhere keeps its values. It turns Protect highlights on and "
                + "changes nothing else. Because it equalizes the brightest pixels, it white-balances on the highlights of the frame as currently "
                + "graded: click it again after changing other controls. In scenes without a bright neutral subject, such as open water, it can "
                + "turn the water gray.",
            "**Pick neutral** (toggle, then click the preview) averages a 5 x 5 pixel area of the preview after steps 1-6 and sets Red, Green, "
                + "and Blue (%) so it renders neutral gray at its current brightness, each within 0-200. Luminosity and all other settings are "
                + "kept. Use it on sand, a tank, a slate, or white fins; Esc cancels.",
            "**Link RGB** (checkboxes) moves all three gains, or all three luminosities, by the same amount; the group stops at the first channel "
                + "to reach its limit."
        };
        if (input.Video is not null)
        {
            tools.Add("**Set keyframe** and **Remove keyframe** store or remove the current settings at the displayed frame. Between keyframes, "
                + "numeric settings blend linearly; Water type and Protect highlights keep the earlier keyframe's value until the next keyframe. "
                + "Before the first and after the last keyframe, the nearest keyframe holds. Without keyframes, one correction applies to the whole video.");
            tools.Add(Invariant($"**Analyze clip** fits Auto RGB to frames every {ClipAnalysis.SampleIntervalSeconds:0} s across the retained range ")
                + Invariant($"({ClipAnalysis.MaximumSamples} evenly spaced frames for clips over {(ClipAnalysis.MaximumSamples - 1) * ClipAnalysis.SampleIntervalSeconds / 60:0} minutes), ")
                + "starting from the current settings and keyframes at each frame. It removes one-frame spikes with a 3-sample median and keeps only "
                + "the keyframes needed to stay within about one 8-bit level of every fit. It replaces the keyframes in the retained range and changes "
                + "only the RGB gains, luminosities, and Protect highlights, so set the other controls first.");
        }
        tools.Add("Also: rotate in 90-degree steps, trim a video's start and end, RGB parade and histogram scopes, an original/corrected comparison, "
            + "and a pixel inspector. Ctrl+Z restores the correction applied when the file opened and clears keyframes; Reset sets every "
            + "control to its No change value (Depth 15 m, Subject distance 2 m, Blue water) and clears rotation, keyframes, and trims.");
        tools.Add("Export (Save edited): photos as JPEG (quality 95) or PNG at full resolution; videos as H.264 (CRF 18, or NVIDIA NVENC CQ 18), "
            + "HEVC (CRF 20 or CQ 20), or lossless RGB, at the original size or fitted within 4K, 1080p, or 720p without enlarging. The source "
            + "file's pixels are never modified.");
        blocks.Add(new PromptParagraph("Tools:"));
        blocks.Add(new PromptList(tools));
        blocks.Add(new PromptParagraph(
            "Not available in SeaClear (put these in `beyond_seaclear`): masks or local adjustments, curves, HSL or hue-specific adjustments, "
            + "noise reduction, sharpening, crop or straighten, backscatter or particle removal, LUTs, stabilization, and HDR or 10-bit output."));
    }

    private static void AddResponseFormat(List<PromptBlock> blocks, LlmPromptInput input)
    {
        const string schema = """
            {
              "outlook": {
                "likelihood_pct": 0-100,
                "verdict": "good" | "fair" | "poor" | "very_poor",
                "limiting_factors": ["short phrases"]
              },
              "keyframes": [
                {
                  "timestamp_s": 0.0,
                  "scene": {
                    "water_type": "blue" | "green" | "unknown",
                    "estimated_depth_m": number | null,
                    "lighting": "ambient" | "artificial" | "mixed",
                    "red_channel": "usable" | "weak" | "absent"
                  },
                  "seaclear_settings": {
                    "depth_m": 0-60,
                    "water_type": "blue" | "green",
                    "subject_distance_m": 0-15,
                    "color_recovery": 0-100,
                    "dive_light": 0-100,
                    "apply_red_filter": 0-100,
                    "red_source_green": 0-100 | null,
                    "warmth": -100 to 100,
                    "tint": -100 to 100,
                    "saturation": -100 to 100,
                    "exposure_ev": -3 to 3,
                    "contrast": -100 to 100,
                    "haze_reduction": 0-50,
                    "rgb_gain": { "r": 0-200, "g": 0-200, "b": 0-200 },
                    "rgb_luminosity": { "r": -100 to 100, "g": -100 to 100, "b": -100 to 100 },
                    "protect_highlights": true | false
                  },
                  "click_auto_rgb_last": true | false,
                  "pick_neutral_target": "what to click, such as the sand at lower left" | null,
                  "protect": {
                    "lit_foreground": true | false,
                    "water_background": true | false
                  },
                  "confidence": 0.0-1.0,
                  "rationale": "one or two sentences on what drove these values"
                }
              ],
              "seaclear_steps": ["ordered clicks and values using SeaClear's control labels"],
              "beyond_seaclear": ["fixes SeaClear cannot make; empty if none"]
            }
            """;
        blocks.Add(new PromptHeading(2, "Response format"));
        blocks.Add(new PromptParagraph("Respond with only a JSON object, no prose and no code fences, in this form:"));
        blocks.Add(new PromptCode(schema));
        string example = input.Feet ? "Set Depth to 49.2 ft (15 m)" : "Set Depth to 15 m";
        blocks.Add(new PromptParagraph("Rules:"));
        blocks.Add(new PromptList(
        [
            "`seaclear_settings` holds the absolute value of every control, not a change. Use the No change value for anything you would leave "
                + "alone, and give `depth_m`, `water_type`, and `subject_distance_m` your best estimate of the scene. In SeaClear units, gains are "
                + "percentages where 100 means no change, Saturation is -100 to 100 where 0 means no change, and depths and distances are meters.",
            "To convert generic advice, a red rebuild of `from_green` = fg and `from_blue` = fb becomes `red_source_green = 100 * fg / (fg + fb)` "
                + "and `apply_red_filter = 100 * k / ((1 - exp(-path / L)) * (1 - light))` with `k = fg + fb`, at most 1. SeaClear then computes "
                + "`R' = (1 - k) * R + k * (s * G + (1 - s) * B)` in linear light wherever red is below that estimate, the same as a channel-mixer row. "
                + "If the result exceeds 100, use 100 and expect a weaker rebuild; a larger Depth or Subject distance strengthens it but also "
                + "strengthens Color recovery.",
            "Other generic parameters: temperature shift -> `warmth`; tint shift -> `tint` (positive is magenta); black point -> a negative "
                + "`rgb_luminosity`, or a positive one to lift shadows; white point -> `rgb_gain` with `protect_highlights`; gamma -> `exposure_ev` "
                + "and `contrast`; saturation multiplier m -> `saturation = 100 * (m - 1)`; dehaze d (0-1) -> `haze_reduction = 50 * d`.",
            "Auto RGB overwrites all three RGB gains and luminosities and turns on Protect highlights; Pick neutral overwrites the three gains. "
                + "To use one, set `click_auto_rgb_last` to true or give `pick_neutral_target`, not both, and make that click the last step in "
                + "`seaclear_steps`. Your `rgb_gain` and `rgb_luminosity` are then only your estimate of its result.",
            "`protect` is advice only, because SeaClear has no masks. If `lit_foreground` or `water_background` is true, size the global "
                + "correction so that region still looks natural, and describe a masked fix in `beyond_seaclear`.",
            input.Video is null
                ? "For this photo, return exactly one keyframe with `timestamp_s` 0."
                : Invariant($"For this video, return one keyframe per frame in `<channel_stats>` ({input.Frames.Count}), in the same order and with the same `timestamp_s`. ")
                    + "Keep values identical across keyframes unless the scene really changed. The user sets a keyframe at each `timestamp_s` with "
                    + "Set keyframe; if only the RGB balance drifts with depth, you may instead recommend Analyze clip in `seaclear_steps` after the "
                    + "other controls are set.",
            "If the image is not underwater or needs no correction, return SeaClear's no-change values with a rationale saying so.",
            "When evidence is thin, prefer a conservative correction and lower the confidence rather than guessing aggressively.",
            "Round RGB gains to 0.1, RGB luminosities to 0.01, Exposure to 0.1, depths and distances to 0.1 m, and other values to whole numbers.",
            $"In `seaclear_steps`, use SeaClear's control labels from the table above and the user's display unit ({(input.Feet ? "feet" : "meters")}), "
                + $"for example \"{example}\"."
        ]));
        blocks.Add(new PromptParagraph("Respond with only the JSON object: no prose and no code fences."));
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
