using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DiveClear.App;

public sealed partial class EditorViewModel
{
    public bool CanIdentify => CanGatherLlmPrompt;

    /// <summary>
    /// Pauses playback and copies the edited image on screen, rotated as shown, for a Marine Life prompt. For a video this
    /// is the displayed frame. Returns null when no media is ready.
    /// </summary>
    internal IdentifyStill? CaptureIdentifyStill()
    {
        if (!CanIdentify || sourcePath is null || disposed)
            return null;
        PausePlayback();
        if ((correctedBitmap ?? originalBitmap) is not { } shown)
            return null;
        BitmapSource image = shown.Clone();
        image.Freeze();
        if (rotationDegrees != 0)
        {
            image = new TransformedBitmap(image, new RotateTransform(rotationDegrees));
            image.Freeze();
        }
        string captured = metadata.Split(" | ").FirstOrDefault(CaptureTime.IsLabel) is { } label && label != CaptureTime.Unknown
            ? label[CaptureTime.TakenPrefix.Length..] : "Unknown";
        Status = "Marine Life: enter where you took this, then identify or build a prompt.";
        return new IdentifyStill(sourcePath, video is null ? null : videoPosition, captured, image);
    }

    internal void ReportIdentifyPrompt(IdentifyPrompt prompt, string? copyError) => Status = copyError is null
        ? $"Marine Life prompt for {prompt.FileName} copied to the clipboard (text, HTML, and image)."
        : $"Marine Life prompt ready, but the clipboard could not be set: {copyError}";

    internal void ReportIdentifyError(string message) => Status = $"Could not build the Marine Life prompt: {message}";

    internal void ReportIdentificationStatus(string message) => Status = message;
}
