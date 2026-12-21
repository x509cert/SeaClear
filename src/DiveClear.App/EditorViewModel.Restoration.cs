using DiveClear.Core;

namespace DiveClear.App;

public sealed partial class EditorViewModel
{
    private int mediaVersion;
    internal RestorationSource RestorationSource => new(mediaVersion, rotationDegrees, video);

    internal RestorationPlan ReadRestoration(string response, RestorationSource source)
    {
        CheckRestorationSource(source, requireEditable: false);
        return RestorationPlan.Parse(response, source, settings, correctionTimeline);
    }

    private void CheckRestorationSource(RestorationSource source, bool requireEditable = true)
    {
        if (disposed || original is null || source != RestorationSource)
            throw new InvalidOperationException("The media, rotation, or trim changed. Reopen Restoration for the current selection.");
        if (requireEditable && (!CanEdit || IsSeeking || IsPlaying))
            throw new InvalidOperationException("Wait for the editor to finish and pause playback before applying restoration.");
    }

    internal async Task<RestorationPlan> PrepareRestorationAsync(RestorationPlan plan, CancellationToken token)
    {
        CheckRestorationSource(plan.Source);
        var frames = plan.Frames.ToArray();
        var source = plan.Source.Video;
        for (int i = 0; i < frames.Length; i++)
        {
            var frame = frames[i];
            if (!frame.AutoRgb)
                continue;
            token.ThrowIfCancellationRequested();
            var image = source is null ? original! : await VideoService.ReadFrameAsync(
                source with { FullResolutionPreview = false }, frame.Seconds, preview: true, token);
            var fitted = await Task.Run(() => ColorProcessor.AutoFitRgb(
                image.Pixels, image.Width, image.Height, frame.Settings, token), token);
            frames[i] = frame with { Settings = fitted };
        }
        token.ThrowIfCancellationRequested();
        CheckRestorationSource(plan.Source);
        return plan with { Frames = frames };
    }

    internal void ApplyRestoration(RestorationPlan plan)
    {
        CheckRestorationSource(plan.Source);
        using var edit = TrackEdit();
        IsPickingNeutral = false;
        if (video is null)
        {
            var previous = settings;
            settings = plan.Frames[0].Settings;
            NotifySettingsChanged(previous);
        }
        else
            ReplaceRetainedKeyframes(plan.Frames.Select(frame => new CorrectionKeyframe(frame.Seconds, frame.Settings)));
        if (ShowOriginal)
            ShowOriginal = false;
        QueuePreview();
        Status = "Restoration applied. Ctrl+Z undoes the entire correction.";
    }
}
