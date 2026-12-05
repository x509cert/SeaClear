package org.seaclear.pocket.media;

import android.content.Context;
import android.graphics.Bitmap;
import android.graphics.Canvas;
import android.graphics.ColorSpace;
import android.graphics.Paint;
import android.graphics.Rect;
import android.graphics.SurfaceTexture;
import android.media.*;
import android.net.Uri;
import android.opengl.*;
import android.os.Handler;
import android.os.HandlerThread;
import android.view.Surface;

import java.io.File;
import java.io.IOException;
import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.nio.FloatBuffer;
import java.util.concurrent.CancellationException;

/** Synchronous pump: all EGL and codec operations run on the calling export thread. */
public final class VideoTranscoder {
    private static final String AVC = MediaFormat.MIMETYPE_VIDEO_AVC, AAC = MediaFormat.MIMETYPE_AUDIO_AAC;
    private static final long WAIT = 10000, STALL_NS = 30000000000L;
    private final Context context;
    private final Uri uri;
    private final String path;
    private final boolean fadeIn, fadeOut;
    private volatile boolean cancelled;
    private Spec spec;
    private MediaExtractor source, audio;
    private MediaCodec decoder, encoder;
    private MediaMuxer mux;
    private boolean muxStarted, sourceEnd, decodeEnd, encoderEnd;
    private int videoTrack, audioTrack, queued = -1;
    private final MediaCodec.BufferInfo decoded = new MediaCodec.BufferInfo(), packet = new MediaCodec.BufferInfo();
    private Surface encoderSurface;
    private Gl gl;
    private File audioTemp;
    private ByteBuffer sound;
    private long audioOffset, pts, firstPts = -1, previousPts = -1, lastAudio = -1;
    private int rendered, written;
    private volatile double progress;

    public VideoTranscoder(Context context, Uri uri, String path, boolean fadeIn, boolean fadeOut) {
        this.context = context; this.uri = uri; this.path = path; this.fadeIn = fadeIn; this.fadeOut = fadeOut;
    }
    public void cancel() { cancelled = true; }
    private void check() { if (cancelled) throw new CancellationException("Video export cancelled."); }
    private void deadline(long last) {
        check();
        if (System.nanoTime() - last > STALL_NS) throw new IllegalStateException("Android media codec stopped making progress.");
    }
    public double fraction() { return progress; }
    public int width() { return spec.w; }
    public int height() { return spec.h; }
    public ByteBuffer pixels() { return gl.pixels; }
    public long positionUs() { return pts - firstPts; }
    public long finalFrameUs() { return queued == -1 ? positionUs() : spec.finalFrameUs; }

