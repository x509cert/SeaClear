using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DiveClear.Core;
using static DiveClear.App.LlmPromptBuilder;
using static System.FormattableString;

namespace DiveClear.App;

internal sealed record CritiqueFrame(double? Seconds, BitmapSource Image, byte[] Jpeg, string Levels, int Priority)
{
    public bool IsSelected => Seconds.HasValue && Priority == 0;
    public string Caption => Seconds is double time ? Clock(time) + (IsSelected ? " (selected)" : "") : "Edited photo";
}

internal sealed record CritiquePrompt(string Capture, CritiqueFrame[] Frames)
{
    internal const int MaxFrames = 20;
    internal static string FilePath => Path.Combine(AppContext.BaseDirectory, "UnderwaterCritique.md");

    internal CritiquePrompt WithFrameCount(int count)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, Frames.Length);
        // Choose by sampling priority, but keep the same source order for preview, prompt, clipboard and upload.
        return this with { Frames = Frames.Where(frame => frame.Priority < count).ToArray() };
    }

    private BitmapSource ClipboardImage()
    {
        if (Frames.Length == 1)
            return Frames[0].Image;
        var first = Frames[0].Image;
        int columns = Math.Clamp((int)Math.Round(Math.Sqrt(Frames.Length * (double)first.PixelHeight / first.PixelWidth)), 1, Frames.Length);
        int rows = (Frames.Length + columns - 1) / columns;
        const int edge = 640;
        double scale = (double)edge / Math.Max(first.PixelWidth, first.PixelHeight);
        int width = (int)Math.Round(first.PixelWidth * scale), height = (int)Math.Round(first.PixelHeight * scale);
        var visual = new DrawingVisual();
        var font = new Typeface("Segoe UI");
        using (var context = visual.RenderOpen())
        {
            context.DrawRectangle(Brushes.Black, null, new Rect(0, 0, columns * (width + 8), rows * (height + 44)));
            for (int i = 0; i < Frames.Length; i++)
            {
                int x = i % columns * (width + 8) + 4, y = i / columns * (height + 44);
                var caption = new FormattedText($"{i + 1}   {Frames[i].Caption}", System.Globalization.CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight, font, 24, Frames[i].IsSelected ? Brushes.Turquoise : Brushes.White, 1);
                if (caption.Width > width)
                    caption.SetFontSize(24 * width / caption.Width);
                context.DrawText(caption, new Point(x, y + 4));
                context.DrawImage(Frames[i].Image, new Rect(x, y + 40, width, height));
            }
        }
        return LlmPromptService.Render(visual, columns * (width + 8), rows * (height + 44));
    }

    internal string? Copy(PromptDocument document)
    {
        var preview = ClipboardImage();
        var blocks = document.Blocks.ToList();
        var images = new Dictionary<string, PromptImageData>();
        for (int i = 0; i < Frames.Length; i++)
        {
            var frame = Frames[i];
            string key = $"frame{i}";
            blocks.Add(new PromptImage(key, frame.Caption));
            images[key] = new("image/jpeg", frame.Jpeg, frame.Image.PixelWidth, frame.Image.PixelHeight);
        }
        var html = PromptDocument.ToClipboardHtml(new PromptDocument(blocks).ToHtml(images));
        return LlmPromptClipboard.Copy(LlmPromptClipboard.CreateData(document.ToMarkdown(), html, preview,
            LlmPromptService.Encode(new PngBitmapEncoder(), preview), LlmPromptParts.All));
    }

    internal PromptDocument Build(string intent, string? templatePath = null)
    {
        bool video = Frames[0].Seconds is not null;
        var details = new List<PromptBlock> { new PromptParagraph(Capture) };
        if (!string.IsNullOrWhiteSpace(intent))
            details.Add(new PromptParagraph("Photographer's intent or question: " + intent.Trim()));
        details.Add(new PromptParagraph("Edited sRGB previews in attachment order. Each channel shows mean, p1-p99 and percent clipped at 255."));
        details.Add(new PromptList(Frames.Select(frame => $"{frame.Caption}: {frame.Levels}").ToArray(), Numbered: true));
        var template = LlmPromptTemplate.Load(templatePath ?? FilePath, new Dictionary<string, string>(),
            new Dictionary<string, IReadOnlyList<PromptBlock>> { ["{{media}}"] = details }, video);
        return template.Blocks.Contains(details[0]) ? template : new([.. template.Blocks, .. details]);
    }

    internal static Task<CritiquePrompt> GatherAsync(LlmPromptRequest request, IProgress<int> progress, CancellationToken token) =>
        Task.Run(async () =>
        {
            var capture = Summary(request.MediaSummary);
            var timeline = new CorrectionTimeline(request.Keyframes);
            CritiqueFrame Prepare(PhotoFrame raw, double? seconds, int priority)
            {
                var settings = seconds.HasValue ? timeline.Evaluate(seconds.Value, request.Settings) : request.Settings;
                var corrected = PhotoService.Correct(raw, settings, token);
                var stats = ImageStatistics.Calculate(corrected.Pixels, corrected.Width, corrected.Height, token);
                static string Channel(ChannelStatistics c) => Invariant($"{c.Mean:0.#}, {c.P1}-{c.P99}, {c.ClippedPercent:0.##}%");
                var image = corrected.ToBitmap(request.RotationDegrees);
                byte[] jpeg = LlmPromptService.Encode(new JpegBitmapEncoder { QualityLevel = 90 },
                    new FormatConvertedBitmap(image, PixelFormats.Bgr24, null, 0));
                return new(seconds, image, jpeg,
                    $"R {Channel(stats.Red)}; G {Channel(stats.Green)}; B {Channel(stats.Blue)}", priority);
            }

            if (request.Video is not { } video)
            {
                var photo = PhotoService.ReadCaptureInfo(request.Path);
                if (photo.FlashFired is bool fired)
                    capture += fired ? " | Flash fired" : " | Camera flash did not fire (external strobe unknown)";
                if (photo.WhiteBalance is { } balance)
                    capture += $" | White balance: {balance}";
                return new CritiquePrompt(capture, [Prepare(request.Photo!, null, 0)]);
            }

            capture += $" | Retained range: {Clock(video.TrimStartSeconds)} to {Clock(video.EndSeconds)} (source time)";
            if (await VideoService.ProbeCaptureDetailsAsync(request.Path, token) is { } stream)
            {
                capture += $" | {stream.Codec}, {stream.BitsPerChannel} bits per channel";
                foreach (var tag in stream.Tags.Where(tag => tag.Key.EndsWith("model", StringComparison.Ordinal)))
                    capture += $" | Camera: {Name(tag.Value)}";
            }
            var samples = await SampleAsync(video, request.VideoSeconds, progress, token);
            var frames = samples.Select(sample => Prepare(sample.Frame, sample.Seconds, sample.Priority)).ToArray();
            return new CritiquePrompt(capture, frames);
        }, token);

    private sealed record Sample(double Seconds, PhotoFrame Frame, int Priority);

    private static async Task<IEnumerable<Sample>> SampleAsync(VideoInfo video, double selected,
        IProgress<int> progress, CancellationToken token)
    {
        double first = video.TrimStartSeconds, last = video.LastFrameSeconds;
        selected = Math.Clamp(selected, first, last);
        long firstIndex = (long)Math.Round(first * video.FrameRate);
        long lastIndex = (long)Math.Round(last * video.FrameRate);
        // FFmpeg seeks to the first frame at or after the requested time. Keep the editor's exact seek for that frame.
        long selectedIndex = Math.Clamp((long)Math.Ceiling(selected * video.FrameRate - 1e-6), firstIndex, lastIndex);
        var samples = new SortedDictionary<long, Sample>();
        async Task Read(long index)
        {
            double time = index == selectedIndex ? selected : Math.Clamp(index / video.FrameRate, first, last);
            var frame = await VideoService.ReadThumbnailAsync(video, time, token, maximumEdge: 896);
            samples.Add(index, new(time, frame, samples.Count));
            progress.Report(samples.Count);
        }

        // Every prefix includes the selection, followed by the farthest endpoint and then the other endpoint.
        await Read(selectedIndex);
        foreach (long index in new[] { firstIndex, lastIndex }.OrderByDescending(index => Math.Abs(index - selectedIndex)))
            if (!samples.ContainsKey(index))
                await Read(index);
        while (samples.Count < MaxFrames && samples.Count <= lastIndex - firstIndex)
        {
            // Fill the widest gaps, reserving every third sample for the largest visible change.
            bool followChange = (samples.Count + 1) % 3 == 0;
            var best = samples.Zip(samples.Skip(1))
                .Where(pair => pair.Second.Key - pair.First.Key > 1)
                .OrderByDescending(pair => followChange ? Difference(pair.First.Value.Frame.Pixels, pair.Second.Value.Frame.Pixels) : 0)
                .ThenByDescending(pair => pair.Second.Key - pair.First.Key)
                .First();
            await Read(best.First.Key + (best.Second.Key - best.First.Key) / 2);
        }
        return samples.Values;
    }

    private static long Difference(byte[] a, byte[] b)
    {
        long difference = 0;
        for (int i = 0; i < a.Length; i += 4 * 17)
            difference += Math.Abs(a[i] - b[i]) + Math.Abs(a[i + 1] - b[i + 1]) + Math.Abs(a[i + 2] - b[i + 2]);
        return difference;
    }
}
