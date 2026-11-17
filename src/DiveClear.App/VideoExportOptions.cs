using DiveClear.Core;

namespace DiveClear.App;

public enum VideoVerificationMode { Full, Quick, MetadataOnly }
public enum VideoExportFormat { H264, Hevc, Lossless }
public enum VideoExportResolution { Original, Uhd4K, FullHd1080, Hd720 }

public sealed record VideoExportOptions
{
    public bool UseDirectX { get; init; }
    public bool UseHardwareEncoding { get; init; }
    public VideoVerificationMode Verification { get; init; }
    public VideoExportFormat Format { get; init; }
    public VideoExportResolution Resolution { get; init; }
    public CorrectionTimeline? Corrections { get; init; }
    /// <summary>Seconds to fade video in from black and audio in from silence; 0 disables the fade.</summary>
    public double FadeInSeconds { get; init; }
    /// <summary>Seconds to fade video out to black and audio out to silence; 0 disables the fade.</summary>
    public double FadeOutSeconds { get; init; }

    public VideoExportOptions(bool UseDirectX = true, bool UseHardwareEncoding = true,
        VideoVerificationMode? Verification = null, VideoExportFormat Format = VideoExportFormat.H264,
        VideoExportResolution Resolution = VideoExportResolution.Original)
    {
        this.UseDirectX = UseDirectX;
        this.UseHardwareEncoding = UseHardwareEncoding;
        this.Verification = Verification ?? DefaultVerification(Format);
        this.Format = Format;
        this.Resolution = Resolution;
    }

    internal static VideoVerificationMode DefaultVerification(VideoExportFormat format)
        => format == VideoExportFormat.Lossless ? VideoVerificationMode.Quick : VideoVerificationMode.MetadataOnly;
}

public enum VideoExportPhase { Rendering, Finalizing, Verifying }

public readonly record struct VideoExportProgress(VideoExportPhase Phase, double? Fraction = null, string? Backend = null,
    string? VerificationIssue = null);
