using Android.Graphics;
using Android.Views;
using Android.Widget;
using DiveClear.Core;

namespace SeaClear.Pocket;

public sealed partial class MainActivity
{
    private FrameLayout previewHost = null!;
    private ImageView? reviewImage;
    private Bitmap? reviewBitmap;
    private ImageView? paradeImage;
    private TextView reviewStatus = null!;
    private Button saveButton = null!;
    private CheckBox auto = null!, fadeIn = null!, fadeOut = null!, scope = null!;
    private PhotoFrameData? firstFrame;
    private CorrectionSettings fit = CorrectionSettings.Neutral;
    private int editRequest;
    private CancellationTokenSource? saveCancellation;
    private bool RenderScope => active && reviewed is not null && scope.Checked;
    private CorrectionSettings CurrentLook => auto.Checked ? fit : CorrectionSettings.Neutral;

    private async void OpenReview(PocketItem item)
    {
        CloseItem();
        StopFolderWork();
        RememberItem(item);
        reviewed = item;
        reviewLife = new();
        var token = reviewLife.Token;
        var column = new LinearLayout(this) { Orientation = Orientation.Vertical };
        column.SetPadding(Dip(6), Dip(2), Dip(6), Dip(4));
        var header = Row(column);
        ReviewButton(header, "Folder", ReturnToGallery);
        var title = new TextView(this) { Text = item.Name, TextSize = 17, Gravity = GravityFlags.CenterVertical };
        title.SetMaxLines(2);
        header.AddView(title, new LinearLayout.LayoutParams(0, -2, 3));
        previewHost = new FrameLayout(this);
        reviewImage = new ImageView(this) { ContentDescription = "Review preview" };
        reviewImage.SetScaleType(ImageView.ScaleType.FitCenter);
        reviewImage.SetBackgroundColor(Color.Black);
        previewHost.AddView(reviewImage, new FrameLayout.LayoutParams(-1, -1));
        column.AddView(previewHost, new LinearLayout.LayoutParams(-1, 0, 1));
        if (!item.IsVideo)
            reviewImage.SetOnTouchListener(new PhotoTouch(reviewImage, delta => Navigate(item, delta), Dip(50)));
        paradeImage = new ImageView(this) { ContentDescription = "Red, green and blue parade" };
        paradeImage.SetScaleType(ImageView.ScaleType.FitXy);
        column.AddView(paradeImage, new LinearLayout.LayoutParams(-1, Dip(68)));
        // Keep the preview visible in landscape; only the controls scroll.
        var scroll = new ReviewControls(this);
        var controls = new LinearLayout(this) { Orientation = Orientation.Vertical };
        scroll.AddView(controls);
        column.AddView(scroll, new LinearLayout.LayoutParams(-1, -2));
        var options = Row(controls);
        auto = Box(options, "Auto RGB", true);
        scope = Box(options, "Parade", true);
        if (item.IsVideo)
        {
            fadeIn = Box(options, "Fade in", true);
            fadeOut = Box(options, "Fade out", true);
            AddClipControls(controls);
        }
        if (!item.IsVideo)
            AddFolderBurstStrip(controls, item);
        var navigation = Row(controls);
        ReviewButton(navigation, "Previous", () => Navigate(item, -1)).Enabled = Neighbor(item, -1) is not null;
        ReviewButton(navigation, "Keep", () => { SetFlag(item, false); Advance(item); });
        var flag = ReviewButton(navigation, item.Flagged ? "Unflag" : "Flag", () => { SetFlag(item, !item.Flagged); Advance(item); });
        flag.ContentDescription = "Toggle removal flag; does not trash the item";
        ReviewButton(navigation, "Next", () => Navigate(item, 1)).Enabled = Neighbor(item, 1) is not null;
        reviewStatus = new TextView(this) { Text = "Opening preview..." };
        controls.AddView(reviewStatus);
        saveButton = ReviewButton(Row(controls), "Save edited copy", () => SaveCopy(item, token));
        saveButton.Enabled = false;
        SetContentView(column);
        auto.CheckedChange += (_, _) => LookChanged();
        scope.CheckedChange += (_, _) =>
        {
            paradeImage.Visibility = scope.Checked ? ViewStates.Visible : ViewStates.Gone;
            if (scope.Checked) RefreshScope();
            else InvalidateScope();
        };
        if (item.IsVideo)
        {
            fadeIn.CheckedChange += (_, _) => LookChanged();
            fadeOut.CheckedChange += (_, _) => LookChanged();
        }
        try
        {
            if (item.UnsupportedReason is { } reason)
                throw new NotSupportedException(reason);
            var loaded = await Task.Run(() =>
            {
                var frame = item.IsVideo ? PocketVideo.FirstFrame(this, item.Uri, 1280) : PhotoCodec.Read(this, item.Uri, 1600);
                var settings = ColorProcessor.AutoFitRgb(frame.Pixels, frame.Width, frame.Height, CorrectionSettings.Neutral, token);
                return (frame, settings);
            }, token);
            token.ThrowIfCancellationRequested();
            (firstFrame, fit) = loaded;
            bool canSave = item.IsVideo || firstFrame.MimeType is "image/jpeg" or "image/png";
            reviewStatus.Text = canSave ? "" : "Preview only. Photo export supports JPEG and PNG.";
            if (item.IsVideo)
                OpenClip(item);
            saveButton.Enabled = canSave;
            LookChanged();
        }
        catch (Exception ex) when (token.IsCancellationRequested || ex is not OutOfMemoryException)
        {
            if (!token.IsCancellationRequested)
                reviewStatus.Text = $"Can't open this item: {ex.Message}";
        }
    }

