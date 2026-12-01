using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DiveClear.App;
using DiveClear.Core;

namespace DiveClear.Tests;

internal static partial class Program
{
    private static async Task RunBlurryPhotosTests()
    {
        Test("PhotoBlurDetector distinguishes sharp underwater subjects and macro bokeh from defocused, motion-blurred, and backscatter shots", () =>
        {
            const int width = 400;
            const int height = 300;

            byte[] sharpReef = MakeSharpPattern(width, height);
            byte[] macroInBlueWater = MakeMacroInBlueWater(width, height);
            byte[] defocused = BoxBlur(sharpReef, width, height, radius: 5, passes: 3);
            byte[] motionBlurred = HorizontalMotionBlur(sharpReef, width, height, length: 17);
            byte[] blurryWithBackscatter = AddBackscatterSpecks(defocused, width, height);

            var sharpResult = PhotoBlurDetector.Analyze(sharpReef, width, height);
            var macroResult = PhotoBlurDetector.Analyze(macroInBlueWater, width, height);
            var defocusedResult = PhotoBlurDetector.Analyze(defocused, width, height);
            var motionResult = PhotoBlurDetector.Analyze(motionBlurred, width, height);
            var backscatterResult = PhotoBlurDetector.Analyze(blurryWithBackscatter, width, height);

            Console.WriteLine($"Blur scores: sharp={sharpResult.SharpnessScore:F1}, macro={macroResult.SharpnessScore:F1}, "
                + $"defocused={defocusedResult.SharpnessScore:F1}, motion={motionResult.SharpnessScore:F1}, backscatter={backscatterResult.SharpnessScore:F1}");

            Check(!sharpResult.IsBlurry, $"Sharp reef pattern was falsely flagged blurry ({sharpResult.SharpnessScore:F2}).");
            Check(!macroResult.IsBlurry, $"Sharp macro subject in smooth blue water was falsely flagged blurry ({macroResult.SharpnessScore:F2}).");
            Check(defocusedResult.IsBlurry, $"Defocused image was not flagged blurry ({defocusedResult.SharpnessScore:F2}).");
            Check(motionResult.IsBlurry, $"Motion-blurred image was not flagged blurry ({motionResult.SharpnessScore:F2}).");
            Check(backscatterResult.IsBlurry, $"Blurry image with backscatter specks was falsely treated as sharp ({backscatterResult.SharpnessScore:F2}).");

            byte[] transparent = new byte[width * height * 4];
            var transparentResult = PhotoBlurDetector.Analyze(transparent, width, height);
            Check(transparentResult.IsBlurry && transparentResult.SharpnessScore == 0,
                "Fully transparent image did not produce zero sharpness.");
        });

        await TestAsync("Blurry photos dialog shows only blurry photos, previews full screen on hover, keeps all on Close, and recycles only checked items", async () =>
        {
            string folder = Path.Combine(TemporaryDirectory, "blurry-folder-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);

            const int width = 400;
            const int height = 300;
            byte[] sharpPixels = MakeSharpPattern(width, height);
            byte[] blurryPixels1 = BoxBlur(sharpPixels, width, height, radius: 6, passes: 3);
            byte[] blurryPixels2 = BoxBlur(sharpPixels, width, height, radius: 4, passes: 3);

            string sharpPath = Path.Combine(folder, "01-sharp.png");
            string blurry1Path = Path.Combine(folder, "02-very-blurry.png");
            string blurry2Path = Path.Combine(folder, "03-soft.png");
            string videoPath = Path.Combine(folder, "04-clip.mp4");

            SaveBgraPng(sharpPath, sharpPixels, width, height);
            SaveBgraPng(blurry1Path, blurryPixels1, width, height);
            SaveBgraPng(blurry2Path, blurryPixels2, width, height);
            await RunVideoToolAsync("ffmpeg",
                ["-v", "error", "-f", "lavfi", "-i", "color=c=#186090:s=160x90:r=10:d=0.5", "-pix_fmt", "yuv420p", videoPath]);

            var recycledPaths = new List<string>();
            var editor = new EditorViewModel(path =>
            {
                recycledPaths.Add(Path.GetFullPath(path));
                File.Delete(path);
                return Task.CompletedTask;
            });
            var window = new MainWindow(editor);
            try
            {
                window.Show();
                await window.Editor.OpenFolderAsync(folder);
                await WaitForPreview(window.Editor);

                var dialog = await window.CheckForBlurryPhotosAsync();
                Check(dialog is not null && dialog.IsVisible && dialog.Owner == window,
                    "Blurry photos dialog did not open for a folder containing blurry photos.");
                Check(dialog!.Candidates.Count == 2
                    && dialog.Candidates.All(item => item.IsMarkedForDeletion)
                    && dialog.Candidates.Any(item => item.Path == Path.GetFullPath(blurry1Path))
                    && dialog.Candidates.Any(item => item.Path == Path.GetFullPath(blurry2Path))
                    && dialog.Candidates.All(item => !item.Path.EndsWith("01-sharp.png", StringComparison.OrdinalIgnoreCase))
                    && dialog.Candidates.All(item => !item.Path.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
                    && dialog.Candidates[0].SharpnessScore <= dialog.Candidates[1].SharpnessScore,
                    "Blurry photos dialog did not select only blurry photos, mark all by default, exclude videos, or sort blurriest-first.");
                Check(dialog.DeleteMarkedButton.Content.ToString() == "Delete marked (2)"
                    && dialog.DeleteMarkedButton.IsEnabled,
                    $"Unexpected Delete marked button label: '{dialog.DeleteMarkedButton.Content}'.");

                // Hovering over a thumbnail shows full-screen preview and hides cleanly on leave.
                dialog.ShowFullscreenHover(dialog.Candidates[0]);
                Check(dialog.IsFullscreenHoverVisible && dialog.HoveredPhotoPath == dialog.Candidates[0].Path,
                    "Hovering a blurry thumbnail did not show the full-screen preview.");
                dialog.HideFullscreenHover();
                Check(!dialog.IsFullscreenHoverVisible, "Leaving the thumbnail did not hide the full-screen preview.");

                // Close does nothing except close the dialog.
                dialog.CloseButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(!dialog.IsVisible && recycledPaths.Count == 0
                    && File.Exists(blurry1Path) && File.Exists(blurry2Path) && File.Exists(sharpPath),
                    "Close deleted files or did not close the blurry photos dialog.");

                // Reopen, uncheck one photo, and click Delete marked.
                dialog = await window.CheckForBlurryPhotosAsync();
                Check(dialog is not null, "Blurry photos dialog did not reopen when blurry photos remained.");
                var keepItem = dialog!.Candidates.Single(item => item.Path == Path.GetFullPath(blurry2Path));
                keepItem.IsMarkedForDeletion = false;
                Check(dialog.DeleteMarkedButton.Content.ToString() == "Delete marked (1)",
                    $"Unchecking a photo did not update Delete marked count: '{dialog.DeleteMarkedButton.Content}'.");

                dialog.DeleteMarkedButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await dialog.DeleteTask;

                Check(!dialog.IsVisible
                    && recycledPaths.SequenceEqual(new[] { Path.GetFullPath(blurry1Path) })
                    && !File.Exists(blurry1Path)
                    && File.Exists(blurry2Path)
                    && File.Exists(sharpPath)
                    && File.Exists(videoPath)
                    && window.Editor.MediaItems.All(item => !string.Equals(item.Path, blurry1Path, StringComparison.OrdinalIgnoreCase))
                    && window.Editor.ActivityLog.Entries.Any(entry => entry.Kind == FileActivityKind.Recycled
                        && string.Equals(entry.Path, blurry1Path, StringComparison.OrdinalIgnoreCase)),
                    "Delete marked did not recycle only the checked blurry photo, remove it from the ribbon, and log it in Activity.");

                // A folder containing only sharp photos does not pop any dialog.
                string sharpOnlyFolder = Path.Combine(TemporaryDirectory, "sharp-only-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(sharpOnlyFolder);
                File.Copy(sharpPath, Path.Combine(sharpOnlyFolder, "sharp.png"));
                await window.Editor.OpenFolderAsync(sharpOnlyFolder);
                await WaitForPreview(window.Editor);
                Check(await window.CheckForBlurryPhotosAsync() is null && window.BlurryWindow is null,
                    "A folder with only sharp photos still opened the blurry photos dialog.");
            }
            finally
            {
                window.Close();
            }
        });
    }

    private static byte[] MakeSharpPattern(int width, int height)
    {
        byte[] pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                bool checker = ((x / 8) + (y / 8)) % 2 == 0;
                bool stripe = (x % 11) < 5 && (y % 13) < 6;
                byte b = (byte)(checker ? 160 : 75);
                byte g = (byte)(stripe ? 195 : (checker ? 140 : 65));
                byte r = (byte)(checker && stripe ? 210 : 50);
                int offset = (y * width + x) * 4;
                pixels[offset] = b;
                pixels[offset + 1] = g;
                pixels[offset + 2] = r;
                pixels[offset + 3] = 255;
            }
        }
        return pixels;
    }

    private static byte[] MakeMacroInBlueWater(int width, int height)
    {
        byte[] pixels = new byte[width * height * 4];
        int cx = width / 2;
        int cy = height / 2;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int dx = x - cx;
                int dy = y - cy;
                int offset = (y * width + x) * 4;
                if (dx * dx + dy * dy <= 55 * 55)
                {
                    // Detailed crisp macro subject occupying ~10% of frame.
                    bool detail = ((x / 3) + (y / 3)) % 2 == 0;
                    pixels[offset] = (byte)(detail ? 40 : 120);
                    pixels[offset + 1] = (byte)(detail ? 170 : 70);
                    pixels[offset + 2] = (byte)(detail ? 235 : 95);
                }
                else
                {
                    // Smooth open blue-water background gradient.
                    byte blue = (byte)(150 + y * 40 / height);
                    byte green = (byte)(80 + y * 25 / height);
                    pixels[offset] = blue;
                    pixels[offset + 1] = green;
                    pixels[offset + 2] = 20;
                }
                pixels[offset + 3] = 255;
            }
        }
        return pixels;
    }

    private static byte[] BoxBlur(byte[] source, int width, int height, int radius, int passes)
    {
        byte[] current = (byte[])source.Clone();
        byte[] temp = new byte[source.Length];
        for (int pass = 0; pass < passes; pass++)
        {
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    int b = 0, g = 0, r = 0, count = 0;
                    for (int k = -radius; k <= radius; k++)
                    {
                        int sx = Math.Clamp(x + k, 0, width - 1);
                        int off = (y * width + sx) * 4;
                        b += current[off];
                        g += current[off + 1];
                        r += current[off + 2];
                        count++;
                    }
                    int dst = (y * width + x) * 4;
                    temp[dst] = (byte)(b / count);
                    temp[dst + 1] = (byte)(g / count);
                    temp[dst + 2] = (byte)(r / count);
                    temp[dst + 3] = 255;
                }
            }
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    int b = 0, g = 0, r = 0, count = 0;
                    for (int k = -radius; k <= radius; k++)
                    {
                        int sy = Math.Clamp(y + k, 0, height - 1);
                        int off = (sy * width + x) * 4;
                        b += temp[off];
                        g += temp[off + 1];
                        r += temp[off + 2];
                        count++;
                    }
                    int dst = (y * width + x) * 4;
                    current[dst] = (byte)(b / count);
                    current[dst + 1] = (byte)(g / count);
                    current[dst + 2] = (byte)(r / count);
                    current[dst + 3] = 255;
                }
            }
        }
        return current;
    }

    private static byte[] HorizontalMotionBlur(byte[] source, int width, int height, int length)
    {
        byte[] result = new byte[source.Length];
        int half = length / 2;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int b = 0, g = 0, r = 0, count = 0;
                for (int k = -half; k <= half; k++)
                {
                    int sx = Math.Clamp(x + k, 0, width - 1);
                    int off = (y * width + sx) * 4;
                    b += source[off];
                    g += source[off + 1];
                    r += source[off + 2];
                    count++;
                }
                int dst = (y * width + x) * 4;
                result[dst] = (byte)(b / count);
                result[dst + 1] = (byte)(g / count);
                result[dst + 2] = (byte)(r / count);
                result[dst + 3] = 255;
            }
        }
        return result;
    }

    private static byte[] AddBackscatterSpecks(byte[] source, int width, int height)
    {
        byte[] copy = (byte[])source.Clone();
        var rng = new Random(42);
        for (int i = 0; i < 60; i++)
        {
            int x = rng.Next(2, width - 2);
            int y = rng.Next(2, height - 2);
            int off = (y * width + x) * 4;
            copy[off] = 255;
            copy[off + 1] = 255;
            copy[off + 2] = 255;
            copy[off + 3] = 255;
        }
        return copy;
    }

    private static void SaveBgraPng(string path, byte[] pixels, int width, int height)
    {
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }
}
