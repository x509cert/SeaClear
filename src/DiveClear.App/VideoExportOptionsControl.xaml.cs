using System.Windows;
using System.Windows.Controls;

namespace DiveClear.App;

public partial class VideoExportOptionsControl : UserControl
{
    private bool configuring;
    internal VideoVerificationMode SelectedMode => CompressVideo.IsChecked == true && MetadataChoice.IsChecked == true
        ? VideoVerificationMode.MetadataOnly
        : FullChoice.IsChecked == true ? VideoVerificationMode.Full : VideoVerificationMode.Quick;
    internal VideoExportFormat SelectedFormat => CompressVideo.IsChecked == true
        ? (VideoExportFormat)CompressionCodec.SelectedValue : VideoExportFormat.Lossless;
    internal VideoExportResolution SelectedResolution
        => ResolutionChoice.SelectedItem is ComboBoxItem { IsEnabled: true, Tag: VideoExportResolution resolution }
            ? resolution : VideoExportResolution.Original;

    public VideoExportOptionsControl()
    {
        InitializeComponent();
        CompressVideo.Checked += CompressionChanged;
        CompressVideo.Unchecked += CompressionChanged;
        MetadataChoice.Checked += VerificationChanged;
        QuickChoice.Checked += VerificationChanged;
        FullChoice.Checked += VerificationChanged;
        Configure();
    }

    internal void Configure(VideoVerificationMode? mode = null, VideoExportFormat format = VideoExportFormat.H264,
        VideoExportResolution resolution = VideoExportResolution.Original, VideoInfo? video = null)
    {
        configuring = true;
        mode ??= VideoExportOptions.DefaultVerification(format);
        CompressVideo.IsChecked = format != VideoExportFormat.Lossless;
        FullChoice.IsChecked = mode == VideoVerificationMode.Full;
        MetadataChoice.IsChecked = mode == VideoVerificationMode.MetadataOnly && format != VideoExportFormat.Lossless;
        QuickChoice.IsChecked = mode == VideoVerificationMode.Quick
            || mode == VideoVerificationMode.MetadataOnly && format == VideoExportFormat.Lossless;
        CompressionCodec.SelectedValue = format == VideoExportFormat.Hevc ? VideoExportFormat.Hevc : VideoExportFormat.H264;
        foreach (ComboBoxItem item in ResolutionChoice.Items)
        {
            bool available = video is null || VideoService.IsExportResolutionAvailable(video, (VideoExportResolution)item.Tag);
            item.IsEnabled = available;
            item.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
        }
        ResolutionChoice.SelectedValue = video is null || VideoService.IsExportResolutionAvailable(video, resolution)
            ? resolution : VideoExportResolution.Original;
        configuring = false;
        UpdateDescriptions();
    }

    private void CompressionChanged(object sender, RoutedEventArgs e)
    {
        if (configuring)
            return;
        if (CompressVideo.IsChecked == true)
            MetadataChoice.IsChecked = true;
        else
            QuickChoice.IsChecked = true;
        UpdateDescriptions();
    }

    private void VerificationChanged(object sender, RoutedEventArgs e)
    {
        if (!configuring)
            UpdateDescriptions();
    }

    private void UpdateDescriptions()
    {
        FormatDescription.Text = SelectedFormat == VideoExportFormat.Lossless
            ? "Lossless RGB + PCM archival: very large files. Resizing still changes source pixels."
            : "High-quality compressed video + AAC audio. Some compression loss.";
        VerificationDescription.Text = SelectedMode switch
        {
            VideoVerificationMode.MetadataOnly => "Checks stream metadata without decoding video or audio. Serious export failures are rare but can be missed. The unchanged original remains available, including in the original subfolder after archival.",
            VideoVerificationMode.Quick => "Checks selected frames and audio segments; unsampled problems can be missed. Lossless archival also compares sampled CRC-64 checksums.",
            _ => "Decodes the entire output for errors. Lossless archival also compares every decoded pixel and audio sample using CRC-64. Compressed pixels/audio are not exact matches. These checks are not authentication."
        };
    }
}