    private static final class Spec {
        int vi = -1, ai = -1, w, h, rotation, fps, sw, sh;
        long videoUs, duration, finalFrameUs = -1;
        MediaFormat video, audio, target;
        String encoder, decoder, audioEncoder, audioDecoder;
    }
    private static MediaExtractor extractor(Context ctx, Uri uri) throws IOException {
        MediaExtractor e = new MediaExtractor();
        try { e.setDataSource(ctx, uri, null); return e; }
        catch (IOException | RuntimeException ex) { e.release(); throw ex; }
    }
    private static int value(MediaFormat f, String key, int fallback) {
        Number number = f.containsKey(key) ? f.getNumber(key) : null;
        return number != null ? number.intValue() : fallback;
    }
    private static long duration(MediaFormat f) {
        return f.containsKey(MediaFormat.KEY_DURATION) ? f.getLong(MediaFormat.KEY_DURATION) : 0;
    }
    private static void require(boolean ok, String message) {
        if (!ok) throw new UnsupportedOperationException(message);
    }
    private static Spec probe(Context ctx, Uri uri) throws IOException {
        Spec s = new Spec();
        try (MediaMetadataRetriever r = new MediaMetadataRetriever()) {
            r.setDataSource(ctx, uri);
            require("video/mp4".equals(r.extractMetadata(MediaMetadataRetriever.METADATA_KEY_MIMETYPE)),
                    "Only MP4 video containers are supported.");
        }
        MediaExtractor e = extractor(ctx, uri);
        try {
            require(e.getDrmInitData() == null, "Protected video cannot be edited.");
            for (int i = 0; i < e.getTrackCount(); ++i) {
                MediaFormat f = e.getTrackFormat(i);
                String mime = f.getString(MediaFormat.KEY_MIME);
                if (mime != null && mime.startsWith("video/")) {
                    require(s.vi < 0 && AVC.equals(mime), "Only single-track SDR H.264 video is supported.");
                    s.vi = i; s.video = f;
                } else if (mime != null && mime.startsWith("audio/")) {
                    require(s.ai < 0 && AAC.equals(mime), "Only silent clips or a single AAC audio track are supported.");
                    s.ai = i; s.audio = f;
                }
            }
            if (s.vi >= 0) {
                e.selectTrack(s.vi);
                long start = e.getSampleTime(), end = duration(s.video);
                if (start >= 0 && end > 0) {
                    e.seekTo(start + end - 1, MediaExtractor.SEEK_TO_PREVIOUS_SYNC);
                    long last = -1;
                    // Locate the actual last presentation timestamp, not duration minus a guessed frame interval.
                    // Bound work for malformed indexes or a single enormous GOP.
                    for (int n = 0; n < 4096 && e.getSampleTime() >= 0; ++n) {
                        last = Math.max(last, e.getSampleTime());
                        if (!e.advance()) { s.finalFrameUs = Math.max(0,last-start); break; }
                    }
                }
            }
        } finally { e.release(); }
        require(s.vi >= 0, "No H.264 video track.");
        MediaFormat f = s.video;
        int transfer = value(f, MediaFormat.KEY_COLOR_TRANSFER, MediaFormat.COLOR_TRANSFER_SDR_VIDEO);
        int standard = value(f, MediaFormat.KEY_COLOR_STANDARD, MediaFormat.COLOR_STANDARD_BT709);
        require((transfer == MediaFormat.COLOR_TRANSFER_SDR_VIDEO || transfer == 0) &&
                (standard == 0 || standard == MediaFormat.COLOR_STANDARD_BT709 ||
                 standard == MediaFormat.COLOR_STANDARD_BT601_NTSC || standard == MediaFormat.COLOR_STANDARD_BT601_PAL) &&
                !f.containsKey(MediaFormat.KEY_HDR_STATIC_INFO), "HDR and wide-gamut clips are not supported.");
        ByteBuffer sps = f.getByteBuffer("csd-0");
        require(sps != null, "Missing H.264 sequence information.");
        ByteBuffer bytes = sps.duplicate();
        while (bytes.hasRemaining() && bytes.get(bytes.position()) == 0) bytes.get();
        require(bytes.remaining() >= 3 && bytes.get() == 1 && (bytes.get() & 31) == 7, "Unrecognized H.264 sequence information.");
        int profile = bytes.get() & 255;
        require(profile == 66 || profile == 77 || profile == 88 || profile == 100, "Only 8-bit SDR H.264 profiles are supported.");
        require(value(f, "sar-width", 1) == value(f, "sar-height", 1), "Anamorphic video is not supported.");
        s.sw = value(f, "crop-right", f.getInteger(MediaFormat.KEY_WIDTH)-1) - value(f, "crop-left", 0) + 1;
        s.sh = value(f, "crop-bottom", f.getInteger(MediaFormat.KEY_HEIGHT)-1) - value(f, "crop-top", 0) + 1;
        s.rotation = value(f, MediaFormat.KEY_ROTATION, 0);
        require(s.sw > 0 && s.sh > 0 && (s.rotation == 0 || s.rotation == 90 || s.rotation == 180 || s.rotation == 270),
                "Unsupported video dimensions or rotation.");
        s.videoUs = duration(f); s.duration = Math.max(s.videoUs, s.ai < 0 ? 0 : duration(s.audio));
        require(s.videoUs > 0, "Missing video duration.");
        s.fps = value(f, MediaFormat.KEY_FRAME_RATE, 30);
        if (s.fps <= 0) s.fps = 30;
        if (s.finalFrameUs < 0) s.finalFrameUs = Math.max(0,s.videoUs - 1000000L / s.fps);
        MediaCodecList codecs = new MediaCodecList(MediaCodecList.REGULAR_CODECS);
        s.decoder = codecs.findDecoderForFormat(f);
        require(s.decoder != null, "This phone has no decoder for this video profile/size.");
        double scale = Math.min(1, Math.min(1920.0 / Math.max(s.sw,s.sh), 1080.0 / Math.min(s.sw,s.sh)));
        int idealW = (int)Math.round(s.sw*scale), idealH = (int)Math.round(s.sh*scale);
        for (MediaCodecInfo info : codecs.getCodecInfos()) {
            if (!info.isEncoder()) continue;
            MediaCodecInfo.CodecCapabilities caps;
            try { caps = info.getCapabilitiesForType(AVC); } catch (IllegalArgumentException unsupported) { continue; }
            boolean surface = false;
            for (int color : caps.colorFormats) if (color == MediaCodecInfo.CodecCapabilities.COLOR_FormatSurface) surface = true;
            if (!surface) continue;
            MediaCodecInfo.VideoCapabilities vc = caps.getVideoCapabilities();
            int wa = Math.max(2, vc.getWidthAlignment()), ha = Math.max(2, vc.getHeightAlignment());
            int w = idealW / wa * wa, h = idealH / ha * ha;
            if (w <= 0 || h <= 0 || !vc.areSizeAndRateSupported(w,h,s.fps)) continue;
            MediaFormat target = MediaFormat.createVideoFormat(AVC,w,h);
            target.setInteger(MediaFormat.KEY_COLOR_FORMAT, MediaCodecInfo.CodecCapabilities.COLOR_FormatSurface);
            target.setInteger(MediaFormat.KEY_BIT_RATE, vc.getBitrateRange().clamp((int)Math.min(30000000L, Math.max(500000L,(long)w*h*s.fps/5))));
            target.setInteger(MediaFormat.KEY_FRAME_RATE,s.fps);
            target.setInteger(MediaFormat.KEY_I_FRAME_INTERVAL,1);
            target.setInteger(MediaFormat.KEY_MAX_B_FRAMES,0);
            target.setInteger(MediaFormat.KEY_COLOR_STANDARD, MediaFormat.COLOR_STANDARD_BT709);
            target.setInteger(MediaFormat.KEY_COLOR_TRANSFER, MediaFormat.COLOR_TRANSFER_SDR_VIDEO);
            target.setInteger(MediaFormat.KEY_COLOR_RANGE, MediaFormat.COLOR_RANGE_LIMITED);
            s.w=w; s.h=h; s.encoder=info.getName(); s.target=target; break;
        }
        require(s.target != null, "This phone cannot encode H.264 at the required size and frame rate.");
        if (s.ai >= 0) {
            require(s.audio.getInteger(MediaFormat.KEY_CHANNEL_COUNT) <= 2, "Only mono or stereo AAC is supported.");
            s.audioDecoder = codecs.findDecoderForFormat(s.audio);
            s.audioEncoder = codecs.findEncoderForFormat(aacFormat(s.audio));
            require(s.audioDecoder != null && s.audioEncoder != null, "The phone cannot process this AAC track.");
        }
        return s;
    }
    public static long[] inspect(Context ctx, Uri uri) throws IOException {
        Spec s = probe(ctx, uri);
        boolean turn = s.rotation % 180 != 0;
        return new long[] { turn ? s.sh : s.sw, turn ? s.sw : s.sh, s.duration, s.finalFrameUs };
    }
    public static Bitmap firstFrame(Context ctx, Uri uri, int maxEdge, int displayWidth, int displayHeight) throws IOException {
        double scale = Math.min(1, (double)maxEdge / Math.max(displayWidth,displayHeight));
        int w = Math.max(1,(int)Math.round(displayWidth*scale)), h = Math.max(1,(int)Math.round(displayHeight*scale));
        try (MediaMetadataRetriever r = new MediaMetadataRetriever()) {
            r.setDataSource(ctx, uri);
            MediaMetadataRetriever.BitmapParams params = new MediaMetadataRetriever.BitmapParams();
            params.setPreferredConfig(Bitmap.Config.ARGB_8888);
            Bitmap b = r.getScaledFrameAtTime(0,MediaMetadataRetriever.OPTION_CLOSEST,w,h,params);
            if (b == null) throw new IOException("Could not decode the first video frame.");
            if (b.getWidth() == w && b.getHeight() == h && b.getColorSpace() != null && b.getColorSpace().isSrgb()) return b;
            try {
                Bitmap srgb = Bitmap.createBitmap(w,h,Bitmap.Config.ARGB_8888,false,ColorSpace.get(ColorSpace.Named.SRGB));
                new Canvas(srgb).drawBitmap(b,null,new Rect(0,0,w,h),new Paint(Paint.FILTER_BITMAP_FLAG));
                return srgb;
            } finally { b.recycle(); }
        }
    }

