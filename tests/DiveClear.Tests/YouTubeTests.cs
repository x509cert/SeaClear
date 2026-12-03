using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using DiveClear.App;

namespace DiveClear.Tests;

internal static partial class Program
{
    private static async Task RunYouTubeTests()
    {
        Test("YouTube credentials encrypt and round-trip alongside LLM profiles without overwriting each other", () =>
        {
            var store = new LlmConnectionStore(Path.Combine(TemporaryDirectory, "youtube config", "config.json"));
            var initial = new LlmConnectionSettings
            {
                SelectedProvider = LlmProvider.Claude,
                OpenAI = new("https://openai.example.test/responses", "gpt-6-luna", "demo-openai-key", true),
                Claude = new("https://claude.example.test/messages", "claude-open-5-5", "demo-claude-key", true)
            };
            store.Save(initial);

            var youtube = new YouTubeConnectionSettings(
                ClientId: "123456-test.apps.googleusercontent.com",
                ClientSecret: "demo-yt-client-secret",
                RefreshToken: "demo-yt-refresh-token",
                ChannelTitle: "SeaClear Diving",
                DefaultPrivacy: YouTubePrivacy.Private,
                DefaultDescription: "Filmed in Cozumel\nColor corrected with SeaClear",
                DefaultTags: "scuba, underwater, cozumel");
            store.SaveYouTube(youtube);

            string json = File.ReadAllText(store.FilePath);
            Check(!json.Contains("demo-yt-client-secret", StringComparison.Ordinal)
                && !json.Contains("demo-yt-refresh-token", StringComparison.Ordinal)
                && json.Contains("EncryptedClientSecret", StringComparison.Ordinal)
                && json.Contains("EncryptedRefreshToken", StringComparison.Ordinal),
                "YouTube secrets were stored in plaintext in config.json.");

            var loaded = store.Load();
            Check(loaded.SelectedProvider == LlmProvider.Claude
                && loaded.OpenAI.AccessKey == "demo-openai-key"
                && loaded.Claude.AccessKey == "demo-claude-key"
                && loaded.YouTube == youtube
                && loaded.YouTube.IsSignedIn
                && loaded.YouTube.DefaultDescription.Contains("Cozumel", StringComparison.Ordinal)
                && loaded.YouTube.DefaultTags == "scuba, underwater, cozumel",
                "Saving YouTube credentials lost LLM profiles or failed to round-trip YouTube settings and trip defaults.");

            // Legacy config without a YouTube section still loads cleanly with defaults.
            var legacy = System.Text.Json.Nodes.JsonNode.Parse(json)!;
            ((System.Text.Json.Nodes.JsonObject)legacy).Remove("YouTube");
            File.WriteAllText(store.FilePath, legacy.ToJsonString());
            var loadedLegacy = store.Load();
            Check(!loadedLegacy.YouTube.IsSignedIn && loadedLegacy.YouTube.DefaultPrivacy == YouTubePrivacy.Unlisted,
                "Legacy config without YouTube section did not default cleanly.");

            Check(YouTubeUploadWindow.FormatBytes(512) == "512 B"
                && YouTubeUploadWindow.FormatBytes(1536) == "1.5 KB"
                && YouTubeUploadWindow.FormatBytes(240L * 1024 * 1024) == "240.0 MB"
                && YouTubeUploadWindow.FormatBytes((long)(1.11 * 1024 * 1024 * 1024)) == "1.11 GB",
                $"Unexpected byte formatting: {YouTubeUploadWindow.FormatBytes(240L * 1024 * 1024)}");
        });

        Test("Configure separates YouTube settings from video details, preserves LLM edits, and refreshes an open queue", () =>
        {
            var store = new LlmConnectionStore(Path.Combine(TemporaryDirectory, "youtube tabs", "config.json"));
            var initial = new LlmConnectionSettings
            {
                OpenAI = new("https://openai.example.test/responses", "original-model", "demo-key"),
                YouTube = new("demo-client", "demo-secret", "demo-refresh", "Test channel",
                    DefaultDescription: "Original trip", AccountEmail: "diver@example.test")
            };
            store.Save(initial);
            string path = Path.Combine(TemporaryDirectory, "youtube-tabs.mp4");
            File.WriteAllBytes(path, [1, 2, 3]);
            int calls = 0;
            using var client = new HttpClient(new LlmTestHandler((_, _) =>
            {
                calls++;
                throw new InvalidOperationException("Saving configuration must not send requests.");
            }));
            using var editor = new EditorViewModel();
            editor.YouTubeQueue.Store = store;
            editor.YouTubeQueue.Service = new YouTubeUploadService(client);
            var draft = editor.YouTubeQueue.EnqueueWithDefaults(path);
            var queueWindow = new YouTubeUploadWindow(editor, path, store);
            var dialog = new LlmConnectionWindow(store, new LlmConnectionService(client), editor.YouTubeQueue.Service);
            try
            {
                queueWindow.Show();
                dialog.Show();
                dialog.YouTubeTab.IsSelected = true;
                dialog.UpdateLayout();
                Check(dialog.ClientIdText.Text == "demo-client" && dialog.ClientSecretBox.Password == "demo-secret"
                    && dialog.DefaultDescriptionText.Text == "Original trip" && dialog.SignOutButton.IsEnabled
                    && queueWindow.FindName("AccountPanel") is null && queueWindow.FindName("TripDefaultsExpander") is null
                    && !FindVisuals<PasswordBox>(queueWindow).Any(),
                    "YouTube configuration was not moved intact from the upload queue.");
                queueWindow.TitleText.Text = "Unsaved video title";
                queueWindow.DescriptionText.Text = "Unsaved video description";
                dialog.ModelText.Text = "unsaved-llm-model";
                dialog.DefaultDescriptionText.Text = "New trip";
                dialog.DefaultTagsText.Text = "scuba, reef";
                dialog.DefaultPrivacyChoice.SelectedItem = YouTubePrivacy.Private;
                dialog.SaveYouTubeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(store.Load().OpenAI == initial.OpenAI && store.Load().YouTube.RefreshToken == "demo-refresh"
                    && store.Load().YouTube.DefaultDescription == "New trip" && store.Load().YouTube.DefaultPrivacy == YouTubePrivacy.Private
                    && queueWindow.TitleText.Text == "Unsaved video title" && queueWindow.DescriptionText.Text == "Unsaved video description"
                    && draft.Metadata.Description == "Original trip" && calls == 0,
                    "Saving YouTube settings saved unrelated LLM edits, lost authorization, overwrote video details, or contacted an API.");
                dialog.LlmTab.IsSelected = true;
                dialog.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(store.Load().OpenAI.Model == "unsaved-llm-model" && store.Load().YouTube.DefaultTags == "scuba, reef",
                    "Saving LLM profiles overwrote the newly saved YouTube settings.");
                dialog.YouTubeTab.IsSelected = true;
                dialog.ClientSecretBox.Password = "replacement-secret";
                dialog.SaveYouTubeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var changed = store.Load().YouTube;
                Check(changed.ClientSecret == "replacement-secret" && changed.RefreshToken == ""
                    && changed.ChannelTitle == "" && changed.AccountEmail == "" && !queueWindow.QueueButton.IsEnabled
                    && queueWindow.AccountStatusText.Text.Contains("Configure > YouTube", StringComparison.Ordinal)
                    && queueWindow.SaveDetailsButton.IsEnabled && queueWindow.TitleText.Text == "Unsaved video title",
                    "Changing OAuth credentials retained the old account token, left uploads enabled, or lost draft edits.");
                store.SaveYouTube(changed with { RefreshToken = "new-refresh", ChannelTitle = "New channel" });
                Check(queueWindow.QueueButton.IsEnabled && queueWindow.AccountStatusText.Text.Contains("New channel", StringComparison.Ordinal),
                    "An open queue did not pick up newly authorized YouTube settings.");
                dialog.Close();
                var reopened = new LlmConnectionWindow(store, new LlmConnectionService(client));
                try
                {
                    reopened.Show();
                    reopened.YouTubeTab.IsSelected = true;
                    reopened.SignOutButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Check(!store.Load().YouTube.IsSignedIn && !queueWindow.QueueButton.IsEnabled
                        && store.Load().OpenAI.Model == "unsaved-llm-model" && calls == 0,
                        "Signing out failed to update the open queue or damaged saved LLM settings.");
                }
                finally { reopened.Close(); }
            }
            finally
            {
                dialog.Close();
                queueWindow.Close();
            }
        });

        await TestAsync("Configure cancels YouTube sign-in explicitly and when closed without saving", async () =>
        {
            var store = new LlmConnectionStore(Path.Combine(TemporaryDirectory, "youtube tab cancel", "config.json"));
            var original = new YouTubeConnectionSettings("demo-client", "demo-secret");
            store.SaveYouTube(original);
            int browsers = 0;
            var service = new YouTubeUploadService(openBrowser: _ => browsers++);
            var dialog = new LlmConnectionWindow(store, new LlmConnectionService(), service);
            try
            {
                dialog.Show();
                dialog.YouTubeTab.IsSelected = true;
                dialog.SignInButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(browsers == 1 && dialog.CancelSignInButton.IsEnabled && !dialog.CredentialFields.IsEnabled
                    && !dialog.TripDefaultFields.IsEnabled && !dialog.SaveYouTubeButton.IsEnabled,
                    "Sign-in did not start or left settings editable while authorization was pending.");
                dialog.CancelSignInButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await dialog.SignInTask;
                Check(dialog.SignInButton.IsEnabled && !dialog.CancelSignInButton.IsEnabled
                    && dialog.AccountMessageText.Text.Contains("canceled", StringComparison.Ordinal)
                    && store.Load().YouTube == original, "Cancel sign-in failed to restore controls or saved partial authorization.");
                dialog.SignInButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                dialog.Close();
                await dialog.SignInTask;
                Check(browsers == 2 && store.Load().YouTube == original,
                    "Closing Configure did not cancel its pending YouTube authorization without saving.");
            }
            finally { dialog.Close(); }
        });

        await TestAsync("Configure YouTube sign-in verifies PKCE and state over loopback and saves the channel", async () =>
        {
            string? expectedChallenge = null;
            using var callbackClient = new HttpClient();
            using var apiClient = new HttpClient(new LlmTestHandler(async (request, token) =>
            {
                if (request.RequestUri == new Uri(YouTubeUploadService.TokenEndpoint))
                {
                    string form = await request.Content!.ReadAsStringAsync(token);
                    var values = form.Split('&').Select(part => part.Split('=', 2))
                        .ToDictionary(pair => Uri.UnescapeDataString(pair[0]), pair => Uri.UnescapeDataString(pair[1]));
                    string computedChallenge = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(values["code_verifier"])))
                        .TrimEnd('=').Replace('+', '-').Replace('/', '_');
                    Check(values["grant_type"] == "authorization_code"
                        && values["code"] == "demo-auth-code"
                        && values["client_id"] == "demo-client-id"
                        && values["client_secret"] == "demo-client-secret"
                        && computedChallenge == expectedChallenge,
                        "Token exchange did not send valid PKCE verifier or OAuth parameters.");
                    return LlmReply("""{"access_token":"demo-access-token","refresh_token":"demo-refresh-token","expires_in":3600}""");
                }
                if (request.RequestUri == new Uri(YouTubeUploadService.ChannelsEndpoint))
                {
                    Check(request.Headers.Authorization?.Scheme == "Bearer"
                        && request.Headers.Authorization.Parameter == "demo-access-token",
                        "Channel lookup did not send bearer access token.");
                    return LlmReply("""{"items":[{"snippet":{"title":"Austin Scuba Clips"}}]}""");
                }
                if (request.RequestUri == new Uri(YouTubeUploadService.UserInfoEndpoint))
                {
                    Check(request.Headers.Authorization?.Scheme == "Bearer"
                        && request.Headers.Authorization.Parameter == "demo-access-token",
                        "Userinfo lookup did not send bearer access token.");
                    return LlmReply("""{"email":"diver@example.test"}""");
                }
                throw new InvalidOperationException($"Unexpected URI: {request.RequestUri}");
            }));

            var service = new YouTubeUploadService(apiClient, authUri =>
            {
                var query = authUri.Query.TrimStart('?').Split('&').Select(part => part.Split('=', 2))
                    .ToDictionary(pair => Uri.UnescapeDataString(pair[0]), pair => Uri.UnescapeDataString(pair[1]));
                Check(query["prompt"] == "select_account consent",
                    $"OAuth authorization URL did not request account selection and consent: '{query["prompt"]}'.");
                expectedChallenge = query["code_challenge"];
                string redirect = query["redirect_uri"];
                string state = query["state"];
                _ = Task.Run(async () =>
                {
                    // Simulate a browser favicon request before the actual callback.
                    var baseUri = new Uri(redirect);
                    using (await callbackClient.GetAsync(new Uri(baseUri, "/favicon.ico"))) { }
                    using var reply = await callbackClient.GetAsync($"{redirect}?code=demo-auth-code&state={Uri.EscapeDataString(state)}");
                    Check(reply.StatusCode == HttpStatusCode.OK, "Loopback OAuth callback did not return 200 OK.");
                });
            });

            var store = new LlmConnectionStore(Path.Combine(TemporaryDirectory, "youtube tab signin", "config.json"));
            var dialog = new LlmConnectionWindow(store, new LlmConnectionService(apiClient), service);
            try
            {
                dialog.Show();
                dialog.YouTubeTab.IsSelected = true;
                dialog.ClientIdText.Text = "demo-client-id";
                dialog.ClientSecretBox.Password = "demo-client-secret";
                dialog.SignInButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await dialog.SignInTask;
                Check(dialog.SignOutButton.IsEnabled
                    && dialog.AccountStatusText.Text.Contains("Austin Scuba Clips", StringComparison.Ordinal),
                    "Configure did not display the signed-in YouTube account.");
            }
            finally { dialog.Close(); }
            var signedIn = store.Load().YouTube;
            Check(signedIn.IsSignedIn
                && signedIn.RefreshToken == "demo-refresh-token"
                && signedIn.ChannelTitle == "Austin Scuba Clips"
                && signedIn.AccountEmail == "diver@example.test"
                && signedIn.AccountLabel == "Austin Scuba Clips (diver@example.test)"
                && signedIn.DefaultPrivacy == YouTubePrivacy.Unlisted,
                $"Sign-in returned unexpected settings: {signedIn}");

            // Mismatched state is rejected without calling Google's token endpoint.
            var rejectService = new YouTubeUploadService(apiClient, authUri =>
            {
                var query = authUri.Query.TrimStart('?').Split('&').Select(part => part.Split('=', 2))
                    .ToDictionary(pair => Uri.UnescapeDataString(pair[0]), pair => Uri.UnescapeDataString(pair[1]));
                string redirect = query["redirect_uri"];
                _ = Task.Run(async () =>
                {
                    using var reply = await callbackClient.GetAsync($"{redirect}?code=demo-auth-code&state=wrong-state");
                });
            });
            await ThrowsAsync<InvalidDataException>(() => rejectService.SignInAsync(
                new YouTubeConnectionSettings("demo-client-id", "demo-client-secret"), default));
        });

        await TestAsync("YouTube resumable upload streams multi-chunk video, reports progress, and redacts secrets on error", async () =>
        {
            string videoPath = Path.Combine(TemporaryDirectory, "youtube-upload-test.mp4");
            byte[] payload = Enumerable.Range(0, 150).Select(i => (byte)((i * 37) & 0xFF)).ToArray();
            await File.WriteAllBytesAsync(videoPath, payload);

            var received = new MemoryStream();
            int chunkCalls = 0;
            var sessionUri = new Uri("https://upload.example.test/resumable/session-1");
            using var apiClient = new HttpClient(new LlmTestHandler(async (request, token) =>
            {
                if (request.RequestUri == new Uri(YouTubeUploadService.TokenEndpoint))
                {
                    string form = await request.Content!.ReadAsStringAsync(token);
                    Check(form.Contains("grant_type=refresh_token", StringComparison.Ordinal)
                        && form.Contains("refresh_token=demo-refresh-token", StringComparison.Ordinal),
                        "Upload did not refresh the stored token.");
                    return LlmReply("""{"access_token":"fresh-access-token","expires_in":3600}""");
                }
                if (request.RequestUri == new Uri(YouTubeUploadService.ResumableUploadEndpoint))
                {
                    Check(request.Method == HttpMethod.Post
                        && request.Headers.Authorization?.Parameter == "fresh-access-token"
                        && request.Headers.GetValues("X-Upload-Content-Length").Single() == "150"
                        && request.Headers.GetValues("X-Upload-Content-Type").Single() == "video/mp4",
                        "Resumable upload initiation headers were wrong.");
                    using var meta = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                    Check(meta.RootElement.GetProperty("snippet").GetProperty("title").GetString() == "Cozumel Drift Dive"
                        && meta.RootElement.GetProperty("status").GetProperty("privacyStatus").GetString() == "unlisted"
                        && !meta.RootElement.GetProperty("status").GetProperty("selfDeclaredMadeForKids").GetBoolean(),
                        "Resumable upload JSON metadata did not match.");
                    var started = new HttpResponseMessage(HttpStatusCode.OK);
                    started.Headers.Location = sessionUri;
                    return started;
                }
                if (request.RequestUri == sessionUri)
                {
                    chunkCalls++;
                    byte[] chunk = await request.Content!.ReadAsByteArrayAsync(token);
                    received.Write(chunk, 0, chunk.Length);
                    if (received.Length < payload.Length)
                        return new HttpResponseMessage((HttpStatusCode)308);
                    return LlmReply("""{"id":"abc123XYZ","status":{"privacyStatus":"private"}}""");
                }
                throw new InvalidOperationException($"Unexpected URI: {request.RequestUri}");
            }));

            var progressEvents = new List<YouTubeUploadProgress>();
            var service = new YouTubeUploadService(apiClient, chunkSize: 64);
            var creds = new YouTubeConnectionSettings("demo-client-id", "demo-client-secret", "demo-refresh-token", "Dive Channel",
                AccountEmail: "diver@example.test");
            var result = await service.UploadAsync(
                creds,
                videoPath,
                new YouTubeUploadMetadata("Cozumel Drift Dive", "Wall dive at 75 ft", ["scuba", "cozumel"], YouTubePrivacy.Unlisted),
                new SyncProgress<YouTubeUploadProgress>(progressEvents.Add),
                default);

            Check(chunkCalls == 3 && received.ToArray().SequenceEqual(payload)
                && result.VideoId == "abc123XYZ"
                && result.WatchUrl == "https://youtu.be/abc123XYZ"
                && result.OpenWatchUrl == "https://www.youtube.com/watch?v=abc123XYZ&authuser=diver%40example.test"
                && result.StudioUrl == "https://studio.youtube.com/video/abc123XYZ/edit?authuser=diver%40example.test"
                && result.EffectivePrivacy == "private"
                && progressEvents.First().BytesSent == 0 && progressEvents.Last().BytesSent == 150,
                "Multi-chunk upload did not stream exact bytes, report progress, or build authuser-scoped Studio/watch URLs.");

            // API error redacts secrets and handles invalid_grant cleanly.
            using var revokedClient = new HttpClient(new LlmTestHandler((_, _) =>
                Task.FromResult(LlmReply("""{"error":"invalid_grant","error_description":"Token demo-refresh-token expired"}""", HttpStatusCode.BadRequest))));
            bool revokedFailed = false;
            try
            {
                await new YouTubeUploadService(revokedClient).UploadAsync(
                    creds, videoPath, new YouTubeUploadMetadata("Title", "", [], YouTubePrivacy.Private), null, default);
            }
            catch (InvalidOperationException ex)
            {
                revokedFailed = true;
                Check(ex.Message.Contains("Sign in with Google", StringComparison.Ordinal)
                    && !ex.Message.Contains("demo-refresh-token", StringComparison.Ordinal)
                    && !ex.Message.Contains("demo-client-secret", StringComparison.Ordinal),
                    $"Revoked token error was unclear or leaked secrets: {ex.Message}");
            }
            Check(revokedFailed, "Revoked refresh token did not fail.");
        });

        await TestAsync("YouTube drafts wait for individual metadata approval, retain saved details, and upload in the background only when requested", async () =>
        {
            string photoPath = CreateFixture("yt-activity-photo.png", 32, 24);
            string videoPath1 = Path.Combine(TemporaryDirectory, "yt-workflow-clip-1.mp4");
            string videoPath2 = Path.Combine(TemporaryDirectory, "yt-workflow-clip-2.mp4");
            await File.WriteAllBytesAsync(videoPath1, new byte[96]);
            await File.WriteAllBytesAsync(videoPath2, new byte[120]);

            var store = new LlmConnectionStore(Path.Combine(TemporaryDirectory, "yt ui", "config.json"));
            store.SaveYouTube(new YouTubeConnectionSettings(
                "demo-client", "demo-secret", "demo-refresh", "My Dive Channel",
                YouTubePrivacy.Unlisted, "Cozumel trip", "scuba, cozumel"));

            var uploadTitles = new List<string>();
            var uploadedMetadata = new List<JsonElement>();
            int requestCount = 0;
            int uploadCounter = 0;
            var sessionUri = new Uri("https://upload.example.test/resumable/ui-session");
            using var apiClient = new HttpClient(new LlmTestHandler(async (request, token) =>
            {
                requestCount++;
                if (request.RequestUri == new Uri(YouTubeUploadService.TokenEndpoint))
                    return LlmReply("""{"access_token":"ui-access-token"}""");
                if (request.RequestUri == new Uri(YouTubeUploadService.ResumableUploadEndpoint))
                {
                    using var doc = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                    uploadTitles.Add(doc.RootElement.GetProperty("snippet").GetProperty("title").GetString() ?? "");
                    uploadedMetadata.Add(doc.RootElement.Clone());
                    var started = new HttpResponseMessage(HttpStatusCode.OK);
                    started.Headers.Location = sessionUri;
                    return started;
                }
                int id = Interlocked.Increment(ref uploadCounter);
                return LlmReply($"{{\"id\":\"uiVid{id}\",\"status\":{{\"privacyStatus\":\"unlisted\"}}}}");
            }));

            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var window = new MainWindow
            {
                ConnectionStore = store,
                YouTubeService = new YouTubeUploadService(apiClient, chunkSize: 128)
            };
            window.Editor.YouTubeQueue.UploadGate = gate.Task;
            var clipboardCopies = new List<string>();
            window.Editor.YouTubeQueue.ClipboardWriter = clipboardCopies.Add;
            try
            {
                window.Show();
                var postButton = (Button)window.FindName("PostToYouTubeButton");
                Check(!window.Editor.ShowYouTubeBarButton && postButton.Visibility == Visibility.Collapsed,
                    "Post to YouTube was visible before any video was exported or kept.");

                // Photo exports do not activate Post to YouTube.
                window.Editor.ActivityLog.Record(FileActivityKind.SavedEdit, photoPath);
                window.UpdateLayout();
                Check(!window.Editor.ShowYouTubeBarButton && postButton.Visibility == Visibility.Collapsed,
                    "A photo export should not enable Post to YouTube.");

                // Keeping an original video and saving an edited video activate Post to YouTube.
                var entry1 = window.Editor.ActivityLog.Record(FileActivityKind.KeptUnchanged, videoPath1);
                var entry2 = window.Editor.ActivityLog.Record(FileActivityKind.SavedEdit, videoPath2);
                window.UpdateLayout();
                Check(window.Editor.ShowYouTubeBarButton && postButton.Visibility == Visibility.Visible,
                    "Exported and kept videos did not make Post to YouTube visible.");

                // Save-edited dialog shows the YouTube queue checkbox enabled for videos when signed in, disabled when signed out.
                var signedInSaveDialog = new ExportNameWindow(videoPath1, null, VideoExportFormat.H264, youTubeSignedIn: true, youTubeChannel: "My Dive Channel");
                var signedOutSaveDialog = new ExportNameWindow(videoPath1, null, VideoExportFormat.H264, youTubeSignedIn: false);
                var photoSaveDialog = new ExportNameWindow(photoPath, null, null, youTubeSignedIn: true);
                Check(signedInSaveDialog.QueueYouTubeChoice.Visibility == Visibility.Visible && signedInSaveDialog.QueueYouTubeChoice.IsEnabled
                    && signedOutSaveDialog.QueueYouTubeChoice.Visibility == Visibility.Visible && !signedOutSaveDialog.QueueYouTubeChoice.IsEnabled
                    && photoSaveDialog.QueueYouTubeChoice.Visibility == Visibility.Collapsed,
                    "ExportNameWindow did not scope or enable the YouTube queue checkbox properly.");
                Check(AutomationProperties.GetName(signedInSaveDialog.QueueYouTubeChoice) == "Add to YouTube queue after export"
                    && signedInSaveDialog.FindName("YouTubeQueueBadge") is Border badge
                    && badge.Child is System.Windows.Shapes.Path { Data: not null },
                    "The YouTube queue choice did not have an accessible label and play badge.");

                // Open the Activity window and verify it is wide enough that all action buttons stay on one row.
                window.ToggleFileActivity();
                var activity = window.ActivityWindow!;
                activity.UpdateLayout();
                Check(activity.ActualWidth >= 800, $"FileActivityWindow was too narrow: {activity.ActualWidth}.");
                var activityPostButtons = FindVisuals<Button>(activity)
                    .Where(button => AutomationProperties.GetAutomationId(button) == "ActivityPostToYouTube")
                    .ToArray();
                Check(activityPostButtons.Count(button => button.IsVisible && button.IsEnabled) == 2,
                    "Activity window did not show enabled Post to YouTube buttons for both videos.");
                var firstPostBtn = activityPostButtons[0];
                var buttonRow = (StackPanel)System.Windows.Media.VisualTreeHelper.GetParent(firstPostBtn);
                double rowTop = firstPostBtn.TranslatePoint(new Point(), activity).Y;
                Check(buttonRow.Children.OfType<Button>().Where(b => b.IsVisible)
                    .All(b => Math.Abs(b.TranslatePoint(new Point(), activity).Y - rowTop) < 1),
                    "FileActivityWindow wrapped action buttons onto a second line.");

                postButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(window.YouTubeWindow is not null, "Post to YouTube button did not open the YouTube uploads dialog.");
                var ytWindow = window.YouTubeWindow!;
                Check(ytWindow.IsVisible && ytWindow.SelectedVideoPath == Path.GetFullPath(videoPath2)
                    && ytWindow.TitleText.Text == "yt-workflow-clip-2"
                    && ytWindow.DescriptionText.Text == "Cozumel trip"
                    && ytWindow.TagsText.Text == "scuba, cozumel"
                    && ytWindow.FindName("AccountPanel") is null
                    && ytWindow.AccountStatusText.Text.Contains("My Dive Channel", StringComparison.Ordinal)
                    && ytWindow.QueueButton.IsEnabled
                    && ytWindow.FindName("QueueAllButton") is null,
                    "YouTube uploads dialog did not pre-fill trip defaults, exclude account setup, or omit Queue all remaining.");

                // Staging drafts for both videos creates local drafts without starting uploads.
                var queue = window.Editor.YouTubeQueue;
                var secondDraft = queue.EnqueueWithDefaults(videoPath1);
                var firstDraft = queue.EnqueueWithDefaults(videoPath2);
                Check(queue.DraftCount == 2 && queue.ActiveCount == 0 && !queue.HasActiveUploads
                    && queue.Completion.IsCompleted && requestCount == 0 && clipboardCopies.Count == 0,
                    "Staging drafts started an upload instead of keeping local drafts.");
                ytWindow.UpdateLayout();
                Check(!FindVisuals<Button>(ytWindow).Any(button =>
                    AutomationProperties.GetAutomationId(button) is "YouTubeEditDetails" or "YouTubeQueueAll"),
                    "Removed Edit details or Queue all remaining buttons were still present in the YouTube queue dialog.");
                ytWindow.SelectVideo(firstDraft.VideoPath);
                Check(ytWindow.SelectedVideoPath == firstDraft.VideoPath, "Selecting the queued video did not load it in the form.");
                ytWindow.TitleText.Text = "Reviewed reef dive";
                ytWindow.DescriptionText.Text = "My completed video description";
                ytWindow.TagsText.Text = "reef, fish, reef";
                ytWindow.PrivacyChoice.SelectedItem = YouTubePrivacy.Private;
                ytWindow.MadeForKidsChoice.IsChecked = true;
                ytWindow.SaveDetailsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(firstDraft.Title == "Reviewed reef dive" && firstDraft.IsDraft && requestCount == 0,
                    "Saving draft details started an upload or did not save the title.");
                // Refreshing session videos must not erase a partially edited form.
                ytWindow.DescriptionText.Text = "Unsaved description in progress";
                window.Editor.ActivityLog.Record(FileActivityKind.SavedEdit, photoPath);
                Check(ytWindow.DescriptionText.Text == "Unsaved description in progress",
                    "An Activity refresh discarded uncommitted video details.");
                ytWindow.Close();
                window.ShowYouTubeUpload(firstDraft.VideoPath);
                ytWindow = window.YouTubeWindow!;
                Check(ytWindow.TitleText.Text == "Reviewed reef dive"
                    && ytWindow.DescriptionText.Text == "My completed video description"
                    && ytWindow.TagsText.Text == "reef, fish"
                    && ytWindow.PrivacyChoice.SelectedItem is YouTubePrivacy.Private
                    && ytWindow.MadeForKidsChoice.IsChecked == true,
                    "Reopening a queued draft did not restore its individual saved metadata.");
                ytWindow.TitleText.Text = "";
                ytWindow.QueueButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(firstDraft.IsDraft && queue.ActiveCount == 0 && requestCount == 0,
                    "An invalid title was uploaded or approved.");
                ytWindow.TitleText.Text = "Reviewed reef dive";
                ytWindow.QueueButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(queue.ActiveCount == 1 && queue.DraftCount == 1 && !ytWindow.QueueButton.IsEnabled,
                    "Approving one video also approved another draft or allowed duplicate submission.");
                ytWindow.SelectVideo(secondDraft.VideoPath);
                ytWindow.TitleText.Text = "Reviewed second dive";
                ytWindow.QueueButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(queue.ActiveCount == 2 && queue.DraftCount == 0 && clipboardCopies.Count == 0,
                    "The second video could not be approved independently, or post details were copied before a URL existed.");
                ytWindow.Close();
                gate.SetResult();
                await window.Editor.YouTubeQueue.Completion;

                Check(window.Editor.YouTubeQueue.ActiveCount == 0
                    && window.Editor.YouTubeQueue.UploadedCount == 2
                    && uploadTitles.SequenceEqual(new[] { "Reviewed reef dive", "Reviewed second dive" })
                    && uploadedMetadata[0].GetProperty("snippet").GetProperty("description").GetString() == "My completed video description"
                    && uploadedMetadata[0].GetProperty("snippet").GetProperty("tags").EnumerateArray().Select(tag => tag.GetString())
                        .SequenceEqual(new[] { "reef", "fish" })
                    && uploadedMetadata[0].GetProperty("status").GetProperty("privacyStatus").GetString() == "private"
                    && uploadedMetadata[0].GetProperty("status").GetProperty("selfDeclaredMadeForKids").GetBoolean()
                    && entry1.IsUploadedToYouTube && entry1.YouTubeActionLabel == "YouTube ✓"
                    && entry2.IsUploadedToYouTube && entry2.YouTubeActionLabel == "YouTube ✓",
                    $"Closing YouTube window interrupted background uploads or failed to mark Activity uploaded: active={window.Editor.YouTubeQueue.ActiveCount}, uploaded={window.Editor.YouTubeQueue.UploadedCount}");
                string firstPost = $"Reviewed reef dive{Environment.NewLine}{Environment.NewLine}My completed video description{Environment.NewLine}{Environment.NewLine}https://youtu.be/uiVid1";
                string firstLinkAndDesc = $"My completed video description{Environment.NewLine}{Environment.NewLine}https://youtu.be/uiVid1";
                string secondPost = $"Reviewed second dive{Environment.NewLine}{Environment.NewLine}Cozumel trip{Environment.NewLine}{Environment.NewLine}https://youtu.be/uiVid2";
                Check(clipboardCopies.SequenceEqual(new[] { firstPost, secondPost })
                    && firstDraft.StatusText.Contains("Copied heading, link, and description", StringComparison.Ordinal)
                    && queue.StatusSummary.StartsWith("Copied heading, link, and description", StringComparison.Ordinal),
                    "Background uploads did not copy each approved post with its final URL and show a clipboard confirmation after closing the queue window.");
                window.ShowYouTubeUpload(firstDraft.VideoPath);
                ytWindow = window.YouTubeWindow!;
                ytWindow.TitleText.Text = "Different unsent title";
                ytWindow.UpdateLayout();
                FindVisuals<Button>(ytWindow).Single(button =>
                    AutomationProperties.GetAutomationId(button) == "YouTubeCopyLinkAndDescription" && ReferenceEquals(button.DataContext, firstDraft))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(clipboardCopies.Count == 3 && clipboardCopies[^1] == firstLinkAndDesc
                    && ytWindow.StatusText.Text == queue.ClipboardStatus
                    && ytWindow.StatusText.Text.Contains("link and description", StringComparison.Ordinal),
                    "Copy Link and Description did not copy the submitted description and URL without the heading.");
                FindVisuals<Button>(ytWindow).Single(button =>
                    AutomationProperties.GetAutomationId(button) == "YouTubeCopyHeadingLinkAndDescription" && ReferenceEquals(button.DataContext, firstDraft))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(clipboardCopies.Count == 4 && clipboardCopies[^1] == firstPost
                    && ytWindow.StatusText.Text == queue.ClipboardStatus
                    && ytWindow.StatusText.Text.Contains("heading, link, and description", StringComparison.Ordinal),
                    "Copy Heading, Link and Description did not use the submitted metadata or confirm the copy.");
                activity.Close();
            }
            finally
            {
                gate.TrySetResult();
                window.Close();
            }
        });

        await TestAsync("YouTube drafts deduplicate, cancel without retry approval, and let approved failed uploads retry", async () =>
        {
            string path = Path.Combine(TemporaryDirectory, "yt-draft-retry.mp4");
            await File.WriteAllBytesAsync(path, new byte[32]);
            var store = new LlmConnectionStore(Path.Combine(TemporaryDirectory, "yt retry config", "config.json"));
            store.SaveYouTube(new("demo-client", "demo-secret", "demo-refresh"));
            int tokenRequests = 0;
            using var client = new HttpClient(new LlmTestHandler((request, _) =>
            {
                if (request.RequestUri == new Uri(YouTubeUploadService.TokenEndpoint))
                {
                    if (++tokenRequests == 1)
                        return Task.FromResult(LlmReply("""{"error":"temporarily_unavailable"}""", HttpStatusCode.ServiceUnavailable));
                    return Task.FromResult(LlmReply("""{"access_token":"retry-token"}"""));
                }
                if (request.RequestUri == new Uri(YouTubeUploadService.ResumableUploadEndpoint))
                {
                    var started = new HttpResponseMessage(HttpStatusCode.OK);
                    started.Headers.Location = new Uri("https://upload.example.test/retry");
                    return Task.FromResult(started);
                }
                return Task.FromResult(LlmReply("""{"id":"retry1","status":{"privacyStatus":"private"}}"""));
            }));
            using var editor = new EditorViewModel();
            var queue = editor.YouTubeQueue;
            queue.Store = store;
            queue.Service = new YouTubeUploadService(client);
            int clipboardAttempts = 0;
            queue.ClipboardWriter = _ =>
            {
                clipboardAttempts++;
                throw new System.Runtime.InteropServices.ExternalException("Clipboard busy");
            };
            var draft = queue.EnqueueWithDefaults(path);
            Check(ReferenceEquals(draft, queue.EnqueueWithDefaults(path)) && queue.Jobs.Count == 1,
                "Queueing a video again duplicated its draft.");
            queue.CancelAll();
            queue.RetryJob(draft);
            Check(draft.State == YouTubeUploadJobState.Canceled && !draft.CanRetry && tokenRequests == 0,
                "Canceling an unapproved draft allowed Retry to start an upload.");
            queue.SaveDetails(draft, draft.Metadata with { Title = "Reviewed retry video" });
            Check(draft.IsDraft && tokenRequests == 0, "Editing a canceled draft started an upload.");
            queue.StartUpload(draft, draft.Metadata);
            await queue.Completion;
            Check(draft.State == YouTubeUploadJobState.Failed && draft.CanRetry && tokenRequests == 1 && clipboardAttempts == 0,
                "An approved failed upload did not offer Retry or changed the clipboard.");
            queue.RetryJob(draft);
            await queue.Completion;
            Check(draft.IsSucceeded && tokenRequests == 2 && queue.UploadedCount == 1 && clipboardAttempts == 1
                && draft.StatusText.Contains("Could not copy heading, link, and description", StringComparison.Ordinal)
                && queue.StatusSummary.Contains("Clipboard busy", StringComparison.Ordinal),
                "A busy clipboard hid the warning or changed a successful upload into a failed upload.");
            var copies = new List<string>();
            queue.ClipboardWriter = copies.Add;
            var dialog = new YouTubeUploadWindow(editor, path, store);
            try
            {
                dialog.Show();
                dialog.UpdateLayout();
                FindVisuals<Button>(dialog).Single(button =>
                    AutomationProperties.GetAutomationId(button) == "YouTubeCopyHeadingLinkAndDescription")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(copies.Single() == $"Reviewed retry video{Environment.NewLine}{Environment.NewLine}https://youtu.be/retry1"
                    && dialog.StatusText.Text.StartsWith("Copied heading, link, and description", StringComparison.Ordinal)
                    && tokenRequests == 2,
                    "Copy Heading, Link and Description did not recover from a busy clipboard without re-uploading the video.");
            }
            finally { dialog.Close(); }
        });

        await TestAsync("Background video saves add a YouTube draft without uploading and drafts do not trigger the upload exit warning", async () =>
        {
            string folder = Path.Combine(TemporaryDirectory, "yt-background-save");
            Directory.CreateDirectory(folder);
            string source = Path.Combine(folder, "clip.mp4");
            await RunVideoToolAsync("ffmpeg",
                ["-v", "error", "-f", "lavfi", "-i", "color=c=#186090:s=160x90:r=10:d=0.5", "-pix_fmt", "yuv420p", source]);
            var store = new LlmConnectionStore(Path.Combine(TemporaryDirectory, "yt background config", "config.json"));
            store.SaveYouTube(new("demo-client", "demo-secret", "demo-refresh"));
            int requests = 0, exitWarnings = 0;
            using var client = new HttpClient(new LlmTestHandler((_, _) =>
            {
                requests++;
                throw new InvalidOperationException("Drafts must not contact YouTube.");
            }));
            var window = new MainWindow { ConnectionStore = store, YouTubeService = new YouTubeUploadService(client) };
            try
            {
                window.Show();
                await window.Editor.LoadAsync(source);
                window.Editor.PausePlayback();
                await WaitForPreview(window.Editor);
                Check(await window.Editor.QueueBackgroundExportAsync(Path.Combine(folder, "Corrected", "clip.mp4"), queueForYouTube: true),
                    "The background video save did not start.");
                await window.Editor.BackgroundExportsCompleted;
                var draft = window.Editor.YouTubeQueue.Jobs.Single();
                Check(draft.IsDraft && File.Exists(draft.VideoPath) && !File.Exists(source) && requests == 0
                    && window.Editor.ActivityLog.Entries.Any(entry => entry.Path == draft.VideoPath && entry.Kind == FileActivityKind.SavedEdit),
                    "Saving a video uploaded it immediately or failed to stage its exported result.");
                window.ConfirmCancelYouTubeUploads = () => { exitWarnings++; return false; };
                window.Close();
                Check(!window.IsVisible && exitWarnings == 0 && requests == 0,
                    "A draft was treated as an active upload when closing SeaClear.");
            }
            finally
            {
                window.ConfirmCancelYouTubeUploads = null;
                if (window.IsVisible)
                    window.Close();
            }
        });

        await TestAsync("Keep & YouTube uses normal colors, requires configured credentials, and stages undoable drafts before approved uploads", async () =>
        {
            string folder = Path.Combine(TemporaryDirectory, "yt-keep-original-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            string videoPath = Path.Combine(folder, "dive-unedited.mp4");
            await RunVideoToolAsync("ffmpeg",
                ["-v", "error", "-f", "lavfi", "-i", "color=c=#186090:s=160x90:r=10:d=0.5", "-pix_fmt", "yuv420p", videoPath]);
            string photoPath = Path.Combine(folder, "reef.png");
            File.Copy(CreateFixture("yt-keep-photo.png", 32, 24), photoPath);

            var store = new LlmConnectionStore(Path.Combine(TemporaryDirectory, "yt keep config", "config.json"));
            var credentials = new YouTubeConnectionSettings("demo-client", "demo-secret", "demo-refresh", "Dive Channel",
                YouTubePrivacy.Unlisted, "Unedited clip", "scuba");
            store.SaveYouTube(new());

            var blockUpload = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int requestCount = 0;
            using var apiClient = new HttpClient(new LlmTestHandler(async (request, token) =>
            {
                requestCount++;
                if (request.RequestUri == new Uri(YouTubeUploadService.TokenEndpoint))
                {
                    await blockUpload.Task.WaitAsync(token);
                    return LlmReply("""{"access_token":"tok"}""");
                }
                return LlmReply("""{"id":"v1","status":{"privacyStatus":"unlisted"}}""");
            }));

            var window = new MainWindow
            {
                ConnectionStore = store,
                YouTubeService = new YouTubeUploadService(apiClient, chunkSize: 1024)
            };
            try
            {
                window.Show();
                await window.Editor.OpenFolderAsync(folder);
                await WaitForPreview(window.Editor);

                var keepYouTubeButton = (Button)window.FindName("KeepAsIsYouTubeButton");
                // Select photo first -> Keep & YouTube is hidden.
                if (window.Editor.IsVideo)
                    await window.Editor.SelectMediaAsync(1);
                await WaitForPreview(window.Editor);
                window.UpdateLayout();
                Check(!window.Editor.IsVideo && keepYouTubeButton.Visibility == Visibility.Collapsed,
                    "Keep & YouTube button was visible for a photo.");

                // Missing or incomplete OAuth credentials hide the action, even for videos.
                await window.Editor.SelectMediaAsync(window.Editor.MediaItems.IndexOf(
                    window.Editor.MediaItems.Single(item => item.IsVideo)));
                await WaitForPreview(window.Editor);
                window.UpdateLayout();
                Check(window.Editor.IsVideo && keepYouTubeButton.Visibility == Visibility.Collapsed,
                    "Keep & YouTube was visible without credentials.");
                store.SaveYouTube(new(ClientId: "demo-client"));
                Check(keepYouTubeButton.Visibility == Visibility.Collapsed, "An incomplete OAuth client showed Keep & YouTube.");
                store.SaveYouTube(credentials with { RefreshToken = "" });
                window.UpdateLayout();
                var keepButton = FindVisuals<Button>(window).Single(button =>
                    AutomationProperties.GetAutomationId(button) == "KeepAsIs");
                Check(keepYouTubeButton.Visibility == Visibility.Visible
                    && keepYouTubeButton.Foreground.ToString() == keepButton.Foreground.ToString()
                    && keepYouTubeButton.Background.ToString() == keepButton.Background.ToString(),
                    "Configured credentials did not show a normally colored Keep & YouTube button.");
                store.SaveYouTube(new());
                Check(keepYouTubeButton.Visibility == Visibility.Collapsed, "Removing credentials did not hide Keep & YouTube.");
                store.SaveYouTube(credentials);

                await window.Editor.ReviewAsync(ReviewAction.KeepAsIs, queueForYouTube: true);
                string unchangedPath = Path.Combine(folder, "Unchanged", "dive-unedited.mp4");
                Check(File.Exists(unchangedPath) && !File.Exists(videoPath)
                    && !window.Editor.YouTubeQueue.HasActiveUploads && window.Editor.YouTubeQueue.DraftCount == 1
                    && requestCount == 0,
                    "Keep & YouTube did not stage a local draft, or it started an upload.");

                // Undo must also cancel drafts, before any upload has ever been approved.
                await window.Editor.UndoReviewAsync();
                Check(File.Exists(videoPath) && !File.Exists(unchangedPath)
                    && window.Editor.YouTubeQueue.DraftCount == 0
                    && !window.Editor.YouTubeQueue.Jobs[0].CanRetry && requestCount == 0,
                    "Undo did not cancel the draft safely, or enabled an unreviewed Retry upload.");
                await window.Editor.ReviewAsync(ReviewAction.KeepAsIs, queueForYouTube: true);
                var approved = window.Editor.YouTubeQueue.Jobs[0];
                window.Editor.YouTubeQueue.StartUpload(approved, approved.Metadata with { Title = "Approved dive" });

                // Closing SeaClear while an upload is active prompts; declining keeps SeaClear and the upload alive.
                int promptCalls = 0;
                bool allowExit = false;
                window.ConfirmCancelYouTubeUploads = () =>
                {
                    promptCalls++;
                    return allowExit;
                };
                window.Close();
                await Task.Delay(30);
                Check(promptCalls == 1 && window.IsVisible && window.Editor.YouTubeQueue.HasActiveUploads,
                    "Declining the YouTube exit warning closed SeaClear or canceled the upload.");

                // Undo cancels the pending upload cleanly and restores the video to its original folder.
                await window.Editor.UndoReviewAsync();
                Check(File.Exists(videoPath) && !File.Exists(unchangedPath)
                    && !window.Editor.YouTubeQueue.HasActiveUploads
                    && window.Editor.YouTubeQueue.Jobs[0].State == YouTubeUploadJobState.Canceled,
                    "Undo did not cancel the pending YouTube upload and restore the unedited video.");

                // Re-queue to verify confirming exit cancels unfinished uploads and closes cleanly.
                await window.Editor.ReviewAsync(ReviewAction.KeepAsIs, queueForYouTube: true);
                approved = window.Editor.YouTubeQueue.Jobs[0];
                window.Editor.YouTubeQueue.StartUpload(approved, approved.Metadata);
                Check(window.Editor.YouTubeQueue.HasActiveUploads, "Re-queueing unedited video failed.");
                allowExit = true;
                window.Close();
                await WaitUntil(() => !window.IsVisible, "Confirming the YouTube exit warning did not close SeaClear.");
                Check(promptCalls == 2 && !window.Editor.YouTubeQueue.HasActiveUploads,
                    "Confirming exit did not cancel active YouTube uploads.");
            }
            finally
            {
                blockUpload.TrySetResult();
                if (window.IsVisible)
                {
                    window.ConfirmCancelYouTubeUploads = null;
                    window.Close();
                }
            }
        });
    }

    private sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
