using System.Windows;

namespace DiveClear.App;

public partial class VideoExportOptionsWindow : Window
{
    internal VideoExportFormat SelectedFormat => Options.SelectedFormat;
    internal VideoExportResolution SelectedResolution => Options.SelectedResolution;

    internal VideoExportOptionsWindow(VideoExportFormat format = VideoExportFormat.H264,
        VideoExportResolution resolution = VideoExportResolution.Original, VideoInfo? video = null, VideoFadeSettings? fade = null)
    {
        InitializeComponent();
        Options.Configure(format, resolution, video, fade);
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        if (Options.ValidateFades())
            DialogResult = true;
    }
}
