using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace DiveClear.App;

public partial class CritiqueWindow : Window
{
    private readonly LlmConnectionStore store;
    private readonly LlmConnectionService service;
    private CritiquePrompt? media;
    private LlmConnectionSettings? connection;
    private CancellationTokenSource? pending;
    private bool closing;

    internal Task PreparationTask { get; private set; } = Task.CompletedTask;
    internal Task RequestTask { get; private set; } = Task.CompletedTask;

    internal CritiqueWindow(LlmPromptRequest request, LlmConnectionStore store, LlmConnectionService service)
    {
        this.store = store;
        this.service = service;
        InitializeComponent();
        var name = Path.GetFileName(request.Path);
        Title = $"SeaClear | Critique | {name}";
        Heading.Text = $"{(request.Video is null ? "Photo" : "Video")} critique  |  {name}";
        ImageHeading.Text = request.Video is null ? "Edited photo" : "Edited video frames";
        ShowIntroduction();
        Loaded += async (_, _) => await (PreparationTask = PrepareAsync(request));
        Closing += (_, e) =>
        {
            closing = true;
            // Finish any active FFmpeg read before the editor can move the source.
            e.Cancel = pending is not null && media is null;
            pending?.Cancel();
        };
    }

    private void ShowIntroduction() =>
        Advice.Document = MarineLifeResponse.CreateDocument("## A photographer's perspective\n\n"
            + "**Framing:** where the eye goes and what to crop.\n\n"
            + "**Capture:** angle, distance, timing and light.\n\n"
            + "**Next dive:** a specific shot or drill to try.");

    private void LoadConnection()
    {
        connection = null;
        try
        {
            var saved = store.Load();
            if (saved.ConfiguredProviders().Contains(saved.SelectedProvider))
                connection = saved;
            ProviderNote.Text = connection is null
                ? "Configure a default AI provider to get a critique, or copy the prompt and images into an image-capable chat."
                : $"Get critique sends the full prompt and edited {(media!.Frames.Length == 1 ? "image" : $"{media.Frames.Length} frames")} "
                    + $"to {saved.SelectedProvider} ({saved.Profile(saved.SelectedProvider).Model}) at {saved.Profile(saved.SelectedProvider).Uri}. API charges may apply.";
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException
            or CryptographicException or FormatException or ArgumentException)
        {
            ProviderNote.Text = "Could not load AI settings. Check Configure > AI Provider or use Copy prompt.";
        }
    }

    private void SetBusy(CancellationTokenSource? cancellation)
    {
        pending = cancellation;
        bool busy = pending is not null;
        FrameCount.IsEnabled = IntentText.IsEnabled = !busy;
        CopyButton.IsEnabled = ViewPrompt.IsEnabled = !busy && media is not null;
        SendButton.IsEnabled = !busy && media is not null && connection is not null;
        SendButton.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
        SendProgress.Visibility = CancelButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        SendProgress.IsIndeterminate = busy;
        SendProgress.Value = 0;
    }

