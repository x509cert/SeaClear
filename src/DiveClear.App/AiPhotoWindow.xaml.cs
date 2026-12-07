using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using DiveClear.Core;

namespace DiveClear.App;

public partial class AiPhotoWindow : Window
{
    private readonly EditorViewModel editor;
    private readonly LlmConnectionService service;
    private readonly LlmConnectionStore store;
    private readonly ModelCatalogCache modelCatalog;
    private readonly PhotoFrame original;
    private readonly string path;
    private readonly long length;
    private readonly DateTime lastWrite;
    private readonly string unit;
    private sealed record ProviderOption(LlmProvider Provider, LlmConnectionProfile Profile, string Model, string? Problem, bool IsDefault)
    {
        public override string ToString() => $"{Provider}{(IsDefault ? " - default" : "")}";
    }

    private ProviderOption? Selected => ProviderPicker.SelectedItem as ProviderOption;
    private CancellationTokenSource? pending;
    private bool savingCopy;
    private CancellationTokenSource? catalogRequest;
    private bool settingModels, modelEdited;
    internal Task ModelUpdateTask { get; private set; } = Task.CompletedTask;
    private BitmapSource? approvedImage;
    private bool closed;

    internal AiPhotoWindow(EditorViewModel editor, LlmConnectionStore store, LlmConnectionService service)
    {
        if (!editor.CanRebalancePhoto || editor.OriginalFrame is not { } frame || editor.SourcePath is not { } source)
            throw new InvalidOperationException("Open a photo before using AI photo balance.");
        InitializeComponent();
        this.editor = editor;
        this.store = store;
        modelCatalog = new(store.FilePath);
        this.service = service;
        original = frame;
        path = source;
        SaveNextButton.Visibility = InSourceQueue ? Visibility.Visible : Visibility.Collapsed;
        if (NextSourcePhoto is null)
            SaveNextButton.Content = "Save AI copy & finish";
        var file = new FileInfo(source);
        length = file.Length;
        lastWrite = file.LastWriteTimeUtc;
        int rotation = editor.RotationDegrees;
        Title = $"SeaClear | AI photo balance | {file.Name}";
        OriginalImage.Source = frame.ToBitmap(rotation);
        EditedImage.Source = FileActivityLog.Snapshot(editor.EditedPreview, rotation, PhotoService.PreviewSize);
        unit = editor.UnitIndex == 0 ? "ft" : "m";
        DepthCaption.Content = $"_Depth ({unit})";
        if (editor.DepthMeters != CorrectionSettings.Neutral.DepthMeters)
            DepthInput.Text = editor.Depth.ToString("0.##", CultureInfo.CurrentCulture);
        if (editor.CurrentCorrection.Water != CorrectionSettings.Neutral.Water || editor.DiveConditionsActive)
            WaterInput.Text = editor.CurrentCorrection.Water == WaterType.Blue ? "Blue / open ocean" : "Green / coastal water";
        RefreshProviders();
        RefreshPrompt();
        store.SettingsSaved += RefreshProviders;
        Activated += (_, _) => RefreshProviders();
        Closed += (_, _) =>
        {
            closed = true;
            store.SettingsSaved -= RefreshProviders;
            catalogRequest?.Cancel();
            pending?.Cancel();
        };
    }

