using System.Windows.Media.Imaging;
using DiveClear.Core;

namespace DiveClear.App;

public sealed partial class EditorViewModel
{
    private sealed record ReferenceFrame(ColorReference Color, double Seconds, CorrectionSettings Settings);
    private sealed record ReferenceMatch(ClipSample[] Samples, CorrectionSettings[] Before, CorrectionSettings[] Matched,
        CorrectionKeyframe[] PreviousKeyframes, CorrectionSettings PreviousSettings, int LimitedFrames);

    private ReferenceFrame? colorReference;
    private ReferenceMatch? referenceMatch;
    private CancellationTokenSource? referenceMatchCancellation;
    private bool applyingReferenceMatch;
    private double referenceMatchStrength = 100;
    private int? referenceMatchProgressPercent;
    private BitmapSource? referenceMatchPreview;
    private string referenceMatchStatus = "Choose a frame whose color you like, then use it as the reference.";

    public bool CanCaptureColorReference => CanSetCorrectionKeyframe;
    public bool CanMatchColorReference => CanAnalyzeClip && colorReference is not null;
    public bool IsMatchingColor => referenceMatchCancellation is not null;
    public int? ReferenceMatchProgressPercent
    {
        get => referenceMatchProgressPercent;
        private set
        {
            if (referenceMatchProgressPercent == value)
                return;
            referenceMatchProgressPercent = value;
            Notify();
        }
    }
    private bool isColorMatchComplete;
    public bool IsColorMatchComplete
    {
        get => isColorMatchComplete;
        private set
        {
            if (isColorMatchComplete == value)
                return;
            isColorMatchComplete = value;
            Notify();
        }
    }
    public bool CanChangeMatchStrength => CanEdit && IsVideo && !IsPlaying && !IsSeeking;
    public BitmapSource? ColorReferencePreview => referenceMatchPreview;
    public string ColorReferenceLabel => colorReference is null ? "No reference selected"
        : $"Reference: {TimeSpan.FromSeconds(colorReference.Seconds):hh\\:mm\\:ss\\.fff}";
    public string ReferenceMatchStatus { get => referenceMatchStatus; private set { referenceMatchStatus = value; Notify(); } }
    public double ReferenceMatchStrength
    {
        get => referenceMatchStrength;
        set
        {
            if (!double.IsFinite(value) || value is < 0 or > 100)
                throw new ArgumentOutOfRangeException(nameof(value));
            if (!CanChangeMatchStrength || referenceMatchStrength == value)
                return;
            referenceMatchStrength = value;
            Notify();
            if (referenceMatch is not null)
                ApplyReferenceMatchStrength();
        }
    }

