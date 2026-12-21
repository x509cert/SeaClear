using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DiveClear.App;
using DiveClear.Core;
using ComTypes = System.Runtime.InteropServices.ComTypes;

namespace DiveClear.Tests;

internal static partial class Program
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GlobalLock(nint handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(nint handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nuint GlobalSize(nint handle);

    [DllImport("ole32.dll")]
    private static extern void ReleaseStgMedium(ref ComTypes.STGMEDIUM medium);

    private static async Task RunLlmPromptTests()
    {
        await TestAsync("Critique previews an edited photo locally, shows upload progress and ignores canceled replies", async () =>
        {
            var store = new LlmConnectionStore(Path.Combine(TemporaryDirectory, "critique", "config.json"));
            store.Save(new LlmConnectionSettings { OpenAI = new("https://example.test/responses", "photo-test", "test-key") });
            int calls = 0;
            string? sent = null;
            var reply = new TaskCompletionSource<HttpResponseMessage>();
            using var client = new HttpClient(new LlmTestHandler(async (request, token) =>
            {
                calls++;
                using var body = JsonDocument.Parse(await request.Content!.ReadAsByteArrayAsync(token));
                var parts = body.RootElement.GetProperty("input")[0].GetProperty("content");
                sent = parts[0].GetProperty("text").GetString();
                var photo = Decode(Convert.FromBase64String(parts[1].GetProperty("image_url").GetString()!.Split(',')[1]));
                Check(parts.GetArrayLength() == 2 && photo.PixelWidth == 48 && photo.PixelHeight == 64,
                    "The photo request did not include one rotated image.");
                return await reply.Task;
            }));
            var owner = new MainWindow { ConnectionStore = store, IdentificationService = new LlmConnectionService(client) };
            var sink = LlmPromptClipboard.Sink;
            var copies = new List<IDataObject>();
            LlmPromptClipboard.Sink = copies.Add;
            try
            {
                await ShowLinkedRgbWindowAsync(owner);
                Check(!owner.CritiqueButton.IsEnabled, "Critique was enabled without an image.");
                var editor = owner.Editor;
                await editor.LoadAsync(CreateFixture("critique.png", 64, 48));
                editor.RotateRight();
                editor.Exposure = 0.5;
                await WaitForPreview(editor);
                var before = EditorSettings(editor);
                var inspect = owner.Dispatcher.InvokeAsync(async () =>
                {
                    var dialog = owner.OwnedWindows.OfType<CritiqueWindow>().Single();
                    try
                    {
                        await dialog.PreparationTask;
                        Check(!dialog.FrameOptions.IsVisible && dialog.Preview.Source is BitmapSource { PixelWidth: 48, PixelHeight: 64 }
                            && dialog.SendButton.IsEnabled && calls == 0 && copies.Count == 0, dialog.Status.Text);
                        dialog.IntentText.Text = "Keep the silhouette.";
                        dialog.ViewPrompt.IsChecked = true;
                        string prompt = dialog.PromptText.Text;
                        CheckContains(prompt, "photo critique", "Keep the silhouette.", "Critique the attached edited photo", "**Reframe:**", "**Next dive:**");
                        Check(!prompt.Contains("Video direction") && !prompt.Contains(TemporaryDirectory), "Photo prompt leaked a path or video instructions.");
                        dialog.CopyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Check(calls == 0 && copies.Single().GetDataPresent("PNG"), "Copy sent a request or missed the preview.");
                        dialog.SendButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        await WaitUntil(() => dialog.SendProgress.Value == 100, "The upload did not report its byte progress.");
                        Check(dialog.SendProgress.IsVisible && dialog.SendProgress.IsIndeterminate && dialog.CancelButton.IsEnabled
                            && sent?.ReplaceLineEndings(Environment.NewLine) == prompt, "The dialog did not wait for the displayed request.");
                        dialog.CancelButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        reply.SetResult(LlmReply("""{"output":[{"content":[{"type":"output_text","text":"Late answer"}]}]}"""));
                        await dialog.RequestTask;
                        string Advice() => new TextRange(dialog.Advice.Document.ContentStart, dialog.Advice.Document.ContentEnd).Text;
                        Check(!Advice().Contains("Late answer") && dialog.SendButton.IsEnabled && !dialog.SendProgress.IsVisible,
                            "Cancellation published a stale response or left progress running.");
                        reply = new TaskCompletionSource<HttpResponseMessage>();
                        dialog.SendButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        reply.SetResult(LlmReply("""{"output":[{"content":[{"type":"output_text","text":"**Reframe:** Keep more lead room."}]}]}"""));
                        await dialog.RequestTask;
                        Check(Advice().Contains("Keep more lead room.") && calls == 2 && !dialog.SendProgress.IsVisible, dialog.Status.Text);
                    }
                    finally { dialog.Close(); }
                }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                owner.CritiqueButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await inspect.Task.Unwrap();
                Check(EditorSettings(editor) == before && editor.RotationDegrees == 90, "Critique changed the photo.");
            }
            finally { LlmPromptClipboard.Sink = sink; owner.Close(); }
        });

        const string presetSettings = """
            {"scene_preset":"Close-up / night","color_recovery":30,"depth_m":8,"apply_red_filter":15,
             "keep_water_blue":true,"warmth":4,"tint":-7,"saturation":-35,"lift_shadows":23,"exposure_ev":0.3,"contrast":10,
             "haze_reduction":8,"rgb_gain":{"r":125,"g":85,"b":140},"rgb_luminosity":{"r":0.25,"g":0,"b":-1},
             "protect_highlights":false,"correction_amount":75}
            """;
        await TestAsync("Restoration reviews the JSON before applying a single undoable photo edit", async () =>
        {
            var store = new LlmConnectionStore(Path.Combine(TemporaryDirectory, "apply restoration", "config.json"));
            store.Save(new LlmConnectionSettings
            {
                SelectedProvider = LlmProvider.Claude,
                Claude = new("https://claude.example.test/messages", "claude-test", "demo-claude-key")
            });
            string reply = $$"""
                ## Advice
                Try these changes. The values in {braces} below are absolute.
                ```json
                {"keyframes":[{"timestamp_s":0,"scene":{"water_type":"green"},"seaclear_settings":{{presetSettings}}}],
                 "seaclear_steps":["Choose Close-up / night.","Reduce saturation."]}
                ```
                """;
            using var client = new HttpClient(new LlmTestHandler((_, _) => Task.FromResult(
                LlmReply(JsonSerializer.Serialize(new { content = new[] { new { type = "text", text = reply } } })))));
            var window = new MainWindow { ConnectionStore = store, IdentificationService = new LlmConnectionService(client) };
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                var editor = window.Editor;
                await editor.LoadAsync(CreateFixture("apply-restoration.png", 32, 24));
                editor.RotateRight();
                editor.LinkRgbGains = editor.LinkRgbLuminosity = true;
                await WaitForPreview(editor);
                var before = EditorSettings(editor);
                ((Button)window.FindName("LlmPromptButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var dialog = window.PromptWindow!;
                Check(!dialog.ApplyButton.IsEnabled, "Apply was enabled without a response.");
                dialog.RequestButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await dialog.RequestTask;
                Check(dialog.ApplyButton.IsEnabled && EditorSettings(editor) == before, dialog.CopyStatus.Text);
                foreach (bool confirm in new[] { false, true })
                {
                    var inspect = dialog.Dispatcher.InvokeAsync(() =>
                    {
                        var review = dialog.OwnedWindows.OfType<RestorationReviewWindow>().Single();
                        try
                        {
                            review.UpdateLayout();
                            var labels = FindVisuals<TextBlock>(review).Select(block => block.Text).ToArray();
                            Check(review.StepsList.Items.Count == 2 && labels.Contains("Reduce saturation.")
                                && labels.Contains("Lift shadows") && labels.Contains("23%")
                                && labels.Any(label => label.Contains("125%")) && EditorSettings(editor) == before,
                                "Review did not show the steps and gains before editing.");
                            if (confirm)
                                review.OkButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        }
                        finally { if (review.IsVisible) review.Close(); }
                    }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    dialog.ApplyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await inspect.Task;
                    if (!confirm)
                        Check(dialog.IsVisible && dialog.ApplyButton.IsEnabled && EditorSettings(editor) == before,
                            "Cancel changed the photo or discarded the response.");
                }
                await WaitForPreview(editor);
                var applied = EditorSettings(editor);
                Check(!dialog.IsVisible && editor.RotationDegrees == 90 && applied is
                {
                    Water: WaterType.Green, ArtificialLight: 0.8, DistanceMeters: 0.5, DepthMeters: 8, Strength: 0.3,
                    RedReconstruction: 0.15, KeepWaterBlue: true, Warmth: 0.04, Tint: -0.07, Saturation: -0.35,
                    LiftShadows: 0.23, Exposure: 0.3, Contrast: 0.1, Dehaze: 0.08, RedGain: 1.25, GreenGain: 0.85, BlueGain: 1.4,
                    RedLuminosity: 0.0025, GreenLuminosity: 0, BlueLuminosity: -0.01, ProtectHighlights: false, Amount: 0.75
                },
                    $"Confirmed settings did not match the review: {applied}");
                editor.UndoEdit();
                Check(EditorSettings(editor) == before && editor.RotationDegrees == 90, "Undo did not restore just the correction.");
            }
            finally { window.Close(); }
        });

        foreach (var defaultProvider in new[] { LlmProvider.Claude, LlmProvider.xAI, LlmProvider.Gemini })
            await TestAsync($"Restoration uses the saved {defaultProvider} default, sends complete text and both images, and supports clipboard and cancellation", async () =>
        {
            var store = new LlmConnectionStore(Path.Combine(TemporaryDirectory, $"restoration choices {defaultProvider}", "config.json"));
            var settings = new LlmConnectionSettings
            {
                SelectedProvider = defaultProvider,
                OpenAI = new("https://openai.example.test/responses", "openai-test", "demo-openai-key", true),
                Claude = new("https://claude.example.test/messages", "claude-test", "demo-claude-key"),
                XAI = new("https://xai.example.test/responses", "grok-4-fast", "demo-xai-key"),
                Gemini = new("https://gemini.example.test/interactions", "gemini-4-argon", "demo-gemini-key")
            };
            store.Save(settings);
            var calls = new List<LlmProvider>();
            var completion = new TaskCompletionSource<HttpResponseMessage>();
            LlmPrompt? sentPrompt = null;
            using var client = new HttpClient(new LlmTestHandler(async (request, token) =>
            {
                var provider = request.RequestUri!.Host == "xai.example.test" ? LlmProvider.xAI
                    : request.RequestUri.Host == "gemini.example.test" ? LlmProvider.Gemini
                    : request.Headers.Authorization is null ? LlmProvider.Claude : LlmProvider.OpenAI;
                calls.Add(provider);
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                var root = body.RootElement;
                string text, image;
                if (provider == LlmProvider.Claude)
                {
                    var content = root.GetProperty("messages")[0].GetProperty("content");
                    text = content[1].GetProperty("text").GetString()!;
                    image = content[0].GetProperty("source").GetProperty("data").GetString()!;
                }
                else if (provider == LlmProvider.Gemini)
                {
                    var step = root.GetProperty("input")[0];
                    Check(step.GetProperty("type").GetString() == "user_input", "Gemini restoration input did not use a user_input step.");
                    var content = step.GetProperty("content");
                    text = content[0].GetProperty("text").GetString()!;
                    image = content[1].GetProperty("data").GetString()!;
                }
                else
                {
                    var content = root.GetProperty("input")[0].GetProperty("content");
                    text = content[0].GetProperty("text").GetString()!;
                    image = content[1].GetProperty("image_url").GetString()!.Split(',')[1];
                }
                var attached = Decode(Convert.FromBase64String(image));
                Check(text == sentPrompt!.Markdown && attached.PixelWidth == sentPrompt.Composite.PixelWidth
                    && attached.PixelHeight == sentPrompt.Composite.PixelHeight
                    && root.GetProperty("model").GetString() == settings.Profile(provider).Model
                    && request.RequestUri == new Uri(settings.Profile(provider).Uri),
                    "Restoration omitted full text, combined images A + B, or selected connection settings.");
                if (calls.Count <= 2)
                    return await completion.Task;
                if (calls.Count == 3)
                    return LlmReply("""{"error":{"message":"Rejected demo-openai-key"}}""", HttpStatusCode.Unauthorized);
                if (calls.Count == 4)
                    return LlmReply("""{"status":"incomplete","incomplete_details":{"reason":"max_output_tokens"},"output":[{"type":"reasoning","summary":[]}]}""");
                await Task.Delay(Timeout.Infinite, token);
                return LlmReply("{}");
            }));
            var copies = new List<IDataObject>();
            var sink = LlmPromptClipboard.Sink;
            LlmPromptClipboard.Sink = copies.Add;
            var window = new MainWindow { ConnectionStore = store, IdentificationService = new LlmConnectionService(client) };
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                await window.Editor.LoadAsync(CreateFixture("restoration-choice.png", 32, 24));
                await WaitForPreview(window.Editor);
                ((Button)window.FindName("LlmPromptButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await window.LlmPromptTask;
                var dialog = window.PromptWindow!;
                Check(dialog.WindowState == WindowState.Maximized && dialog.UseLlmChoice.IsChecked == true
                    && dialog.UseLlmChoice.IsEnabled && dialog.RequestButton.IsDefault && calls.Count == 0
                    && copies.Count == 0 && dialog.Prompt is null && !window.Editor.IsBusy && !dialog.CopyAllButton.IsEnabled
                    && dialog.CopyAllButton.Visibility == Visibility.Collapsed
                    && dialog.CopyTextButton.Visibility == Visibility.Collapsed
                    && dialog.CopyImageButton.Visibility == Visibility.Collapsed
                    && Equals(dialog.RequestButton.Content, "Get Restoration Advice")
                    && dialog.PromptTitle.Text == $"Restoration advice for restoration-choice.png using {settings.Profile(defaultProvider).Model}"
                    && dialog.FindName("ProviderChoice") is null
                    && dialog.PromptAdvice.Text.Contains(settings.Profile(defaultProvider).Model, StringComparison.Ordinal),
                    "Opening restoration sent data, retained a model selector, showed copy buttons in LLM mode, omitted the model in the title, or did not default to the saved configured LLM.");
                dialog.ClipboardChoice.IsChecked = true;
                Check(Equals(dialog.RequestButton.Content, "Build prompt") && dialog.FindName("BuildOnlyButton") is null
                    && dialog.PromptTitle.Text == "Restoration advice for restoration-choice.png"
                    && !dialog.PromptDetails.IsExpanded
                    && dialog.CopyAllButton.Visibility == Visibility.Visible
                    && dialog.CopyTextButton.Visibility == Visibility.Visible
                    && dialog.CopyImageButton.Visibility == Visibility.Visible,
                    "Clipboard mode did not use the single primary action or show the copy buttons.");
                const string details = "Kona, HI. Preserve blue water. <keep> & {{literal}}";
                dialog.DetailsText.Text = details;
                dialog.RequestButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await dialog.RequestTask;
                sentPrompt = dialog.Prompt;
                Check(copies.Count == 1 && copies[^1].GetDataPresent(DataFormats.Html) && copies[^1].GetDataPresent("PNG")
                    && sentPrompt!.Markdown.Contains(details, StringComparison.Ordinal)
                    && sentPrompt.ClipboardHtml.Contains("&lt;keep&gt; &amp; {{literal}}", StringComparison.Ordinal),
                    "Explicit clipboard mode did not retain the full prompt and images.");
                dialog.RequestButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await dialog.RequestTask;
                Check(copies.Count == 2, "Rebuilding in clipboard mode did not copy the complete prompt.");
                dialog.UseLlmChoice.IsChecked = true;
                Check(Equals(dialog.RequestButton.Content, "Get Restoration Advice"), "LLM mode did not update the single primary action.");
                Check(calls.Count == 0, "Changing request mode sent data.");
                dialog.WindowState = WindowState.Normal;
                dialog.Width = dialog.MinWidth;
                dialog.Height = dialog.MinHeight;
                dialog.UpdateLayout();
                var requestCard = (Grid)dialog.RequestButton.Parent;
                Check(requestCard.Children.OfType<Button>().Count(button => button.IsVisible) == 1
                    && Math.Abs(dialog.DetailsText.TranslatePoint(new Point(), dialog).X
                        - dialog.UseLlmChoice.TranslatePoint(new Point(), dialog).X) < 1
                    && Math.Abs(dialog.DetailsText.TranslatePoint(new Point(), dialog).X
                        - dialog.ClipboardChoice.TranslatePoint(new Point(), dialog).X) < 1
                    && dialog.RequestButton.TranslatePoint(new Point(), dialog).X
                        >= dialog.DetailsText.TranslatePoint(new Point(dialog.DetailsText.ActualWidth, 0), dialog).X,
                    "The Restoration request card did not match the single-button Marine Life layout.");
                Check(dialog.ResponseView.ActualHeight > 40 && !dialog.PromptText.IsVisible
                    && !dialog.CopyAllButton.IsVisible && !dialog.CopyTextButton.IsVisible && !dialog.CopyImageButton.IsVisible,
                    $"Provider controls crowded out the reply or left copy controls visible in LLM mode at the minimum dialog size: "
                    + $"response height {dialog.ResponseView.ActualHeight}, prompt visible {dialog.PromptText.IsVisible}, "
                    + $"copy visible {dialog.CopyAllButton.IsVisible}.");
                dialog.ClipboardChoice.IsChecked = true;
                dialog.UpdateLayout();
                Check(dialog.CopyAllButton.IsVisible && dialog.CopyTextButton.IsVisible && dialog.CopyImageButton.IsVisible
                    && dialog.CopyImageButton.TranslatePoint(new Point(dialog.CopyImageButton.ActualWidth, dialog.CopyImageButton.ActualHeight), dialog).X <= dialog.ActualWidth,
                    $"Clipboard copy controls were hidden or clipped at the minimum dialog size: "
                    + $"copy right {dialog.CopyImageButton.TranslatePoint(new Point(dialog.CopyImageButton.ActualWidth, 0), dialog).X}, width {dialog.ActualWidth}.");
                dialog.UseLlmChoice.IsChecked = true;
                dialog.UpdateLayout();
                dialog.PromptDetails.IsExpanded = true;
                dialog.ClipboardChoice.IsChecked = true;
                dialog.UseLlmChoice.IsChecked = true;
                dialog.UpdateLayout();
                Check(dialog.PromptText.IsVisible && dialog.FindName("RestorationOutlookText") is null,
                    $"The full prompt could not be opened in LLM mode or retained SeaClear's guessed outlook box: expanded {dialog.PromptDetails.IsExpanded}, "
                    + $"prompt visible {dialog.PromptText.IsVisible}.");
                dialog.PromptDetails.IsExpanded = false;
                dialog.RequestButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(dialog.WaitingProgress.IsIndeterminate && !dialog.UseLlmChoice.IsEnabled && !dialog.ClipboardChoice.IsEnabled,
                    "A pending request did not animate or lock its request choices.");
                const string reply = "## Advice\n\nUse a **small** red gain increase.";
                completion.SetResult(LlmReply(JsonSerializer.Serialize(new
                {
                    content = new[] { new { type = "text", text = reply } },
                    output = new[] { new { content = new[] { new { type = "output_text", text = reply } } } },
                    steps = new[] { new { type = "model_output", content = new[] { new { type = "text", text = reply } } } }
                })));
                await dialog.RequestTask;
                Check(calls.SequenceEqual(new[] { defaultProvider }) && copies.Count == 2
                    && new TextRange(dialog.ResponseView.Document.ContentStart, dialog.ResponseView.Document.ContentEnd).Text.Contains("small", StringComparison.Ordinal)
                    && !dialog.WaitingProgress.IsIndeterminate, "The reply did not render or the wrong provider was called.");
                Check(!dialog.ApplyButton.IsEnabled && dialog.RawResponseChoice.IsEnabled && dialog.ResponseView.IsVisible && !dialog.ResponseText.IsVisible
                    && !dialog.PromptDetails.IsExpanded, "Restoration did not default to the readable response with collapsed details.");
                dialog.RawResponseChoice.IsChecked = true;
                Check(dialog.ResponseText.IsVisible && !dialog.ResponseView.IsVisible && dialog.ResponseText.Text == reply && calls.Count == 1,
                    "Raw view changed the reply or sent another request.");
                dialog.RawResponseChoice.IsChecked = false;
                completion = new TaskCompletionSource<HttpResponseMessage>();
                settings = settings with { SelectedProvider = LlmProvider.OpenAI };
                store.Save(settings);
                dialog.RequestButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var oldRequest = dialog.RequestTask;
                await WaitUntil(() => calls.Count == 2, "Restoration did not begin the replacement request.");
                dialog.ShowPrompt(new(sentPrompt!, null));
                completion.SetResult(LlmReply("""{"output":[{"content":[{"type":"output_text","text":"Stale advice"}]}]}"""));
                await oldRequest;
                Check(dialog.ResponseView.Document.Blocks.Count == 0 && !dialog.WaitingProgress.IsIndeterminate,
                    "A stale reply replaced the newly displayed prompt.");
                Check(dialog.ResponseText.Text.Length == 0 && !dialog.RawResponseChoice.IsEnabled,
                    "Replacing the prompt retained raw response state.");
                dialog.RequestButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await dialog.RequestTask;
                Check(dialog.CopyStatus.Text.Contains("HTTP 401", StringComparison.Ordinal)
                    && !dialog.CopyStatus.Text.Contains("demo-openai-key", StringComparison.Ordinal),
                    "Restoration errors hid failure or revealed a key.");
                dialog.RequestButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await dialog.RequestTask;
                Check(dialog.CopyStatus.Text.Contains("no text response", StringComparison.Ordinal)
                    && dialog.CopyStatus.Text.Contains("max_output_tokens", StringComparison.Ordinal)
                    && !dialog.WaitingProgress.IsIndeterminate && dialog.UseLlmChoice.IsEnabled,
                    "An empty/incomplete LLM response escaped Restoration's error handling or hid the reason.");
                dialog.RequestButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(dialog.CancelRequestButton.IsVisible && !dialog.RequestButton.IsVisible, "Cancel did not replace the restoration action.");
                if (defaultProvider == LlmProvider.Claude)
                {
                    var escape = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(dialog)!, 0, Key.Escape)
                    { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                    dialog.RaiseEvent(escape);
                    Check(escape.Handled && dialog.IsVisible, "Escape closed Restoration instead of canceling.");
                }
                else
                    dialog.CancelRequestButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await dialog.RequestTask;
                Check(dialog.CopyStatus.Text == "Restoration request canceled." && !dialog.WaitingProgress.IsIndeterminate
                    && dialog.UseLlmChoice.IsEnabled, "Cancel did not stop the request and restore its controls.");
                dialog.RequestButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                dialog.Close();
                await dialog.RequestTask;
                Check(!dialog.WaitingProgress.IsIndeterminate && calls.Count == 6, "Close did not cancel the request.");
            }
            finally { window.Close(); LlmPromptClipboard.Sink = sink; }
        });

        Test("Restoration without a configured default keeps clipboard mode and never substitutes another provider", () =>
        {
            var store = new LlmConnectionStore(Path.Combine(TemporaryDirectory, "restoration no default", "config.json"));
            var settings = new LlmConnectionSettings
            {
                Claude = new("https://claude.example.test/messages", "claude-test", "demo-claude-key", true)
            };
            var input = new LlmPromptInput
            {
                FileName = "restoration.png",
                SourceWidth = 256,
                SourceHeight = 4,
                Frames = [PromptFrame(null, RampStatistics(x => (x, x, x)))],
                ImageWidth = 256,
                ImageHeight = 4,
                Current = CorrectionSettings.Neutral,
                Loaded = CorrectionSettings.Neutral
            };
            var document = LlmPromptBuilder.Build(input);
            var prompt = new LlmPrompt(input.FileName, LlmPromptBuilder.Headline(input),
                document.ToMarkdown(), document.ToHtml(new Dictionary<string, PromptImageData>()),
                BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[4], 4), []);
            var dialog = new LlmPromptWindow(store, new LlmConnectionService());
            try
            {
                foreach (bool saveAlternative in new[] { false, true })
                {
                    if (saveAlternative)
                        store.Save(settings);
                    dialog.ShowPrompt(new(prompt, null));
                    Check(dialog.ClipboardChoice.IsChecked == true && !dialog.UseLlmChoice.IsEnabled
                        && Equals(dialog.RequestButton.Content, "Build prompt") && !dialog.PromptDetails.IsExpanded,
                        "An unconfigured saved default enabled LLM mode or silently selected another provider.");
                    Check(dialog.UseLlmChoice.Foreground is SolidColorBrush disabled && disabled.Color == Colors.Gray,
                        "The unavailable Restoration LLM option was not gray.");
                }
                store.Save(settings with { SelectedProvider = LlmProvider.Claude });
                dialog.ShowPrompt(new(prompt, null));
                Check(dialog.UseLlmChoice.IsEnabled
                    && dialog.UseLlmChoice.Foreground is SolidColorBrush enabled
                    && enabled.Color == ((SolidColorBrush)dialog.ClipboardChoice.Foreground).Color,
                    "Configuring an LLM left the Restoration option gray.");
                store.Save(settings);
                dialog.ShowPrompt(new(prompt, null));
                Check(!dialog.UseLlmChoice.IsEnabled
                    && dialog.UseLlmChoice.Foreground is SolidColorBrush unavailable && unavailable.Color == Colors.Gray,
                    "Removing the configured default did not gray out the Restoration LLM option again.");
            }
            finally { dialog.Close(); }
        });

        Test("LLM prompt reloads external Markdown edits for text and HTML while retaining live data and images", () =>
        {
            string path = Path.Combine(TemporaryDirectory, "editable-llm-prompt.md");
            string template = File.ReadAllText(LlmPromptTemplate.FilePath);
            var input = new LlmPromptInput
            {
                FileName = "photo {{literal}}.png",
                SourceWidth = 256,
                SourceHeight = 4,
                Frames = [PromptFrame(null, RampStatistics(x => (x * 3 / 4, x, x)))],
                ImageWidth = 256,
                ImageHeight = 4,
                Current = CorrectionSettings.Neutral,
                Loaded = CorrectionSettings.Neutral
            };
            File.WriteAllText(path, template + "\r\n\r\n## Local instructions\r\n\r\nFirst **revision** <keep> & review.\r\n");
            const string details = "Cloudy water.\nPreserve <blue> & {{literal}}.";
            var first = LlmPromptBuilder.Build(input, path, details);
            CheckContains(first.ToMarkdown(), "external prompt", "# SeaClear color-correction request: `photo {{literal}}.png`",
                "media_type: IMAGE", "seaclear_reading: red_channel=usable", "\"rgb_gain\"", "## Local instructions",
                "First **revision** <keep> & review.");
            Check(first.ToHtml(new Dictionary<string, PromptImageData>()).Contains(
                    "<p>First <b>revision</b> &lt;keep&gt; &amp; review.</p>", StringComparison.Ordinal)
                && first.Blocks.OfType<PromptImage>().Select(image => image.Key).SequenceEqual(["a", "b"]),
                "External instructions did not reach rich HTML, or the dynamic image attachments were lost.");
            Check(first.ToMarkdown().ReplaceLineEndings("\n").Contains(details, StringComparison.Ordinal)
                && first.ToHtml(new Dictionary<string, PromptImageData>()).Contains("Preserve &lt;blue&gt; &amp; {{literal}}.", StringComparison.Ordinal),
                "A custom template without a details placeholder omitted or changed the entered details.");
            File.WriteAllText(path, template + "\n\nSecond revision.");
            string second = LlmPromptBuilder.Build(input, path).ToMarkdown();
            Check(second.EndsWith("Second revision.", StringComparison.Ordinal) && !second.Contains("First **revision**", StringComparison.Ordinal),
                "The prompt template was cached instead of reloaded after an external edit.");
        });

        Test("Missing or invalid external LLM templates fail clearly instead of using stale instructions", () =>
        {
            string path = Path.Combine(TemporaryDirectory, "invalid-llm-prompt.md");
            var input = new LlmPromptInput
            {
                FileName = "photo.png",
                SourceWidth = 256,
                SourceHeight = 4,
                Frames = [PromptFrame(null, RampStatistics(x => (x, x, x)))],
                ImageWidth = 256,
                ImageHeight = 4,
                Current = CorrectionSettings.Neutral,
                Loaded = CorrectionSettings.Neutral
            };
            Throws<FileNotFoundException>(() => LlmPromptBuilder.Build(input, path));
            foreach (string invalid in new[]
            {
                " \r\n ", "{{unknown}}", "```json\n{}", "{{#video}}\nnot closed",
                "{{/video}}", "{{#video}}\n{{/photo}}", "{{#photo}}\n{{#video}}\n{{/video}}\n{{/photo}}"
            })
            {
                File.WriteAllText(path, invalid);
                Throws<InvalidDataException>(() => LlmPromptBuilder.Build(input, path));
            }
        });

        Test("Image statistics match a direct calculation with and without hidden pixels", () =>
        {
            var random = new Random(1234);
            foreach (bool hidden in new[] { false, true })
            {
                const int width = 37, height = 23;
                var pixels = new byte[width * height * 4];
                for (int i = 0; i < pixels.Length; i += 4)
                {
                    for (int channel = 0; channel < 3; channel++)
                    {
                        double roll = random.NextDouble();
                        pixels[i + channel] = roll < 0.1 ? (byte)0 : roll < 0.2 ? (byte)255 : (byte)random.Next(256);
                    }
                    pixels[i + 3] = (byte)random.Next(1, 256);
                    if (hidden && random.NextDouble() < 0.1)
                    {
                        // Hidden pixels are bright so counting any of them would move every statistic.
                        pixels[i] = pixels[i + 1] = pixels[i + 2] = 250;
                        pixels[i + 3] = 0;
                    }
                }
                CheckStatisticsAgainstReference(pixels, width, height, hidden ? "hidden" : "opaque");
            }

            var tiny = ImageStatistics.Calculate(StatisticsImage(2, 2, (x, y) => (x * 50, y * 60, 9)), 2, 2);
            Check(double.IsNaN(tiny.RedNoise) && double.IsNaN(tiny.GreenNoise) && double.IsNaN(tiny.BlueNoise),
                "An image without a full 3x3 neighborhood reported noise.");
            var constantRed = ImageStatistics.Calculate(StatisticsImage(8, 8, (x, y) => (100, x * 20, y * 30)), 8, 8);
            Check(double.IsNaN(constantRed.RedGreenCorrelation) && double.IsNaN(constantRed.RedBlueCorrelation)
                && double.IsFinite(constantRed.GreenBlueCorrelation) && constantRed.Red.StandardDeviation == 0,
                "A constant channel did not give NaN correlations and zero spread.");
            Throws<ArgumentNullException>(() => ImageStatistics.Calculate(null!, 1, 1));
            Throws<ArgumentException>(() => ImageStatistics.Calculate(new byte[12], 2, 2));
            Throws<ArgumentException>(() => ImageStatistics.Calculate([], 0, 1));
            Throws<ArgumentException>(() => ImageStatistics.Calculate(new byte[16], 2, 2));
        });

        Test("Image statistics estimate Gaussian noise and the outlook penalizes noisy, flat red", () =>
        {
            var random = new Random(77);
            double Gaussian() => Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());
            int Noisy() => Math.Clamp((int)Math.Round(128 + 6 * Gaussian()), 0, 255);
            var noisy = ImageStatistics.Calculate(StatisticsImage(200, 200, (_, _) => (Noisy(), Noisy(), Noisy())), 200, 200);
            Check(noisy.RedNoise is >= 5.4 and <= 6.6 && noisy.GreenNoise is >= 5.4 and <= 6.6 && noisy.BlueNoise is >= 5.4 and <= 6.6,
                $"Noise estimates were {noisy.RedNoise:0.00}, {noisy.GreenNoise:0.00}, {noisy.BlueNoise:0.00} for a sigma of 6.");
            var flat = ImageStatistics.Calculate(StatisticsImage(20, 20, (_, _) => (90, 120, 150)), 20, 20);
            Check(flat.RedNoise == 0 && flat.GreenNoise == 0 && flat.BlueNoise == 0, "A flat image reported noise.");
            var outlook = RestorationOutlook.Assess(noisy);
            Check(outlook.Likelihood == 50 && outlook.Verdict == RestorationVerdict.Poor
                && outlook.Reasons.Count(reason => reason.StartsWith("Red is noisy relative to its signal", StringComparison.Ordinal)) == 1
                && outlook.Reasons.All(reason => Regex.IsMatch(reason, @" \(-\d+\)$")),
                $"Noisy flat gray scored {outlook.Likelihood}: {string.Join("; ", outlook.Reasons)}");
        });

        Test("Restoration outlook scores red, clipping, bit depth, and notes", () =>
        {
            var good = RestorationOutlook.Assess(RampStatistics(x => (x * 3 / 4, x, x)));
            Check(good.Likelihood == 95 && good.Verdict == RestorationVerdict.Good && good.Notes.Count == 0
                && good.Reasons.SequenceEqual(["All three channels hold usable signal without significant clipping, crushed shadows, or noise"]),
                $"A usable cyan image scored {good.Likelihood}: {string.Join("; ", good.Reasons)}");
            void Expect(Func<int, (int, int, int)> color, int likelihood, RestorationVerdict verdict, int eightBit, RestorationVerdict eightBitVerdict,
                string name)
            {
                var statistics = RampStatistics(color);
                var unknown = RestorationOutlook.Assess(statistics);
                var deep = RestorationOutlook.Assess(statistics, 10);
                var shallow = RestorationOutlook.Assess(statistics, 8);
                Check(unknown.Likelihood == likelihood && unknown.Verdict == verdict && deep.Likelihood == likelihood
                    && shallow.Likelihood == eightBit && shallow.Verdict == eightBitVerdict
                    && shallow.Reasons.Any(reason => reason.StartsWith("8-bit source", StringComparison.Ordinal)),
                    $"{name} scored {unknown.Likelihood}/{shallow.Likelihood} at 8 bits: {string.Join("; ", shallow.Reasons)}");
            }
            Expect(x => (5, x, x), 60, RestorationVerdict.Fair, 50, RestorationVerdict.Poor, "Absent red");
            Expect(x => (x / 5, x, x), 80, RestorationVerdict.Good, 70, RestorationVerdict.Fair, "Weak red");
            Expect(x => (5, x, Math.Min(255, x + 60)), 40, RestorationVerdict.Poor, 30, RestorationVerdict.VeryPoor, "Absent red with clipped blue");
            var clipped = RestorationOutlook.Assess(RampStatistics(x => (5, x, Math.Min(255, x + 60))));
            Check(clipped.Reasons.Any(reason => reason.StartsWith("B is clipped at 255 in 23.8% of pixels", StringComparison.Ordinal)),
                "The clipping reason did not name the channel and percent.");
            var gray = RampStatistics(x => (x, x, x));
            var plain = RestorationOutlook.Assess(gray);
            var edited = RestorationOutlook.Assess(gray, previouslyEdited: true);
            Check(plain.Likelihood == 95 && plain.Notes.Count == 1 && plain.Notes[0].StartsWith("Red is close to green and blue (R/G mean ratio 1.00)", StringComparison.Ordinal)
                && edited.Notes.Count == 2 && edited.Notes[1].StartsWith("This file was already exported by SeaClear", StringComparison.Ordinal),
                "Neutral or previously edited images did not get their notes.");
            Throws<ArgumentNullException>(() => RestorationOutlook.Assess(null!));
        });

        Test("Video capture details keep device tags, drop location and dates, and read bit depth", () =>
        {
            foreach (var (format, bits) in new[] { ("yuv420p", 8), ("nv12", 8), ("", 8), ("yuv420p10le", 10), ("p010le", 10),
                ("yuv444p12le", 12), ("rgb48le", 16), ("rgba64be", 16), ("gray", 8) })
                Check(VideoService.BitsPerChannel(format) == bits, $"{format} did not read as {bits} bits.");
            const string json = """
                {"streams":[{"codec_name":"hevc","profile":"Main 10","pix_fmt":"yuv420p10le","bit_rate":"N/A","color_range":"tv",
                  "color_space":"bt709","color_primaries":"bt709","color_transfer":"bt709",
                  "tags":{"language":"eng","handler_name":"GoPro H.265","encoder":"GoPro","location":"+12.34-056.78/","creation_time":"2024-01-01T00:00:00Z"}}],
                 "format":{"format_name":"mov,mp4,m4a,3gp,3g2,mj2","bit_rate":"60000000",
                  "tags":{"major_brand":"mp41","Encoder":"GoPro","firmware":"H21.01.01.10.00","com.apple.quicktime.location.ISO6709":"+12.34-056.78/",
                    "creation_time":"2024-01-01T00:00:00Z","com.apple.quicktime.make":"  GoPro  "}}}
                """;
            var details = VideoService.ParseCaptureDetails(json)!;
            Check(details is
            {
                Codec: "hevc", Profile: "Main 10", PixelFormat: "yuv420p10le", BitsPerChannel: 10, BitRate: 60_000_000,
                ColorRange: "tv", ColorSpace: "bt709", ColorPrimaries: "bt709", ColorTransfer: "bt709", Container: "mov,mp4,m4a,3gp,3g2,mj2"
            }
                && details.Tags.Select(tag => $"{tag.Key}={tag.Value}").SequenceEqual(
                    ["handler_name=GoPro H.265", "encoder=GoPro", "firmware=H21.01.01.10.00", "com.apple.quicktime.make=GoPro"]),
                "Capture details were wrong: " + string.Join("; ", details.Tags.Select(tag => $"{tag.Key}={tag.Value}")));
            var raw = VideoService.ParseCaptureDetails("""{"streams":[{"pix_fmt":"yuv420p","bits_per_raw_sample":"10","bit_rate":"0"}]}""")!;
            Check(raw.BitsPerChannel == 10 && raw.BitRate is null && raw.Container == "" && raw.Tags.Count == 0,
                "bits_per_raw_sample did not override the pixel format, or a missing format was not empty.");
            var zero = VideoService.ParseCaptureDetails("""{"streams":[{"pix_fmt":"yuv420p12le","bits_per_raw_sample":"0"}]}""")!;
            Check(zero.BitsPerChannel == 12, "An invalid bits_per_raw_sample replaced the pixel format's depth.");
            Check(VideoService.ParseCaptureDetails("{}") is null && VideoService.ParseCaptureDetails("""{"streams":[]}""") is null,
                "Missing streams did not give null.");
        });

        Test("Prompt documents render Markdown, ASCII HTML, and CF_HTML exactly", () =>
        {
            var document = new PromptDocument(
            [
                new PromptHeading(2, "Title"),
                new PromptTable(["a|b", "c"], [["1", "2"]]),
                new PromptCode("x<y"),
                new PromptParagraph("**bold** `c**d` & \u0001é"),
                new PromptList(["one", "two"], Numbered: true),
                new PromptImage("a", "Caption \"A\""),
                new PromptImage("missing", "Never shown")
            ]);
            Check(document.ToMarkdown() == "## Title\n\n| a\\|b | c |\n| --- | --- |\n| 1 | 2 |\n\n```\nx<y\n```\n\n**bold** `c**d` & \u0001é\n\n1. one\n2. two",
                "Markdown was wrong: " + document.ToMarkdown());
            var images = new Dictionary<string, PromptImageData> { ["a"] = new("image/png", [1, 2, 3], 1200, 900) };
            string html = document.ToHtml(images);
            const string expected = "<h2>Title</h2>\r\n"
                + "<table border=\"1\" cellpadding=\"4\" style=\"border-collapse:collapse\">\r\n<tr><th>a|b</th><th>c</th></tr>\r\n<tr><td>1</td><td>2</td></tr>\r\n</table>\r\n"
                + "<pre>x&lt;y</pre>\r\n<p><b>bold</b> <code>c**d</code> &amp;  &#xE9;</p>\r\n<ol>\r\n<li>one</li>\r\n<li>two</li>\r\n</ol>\r\n"
                + "<p><img src=\"data:image/png;base64,AQID\" width=\"800\" alt=\"Caption &quot;A&quot;\"><br><i>Caption &quot;A&quot;</i></p>\r\n";
            Check(html == expected, "HTML was wrong: " + html);
            Throws<ArgumentNullException>(() => document.ToHtml(null!));

            string clipboard = PromptDocument.ToClipboardHtml(html);
            int Offset(string name) => int.Parse(Regex.Match(clipboard, name + @":(\d{10})\r\n").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            Check(clipboard.StartsWith("Version:0.9\r\n", StringComparison.Ordinal) && clipboard[Offset("StartHTML")..].StartsWith("<html>", StringComparison.Ordinal)
                && Offset("EndHTML") == clipboard.Length && clipboard[Offset("StartFragment")..Offset("EndFragment")] == html
                && clipboard[..Offset("StartFragment")].EndsWith("<!--StartFragment-->", StringComparison.Ordinal)
                && clipboard[Offset("EndFragment")..].StartsWith("<!--EndFragment-->", StringComparison.Ordinal),
                "CF_HTML offsets did not slice the fragment.");
            Throws<ArgumentException>(() => PromptDocument.ToClipboardHtml("é"));
            Throws<ArgumentNullException>(() => PromptDocument.ToClipboardHtml(null!));
        });

        Test("LLM prompt settings JSON uses the response keys and SeaClear units", () =>
        {
            var settings = CorrectionSettings.Neutral with
            {
                Warmth = -0.25,
                RedGain = 1.234,
                BlueLuminosity = -0.0123,
                ProtectHighlights = true,
                Water = WaterType.Green,
                Exposure = -0.004
            };
            using var json = JsonDocument.Parse(LlmPromptBuilder.SettingsJson(settings));
            var root = json.RootElement;
            var keys = new List<string>();
            void Flatten(JsonElement element, string prefix)
            {
                foreach (var property in element.EnumerateObject())
                {
                    if (property.Value.ValueKind == JsonValueKind.Object)
                        Flatten(property.Value, prefix + property.Name + ".");
                    else
                        keys.Add(prefix + property.Name);
                }
            }
            Flatten(root, "");
            Check(keys.Count == LlmPromptBuilder.Controls.Count && keys.Order().SequenceEqual(LlmPromptBuilder.Controls.Select(control => control.Key).Order()),
                "Settings JSON keys did not match the described controls: " + string.Join(", ", keys));
            Check(root.GetProperty("warmth").GetDouble() == -25 && root.GetProperty("rgb_gain").GetProperty("r").GetDouble() == 123.4
                && root.GetProperty("rgb_luminosity").GetProperty("b").GetDouble() == -1.23 && root.GetProperty("water_type").GetString() == "green"
                && root.GetProperty("protect_highlights").GetBoolean() && root.GetProperty("red_source_green").ValueKind == JsonValueKind.Null
                && root.GetProperty("depth_m").GetDouble() == 15 && root.GetProperty("exposure_ev").GetRawText() == "0",
                "Settings JSON values were wrong: " + root.GetRawText());
            using var mixed = JsonDocument.Parse(LlmPromptBuilder.SettingsJson(settings with { RedSourceGreen = 0.5 }));
            Check(mixed.RootElement.GetProperty("red_source_green").GetDouble() == 50, "An explicit red source was not reported.");
            Throws<ArgumentNullException>(() => LlmPromptBuilder.SettingsJson(null!));

            foreach (var (value, decimals, text) in new[] { (-0.04, 1, "0"), (2.25, 1, "2.3"), (-2.25, 1, "-2.3"), (1.5, 0, "2"), (100.0, 2, "100"), (0.125, 3, "0.125") })
                Check(LlmPromptBuilder.Number(value, decimals) == text, $"Number({value}, {decimals}) was {LlmPromptBuilder.Number(value, decimals)}.");
            Check(LlmPromptBuilder.Clock(-1) == "00:00:00.000" && LlmPromptBuilder.Clock(3661.5) == "01:01:01.500", "Clock formatting was wrong.");
        });

        Test("LLM prompt for a photo leads with the outlook and describes capture, state, and units", () =>
        {
            var good = RampStatistics(x => (x * 3 / 4, x, x));
            var input = new LlmPromptInput
            {
                FileName = "épave|`x`.jpg",
                MediaSummary = "4000 x 3000 | Taken 2024-01-01 09:00 | GoPro HERO10",
                SourceWidth = 4000,
                SourceHeight = 3000,
                PhotoDetails = new PhotoCaptureInfo(12, "auto", true, "HERO10 FW 1.0"),
                Feet = true,
                Frames = [PromptFrame(null, good)],
                ImageWidth = 1600,
                ImageHeight = 1200,
                Current = CorrectionSettings.Neutral with { Warmth = 0.2 },
                Loaded = CorrectionSettings.Neutral
            };
            var document = LlmPromptBuilder.Build(input);
            string markdown = document.ToMarkdown();
            var headings = markdown.Split('\n').Where(line => line.StartsWith("#", StringComparison.Ordinal)).ToArray();
            Check(headings.SequenceEqual(["# SeaClear color-correction request: `épave|'x'.jpg`",
                "## Attached images", "## Your role", "## Inputs", "## Current SeaClear state", "## What SeaClear can do", "## Response format"]),
                "Headings were wrong: " + string.Join(" / ", headings));
            Check(!markdown.Contains("Restoration outlook", StringComparison.Ordinal)
                && !markdown.Contains("outlook=", StringComparison.Ordinal)
                && !markdown.Contains("heuristic", StringComparison.Ordinal),
                "The prompt still included SeaClear's guessed restoration outlook.");
            CheckContains(markdown, "photo prompt",
                "depth_m: unknown\nsubject_distance_m: unknown\nlighting: MIXED (EXIF says the flash fired; check whether it lit the subject)\ncamera_white_balance: auto (EXIF)\nmedia_type: IMAGE",
                "SeaClear's media summary: `4000 x 3000 | GoPro HERO10`",
                "Source: 12 bits per channel. SeaClear edits and exports 8 bits per channel.",
                "Flash fired (EXIF).", "Software (EXIF): HERO10 FW 1.0.",
                "**Image A** is the original, uncorrected photo: 8-bit sRGB, 1600 x 1200 pixels, downscaled from the 4000 x 3000 source.",
                "frame 1/1 (image A): timestamp_s=0 measured_at=256x4 pixels=1024",
                "seaclear_reading: red_channel=usable cast=cyan",
                "At image A: `{", "\"warmth\": 20,", "Light path at image A: `15 * (1 - 0) + 2 = 17` m.", "Display unit: feet.",
                "Set Depth to 49.2 ft (15 m)", "For this photo, return exactly one keyframe with `timestamp_s` 0.");
            Check(!markdown.Contains("Taken", StringComparison.Ordinal) && !markdown.Contains("data:", StringComparison.Ordinal)
                && !markdown.Contains("Correction keyframes", StringComparison.Ordinal) && !markdown.Contains("Weakest", StringComparison.Ordinal),
                "The photo prompt included the capture date, image data, or video-only text.");
            Check(LlmPromptBuilder.Headline(input) == "Measured channels: red usable, cyan cast"
                && LlmPromptBuilder.ImageACaption(input) == "Image A: original photo, 1600 x 1200", "The photo headline or caption was wrong.");
            var images = new Dictionary<string, PromptImageData>
            {
                ["a"] = new("image/jpeg", [1, 2, 3], 1600, 1200),
                ["b"] = new("image/png", [4, 5], 640, 240)
            };
            string html = document.ToHtml(images);
            Check(Ascii.IsValid(html) && html.Contains("<h1>SeaClear color-correction request: <code>&#xE9;pave|&#39;x&#39;.jpg</code></h1>", StringComparison.Ordinal)
                && html.Contains("src=\"data:image/jpeg;base64,AQID\" width=\"800\" alt=\"Image A: original photo, 1600 x 1200\"", StringComparison.Ordinal)
                && html.Contains("src=\"data:image/png;base64,BAU=\" width=\"640\"", StringComparison.Ordinal)
                && html.IndexOf("data:image/jpeg", StringComparison.Ordinal) < html.IndexOf("<h2>Your role</h2>", StringComparison.Ordinal),
                "The photo HTML did not embed both images in the Attached images section.");

            var rotated = LlmPromptBuilder.Build(new LlmPromptInput
            {
                FileName = "r.png",
                SourceWidth = 256,
                SourceHeight = 4,
                RotationDegrees = 90,
                Frames = [PromptFrame(null, good)],
                ImageWidth = 4,
                ImageHeight = 256,
                Current = CorrectionSettings.Neutral,
                Loaded = CorrectionSettings.Neutral
            }).ToMarkdown();
            CheckContains(rotated, "rotated photo prompt", "measured_at=4x256", "SeaClear rotates this file 90 degrees clockwise",
                "full resolution.", "At image A: the same as the loaded correction.", "Display unit: meters.", "lighting: unknown",
                "camera_white_balance: unknown");

            Throws<ArgumentNullException>(() => LlmPromptBuilder.Build(null!));
            Throws<ArgumentException>(() => LlmPromptBuilder.Build(new LlmPromptInput
            {
                FileName = "x",
                SourceWidth = 1,
                SourceHeight = 1,
                Frames = [],
                ImageWidth = 1,
                ImageHeight = 1,
                Current = CorrectionSettings.Neutral,
                Loaded = CorrectionSettings.Neutral
            }));
            Throws<ArgumentException>(() => LlmPromptBuilder.Headline(new LlmPromptInput
            {
                FileName = "x",
                SourceWidth = 1,
                SourceHeight = 1,
                Frames = [PromptFrame(null, good)],
                ImageFrame = 1,
                ImageWidth = 1,
                ImageHeight = 1,
                Current = CorrectionSettings.Neutral,
                Loaded = CorrectionSettings.Neutral
            }));
        });

        Test("LLM prompt for a video reports the frame range, weakest frame, stream, trim, and keyframes", () =>
        {
            var keyframes = Enumerable.Range(0, 30)
                .Select(i => new CorrectionKeyframe(i, CorrectionSettings.Neutral with { DepthMeters = i == 0 ? 10 : 20 })).ToArray();
            var input = new LlmPromptInput
            {
                FileName = "clip.mp4",
                SourceWidth = 1920,
                SourceHeight = 1080,
                Video = new VideoInfo(@"C:\dives\clip.mp4", 1920, 1080, 30, 30) { TrimStartSeconds = 1 },
                VideoDetails = new VideoCaptureDetails("hevc", "Main 10", "yuv420p10le", 10, 60_000_000, "tv", "bt709", "bt709", "bt709",
                    "mov,mp4,m4a,3gp,3g2,mj2", [new("make", "GoPro")]),
                Frames =
                [
                    PromptFrame(1, RampStatistics(x => (x * 3 / 4, x, x)), 10),
                    PromptFrame(15, RampStatistics(x => (5, x, x)), 10),
                    PromptFrame(29, RampStatistics(x => (5, x, Math.Min(255, x + 60))), 10)
                ],
                ImageFrame = 1,
                ImageWidth = 1600,
                ImageHeight = 900,
                Current = CorrectionSettings.Neutral with { DepthMeters = 12 },
                Loaded = CorrectionSettings.Neutral,
                Keyframes = keyframes
            };
            string markdown = LlmPromptBuilder.Build(input).ToMarkdown();
            Check(!markdown.Contains("outlook=", StringComparison.Ordinal) && !markdown.Contains("Weakest sampled frame", StringComparison.Ordinal),
                "The video prompt included SeaClear's guessed restoration outlook.");
            CheckContains(markdown, "video prompt",
                "depth_m: 12 at image A (10 to 20 across SeaClear keyframes, set by the user)\nsubject_distance_m: unknown\nlighting: unknown",
                "media_type: VIDEO",
                "Video stream: hevc (Main 10), yuv420p10le, 10 bits per channel, 60 Mbit/s, color range tv, color space bt709, primaries bt709, transfer bt709, container mov,mp4,m4a,3gp,3g2,mj2.",
                "Device and encoder tags: make = GoPro.", "Duration 00:00:30.000 at 30 fps.",
                "Trimmed in SeaClear: exports keep only 00:00:01.000 to 00:00:30.000.",
                "The source has 10 bits per channel, so SeaClear's result has less tonal precision than the source.",
                "**Image A** is the original, uncorrected frame at 00:00:15.000 (15 s from the start of the source), selected in the editor when Restoration opened (retained range 00:00:01.000 to 00:00:29.967)",
                "frame 1/3: timestamp_s=1 ", "frame 2/3 (image A): timestamp_s=15 ", "frame 3/3: timestamp_s=29 ",
                "Inputs has statistics for 3 frames, including the selected frame and samples across the retained range.",
                "Correction keyframes (30, at source times):", "... and 6 more, up to 29 s.", "Display unit: meters.",
                "For this video, return one keyframe per frame in `<channel_stats>` (3)", "Set Depth to 15 m");
            int listed = markdown.Split('\n').Count(line => Regex.IsMatch(line, @"^- `\d+ s`: `\{"));
            Check(listed == LlmPromptBuilder.MaximumListedKeyframes, $"{listed} keyframes were listed.");
            Check(LlmPromptBuilder.Headline(input) == "Measured channels for image A: red absent, cyan cast"
                && LlmPromptBuilder.ImageACaption(input) == "Image A: original frame at 00:00:15.000, 1600 x 900",
                "Video headline was " + LlmPromptBuilder.Headline(input));

            var single = LlmPromptBuilder.Build(new LlmPromptInput
            {
                FileName = "clip.mp4",
                SourceWidth = 1920,
                SourceHeight = 1080,
                Video = input.Video,
                Frames = [input.Frames[0]],
                ImageWidth = 1600,
                ImageHeight = 900,
                Current = CorrectionSettings.Neutral,
                Loaded = CorrectionSettings.Neutral
            }).ToMarkdown();
            CheckContains(single, "unkeyed video prompt", "Correction keyframes: none, so one correction applies to the whole video.",
                "depth_m: unknown", "Duration 00:00:30.000 at 30 fps.");
            Check(!single.Contains("Video stream:", StringComparison.Ordinal) && !single.Contains("Weakest", StringComparison.Ordinal),
                "A video without probe details or weaker frames described them.");
        });

        Test("The combined picture tags image A in its corner and image B above its plot", () =>
        {
            var gray = new byte[400 * 300 * 4];
            for (int i = 0; i < gray.Length; i += 4)
                (gray[i], gray[i + 1], gray[i + 2], gray[i + 3]) = (100, 100, 100, 255);
            var image = BitmapSource.Create(400, 300, 96, 96, PixelFormats.Bgra32, null, gray, 400 * 4);
            var parade = BitmapSource.Create(960, 360, 96, 96, PixelFormats.Bgra32, null, new byte[960 * 360 * 4], 960 * 4);
            var composite = LlmPromptService.RenderComposite(image, "Image A: caption", parade, "Image B: caption");
            byte[] pixels = ReadPixels(composite);
            int width = composite.PixelWidth, imageLeft = 16 + (960 - 400) / 2, imageTop = -1;
            for (int y = 0; y < composite.PixelHeight && imageTop < 0; y++)
            {
                int i = (y * width + imageLeft + 2) * 4;
                if (pixels[i] == 100 && pixels[i + 1] == 100 && pixels[i + 2] == 100)
                    imageTop = y;
            }
            int a = 0, b = 0, misplaced = 0;
            for (int y = 0; y < composite.PixelHeight; y++)
                for (int x = 0; x < width; x++)
                {
                    int i = (y * width + x) * 4;
                    if (pixels[i + 2] > 140 || pixels[i + 1] < 170 || pixels[i] < 150)
                        continue;
                    if (x >= imageLeft + 250 && x < imageLeft + 400 && y >= imageTop && y < imageTop + 60)
                        a++;
                    else if (x >= 16 + 960 - 160 && x < 16 + 960 && y >= composite.PixelHeight - 16 - 360
                        && y < composite.PixelHeight - 16 - 360 + LlmPromptService.ParadeTop)
                        b++;
                    else
                        misplaced++;
                }
            Check(imageTop > 0 && a >= 40 && b >= 40 && misplaced == 0,
                $"Badges were misplaced (image top {imageTop}, A {a}, B {b}, elsewhere {misplaced}).");
            var preview = LlmPromptService.RenderComposite(image, "Image A: caption", parade, "Image B: caption", labelImages: false);
            byte[] previewPixels = ReadPixels(preview);
            Check(preview.IsFrozen && preview.PixelWidth == width && preview.PixelHeight == composite.PixelHeight
                && !previewPixels.SequenceEqual(pixels), "The unlabeled preview did not differ from the labeled attachment.");
            for (int y = 0; y < 300; y++)
                Check(previewPixels.AsSpan(((imageTop + y) * width + imageLeft) * 4, 400 * 4)
                    .SequenceEqual(gray.AsSpan(y * 400 * 4, 400 * 4)), "Removing image labels changed or covered the original image.");
            int previewBadges = 0;
            for (int i = 0; i < previewPixels.Length; i += 4)
                if (previewPixels[i + 2] <= 140 && previewPixels[i + 1] >= 170 && previewPixels[i] >= 150)
                    previewBadges++;
            Check(previewBadges == 0, "An Image A or Image B badge remained in the displayed preview.");
        });

        await TestAsync("LLM prompt gathers a photo, copies rich clipboard data, and shows the prompt window", async () =>
        {
            string path = CreateFixture("llm-prompt.png", 64, 48);
            var copies = new List<IDataObject>();
            var sink = LlmPromptClipboard.Sink;
            LlmPromptClipboard.Sink = copies.Add;
            var window = new MainWindow
            {
                ConnectionStore = new LlmConnectionStore(Path.Combine(TemporaryDirectory, "restoration clipboard layout", "config.json"))
            };
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                var editor = window.Editor;
                var button = (Button)window.FindName("LlmPromptButton");
                Check(!button.IsEnabled && (string)button.Content == "Restoration Advice" && !editor.CanGatherLlmPrompt,
                    "LLM prompt was available without media.");

                var adjustments = FindLogical<AdjustmentControl>(window).ToArray();
                var ranged = LlmPromptBuilder.Controls.Where(control => control.Minimum is not null).ToArray();
                Check(adjustments.Length == ranged.Length, $"{adjustments.Length} adjustment controls for {ranged.Length} described ranges.");
                for (int i = 0; i < ranged.Length; i++)
                {
                    var control = ranged[i];
                    var live = adjustments.Single(adjustment => adjustment.Label == control.Label);
                    Check(live.Minimum == control.Minimum && live.Maximum == control.Maximum
                        && (control.Neutral is null || live.NeutralValue == control.Neutral),
                        $"The prompt describes {control.Label} as {control.Minimum} to {control.Maximum} (no change {control.Neutral}), but the pane has "
                        + $"{live.Label} {live.Minimum} to {live.Maximum} (no change {live.NeutralValue}).");
                }

                await editor.LoadAsync(path);
                await WaitForPreview(editor);
                Check(button.IsEnabled && editor.CanGatherLlmPrompt, "LLM prompt was unavailable for a photo.");
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var promptWindow = window.PromptWindow ?? throw new InvalidOperationException("The prompt window did not open.");
                Check(promptWindow.Prompt is null && copies.Count == 0 && !editor.IsBusy
                    && promptWindow.CompositePreview.Source is BitmapSource { IsFrozen: true } && !promptWindow.PromptDetails.IsExpanded,
                    "Opening Restoration gathered data, copied a prompt, or omitted its preview.");
                await promptWindow.PreviewTask;
                var openingPreview = (BitmapSource)promptWindow.CompositePreview.Source;
                Check(openingPreview.IsFrozen && openingPreview.PixelWidth == 992 && openingPreview.PixelHeight > 360
                    && promptWindow.Prompt is null && copies.Count == 0 && !editor.IsBusy,
                    "Opening Restoration did not show its original/parade composite independently of prompt building.");
                var openingParade = new CroppedBitmap(openingPreview, new Int32Rect(16, openingPreview.PixelHeight - 16 - 360, 960, 360));
                CheckParadeTraces(ReadPixels(openingParade), 960, 360, [65, 140, 170]);
                promptWindow.RequestButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await promptWindow.RequestTask;
                const string headline = "Measured channels: red absent, blue cast";
                Check(editor.Status == $"AI prompt ready. {headline}." && !editor.IsBusy
                    && !editor.IsGatheringLlmPrompt && copies.Count == 1, "Gathering did not copy once and report the headline: " + editor.Status);
                var prompt = promptWindow.Prompt!;
                Check(prompt.Headline == headline && prompt.FileName == "llm-prompt.png",
                    "The gathered prompt had the wrong headline: " + prompt.Headline);
                CheckContains(prompt.Markdown, "gathered photo prompt", "media_type: IMAGE",
                    "frame 1/1 (image A): timestamp_s=0 measured_at=64x48 pixels=3072", "camera_white_balance: unknown",
                    "Source: 8 bits per channel.", "Display unit: feet", "64 x 48 pixels, full resolution.");
                Check(!prompt.Markdown.Contains(TemporaryDirectory, StringComparison.OrdinalIgnoreCase)
                    && !prompt.ClipboardHtml.Contains(TemporaryDirectory, StringComparison.OrdinalIgnoreCase),
                    "The prompt exposed the file's folder.");

                CheckClipboardData(copies[0], prompt, LlmPromptParts.All);
                CheckOleClipboard(prompt);
                CheckClipboardData(LlmPromptClipboard.CreateData(prompt, LlmPromptParts.Text), prompt, LlmPromptParts.Text);
                CheckClipboardData(LlmPromptClipboard.CreateData(prompt, LlmPromptParts.Image), prompt, LlmPromptParts.Image);
                Throws<ArgumentNullException>(() => LlmPromptClipboard.CreateData(null!, LlmPromptParts.All));

                var jpeg = Regex.Match(prompt.ClipboardHtml, "src=\"data:image/jpeg;base64,([A-Za-z0-9+/=]+)\" width=\"(\\d+)\"");
                var png = Regex.Match(prompt.ClipboardHtml, "src=\"data:image/png;base64,([A-Za-z0-9+/=]+)\" width=\"(\\d+)\"");
                Check(jpeg.Success && jpeg.Groups[2].Value == "64" && png.Success && png.Groups[2].Value == "800",
                    "The HTML did not embed image A as JPEG and image B as PNG.");
                var imageA = Decode(Convert.FromBase64String(jpeg.Groups[1].Value));
                var aPixels = ReadPixels(imageA);
                int center = (24 * 64 + 32) * 4;
                Check(imageA.PixelWidth == 64 && imageA.PixelHeight == 48 && Math.Abs(aPixels[center] - 170) <= 3
                    && Math.Abs(aPixels[center + 1] - 140) <= 3 && Math.Abs(aPixels[center + 2] - 65) <= 3,
                    "Image A was not the uncorrected photo.");
                var parade = Decode(Convert.FromBase64String(png.Groups[1].Value));
                Check(parade.PixelWidth == 960 && parade.PixelHeight == 360, $"Image B was {parade.PixelWidth} x {parade.PixelHeight}.");
                CheckParadeTraces(ReadPixels(parade), parade.PixelWidth, parade.PixelHeight, [65, 140, 170]);
                Check(prompt.Composite.PixelWidth == 992 && prompt.Composite.IsFrozen
                    && Decode(prompt.CompositePng).PixelWidth == 992, "The combined image had the wrong size.");

                Check(promptWindow.IsVisible && promptWindow.Title == "SeaClear | Restoration | llm-prompt.png"
                    && promptWindow.PromptTitle.Text == "Restoration advice for llm-prompt.png" && promptWindow.PromptHeadline.Text == headline
                    && promptWindow.PromptText.Text == prompt.Markdown.ReplaceLineEndings(Environment.NewLine)
                    && prompt.PreviewComposite is { IsFrozen: true } && ReferenceEquals(promptWindow.CompositePreview.Source, prompt.PreviewComposite)
                    && promptWindow.CopyStatus.Text.StartsWith("Prompt text, formatted prompt, and images A + B copied to the clipboard at", StringComparison.Ordinal),
                    "The prompt window did not show the gathered prompt.");
                Check(!promptWindow.PromptDetails.IsExpanded, "Building a clipboard prompt expanded the details automatically.");
                promptWindow.PromptDetails.IsExpanded = true;
                promptWindow.UpdateLayout();
                Check(Equals(promptWindow.PromptDetails.Header, "View prompt")
                    && promptWindow.FindName("RestorationOutlookLabel") is null
                    && promptWindow.FindName("RestorationOutlookText") is null
                    && promptWindow.PromptText.IsVisible && promptWindow.PromptText.IsReadOnly
                    && promptWindow.PromptText.TranslatePoint(new Point(), promptWindow).X
                        > promptWindow.CompositePreview.TranslatePoint(new Point(), promptWindow).X
                    && promptWindow.PromptAdvice.IsVisible && promptWindow.PromptAdvice.Text.StartsWith("Paste into Claude", StringComparison.Ordinal)
                    && promptWindow.PromptAdvice.TranslatePoint(new Point(0, promptWindow.PromptAdvice.ActualHeight), promptWindow).Y
                        <= promptWindow.PromptDetails.TranslatePoint(new Point(), promptWindow).Y,
                    "The prompt pane was not arranged on the right or retained SeaClear's guessed outlook UI.");
                promptWindow.ShowPrompt(new(prompt, null));
                promptWindow.CopyTextButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(copies.Count == 2 && copies[1].GetDataPresent(DataFormats.UnicodeText) && !copies[1].GetDataPresent(DataFormats.Html)
                    && !copies[1].GetDataPresent("PNG") && promptWindow.CopyStatus.Text.StartsWith("Prompt text copied", StringComparison.Ordinal),
                    "Copy text did not copy only the text.");
                promptWindow.CopyImageButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(copies.Count == 3 && !copies[2].GetDataPresent(DataFormats.UnicodeText) && copies[2].GetDataPresent("PNG")
                    && promptWindow.CopyStatus.Text.StartsWith("Images A + B copied", StringComparison.Ordinal),
                    "Copy images did not copy only the images.");

                LlmPromptClipboard.Sink = _ => throw new ExternalException("Clipboard busy");
                promptWindow.CopyAllButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(promptWindow.CopyStatus.Text == "Could not copy to the clipboard: Clipboard busy Try again, or select the text and press Ctrl+C.",
                    "A clipboard failure was not reported: " + promptWindow.CopyStatus.Text);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(promptWindow.Prompt is null, "Reopening Restoration retained a stale prompt.");
                promptWindow.RequestButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await promptWindow.RequestTask;
                Check(editor.Status == $"AI prompt ready. {headline}."
                    && ReferenceEquals(window.PromptWindow, promptWindow) && promptWindow.CopyStatus.Text.StartsWith("Could not copy", StringComparison.Ordinal),
                    "A failed explicit copy did not keep the prompt window and report the error: " + editor.Status);

                LlmPromptClipboard.Sink = copies.Add;
                promptWindow.DetailsText.Text = "Less haze; retain natural colors.";
                Check(promptWindow.Prompt is null && !promptWindow.CopyAllButton.IsEnabled && promptWindow.PromptText.Text.Length == 0,
                    "Changed restoration details left an old prompt available to copy.");
                promptWindow.RequestButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await promptWindow.RequestTask;
                Check(promptWindow.Prompt!.Markdown.Contains("Less haze; retain natural colors.", StringComparison.Ordinal),
                    "Rebuilding omitted changed restoration details.");
                var previewSnapshot = promptWindow.CompositePreview.Source;
                int copiesBeforeChange = copies.Count;
                await editor.LoadAsync(CreateFixture("restoration-new-source.png", 24, 16));
                await WaitForPreview(editor);
                editor.RotateRight();
                await WaitForPreview(editor);
                Check(editor.CaptureRestorationPreview() is { IsFrozen: true, PixelWidth: 16, PixelHeight: 24 },
                    "The opening Restoration snapshot did not respect rotation.");
                promptWindow.RequestButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await promptWindow.RequestTask;
                Check(copies.Count == copiesBeforeChange && ReferenceEquals(previewSnapshot, promptWindow.CompositePreview.Source)
                    && promptWindow.CopyStatus.Text.Contains("current media changed", StringComparison.Ordinal),
                    "An old Restoration dialog analyzed or copied a different source.");

                var lateBuild = new TaskCompletionSource<LlmPromptResult>();
                CancellationToken buildToken = default;
                var closingDialog = new LlmPromptWindow(window.ConnectionStore, window.IdentificationService) { Owner = window };
                closingDialog.ShowRequest(prompt.FileName, prompt.PreviewComposite, (_, token) =>
                {
                    buildToken = token;
                    return lateBuild.Task;
                });
                closingDialog.Show();
                var closedPreview = closingDialog.CompositePreview.Source;
                closingDialog.RequestButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                closingDialog.Close();
                lateBuild.SetResult(new(prompt, null));
                await closingDialog.RequestTask;
                await closingDialog.PreviewTask;
                Check(buildToken.IsCancellationRequested && closingDialog.Prompt is null && copies.Count == copiesBeforeChange
                    && ReferenceEquals(closedPreview, closingDialog.CompositePreview.Source),
                    "Closing during a build allowed a late prompt to appear or be copied.");

                var escape = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(promptWindow)!, 0, Key.Escape)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                promptWindow.RaiseEvent(escape);
                Check(escape.Handled && window.PromptWindow is null && !promptWindow.IsVisible, "Esc did not close the prompt window.");
            }
            finally
            {
                LlmPromptClipboard.Sink = sink;
                window.Close();
            }
        });

        string videoPath = Path.Combine(TemporaryDirectory, "llm-prompt.mkv");
        await RunVideoToolAsync("ffmpeg",
        [
            "-v", "error", "-filter_complex",
            "color=c=0x406080:size=64x48:rate=10:duration=1[a];color=c=0x806040:size=64x48:rate=10:duration=1[b];[a][b]concat=n=2:v=1:a=0[v]",
            "-map", "[v]", "-c:v", "ffv1", videoPath
        ]);
        await TestAsync("Video critique samples the retained edit and sends every frame in order across providers", async () =>
        {
            var video = (await VideoService.ProbeAsync(videoPath)) with { TrimStartSeconds = 0.2, TrimEndSeconds = 1.8 };
            var request = new LlmPromptRequest
            {
                Path = videoPath,
                Video = video,
                VideoSeconds = 0.43,
                RotationDegrees = 90,
                SourceWidth = video.Width,
                SourceHeight = video.Height,
                Settings = CorrectionSettings.Neutral,
                Loaded = CorrectionSettings.Neutral,
                Keyframes = [new(0.2, CorrectionSettings.Neutral with { RedGain = 0 }), new(1.7, CorrectionSettings.Neutral)]
            };
            var progress = new List<int>();
            var media = await CritiquePrompt.GatherAsync(request, new SyncProgress<int>(progress.Add), CancellationToken.None);
            var times = media.Frames.Select(frame => frame.Seconds).ToArray();
            Check(times.Length == 16 && times.SequenceEqual(times.Distinct().Order())
                && times[0] == 0.2 && times[^1] == 1.7 && times.Contains(0.9) && times.Contains(1)
                && progress.Last() == times.Length, "Incorrect source-time coverage: " + string.Join(", ", times));
            Check(times.Contains(0.4) && times.Contains(0.43) && !times.Contains(0.5),
                "A seek between frames should replace the next frame, not duplicate it or replace the previous one.");
            Check(media.Frames.All(frame => frame.Image.PixelWidth == 48 && frame.Image.PixelHeight == 64)
                && ReadPixels(media.Frames[0].Image)[2] == 0 && ReadPixels(media.Frames[^1].Image)[2] > 120,
                "Video critique missed the rotation or the correction timeline.");
            var sink = LlmPromptClipboard.Sink;
            IDataObject? copy = null;
            LlmPromptClipboard.Sink = data => copy = data;
            var dialog = new CritiqueWindow(request,
                new LlmConnectionStore(Path.Combine(TemporaryDirectory, "critique offline", "config.json")), new LlmConnectionService());
            try
            {
                dialog.Show();
                await dialog.PreparationTask;
                dialog.UpdateLayout();
                Check(!dialog.SendButton.IsEnabled && dialog.CopyButton.IsEnabled && dialog.FrameScroll.IsVisible
                    && dialog.FrameOptions.IsVisible && Equals(dialog.FrameCount.SelectedItem, times.Length)
                    && FindVisuals<Image>(dialog.VideoFrames).Count() == times.Length
                    && FindVisuals<TextBlock>(dialog.VideoFrames).Any(block => block.Text == "00:00:01.700"),
                    "Offline critique did not show the video gallery with timestamps: " + dialog.Status.Text);
                dialog.CopyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(copy?.GetData(DataFormats.Bitmap) is BitmapSource sheet
                    && sheet.PixelWidth > media.Frames[0].Image.PixelWidth && sheet.PixelHeight > media.Frames[0].Image.PixelHeight
                    && Regex.Matches((string)copy.GetData(DataFormats.Html), "<img ").Count == times.Length,
                    "The clipboard did not contain the video contact sheet and separate frames.");
                dialog.ViewPrompt.IsChecked = true;
                dialog.FrameCount.SelectedItem = 1;
                Check(dialog.VideoFrames.Items.Count == 1 && dialog.VideoFrames.Items[0] is CritiqueFrame { Seconds: 0.43, IsSelected: true }
                    && dialog.SelectionNote.Text.Contains("00:00:00.430") && !dialog.PromptText.Text.Contains("00:00:01.700: R"),
                    "Selecting one frame did not isolate the editor selection in the preview and prompt.");
                dialog.FrameCount.SelectedItem = 4;
                var subset = dialog.VideoFrames.Items.Cast<CritiqueFrame>().ToArray();
                Check(subset.Length == 4 && subset[1] is { IsSelected: true, Seconds: 0.43 }
                    && subset.Select(frame => frame.Seconds).SequenceEqual(subset.Select(frame => frame.Seconds).Distinct().Order())
                    && dialog.SelectionNote.Text.Contains("image 2 of 4")
                    && dialog.PromptText.Text.Contains("2. 00:00:00.430 (selected):"),
                    "Changing quantity lost, duplicated or misplaced the selected frame.");
                dialog.CopyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(Regex.Matches((string)copy!.GetData(DataFormats.Html), "<img ").Count == 4,
                    "The clipboard ignored the chosen quantity.");
            }
            finally { LlmPromptClipboard.Sink = sink; dialog.Close(); }
            media = media.WithFrameCount(5);
            var prompt = media.Build("").ToMarkdown();
            CheckContains(prompt, "video critique", "Video direction", "00:00:00.200", "00:00:01.700", "audio cannot be fully judged");
            string template = Path.Combine(TemporaryDirectory, "critique.md");
            File.WriteAllText(template, "First version");
            Check(media.Build("", template).ToMarkdown().Contains("First version"), "External instructions were not loaded.");
            File.WriteAllText(template, "Second version");
            Check(media.Build("", template).ToMarkdown().Contains("Second version"), "External instructions were cached.");
            foreach (var provider in Enum.GetValues<LlmProvider>())
            {
                using var client = new HttpClient(new LlmTestHandler(async (request, token) =>
                {
                    using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                    var root = body.RootElement;
                    var parts = root.GetProperty(provider == LlmProvider.Claude ? "messages" : "input")[0].GetProperty("content");
                    var images = parts.EnumerateArray().Where(p => p.GetProperty("type").GetString() is "image" or "input_image")
                        .Select(p => provider switch
                        {
                            LlmProvider.Claude => p.GetProperty("source").GetProperty("data").GetBytesFromBase64(),
                            LlmProvider.Gemini => p.GetProperty("data").GetBytesFromBase64(),
                            _ => Convert.FromBase64String(p.GetProperty("image_url").GetString()!.Split(',')[1])
                        }).ToArray();
                    Check(images.Length == 5 && images.Select((bytes, i) => bytes.SequenceEqual(media.Frames[i].Jpeg)).All(match => match),
                        $"{provider} omitted or reordered video samples.");
                    return LlmReply("""{"content":[{"type":"text","text":"OK"}],"outputs":[{"type":"text","text":"OK"}],"output":[{"content":[{"type":"output_text","text":"OK"}]}]}""");
                }));
                var service = new LlmConnectionService(client);
                var uploads = new List<int>();
                await service.CritiqueAsync(provider, new("https://example.test/messages", "test", "demo-key"),
                    prompt + new string(' ', 128 * 1024), media, new SyncProgress<int>(uploads.Add), CancellationToken.None);
                Check(uploads.Any(percent => percent is > 0 and < 100) && uploads[^1] == 100 && uploads.SequenceEqual(uploads.Order()),
                    $"{provider} did not report upload progress before completion.");
            }
        });

        await TestAsync("Video critique defaults to 20 distinct frames even when the selection is an endpoint", async () =>
        {
            var video = await VideoService.ProbeAsync(videoPath);
            var request = new LlmPromptRequest
            {
                Path = videoPath,
                Video = video,
                VideoSeconds = video.LastFrameSeconds,
                SourceWidth = video.Width,
                SourceHeight = video.Height,
                Settings = CorrectionSettings.Neutral,
                Loaded = CorrectionSettings.Neutral
            };
            var media = await CritiquePrompt.GatherAsync(request, new SyncProgress<int>(_ => { }), CancellationToken.None);
            Check(media.Frames.Length == 20 && media.Frames.Single(frame => frame.IsSelected) == media.Frames[^1]
                && media.Frames[^1].Seconds == video.LastFrameSeconds,
                "The selected endpoint was missing, repeated or out of order.");
            for (int count = 1; count <= 20; count++)
            {
                var frames = media.WithFrameCount(count).Frames;
                Check(frames.Length == count && frames[^1].IsSelected
                    && frames.Zip(frames.Skip(1)).All(pair => pair.First.Seconds < pair.Second.Seconds),
                    $"The {count}-frame selection was not chronological and unique.");
            }
        });

        await TestAsync("Restoration validates all video keyframes, fits Auto RGB at source time and rejects stale advice", async () =>
        {
            using var editor = new EditorViewModel();
            await editor.LoadAsync(videoPath);
            editor.PausePlayback();
            await WaitForPreview(editor);
            editor.SetCorrectionKeyframe();
            var before = editor.CorrectionKeyframes.ToArray();
            var source = editor.RestorationSource;
            const string json = $$"""
                {"keyframes":[
                    {"timestamp_s":0.2,"seaclear_settings":{
                        "color_recovery":0,"depth_m":8,"water_type":"green","subject_distance_m":1,"dive_light":0,
                        "apply_red_filter":0,"red_source_green":null,"warmth":0,"tint":0,"saturation":-35,
                        "exposure_ev":0,"contrast":10,"haze_reduction":0,"rgb_gain":{"r":110,"g":85,"b":140},
                        "rgb_luminosity":{"r":0,"g":0,"b":0},"protect_highlights":true}
                    },
                    {"timestamp_s":1.2,"seaclear_settings":{{presetSettings}},"click_auto_rgb_last":true}
                ]}
                """;
            Throws<ArgumentOutOfRangeException>(() => editor.ReadRestoration(json.Replace("\"r\":125", "\"r\":201"), source));
            Throws<InvalidDataException>(() => editor.ReadRestoration(json.Replace("1.2,", "0.2,"), source));
            Throws<InvalidDataException>(() => editor.ReadRestoration(json.Replace("1.2,", "2.2,"), source));
            Throws<JsonException>(() => editor.ReadRestoration(json.Replace("\"g\":85,", ""), source));
            Throws<InvalidDataException>(() => editor.ReadRestoration(json.Replace("1.2,", "0.201,"), source));
            var plan = editor.ReadRestoration(json.Replace("1.2,", "1.201,"), source);
            var ready = await editor.PrepareRestorationAsync(plan, CancellationToken.None);
            var sample = await VideoService.ReadFrameAsync(source.Video!, 1.2, preview: true, CancellationToken.None);
            var fit = ColorProcessor.AutoFitRgb(sample.Pixels, sample.Width, sample.Height, plan.Frames[1].Settings);
            Check(before.SequenceEqual(editor.CorrectionKeyframes), "Preparation changed the existing timeline.");
            editor.ApplyRestoration(ready);
            await WaitForPreview(editor);
            Check(editor.CorrectionKeyframes is [
            {
                Seconds: 0.2, Settings:
                {
                    Water: WaterType.Green, DistanceMeters: 1, RedSourceGreen: null,
                    RedGain: 1.1, GreenGain: 0.85, BlueGain: 1.4, Saturation: -0.35
                }
            },
            { Seconds: 1.2, Settings: var fitted }] && fitted == fit && editor.Saturation == -35,
                "The timeline did not use the explicit settings and source-time Auto RGB fit.");
            editor.UndoEdit();
            Check(before.SequenceEqual(editor.CorrectionKeyframes), "Undo did not restore the prior keyframes.");
            await editor.LoadAsync(CreateFixture("restoration-other.png", 32, 24));
            await WaitForPreview(editor);
            var photo = EditorSettings(editor);
            Throws<InvalidOperationException>(() => editor.ApplyRestoration(ready));
            Check(EditorSettings(editor) == photo && !editor.CanUndoEdit, "Old advice modified the new photo.");
        });

        await TestAsync("LLM prompt keeps the selected unedited video frame, samples the clip, follows keyframes, and cancels cleanly", async () =>
        {
            var copies = new List<IDataObject>();
            var sink = LlmPromptClipboard.Sink;
            LlmPromptClipboard.Sink = copies.Add;
            var window = new MainWindow
            {
                ConnectionStore = new LlmConnectionStore(Path.Combine(TemporaryDirectory, "restoration video clipboard", "config.json"))
            };
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                var editor = window.Editor;
                var button = (Button)window.FindName("LlmPromptButton");
                void Click() => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                bool Escape()
                {
                    var key = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, 0, Key.Escape)
                    { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                    window.RaiseEvent(key);
                    return key.Handled;
                }
                await editor.LoadAsync(videoPath);
                editor.PausePlayback();
                await WaitForPreview(editor);
                editor.SetCorrectionKeyframe();
                editor.VideoPosition = editor.VideoMaximum;
                await WaitForPreview(editor);
                editor.Warmth = 40;
                editor.SetCorrectionKeyframe();
                Check(editor.CorrectionKeyframes.Count == 2, "The keyframes were not set.");
                editor.VideoPosition = 0.4;
                await WaitForPreview(editor);

                Click();
                var dialog = window.PromptWindow!;
                Check(dialog.Prompt is null && !editor.IsBusy && copies.Count == 0, "Opening video Restoration started gathering.");
                await dialog.PreviewTask;
                Check(dialog.CompositePreview.Source is BitmapSource { PixelWidth: >= 992, PixelHeight: > 360 }
                    && dialog.Prompt is null && copies.Count == 0 && !editor.IsBusy,
                    "Opening video Restoration omitted the parade or started prompt gathering.");
                editor.VideoPosition = 1.5;
                await WaitForPreview(editor);
                void Build() => dialog.RequestButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Build();
                Check(editor.IsGatheringLlmPrompt && editor.IsBusy && (string)button.Content == "Cancel prompt" && button.IsEnabled,
                    "Gathering did not offer cancellation.");
                Check(Escape(), "Esc did not cancel gathering.");
                await dialog.RequestTask;
                Check(editor.Status == "AI prompt cancelled." && copies.Count == 0 && dialog.Prompt is null && !editor.IsBusy
                    && (string)button.Content == "Restoration Advice", "Esc did not cancel cleanly: " + editor.Status);
                Build();
                Click();
                await dialog.RequestTask;
                Check(editor.Status == "AI prompt cancelled." && copies.Count == 0 && dialog.Prompt is null,
                    "Cancel prompt did not cancel cleanly: " + editor.Status);
                Check(!Escape(), "Esc was consumed with nothing to cancel.");

                Build();
                await dialog.RequestTask;
                const string headline = "Measured channels for image A: red absent, blue cast";
                var prompt = window.PromptWindow?.Prompt ?? throw new InvalidOperationException("No prompt window: " + editor.Status);
                Check(copies.Count == 1 && prompt.Headline == headline
                    && editor.Status == $"AI prompt ready. {headline}.",
                    "The video prompt was not copied: " + editor.Status);
                var times = Regex.Matches(prompt.Markdown, @"^frame \d/6(?: \(image A\))?: timestamp_s=([\d.]+) ", RegexOptions.Multiline)
                    .Select(match => match.Groups[1].Value).ToArray();
                Check(times.SequenceEqual(["0.2", "0.4", "0.6", "1", "1.3", "1.7"])
                    && prompt.Markdown.Contains("frame 2/6 (image A): timestamp_s=0.4 measured_at=64x48 pixels=3072", StringComparison.Ordinal),
                    "Sampled times were " + string.Join(", ", times));
                double[] first = Means(prompt.Markdown, 1), middle = Means(prompt.Markdown, 4);
                Check(Near(first, [64, 96, 128]) && Near(middle, [128, 96, 64]),
                    $"Frame means were {string.Join("/", first)} and {string.Join("/", middle)}.");
                CheckContains(prompt.Markdown, "gathered video prompt", "media_type: VIDEO", "Video stream: ffv1", "\"warmth\": 8.4,",
                    "Correction keyframes (2, at source times):",
                    "seaclear_reading: red_channel=absent cast=blue", "seaclear_reading: red_channel=absent cast=none");
                Check(!prompt.Markdown.Contains("outlook=", StringComparison.Ordinal),
                    "The video prompt included SeaClear's guessed outlook.");
                Check(prompt.ClipboardHtml.Contains("Image A: original frame at 00:00:00.400, 64 x 48", StringComparison.Ordinal),
                    "The HTML caption did not name the selected frame.");
                var jpeg = Regex.Match(prompt.ClipboardHtml, "src=\"data:image/jpeg;base64,([A-Za-z0-9+/=]+)\"");
                var imageA = ReadPixels(Decode(Convert.FromBase64String(jpeg.Groups[1].Value)));
                int center = (24 * 64 + 32) * 4;
                Check(Math.Abs(imageA[center + 2] - 64) <= 4 && Math.Abs(imageA[center + 1] - 96) <= 4
                    && Math.Abs(imageA[center] - 128) <= 4,
                    "Image A was not the selected, unedited frame, or changed after seeking in the editor.");
                Build();
                dialog.Close();
                await dialog.RequestTask;
                Check(!editor.IsBusy && !editor.IsGatheringLlmPrompt && copies.Count == 1,
                    "Closing during video gathering did not stop it before copying.");
                foreach (double seconds in new[] { 0, 0.6 })
                {
                    editor.VideoPosition = seconds;
                    await WaitForPreview(editor);
                    Click();
                    var selectedDialog = window.PromptWindow!;
                    selectedDialog.RequestButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await selectedDialog.RequestTask;
                    var selectedPrompt = selectedDialog.Prompt ?? throw new InvalidOperationException(editor.Status);
                    int frameCount = seconds == 0 ? 6 : 5;
                    var sampled = Regex.Matches(selectedPrompt.Markdown, @"^frame \d/\d(?: \(image A\))?: timestamp_s=([\d.]+) ", RegexOptions.Multiline);
                    Check(sampled.Count == frameCount && selectedPrompt.Markdown.Contains(
                        $"(image A): timestamp_s={seconds.ToString(System.Globalization.CultureInfo.InvariantCulture)} measured_at=", StringComparison.Ordinal),
                        "The selected endpoint was skipped, or an already sampled frame was measured twice.");
                    selectedDialog.Close();
                }
            }
            finally
            {
                LlmPromptClipboard.Sink = sink;
                window.Close();
                await WaitForReleaseAsync(videoPath);
            }
        });

        static double[] Means(string markdown, int frame)
        {
            var lines = markdown.Split('\n');
            int start = Array.FindIndex(lines, line => line.StartsWith($"frame {frame}/", StringComparison.Ordinal));
            return lines.Skip(start + 1).Take(3)
                .Select(line => double.Parse(Regex.Match(line, @"mean=([\d.]+)").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture))
                .ToArray();
        }

        static bool Near(double[] actual, double[] expected) => actual.Length == expected.Length
            && actual.Zip(expected).All(pair => Math.Abs(pair.First - pair.Second) <= 4);
    }

    private static byte[] StatisticsImage(int width, int height, Func<int, int, (int R, int G, int B)> color)
    {
        var pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                var (r, g, b) = color(x, y);
                int i = (y * width + x) * 4;
                pixels[i] = (byte)b;
                pixels[i + 1] = (byte)g;
                pixels[i + 2] = (byte)r;
                pixels[i + 3] = 255;
            }
        return pixels;
    }

    // Identical rows of a 0-255 ramp: exact percentiles and zero noise.
    private static ImageStatistics RampStatistics(Func<int, (int R, int G, int B)> color)
        => ImageStatistics.Calculate(StatisticsImage(256, 4, (x, _) => color(x)), 256, 4);

    private static LlmPromptFrame PromptFrame(double? seconds, ImageStatistics statistics, int? bits = null)
        => new(seconds, statistics);

    private static void CheckContains(string text, string name, params string[] parts)
    {
        foreach (string part in parts)
            Check(text.Contains(part, StringComparison.Ordinal), $"The {name} did not contain \"{part}\".");
    }

    private static IEnumerable<T> FindLogical<T>(DependencyObject root) where T : DependencyObject
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is T match)
                yield return match;
            foreach (var nested in FindLogical<T>(child))
                yield return nested;
        }
    }

    private static BitmapSource Decode(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        var converted = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        converted.Freeze();
        return converted;
    }

    private static void CheckStatisticsAgainstReference(byte[] pixels, int width, int height, string name)
    {
        var statistics = ImageStatistics.Calculate(pixels, width, height);
        var visible = Enumerable.Range(0, width * height).Where(i => pixels[i * 4 + 3] != 0).ToArray();
        int[] red = visible.Select(i => (int)pixels[i * 4 + 2]).ToArray();
        int[] green = visible.Select(i => (int)pixels[i * 4 + 1]).ToArray();
        int[] blue = visible.Select(i => (int)pixels[i * 4]).ToArray();
        int[] luma = Enumerable.Range(0, visible.Length).Select(i => (2126 * red[i] + 7152 * green[i] + 722 * blue[i] + 5000) / 10000).ToArray();
        double n = visible.Length;
        static bool Close(double actual, double expected, double tolerance)
            => double.IsNaN(expected) ? double.IsNaN(actual) : Math.Abs(actual - expected) <= tolerance;
        void Channel(string channel, ChannelStatistics actual, int[] values)
        {
            double mean = values.Average();
            double deviation = Math.Sqrt(values.Sum(value => (value - mean) * (value - mean)) / n);
            var sorted = values.Order().ToArray();
            int Percentile(double fraction) => sorted[Math.Max(1, (int)Math.Ceiling(fraction * n - 1e-9)) - 1];
            Check(actual.P1 == Percentile(0.01) && actual.P5 == Percentile(0.05) && actual.P50 == Percentile(0.5)
                && actual.P95 == Percentile(0.95) && actual.P99 == Percentile(0.99)
                && Close(actual.Mean, mean, 1e-9) && Close(actual.StandardDeviation, deviation, 1e-9)
                && Close(actual.ClippedPercent, values.Count(value => value == 255) * 100 / n, 1e-9)
                && Close(actual.ZeroPercent, values.Count(value => value == 0) * 100 / n, 1e-9),
                $"{name} {channel} statistics differed from the reference: {actual}.");
        }
        double Correlation(int[] x, int[] y)
        {
            double mx = x.Average(), my = y.Average();
            double sx = x.Sum(v => (v - mx) * (v - mx)), sy = y.Sum(v => (v - my) * (v - my));
            return sx == 0 || sy == 0 ? double.NaN : Math.Clamp(x.Zip(y).Sum(pair => (pair.First - mx) * (pair.Second - my)) / Math.Sqrt(sx * sy), -1, 1);
        }
        double Noise(int offset)
        {
            var residuals = new List<int>();
            for (int y = 1; y < height - 1; y++)
                for (int x = 1; x < width - 1; x++)
                {
                    bool opaque = true;
                    int residual = 0;
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int i = ((y + dy) * width + x + dx) * 4;
                            opaque &= pixels[i + 3] != 0;
                            residual += (dx == 0 ? -2 : 1) * (dy == 0 ? -2 : 1) * pixels[i + offset];
                        }
                    if (opaque)
                        residuals.Add(Math.Abs(residual));
                }
            if (residuals.Count == 0)
                return double.NaN;
            residuals.Sort();
            return residuals[Math.Max(1, (int)Math.Ceiling(0.5 * residuals.Count - 1e-9)) - 1] / (0.6745 * 6);
        }
        Channel("red", statistics.Red, red);
        Channel("green", statistics.Green, green);
        Channel("blue", statistics.Blue, blue);
        Channel("luma", statistics.Luma, luma);
        Check(statistics.Width == width && statistics.Height == height && statistics.PixelCount == visible.Length
            && Close(statistics.CrushedPercent, luma.Count(value => value <= 3) * 100 / n, 1e-9)
            && Close(statistics.RedDominantPercent, Enumerable.Range(0, visible.Length).Count(i => red[i] > green[i] + 16 && red[i] > blue[i] + 16) * 100 / n, 1e-9),
            $"{name} counts differed from the reference.");
        Check(Close(statistics.RedGreenCorrelation, Correlation(red, green), 1e-9) && Close(statistics.RedBlueCorrelation, Correlation(red, blue), 1e-9)
            && Close(statistics.GreenBlueCorrelation, Correlation(green, blue), 1e-9),
            $"{name} correlations differed from the reference.");
        Check(Close(statistics.RedNoise, Noise(2), 1e-12) && Close(statistics.GreenNoise, Noise(1), 1e-12) && Close(statistics.BlueNoise, Noise(0), 1e-12),
            $"{name} noise {statistics.RedNoise}/{statistics.GreenNoise}/{statistics.BlueNoise} differed from {Noise(2)}/{Noise(1)}/{Noise(0)}.");
        Check(Close(statistics.RedToGreen, red.Average() / green.Average(), 1e-12), $"{name} R/G ratio differed.");
    }

    // Every bright, saturated red, green, or blue pixel of image B must sit in its channel's panel at the level of that channel.
    private static void CheckParadeTraces(byte[] pixels, int width, int height, int[] levels)
    {
        const double left = 44, top = LlmPromptService.ParadeTop;
        double plotWidth = width - 56, plotHeight = height - top - 30;
        var counts = new int[3];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int i = (y * width + x) * 4;
                int b = pixels[i], g = pixels[i + 1], r = pixels[i + 2];
                int channel = r >= 100 && r >= 3 * g && r >= 3 * b ? 0
                    : g >= 100 && g >= 3 * r && g >= 3 * b ? 1
                    : b >= 100 && b >= 3 * r && b >= 3 * g ? 2 : -1;
                if (channel < 0)
                    continue;
                int panel = (int)((x - left) / (plotWidth / 3));
                double expected = top + (255.5 - levels[channel]) / 256 * plotHeight;
                Check(panel == channel && Math.Abs(y + 0.5 - expected) <= 2,
                    $"A channel {channel} trace pixel at ({x}, {y}) was outside its panel or level (expected y {expected:0.0}).");
                counts[channel]++;
            }
        Check(counts.All(count => count >= 100), "Image B traces were missing: " + string.Join(", ", counts));
    }

    private static void CheckClipboardData(IDataObject data, LlmPrompt prompt, LlmPromptParts parts)
    {
        bool text = parts != LlmPromptParts.Image, html = parts == LlmPromptParts.All, image = parts != LlmPromptParts.Text;
        Check(data.GetDataPresent(DataFormats.UnicodeText) == text && data.GetDataPresent(DataFormats.Html) == html
            && data.GetDataPresent("PNG") == image && data.GetDataPresent(DataFormats.Bitmap) == image,
            $"The {parts} clipboard data had the wrong formats: {string.Join(", ", data.GetFormats(false))}.");
        if (text)
            Check((string)data.GetData(DataFormats.UnicodeText) == prompt.Markdown.ReplaceLineEndings("\r\n"), "The clipboard text was not the CRLF markdown.");
        if (html)
            Check((string)data.GetData(DataFormats.Html) == prompt.ClipboardHtml, "The clipboard HTML was not the CF_HTML prompt.");
        if (image)
            Check(((MemoryStream)data.GetData("PNG")).ToArray().SequenceEqual(prompt.CompositePng) && data.GetData(DataFormats.Bitmap) is BitmapSource,
                "The clipboard images were not the combined image.");
    }

    // Reads the formats the way a pasting application does, through OLE, without touching the shared clipboard.
    private static void CheckOleClipboard(LlmPrompt prompt)
    {
        var data = (ComTypes.IDataObject)LlmPromptClipboard.CreateData(prompt, LlmPromptParts.All);
        static string Trim(string value) => value.IndexOf('\0') is int end and >= 0 ? value[..end] : value;
        Check(Trim(Encoding.Unicode.GetString(ReadHGlobal(data, DataFormats.UnicodeText))) == prompt.Markdown.ReplaceLineEndings("\r\n"),
            "OLE CF_UNICODETEXT was not the CRLF markdown.");
        Check(Trim(Encoding.UTF8.GetString(ReadHGlobal(data, DataFormats.Html))) == prompt.ClipboardHtml, "OLE HTML Format was not the CF_HTML prompt.");
        var png = ReadHGlobal(data, "PNG");
        Check(png.Length >= prompt.CompositePng.Length && png.AsSpan(0, prompt.CompositePng.Length).SequenceEqual(prompt.CompositePng),
            "OLE PNG was not the combined image.");
        var request = new ComTypes.FORMATETC
        {
            cfFormat = 2,
            dwAspect = ComTypes.DVASPECT.DVASPECT_CONTENT,
            lindex = -1,
            tymed = ComTypes.TYMED.TYMED_GDI
        };
        data.GetData(ref request, out var medium);
        try { Check(medium.unionmember != 0, "OLE CF_BITMAP was empty."); }
        finally { ReleaseStgMedium(ref medium); }
    }

    private static byte[] ReadHGlobal(ComTypes.IDataObject data, string format)
    {
        var request = new ComTypes.FORMATETC
        {
            cfFormat = unchecked((short)DataFormats.GetDataFormat(format).Id),
            dwAspect = ComTypes.DVASPECT.DVASPECT_CONTENT,
            lindex = -1,
            tymed = ComTypes.TYMED.TYMED_HGLOBAL
        };
        data.GetData(ref request, out var medium);
        try
        {
            nint pointer = GlobalLock(medium.unionmember);
            Check(pointer != 0, $"Could not lock the {format} memory.");
            try
            {
                var bytes = new byte[checked((int)GlobalSize(medium.unionmember))];
                Marshal.Copy(pointer, bytes, 0, bytes.Length);
                return bytes;
            }
            finally { GlobalUnlock(medium.unionmember); }
        }
        finally { ReleaseStgMedium(ref medium); }
    }
}
