using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using Android.Widget;

namespace SeaClear.Pocket;

[Activity(Label = "SeaClear Pocket", MainLauncher = true, Exported = true,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.KeyboardHidden)]
public sealed partial class MainActivity : Activity
{
    private CancellationTokenSource? reviewLife;
    private PocketItem? reviewed;
    private bool active;
    private BackHandler? backHandler;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        Window!.DecorView.FindViewById(Android.Resource.Id.Content)?.SetOnApplyWindowInsetsListener(new SystemBars());
        if (OperatingSystem.IsAndroidVersionAtLeast(33))
        {
            backHandler = new(this);
            OnBackInvokedDispatcher.RegisterOnBackInvokedCallback(0, backHandler);
        }
        OpenSavedFolder();
    }

    private sealed class SystemBars : Java.Lang.Object, View.IOnApplyWindowInsetsListener
    {
        public WindowInsets OnApplyWindowInsets(View v, WindowInsets insets)
        {
            var padding = insets.GetInsets(WindowInsets.Type.SystemBars() | WindowInsets.Type.DisplayCutout());
            v.SetPadding(padding.Left, padding.Top, padding.Right, padding.Bottom);
            return insets;
        }
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        HandleFolderResult(requestCode, resultCode, data);
    }

    protected override void OnResume()
    {
        base.OnResume();
        active = true;
        ResumeFolderWork();
        if (RenderScope)
            RefreshScope();
    }

    protected override void OnPause()
    {
        active = false;
        InvalidateScope();
        PauseClip();
        StopFolderWork();
        base.OnPause();
    }

    protected override void OnDestroy()
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(33) && backHandler is not null)
        {
            OnBackInvokedDispatcher.UnregisterOnBackInvokedCallback(backHandler);
            backHandler.Dispose();
        }
        StopFolderWork();
        CloseItem();
        base.OnDestroy();
    }

    private sealed class BackHandler(MainActivity owner) : Java.Lang.Object, Android.Window.IOnBackInvokedCallback
    {
        public void OnBackInvoked() => owner.HandleBack();
    }

    public override void OnBackPressed() => HandleBack();

    private void HandleBack()
    {
        if (reviewed is null)
            Finish();
        else
            ReturnToGallery();
    }

    private void ReturnToGallery()
    {
        CloseItem();
        ShowFolder();
    }

    private void CloseItem()
    {
        reviewLife?.Cancel();
        reviewLife?.Dispose();
        reviewLife = null;
        reviewed = null;
        editRequest++;
        StopClip();
        saveCancellation?.Cancel();
        reviewImage?.SetImageDrawable(null);
        reviewBitmap?.Dispose();
        reviewBitmap = null;
        ReleaseParade();
        lastScopeFrame = null;
        firstFrame = null;
    }

    private int Dip(float value) => (int)Math.Round(value * Resources!.DisplayMetrics!.Density);

    private Button ReviewButton(LinearLayout row, string text, Action click)
    {
        var button = new Button(this) { Text = text };
        button.SetAllCaps(false);
        button.Click += (_, _) => click();
        row.AddView(button, new LinearLayout.LayoutParams(0, -2, 1));
        return button;
    }
}
