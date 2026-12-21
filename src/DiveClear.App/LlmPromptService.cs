using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DiveClear.Core;

namespace DiveClear.App;

/// <summary>Which parts of an LLM prompt a copy puts on the clipboard.</summary>
internal enum LlmPromptParts { All, Text, Image }

/// <summary>
/// A gathered LLM prompt. <see cref="Markdown"/> uses "\n" line breaks and leaves the images out, <see cref="ClipboardHtml"/> is
/// CF_HTML with images A and B embedded, and <see cref="Composite"/> shows image A above image B with their captions.
/// </summary>
internal sealed record LlmPrompt(string FileName, string Headline, string Markdown, string ClipboardHtml,
    BitmapSource Composite, byte[] CompositePng, BitmapSource? PreviewComposite = null);

/// <summary>A gathered prompt and an optional clipboard error.</summary>
internal sealed record LlmPromptResult(LlmPrompt Prompt, string? CopyError);

/// <summary>The editor state an LLM prompt describes, captured when gathering starts.</summary>
internal sealed class LlmPromptRequest
{
    public required string Path { get; init; }
    public string MediaSummary { get; init; } = "";
    /// <summary>The source size in its displayed orientation, before SeaClear's rotation.</summary>
    public required int SourceWidth { get; init; }
    public required int SourceHeight { get; init; }
    public int RotationDegrees { get; init; }
    /// <summary>The preview frame of a photo, which becomes image A; null for a video.</summary>
    public PhotoFrame? Photo { get; init; }
    public VideoInfo? Video { get; init; }
    /// <summary>The source time of the video frame selected when Restoration opened.</summary>
    public double VideoSeconds { get; init; }
    public bool PreviouslyEdited { get; init; }
    public bool Feet { get; init; }
    /// <summary>The current correction. When a video has keyframes, they decide the correction at image A instead.</summary>
    public required CorrectionSettings Settings { get; init; }
    public required CorrectionSettings Loaded { get; init; }
    public IReadOnlyList<CorrectionKeyframe> Keyframes { get; init; } = [];
}

