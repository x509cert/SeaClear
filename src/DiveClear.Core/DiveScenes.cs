namespace DiveClear.Core;

/// <summary>Common dive scenes. Each preset sets the grading controls as a starting point for Auto RGB.</summary>
public enum DiveScene { DeepBlue, BlueWater, Reef, CloseUp, GreenWater, Hazy }

/// <summary>A scene that suits a frame, with the measurement that suggested it.</summary>
public sealed record SceneSuggestion(DiveScene Scene, string Reason);

public static class DiveScenes
{
    public static IReadOnlyList<DiveScene> All { get; } = Enum.GetValues<DiveScene>();

    public static string Name(DiveScene scene) => scene switch
    {
        DiveScene.DeepBlue => "Deep blue",
        DiveScene.BlueWater => "Blue water",
        DiveScene.Reef => "Reef",
        DiveScene.CloseUp => "Close-up / night",
        DiveScene.GreenWater => "Green water",
        DiveScene.Hazy => "Shallow / hazy",
        _ => throw new ArgumentOutOfRangeException(nameof(scene))
    };

    /// <summary>A label short enough for a thumbnail badge.</summary>
    public static string ShortName(DiveScene scene) => scene switch
    {
        DiveScene.CloseUp => "Close-up",
        DiveScene.Hazy => "Hazy",
        _ => Name(scene)
    };

    public static string Description(DiveScene scene) => scene switch
    {
        DiveScene.DeepBlue => "Open water and big animals. Light Color recovery and 20% Apply Red Filter; Keep water blue stops the background turning purple.",
        DiveScene.BlueWater => "General blue water. Moderate Color recovery and 30% Apply Red Filter, with Keep water blue on.",
        DiveScene.Reef => "Reefs and wrecks with weak or missing red. Strong Color recovery and 50% Apply Red Filter, with Keep water blue on. Try this when the result is still too blue.",
        DiveScene.CloseUp => "Night dives and strobe- or torch-lit close-ups. Dive light 80% and a 0.5 m subject distance keep the underwater correction small.",
        DiveScene.GreenWater => "Lakes, quarries, and green coastal water. Green water type with strong Color recovery and 30% Apply Red Filter.",
        DiveScene.Hazy => "Bright, shallow, or hazy water. Gentle Color recovery and haze reduction with low contrast and no extra saturation.",
        _ => throw new ArgumentOutOfRangeException(nameof(scene))
    };

