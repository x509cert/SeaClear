using System.ComponentModel;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace DiveClear.App;

public partial class MainWindow
{
    private LlmConnectionStore? preferencesStore;
    private ExportDefaultSettings exportDefaults = new();
    private GeneralSettings generalPreferences = new();
    private bool preferencesLoaded;
    private bool exportDefaultsPending;
    private bool encoderPreferencePending;

    private void ConnectPreferencesStore(bool loadSaved)
    {
        if (preferencesStore is not null)
            preferencesStore.SettingsSaved -= Preferences_Saved;
        preferencesStore = ConnectionStore;
        preferencesStore.SettingsSaved += Preferences_Saved;
        if (loadSaved)
            Preferences_Saved();
    }

    private void Preferences_Saved()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(Preferences_Saved);
            return;
        }
        try
        {
            var saved = preferencesStore!.Load();
            Editor.ShowKeyframeOptions = saved.Advanced.ShowKeyframeOptions;
            if (!preferencesLoaded || exportDefaults != saved.Export)
            {
                exportDefaults = saved.Export;
                exportDefaultsPending = true;
            }
            if (!preferencesLoaded || generalPreferences != saved.General)
            {
                encoderPreferencePending |= !preferencesLoaded || generalPreferences.UseHardwareEncoding != saved.General.UseHardwareEncoding;
                generalPreferences = saved.General;
                Editor.ShowPixelInspector = generalPreferences.ShowPixelInspector;
                Editor.UnitIndex = generalPreferences.UseFeet ? 0 : 1;
                if (!generalPreferences.ScanBlurryPhotos)
                    blurScanCancellation?.Cancel();
            }
            preferencesLoaded = true;
            ApplyPendingExportDefaults();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
            or CryptographicException or InvalidDataException or ArgumentException or FormatException)
        {
            Editor.ReportStatus("Could not load saved preferences. Current preferences are unchanged; check Configure.");
        }
    }

    private void ApplyPendingExportDefaults()
    {
        if (!Editor.CanOpen)
            return;
        if (encoderPreferencePending)
        {
            encoderPreferencePending = false;
            Editor.UseHardwareEncoding = generalPreferences.UseHardwareEncoding;
        }
        if (!exportDefaultsPending)
            return;
        exportDefaultsPending = false;
        Editor.ExportFormat = exportDefaults.Format;
        Editor.ExportResolution = exportDefaults.Resolution;
        Editor.ExportFade = exportDefaults.Fade;
    }

    private void Editor_PreferencesChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Editor.CanOpen))
            ApplyPendingExportDefaults();
    }

    internal bool QueueExportForYouTubeByDefault
    {
        get
        {
            if (!exportDefaults.QueueForYouTube)
                return false;
            try { return ConnectionStore.Load().YouTube.IsSignedIn; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                or CryptographicException or InvalidDataException or ArgumentException or FormatException)
            {
                return false;
            }
        }
    }
}
