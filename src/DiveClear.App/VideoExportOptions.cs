namespace DiveClear.App;

public sealed record VideoExportOptions(bool UseDirectX = true, bool UseHardwareEncoding = true);

public enum VideoExportPhase { Rendering, Finalizing, Verifying }

public readonly record struct VideoExportProgress(VideoExportPhase Phase, double? Fraction = null, string? Backend = null);
