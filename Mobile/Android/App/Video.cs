using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Android.Content;
using Android.Graphics;
using Android.Media;
using Android.OS;
using Android.Runtime;
using Android.Views;
using DiveClear.Core;
using NativeVideo = Org.Seaclear.Pocket.Media.VideoTranscoder;
using OperationCanceledException = System.OperationCanceledException;
using Uri = Android.Net.Uri;

namespace SeaClear.Pocket;

internal sealed class PocketVideo : IDisposable
{
    private static readonly ConditionalWeakTable<Uri, long[]> ProbeCache = new();
    private readonly Context context;
    private readonly Uri uri;
    private readonly CancellationTokenSource lifetime = new();
    private readonly int previewWidth, previewHeight;
    private readonly double lastFrameSeconds;
    private readonly Handler ui = new(Looper.MainLooper!);
    private TextureView? decoderView;
    private Listener? listener;
    private Surface? surface;
    private MediaPlayer? player;
    private Action<PhotoFrameData, TimeSpan>? display;
    private Bitmap? capture;
    private CorrectionSettings settings = CorrectionSettings.Neutral;
    private bool fadeIn = true, fadeOut = true;
    private bool disposed, prepared, playingRequested, busy, dirty, hasTexture, seeking, volumeTickPending;
    private TimeSpan? pendingSeek;
    private TimeSpan heldPosition;
    private long generation;

    public PocketVideo(Context context, Uri uri)
    {
        this.context = context.ApplicationContext ?? context;
        this.uri = uri;
        long[] info = Inspect(context, uri);
        Duration = TimeSpan.FromMicroseconds(info[2]);
        lastFrameSeconds = info[3] / 1e6;
        double scale = Math.Min(1, 640d / Math.Max(info[0], info[1]));
        previewWidth = Math.Max(1, (int)Math.Round(info[0] * scale));
        previewHeight = Math.Max(1, (int)Math.Round(info[1] * scale));
    }

    private static long[] Inspect(Context context, Uri uri)
    {
        try { return ProbeCache.GetValue(uri, id => NativeVideo.Inspect(context, id)!); }
        catch (Java.Lang.UnsupportedOperationException e) { throw new NotSupportedException(e.Message, e); }
    }

    internal static void CheckSupported(Context context, Uri uri) => Inspect(context, uri);

