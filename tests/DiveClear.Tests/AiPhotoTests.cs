using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DiveClear.App;

namespace DiveClear.Tests;

internal static partial class Program
{
    private static async Task RunAiPhotoTests()
    {
        Test("AI versions link to the exact source and re-editing a version does not nest output folders", () =>
        {
            string folder = Directory.CreateDirectory(Path.Combine(TemporaryDirectory, "AI versions")).FullName;
            string first = CreateFixture(Path.Combine(folder, "reef.png"), 20, 15);
            string second = CreateFixture(Path.Combine(folder, "reef.jpg"), 20, 15);
            var pixels = PhotoService.Load(first, false).ToBitmap();
            string Save(string source)
            {
                var file = new FileInfo(source);
                return AiPhotoCorrection.SaveCopy(source, file.Length, file.LastWriteTimeUtc, pixels, default);
            }
            string a = Save(first), b = Save(second), c = Save(b);
            var items = MediaItem.ReadFolder(folder);
            Check(items.Length == 2 && items.Single(i => i.Path == first).AiVersions.SequenceEqual([a])
                && items.Single(i => i.Path == second).AiVersions.SequenceEqual([b, c])
                && c == Path.Combine(folder, "Corrected", "AI", "reef.02.ai-corrected.png"),
                "An approved version was nested, lost, or associated with the wrong source.");
        });

        await TestAsync("Photo recovery discovers image models, shares AI Provider's cache, and sends only the explicitly selected edit", async () =>
        {
            var store = new LlmConnectionStore(Path.Combine(TemporaryDirectory, "photo catalog", "config.json"));
            var settings = new LlmConnectionSettings();
            settings = settings with { OpenAI = settings.OpenAI with { AccessKey = "test-key" } };
            store.Save(settings);
            int lists = 0, edits = 0;
            var result = Convert.ToBase64String(LlmConnectionService.CreateTestImage());
            using var client = new HttpClient(new LlmTestHandler(async (request, ct) =>
            {
                if (request.Method == HttpMethod.Get)
                {
                    Check(request.Content is null && request.RequestUri!.AbsolutePath == "/v1/models", "Browsing models sent photo content.");
                    lists++;
                    return LlmReply(lists == 1
                        ? """{"data":[{"id":"text-only"},{"id":"gpt-image-one"},{"id":"gpt-image-two"}]}"""
                        : """{"data":[{"id":"gpt-image-three"}]}""");
                }
                edits++;
                Check(request.RequestUri!.AbsolutePath == "/v1/images/edits" && request.Content is MultipartFormDataContent,
                    "A native image model went to Responses instead of the image editor.");
                var parts = ((MultipartFormDataContent)request.Content!).ToDictionary(p => p.Headers.ContentDisposition!.Name!.Trim('"'));
                Check(await parts["model"].ReadAsStringAsync(ct) == "gpt-image-two" && (await parts["prompt"].ReadAsStringAsync(ct)).Length > 0
                    && parts["image"].Headers.ContentType!.MediaType == "image/png" && (await parts["image"].ReadAsByteArrayAsync(ct)).Length > 0,
                    "The selected model, prompt, or input photo was missing.");
                return LlmReply(JsonSerializer.Serialize(new { data = new[] { new { b64_json = result } } }));
            }));
            var service = new LlmConnectionService(client);
            var owner = new MainWindow();
            await ShowLinkedRgbWindowAsync(owner);
            try
            {
                await owner.Editor.LoadAsync(CreateFixture("catalog reef.png", 80, 50));
                var photo = new AiPhotoWindow(owner.Editor, store, service) { Owner = owner };
                photo.Show();
                photo.Width = photo.MinWidth;
                photo.Height = photo.MinHeight;
                photo.UpdateLayout();
                Check(!photo.PromptDetails.IsExpanded && !photo.SaveButton.IsVisible && photo.RequestButton.IsVisible && photo.Disclosure.IsVisible,
                    "Opening photo balance did not prioritize the comparison and show the upload destination.");
                photo.PromptDetails.IsExpanded = true;
                photo.UpdateLayout();
                Check(photo.PromptText.IsVisible && photo.PromptText.IsReadOnly && photo.PromptText.Text.Length > 0
                    && photo.PromptText.Background is SolidColorBrush promptBackground && promptBackground.Color == Color.FromRgb(0x14, 0x21, 0x2A)
                    && photo.OriginalImage.ActualHeight > 30 && photo.RequestButton.TranslatePoint(new Point(0, photo.RequestButton.ActualHeight), photo).Y <= photo.ActualHeight,
                    "The expanded dark prompt obscured the comparison or clipped the action at minimum size.");
                photo.WindowState = WindowState.Maximized;
                photo.PromptDetails.IsExpanded = false;
                photo.UpdateLayout();
                photo.ImageModelPicker.IsDropDownOpen = true;
                await photo.ModelUpdateTask;
                photo.ImageModelPicker.IsDropDownOpen = false;
                Check(lists == 1 && edits == 0 && photo.ImageModelPicker.Items.Contains("gpt-image-two") && !photo.ImageModelPicker.Items.Contains("text-only"),
                    "The picker did not filter the catalog, or browsing uploaded a photo.");
                photo.ImageModelPicker.SelectedItem = "gpt-image-two";
                Check(photo.Disclosure.Text.Contains("gpt-image-two") && photo.Disclosure.Text.Contains("/images/edits"), "Disclosure did not follow the selection.");
                var config = new LlmConnectionWindow(store, service) { Owner = photo };
                config.Show();
                config.LlmTab.IsSelected = true;
                config.UpdateModelsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await config.ModelUpdateTask;
                config.Close();
                photo.ImageModelPicker.IsDropDownOpen = true;
                await photo.ModelUpdateTask;
                photo.ImageModelPicker.IsDropDownOpen = false;
                Check(photo.ImageModelPicker.Items.Contains("gpt-image-three") && photo.ImageModelPicker.Text == "gpt-image-two"
                    && lists == 2 && edits == 0, "Refreshing discarded the selection or did not reuse AI Provider's cache.");
                await photo.RequestAsync();
                Check(edits == 1 && photo.SaveButton.IsVisible && photo.SaveButton.IsEnabled && store.Load() == settings, "Selecting an image model changed defaults or failed to offer saving the result.");
                photo.Close();
                photo = new AiPhotoWindow(owner.Editor, store, service) { Owner = owner };
                photo.Show();
                Check(photo.ImageModelPicker.Text == "gpt-image-three" && lists == 2, "Reopening did not use the refreshed local catalog.");
                photo.ImageModelPicker.Text = "";
                Check(!photo.RequestButton.IsEnabled, "An empty image model allowed an upload.");
                photo.Close();
            }
            finally { owner.Close(); }
        });

        await TestAsync("Photo edits use image output on Gemini and xAI and reject unsupported connections before upload", async () =>
        {
            var png = LlmConnectionService.CreateTestImage();
            var data = Convert.ToBase64String(png);
            foreach (var provider in new[] { LlmProvider.Gemini, LlmProvider.xAI })
            {
                var profile = LlmConnectionProfile.Default(provider) with { AccessKey = "test-key" };
                using var client = new HttpClient(new LlmTestHandler(async (request, ct) =>
                {
                    using var doc = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
                    var body = doc.RootElement;
                    if (provider == LlmProvider.Gemini)
                    {
                        Check(request.RequestUri!.AbsoluteUri == profile.Uri && request.Headers.GetValues("x-goog-api-key").Single() == "test-key"
                            && body.GetProperty("input")[1].GetProperty("data").GetString() == data
                            && body.GetProperty("model").GetString() != profile.Model, "Gemini did not receive the image edit.");
                        return LlmReply(JsonSerializer.Serialize(new { steps = new[] { new { type = "model_output", content = new[] { new { type = "image", data } } } } }));
                    }
                    Check(request.RequestUri!.AbsoluteUri == "https://api.x.ai/v1/images/edits"
                        && body.GetProperty("image").GetProperty("url").GetString() == "data:image/png;base64," + data
                        && body.GetProperty("response_format").GetString() == "b64_json", "xAI did not receive the image edit.");
                    return LlmReply(JsonSerializer.Serialize(new { data = new[] { new { b64_json = data } } }));
                }));
                var image = await new LlmConnectionService(client).RebalancePhotoAsync(provider, profile, "Balance", png, default);
                Check(image.PixelWidth == 512 && image.IsFrozen, "The generated image could not be displayed.");
            }
            Throws<NotSupportedException>(() => LlmConnectionService.GetPhotoEditTarget(LlmProvider.Claude,
                LlmConnectionProfile.Default(LlmProvider.Claude) with { AccessKey = "test" }));
            Throws<NotSupportedException>(() => LlmConnectionService.GetPhotoEditTarget(LlmProvider.OpenAI,
                LlmConnectionProfile.Default(LlmProvider.OpenAI) with { Account = new(ChatGptId: "test") }));
        });

        await TestAsync("AI photo balance sends the displayed prompt, compares the returned image, and saves only approved pixels", async () =>
        {
            string folder = Directory.CreateDirectory(Path.Combine(TemporaryDirectory, "AI photo files")).FullName;
            string source = CreateFixture(Path.Combine(folder, "reef.png"), 1800, 40);
            string outputs = Path.Combine(folder, "Corrected", "AI");
            string saved = Path.Combine(outputs, "reef.ai-corrected.png");
            byte[] originalBytes = File.ReadAllBytes(source);
            var owner = new MainWindow();
            await ShowLinkedRgbWindowAsync(owner);
            try
            {
                var editor = owner.Editor;
                Check(!owner.AiPhotoButton.IsEnabled, "An empty editor offered AI correction.");
                await editor.LoadAsync(source);
                editor.UnitIndex = 1;
                editor.DepthMeters = 17;
                editor.WaterIndex = 1;
                editor.RedGain = 145;
                editor.RotateRight();
                await WaitForPreview(editor);
                var edits = editor.CurrentCorrection;
                Check(owner.AiPhotoButton.IsEnabled, "A photo did not enable the AI action.");
                var config = new LlmConnectionSettings
                {
                    OpenAI = new("https://example.test/responses", "photo-test", "test-key", true)
                };
                var store = new LlmConnectionStore(Path.Combine(TemporaryDirectory, "ai balance", "config.json"));
                store.Save(config);
                byte[]? sent = null;
                string? prompt = null;
                var generated = PhotoService.Load(CreateFixture("provider result.png", 120, 80), false);
                string resultData = Convert.ToBase64String(LlmPromptService.Encode(new PngBitmapEncoder(), generated.ToBitmap()));
                string reply = JsonSerializer.Serialize(new { output = new[] { new { type = "image_generation_call", result = resultData } } });
                int calls = 0;
                using var client = new HttpClient(new LlmTestHandler(async (request, token) =>
                {
                    calls++;
                    using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                    Check(request.RequestUri!.AbsoluteUri == config.OpenAI.Uri && body.RootElement.GetProperty("model").GetString() == "photo-test"
                        && body.RootElement.GetProperty("tools")[0].GetProperty("action").GetString() == "edit"
                        && body.RootElement.GetProperty("tool_choice").GetProperty("type").GetString() == "image_generation",
                        "AI balance did not use the configured default provider/model.");
                    var content = body.RootElement.GetProperty("input")[0].GetProperty("content");
                    string uri = content[1].GetProperty("image_url").GetString()!;
                    Check(uri.StartsWith("data:image/png;base64,", StringComparison.Ordinal), "The AI attachment was not PNG.");
                    sent = Convert.FromBase64String(uri["data:image/png;base64,".Length..]);
                    prompt = content[0].GetProperty("text").GetString();
                    return LlmReply(reply);
                }));
                var dialog = new AiPhotoWindow(editor, store, new LlmConnectionService(client)) { Owner = owner };
                dialog.Show();
                Check(calls == 0 && !dialog.SaveButton.IsEnabled && dialog.AiImage.Source is null
                    && dialog.DepthInput.Text == "17" && dialog.WaterInput.Text.Contains("Green"), "Opening sent a request or lost the known dive conditions.");
                dialog.TemplatePath = Path.Combine(TemporaryDirectory, "my-photo-prompt.md");
                File.WriteAllText(dialog.TemplatePath, "My rebalancing prompt: {{depth}}; {{conditions}}");
                dialog.DepthInput.Text = "-1";
                await dialog.RequestAsync();
                Check(calls == 0, "Invalid depth was sent.");
                dialog.DepthInput.Text = "9";
                dialog.WaterInput.Text = "Blue water in shade";
                string displayed = dialog.PromptText.Text;
                File.WriteAllText(dialog.TemplatePath, "Changed outside SeaClear");
                await dialog.RequestAsync();
                Check(calls == 1 && prompt == displayed && prompt!.Contains("My rebalancing prompt: 9 m; Blue water in shade")
                    && !prompt.Contains(source) && !prompt.Contains(Path.GetFileName(source)), "The request lost overrides or exposed a filename.");
                var preview = editor.OriginalFrame!;
                using var image = new MemoryStream(sent!);
                var uploaded = new FormatConvertedBitmap(BitmapDecoder.Create(image, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0], PixelFormats.Bgra32, null, 0);
                var original = ReadPixels(preview.ToBitmap(90));
                Check(ReadPixels(uploaded).SequenceEqual(original) && ReadPixels((BitmapSource)dialog.OriginalImage.Source).SequenceEqual(original)
                    && ReadPixels((BitmapSource)dialog.EditedImage.Source).SequenceEqual(ReadPixels(PhotoService.Correct(preview, edits).ToBitmap(90)))
                    && dialog.AiImage.Source is BitmapSource balanced && ReadPixels(balanced).SequenceEqual(generated.Pixels)
                    && dialog.SaveButton.IsEnabled && !File.Exists(saved), "The three previews, upload, or approval boundary were incorrect.");
                Check(!dialog.SaveNextButton.IsVisible, "A standalone photo offered to advance a nonexistent queue.");
                var saving = dialog.SaveAsync(openCopy: true);
                Check(!dialog.WaitingProgress.IsVisible && !dialog.WaitingProgress.IsIndeterminate, "Saving a local copy showed the AI waiting indicator.");
                await saving;
                var output = PhotoService.Load(saved, false);
                Check(output.Width == generated.Width && output.Height == generated.Height && output.Pixels.SequenceEqual(generated.Pixels)
                    && File.ReadAllBytes(source).SequenceEqual(originalBytes) && editor.ActivityLog.Entries[0].Path == saved,
                    "The approved PNG, source, or activity record was incorrect.");
                void CheckOpenedCopy(string expected)
                {
                    owner.UpdateLayout();
                    Check(!dialog.IsVisible && editor.FolderPath == outputs && editor.SourcePath == expected
                        && owner.MediaRibbon.SelectedItem is MediaItem tile && tile.Path == expected
                        && editor.MediaItems[editor.SelectedMediaIndex] == tile && ReadPixels(editor.Preview!).SequenceEqual(generated.Pixels),
                        "Save did not close the dialog, select the published file in the ribbon, and display it as saved.");
                }
                CheckOpenedCopy(saved);
                byte[] previousCopy = File.ReadAllBytes(saved);
                string nextPhoto = CreateFixture(Path.Combine(folder, "starfish.png"), 40, 30);
                await editor.OpenFolderAsync(folder, source);
                var sourceTile = editor.MediaItems.Single(item => item.Path == source);
                Check(sourceTile.HasAiVersions && sourceTile.AiVersions.SequenceEqual([saved]), "Reopening the source folder lost its saved-version badge.");
                editor.ShowVideos = false;
                dialog = new AiPhotoWindow(editor, store, new LlmConnectionService(client)) { Owner = owner };
                dialog.Show();
                dialog.TemplatePath = Path.Combine(TemporaryDirectory, "my-photo-prompt.md");
                dialog.ReloadButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(dialog.PromptText.Text.Contains("Changed outside SeaClear"), "Reloading the prompt retained old text.");
                string goodReply = reply;
                reply = """{"output":[{"type":"message","content":[{"type":"output_text","text":"try RGB gains"}]}]}""";
                await dialog.RequestAsync();
                Check(!dialog.SaveButton.IsEnabled && dialog.AiImage.Source is null && editor.SourcePath == source,
                    "A rejected response changed the selected photo or left a stale result available to save.");
                reply = goodReply;
                await dialog.RequestAsync();
                var displayedResult = dialog.AiImage.Source;
                reply = """{"output":[]}""";
                await dialog.RequestAsync();
                Check(ReferenceEquals(displayedResult, dialog.AiImage.Source) && dialog.SaveNextButton.IsEnabled
                    && dialog.StatusText.Text.Contains("previous AI result"),
                    "A failed retry discarded the last successful result.");
                Check(dialog.SaveNextButton.IsVisible, "A folder review did not offer Save & next.");
                await dialog.SaveAsync(openCopy: false);
                Check(!dialog.IsVisible && editor.SourcePath == nextPhoto && editor.FolderPath == folder && File.ReadAllBytes(saved).SequenceEqual(previousCopy)
                    && editor.ShowPhotos && !editor.ShowVideos && editor.MediaItems.Count == 2
                    && sourceTile.AiVersions.SequenceEqual([saved, Path.Combine(outputs, "reef.01.ai-corrected.png")])
                    && File.ReadAllBytes(source).SequenceEqual(originalBytes),
                    "Save & next changed the original, overwrote a version, or left the source queue.");
                reply = goodReply;
                dialog = new AiPhotoWindow(editor, store, new LlmConnectionService(client)) { Owner = owner };
                dialog.Show();
                await dialog.RequestAsync();
                Check(Equals(dialog.SaveNextButton.Content, "Save AI copy & finish"), "The last photo offered a nonexistent next photo.");
                await dialog.SaveAsync(openCopy: false);
                Check(!dialog.IsVisible && editor.SourcePath == nextPhoto && editor.MediaItems.Count == 2
                    && editor.MediaItems[editor.SelectedMediaIndex].HasAiVersions, "Finishing moved the last source or lost its version badge.");

                var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var late = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                int attempts = 0;
                using var waiting = new HttpClient(new LlmTestHandler(async (_, token) =>
                {
                    if (Interlocked.Increment(ref attempts) == 1)
                    {
                        entered.SetResult();
                        await late.Task.WaitAsync(TimeSpan.FromSeconds(10));
                        Check(token.IsCancellationRequested, "Cancel did not reach the photo provider.");
                        return LlmReply(goodReply);
                    }
                    await Task.Delay(Timeout.Infinite, token);
                    return LlmReply("{}");
                }));
                var canceled = new AiPhotoWindow(editor, store, new LlmConnectionService(waiting)) { Owner = owner };
                canceled.Show();
                Task pending = canceled.RequestAsync();
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
                Check(canceled.CancelButton.IsVisible && !canceled.RequestButton.IsVisible, "Cancel did not replace Send.");
                Check(canceled.WaitingProgress.IsVisible && canceled.WaitingProgress.IsIndeterminate, "No animated indicator while awaiting the provider.");
                canceled.CancelButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(!canceled.WaitingProgress.IsVisible && !canceled.WaitingProgress.IsIndeterminate, "Cancel did not stop the AI waiting indicator.");
                Check(canceled.IsVisible && canceled.RequestButton.IsEnabled && !canceled.SaveButton.IsEnabled, "Cancel did not allow a retry.");
                Task retry = canceled.RequestAsync();
                late.SetResult();
                await pending.WaitAsync(TimeSpan.FromSeconds(10));
                Check(canceled.WaitingProgress.IsVisible && canceled.WaitingProgress.IsIndeterminate, "A late reply stopped the retry's waiting indicator.");
                Check(canceled.CancelButton.IsVisible && !canceled.RequestButton.IsEnabled && canceled.AiImage.Source is null,
                    "A canceled reply overwrote the active retry.");
                var escape = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(canceled)!, 0, Key.Escape)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                canceled.RaiseEvent(escape);
                await retry.WaitAsync(TimeSpan.FromSeconds(10));
                Check(escape.Handled && canceled.IsVisible && canceled.StatusText.Text.Contains("canceled") && !canceled.SaveButton.IsEnabled,
                    "Escape did not cancel recoloring in place.");
                Task closing = canceled.RequestAsync();
                canceled.Close();
                await closing.WaitAsync(TimeSpan.FromSeconds(10));
                Check(canceled.AiImage.Source is null && editor.ActivityLog.SavedCount == 3, "Closing a pending request published a result.");

                string video = Path.Combine(TemporaryDirectory, "ai-balance-video.mp4");
                await RunVideoToolAsync("ffmpeg", ["-v", "error", "-f", "lavfi", "-i", "color=s=64x48:r=5:d=1", "-c:v", "libx264", video]);
                await editor.LoadAsync(video);
                Check(!owner.AiPhotoButton.IsEnabled && !editor.CanRebalancePhoto, "Video enabled the photo-only action.");
                Throws<InvalidOperationException>(() => new AiPhotoWindow(editor, store, new LlmConnectionService(client)));
            }
            finally { owner.Close(); }
        });