    public void open() throws IOException {
        check(); spec = probe(context,uri);
        if (spec.ai >= 0) {
            if (fadeIn || fadeOut) {
                audioTemp = File.createTempFile("pocket-audio-", ".m4a", new File(path).getAbsoluteFile().getParentFile());
                long originalStart = transcodeAudio();
                audio = new MediaExtractor(); audio.setDataSource(audioTemp.getPath()); audio.selectTrack(0);
                require(audio.getSampleTime() >= 0, "AAC encoder produced no samples.");
                audioOffset = originalStart - audio.getSampleTime();
            } else {
                audio = extractor(context,uri); audio.selectTrack(spec.ai);
            }
            int audioIndex = audioTemp == null ? spec.ai : 0;
            sound = ByteBuffer.allocateDirect(Math.max(65536, Math.min(1 << 20,
                    value(audio.getTrackFormat(audioIndex),MediaFormat.KEY_MAX_INPUT_SIZE,65536))));
        }
        check();
        source = extractor(context,uri); source.selectTrack(spec.vi);
        encoder = MediaCodec.createByCodecName(spec.encoder);
        encoder.configure(spec.target,null,null,MediaCodec.CONFIGURE_FLAG_ENCODE);
        encoderSurface = encoder.createInputSurface(); encoder.start();
        gl = new Gl(); gl.open(spec,encoderSurface);
        decoder = MediaCodec.createByCodecName(spec.decoder);
        spec.video.setInteger(MediaFormat.KEY_ROTATION,0); // Pixels retain coded orientation. MP4 carries the display hint once.
        decoder.configure(spec.video,gl.surface,null,0); decoder.start();
        mux = new MediaMuxer(path,MediaMuxer.OutputFormat.MUXER_OUTPUT_MPEG_4);
        mux.setOrientationHint(spec.rotation);
        if (audio != null) audioTrack = mux.addTrack(audio.getTrackFormat(audioTemp == null ? spec.ai : 0));
        nextOutput();
    }
    private static boolean feed(MediaCodec codec, MediaExtractor e, int index) {
        ByteBuffer b = codec.getInputBuffer(index); b.clear();
        long time = e.getSampleTime(), size = e.getSampleSize();
        if (time < 0) { codec.queueInputBuffer(index,0,0,0,MediaCodec.BUFFER_FLAG_END_OF_STREAM); return true; }
        require(size >= 0 && size <= b.capacity(), "Compressed sample exceeds decoder input capacity.");
        int count = e.readSampleData(b,0);
        if (count != size) throw new IllegalStateException("Incomplete compressed media sample.");
        codec.queueInputBuffer(index,0,count,time,0); e.advance(); return false;
    }
    private void nextOutput() {
        queued = -1; long last = System.nanoTime();
        while (!decodeEnd) {
            deadline(last);
            if (!sourceEnd) {
                int i = decoder.dequeueInputBuffer(0);
                if (i >= 0) { sourceEnd = feed(decoder,source,i); last = System.nanoTime(); }
            }
            int i = decoder.dequeueOutputBuffer(decoded, WAIT);
            if (i < 0) continue;
            decodeEnd = (decoded.flags & MediaCodec.BUFFER_FLAG_END_OF_STREAM) != 0;
            if (decoded.size != 0) { queued = i; return; }
            decoder.releaseOutputBuffer(i,false);
        }
    }
    public boolean advance() {
        check();
        if (queued < 0) return false;
        pts = decoded.presentationTimeUs;
        if (firstPts < 0) firstPts = pts;
        require(pts >= 0 && pts > previousPts,"Non-increasing decoded video timestamps.");
        previousPts = pts;
        decoder.releaseOutputBuffer(queued,true);
        gl.read(this);
        nextOutput(); // One decoded frame of lookahead identifies the true last frame, including VFR clips.
        return true;
    }
    public void encode() {
        check(); drainVideo(false);
        gl.write(pts); ++rendered;
        progress = .2 + .78 * Math.min(1, (double)(pts-firstPts)/spec.videoUs);
    }
    private void audioThrough(long until) {
        if (audio == null) return;
        while (audio.getSampleTime() >= 0 && audio.getSampleTime()+audioOffset <= until) {
            check();
            long time = audio.getSampleTime()+audioOffset, size = audio.getSampleSize();
            if (time < 0) { audio.advance(); continue; } // AAC preroll before the source timeline is not audible.
            require(size >= 0 && size <= sound.capacity(), "AAC sample exceeds the track buffer.");
            sound.clear();
            int count = audio.readSampleData(sound,0);
            if (count != size) throw new IllegalStateException("Incomplete AAC sample.");
            MediaCodec.BufferInfo ai = new MediaCodec.BufferInfo();
            ai.set(0,count,time,MediaCodec.BUFFER_FLAG_KEY_FRAME);
            mux.writeSampleData(audioTrack,sound,ai);
            lastAudio = time;
            audio.advance();
        }
    }
    private void drainVideo(boolean eos) {
        long last = System.nanoTime();
        while (!encoderEnd) {
            deadline(last);
            int i = encoder.dequeueOutputBuffer(packet,eos ? WAIT : 0);
            if (i == MediaCodec.INFO_TRY_AGAIN_LATER) { if (!eos) return; continue; }
            if (i == MediaCodec.INFO_OUTPUT_FORMAT_CHANGED) {
                videoTrack = mux.addTrack(encoder.getOutputFormat()); mux.start(); muxStarted = true; continue;
            }
            if (i < 0) continue;
            last = System.nanoTime();
            try {
                if (packet.size > 0 && (packet.flags & MediaCodec.BUFFER_FLAG_CODEC_CONFIG) == 0) {
                    audioThrough(packet.presentationTimeUs);
                    mux.writeSampleData(videoTrack,encoder.getOutputBuffer(i),packet); ++written;
                }
                encoderEnd = (packet.flags & MediaCodec.BUFFER_FLAG_END_OF_STREAM) != 0;
            } finally { encoder.releaseOutputBuffer(i,false); }
        }
    }
    public void finish() throws IOException {
        check(); encoder.signalEndOfInputStream(); drainVideo(true);
        require(written > 0 && muxStarted && written == rendered, "H.264 encoder dropped output frames.");
        audioThrough(Long.MAX_VALUE);
        require(audio == null || lastAudio >= 0, "Exported audio contains no samples.");
        // MediaMuxer otherwise guesses the last sample's duration from the previous sample (wrong for VFR).
        if (firstPts + spec.videoUs > previousPts) {
            packet.set(0,0,firstPts + spec.videoUs,MediaCodec.BUFFER_FLAG_END_OF_STREAM);
            mux.writeSampleData(videoTrack,gl.pixels,packet);
        }
        mux.stop(); muxStarted = false; mux.release(); mux = null;
        MediaExtractor verify = new MediaExtractor();
        try {
            verify.setDataSource(path);
            require(verify.getTrackCount() == (spec.ai >= 0 ? 2 : 1), "Export failed MP4 track verification.");
            for (int i = 0; i < verify.getTrackCount(); i++) {
                MediaFormat f = verify.getTrackFormat(i);
                String type = f.getString(MediaFormat.KEY_MIME);
                if (i == videoTrack) {
                    require(AVC.equals(type) && f.getInteger(MediaFormat.KEY_WIDTH) == spec.w &&
                            f.getInteger(MediaFormat.KEY_HEIGHT) == spec.h && value(f,MediaFormat.KEY_ROTATION,0) == spec.rotation,
                            "Export failed video format verification.");
                    require(Math.abs(duration(f) - spec.videoUs) <= Math.max(100000,2000000 / spec.fps),
                            "Export failed video duration verification.");
                } else {
                    require(AAC.equals(type) && f.getInteger(MediaFormat.KEY_CHANNEL_COUNT) == spec.audio.getInteger(MediaFormat.KEY_CHANNEL_COUNT)
                            && f.getInteger(MediaFormat.KEY_SAMPLE_RATE) == spec.audio.getInteger(MediaFormat.KEY_SAMPLE_RATE),
                            "Export failed audio format verification.");
                    long wanted = duration(spec.audio);
                    require(wanted == 0 || Math.abs(duration(f) - wanted) <= 150000, "Export failed audio duration verification.");
                }
                verify.selectTrack(i);
                require(verify.getSampleSize() > 0,"Empty output track.");
                verify.unselectTrack(i);
            }
        } finally { verify.release(); }
        check(); progress = 1;
    }
    private static MediaFormat aacFormat(MediaFormat input) {
        int channels = input.getInteger(MediaFormat.KEY_CHANNEL_COUNT);
        MediaFormat a = MediaFormat.createAudioFormat(AAC,input.getInteger(MediaFormat.KEY_SAMPLE_RATE),channels);
        a.setInteger(MediaFormat.KEY_AAC_PROFILE,MediaCodecInfo.CodecProfileLevel.AACObjectLC);
        a.setInteger(MediaFormat.KEY_BIT_RATE,channels == 1 ? 96000 : 192000);
        return a;
    }
    private long transcodeAudio() throws IOException {
        MediaExtractor e = extractor(context,uri);
        MediaCodec d = null, enc = null;
        MediaMuxer m = null;
        try {
            e.selectTrack(spec.ai);
            MediaFormat input = spec.audio, target = aacFormat(input);
            int rate = target.getInteger(MediaFormat.KEY_SAMPLE_RATE), channels = target.getInteger(MediaFormat.KEY_CHANNEL_COUNT);
            input.setInteger(MediaFormat.KEY_PCM_ENCODING,AudioFormat.ENCODING_PCM_16BIT);
            d = MediaCodec.createByCodecName(spec.audioDecoder); d.configure(input,null,null,0); d.start();
            enc = MediaCodec.createByCodecName(spec.audioEncoder); enc.configure(target,null,null,MediaCodec.CONFIGURE_FLAG_ENCODE); enc.start();
            m = new MediaMuxer(audioTemp.getPath(),MediaMuxer.OutputFormat.MUXER_OUTPUT_MPEG_4);
            MediaCodec.BufferInfo di = new MediaCodec.BufferInfo(), oi = new MediaCodec.BufferInfo();
            boolean inEos = false, decodedEos = false, sentEos = false, done = false;
            int held = -1, consumed = 0, track = -1;
            long first = Long.MIN_VALUE, last = System.nanoTime(), endPts = 0;
            while (!done) {
                deadline(last);
                if (!inEos) {
                    int i = d.dequeueInputBuffer(0);
                    if (i >= 0) { inEos = feed(d,e,i); last = System.nanoTime(); }
                }
                if (held < 0 && !decodedEos) {
                    int i = d.dequeueOutputBuffer(di,0);
                    if (i == MediaCodec.INFO_OUTPUT_FORMAT_CHANGED) {
                        MediaFormat pcm = d.getOutputFormat();
                        require(value(pcm,MediaFormat.KEY_PCM_ENCODING,AudioFormat.ENCODING_PCM_16BIT) == AudioFormat.ENCODING_PCM_16BIT &&
                                pcm.getInteger(MediaFormat.KEY_CHANNEL_COUNT) == channels && pcm.getInteger(MediaFormat.KEY_SAMPLE_RATE) == rate,
                                "Unsupported decoded AAC PCM format.");
                    } else if (i >= 0) {
                        last = System.nanoTime(); decodedEos = (di.flags & MediaCodec.BUFFER_FLAG_END_OF_STREAM) != 0;
                        if (di.size != 0) { held = i; consumed = 0; } else d.releaseOutputBuffer(i,false);
                    }
                }
                if (held >= 0 || (decodedEos && !sentEos)) {
                    int i = enc.dequeueInputBuffer(0);
                    if (i >= 0) {
                        last = System.nanoTime();
                        if (held < 0) { enc.queueInputBuffer(i,0,0,endPts,MediaCodec.BUFFER_FLAG_END_OF_STREAM); sentEos = true; }
                        else {
                            ByteBuffer dest = enc.getInputBuffer(i).order(ByteOrder.nativeOrder());
                            dest.clear();
                            ByteBuffer from = d.getOutputBuffer(held).order(ByteOrder.nativeOrder());
                            int stride = channels*2, n = Math.min(di.size-consumed,dest.remaining())/stride*stride;
                            require(n > 0, "Unexpected AAC sample alignment.");
                            long time = di.presentationTimeUs + (long)(consumed/stride)*1000000/rate;
                            for (int p=0; p<n; p+=stride) {
                                double t = time/1e6 + (double)(p/stride)/rate;
                                double a = fadeIn ? Math.max(0,Math.min(1,t)) : 1;
                                double b = fadeOut ? Math.max(0,Math.min(1,spec.duration/1e6-t)) : 1;
                                for (int c=0; c<channels; ++c)
                                    dest.putShort((short)Math.round(from.getShort(di.offset+consumed+p+2*c)*a*b));
                            }
                            enc.queueInputBuffer(i,0,n,time,0); consumed += n;
                            endPts = time + (long)(n/stride)*1000000/rate;
                            if (consumed == di.size) { d.releaseOutputBuffer(held,false); held = -1; }
                            progress = .2*Math.min(1,(double)endPts/spec.duration);
                        }
                    }
                }
                int out = enc.dequeueOutputBuffer(oi,1000);
                if (out == MediaCodec.INFO_OUTPUT_FORMAT_CHANGED) { track = m.addTrack(enc.getOutputFormat()); m.start(); }
                else if (out >= 0) {
                    last = System.nanoTime();
                    try {
                        if (oi.size > 0 && (oi.flags & MediaCodec.BUFFER_FLAG_CODEC_CONFIG) == 0) {
                            if (first == Long.MIN_VALUE) first = oi.presentationTimeUs;
                            // A one-track spool must start at zero; restore the common timeline when multiplexing.
                            oi.presentationTimeUs -= first;
                            m.writeSampleData(track,enc.getOutputBuffer(out),oi);
                        }
                        done = (oi.flags & MediaCodec.BUFFER_FLAG_END_OF_STREAM) != 0;
                    } finally { enc.releaseOutputBuffer(out,false); }
                }
            }
            require(first != Long.MIN_VALUE, "AAC encoder produced no data.");
            m.stop();
            return first;
        } finally {
            release(m); release(enc); release(d); e.release();
        }
    }
    private static void release(MediaCodec c) { if (c != null) try { c.release(); } catch (RuntimeException ignored) { } }
    private static void release(MediaMuxer m) { if (m != null) try { m.release(); } catch (RuntimeException ignored) { } }
    public void close() {
        release(decoder); release(encoder);
        if (gl != null) gl.close();
        if (encoderSurface != null) encoderSurface.release();
        release(mux);
        if (source != null) source.release();
        if (audio != null) audio.release();
        if (audioTemp != null) audioTemp.delete();
    }