    private async Task PrepareAsync(LlmPromptRequest request)
    {
        using var cancellation = new CancellationTokenSource();
        SetBusy(cancellation);
        Status.Text = "Preparing the preview locally. Nothing has been sent.";
        var progress = new Progress<int>(count =>
        {
            if (pending == cancellation && !cancellation.IsCancellationRequested && media is null)
                Status.Text = $"Preparing video locally: {count} of up to {CritiquePrompt.MaxFrames} frames.";
        });
        try
        {
            var prepared = await CritiquePrompt.GatherAsync(request, progress, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            if (request.Video is not null)
            {
                FrameOptions.Visibility = Visibility.Visible;
                FrameCount.ItemsSource = Enumerable.Range(1, prepared.Frames.Length);
                FrameCount.SelectedItem = prepared.Frames.Length;
                FrameCount.SelectionChanged += (_, _) => ShowFrames(prepared);
                FrameScroll.Visibility = Visibility.Visible;
                ShowFrames(prepared);
            }
            else
            {
                media = prepared;
                Preview.Source = media.Frames[0].Image;
                LoadConnection();
            }
            Status.Text = "Ready to review. Nothing has been sent.";
        }
        catch (Exception ex) when (cancellation.IsCancellationRequested && (ex is OperationCanceledException || IsMediaError(ex)))
        {
            Status.Text = "Preparation canceled. Reopen Critique to try again.";
        }
        catch (Exception ex) when (IsMediaError(ex))
        {
            Status.Text = $"Could not prepare the critique: {ex.Message}";
        }
        finally
        {
            SetBusy(null);
            if (closing)
                Close();
        }
    }

    private void ShowFrames(CritiquePrompt prepared)
    {
        int count = (int)FrameCount.SelectedItem;
        media = prepared.WithFrameCount(count);
        int selected = Array.FindIndex(media.Frames, frame => frame.IsSelected);
        string time = LlmPromptBuilder.Clock(media.Frames[selected].Seconds!.Value);
        SelectionNote.Text = count == 1
            ? $"Only your selected frame at {time} will be sent to the AI."
            : $"Your selected frame at {time} is included as image {selected + 1} of {count}. Images are sent to the AI in time order.";
        ImageHeading.Text = count == 1 ? "Selected video frame" : $"{count} edited frames  |  Source timestamps";
        VideoFrames.ItemsSource = media.Frames;
        FrameScroll.ScrollToTop();
        ShowIntroduction();
        LoadConnection();
        if (ViewPrompt.IsChecked == true)
            BuildPrompt();
        Status.Text = "Frame selection updated. Nothing has been sent.";
    }

    private static bool IsMediaError(Exception ex) => ex is IOException or InvalidDataException or UnauthorizedAccessException
        or InvalidOperationException or NotSupportedException or ArgumentException or FormatException or OverflowException
        or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException;

    private PromptDocument? BuildPrompt()
    {
        if (media is null)
            return null;
        try
        {
            var document = media.Build(IntentText.Text);
            PromptText.Text = document.ToMarkdown().ReplaceLineEndings(Environment.NewLine);
            PromptText.ScrollToHome();
            return document;
        }
        catch (Exception ex) when (IsMediaError(ex))
        {
            PromptText.Text = "";
            Status.Text = $"Could not build the critique: {ex.Message}";
            return null;
        }
    }

    private async void Send_Click(object sender, RoutedEventArgs e) => await (RequestTask = SendAsync());

    private async Task SendAsync()
    {
        if (pending is not null || media is null || BuildPrompt() is not { } document)
            return;
        var previous = connection;
        LoadConnection();
        if (connection is null || previous?.SelectedProvider != connection.SelectedProvider
            || previous.Profile(connection.SelectedProvider) != connection.Profile(connection.SelectedProvider))
        {
            SetBusy(null);
            Status.Text = "AI settings changed. Review the destination before sending.";
            return;
        }
        var provider = connection.SelectedProvider;
        using var cancellation = new CancellationTokenSource();
        SetBusy(cancellation);
        ViewPrompt.IsChecked = false;
        Status.Text = $"Preparing upload to {provider}...";
        var progress = new Progress<int>(percent =>
        {
            if (pending != cancellation || cancellation.IsCancellationRequested)
                return;
            SendProgress.Value = percent;
            SendProgress.IsIndeterminate = percent == 100;
            Status.Text = percent == 100 ? $"Upload complete. Waiting for {provider}..." : $"Uploading to {provider}: {percent}%";
        });
        try
        {
            var response = await service.CritiqueAsync(provider, connection.Profile(provider), document.ToMarkdown(),
                media, progress, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            Advice.Document = MarineLifeResponse.CreateDocument(response);
            Advice.ScrollToHome();
            Status.Text = $"Critique received from {provider}.";
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            Status.Text = "Critique canceled.";
        }
        catch (Exception ex) when (IsMediaError(ex) || ex is HttpRequestException or JsonException or TimeoutException)
        {
            Status.Text = ex is HttpRequestException ? "Could not reach the provider. Check the connection."
                : ex is JsonException ? "The provider returned an invalid response." : $"Critique failed: {ex.Message}";
        }
        finally { SetBusy(null); }
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (media is null || BuildPrompt() is not { } document)
            return;
        try
        {
            Status.Text = media.Copy(document) is { } error
                ? $"Could not copy the prompt: {error}" : "Prompt and images copied. No API call.";
        }
        catch (Exception ex) when (IsMediaError(ex)) { Status.Text = $"Could not copy the prompt: {ex.Message}"; }
    }

    private void Intent_Changed(object sender, TextChangedEventArgs e)
    {
        if (media is null)
            return;
        ShowIntroduction();
        Status.Text = "Intent changed. Get a new critique or copy the updated prompt.";
        if (ViewPrompt.IsChecked == true)
            BuildPrompt();
    }

    private void View_Changed(object sender, RoutedEventArgs e)
    {
        bool show = ViewPrompt.IsChecked == true;
        if (show)
            BuildPrompt();
        PromptText.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        Advice.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => pending?.Cancel();
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
            return;
        if (pending is not null)
            pending.Cancel();
        else if (!e.IsRepeat)
            Close();
        e.Handled = true;
    }
}