    public async Task CaptureColorReferenceAsync()
    {
        if (!CanCaptureColorReference || original is null || disposed)
            return;
        var frame = original with { Pixels = original.Pixels.ToArray() };
        var chosen = settings;
        string? path = sourcePath;
        double seconds = framePosition;
        int rotation = rotationDegrees;
        using var cancellation = new CancellationTokenSource();
        referenceMatchCancellation = cancellation;
        IsColorMatchComplete = false;
        ReferenceMatchProgressPercent = null;
        IsBusy = true;
        NotifyReferenceMatch();
        try
        {
            ReferenceMatchStatus = "Capturing the reference look...";
            var captured = await Task.Run(() =>
            {
                var color = ColorProcessor.CaptureColorReference(frame.Pixels, frame.Width, frame.Height, chosen, cancellation.Token);
                var preview = PhotoService.Correct(frame, chosen, cancellation.Token).ToBitmap(rotation);
                return (Color: color, Preview: preview);
            }, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            if (disposed || sourcePath != path || settings != chosen || framePosition != seconds)
                return;
            colorReference = new(captured.Color, seconds, chosen);
            referenceMatchPreview = captured.Preview;
            InvalidateReferenceMatch();
            ReferenceMatchStatus = "Reference saved. Match clip adjusts color across the retained video range.";
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            if (!disposed)
                ReferenceMatchStatus = "Reference capture cancelled; the previous reference is unchanged.";
        }
        catch (Exception ex) when (IsPhotoError(ex))
        {
            if (!disposed)
                ReferenceMatchStatus = $"Could not capture reference: {ex.Message}";
        }
        finally
        {
            referenceMatchCancellation = null;
            IsBusy = false;
            NotifyReferenceMatch();
        }
    }

    public async Task MatchColorReferenceAsync()
    {
        if (!CanMatchColorReference || video is null || colorReference is null || disposed)
            return;
        PausePlayback();
        var source = video with { FullResolutionPreview = false };
        var reference = colorReference;
        var existingTimeline = correctionTimeline;
        // Re-running at another strength must start from the original edits, not compound the previous match.
        var previousKeys = referenceMatch?.PreviousKeyframes ?? correctionKeyframes.ToArray();
        var previousSettings = referenceMatch?.PreviousSettings ?? settings;
        var timeline = previousKeys.Length == 0 ? null : new CorrectionTimeline(previousKeys);
        double first = VideoMinimum, last = VideoMaximum, halfFrame = 0.5 / source.FrameRate;
        bool InRange(CorrectionKeyframe key) => key.Seconds >= first - halfFrame && key.Seconds <= last + halfFrame;
        var required = previousKeys.Where(InRange).Select(key => key.Seconds).Append(reference.Seconds);
        var samples = ClipAnalysis.PlanSamples(first, last, source.FrameRate, required);
        var bases = Array.ConvertAll(samples, sample => timeline?.Evaluate(sample.Seconds, previousSettings) ?? previousSettings);
        var fits = new CorrectionSettings[samples.Length];
        using var cancellation = new CancellationTokenSource();
        referenceMatchCancellation = cancellation;
        IsColorMatchComplete = false;
        ReferenceMatchProgressPercent = 0;
        IsBusy = true;
        NotifyReferenceMatch();
        try
        {
            int completed = 0, limited = 0;
            var (width, height) = source.PreviewSize;
            int frameBytes = checked(width * height * 4);
            async Task<ReferenceMatchFit> FitAt(double seconds, CorrectionSettings basis, CancellationToken token)
            {
                byte[] pixels = FrameBufferCache.Rent(frameBytes);
                try
                {
                    await VideoService.ReadFrameIntoAsync(source, seconds, pixels, token).ConfigureAwait(false);
                    var fit = ColorProcessor.MatchColorReference(pixels, width, height, basis, reference.Color, token: token);
                    return Math.Abs(seconds - reference.Seconds) < halfFrame && basis == reference.Settings
                        ? fit with { Settings = reference.Settings } : fit;
                }
                finally { FrameBufferCache.Return(pixels); }
            }
            int planned = samples.Length, lastReported = -1;
            void ReportSampling(int done)
            {
                if (done <= lastReported || disposed || !ReferenceEquals(referenceMatchCancellation, cancellation) || cancellation.IsCancellationRequested)
                    return;
                lastReported = done;
                ReferenceMatchProgressPercent = (int)(50d * done / planned);
                ReferenceMatchStatus = Status = $"Matching color: {done} of {planned} frames. Cancel or press Esc to stop.";
            }
            ReportSampling(0);
            IProgress<int> progress = new Progress<int>(ReportSampling);
            await Parallel.ForEachAsync(Enumerable.Range(0, samples.Length), new ParallelOptions
            {
                CancellationToken = cancellation.Token,
                MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 4, 1, 4)
            }, async (i, token) =>
            {
                var fit = await FitAt(samples[i].Seconds, bases[i], token).ConfigureAwait(false);
                fits[i] = fit.Settings;
                if (fit.IsLimited)
                    Interlocked.Increment(ref limited);
                progress.Report(Interlocked.Increment(ref completed));
            });
            ReportSampling(planned);
            var analyzed = samples.Select((sample, i) => (Sample: sample, Before: bases[i], Matched: fits[i]))
                .ToDictionary(item => item.Sample.Seconds);
            var intervals = new Queue<(double Left, double Right)>(samples.Zip(samples.Skip(1),
                (left, right) => (left.Seconds, right.Seconds)));
            double refinedSeconds = 0;
            while (intervals.TryDequeue(out var interval) && analyzed.Count < ClipAnalysis.MaximumSamples * 4)
            {
                cancellation.Token.ThrowIfCancellationRequested();
                var left = analyzed[interval.Left];
                var right = analyzed[interval.Right];
                static double Difference(CorrectionSettings a, CorrectionSettings b) => Math.Max(Math.Abs(a.RedGain - b.RedGain),
                    Math.Max(Math.Abs(a.GreenGain - b.GreenGain), Math.Abs(a.BlueGain - b.BlueGain)));
                double span = interval.Right - interval.Left;
                double middle = Math.Round((interval.Left + interval.Right) / 2 * source.FrameRate) / source.FrameRate;
                if (span > 1.01 / source.FrameRate && Difference(left.Matched, right.Matched) >= 0.06
                    && middle > interval.Left && middle < interval.Right && !analyzed.ContainsKey(middle))
                {
                    ReferenceMatchStatus = Status = $"Refining color changes: {analyzed.Count} frames sampled. Cancel or press Esc to stop.";
                    var basis = timeline?.Evaluate(middle, previousSettings) ?? previousSettings;
                    var fit = await FitAt(middle, basis, cancellation.Token);
                    if (fit.IsLimited)
                        limited++;
                    analyzed.Add(middle, (new(middle, false), basis, fit.Settings));
                    var expected = new CorrectionTimeline([new(interval.Left, left.Matched), new(interval.Right, right.Matched)])
                        .Evaluate(middle, basis);
                    if (Difference(expected, fit.Settings) > 0.025)
                    {
                        intervals.Enqueue((interval.Left, middle));
                        intervals.Enqueue((middle, interval.Right));
                        continue;
                    }
                }
                // Only settled spans count: a subdivided span is credited when its children finish.
                refinedSeconds += span;
                ReferenceMatchProgressPercent = Math.Min(99, 50 + (int)(50 * refinedSeconds / (last - first)));
            }
            var ordered = analyzed.Values.OrderBy(item => item.Sample.Seconds).ToArray();
            samples = ordered.Select(item => item.Sample).ToArray();
            bases = ordered.Select(item => item.Before).ToArray();
            fits = ordered.Select(item => item.Matched).ToArray();
            cancellation.Token.ThrowIfCancellationRequested();
            if (disposed || !ReferenceEquals(colorReference, reference) || !ReferenceEquals(correctionTimeline, existingTimeline)
                || video?.Path != source.Path || VideoMinimum != first || VideoMaximum != last)
                return;
            referenceMatch = new(samples, bases, fits, previousKeys, previousSettings, limited);
            ApplyReferenceMatchStrength();
            ReferenceMatchProgressPercent = 100;
            IsColorMatchComplete = true;
        }
        catch (Exception ex) when (cancellation.IsCancellationRequested && (ex is OperationCanceledException || IsPhotoError(ex)))
        {
            if (!disposed)
                ReferenceMatchStatus = Status = "Color matching cancelled; edits and keyframes unchanged.";
        }
        catch (Exception ex) when (IsPhotoError(ex))
        {
            if (!disposed)
                ReferenceMatchStatus = Status = $"Could not match color; edits and keyframes unchanged: {ex.Message}";
        }
        finally
        {
            referenceMatchCancellation = null;
            if (!IsColorMatchComplete)
                ReferenceMatchProgressPercent = null;
            IsBusy = false;
            NotifyReferenceMatch();
        }
    }

