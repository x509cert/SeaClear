using System.Diagnostics;
using System.Text;

namespace DiveClear.App;

internal readonly record struct PlaybackTiming
{
    internal double SourceSeconds { get; init; }
    internal bool Startup { get; init; }
    internal bool LoopStart { get; init; }
    internal double FrameGap { get; init; }
    internal double DecodedFrameWait { get; init; }
    internal double UiDispatch { get; init; }
    internal double TimerOverrun { get; init; }
    internal double WorkerQueue { get; init; }
    internal double Processing { get; init; }
    internal double OriginalUpload { get; init; }
    internal double EditedUpload { get; init; }
    internal double Bindings { get; init; }
    internal double RenderQueue { get; init; }
    internal double GcPause { get; init; }

    internal (string Stage, double Milliseconds) LargestStage
    {
        get
        {
            var largest = ("decoded-frame wait", DecodedFrameWait);
            Consider("UI dispatch", UiDispatch);
            Consider("timer overrun", TimerOverrun);
            Consider("worker queue", WorkerQueue);
            Consider("color/histogram processing", Processing);
            Consider("original bitmap upload", OriginalUpload);
            Consider("edited bitmap upload", EditedUpload);
            Consider("UI updates/bindings", Bindings);
            Consider("render/input queue", RenderQueue);
            return largest;

            void Consider(string name, double milliseconds)
            {
                if (milliseconds > largest.Item2)
                    largest = (name, milliseconds);
            }
        }
    }

    internal PlaybackTiming Max(PlaybackTiming other) => this with
    {
        FrameGap = Math.Max(FrameGap, other.FrameGap),
        DecodedFrameWait = Math.Max(DecodedFrameWait, other.DecodedFrameWait),
        UiDispatch = Math.Max(UiDispatch, other.UiDispatch),
        TimerOverrun = Math.Max(TimerOverrun, other.TimerOverrun),
        WorkerQueue = Math.Max(WorkerQueue, other.WorkerQueue),
        Processing = Math.Max(Processing, other.Processing),
        OriginalUpload = Math.Max(OriginalUpload, other.OriginalUpload),
        EditedUpload = Math.Max(EditedUpload, other.EditedUpload),
        Bindings = Math.Max(Bindings, other.Bindings),
        RenderQueue = Math.Max(RenderQueue, other.RenderQueue),
        GcPause = Math.Max(GcPause, other.GcPause)
    };
}

// Owned and sampled by the editor's dispatcher; no per-frame logging or file paths.
internal sealed class PlaybackDiagnostics
{
    private readonly Queue<PlaybackTiming> slowFrames = new(10);
    private int run;
    private bool playing;
    private double frameMilliseconds;
    private long previousPresentation;
    private double previousPosition;
    internal long Frames { get; private set; }
    internal long SlowFrames { get; private set; }
    internal PlaybackTiming Maximum { get; private set; }
    internal IReadOnlyCollection<PlaybackTiming> RecentSlowFrames => slowFrames;

    internal void Reset()
    {
        run++;
        playing = false;
        Frames = SlowFrames = previousPresentation = 0;
        Maximum = default;
        slowFrames.Clear();
    }

    internal int Start(double intervalMilliseconds)
    {
        playing = true;
        frameMilliseconds = intervalMilliseconds;
        previousPresentation = 0;
        return ++run;
    }

    internal void Stop(int id)
    {
        if (id == run)
            playing = false;
    }

    internal void Add(int id, long presentedAt, PlaybackTiming timing)
    {
        if (id != run || !playing)
            return;
        timing = timing with
        {
            Startup = previousPresentation == 0,
            LoopStart = previousPresentation != 0 && timing.SourceSeconds < previousPosition,
            FrameGap = previousPresentation == 0 ? 0 : Milliseconds(previousPresentation, presentedAt)
        };
        previousPresentation = presentedAt;
        previousPosition = timing.SourceSeconds;
        Frames++;
        Maximum = Maximum.Max(timing);
        if (timing.LargestStage.Milliseconds < 150 && timing.FrameGap < Math.Max(150, frameMilliseconds * 3))
            return;
        SlowFrames++;
        if (slowFrames.Count == 10)
            slowFrames.Dequeue();
        slowFrames.Enqueue(timing);
    }

    internal string Describe()
    {
        var text = new StringBuilder();
        text.AppendLine("PLAYBACK STAGE TIMINGS (CURRENT MEDIA)");
        text.AppendLine($"State: {(playing ? "playing" : "stopped/paused")}; frames: {Frames}; slow observations: {SlowFrames}");
        text.AppendLine("Maxima, ms (different frames; intentional pacing excluded):");
        AppendTiming(text, Maximum);
        text.AppendLine("Last 10 slow observations (>=150 ms stage, or >=150 ms / 3 frame intervals gap):");
        foreach (var timing in slowFrames)
        {
            var largest = timing.LargestStage;
            text.AppendLine($"Source {timing.SourceSeconds:F3}s{(timing.Startup ? " [startup/resume]" : timing.LoopStart ? " [loop start]" : "")}:"
                + $" largest measured component: {largest.Stage} {largest.Milliseconds:F1} ms");
            AppendTiming(text, timing);
        }
        text.AppendLine("GC pause overlaps stages; it is not additional time. Render queue is not a GPU-present measurement.");
        return text.ToString();
    }

    private static void AppendTiming(StringBuilder text, PlaybackTiming timing)
    {
        text.AppendLine($"  gap {timing.FrameGap:F1}; decoded-frame wait {timing.DecodedFrameWait:F1}; UI dispatch {timing.UiDispatch:F1};"
            + $" timer overrun {timing.TimerOverrun:F1}; worker queue {timing.WorkerQueue:F1}");
        text.AppendLine($"  color/histogram {timing.Processing:F1}; original upload {timing.OriginalUpload:F1}; edited upload {timing.EditedUpload:F1};"
            + $" UI updates {timing.Bindings:F1}; render/input queue {timing.RenderQueue:F1}; GC pause {timing.GcPause:F1}");
    }

    internal static double Milliseconds(long start, long end) => Stopwatch.GetElapsedTime(start, end).TotalMilliseconds;

    // Timestamp completion without capturing WPF's dispatcher, so readiness and UI resumption are distinct.
    internal static async ValueTask<(T Value, long ReadyAt)> ObserveAsync<T>(ValueTask<T> operation)
    {
        T value = await operation.ConfigureAwait(false);
        return (value, Stopwatch.GetTimestamp());
    }

    internal static async ValueTask<long> DelayAsync(TimeSpan delay, CancellationToken token)
    {
        await Task.Delay(delay, token).ConfigureAwait(false);
        return Stopwatch.GetTimestamp();
    }
}
