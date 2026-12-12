using System.Windows;

namespace DiveClear.App;

public partial class SaveVideoStillWindow : Window
{
    internal SaveVideoStillWindow(VideoInfo video, int rotationDegrees)
    {
        InitializeComponent();
        var format = PhotoFrame.Format;
        int savedBits = format.BitsPerPixel / format.Masks.Count;
        string saved = $"PNG · {savedBits} bits per channel RGBA ({format.BitsPerPixel}-bit)";
        bool knownFormat = video.PixelFormat.Length > 0;
        int sourceBits = knownFormat ? VideoService.BitsPerChannel(video.PixelFormat) : 0;
        SourceDetails.Text = $"Source frame: {Size(video.Width, video.Height)} · "
            + (knownFormat ? $"{sourceBits}-bit ({video.PixelFormat})" : "color depth unknown");
        OriginalDetails.Text = $"{Size(video.Width, video.Height)} {saved}";
        CorrectedDetails.Text = rotationDegrees % 180 == 0 ? OriginalDetails.Text : $"{Size(video.Height, video.Width)} {saved}";
        if (sourceBits > savedBits)
        {
            DepthNote.Text = $"SeaClear reads video frames at {savedBits} bits per channel, so this {sourceBits}-bit source is saved at {savedBits} bits.";
            DepthNote.Visibility = Visibility.Visible;
        }
    }

    private static string Size(int width, int height) => $"{width:N0} x {height:N0}";

    private void Save_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
