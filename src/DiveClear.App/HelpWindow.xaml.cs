using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;

namespace DiveClear.App;

/// <summary>A getting-started guide: the high-level review flow, with screenshot slots filled from the Help folder.</summary>
public partial class HelpWindow : Window
{
    internal const string HelpFolderName = "Help";
    private readonly Action? openFolder;

    public HelpWindow(Action? openFolder = null, string? helpDirectory = null)
    {
        this.openFolder = openFolder;
        HelpDirectory = helpDirectory ?? Path.Combine(AppContext.BaseDirectory, HelpFolderName);
        string workflowPath = Path.Combine(HelpDirectory, "workflow.png");
        WorkflowDiagram = File.Exists(workflowPath) ? ReadImage(workflowPath) : null;
        Overview = Load("00-overview-annotated", "Overview", 260, "Annotated overview, PNG; keep the original resolution",
            "The arrows identify the comparison previews, RGB balance controls, video timeline, review actions, and thumbnail queue: the core tools for a quick pass through your dive.");
        Steps =
        [
            new(1, "Check the automatic correction",
                "Each item opens with Auto RGB already applied: SeaClear measures the red, green, and blue channels and balances them. Often that is all a shot needs.",
                [
                    "Click the View button to switch between Side by side, Split slider, Original, and Color corrected. F12 opens fullscreen.",
                    "Pin reference keeps this corrected photo or video frame on the left in both split views while you open other files. Unpin brings back the original. No settings are copied.",
                    "Channel controls comes first, with Pick neutral, Auto RGB, and the RGB gains. Advanced, collapsed when SeaClear starts, holds Quick adjustments (Exposure, Warmth, Tint, Saturation, Contrast, and Haze, one per row) and Underwater recovery, the dive-aware tools. Collapse scopes or use Panels to make more room; section choices other than Advanced are remembered.",
                    "Not enough? The Scene buttons at the top of Adjustments set the underwater controls for a kind of dive, such as Reef or Green water, then rerun Auto RGB. The highlighted button is SeaClear's suggestion for this shot; thumbnails show it too. Lower Correction amount if a result looks overdone.",
                    "Undo edit (Ctrl+Z) reverses one edit, including a complete slider drag; Redo (Ctrl+Y) reapplies it. Restore starting correction returns to the opening correction without changing rotation or trims. Reset all edits asks before clearing everything.",
                    "The restoration outlook estimates how much color a shot can get back before you spend time on it.",
                ],
                Load("01-auto-correction", "Step 1", 292, StepSize,
                    "A typical blue-green photo in Side by side view: the original on the left, the Auto RGB result on the right. Pick a shot where the improvement is obvious.")),
            new(2, "Balance the RGB channels gently",
                "Water absorbs red light quickly, so most dive photos and videos have less red than green or blue. The RGB parade shows each channel's coverage across the picture, from dark (0) to bright (100); denser color means more pixels at that level. The white/pale outlines mark the pre-edit original channel ranges, so you can see what your correction changed.",
                [
                    "The toggle above the scope switches between RGB parade and Histogram. RGB parade is the most useful view for balancing dive imagery because it shows the channels separately across the picture.",
                    "Auto RGB measures highlights and shadows in the photo or current video frame, then fits channel gains and luminosity offsets automatically. Click it again for a fresh starting point after other adjustments.",
                    "Pick neutral: click the button, then a spot in either preview that should be white or gray, such as sand or a slate. SeaClear samples that area and adjusts the RGB gains to make it neutral at its current brightness. Esc cancels.",
                    "With Link RGB off, gently raise R or lower G/B to reduce a green-blue cast. Link RGB locks the sliders together: moving one shifts all three by the same amount, keeping their offsets, so you can easily brighten or darken the image. Check the picture; the graphs need not match.",
                    "A CLIP band above a parade channel means it is reaching 255. A HIGH band means Protect highlights is compressing overexposed values, so the trace can stay below 100%. Ease back that channel's gain or Exposure; protection cannot recover detail already lost in the source.",
                    "Copy saves your correction; open a similar shot and Paste applies it. Paste clears that item's correction keyframes but leaves trims and rotation alone. Use for next items automatically carries the previous item's correction forward instead of running a fresh Auto RGB fit. Turn it off when conditions change.",
                    "Stop when the photo or video looks natural. Too much red can turn it pink or amplify noise; gain cannot recover red detail that was never recorded.",
                ],
                Load("02-rgb-balance", "Step 2", 292, "Portrait crop, PNG; keep the original resolution",
                    "The corrected RGB parade above the channel gains. Compared with the pale original outline, this edit lifts red and reduces green and blue for a more balanced result.")),
            new(3, "Fine-tune only if it needs it",
                "You will rarely need these extra settings. Auto RGB and small RGB gain adjustments are usually enough. Leave depth, water, strobe, and Apply Red Filter alone unless a difficult shot still needs help.",
                [
                    "Try one small change at a time and compare with the original. If it does not help, put it back; more correction is not always better.",
                    "Advanced > Edit subject oval lets you brighten or warm just the subject. Drag inside to move it or Shift+drag to redraw it. Feather softens the edge. Esc hides the guides. The oval stays fixed throughout a video.",
                    "If Apply Red Filter turns open water purple or gray, turn on Keep water blue: subjects keep their extra red while the background stays blue.",
                ],
                Load("03-fine-tune", "Step 3", 292, StepSize,
                    "The Adjustments pane with RGB gain expanded beside part of the preview, ideally mid-adjustment.")),
            new(4, "Decide and move on",
                "For photos, choose a review action below the preview. For videos, first check the useful range and whether the color stays consistent; then save, keep, or delete.",
                [
                    "The top line shows source resolution, frame rate, duration, capture date, format, and file size. The right-hand time is the current position / full source duration. Drag the turquoise timeline to seek; Start returns to the retained beginning, -5s/-10s and +5s/+10s jump through the clip, and Play pauses or resumes.",
                    "Set start ([): pause on the first frame you want to keep, then discard the lead-in. Set end (]): pause on the last frame you want to keep, then discard the tail. Both boundary frames stay; the summary shows start, end, and the duration you are keeping.",
                    "Preview cut plays the first and last two seconds with the current picture fades, or the whole cut once if it is shorter than four seconds.",
                    "Cuts affect only the edited preview and saved video, including its audio; the source stays untouched. Discarded sections are marked on the full-length timeline. Restore full video restores both ends without changing color corrections.",
                    "Use correction keyframes only when color changes during the video, for example as depth or lighting changes or the camera suddenly shifts white balance. A steady-looking clip usually needs just one correction, not keyframes.",
                    "For an easier way to keep a color you like, pause on that frame and open Match color beside the main review commands. Choose Use this frame as reference, then Match clip. SeaClear creates editable color keyframes for the retained range. Strength updates the match without reanalyzing; 0% restores your pre-match edits. Best for similar scenes with a changing cast; gain limits or changing subjects can need manual refinement.",
                    "Manual keyframe controls are hidden by default. Select Configure > General > Show keyframe options, then Save general preferences. Hiding the controls does not hide timeline diamonds or disable keyframes created by Match color or other tools.",
                    "Pause before the change, make that frame look right with the RGB controls or Auto RGB, and click Set keyframe. Seek to a later frame, adjust for its conditions, and click Set keyframe again. Each keyframe stores the correction at that source time; preview, playback, and export use the same changes.",
                    "Numeric adjustments blend smoothly between keyframes. For a sudden change, place one on the last frame before it and another on the first frame after it; widely spaced keyframes would spread the change out. Water type and Protect highlights switch at the next keyframe rather than blending.",
                    "Purple timeline diamonds mark saved keyframes. Use the dropdown beside Set keyframe to jump to one; adjust and Set keyframe again to replace it, or Remove keyframe to delete it at the displayed frame. These buttons require paused playback. Keyframes are session edits, so save the finished video before closing.",
                    "Save edited (Enter) writes a .corrected copy beside the source. Video names include the resolution, for example reef.1080p.corrected.mp4. Mark as processed and move on renames the source .original only after saving. Videos export in the background.",
                    "Save & next (Ctrl+Enter) uses the default name and moves on without a dialog. Use Show processed in the bottom ribbon to include reviewed files.",
                    "Keep original (Space) renames the file .approved without applying trims or corrections. Recycle (Del) sends the source to the Recycle Bin. Undo file action (Ctrl+Shift+Z) reverses the last review decision and reopens the item; edit Undo is separate.",
                    "Background blur scanning reports a Review count without interrupting editing. Open it when ready, then deliberately select any photos to recycle; none are preselected.",
                ],
                Load("04-decide", "Step 4", 180, "Wide toolbar crop, PNG; keep the original resolution",
                    "Video information and timeline, Set start/end and the retained duration, playback and correction keyframes, followed by the review actions.")),
            new(5, "Come back to the best shots",
                "Press S to star a keeper as you go. Later, View Starred gathers every starred photo and video from the folder and its subfolders in one window.",
                [
                    "Activity lists every file saved, moved, or recycled this session, with a thumbnail.",
                    "The AI box contains Identify Marine Life. Its Restore section groups Restoration Advice and AI photo balance. Identify Marine Life and Restoration Advice can use the configured LLM or copy a prompt to the clipboard. AI photo balance compares a generated photo with the original and current edit. None changes your editing settings.",
                ],
                Load("05-starred", "Step 5", 292, StepSize,
                    "The View Starred window showing several starred photos and videos.")),
        ];
        Keys =
        [
            new(["←", "→"], "Previous or next item"),
            new(["Enter"], "Save edited"),
            new(["Ctrl+Enter"], "Quick save edited and move on"),
            new(["Space"], "Keep original"),
            new(["Shift+Space"], "Keep original video and queue for YouTube"),
            new(["Del"], "Send the source to the Recycle Bin"),
            new(["Ctrl+Shift+Z"], "Undo the last decision"),
            new(["Ctrl+Z"], "Undo one edit"),
            new(["Ctrl+Y"], "Redo one edit"),
            new(["S"], "Star or unstar the item"),
            new(["F12"], "Fullscreen; Esc returns"),
            new(["Ctrl+Shift+F9"], "Open recording setup. Press again to start with the selected settings. During recording, press the same shortcut to stop and save."),
            new(["[", "]"], "Trim a video's start or end"),
            new(["P"], "Play or pause a video"),
            new(["J", "K", "L"], "Reverse, pause, forward. Repeat J or L for 2x and 4x."),
            new([",", "."], "Step back or forward one frame"),
            new(["F1"], "Open this guide"),
        ];
        InitializeComponent();
        DataContext = this;
        OpenFolderButton.Visibility = openFolder is null ? Visibility.Collapsed : Visibility.Visible;
        int missing = Screenshots.Count(shot => !shot.HasImage);
        ScreenshotStatus.Text = missing == 0 ? ""
            : $"{missing} of {Screenshots.Count()} screenshots still to add: save them in {HelpFolderName}\\ beside SeaClear.exe "
                + $"(src\\DiveClear.App\\{HelpFolderName} in the source) and reopen this guide.";
    }

