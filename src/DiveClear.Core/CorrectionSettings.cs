namespace DiveClear.Core;

public enum WaterType { Blue, Green }

public sealed record CorrectionSettings
{
    public double DepthMeters { get; init; } = 15;
    public double DistanceMeters { get; init; } = 2;
    public WaterType Water { get; init; }
    public double Strength { get; init; } = 0.75;
    public double RedReconstruction { get; init; }
    /// <summary>Green share (0-1) of the Apply Red Filter estimate; blue supplies the rest. Null follows the water type.</summary>
    public double? RedSourceGreen { get; init; }
    public double ArtificialLight { get; init; }
    public double Warmth { get; init; }
    public double Tint { get; init; }
    public double Exposure { get; init; }
    public double LiftShadows { get; init; }
    public double Contrast { get; init; } = 0.08;
    public double Saturation { get; init; } = 0.10;
    public double Dehaze { get; init; } = 0.08;
    public double RedGain { get; init; } = 1;
    public double GreenGain { get; init; } = 1;
    public double BlueGain { get; init; } = 1;
    public double RedLuminosity { get; init; }
    public double GreenLuminosity { get; init; }
    public double BlueLuminosity { get; init; }
    public bool ProtectHighlights { get; init; }
    /// <summary>
    /// Fades the Apply Red Filter estimate out where blue far exceeds green, as in open water, so the background stays blue
    /// while subjects still receive red.
    /// </summary>
    public bool KeepWaterBlue { get; init; }
    /// <summary>Blends the finished correction with the source in linear light: 1 shows the full correction, 0 the source.</summary>
    public double Amount { get; init; } = 1;

    public static CorrectionSettings Neutral { get; } = new()
    {
        Strength = 0,
        Contrast = 0,
        Saturation = 0,
        Dehaze = 0
    };

    /// <summary>The green share Apply Red Filter uses: the explicit value, or 70% in blue water and 30% in green water.</summary>
    public double EffectiveRedSourceGreen => RedSourceGreen ?? DefaultRedSourceGreen(Water);

    public static double DefaultRedSourceGreen(WaterType water) => water == WaterType.Green ? 0.3 : 0.7;

    public void Validate()
    {
        Check(DepthMeters, 0, 60, nameof(DepthMeters));
        Check(DistanceMeters, 0, 15, nameof(DistanceMeters));
        Check(Strength, 0, 1, nameof(Strength));
        Check(RedReconstruction, 0, 1, nameof(RedReconstruction));
        if (RedSourceGreen is { } redSourceGreen)
            Check(redSourceGreen, 0, 1, nameof(RedSourceGreen));
        Check(ArtificialLight, 0, 1, nameof(ArtificialLight));
        Check(Warmth, -1, 1, nameof(Warmth));
        Check(Tint, -1, 1, nameof(Tint));
        Check(Exposure, -3, 3, nameof(Exposure));
        Check(LiftShadows, 0, 1, nameof(LiftShadows));
        Check(Contrast, -1, 1, nameof(Contrast));
        Check(Saturation, -1, 1, nameof(Saturation));
        Check(Dehaze, 0, 0.5, nameof(Dehaze));
        Check(RedGain, 0, 2, nameof(RedGain));
        Check(GreenGain, 0, 2, nameof(GreenGain));
        Check(BlueGain, 0, 2, nameof(BlueGain));
        Check(RedLuminosity, -1, 1, nameof(RedLuminosity));
        Check(GreenLuminosity, -1, 1, nameof(GreenLuminosity));
        Check(BlueLuminosity, -1, 1, nameof(BlueLuminosity));
        Check(Amount, 0, 1, nameof(Amount));
        if (!Enum.IsDefined(Water))
            throw new ArgumentOutOfRangeException(nameof(Water));
    }

    private static void Check(double value, double min, double max, string name)
    {
        if (!double.IsFinite(value) || value < min || value > max)
            throw new ArgumentOutOfRangeException(name, $"Expected a value between {min} and {max}.");
    }
}

public static class DepthUnits
{
    public static double ToFeet(double meters) => meters / 0.3048;
    public static double ToMeters(double feet) => feet * 0.3048;
}
