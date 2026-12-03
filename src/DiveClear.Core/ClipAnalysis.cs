namespace DiveClear.Core;

/// <summary>A frame time to analyze. A required sample always keeps its keyframe, for example where a keyframe already exists.</summary>
public readonly record struct ClipSample(double Seconds, bool Required);

/// <summary>Plans the frames that Analyze clip fits with Auto RGB and condenses those fits into correction keyframes.</summary>
public static class ClipAnalysis
{
    public const double SampleIntervalSeconds = 2;

    /// <summary>Clips longer than two minutes get this many evenly spaced samples instead of one every two seconds.</summary>
    public const int MaximumSamples = 61;

    // A blended frame stays within about one 8-bit level of its own fit.
    private const double GainTolerance = 0.01, LuminosityTolerance = 0.0005;

    public static double SampleInterval(double first, double last)
        => Math.Max(SampleIntervalSeconds, (last - first) / (MaximumSamples - 1));

    /// <summary>
    /// Returns ascending, frame-aligned samples from <paramref name="first"/> through <paramref name="last"/>: both ends, one every
    /// <see cref="SampleInterval"/> between them, and each <paramref name="required"/> time in that range, marked required.
    /// </summary>
    public static ClipSample[] PlanSamples(double first, double last, double frameRate, IEnumerable<double> required)
    {
        if (!double.IsFinite(frameRate) || frameRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(frameRate));
        if (!double.IsFinite(first) || !double.IsFinite(last) || first < 0 || last < first)
            throw new ArgumentOutOfRangeException(nameof(last), "The analyzed range must be finite, nonnegative, and ordered.");
        ArgumentNullException.ThrowIfNull(required);
        double halfFrame = 0.5 / frameRate;
        double interval = SampleInterval(first, last);
        var candidates = new List<ClipSample>();
        for (int i = 0; first + i * interval < last - halfFrame; i++)
            candidates.Add(new(Snap(first + i * interval), false));
        candidates.Add(new(Snap(last), false));
        foreach (double seconds in required)
            if (double.IsFinite(seconds) && seconds >= first - halfFrame && seconds <= last + halfFrame)
                candidates.Add(new(Snap(seconds), true));
        candidates.Sort((a, b) => a.Seconds.CompareTo(b.Seconds));
        var samples = new List<ClipSample>(candidates.Count);
        foreach (var sample in candidates)
        {
            if (samples.Count > 0 && sample.Seconds - samples[^1].Seconds < halfFrame)
                samples[^1] = samples[^1] with { Required = samples[^1].Required || sample.Required };
            else
                samples.Add(sample);
        }
        return [.. samples];

        double Snap(double seconds)
            => Math.Clamp(Math.Round(seconds * frameRate, MidpointRounding.AwayFromZero) / frameRate, first, last);
    }

    /// <summary>
    /// Removes single-sample spikes, such as a fish crossing the frame, from the fitted RGB gains and luminosities with a
    /// 3-sample median. Then keeps only the samples needed for blending between keyframes to stay within about one 8-bit level
    /// of every fit. The first, last, and required samples are always kept. Other settings come from each fit unchanged and must
    /// blend linearly between required samples, as they do when the fits start from a correction timeline whose keyframes are required.
    /// Set <paramref name="preserveRequiredFits"/> to keep a reference sample's exact fit instead of median-filtering it.
    /// </summary>
    public static CorrectionKeyframe[] BuildKeyframes(IReadOnlyList<ClipSample> samples, IReadOnlyList<CorrectionSettings> fits,
        bool preserveRequiredFits = false)
    {
        ArgumentNullException.ThrowIfNull(samples);
        ArgumentNullException.ThrowIfNull(fits);
        int count = samples.Count;
        if (count == 0 || fits.Count != count)
            throw new ArgumentException("Provide one fit for each sample.", nameof(fits));
        for (int i = 0; i < count; i++)
        {
            ArgumentNullException.ThrowIfNull(fits[i], nameof(fits));
            if (i > 0 && !(samples[i].Seconds > samples[i - 1].Seconds))
                throw new ArgumentException("Sample times must be ascending and unique.", nameof(samples));
        }
        var smoothed = new CorrectionSettings[count];
        for (int i = 0; i < count; i++)
        {
            var fit = fits[i];
            if (i == 0 || i == count - 1 || preserveRequiredFits && samples[i].Required)
            {
                smoothed[i] = fit;
                continue;
            }
            var (previous, next) = (fits[i - 1], fits[i + 1]);
            smoothed[i] = fit with
            {
                RedGain = Median(previous.RedGain, fit.RedGain, next.RedGain),
                GreenGain = Median(previous.GreenGain, fit.GreenGain, next.GreenGain),
                BlueGain = Median(previous.BlueGain, fit.BlueGain, next.BlueGain),
                RedLuminosity = Median(previous.RedLuminosity, fit.RedLuminosity, next.RedLuminosity),
                GreenLuminosity = Median(previous.GreenLuminosity, fit.GreenLuminosity, next.GreenLuminosity),
                BlueLuminosity = Median(previous.BlueLuminosity, fit.BlueLuminosity, next.BlueLuminosity)
            };
        }
        var keep = new bool[count];
        keep[0] = keep[count - 1] = true;
        int start = 0;
        for (int end = 1; end < count; end++)
        {
            if (!keep[end] && !samples[end].Required)
                continue;
            keep[end] = true;
            Condense(start, end);
            start = end;
        }
        var keyframes = new List<CorrectionKeyframe>();
        for (int i = 0; i < count; i++)
            if (keep[i])
                keyframes.Add(new(samples[i].Seconds, smoothed[i]));
        return [.. keyframes];

        // Splits at the worst-blended sample until every sample between kept neighbors is within tolerance.
        void Condense(int left, int right)
        {
            if (right - left < 2)
                return;
            var line = new CorrectionTimeline([new(samples[left].Seconds, smoothed[left]), new(samples[right].Seconds, smoothed[right])]);
            int worst = -1;
            double worstError = 1;
            for (int i = left + 1; i < right; i++)
            {
                double error = Error(line.Evaluate(samples[i].Seconds, smoothed[i]), smoothed[i]);
                if (error > worstError)
                    (worst, worstError) = (i, error);
            }
            if (worst < 0)
                return;
            keep[worst] = true;
            Condense(left, worst);
            Condense(worst, right);
        }
    }

    private static double Median(double a, double b, double c) => Math.Max(Math.Min(a, b), Math.Min(Math.Max(a, b), c));

    // Distance in tolerance units. Water type and highlight protection switch only at keyframes, so a change there is never blended away.
    private static double Error(CorrectionSettings blended, CorrectionSettings fit)
    {
        if (blended.Water != fit.Water || blended.ProtectHighlights != fit.ProtectHighlights)
            return double.PositiveInfinity;
        double gain = Math.Max(Math.Abs(blended.RedGain - fit.RedGain),
            Math.Max(Math.Abs(blended.GreenGain - fit.GreenGain), Math.Abs(blended.BlueGain - fit.BlueGain)));
        double luminosity = Math.Max(Math.Abs(blended.RedLuminosity - fit.RedLuminosity),
            Math.Max(Math.Abs(blended.GreenLuminosity - fit.GreenLuminosity), Math.Abs(blended.BlueLuminosity - fit.BlueLuminosity)));
        return Math.Max(gain / GainTolerance, luminosity / LuminosityTolerance);
    }
}
