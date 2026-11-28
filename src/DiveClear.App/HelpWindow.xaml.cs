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
        Overview = Load("00-overview", "Overview", 260, "1920 × 720 px or larger (8:3), PNG",
            "A full SeaClear window mid-edit on a striking dive photo, with the ribbon and Adjustments pane visible. It is the banner at the top of this guide.");
        Steps =
        [
            new(1, "Open a dive folder",
                "Click Choose a folder, or drag a folder onto SeaClear. Every photo and video in it appears as a thumbnail in the ribbon along the bottom, and the first one opens.",
                [
                    "Photos and videos share one queue, so you review the whole dive in one pass.",
                    "Scroll the ribbon with the mouse wheel or two fingers on a trackpad. Left and Right open the previous or next item.",
                ],
                Load("01-open-folder", "Step 1", 292, StepSize,
                    "The editor just after opening a dive folder: a photo in the preview and the thumbnail ribbon filled along the bottom.")),
            new(2, "Check the automatic correction",
                "Each item opens with Auto RGB already applied: SeaClear measures the red, green, and blue channels and balances them. Often that is all a shot needs.",
                [
                    "Compare the original and the edit side by side with Split, or press F12 for fullscreen and switch between them.",
                    "The restoration outlook estimates how much color a shot can get back before you spend time on it.",
                ],
                Load("02-auto-correction", "Step 2", 292, StepSize,
                    "A typical blue-green photo in Split view: the original on the left, the Auto RGB result on the right. Pick a shot where the improvement is obvious.")),
            new(3, "Fine-tune only if it needs it",
                "Open the Adjustments pane on the right when the baseline needs help. Start with RGB gain. The dive-specific controls (depth, water, strobe, red filter) are there for harder shots.",
                [
                    "Click something that should be white or gray, like sand or a slate, to set the white balance in one step.",
                    "For video, add correction keyframes as the light changes, and use Trim left and Trim right ([ and ]) to cut the ends.",
                    "Copy and Paste a correction, or tick Use for next items, to reuse it across similar shots.",
                ],
                Load("03-fine-tune", "Step 3", 292, StepSize,
                    "The Adjustments pane with RGB gain expanded beside part of the preview, ideally mid-adjustment.")),
            new(4, "Decide and move on",
                "Finish each item with one decision. SeaClear files it away and opens the next one, so the ribbon holds only what still needs attention.",
                [
                    "Save edited (Enter) writes the corrected copy to Corrected and can archive the source in Original.",
                    "Keep original (Space) moves an already-good shot to Unchanged. Delete sends a bad one to the Recycle Bin.",
                    "Changed your mind? Undo (Ctrl+Shift+Z) reverses the last decision. Videos export in the background while you keep going.",
                ],
                Load("04-decide", "Step 4", 292, StepSize,
                    "The Decide box under the preview with Save edited, Keep original, and Delete, cropped closely so the buttons are easy to read.")),
            new(5, "Come back to the best shots",
                "Press S to star a keeper as you go. Later, View Starred gathers every starred photo and video from the folder and its subfolders in one window.",
                [
                    "Activity lists every file saved, moved, or recycled this session, with a thumbnail.",
                    "AI Prompt Identify builds a prompt for an AI chat to name the fish in a shot.",
                ],
                Load("05-starred", "Step 5", 292, StepSize,
                    "The View Starred window showing several starred photos and videos.")),
        ];
        Keys =
        [
            new(["←", "→"], "Previous or next item"),
            new(["Enter"], "Save edited"),
            new(["Space"], "Keep original"),
            new(["Del"], "Send the source to the Recycle Bin"),
            new(["Ctrl+Shift+Z"], "Undo the last decision"),
            new(["S"], "Star or unstar the item"),
            new(["F12"], "Fullscreen; Esc returns"),
            new(["[", "]"], "Trim a video's start or end"),
            new(["P"], "Play or pause a video"),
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
