using DiveClear.Core;

namespace DiveClear.App;

public enum VideoExportFormat { H264, Hevc, Lossless }
public enum VideoExportResolution { Original, Uhd4K, FullHd1080, Hd720 }

public sealed record VideoExportOptions
{
    public bool UseDirectX { get; init; }
    public bool UseHardwareEncoding { get; init; }
    public VideoExportFormat Format { get; init; }
    public VideoExportResolution Resolution { get; init; }
    public CorrectionTimeline? Corrections { get; init; }
    public SubjectAdjustment? Subject { get; init; }
    /// <summary>Seconds to fade video in from black and audio in from silence; 0 disables the fade.</summary>
    public double FadeInSeconds { get; init; }
    /// <summary>Seconds to fade video out to black and audio out to silence; 0 disables the fade.</summary>
    public double FadeOutSeconds { get; init; }

    public VideoExportOptions(bool UseDirectX = true, bool UseHardwareEncoding = true,
        VideoExportFormat Format = VideoExportFormat.H264,
        VideoExportResolution Resolution = VideoExportResolution.Original)
    {
        this.UseDirectX = UseDirectX;
        this.UseHardwareEncoding = UseHardwareEncoding;
        this.Format = Format;
        this.Resolution = Resolution;
    }

}

public enum VideoExportPhase { Rendering, Finalizing, CheckingMetadata }

public readonly record struct VideoExportProgress(VideoExportPhase Phase, double? Fraction = null, string? Backend = null);