    /// <summary>
    /// Returns <paramref name="current"/> with the scene's grading: water type, Color recovery, Apply Red Filter, Keep water
    /// blue, dive light, subject distance, contrast, saturation, and haze reduction. Dive light and subject distance have no
    /// sliders, so every preset sets them: 80% and 0.5 m for Close-up / night, otherwise 0% and the neutral 2 m. Warmth, tint,
    /// and exposure return to 0, the red source follows the water type, and the RGB channels return to neutral for Auto RGB
    /// to fit. Depth and Correction amount are kept.
    /// </summary>
    public static CorrectionSettings Apply(CorrectionSettings current, DiveScene scene)
    {
        ArgumentNullException.ThrowIfNull(current);
        var start = current with
        {
            RedSourceGreen = null,
            ArtificialLight = 0,
            DistanceMeters = CorrectionSettings.Neutral.DistanceMeters,
            Warmth = 0,
            Tint = 0,
            Exposure = 0,
            RedGain = 1,
            GreenGain = 1,
            BlueGain = 1,
            RedLuminosity = 0,
            GreenLuminosity = 0,
            BlueLuminosity = 0,
            ProtectHighlights = true
        };
        // Saturation and Haze reduction push a weak channel below zero, so they rise only where Apply Red Filter rebuilds red.
        return scene switch
        {
            DiveScene.DeepBlue => start with
            {
                Water = WaterType.Blue,
                Strength = 0.35,
                RedReconstruction = 0.2,
                KeepWaterBlue = true,
                Contrast = 0.05,
                Saturation = 0,
                Dehaze = 0
            },
            DiveScene.BlueWater => start with
            {
                Water = WaterType.Blue,
                Strength = 0.6,
                RedReconstruction = 0.3,
                KeepWaterBlue = true,
                Contrast = 0.08,
                Saturation = 0.05,
                Dehaze = 0.05
            },
            DiveScene.Reef => start with
            {
                Water = WaterType.Blue,
                Strength = 0.75,
                RedReconstruction = 0.5,
                KeepWaterBlue = true,
                Contrast = 0.10,
                Saturation = 0.10,
                Dehaze = 0.08
            },
            DiveScene.CloseUp => start with
            {
                Strength = 0.25,
                RedReconstruction = 0,
                KeepWaterBlue = false,
                ArtificialLight = 0.8,
                DistanceMeters = 0.5,
                Contrast = 0.06,
                Saturation = 0,
                Dehaze = 0
            },
            DiveScene.GreenWater => start with
            {
                Water = WaterType.Green,
                Strength = 0.75,
                RedReconstruction = 0.3,
                KeepWaterBlue = false,
                Contrast = 0.06,
                Saturation = 0,
                Dehaze = 0
            },
            DiveScene.Hazy => start with
            {
                Strength = 0.4,
                RedReconstruction = 0.15,
                KeepWaterBlue = true,
                Contrast = 0.04,
                Saturation = 0,
                Dehaze = 0.12
            },
            _ => throw new ArgumentOutOfRangeException(nameof(scene))
        };
    }

    /// <summary>Suggests a scene for a BGRA32 frame, or returns null when it has no visible pixels or no clear underwater cast.</summary>
    public static SceneSuggestion? Suggest(byte[] pixels, int width, int height, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        if (width <= 0 || height <= 0 || (long)width * height * 4 != pixels.Length)
            throw new ArgumentException("The pixel buffer must contain exactly width * height BGRA32 pixels.");
        for (int i = 3; i < pixels.Length; i += 4)
            if (pixels[i] != 0)
                return Suggest(ImageStatistics.Calculate(pixels, width, height, token));
        return null;
    }

    /// <summary>
    /// Suggests a scene from the source frame's statistics, or returns null when the frame has no clear underwater cast.
    /// These are heuristics, so the suggestion is never applied automatically.
    /// </summary>
    public static SceneSuggestion? Suggest(ImageStatistics statistics)
    {
        ArgumentNullException.ThrowIfNull(statistics);
        var s = statistics;
        // Night dives: dark in every channel, unlike deep blue water, whose blue stays bright.
        if (Math.Max(s.Green.P50, s.Blue.P50) <= 40 && s.Luma.P5 <= 8)
            return new(DiveScene.CloseUp, "mostly dark frame, typical of night dives and lit close-ups");
        var cast = s.Cast;
        bool lowContrast = s.Luma.Range < 80 && s.Luma.Mean >= 90;
        if (cast == ColorCast.None)
            return lowContrast ? new(DiveScene.Hazy, "bright, low-contrast frame") : null;
        if (s.RedDominantPercent >= 8 && s.RedState == RedChannelState.Usable)
            return new(DiveScene.CloseUp, "warm, artificially lit subject against the water");
        if (cast == ColorCast.Green)
            return new(DiveScene.GreenWater, "green cast");
        bool weakRed = s.RedState != RedChannelState.Usable;
        if (s.Blue.Mean >= 1.35 * s.Green.Mean && s.Luma.StandardDeviation < 28)
            return new(DiveScene.DeepBlue, weakRed ? "even deep-blue water with little red" : "even deep-blue water");
        if (lowContrast)
            return new(DiveScene.Hazy, "bright, low-contrast water");
        return weakRed ? new(DiveScene.Reef, "blue cast with weak or missing red") : new(DiveScene.BlueWater, "blue cast with usable red");
    }
}