    private void RefreshProviders()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.InvokeAsync(RefreshProviders);
            return;
        }
        if (closed || pending is not null)
            return;
        try
        {
            var settings = store.Load();
            var previousDefault = ProviderPicker.Items.Cast<ProviderOption>().FirstOrDefault(option => option.IsDefault);
            var selected = previousDefault?.Provider == settings.SelectedProvider && Selected is { } previous
                ? previous.Provider : settings.SelectedProvider;
            var options = new List<ProviderOption>();
            foreach (var provider in Enum.GetValues<LlmProvider>().OrderByDescending(p => p == settings.SelectedProvider))
            {
                var profile = settings.Profile(provider);
                string model = profile.Model;
                string? problem = null;
                try
                {
                    var target = LlmConnectionService.GetPhotoEditTarget(provider, profile);
                    model = target.Model;
                    if (profile.ConnectionVerified == false)
                        problem = "This connection failed its last test.";
                }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
                {
                    problem = ex.Message;
                }
                if (problem is null || provider == settings.SelectedProvider || provider == selected)
                    options.Add(new(provider, profile, model, problem, provider == settings.SelectedProvider));
            }
            if (!options.SequenceEqual(ProviderPicker.Items.Cast<ProviderOption>()))
            {
                var old = Selected;
                string oldModel = ImageModelPicker.Text;
                bool keepEdit = modelEdited;
                ProviderPicker.ItemsSource = options;
                ProviderPicker.SelectedItem = options.First(p => p.Provider == selected);
                if (keepEdit && Selected is { } current && old?.Provider == current.Provider && old.Profile == current.Profile)
                {
                    ImageModelPicker.Text = oldModel;
                    modelEdited = true;
                }
            }
            else if (Selected is { } current)
                ShowImageModels(current);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException
            or CryptographicException or ArgumentException or FormatException)
        {
            ProviderPicker.ItemsSource = null;
            Disclosure.Text = "Could not load the saved AI providers. Check Configure before sending.";
            ShowStatus(Disclosure.Text, error: true);
            UpdateSendButton();
        }
    }

    private void Provider_Changed(object sender, SelectionChangedEventArgs e)
    {
        catalogRequest?.Cancel();
        modelEdited = false;
        if (Selected is { } option)
        {
            ShowImageModels(option);
            if (IsLoaded && approvedImage is null && PromptText.Text.Length > 0)
                ShowStatus(option.Problem is null ? "Review the image model, then click Send for color balance."
                    : "Choose a provider that can edit images.", error: option.Problem is not null);
        }
        else
            ImageModelPicker.IsEnabled = false;
        UpdateSendButton();
    }

    private void ShowImageModels(ProviderOption option, LlmModelInfo[]? cached = null)
    {
        cached ??= option.Problem is null ? modelCatalog.Read(option.Provider, option.Profile) : null;
        var discovered = cached?.Select(m => m.Key).Where(id => LlmConnectionService.IsPhotoEditModel(option.Provider, id)).ToArray() ?? [];
        // Keep the configured OpenAI Responses tool as an alternative to the native image-edit models.
        string[] choices = option.Problem is not null ? [] : discovered.Length == 0 ? [option.Model]
            : option.Provider == LlmProvider.OpenAI ? discovered.Append(option.Model).Distinct(StringComparer.Ordinal).ToArray() : discovered;
        string suggested = discovered.Length == 0 || discovered.Contains(option.Model) ? option.Model : discovered[0];
        string model = modelEdited ? ImageModelPicker.Text : suggested;
        settingModels = true;
        try
        {
            if (!ImageModelPicker.Items.Cast<string>().SequenceEqual(choices))
                ImageModelPicker.ItemsSource = choices;
            ImageModelPicker.Text = option.Problem is null ? model : "";
            ImageModelPicker.IsEnabled = option.Problem is null && pending is null;
        }
        finally { settingModels = false; }
        ShowTarget();
    }

    private void ImageModel_Changed(object sender, TextChangedEventArgs e)
    {
        if (settingModels || Selected is null)
            return;
        modelEdited = true;
        ShowTarget();
    }

    private void ShowTarget()
    {
        if (Selected is not { } option)
            return;
        string? problem = option.Problem;
        if (problem is null)
        {
            try
            {
                var target = LlmConnectionService.GetPhotoEditTarget(option.Provider, option.Profile, ImageModelPicker.Text);
                Disclosure.Text = $"Send shares the original preview and prompt with {option.Provider} ({target.Model}) at {target.Endpoint}. Charges may apply.";
            }
            catch (ArgumentException ex) { problem = ex.Message; }
        }
        if (problem is not null)
            Disclosure.Text = $"{option.Provider}: {problem}";
        UpdateSendButton();
    }

    private async void ImageModels_Opened(object sender, EventArgs e)
    {
        if (pending is not null || Selected is not { Problem: null } option)
            return;
        if (modelCatalog.Read(option.Provider, option.Profile) is { } cached)
        {
            ShowImageModels(option, cached);
            return;
        }
        catalogRequest?.Cancel();
        ModelUpdateTask = DiscoverImageModelsAsync(option);
        await ModelUpdateTask;
    }

    private async Task DiscoverImageModelsAsync(ProviderOption option)
    {
        using var request = new CancellationTokenSource();
        catalogRequest = request;
        ShowStatus($"Getting image models from {option.Provider}...");
        try
        {
            var models = await service.ListModelsAsync(option.Provider, option.Profile, request.Token);
            request.Token.ThrowIfCancellationRequested();
            modelCatalog.Write(option.Provider, option.Profile, models);
            if (Selected != option) return;
            ShowImageModels(option, models);
            ShowStatus(models.Any(m => LlmConnectionService.IsPhotoEditModel(option.Provider, m.Key))
                ? "Choose an image model, then click Send for color balance."
                : "No recognized image-edit models in this catalog. Use the suggested model or enter another ID.");
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) when (ex is OperationCanceledException or TimeoutException or IOException or InvalidDataException
            or UnauthorizedAccessException or HttpRequestException or InvalidOperationException or JsonException or ArgumentException or FormatException or CryptographicException)
        {
            if (!request.IsCancellationRequested && Selected == option)
                ShowStatus("Could not load image models. The current model is unchanged. Retry in Configure > AI Provider > Update Models.", error: true);
        }
        finally { if (catalogRequest == request) catalogRequest = null; }
    }

    private void UpdateSendButton() =>
        RequestButton.IsEnabled = pending is null && Selected is { Problem: null } && PromptText.Text.Length > 0
            && ImageModelPicker.Text.Trim() is { Length: > 0 and <= 512 } model && !model.Any(char.IsControl);

    internal string TemplatePath { get; set; } = AiPhotoCorrection.TemplatePath;

    private bool SamePhoto => editor.CanRebalancePhoto && ReferenceEquals(original, editor.OriginalFrame) && editor.SourcePath == path;
    private bool InSourceQueue => editor.SelectedMediaIndex >= 0 && editor.FolderPath is { } folder && !AiPhotoCorrection.IsOutputFolder(folder);
    private MediaItem? NextSourcePhoto => InSourceQueue ? editor.MediaItems.Skip(editor.SelectedMediaIndex + 1)
        .FirstOrDefault(item => !item.IsVideo && !item.FileName.EndsWith(AiPhotoCorrection.CopySuffix, StringComparison.OrdinalIgnoreCase)) : null;

    private void Conditions_Changed(object sender, TextChangedEventArgs e)
    {
        if (!IsInitialized || pending is not null)
            return;
        RefreshPrompt();
    }

    private void ReloadPrompt_Click(object sender, RoutedEventArgs e)
    {
        if (pending is null)
            RefreshPrompt();
    }

    private void ShowStatus(string message, bool error = false)
    {
        StatusText.Tag = error ? "Error" : null;
        StatusText.Text = message;
    }

    private void RefreshPrompt()
    {
        ClearResult();
        string depth = "Unknown";
        if (!string.IsNullOrWhiteSpace(DepthInput.Text))
        {
            if (!double.TryParse(DepthInput.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out double value)
                || !double.IsFinite(value) || value < 0)
            {
                PromptText.Clear();
                RequestButton.IsEnabled = false;
                ShowStatus("Enter a nonnegative depth, or leave it blank if unknown.", error: true);
                return;
            }
            depth = FormattableString.Invariant($"{value} {unit}");
        }
        try
        {
            PromptText.Text = AiPhotoCorrection.BuildPrompt(TemplatePath, depth, WaterInput.Text);
            UpdateSendButton();
            ShowStatus("Depth and ocean conditions are optional. Nothing is sent until you choose Send.");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            PromptText.Clear();
            RequestButton.IsEnabled = false;
            ShowStatus($"Could not load the photo editing prompt: {ex.Message}", error: true);
        }
    }

    private void ClearResult()
    {
        approvedImage = null;
        AiImage.Source = null;
        ResultCaption.Text = "AI color balance";
        RequestButton.Content = "Send for color balance";
        SaveButton.IsEnabled = SaveNextButton.IsEnabled = false;
    }

    private void SetBusy(CancellationTokenSource? operation, bool saving = false)
    {
        pending = operation;
        savingCopy = saving;
        bool waitingForAi = operation is not null && !saving;
        WaitingProgress.IsIndeterminate = waitingForAi;
        WaitingProgress.Visibility = waitingForAi ? Visibility.Visible : Visibility.Collapsed;
        Conditions.IsEnabled = operation is null;
        ProviderPicker.IsEnabled = operation is null;
        ImageModelPicker.IsEnabled = operation is null && Selected is { Problem: null };
        if (operation is not null)
            catalogRequest?.Cancel();
        ReloadButton.IsEnabled = operation is null;
        if (operation is null)
            RefreshProviders();
        UpdateSendButton();
        SaveButton.IsEnabled = SaveNextButton.IsEnabled = operation is null && approvedImage is not null;
        RequestButton.Visibility = operation is null ? Visibility.Visible : Visibility.Collapsed;
        CancelButton.Content = saving ? "Cancel save (Esc)" : "Cancel color balance (Esc)";
        CancelButton.IsEnabled = operation is not null;
        CancelButton.Visibility = operation is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void Request_Click(object sender, RoutedEventArgs e) => await RequestAsync();

    internal async Task RequestAsync()
    {
        if (closed || pending is not null || !SamePhoto || PromptText.Text.Length == 0)
            return;
        var shown = Selected;
        string model = ImageModelPicker.Text.Trim();
        RefreshProviders();
        if (!RequestButton.IsEnabled || Selected is not { Problem: null } option)
            return;
        if (option != shown || ImageModelPicker.Text.Trim() != model)
        {
            ShowStatus("The saved AI connection changed. Review the provider and model, then click Send.", error: true);
            return;
        }
        using var operation = new CancellationTokenSource();
        var token = operation.Token;
        SetBusy(operation);
        try
        {
            string prompt = PromptText.Text;
            var bitmap = (BitmapSource)OriginalImage.Source;
            ShowStatus($"Waiting for {option.Provider} ({model}) to balance the photo...");
            byte[] image = await Task.Run(() => LlmPromptService.Encode(new PngBitmapEncoder(), bitmap), token);
            token.ThrowIfCancellationRequested();
            var result = await Task.Run(() => service.RebalancePhotoAsync(option.Provider, option.Profile, prompt, image, token, model), token);
            token.ThrowIfCancellationRequested();
            if (!SamePhoto)
                throw new InvalidOperationException("The selected photo changed. Reopen AI photo balance.");
            AiImage.Source = result;
            approvedImage = result;
            ResultCaption.Text = $"AI color balance: {option.Provider} ({model})";
            RequestButton.Content = "Retry with selected model";
            ShowStatus($"Compare the {result.PixelWidth} x {result.PixelHeight} result for changes to color, detail, or framing before saving in Corrected\\AI.");
        }
        catch (OperationCanceledException)
        {
            if (pending == operation && !closed)
                ShowStatus("Color balance canceled. Nothing was saved.");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or HttpRequestException
            or InvalidOperationException or ArgumentException or TimeoutException or JsonException or FormatException or NotSupportedException
            or System.Runtime.InteropServices.COMException)
        {
            if (pending == operation && !closed)
            {
                string message = ex is JsonException or FormatException or NotSupportedException or System.Runtime.InteropServices.COMException
                    ? "The provider returned an unreadable image or response. Nothing was saved." : ex.Message;
                if (approvedImage is not null)
                    message += " The previous AI result is still shown; this attempt produced no new image.";
                ShowStatus(message, error: true);
            }
        }
        finally { if (pending == operation) SetBusy(null); }
    }

    private async void Save_Click(object sender, RoutedEventArgs e) => await SaveAsync(openCopy: true);
    private async void SaveNext_Click(object sender, RoutedEventArgs e) => await SaveAsync(openCopy: false);

    internal async Task SaveAsync(bool openCopy)
    {
        if (closed || pending is not null || approvedImage is not { } approved || !SamePhoto || (!openCopy && !InSourceQueue))
            return;
        using var operation = new CancellationTokenSource();
        SetBusy(operation, saving: true);
        string? saved = null;
        try
        {
            ShowStatus("Saving the approved AI image...");
            saved = await Task.Run(() => AiPhotoCorrection.SaveCopy(path, length, lastWrite, approved, operation.Token));
            approvedImage = null;
            editor.ActivityLog.Record(FileActivityKind.SavedEdit, saved, path, FileActivityLog.Snapshot(approved, 0));
            editor.ReportStatus($"Saved AI color balance: {saved}");
            if (closed || !SamePhoto)
                return;
            if (InSourceQueue)
                editor.MediaItems[editor.SelectedMediaIndex].AddAiVersion(saved);
            CancelButton.Visibility = Visibility.Collapsed;
            if (openCopy)
            {
                ShowStatus("Opening the saved AI photo...");
                if (!await editor.OpenSavedPhotoAsync(saved))
                {
                    ShowStatus($"Saved the AI copy to {saved}, but could not open it.", error: true);
                    editor.ReportStatus(StatusText.Text);
                    return;
                }
                editor.ReportStatus($"Saved and opened AI color balance: {saved}");
            }
            else if (NextSourcePhoto is { } next)
            {
                await editor.SelectMediaAsync(editor.MediaItems.IndexOf(next));
                editor.ReportStatus(string.Equals(editor.SourcePath, next.Path, StringComparison.OrdinalIgnoreCase)
                    ? $"Saved AI copy: {saved}. Reviewing {next.FileName}."
                    : $"Saved AI copy: {saved}. Could not open {next.FileName}.");
            }
            else
            {
                editor.ReportStatus($"Saved AI copy: {saved}. No more photos in this review list.");
            }
            if (!closed)
                Close();
        }
        catch (OperationCanceledException) { ShowStatus("Save canceled."); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException
            or ArgumentException or NotSupportedException or FormatException or System.Runtime.InteropServices.COMException)
        {
            ShowStatus(saved is null ? $"Could not save the AI copy: {ex.Message}"
                : $"Saved the AI copy to {saved}, but could not open it: {ex.Message}", error: true);
            editor.ReportStatus(StatusText.Text);
        }
        finally { SetBusy(null); }
    }

    private void StopOperation()
    {
        if (pending is null || !CancelButton.IsVisible || pending.IsCancellationRequested)
            return;
        if (savingCopy)
        {
            CancelButton.IsEnabled = false;
            ShowStatus("Canceling save...");
            pending.Cancel();
            return;
        }
        var operation = pending;
        operation.Cancel();
        SetBusy(null);
        ShowStatus("Color balance canceled. Nothing was saved.");
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => StopOperation();

    private void ComparisonArea_SizeChanged(object sender, SizeChangedEventArgs e) =>
        RequestSettings.MaxHeight = e.NewSize.Height * 0.6;

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || pending is null)
            return;
        StopOperation();
        e.Handled = true;
    }
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
