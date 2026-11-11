namespace DiveClear.App;

public enum VideoVerificationMode { Full, Quick }
public enum VideoExportFormat { H264, Hevc, Lossless }
public enum VideoExportResolution { Original, Uhd4K, FullHd1080, Hd720 }

public sealed record VideoExportOptions(bool UseDirectX = true, bool UseHardwareEncoding = true,
    VideoVerificationMode Verification = VideoVerificationMode.Full, VideoExportFormat Format = VideoExportFormat.H264,
    VideoExportResolution Resolution = VideoExportResolution.Original);

public enum VideoExportPhase { Rendering, Finalizing, Verifying }

public readonly record struct VideoExportProgress(VideoExportPhase Phase, double? Fraction = null, string? Backend = null,
    string? VerificationIssue = null);