internal static class LlmPromptService
{
    /// <summary>Statistics are measured with at most this long edge, so noise estimates see close to source detail.</summary>
    internal const int StatisticsEdge = 4096;
    /// <summary>Video statistics sample these fractions of the retained range as well as the selected frame.</summary>
    internal static readonly IReadOnlyList<double> VideoSampleFractions = [0.1, 0.3, 0.5, 0.7, 0.9];
    internal const int MinimumParadeWidth = 960;
    /// <summary>Image B's header strip above the plot: room for its title and, in the combined picture, the Image B tag.</summary>
    internal const int ParadeTop = 52;
    private const int CompositeImageWidth = 1280, CompositeImageHeight = 960, Padding = 16, CaptionGap = 6, SectionGap = 16;
    private static readonly Typeface CaptionFont = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Typeface LabelFont = new("Segoe UI");
    private static readonly Brush CompositeBackground = Freeze(new SolidColorBrush(Color.FromRgb(0x10, 0x18, 0x1E)));
    private static readonly Brush CaptionBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xE8, 0xF0, 0xF5)));
    private static readonly Brush LabelBrush = Freeze(new SolidColorBrush(Color.FromRgb(158, 178, 190)));
    private static readonly Pen GridPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(110, 158, 178, 190))), 1));
    private static readonly Brush BadgeBackground = Freeze(new SolidColorBrush(Color.FromArgb(215, 0x0C, 0x17, 0x1F)));
    private static readonly Pen BadgePen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromRgb(0x4D, 0xDC, 0xC3))), 1.5));
    private static readonly Brush[] ChannelBrushes =
    [
        Freeze(new SolidColorBrush(Color.FromRgb(255, 110, 110))),
        Freeze(new SolidColorBrush(Color.FromRgb(110, 230, 130))),
        Freeze(new SolidColorBrush(Color.FromRgb(110, 160, 255)))
    ];
    private static readonly string[] ChannelNames = ["Red", "Green", "Blue"];

    internal static async Task<BitmapSource> RenderPreviewAsync(BitmapSource image)
    {
        var raster = await Task.Run(() =>
        {
            var source = image.Format == PixelFormats.Bgra32 ? image
                : new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
            var pixels = new byte[source.PixelWidth * source.PixelHeight * 4];
            source.CopyPixels(pixels, source.PixelWidth * 4, 0);
            var parade = RgbParade.Calculate(pixels, source.PixelWidth, source.PixelHeight);
            var result = new byte[RgbParadeControl.RasterWidth * 256 * 4];
            RgbParadeControl.Rasterize(parade, result);
            return result;
        });
        var plot = RenderParade(raster, Math.Max(MinimumParadeWidth, CompositeImageSize(image).Width));
        return RenderComposite(image, "Current original preview", plot, "RGB parade of the current original preview", labelImages: false);
    }

    /// <summary>
    /// Measures the photo or video, renders images A and B, and builds the prompt. Call it on the UI thread: the images are
    /// rendered there, and the decoding, statistics, and encoding run on the thread pool.
    /// </summary>
    public static async Task<LlmPrompt> GatherAsync(LlmPromptRequest request, IProgress<string>? progress = null,
        CancellationToken token = default, string additionalDetails = "")
    {
        ArgumentNullException.ThrowIfNull(request);
        if ((request.Photo is null) == (request.Video is null))
            throw new ArgumentException("Describe either a photo frame or a video.", nameof(request));
        if (request.RotationDegrees is not (0 or 90 or 180 or 270))
            throw new ArgumentOutOfRangeException(nameof(request), "Rotation must be a multiple of 90 degrees.");
        var measurement = request.Video is { } video
            ? await MeasureVideoAsync(request, video, progress, token)
            : await Task.Run(() => MeasurePhoto(request, request.Photo!, token), token);
        token.ThrowIfCancellationRequested();
        var input = measurement.Input;
        var image = measurement.ImageA;
        var parade = RenderParade(measurement.ParadeRaster, Math.Max(MinimumParadeWidth, CompositeImageSize(image).Width));
        var composite = RenderComposite(image, LlmPromptBuilder.ImageACaption(input), parade, LlmPromptBuilder.ImageBCaption);
        var preview = RenderComposite(image, LlmPromptBuilder.ImageACaption(input), parade, LlmPromptBuilder.ImageBCaption, labelImages: false);
        return await Task.Run(() =>
        {
            var images = new Dictionary<string, PromptImageData>
            {
                ["a"] = new("image/jpeg", Encode(new JpegBitmapEncoder { QualityLevel = 90 },
                    new FormatConvertedBitmap(image, PixelFormats.Bgr24, null, 0)), image.PixelWidth, image.PixelHeight),
                ["b"] = new("image/png", Encode(new PngBitmapEncoder(), parade), parade.PixelWidth, parade.PixelHeight)
            };
            token.ThrowIfCancellationRequested();
            var document = LlmPromptBuilder.Build(input, additionalDetails: additionalDetails);
            return new LlmPrompt(input.FileName, LlmPromptBuilder.Headline(input),
                document.ToMarkdown(), PromptDocument.ToClipboardHtml(document.ToHtml(images)), composite,
                Encode(new PngBitmapEncoder(), composite), preview);
        }, token);
    }

    private static Measurement MeasurePhoto(LlmPromptRequest request, PhotoFrame photo, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var frame = PhotoService.Load(request.Path, preview: true, StatisticsEdge);
        var statistics = ImageStatistics.Calculate(frame.Pixels, frame.Width, frame.Height, token);
        var capture = PhotoService.ReadCaptureInfo(request.Path);
        return Measure(request, photo, [new(null, statistics)], 0, request.Settings, null, capture, token);
    }

    private static async Task<Measurement> MeasureVideoAsync(LlmPromptRequest request, VideoInfo video, IProgress<string>? progress,
        CancellationToken token)
    {
        var source = video with { FullResolutionPreview = false };
        source.ValidateTrim();
        double first = source.TrimStartSeconds, last = source.LastFrameSeconds;
        double Snap(double seconds) => Math.Clamp(
            Math.Round(seconds * source.FrameRate, MidpointRounding.AwayFromZero) / source.FrameRate, first, last);
        if (!double.IsFinite(request.VideoSeconds))
            throw new ArgumentOutOfRangeException(nameof(request), "The selected video time must be finite.");
        double imageSeconds = Math.Clamp(
            Math.Round(request.VideoSeconds * source.FrameRate, MidpointRounding.AwayFromZero) / source.FrameRate,
            0, Math.Max(0, source.DurationSeconds - 1 / source.FrameRate));
        double[] times = VideoSampleFractions.Select(fraction => Snap(first + (last - first) * fraction))
            .Append(imageSeconds).Distinct().Order().ToArray();
        int imageFrame = Array.IndexOf(times, imageSeconds);
        double scale = Math.Min(1, (double)StatisticsEdge / Math.Max(source.Width, source.Height));
        var measured = source with
        {
            Width = Math.Max(1, (int)Math.Round(source.Width * scale)),
            Height = Math.Max(1, (int)Math.Round(source.Height * scale))
        };
        var statistics = new ImageStatistics[times.Length];
        PhotoFrame? image = null;
        int completed = 0, total = times.Length + 1;
        string Status(int done) => $"Gathering AI prompt: {done} of {total} frames read. Esc cancels.";
        progress?.Report(Status(0));
        var details = VideoService.ProbeCaptureDetailsAsync(source.Path, token);
        int measuredBytes = checked(measured.Width * measured.Height * 4);
        var buffers = new System.Collections.Concurrent.ConcurrentBag<byte[]>();
        // Index -1 reads image A at preview size; the others measure statistics. Each is an independent FFmpeg seek.
        var reads = Parallel.ForEachAsync(Enumerable.Range(-1, total), new ParallelOptions
        {
            CancellationToken = token,
            MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 4, 1, 4)
        }, async (i, readToken) =>
        {
            if (i < 0)
                image = await VideoService.ReadFrameAsync(source, imageSeconds, preview: true, readToken).ConfigureAwait(false);
            else
            {
                byte[] pixels = buffers.TryTake(out var reused) ? reused : GC.AllocateUninitializedArray<byte>(measuredBytes);
                try
                {
                    var frame = await VideoService.ReadFrameIntoAsync(measured, times[i], preview: false, pixels, readToken).ConfigureAwait(false);
                    statistics[i] = ImageStatistics.Calculate(frame.Pixels, frame.Width, frame.Height, readToken);
                }
                finally
                {
                    buffers.Add(pixels);
                }
            }
            progress?.Report(Status(Interlocked.Increment(ref completed)));
        });
        await Task.WhenAll(details, reads).ConfigureAwait(false);
        var capture = await details.ConfigureAwait(false);
        var frames = new LlmPromptFrame[times.Length];
        for (int i = 0; i < times.Length; i++)
            frames[i] = new(times[i], statistics[i]);
        var current = request.Keyframes.Count == 0 ? request.Settings
            : new CorrectionTimeline(request.Keyframes).Evaluate(imageSeconds, request.Settings);
        return Measure(request, image!, frames, imageFrame, current, capture, null, token);
    }

    private static Measurement Measure(LlmPromptRequest request, PhotoFrame image, LlmPromptFrame[] frames, int imageFrame,
        CorrectionSettings current, VideoCaptureDetails? videoDetails, PhotoCaptureInfo? photoDetails, CancellationToken token)
    {
        var parade = RgbParade.Calculate(image.Pixels, image.Width, image.Height, request.RotationDegrees, token);
        byte[] raster = new byte[RgbParadeControl.RasterWidth * 256 * 4];
        RgbParadeControl.Rasterize(parade, raster);
        var bitmap = image.ToBitmap(request.RotationDegrees);
        var input = new LlmPromptInput
        {
            FileName = Path.GetFileName(request.Path),
            MediaSummary = request.MediaSummary,
            SourceWidth = request.SourceWidth,
            SourceHeight = request.SourceHeight,
            RotationDegrees = request.RotationDegrees,
            Video = request.Video,
            VideoDetails = videoDetails,
            PhotoDetails = photoDetails,
            PreviouslyEdited = request.PreviouslyEdited,
            Feet = request.Feet,
            Frames = frames,
            ImageFrame = imageFrame,
            ImageWidth = bitmap.PixelWidth,
            ImageHeight = bitmap.PixelHeight,
            Current = current,
            Loaded = request.Loaded,
            Keyframes = request.Keyframes
        };
        return new(input, bitmap, raster);
    }

    /// <summary>Image A's size in the composite: the whole image, scaled down to fit 1280 x 960.</summary>
    internal static (int Width, int Height) CompositeImageSize(BitmapSource image)
    {
        double scale = Math.Min(1, Math.Min((double)CompositeImageWidth / image.PixelWidth, (double)CompositeImageHeight / image.PixelHeight));
        return (Math.Max(1, (int)Math.Round(image.PixelWidth * scale)), Math.Max(1, (int)Math.Round(image.PixelHeight * scale)));
    }

    /// <summary>
    /// Draws an <see cref="RgbParadeControl.Rasterize"/> raster as image B: red, green, and blue panels, level 0 at the bottom and
    /// 255 at the top, with gridlines at 64, 128, and 191.
    /// </summary>
    internal static BitmapSource RenderParade(byte[] raster, int width)
    {
        const int left = 44, right = 12, bottom = 30;
        int height = (int)Math.Round(width * 0.375);
        var trace = BitmapSource.Create(RgbParadeControl.RasterWidth, 256, 96, 96, PixelFormats.Bgra32, null, raster,
            RgbParadeControl.RasterWidth * 4);
        trace.Freeze();
        var plot = new Rect(left, ParadeTop, width - left - right, height - ParadeTop - bottom);
        var visual = new DrawingVisual();
        // Each parade column and level stays a sharp block instead of blurring into its neighbors.
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.NearestNeighbor);
        using (var context = visual.RenderOpen())
        {
            context.DrawRectangle(Brushes.Black, null, new Rect(0, 0, width, height));
            context.DrawImage(trace, plot);
            context.DrawRectangle(null, GridPen, new Rect(plot.Left - 0.5, plot.Top - 0.5, plot.Width + 1, plot.Height + 1));
            var title = Text("RGB parade of image A", CaptionFont, 15, CaptionBrush);
            context.DrawText(title, new Point(left, (ParadeTop - title.Height) / 2));
            foreach (int level in new[] { 0, 64, 128, 191, 255 })
            {
                double y = Math.Floor(plot.Top + (255.5 - level) / 256 * plot.Height) + 0.5;
                if (level is not (0 or 255))
                    context.DrawLine(GridPen, new Point(plot.Left, y), new Point(plot.Right, y));
                var label = Text(level.ToString(CultureInfo.InvariantCulture), LabelFont, 12, LabelBrush);
                context.DrawText(label, new Point(plot.Left - 6 - label.Width, y - label.Height / 2));
            }
            for (int channel = 0; channel < 3; channel++)
            {
                double x = plot.Left + channel * plot.Width / 3;
                if (channel > 0)
                    context.DrawLine(GridPen, new Point(Math.Floor(x) + 0.5, plot.Top), new Point(Math.Floor(x) + 0.5, plot.Bottom));
                var label = Text(ChannelNames[channel], CaptionFont, 13, ChannelBrushes[channel]);
                context.DrawText(label, new Point(x + plot.Width / 6 - label.Width / 2, plot.Bottom + 6));
            }
        }
        return Render(visual, width, height);
    }

    /// <summary>
    /// Image A above image B, each under its caption, on one picture for apps that accept a single image. Image A is tagged in
    /// its top-right corner and image B in its header strip; the separately embedded images A and B are not tagged.
    /// </summary>
    internal static BitmapSource RenderComposite(BitmapSource image, string imageCaption, BitmapSource parade, string paradeCaption, bool labelImages = true)
    {
        if (!labelImages)
        {
            imageCaption = imageCaption.Replace("Image A: ", "", StringComparison.Ordinal);
            paradeCaption = paradeCaption.Replace("Image B: ", "", StringComparison.Ordinal).Replace(" of image A", "", StringComparison.Ordinal);
        }
        var (imageWidth, imageHeight) = CompositeImageSize(image);
        int content = Math.Max(imageWidth, parade.PixelWidth);
        var first = Text(imageCaption, CaptionFont, 15, CaptionBrush, content);
        var second = Text(paradeCaption, CaptionFont, 15, CaptionBrush, content);
        int firstHeight = (int)Math.Ceiling(first.Height), secondHeight = (int)Math.Ceiling(second.Height);
        int width = content + 2 * Padding;
        int height = Padding + firstHeight + CaptionGap + imageHeight + SectionGap + secondHeight + CaptionGap + parade.PixelHeight + Padding;
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        using (var context = visual.RenderOpen())
        {
            context.DrawRectangle(CompositeBackground, null, new Rect(0, 0, width, height));
            int y = Padding;
            context.DrawText(first, new Point(Padding, y));
            y += firstHeight + CaptionGap;
            var imageRect = new Rect(Padding + (content - imageWidth) / 2, y, imageWidth, imageHeight);
            context.DrawImage(image, imageRect);
            if (labelImages)
            {
                double imageBadge = Math.Clamp(Math.Min(imageWidth, imageHeight) * 0.05, 9, 22);
                DrawBadge(context, "Image A", imageBadge, imageRect.Right - imageBadge * 0.4, imageRect.Top + imageBadge * 0.4, centered: false);
            }
            y += imageHeight + SectionGap;
            context.DrawText(second, new Point(Padding, y));
            y += secondHeight + CaptionGap;
            var paradeRect = new Rect(Padding + (content - parade.PixelWidth) / 2, y, parade.PixelWidth, parade.PixelHeight);
            context.DrawImage(parade, paradeRect);
            // Centered in the parade's header strip, so it never covers a trace.
            if (labelImages)
                DrawBadge(context, "Image B", 22, paradeRect.Right - 12, paradeRect.Top + ParadeTop / 2.0, centered: true);
        }
        return Render(visual, width, height);
    }

    // A labeled tag ending at x = right, either starting at y = top or vertically centered on it.
    private static void DrawBadge(DrawingContext context, string label, double size, double right, double top, bool centered)
    {
        var text = Text(label, CaptionFont, size, CaptionBrush);
        double padX = size * 0.5, padY = size * 0.2, badgeHeight = text.Height + 2 * padY;
        var badge = new Rect(right - text.Width - 2 * padX, centered ? top - badgeHeight / 2 : top, text.Width + 2 * padX, badgeHeight);
        context.DrawRoundedRectangle(BadgeBackground, BadgePen, badge, size * 0.3, size * 0.3);
        context.DrawText(text, new Point(badge.Left + padX, badge.Top + padY));
    }

    internal static BitmapSource Render(Visual visual, int width, int height)
    {
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    private static FormattedText Text(string text, Typeface typeface, double size, Brush brush, double maximumWidth = 0)
    {
        var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, size, brush, 1.0);
        if (maximumWidth > 0)
            formatted.MaxTextWidth = maximumWidth;
        return formatted;
    }

    internal static byte[] Encode(BitmapEncoder encoder, BitmapSource source)
    {
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static T Freeze<T>(T value) where T : Freezable
    {
        value.Freeze();
        return value;
    }

    private sealed record Measurement(LlmPromptInput Input, BitmapSource ImageA, byte[] ParadeRaster);
}

