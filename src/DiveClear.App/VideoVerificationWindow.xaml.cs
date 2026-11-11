using System.Windows;

namespace DiveClear.App;

public partial class VideoVerificationWindow : Window
{
    internal VideoVerificationMode SelectedMode => FullChoice.IsChecked == true ? VideoVerificationMode.Full : VideoVerificationMode.Quick;
    internal VideoExportFormat SelectedFormat => CompressVideo.IsChecked == true
        ? (VideoExportFormat)CompressionCodec.SelectedValue : VideoExportFormat.Lossless;
    internal VideoExportResolution SelectedResolution => (VideoExportResolution)ResolutionChoice.SelectedValue;

    internal VideoVerificationWindow(VideoVerificationMode mode, VideoExportFormat format = VideoExportFormat.H264,
        VideoExportResolution resolution = VideoExportResolution.Original)
    {
        InitializeComponent();
        FullChoice.IsChecked = mode == VideoVerificationMode.Full;
        QuickChoice.IsChecked = mode == VideoVerificationMode.Quick;
        CompressVideo.IsChecked = format != VideoExportFormat.Lossless;
        CompressionCodec.SelectedValue = format == VideoExportFormat.Hevc ? VideoExportFormat.Hevc : VideoExportFormat.H264;
        ResolutionChoice.SelectedValue = resolution;
    }

    private void Confirm_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