    public void CancelColorMatch() => referenceMatchCancellation?.Cancel();

    private void ApplyReferenceMatchStrength()
    {
        if (referenceMatch is not { } match)
            return;
        using var edit = TrackEdit();
        double strength = referenceMatchStrength / 100;
        var fits = match.Before.Select((before, i) => before with
        {
            RedGain = before.RedGain + (match.Matched[i].RedGain - before.RedGain) * strength,
            GreenGain = before.GreenGain + (match.Matched[i].GreenGain - before.GreenGain) * strength,
            BlueGain = before.BlueGain + (match.Matched[i].BlueGain - before.BlueGain) * strength
        }).ToArray();
        var keys = strength == 0 ? match.PreviousKeyframes : match.PreviousKeyframes
            .Where(key => key.Seconds < match.Samples[0].Seconds - VideoFrameStep / 2
                || key.Seconds > match.Samples[^1].Seconds + VideoFrameStep / 2)
            .Concat(ClipAnalysis.BuildKeyframes(match.Samples, fits, preserveRequiredFits: true))
            .OrderBy(key => key.Seconds).ToArray();
        applyingReferenceMatch = true;
        updatingCorrectionKeyframes = true;
        try
        {
            correctionKeyframes.ReplaceAll(keys);
            var previous = settings;
            settings = match.PreviousSettings;
            RebuildCorrectionTimeline();
            settings = correctionTimeline?.Evaluate(framePosition, settings) ?? settings;
            NotifySettingsChanged(previous);
        }
        finally
        {
            updatingCorrectionKeyframes = false;
            applyingReferenceMatch = false;
        }
        if (ShowOriginal)
            ShowOriginal = false;
        QueuePreview();
        ReferenceMatchStatus = Status = strength == 0 ? "Match strength 0%: original edits restored."
            : $"Color matched at {referenceMatchStrength:0}% using {keys.Length} editable keyframes."
                + (match.LimitedFrames > 0 ? " Some frames reached RGB gain limits; an exact match is not possible." : "")
                + " Move Strength to compare; manual adjustments keep these keyframes and end live strength adjustment.";
    }

    private void InvalidateReferenceMatch()
    {
        if (!applyingReferenceMatch)
        {
            if (referenceMatch is not null)
                ReferenceMatchStatus = "Edits changed. Match clip again to enable live strength adjustment.";
            referenceMatch = null;
            IsColorMatchComplete = false;
            ReferenceMatchProgressPercent = null;
        }
    }

    private void ClearColorReference()
    {
        referenceMatchCancellation?.Cancel();
        InvalidateReferenceMatch();
        colorReference = null;
        referenceMatchPreview = null;
        referenceMatchStrength = 100;
        ReferenceMatchStatus = "Choose a frame whose color you like, then use it as the reference.";
        NotifyReferenceMatch();
    }

    private void NotifyReferenceMatch()
    {
        Notify(nameof(CanCaptureColorReference)); Notify(nameof(CanMatchColorReference));
        Notify(nameof(IsMatchingColor)); Notify(nameof(CanChangeMatchStrength));
        Notify(nameof(ColorReferencePreview)); Notify(nameof(ColorReferenceLabel)); Notify(nameof(ReferenceMatchStrength));
    }
}
