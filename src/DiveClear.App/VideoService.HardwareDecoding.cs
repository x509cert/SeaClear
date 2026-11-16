namespace DiveClear.App;

public static partial class VideoService
{
    private static volatile bool hardwareDecodingFailed;

    // Test hooks: compare decoders, or simulate a GPU decoder that cannot start.
    internal static bool UseHardwareDecoding { get; set; } = true;
    internal static string[] HardwareDecodingArguments { get; set; } = ["-hwaccel", "d3d11va"];

    // Set after software decoding succeeded where hardware decoding produced no frames; avoids repeated failed starts.
    internal static bool HardwareDecodingFailed
    {
        get => hardwareDecodingFailed;
        set => hardwareDecodingFailed = value;
    }

    // Deliberately not an IOException, so encoder-retry and verification handlers do not intercept it.
    private sealed class HardwareDecodingException(string message) : Exception(message);

    // D3D11VA returns NV12 or P010 frames. Repacking them into the source's planar format is exact, so the rest
    // of the filter graph converts the same pixels as software decoding. FFmpeg itself falls back to software
    // for profiles the GPU cannot decode.
    private static bool CanDecodeInHardware(VideoInfo video)
        => UseHardwareDecoding && !hardwareDecodingFailed
            && video.Codec is "h264" or "hevc" && video.PixelFormat is "yuv420p" or "yuv420p10le";

    // Software decoding starts sooner and keeps up through 1080p60; above that, the GPU saves most of the CPU time.
    private static bool CanDecodePlaybackInHardware(VideoInfo video)
        => CanDecodeInHardware(video) && (double)video.Width * video.Height * video.FrameRate > 1920.0 * 1080 * 60;

    private static string DecodedFormat(VideoInfo video, bool hardware) => hardware ? $"format={video.PixelFormat}," : "";
}