        await TestAsync("AI photo balance shows provider errors prominently and clears the alert during an explicit retry", async () =>
        {
            var store = new LlmConnectionStore(Path.Combine(TemporaryDirectory, "photo error banner", "config.json"));
            var settings = new LlmConnectionSettings { SelectedProvider = LlmProvider.Gemini };
            store.Save(settings with { Gemini = settings.Gemini with { AccessKey = "test-key" } });
            int calls = 0;
            var retryEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseRetry = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var png = Convert.ToBase64String(LlmConnectionService.CreateTestImage());
            using var client = new HttpClient(new LlmTestHandler(async (request, token) =>
            {
                if (++calls == 1)
                    return LlmReply("{}", System.Net.HttpStatusCode.BadRequest);
                retryEntered.TrySetResult();
                await releaseRetry.Task.WaitAsync(token);
                return LlmReply(JsonSerializer.Serialize(new { outputs = new[] { new { type = "image", data = png } } }));
            }));
            var owner = new MainWindow();
            await ShowLinkedRgbWindowAsync(owner);
            try
            {
                await owner.Editor.LoadAsync(CreateFixture("photo error.png", 120, 80));
                var dialog = new AiPhotoWindow(owner.Editor, store, new LlmConnectionService(client)) { Owner = owner };
                Task? retry = null;
                try
                {
                    dialog.Show();
                    dialog.Width = dialog.MinWidth;
                    dialog.Height = dialog.MinHeight;
                    await dialog.RequestAsync();
                    await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    dialog.UpdateLayout();
                    Check(dialog.StatusText.Text.Contains("Gemini") && dialog.StatusText.Text.Contains("HTTP 400")
                        && dialog.StatusHeading.IsVisible && dialog.StatusHeading.Text == "Error"
                        && dialog.StatusPanel.Background is SolidColorBrush errorBackground && errorBackground.Color.A > 0
                        && dialog.StatusPanel.BorderThickness.Left > 0
                        && System.Windows.Automation.AutomationProperties.GetLiveSetting(dialog.StatusText)
                            == System.Windows.Automation.AutomationLiveSetting.Assertive
                        && dialog.StatusPanel.TranslatePoint(new Point(0, dialog.StatusPanel.ActualHeight), dialog).Y
                            <= dialog.RequestButton.TranslatePoint(new Point(), dialog).Y
                        && dialog.RequestButton.TranslatePoint(new Point(0, dialog.RequestButton.ActualHeight), dialog).Y <= dialog.ActualHeight
                        && dialog.RequestButton.IsEnabled && !dialog.SaveButton.IsEnabled && dialog.AiImage.Source is null,
                        "A rejected image edit did not show a prominent, accessible error banner above reachable retry controls at minimum size.");
                    retry = dialog.RequestAsync();
                    await retryEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
                    await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    Check(!dialog.StatusHeading.IsVisible && dialog.StatusPanel.Background is SolidColorBrush background && background.Color.A == 0
                        && dialog.WaitingProgress.IsVisible,
                        "An old error alert remained active while retrying the image edit.");
                    releaseRetry.TrySetResult();
                    await retry.WaitAsync(TimeSpan.FromSeconds(10));
                    Check(dialog.SaveButton.IsEnabled && dialog.AiImage.Source is not null && !dialog.StatusHeading.IsVisible,
                        "A successful retry retained its error state or did not produce a savable image.");
                }
                finally
                {
                    releaseRetry.TrySetResult();
                    dialog.Close();
                    if (retry is not null)
                        await retry.WaitAsync(TimeSpan.FromSeconds(10));
                }
            }
            finally { owner.Close(); }
        });

