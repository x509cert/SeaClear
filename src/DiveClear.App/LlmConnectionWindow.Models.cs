using System.Net.Http;
using System.Windows;

namespace DiveClear.App;

public partial class LlmConnectionWindow
{
    internal Task ModelUpdateTask { get; private set; } = Task.CompletedTask;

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
        var status = only is null ? ModelCatalogStatus : ConnectionStatus;
        try
        {
            var saved = store.Load();
            var results = new List<string>();
            foreach (var candidate in saved.ConfiguredProviders())
            {
                if (only is not null && candidate != only)
                    continue;
                var profile = saved.Profile(candidate);
                if (only is not null && !SameConnection(profile, ReadProfile()))
                    return; // Never transmit credentials or contact an endpoint from an unsaved draft.
                status.Text = $"Getting available models from {candidate}...";
                string outcome;
                try
                {
                    var models = await service.ListModelsAsync(candidate, profile, cancel.Token);
                    cancel.Token.ThrowIfCancellationRequested();
                    modelCatalog.Write(candidate, profile, models);
                    if (candidate == provider && SameConnection(profile, ReadProfile()))
                    {
                        string current = ModelText.Text;
                        ModelText.ItemsSource = models;
                        ModelText.SelectedValue = current;
                        ModelText.Text = current;
                    }
                    outcome = $"{models.Length} models cached";
                    if (candidate is LlmProvider.Gemini or LlmProvider.xAI || candidate == LlmProvider.OpenAI && profile.Account is null)
                        outcome += $" ({models.Count(m => LlmConnectionService.IsPhotoEditModel(candidate, m.Key))} recognized image-edit models)";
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
            if (only is null || provider == only)
                status.Text = results.Count > 0 ? string.Join(". ", results) + "."
                    : "Save a provider connection on the AI Provider tab to get available models.";
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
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
