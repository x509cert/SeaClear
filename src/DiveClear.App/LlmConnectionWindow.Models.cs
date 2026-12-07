using System.Net.Http;
using System.Windows;
using System.Windows.Threading;

namespace DiveClear.App;

public partial class LlmConnectionWindow
{
    internal Task ModelUpdateTask { get; private set; } = Task.CompletedTask;

    internal sealed record ModelChoice(string Key, string Value, bool IsImageModel, string MetadataSummary, string Details);

    private void SetModelChoices(LlmModelInfo[] models, string current)
    {
        ModelText.ItemsSource = models.Select(model =>
            new ModelChoice(model.Key, model.Value,
                model.ImageOutput == true || LlmConnectionService.IsKnownImageModel(provider, model.Key), model.Summary, model.Details))
            .OrderByDescending(model => model.IsImageModel).ToArray();
        ModelText.SelectedValue = current;
        ModelText.Text = current;
    }

    private async void ModelChoices_Opened(object sender, EventArgs e)
    {
        var draft = ReadProfile();
        if (catalogRequest is not null)
            return;
        ShowModelChoices(draft, ModelText.Text);
        if (modelCatalog.Read(provider, draft) is not null)
            return;
        ModelUpdateTask = UpdateModelsAsync(provider);
        await ModelUpdateTask;
    }

    private async void UpdateModels_Click(object sender, RoutedEventArgs e)
    {
        if (catalogRequest is not null)
            return;
        ModelUpdateTask = UpdateModelsAsync(null);
        await ModelUpdateTask;
    }

    private async Task UpdateModelsAsync(LlmProvider? only)
    {
        using var cancel = new CancellationTokenSource();
        catalogRequest = cancel;
        UpdateModelsButton.IsEnabled = false;
        var status = ModelCatalogStatus;
        try
        {
            var saved = store.Load();
            var configured = saved.ConfiguredProviders();
            var candidates = only is { } selected ? [selected] : Enum.GetValues<LlmProvider>();
            var results = new List<string>();
            for (int i = 0; i < candidates.Length; i++)
            {
                var candidate = candidates[i];
                if (!configured.Contains(candidate))
                {
                    results.Add($"{candidate}: not configured; skipped");
                    continue;
                }
                var profile = saved.Profile(candidate);
                if (only is not null && !SameConnection(profile, ReadProfile()))
                    return; // Never transmit credentials or contact an endpoint from an unsaved draft.
                status.Text = $"Loading {candidate} models ({i + 1}/{candidates.Length})...";
                await Dispatcher.Yield(DispatcherPriority.Background);
                cancel.Token.ThrowIfCancellationRequested();
                string outcome;
                try
                {
                    var models = await service.ListModelsAsync(candidate, profile, cancel.Token);
                    cancel.Token.ThrowIfCancellationRequested();
                    modelCatalog.Write(candidate, profile, models);
                    if (candidate == provider && SameConnection(profile, ReadProfile()))
                    {
                        SetModelChoices(models, ModelText.Text);
                    }
                    outcome = $"{models.Length} models cached";
                }
                catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { outcome = "timed out; list unchanged"; }
                catch (Exception ex) when (IsAccountError(ex))
                {
                    outcome = ex is HttpRequestException { StatusCode: { } code }
                        ? $"HTTP {(int)code}; list unchanged" : "could not update; list unchanged";
                }
                cancel.Token.ThrowIfCancellationRequested();
                results.Add($"{candidate}: {outcome}");
            }
            status.Text = string.Join(". ", results) + ".";
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            status.Text = "Model loading canceled. Completed lists were kept.";
        }
        catch (Exception ex) when (IsAccountError(ex))
        {
            status.Text = "Could not read saved connections. The model lists are unchanged.";
        }
        finally
        {
            catalogRequest = null;
            UpdateModelsButton.IsEnabled = true;
        }
    }

    private static bool SameConnection(LlmConnectionProfile a, LlmConnectionProfile b) =>
        a.Uri == b.Uri && a.AccessKey == b.AccessKey && a.Account == b.Account;
}