    private sealed class ReviewControls(MainActivity owner) : ScrollView(owner)
    {
        protected override void OnMeasure(int widthMeasureSpec, int heightMeasureSpec)
        {
            int available = MeasureSpec.GetSize(heightMeasureSpec);
            base.OnMeasure(widthMeasureSpec, MeasureSpec.MakeMeasureSpec(available / 2, MeasureSpecMode.AtMost));
        }
    }

    private LinearLayout Row(LinearLayout parent)
    {
        var row = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        parent.AddView(row);
        return row;
    }

    private CheckBox Box(LinearLayout row, string name, bool value)
    {
        var check = new CheckBox(this) { Text = name, Checked = value, TextSize = 12 };
        row.AddView(check);
        return check;
    }

    private void Navigate(PocketItem item, int delta)
    {
        if (Neighbor(item, delta) is { } next)
            OpenReview(next);
    }

    private void Advance(PocketItem item)
    {
        if (Neighbor(item, 1) is { } next)
            OpenReview(next);
        else
            ReturnToGallery();
    }

    private async void LookChanged()
    {
        if (firstFrame is not { } frame || reviewLife is null)
            return;
        InvalidateScope();
        lastScopeFrame = null;
        if (reviewed?.IsVideo == true && UpdateClipLook())
            return;
        int version = ++editRequest;
        var token = reviewLife.Token;
        var look = CurrentLook;
        try
        {
            var result = await Task.Run(() => frame with
            {
                Pixels = ColorProcessor.Process(frame.Pixels, frame.Width, frame.Height, look, token)
            }, token);
            if (version != editRequest || token.IsCancellationRequested)
                return;
            var bitmap = PhotoCodec.BitmapFrom(result);
            reviewImage!.SetImageBitmap(bitmap);
            reviewBitmap?.Dispose();
            reviewBitmap = bitmap;
            lastScopeFrame = result;
            if (RenderScope)
                QueueScope(result);
        }
        catch (Exception ex) when (token.IsCancellationRequested || ex is not OutOfMemoryException)
        {
            if (!token.IsCancellationRequested)
                reviewStatus.Text = ex.Message;
        }
    }

    private async void SaveCopy(PocketItem item, CancellationToken token)
    {
        if (saveCancellation is { } previous)
        {
            previous.Cancel();
            return;
        }
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        saveCancellation = cancellation;
        var ct = cancellation.Token;
        bool png = firstFrame?.MimeType == "image/png";
        string extension = item.IsVideo ? ".mp4" : png ? ".png" : ".jpg";
        string? temporary = null;
        var settings = CurrentLook;
        bool start = item.IsVideo && fadeIn.Checked, end = item.IsVideo && fadeOut.Checked;
        PauseClip();
        saveButton.Text = "Cancel save";
        var progress = new Progress<double>(p =>
        {
            if (!ct.IsCancellationRequested && ReferenceEquals(saveCancellation, cancellation))
                reviewStatus.Text = $"Saving edited copy: {Math.Clamp(p, 0, 1):P0}";
        });
        try
        {
            temporary = await Task.Run(() => EditedCopies.NewTemporaryPath(this, extension), ct);
            ct.ThrowIfCancellationRequested();
            if (item.IsVideo)
            {
                using var exporter = new PocketVideo(this, item.Uri);
                await exporter.ExportAsync(temporary, settings, start, end, progress, ct);
            }
            else
                await Task.Run(() => PhotoCodec.Export(this, item.Uri, temporary, png, settings, progress, ct), ct);
            string saved = await Task.Run(() => EditedCopies.PublishAsync(this, temporary, item.Name,
                item.IsVideo ? "video/mp4" : png ? "image/png" : "image/jpeg", ct), ct);
            if (!token.IsCancellationRequested)
                reviewStatus.Text = $"Saved to {saved}";
        }
        catch (Exception ex) when (ct.IsCancellationRequested || ex is not OutOfMemoryException)
        {
            if (!token.IsCancellationRequested)
                reviewStatus.Text = ct.IsCancellationRequested ? "Save canceled." : $"Could not save: {ex.Message}";
        }
        finally
        {
            if (temporary is not null)
            {
                try { File.Delete(temporary); }
                catch (IOException) { /* Retried when the next process opens its staging directory. */ }
            }
            if (ReferenceEquals(saveCancellation, cancellation))
                saveCancellation = null;
            if (!token.IsCancellationRequested)
                saveButton.Text = "Save edited copy";
        }
    }
}
