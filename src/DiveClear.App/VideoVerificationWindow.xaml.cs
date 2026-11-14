using System.Windows;

namespace DiveClear.App;

public partial class VideoVerificationWindow : Window
{
    internal VideoVerificationMode SelectedMode => CompressVideo.IsChecked == true && MetadataChoice.IsChecked == true
        ? VideoVerificationMode.MetadataOnly
        : FullChoice.IsChecked == true ? VideoVerificationMode.Full : VideoVerificationMode.Quick;
    internal VideoExportFormat SelectedFormat => CompressVideo.IsChecked == true
        ? (VideoExportFormat)CompressionCodec.SelectedValue : VideoExportFormat.Lossless;
    internal VideoExportResolution SelectedResolution => (VideoExportResolution)ResolutionChoice.SelectedValue;

    internal VideoVerificationWindow(VideoVerificationMode? mode = null, VideoExportFormat format = VideoExportFormat.H264,
        VideoExportResolution resolution = VideoExportResolution.Original)
    {
        InitializeComponent();
        mode ??= VideoExportOptions.DefaultVerification(format);
        CompressVideo.IsChecked = format != VideoExportFormat.Lossless;
        FullChoice.IsChecked = mode == VideoVerificationMode.Full;
        MetadataChoice.IsChecked = mode == VideoVerificationMode.MetadataOnly && format != VideoExportFormat.Lossless;
        QuickChoice.IsChecked = mode == VideoVerificationMode.Quick
            || mode == VideoVerificationMode.MetadataOnly && format == VideoExportFormat.Lossless;
        CompressVideo.Unchecked += (_, _) => QuickChoice.IsChecked = true;
        CompressVideo.Checked += (_, _) => MetadataChoice.IsChecked = true;
        CompressionCodec.SelectedValue = format == VideoExportFormat.Hevc ? VideoExportFormat.Hevc : VideoExportFormat.H264;
        ResolutionChoice.SelectedValue = resolution;
    }

    private void Confirm_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
