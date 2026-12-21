using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using DiveClear.Core;

namespace DiveClear.App;

internal sealed record RestorationSource(int MediaVersion, int Rotation, VideoInfo? Video);

internal sealed record RestorationFrame(double Seconds, CorrectionSettings Settings, string? Preset,
    bool AutoRgb, string? NeutralTarget);

internal sealed record RestorationPlan(RestorationSource Source, RestorationFrame[] Frames, string[] Steps)
{
    private static readonly Dictionary<string, DiveScene> Presets =
        DiveScenes.All.ToDictionary(DiveScenes.Name, StringComparer.OrdinalIgnoreCase);

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false
    };

    private sealed record Advice(Frame[] Keyframes, string[]? SeaclearSteps = null);
    private sealed record Frame(double TimestampS, Controls SeaclearSettings, Scene? Scene = null,
        bool ClickAutoRgbLast = false, string? PickNeutralTarget = null);
    private sealed record Scene(string? WaterType = null);
    private sealed record Channels(double R, double G, double B);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record Controls(double ColorRecovery, double DepthM, double ApplyRedFilter,
        double Warmth, double Tint, double Saturation, double ExposureEv, double Contrast, double HazeReduction,
        Channels RgbGain, Channels RgbLuminosity, bool ProtectHighlights, string? ScenePreset = null,
        bool? KeepWaterBlue = null, double? CorrectionAmount = null, string? WaterType = null,
        double? SubjectDistanceM = null, double? DiveLight = null, JsonElement RedSourceGreen = default,
        double? LiftShadows = null);

    internal static RestorationPlan Parse(string response, RestorationSource source, CorrectionSettings current,
        CorrectionTimeline? timeline)
    {
        const string opening = "```json";
        int fence = response.IndexOf(opening, StringComparison.OrdinalIgnoreCase);
        if (fence >= 0)
        {
            response = response[(fence + opening.Length)..];
            int closing = response.IndexOf("```", StringComparison.Ordinal);
            if (closing >= 0)
                response = response[..closing];
        }
        int start = response.IndexOf('{'), end = response.LastIndexOf('}');
        if (start < 0 || end < start)
            throw new InvalidDataException("The reply has no complete settings JSON.");
        var advice = JsonSerializer.Deserialize<Advice>(response.AsSpan(start, end - start + 1), Options)
            ?? throw new InvalidDataException("The settings JSON is empty.");
        var video = source.Video;
        if (advice.Keyframes.Length == 0 || (video is null && advice.Keyframes.Length != 1))
            throw new InvalidDataException("Expected one correction for a photo or at least one keyframe for a video.");
        double first = video?.TrimStartSeconds ?? 0, last = video?.LastFrameSeconds ?? 0;
        var frames = new RestorationFrame[advice.Keyframes.Length];
        for (int i = 0; i < frames.Length; i++)
        {
            var frame = advice.Keyframes[i] ?? throw new InvalidDataException("A correction keyframe is empty.");
            double time = frame.TimestampS;
            // The prompt reports source times rounded to milliseconds.
            if (!double.IsFinite(time) || time < 0 || (video is null && time != 0)
                || time < first - 0.0005 || time > last + 0.0005)
                throw new InvalidDataException($"The keyframe at {time} s is outside the selected media.");
            if (video is not null)
                time = Math.Clamp(Math.Round(time * video.FrameRate, MidpointRounding.AwayFromZero) / video.FrameRate, first, last);
            if (i > 0 && time <= frames[i - 1].Seconds)
                throw new InvalidDataException("Keyframes must refer to distinct video frames in increasing order.");
            if (frame.ClickAutoRgbLast && !string.IsNullOrWhiteSpace(frame.PickNeutralTarget))
                throw new InvalidDataException("A keyframe cannot request both Auto RGB and Pick neutral.");
            var settings = ReadSettings(frame, timeline?.Evaluate(time, current) ?? current);
            settings.Validate();
            frames[i] = new(time, settings, frame.SeaclearSettings.ScenePreset, frame.ClickAutoRgbLast, frame.PickNeutralTarget);
        }
        return new(source, frames, advice.SeaclearSteps?.Where(step => !string.IsNullOrWhiteSpace(step)).ToArray() ?? []);
    }

    private static CorrectionSettings ReadSettings(Frame frame, CorrectionSettings current)
    {
        var values = frame.SeaclearSettings;
        var basis = current;
        if (values.ScenePreset is { } name)
        {
            if (!Presets.TryGetValue(name.Trim(), out var preset))
                throw new InvalidDataException($"Unknown scene preset: {name}.");
            // Close-up and hazy presets inherit the water type selected before the preset.
            if (frame.Scene?.WaterType is "green" or "blue")
                basis = basis with { Water = frame.Scene.WaterType == "green" ? WaterType.Green : WaterType.Blue };
            basis = DiveScenes.Apply(basis, preset);
        }

        // Older prompts specify the dive conditions directly instead of naming a scene preset.
        return basis with
        {
            Water = values.WaterType?.ToLowerInvariant() switch
            {
                null => basis.Water,
                "blue" => WaterType.Blue,
                "green" => WaterType.Green,
                _ => throw new InvalidDataException("Water type must be blue or green.")
            },
            DistanceMeters = values.SubjectDistanceM ?? basis.DistanceMeters,
            ArtificialLight = values.DiveLight / 100 ?? basis.ArtificialLight,
            RedSourceGreen = values.RedSourceGreen.ValueKind switch
            {
                JsonValueKind.Undefined => basis.RedSourceGreen,
                JsonValueKind.Null => null,
                JsonValueKind.Number => values.RedSourceGreen.GetDouble() / 100,
                _ => throw new InvalidDataException("Red source must be a percentage or null.")
            },
            Strength = values.ColorRecovery / 100,
            DepthMeters = values.DepthM,
            RedReconstruction = values.ApplyRedFilter / 100,
            KeepWaterBlue = values.KeepWaterBlue ?? basis.KeepWaterBlue,
            Warmth = values.Warmth / 100,
            Tint = values.Tint / 100,
            Saturation = values.Saturation / 100,
            LiftShadows = values.LiftShadows / 100 ?? basis.LiftShadows,
            Exposure = values.ExposureEv,
            Contrast = values.Contrast / 100,
            Dehaze = values.HazeReduction / 100,
            RedGain = values.RgbGain.R / 100,
            GreenGain = values.RgbGain.G / 100,
            BlueGain = values.RgbGain.B / 100,
            RedLuminosity = values.RgbLuminosity.R / 100,
            GreenLuminosity = values.RgbLuminosity.G / 100,
            BlueLuminosity = values.RgbLuminosity.B / 100,
            ProtectHighlights = values.ProtectHighlights,
            Amount = values.CorrectionAmount / 100 ?? basis.Amount
        };
    }
}