    private const string StepSize = "1600 × 900 px or larger (16:9), PNG";

    internal string HelpDirectory { get; }
    public BitmapSource? WorkflowDiagram { get; }
    public bool HasWorkflowDiagram => WorkflowDiagram is not null;
    public HelpScreenshot Overview { get; }
    public IReadOnlyList<HelpStep> Steps { get; }
    public IReadOnlyList<HelpKey> Keys { get; }
    internal IEnumerable<HelpScreenshot> Screenshots => Steps.Select(step => step.Screenshot).Prepend(Overview);

    private HelpScreenshot Load(string name, string label, double placeholderHeight, string sizeHint, string capture)
    {
        string? path = new[] { ".png", ".jpg", ".jpeg" }
            .Select(extension => Path.Combine(HelpDirectory, name + extension))
            .FirstOrDefault(File.Exists);
        return new HelpScreenshot(label, $"{HelpFolderName}\\{name}.png", capture, sizeHint, placeholderHeight,
            path is null ? null : ReadImage(path));
    }

    // Full-resolution decode, so WPF's high-quality scaler downsamples from every source pixel.
    private static BitmapSource? ReadImage(string path)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.UriSource = new Uri(path, UriKind.Absolute);
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException or FileFormatException)
        {
            return null;
        }
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        Close();
        openFolder?.Invoke();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Escape or Key.F1)
        {
            Close();
            e.Handled = true;
        }
    }
}

public sealed record HelpStep(int Number, string Title, string Body, IReadOnlyList<string> Points, HelpScreenshot Screenshot);

public sealed record HelpKey(IReadOnlyList<string> Keys, string Action);

public sealed record HelpScreenshot(string Label, string RelativePath, string Capture, string SizeHint, double PlaceholderHeight,
    BitmapSource? Image)
{
    public bool HasImage => Image is not null;
    public bool IsPlaceholder => Image is null;
    public string Caption => $"{Label} screenshot";
    public string PlaceholderName => $"{Label} screenshot placeholder: {RelativePath}";
}
