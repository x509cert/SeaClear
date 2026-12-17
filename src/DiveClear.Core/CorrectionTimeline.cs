namespace DiveClear.Core;

public sealed record CorrectionKeyframe(double Seconds, CorrectionSettings Settings);

public sealed class CorrectionTimeline
{
    private readonly CorrectionKeyframe[] frames;

    public CorrectionTimeline(IEnumerable<CorrectionKeyframe> keyframes)
    {
        ArgumentNullException.ThrowIfNull(keyframes);
        frames = keyframes.OrderBy(frame => frame.Seconds).ToArray();
        for (int i = 0; i < frames.Length; i++)
        {
            if (!double.IsFinite(frames[i].Seconds) || frames[i].Seconds < 0
                || i > 0 && frames[i].Seconds == frames[i - 1].Seconds)
                throw new ArgumentException("Keyframe times must be finite, nonnegative, and unique.", nameof(keyframes));
            ArgumentNullException.ThrowIfNull(frames[i].Settings);
            frames[i].Settings.Validate();
        }
    }

    public CorrectionSettings Evaluate(double seconds, CorrectionSettings fallback)
    {
        if (!double.IsFinite(seconds))
            throw new ArgumentOutOfRangeException(nameof(seconds));
        if (frames.Length == 0)
            return fallback;
        if (seconds <= frames[0].Seconds)
            return frames[0].Settings;
        for (int i = 1; i < frames.Length; i++)
        {
            if (seconds > frames[i].Seconds)
                continue;
            var left = frames[i - 1];
            var right = frames[i];
            double fraction = (seconds - left.Seconds) / (right.Seconds - left.Seconds);
            if (fraction == 1)
                return right.Settings;
            double Blend(double a, double b) => a + (b - a) * fraction;
            var a = left.Settings;
            var b = right.Settings;
            return a with
            {
                DepthMeters = Blend(a.DepthMeters, b.DepthMeters),
                DistanceMeters = Blend(a.DistanceMeters, b.DistanceMeters),
                Strength = Blend(a.Strength, b.Strength),
                RedReconstruction = Blend(a.RedReconstruction, b.RedReconstruction),
                RedSourceGreen = a.RedSourceGreen is null && b.RedSourceGreen is null
                    ? null : Blend(a.EffectiveRedSourceGreen, b.EffectiveRedSourceGreen),
                ArtificialLight = Blend(a.ArtificialLight, b.ArtificialLight),
                Warmth = Blend(a.Warmth, b.Warmth),
                Tint = Blend(a.Tint, b.Tint),
                Exposure = Blend(a.Exposure, b.Exposure),
                LiftShadows = Blend(a.LiftShadows, b.LiftShadows),
                Contrast = Blend(a.Contrast, b.Contrast),
                Saturation = Blend(a.Saturation, b.Saturation),
                Dehaze = Blend(a.Dehaze, b.Dehaze),
                RedGain = Blend(a.RedGain, b.RedGain),
                GreenGain = Blend(a.GreenGain, b.GreenGain),
                BlueGain = Blend(a.BlueGain, b.BlueGain),
                RedLuminosity = Blend(a.RedLuminosity, b.RedLuminosity),
                GreenLuminosity = Blend(a.GreenLuminosity, b.GreenLuminosity),
                BlueLuminosity = Blend(a.BlueLuminosity, b.BlueLuminosity),
                Amount = Blend(a.Amount, b.Amount)
            };
        }
        return frames[^1].Settings;
    }
}
