using Android.Views;
using Android.Widget;

namespace SeaClear.Pocket;

public sealed partial class MainActivity
{
    private PocketVideo? clip;
    private Button? play;
    private SeekBar? scrub;
    private bool dragging;
    private long lastSample;

    private void AddClipControls(LinearLayout controls)
    {
        var transport = Row(controls);
        play = ReviewButton(transport, "Play", () =>
        {
            if (clip is null)
                return;
            if (clip.IsPlaying)
                PauseClip();
            else
            {
                clip.Play();
                play!.Text = "Pause";
            }
        });
        play.Enabled = false;
        scrub = new SeekBar(this) { Max = 1000, ContentDescription = "Video position" };
        transport.AddView(scrub, new LinearLayout.LayoutParams(0, -2, 3) { Gravity = GravityFlags.CenterVertical });
        scrub.StartTrackingTouch += (_, _) => dragging = true;
        scrub.StopTrackingTouch += (_, _) =>
        {
            dragging = false;
            SeekClip();
        };
        scrub.ProgressChanged += (_, args) =>
        {
            if (args.FromUser && !dragging)
                SeekClip();
        };
    }

    private void SeekClip()
    {
        if (clip is null)
            return;
        InvalidateScope();
        lastScopeFrame = null;
        clip.Seek(TimeSpan.FromTicks(clip.Duration.Ticks * scrub!.Progress / scrub.Max));
    }

    private void OpenClip(PocketItem item)
    {
        var decoder = new TextureView(this);
        previewHost.AddView(decoder, 0, new FrameLayout.LayoutParams(-1, -1));
        var player = clip = new PocketVideo(this, item.Uri);
        play!.Enabled = true;
        lastSample = 0;
        player.PlaybackError += error =>
        {
            if (clip == player)
                reviewStatus.Text = $"Playback unavailable: {error}";
        };
        player.AttachPreview(decoder, (frame, position) =>
        {
            if (clip != player || !active)
                return;
            if (reviewBitmap is null || reviewBitmap.Width != frame.Width || reviewBitmap.Height != frame.Height)
            {
                var next = PhotoCodec.BitmapFrom(frame);
                reviewImage!.SetImageBitmap(next);
                reviewBitmap?.Dispose();
                reviewBitmap = next;
            }
            else
            {
                PhotoCodec.WriteBitmap(reviewBitmap, frame);
                reviewImage!.Invalidate();
            }
            lastScopeFrame = frame;
            long now = Android.OS.SystemClock.ElapsedRealtime();
            if (RenderScope && (!player.IsPlaying || now - lastSample >= 100))
            {
                lastSample = now;
                QueueScope(frame);
            }
            if (!dragging && player.Duration.Ticks > 0)
                scrub!.Progress = Math.Clamp((int)(position.TotalMilliseconds / player.Duration.TotalMilliseconds * 1000), 0, 1000);
            play!.Text = player.IsPlaying ? "Pause" : "Play";
        });
    }

    private bool UpdateClipLook()
    {
        if (clip is null)
            return false;
        clip.SetLook(CurrentLook, fadeIn.Checked, fadeOut.Checked);
        return true;
    }

    private bool RequestClipScope()
    {
        if (clip is null)
            return false;
        if (lastScopeFrame is { } frame)
            QueueScope(frame);
        else
            UpdateClipLook();
        return true;
    }

    private void PauseClip()
    {
        clip?.Pause();
        if (play is not null)
            play.Text = "Play";
    }

    private void StopClip()
    {
        clip?.Dispose();
        clip = null;
        dragging = false;
        play = null;
        scrub = null;
    }
}
