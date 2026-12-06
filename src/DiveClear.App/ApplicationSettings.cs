namespace DiveClear.App;

internal sealed record AdvancedSettings(bool ShowKeyframeOptions = false);

internal sealed record ExportDefaultSettings(
    VideoExportFormat Format = VideoExportFormat.H264,
    VideoExportResolution Resolution = VideoExportResolution.Original,
    bool FadeIn = false,
    double FadeInSeconds = VideoFadeSettings.DefaultSeconds,
    bool FadeOut = false,
    double FadeOutSeconds = VideoFadeSettings.DefaultSeconds,
    bool QueueForYouTube = false)
{
    internal VideoFadeSettings Fade => new(FadeIn, FadeInSeconds, FadeOut, FadeOutSeconds);

    internal void Validate()
    {
        if (!Enum.IsDefined(Format) || !Enum.IsDefined(Resolution))
            throw new ArgumentException("Select a supported export format and size.");
        if (!VideoFade.IsValidSeconds(FadeInSeconds) || !VideoFade.IsValidSeconds(FadeOutSeconds))
            throw new ArgumentException("Fade durations must be greater than 0 and up to 10 seconds.");
    }
}

internal sealed record GeneralSettings(
    bool UseFeet = true,
    bool ScanBlurryPhotos = true,
    double BlurSensitivity = DiveClear.Core.PhotoBlurDetector.DefaultBlurThreshold,
    bool WarnOnUnsavedEdits = true,
    bool UseHardwareEncoding = true,
    bool ShowPixelInspector = true)
{
    internal void Validate()
    {
        if (BlurSensitivity is not (>= 2 and <= EditorViewModel.MaxBlurScanThreshold))
            throw new ArgumentException("Blur sensitivity must be between 2 and 8.");
    }
}