    private static final class Gl {
        EGLDisplay display = EGL14.EGL_NO_DISPLAY;
        EGLContext context = EGL14.EGL_NO_CONTEXT;
        EGLSurface window = EGL14.EGL_NO_SURFACE, offscreen = EGL14.EGL_NO_SURFACE;
        HandlerThread events;
        SurfaceTexture texture;
        Surface surface;
        ByteBuffer pixels;
        int width, height, fitWidth, fitHeight, oes, rgb, external, regular;
        final Object lock = new Object();
        boolean available;
        final float[] transform = new float[16], identity = new float[16];
        final FloatBuffer quad = ByteBuffer.allocateDirect(32).order(ByteOrder.nativeOrder()).asFloatBuffer();
        static void ok(boolean ok) { if (!ok) throw new IllegalStateException("Could not configure Android video graphics."); }
        void open(Spec spec,Surface encoder) {
            int w = spec.w, h = spec.h;
            width=w; height=h;
            double fit = Math.min((double)w/spec.sw,(double)h/spec.sh);
            fitWidth=Math.max(1,(int)Math.round(spec.sw*fit)); fitHeight=Math.max(1,(int)Math.round(spec.sh*fit));
            display=EGL14.eglGetDisplay(EGL14.EGL_DEFAULT_DISPLAY);
            ok(display != EGL14.EGL_NO_DISPLAY && EGL14.eglInitialize(display,new int[1],0,new int[1],0));
            int[] attributes = { EGL14.EGL_RED_SIZE,8,EGL14.EGL_GREEN_SIZE,8,EGL14.EGL_BLUE_SIZE,8,EGL14.EGL_ALPHA_SIZE,8,
                    EGL14.EGL_RENDERABLE_TYPE,EGL14.EGL_OPENGL_ES2_BIT,EGL14.EGL_SURFACE_TYPE,EGL14.EGL_WINDOW_BIT|EGL14.EGL_PBUFFER_BIT,
                    0x3142,1,EGL14.EGL_NONE }; // EGL_RECORDABLE_ANDROID
            EGLConfig[] configs=new EGLConfig[1]; int[] count=new int[1];
            ok(EGL14.eglChooseConfig(display,attributes,0,configs,0,1,count,0) && count[0]>0);
            context=EGL14.eglCreateContext(display,configs[0],EGL14.EGL_NO_CONTEXT,new int[]{EGL14.EGL_CONTEXT_CLIENT_VERSION,2,EGL14.EGL_NONE},0);
            ok(context != EGL14.EGL_NO_CONTEXT);
            window=EGL14.eglCreateWindowSurface(display,configs[0],encoder,new int[]{EGL14.EGL_NONE},0);
            offscreen=EGL14.eglCreatePbufferSurface(display,configs[0],new int[]{EGL14.EGL_WIDTH,w,EGL14.EGL_HEIGHT,h,EGL14.EGL_NONE},0);
            ok(window != EGL14.EGL_NO_SURFACE && offscreen != EGL14.EGL_NO_SURFACE);
            current(offscreen);
            quad.put(new float[]{-1,-1,1,-1,-1,1,1,1}).position(0);
            Matrix.setIdentityM(identity,0);
            oes=makeTexture(GLES11Ext.GL_TEXTURE_EXTERNAL_OES); rgb=makeTexture(GLES20.GL_TEXTURE_2D);
            GLES20.glTexImage2D(GLES20.GL_TEXTURE_2D,0,GLES20.GL_RGBA,w,h,0,GLES20.GL_RGBA,GLES20.GL_UNSIGNED_BYTE,null);
            external=program(true); regular=program(false);
            pixels=ByteBuffer.allocateDirect(w*h*4).order(ByteOrder.nativeOrder());
            events=new HandlerThread("Pocket video frames"); events.start();
            texture=new SurfaceTexture(oes);
            texture.setOnFrameAvailableListener(t -> { synchronized(lock) { available=true; lock.notifyAll(); } },new Handler(events.getLooper()));
            surface=new Surface(texture);
        }
        void current(EGLSurface s) { ok(EGL14.eglMakeCurrent(display,s,s,context)); }
        static int makeTexture(int target) {
            int[] names=new int[1]; GLES20.glGenTextures(1,names,0); GLES20.glBindTexture(target,names[0]);
            GLES20.glTexParameteri(target,GLES20.GL_TEXTURE_MIN_FILTER,GLES20.GL_LINEAR);
            GLES20.glTexParameteri(target,GLES20.GL_TEXTURE_MAG_FILTER,GLES20.GL_LINEAR);
            GLES20.glTexParameteri(target,GLES20.GL_TEXTURE_WRAP_S,GLES20.GL_CLAMP_TO_EDGE);
            GLES20.glTexParameteri(target,GLES20.GL_TEXTURE_WRAP_T,GLES20.GL_CLAMP_TO_EDGE);
            return names[0];
        }
        static int shader(int type,String source) {
            int id=GLES20.glCreateShader(type); GLES20.glShaderSource(id,source); GLES20.glCompileShader(id);
            int[] status=new int[1]; GLES20.glGetShaderiv(id,GLES20.GL_COMPILE_STATUS,status,0); ok(status[0]!=0); return id;
        }
        static int program(boolean oes) {
            int vertex=shader(GLES20.GL_VERTEX_SHADER,"attribute vec2 p; uniform mat4 m; varying vec2 uv; void main(){gl_Position=vec4(p,0.,1.);uv=(m*vec4(p*.5+.5,0.,1.)).xy;}");
            String header=oes ? "#extension GL_OES_EGL_image_external : require\n" : "";
            int fragment=shader(GLES20.GL_FRAGMENT_SHADER,header+"precision highp float; varying vec2 uv; uniform "+(oes?"samplerExternalOES":"sampler2D")+" img; void main(){gl_FragColor=vec4(texture2D(img,uv).rgb,1.);}");
            int id=GLES20.glCreateProgram(); GLES20.glAttachShader(id,vertex); GLES20.glAttachShader(id,fragment); GLES20.glLinkProgram(id);
            int[] status=new int[1]; GLES20.glGetProgramiv(id,GLES20.GL_LINK_STATUS,status,0); ok(status[0]!=0);
            GLES20.glDeleteShader(vertex); GLES20.glDeleteShader(fragment); return id;
        }
        void draw(int program,int target,int id,float[] matrix) {
            if (target == GLES11Ext.GL_TEXTURE_EXTERNAL_OES && (fitWidth != width || fitHeight != height)) {
                GLES20.glClearColor(0,0,0,1); GLES20.glClear(GLES20.GL_COLOR_BUFFER_BIT);
                GLES20.glViewport((width-fitWidth)/2,(height-fitHeight)/2,fitWidth,fitHeight);
            } else GLES20.glViewport(0,0,width,height);
            GLES20.glUseProgram(program);
            GLES20.glActiveTexture(GLES20.GL_TEXTURE0); GLES20.glBindTexture(target,id);
            GLES20.glUniform1i(GLES20.glGetUniformLocation(program,"img"),0);
            GLES20.glUniformMatrix4fv(GLES20.glGetUniformLocation(program,"m"),1,false,matrix,0);
            int p=GLES20.glGetAttribLocation(program,"p");
            GLES20.glEnableVertexAttribArray(p); GLES20.glVertexAttribPointer(p,2,GLES20.GL_FLOAT,false,0,quad);
            GLES20.glDrawArrays(GLES20.GL_TRIANGLE_STRIP,0,4); GLES20.glDisableVertexAttribArray(p);
        }
        void read(VideoTranscoder job) {
            long start=System.nanoTime();
            synchronized(lock) {
                while (!available) {
                    job.deadline(start);
                    try { lock.wait(50); } catch (InterruptedException ex) { Thread.currentThread().interrupt(); throw new CancellationException(); }
                }
                available=false;
            }
            current(offscreen); texture.updateTexImage(); texture.getTransformMatrix(transform);
            draw(external,GLES11Ext.GL_TEXTURE_EXTERNAL_OES,oes,transform);
            pixels.clear();
            GLES20.glReadPixels(0,0,width,height,GLES20.GL_RGBA,GLES20.GL_UNSIGNED_BYTE,pixels);
            ok(GLES20.glGetError()==GLES20.GL_NO_ERROR);
        }
        void write(long timeUs) {
            current(window); pixels.clear(); GLES20.glBindTexture(GLES20.GL_TEXTURE_2D,rgb);
            GLES20.glTexSubImage2D(GLES20.GL_TEXTURE_2D,0,0,0,width,height,GLES20.GL_RGBA,GLES20.GL_UNSIGNED_BYTE,pixels);
            draw(regular,GLES20.GL_TEXTURE_2D,rgb,identity);
            ok(GLES20.glGetError()==GLES20.GL_NO_ERROR && EGLExt.eglPresentationTimeANDROID(display,window,timeUs*1000) && EGL14.eglSwapBuffers(display,window));
        }
        void close() {
            if(surface!=null) surface.release();
            if(texture!=null) texture.release();
            if(events!=null) events.quitSafely();
            if(display!=EGL14.EGL_NO_DISPLAY) {
                EGL14.eglMakeCurrent(display,EGL14.EGL_NO_SURFACE,EGL14.EGL_NO_SURFACE,EGL14.EGL_NO_CONTEXT);
                if(window!=EGL14.EGL_NO_SURFACE) EGL14.eglDestroySurface(display,window);
                if(offscreen!=EGL14.EGL_NO_SURFACE) EGL14.eglDestroySurface(display,offscreen);
                if(context!=EGL14.EGL_NO_CONTEXT) EGL14.eglDestroyContext(display,context);
                EGL14.eglReleaseThread(); EGL14.eglTerminate(display);
            }
        }
    }
}
