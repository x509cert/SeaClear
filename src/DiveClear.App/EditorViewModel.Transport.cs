namespace DiveClear.App;

public sealed partial class EditorViewModel
{
    private int playbackSpeed;
    public bool IsPreviewingCut { get; private set; }
    public string PreviewCutLabel => IsPreviewingCut ? "Stop preview" : "Preview cut";
    public string ShuttleLabel => IsPreviewingCut ? "Cut preview" : playbackSpeed switch
    {
        < 0 => $"Reverse {-playbackSpeed}x",
        > 1 => $"Forward {playbackSpeed}x",
        _ => "J / K / L"
    };

    private void SetTransport(int speed, bool previewCut = false)
    {
        if (playbackSpeed == speed && IsPreviewingCut == previewCut)
            return;
        playbackSpeed = speed;
        IsPreviewingCut = previewCut;
        Notify(nameof(ShuttleLabel));
        Notify(nameof(PreviewCutLabel));
        Notify(nameof(IsPreviewingCut));
    }

    public void Shuttle(bool reverse)
    {
        if (!CanPlay || disposed)
            return;
        int direction = reverse ? -1 : 1;
        int speed = !IsPreviewingCut && Math.Sign(playbackSpeed) == direction
            ? direction * Math.Min(4, Math.Abs(playbackSpeed) * 2) : direction;
        if (speed != playbackSpeed || IsPreviewingCut)
            BeginPlayback(speed);
    }

    public void StepFrame(bool forward)
    {
        if (!CanScrub || disposed)
            return;
        double from = IsSeeking ? VideoPosition : FramePosition;
        PausePlayback();
        VideoPosition = Math.Clamp(SnapFramePosition(from) + (forward ? VideoFrameStep : -VideoFrameStep),
            VideoMinimum, VideoMaximum);
    }

    public void ToggleCutPreview()
    {
        if (!CanPlay || disposed)
            return;
        if (IsPreviewingCut)
            PausePlayback();
        else
        {
            ShowOriginal = false;
            BeginPlayback(1, previewCut: true);
        }
    }

    private void BeginPlayback(int speed = 1, bool previewCut = false)
    {
        playbackCancellation?.Cancel();
        IsEditingSubject = false;
        playbackTask = PlayAsync(playbackTask, speed, previewCut);
    }
}
