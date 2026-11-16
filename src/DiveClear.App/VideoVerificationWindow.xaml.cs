using System.Windows;

namespace DiveClear.App;

public partial class VideoVerificationWindow : Window
{
    internal VideoVerificationMode SelectedMode => Options.SelectedMode;
    internal VideoExportFormat SelectedFormat => Options.SelectedFormat;
    internal VideoExportResolution SelectedResolution => Options.SelectedResolution;

    internal VideoVerificationWindow(VideoVerificationMode? mode = null, VideoExportFormat format = VideoExportFormat.H264,
        VideoExportResolution resolution = VideoExportResolution.Original, VideoInfo? video = null)
    {
        InitializeComponent();
        Options.Configure(mode, format, resolution, video);
    }

    private void Confirm_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