internal static class LlmPromptClipboard
{
    /// <summary>Receives the data to copy. Tests replace it so they never touch the shared clipboard.</summary>
    internal static Action<IDataObject> Sink { get; set; } = data => Clipboard.SetDataObject(data, copy: true);

    /// <summary>
    /// All holds the markdown as text, CF_HTML with images A and B embedded, and the combined image as a bitmap and as PNG, so
    /// each app can paste the richest form it accepts. Text and Image hold only those parts.
    /// </summary>
    internal static DataObject CreateData(LlmPrompt prompt, LlmPromptParts parts)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        return CreateData(prompt.Markdown, prompt.ClipboardHtml, prompt.Composite, prompt.CompositePng, parts);
    }

    internal static DataObject CreateData(string markdown, string clipboardHtml, BitmapSource image, byte[] png, LlmPromptParts parts)
    {
        var data = new DataObject();
        if (parts != LlmPromptParts.Image)
            data.SetText(markdown.ReplaceLineEndings("\r\n"), TextDataFormat.UnicodeText);
        if (parts == LlmPromptParts.All)
            data.SetData(DataFormats.Html, clipboardHtml, autoConvert: false);
        if (parts != LlmPromptParts.Text)
        {
            data.SetImage(image);
            // Browsers read the registered PNG format first, which keeps the colors exact.
            data.SetData("PNG", new MemoryStream(png, writable: false), autoConvert: false);
        }
        return data;
    }

    /// <summary>Returns null after copying, or the reason the clipboard refused the data.</summary>
    internal static string? Copy(LlmPrompt prompt, LlmPromptParts parts) => Copy(CreateData(prompt, parts));

    internal static string? Copy(IDataObject data)
    {
        try
        {
            Sink(data);
            return null;
        }
        catch (ExternalException ex)
        {
            return ex.Message;
        }
    }
}