    public static PhotoFrameData FirstFrame(Context context, Uri uri, int maxEdge)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxEdge);
        try
        {
            var info = Inspect(context, uri);
            using var frame = NativeVideo.FirstFrame(context, uri, maxEdge, (int)info[0], (int)info[1])
                ?? throw new IOException("Android could not decode a video frame.");
            return PhotoCodec.FromBitmap(frame);
        }
        catch (Java.Lang.UnsupportedOperationException e) { throw new NotSupportedException(e.Message, e); }
    }

    public TimeSpan Duration { get; }
    public TimeSpan Position => pendingSeek ?? (prepared && player != null ? TimeSpan.FromMilliseconds(player.CurrentPosition) : heldPosition);
    public bool IsPlaying => prepared && player?.IsPlaying == true;
    public event Action<string>? PlaybackError;

    public void AttachPreview(TextureView decoderView, Action<PhotoFrameData, TimeSpan> display)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (this.decoderView != null)
            throw new InvalidOperationException("The preview is already attached.");
        this.decoderView = decoderView;
        this.display = display;
        listener = new Listener(this);
        decoderView.SurfaceTextureListener = listener;
        if (decoderView.IsAvailable && decoderView.SurfaceTexture is { } texture)
            SurfaceAvailable(texture);
    }

    private sealed class Listener(PocketVideo owner) : Java.Lang.Object, TextureView.ISurfaceTextureListener
    {
        public void OnSurfaceTextureAvailable(SurfaceTexture surface, int width, int height) => owner.SurfaceAvailable(surface);
        public bool OnSurfaceTextureDestroyed(SurfaceTexture surface)
        {
            owner.DetachPlayer();
            return true;
        }
        public void OnSurfaceTextureSizeChanged(SurfaceTexture surface, int width, int height) { }
        public void OnSurfaceTextureUpdated(SurfaceTexture surface)
        {
            owner.hasTexture = true;
            owner.Render();
        }
    }

    private void SurfaceAvailable(SurfaceTexture texture)
    {
        if (disposed || player != null) return;
        try
        {
            surface = new Surface(texture);
            player = new MediaPlayer();
            player.Prepared += PlayerPrepared;
            player.SeekComplete += SeekComplete;
            player.Completion += Complete;
            player.Error += Error;
            player.SetSurface(surface);
            player.SetDataSource(context, uri);
            player.PrepareAsync();
        }
        catch (Exception e) { Fail(e.Message); }
    }

    private void PlayerPrepared(object? sender, EventArgs args)
    {
        if (disposed || sender != player) return;
        prepared = true;
        Seek(pendingSeek ?? heldPosition);
    }

    private void SeekComplete(object? sender, EventArgs args)
    {
        if (disposed || sender != player) return;
        seeking = false;
        if (pendingSeek is { } latest)
        {
            Seek(latest);
            return;
        }
        if (playingRequested) Play();
        Render();
    }

    private void Complete(object? sender, EventArgs args)
    {
        if (disposed || sender != player) return;
        playingRequested = false;
        heldPosition = Duration;
        Render();
    }

    private void Error(object? sender, MediaPlayer.ErrorEventArgs e)
    {
        e.Handled = true;
        if (!disposed && sender == player)
            Fail($"Android could not play this clip ({e.What}, {e.Extra}).");
    }

    private void Fail(string message)
    {
        prepared = false;
        DetachPlayer();
        PlaybackError?.Invoke(message);
    }

    public void Play()
    {
        if (disposed) return;
        playingRequested = true;
        if (!prepared || player == null || seeking) return;
        if (Position >= Duration)
        {
            Seek(TimeSpan.Zero);
            return;
        }
        UpdateVolume();
        player.Start();
        ScheduleVolumeTick();
    }

    public void Pause()
    {
        playingRequested = false;
        if (!prepared || player == null) return;
        if (player.IsPlaying) player.Pause();
        ++generation;
        Render();
    }

    public void Seek(TimeSpan position)
    {
        if (disposed) return;
        heldPosition = position = TimeSpan.FromTicks(Math.Clamp(position.Ticks, 0, Duration.Ticks));
        ++generation;
        if (!prepared || player == null || seeking)
        {
            pendingSeek = position;
            return;
        }
        pendingSeek = null;
        seeking = true;
        if (player.IsPlaying) player.Pause();
        player.SeekTo((long)position.TotalMilliseconds, MediaPlayerSeekMode.Closest);
    }

    public void SetLook(CorrectionSettings settings, bool fadeIn, bool fadeOut)
    {
        this.settings = settings;
        this.fadeIn = fadeIn;
        this.fadeOut = fadeOut;
        ++generation;
        UpdateVolume();
        if (IsPlaying) ScheduleVolumeTick();
        Render();
    }

    private void UpdateVolume()
    {
        if (!prepared || player == null || disposed) return;
        double t = Position.TotalSeconds;
        float volume = (float)((fadeIn ? Math.Clamp(t, 0, 1) : 1) * (fadeOut ? Math.Clamp(Duration.TotalSeconds - t, 0, 1) : 1));
        player.SetVolume(volume, volume);
    }

    private void ScheduleVolumeTick()
    {
        if (volumeTickPending || !(fadeIn || fadeOut)) return;
        double t = Position.TotalSeconds, left = Duration.TotalSeconds - t;
        // Drive the envelope from the media clock, independently of source frame rate or busy image processing.
        long delay = fadeIn && t < 1 || fadeOut && left < 1.25 ? 20 : 200;
        volumeTickPending = true;
        ui.PostDelayed(() =>
        {
            volumeTickPending = false;
            if (disposed || !IsPlaying) return;
            UpdateVolume();
            ScheduleVolumeTick();
        }, delay);
    }

    // Only one bitmap is captured/processed at a time. New frames replace the pending request, not the in-flight pixels.
    private void Render()
    {
        if (disposed || !prepared || seeking || !hasTexture || decoderView?.IsAvailable != true) return;
        if (busy) { dirty = true; return; }
        dirty = false;
        try
        {
            capture ??= Bitmap.CreateBitmap(previewWidth, previewHeight, Bitmap.Config.Argb8888!)!;
            if (decoderView.GetBitmap(capture) == null) return;
            var position = Position;
            var look = settings;
            var gain = PictureFade.Factor(position.TotalSeconds, lastFrameSeconds - position.TotalSeconds, fadeIn ? 1 : 0, fadeOut ? 1 : 0);
            long version = generation;
            var bitmap = capture;
            var token = lifetime.Token;
            busy = true;
            _ = Task.Run(() =>
            {
                PhotoFrameData? frame = null;
                string? error = null;
                try
                {
                    token.ThrowIfCancellationRequested();
                    var raw = PhotoCodec.FromBitmap(bitmap);
                    byte[] corrected = ColorProcessor.Process(raw.Pixels, raw.Width, raw.Height, look, token);
                    PictureFade.Apply(corrected, gain);
                    frame = new(corrected, raw.Width, raw.Height);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                catch (Exception e) { error = e.Message; }
                ui.Post(() =>
                {
                    busy = false;
                    if (disposed) { DisposeCapture(); ui.Dispose(); return; }
                    if (version == generation)
                    {
                        if (error != null) { Fail(error); return; }
                        if (frame != null) display?.Invoke(frame, position);
                    }
                    if (dirty) Render();
                });
            });
        }
        catch (Exception e) { Fail(e.Message); }
    }

    private void DetachPlayer()
    {
        ++generation;
        if (prepared && player != null) heldPosition = Position;
        prepared = playingRequested = hasTexture = dirty = seeking = false;
        if (player != null)
        {
            player.Prepared -= PlayerPrepared;
            player.SeekComplete -= SeekComplete;
            player.Completion -= Complete;
            player.Error -= Error;
            player.Release();
            player.Dispose();
            player = null;
        }
        surface?.Dispose();
        surface = null;
    }

    public async Task ExportAsync(string temporaryMp4Path, CorrectionSettings settings, bool fadeIn, bool fadeOut,
        IProgress<double> progress, CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
        token = linked.Token;
        token.ThrowIfCancellationRequested();
        using var job = new NativeVideo(context, uri, temporaryMp4Path, fadeIn, fadeOut);
        using var registration = token.Register(job.Cancel);
        Task worker = Task.Run(() =>
        {
            using (new FileStream(temporaryMp4Path, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            bool complete = false;
            try
            {
                job.Open();
                int w = job.Width(), h = job.Height();
                byte[] input = new byte[checked(w * h * 4)], output = new byte[input.Length];
                using var buffer = job.Pixels() ?? throw new IOException("No decoded frame buffer.");
                var address = JNIEnv.GetDirectBufferAddress(buffer.Handle);
                if (address == IntPtr.Zero) throw new IOException("Inaccessible decoded frame buffer.");
                while (job.Advance())
                {
                    token.ThrowIfCancellationRequested();
                    Marshal.Copy(address, input, 0, input.Length);
                    SwapRedBlue(input);
                    ColorProcessor.ProcessInto(input, output, w, h, settings, token);
                    long time = job.PositionUs();
                    double gain = PictureFade.Factor(time / 1e6, (job.FinalFrameUs() - time) / 1e6, fadeIn ? 1 : 0, fadeOut ? 1 : 0);
                    PictureFade.Apply(output, gain);
                    SwapRedBlue(output);
                    Marshal.Copy(output, 0, address, output.Length);
                    job.Encode();
                }
                job.Finish();
                token.ThrowIfCancellationRequested();
                complete = true;
            }
            catch (Exception) when (token.IsCancellationRequested) { throw new OperationCanceledException(token); }
            catch (Java.Lang.UnsupportedOperationException e) { throw new NotSupportedException(e.Message, e); }
            finally
            {
                try { job.Close(); }
                finally { if (!complete) File.Delete(temporaryMp4Path); }
            }
        }, token);
        try
        {
            while (!worker.IsCompleted && await Task.WhenAny(worker, Task.Delay(200)).ConfigureAwait(false) != worker)
                progress.Report(job.Fraction());
        }
        catch { job.Cancel(); throw; }
        finally { await worker.ConfigureAwait(false); }
        progress.Report(1);
    }

    private static void SwapRedBlue(Span<byte> pixels)
    {
        foreach (ref uint p in MemoryMarshal.Cast<byte, uint>(pixels))
            p = (p & 0xff00ff00) | ((p & 0xff) << 16) | ((p >> 16) & 0xff);
    }

    private void DisposeCapture()
    {
        capture?.Dispose();
        capture = null;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        lifetime.Cancel();
        lifetime.Dispose();
        DetachPlayer();
        if (decoderView != null) decoderView.SurfaceTextureListener = null;
        listener?.Dispose();
        listener = null;
        decoderView = null;
        display = null;
        if (!busy) { DisposeCapture(); ui.Dispose(); }
    }
}
