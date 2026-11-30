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

        await TestAsync("YouTube OAuth sign-in verifies PKCE and state over loopback and loads channel title", async () =>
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

            var signedIn = await service.SignInAsync(
                new YouTubeConnectionSettings("demo-client-id", "demo-client-secret", DefaultPrivacy: YouTubePrivacy.Unlisted),
                default);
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

        await TestAsync("YouTube background queue uploads multiple videos even after closing the window, marks Activity uploaded, and exposes Save-dialog option", async () =>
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
            int uploadCounter = 0;
            var sessionUri = new Uri("https://upload.example.test/resumable/ui-session");
            using var apiClient = new HttpClient(new LlmTestHandler(async (request, token) =>
            {
                if (request.RequestUri == new Uri(YouTubeUploadService.TokenEndpoint))
                    return LlmReply("""{"access_token":"ui-access-token"}""");
                if (request.RequestUri == new Uri(YouTubeUploadService.ResumableUploadEndpoint))
                {
                    using var doc = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                    uploadTitles.Add(doc.RootElement.GetProperty("snippet").GetProperty("title").GetString() ?? "");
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
                    && ytWindow.AccountPanel.Visibility == Visibility.Collapsed
                    && ytWindow.AccountStatusText.Text.Contains("My Dive Channel", StringComparison.Ordinal)
                    && ytWindow.QueueButton.IsEnabled
                    && ytWindow.QueueAllButton.Content.ToString() == "Queue all remaining (2)",
                    "YouTube uploads dialog did not pre-fill trip defaults, hide account setup when signed in, or count remaining videos.");

                // Queue all remaining videos, close the dialog immediately, and verify background uploads still complete.
                ytWindow.QueueAllButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(window.Editor.YouTubeQueue.ActiveCount == 2 && window.Editor.YouTubeQueue.HasActiveUploads,
                    "Queue all remaining did not enqueue both session videos.");
                ytWindow.Close();
                gate.SetResult();
                await window.Editor.YouTubeQueue.Completion;

                Check(window.Editor.YouTubeQueue.ActiveCount == 0
                    && window.Editor.YouTubeQueue.UploadedCount == 2
                    && uploadTitles.Count == 2
                    && entry1.IsUploadedToYouTube && entry1.YouTubeActionLabel == "YouTube ✓"
                    && entry2.IsUploadedToYouTube && entry2.YouTubeActionLabel == "YouTube ✓",
                    $"Closing YouTube window interrupted background uploads or failed to mark Activity uploaded: active={window.Editor.YouTubeQueue.ActiveCount}, uploaded={window.Editor.YouTubeQueue.UploadedCount}");
                activity.Close();
            }
            finally
            {
                gate.TrySetResult();
                window.Close();
            }
        });

        await TestAsync("Keep & YouTube queues unedited video, Undo cancels its upload safely, and exit warns while uploads are active", async () =>
        {
            string folder = Path.Combine(TemporaryDirectory, "yt-keep-original-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            string videoPath = Path.Combine(folder, "dive-unedited.mp4");
            await RunVideoToolAsync("ffmpeg",
                ["-v", "error", "-f", "lavfi", "-i", "color=c=#186090:s=160x90:r=10:d=0.5", "-pix_fmt", "yuv420p", videoPath]);
            string photoPath = Path.Combine(folder, "reef.png");
            File.Copy(CreateFixture("yt-keep-photo.png", 32, 24), photoPath);

            var store = new LlmConnectionStore(Path.Combine(TemporaryDirectory, "yt keep config", "config.json"));
            store.SaveYouTube(new YouTubeConnectionSettings("demo-client", "demo-secret", "demo-refresh", "Dive Channel",
                YouTubePrivacy.Unlisted, "Unedited clip", "scuba"));

            var blockUpload = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var apiClient = new HttpClient(new LlmTestHandler(async (request, token) =>
            {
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

                // Select video -> Keep & YouTube is visible; clicking moves to Unchanged and queues upload.
                await window.Editor.SelectMediaAsync(window.Editor.MediaItems.IndexOf(
                    window.Editor.MediaItems.Single(item => item.IsVideo)));
                await WaitForPreview(window.Editor);
                window.UpdateLayout();
                Check(window.Editor.IsVideo && keepYouTubeButton.Visibility == Visibility.Visible,
                    "Keep & YouTube button was not visible for a video.");

                await window.Editor.ReviewAsync(ReviewAction.KeepAsIs, queueForYouTube: true);
                string unchangedPath = Path.Combine(folder, "Unchanged", "dive-unedited.mp4");
                Check(File.Exists(unchangedPath) && !File.Exists(videoPath)
                    && window.Editor.YouTubeQueue.HasActiveUploads && window.Editor.YouTubeQueue.ActiveCount == 1,
                    "Keep & YouTube did not move the unedited video to Unchanged and enqueue it.");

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