        await TestAsync("AI photo balance retries a rejected photo with the displayed model and follows saved default changes", async () =>
        {
            var store = new LlmConnectionStore(Path.Combine(TemporaryDirectory, "photo retry", "config.json"));
            var config = new LlmConnectionSettings
            {
                OpenAI = new("https://first.example.test/responses", "first-model", "first-key", true),
                Gemini = new("https://second.example.test/interactions", "gemini-chat", "second-key", true)
            };
            store.Save(config);
            var calls = new List<(string Host, string Model)>();
            var png = Convert.ToBase64String(LlmConnectionService.CreateTestImage());
            using var client = new HttpClient(new LlmTestHandler(async (request, ct) =>
            {
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
                calls.Add((request.RequestUri!.Host, body.RootElement.GetProperty("model").GetString()!));
                return request.RequestUri.Host == "first.example.test"
                    ? LlmReply("{}", System.Net.HttpStatusCode.Forbidden)
                    : LlmReply(JsonSerializer.Serialize(new { outputs = new[] { new { type = "image", data = png } } }));
            }));
            var owner = new MainWindow();
            await ShowLinkedRgbWindowAsync(owner);
            try
            {
                await owner.Editor.LoadAsync(CreateFixture("retry reef.png", 120, 80));
                var dialog = new AiPhotoWindow(owner.Editor, store, new LlmConnectionService(client)) { Owner = owner };
                dialog.Show();
                dialog.WaterInput.Text = "Overcast";
                string prompt = dialog.PromptText.Text;
                await dialog.RequestAsync();
                Check(dialog.StatusText.Text.Contains("403") && dialog.RequestButton.IsEnabled && dialog.ProviderPicker.IsEnabled,
                    "A provider rejection prevented an explicit retry.");
                dialog.ProviderPicker.SelectedIndex = 1;
                Check(dialog.Disclosure.Text.Contains("Gemini (gemini-nano-banana-2.1)") && calls.Count == 1
                    && store.Load().SelectedProvider == LlmProvider.OpenAI && dialog.PromptText.Text == prompt,
                    "Choosing a provider sent the photo, changed the default, or did not show the effective image model.");
                await dialog.RequestAsync();
                Check(calls.SequenceEqual([("first.example.test", "first-model"), ("second.example.test", "gemini-nano-banana-2.1")])
                    && dialog.SaveButton.IsEnabled, "The retry did not use the displayed model and return a savable image.");

                store.Save(config with { SelectedProvider = LlmProvider.Claude });
                Check(!dialog.RequestButton.IsEnabled && dialog.Disclosure.Text.Contains("Claude"),
                    "An unsupported new default did not disable sending.");
                store.Save(config with
                {
                    SelectedProvider = LlmProvider.Gemini,
                    Gemini = config.Gemini with { Model = "gemini-image-test" }
                });
                Check(dialog.RequestButton.IsEnabled && dialog.Disclosure.Text.Contains("Gemini (gemini-image-test)")
                    && calls.Count == 2 && dialog.PromptText.Text == prompt, "Saving a working default did not re-enable Send for the same photo.");
                await dialog.RequestAsync();
                Check(calls.Count == 3 && calls[^1] == ("second.example.test", "gemini-image-test") && dialog.SaveButton.IsEnabled,
                    "The request kept the old provider or used the old model after Configure.");
                dialog.Close();
            }
            finally { owner.Close(); }
        });
    }
}
