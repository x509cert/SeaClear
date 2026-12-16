using System.Windows.Media.Imaging;
using DiveClear.Core;

namespace DiveClear.App;

public sealed partial class EditorViewModel
{
    private BitmapSource? pinnedReference;
    private string? pinnedLabel;
    private bool editingSubject;
    internal SubjectAdjustment? Subject { get; private set; }

    public bool HasPinnedReference => pinnedReference is not null;
    public BitmapSource? ComparisonPreview => pinnedReference ?? OriginalPreview;
    public int ComparisonRotation => HasPinnedReference ? 0 : RotationDegrees;
    public string ComparisonLabel => pinnedLabel ?? "ORIGINAL";
    public string PinLabel => HasPinnedReference ? "Unpin" : "Pin reference";
    public bool CanPinReference => HasPinnedReference || (CanEdit && !IsUpdating && !IsPreviewingCut);

    public void TogglePinnedReference()
    {
        if (disposed || !CanPinReference)
            return;
        if (HasPinnedReference)
        {
            pinnedReference = null;
            pinnedLabel = null;
        }
        else
        {
            pinnedReference = FileActivityLog.Snapshot(EditedPreview, RotationDegrees, PhotoService.PreviewSize);
            pinnedLabel = $"REFERENCE · {FileName}" + (IsVideo ? $" · {FramePosition:0.000}s" : "");
            if (!IsSplit)
                Comparison = ComparisonMode.Vertical;
        }
        Notify(nameof(HasPinnedReference));
        Notify(nameof(ComparisonPreview));
        Notify(nameof(ComparisonRotation));
        Notify(nameof(ComparisonLabel));
        Notify(nameof(PinLabel));
        Notify(nameof(CanPinReference));
    }

    public bool HasSubject => Subject is not null;
    public bool IsEditingSubject
    {
        get => editingSubject;
        set
        {
            if (editingSubject == value || (value && (!CanEdit || disposed)))
                return;
            editingSubject = value;
            if (value)
            {
                IsPickingNeutral = false;
                PausePlayback();
                if (ShowOriginal || IsSliderSplit)
                    PreviewViewIndex = 3;
                if (Subject is null)
                    SetSubject(new(0.25, 0.25, 0.5, 0.5));
            }
            Notify();
        }
    }

    public double SubjectExposure
    {
        get => Subject?.Exposure ?? 0;
        set { if (Subject is { } oval) SetSubject(oval with { Exposure = value }); }
    }

    public double SubjectWarmth
    {
        get => (Subject?.Warmth ?? 0) * 100;
        set { if (Subject is { } oval) SetSubject(oval with { Warmth = value / 100 }); }
    }

    public double SubjectFeather
    {
        get => (Subject?.Feather ?? 0.4) * 100;
        set { if (Subject is { } oval) SetSubject(oval with { Feather = value / 100 }); }
    }

    internal void SetSubject(SubjectAdjustment? oval)
    {
        if (!CanEdit || disposed || oval == Subject)
            return;
        oval?.Validate();
        using var edit = TrackEdit();
        if (oval is null)
            IsEditingSubject = false;
        Subject = oval;
        Notify(nameof(Subject));
        Notify(nameof(HasSubject));
        Notify(nameof(SubjectExposure));
        Notify(nameof(SubjectWarmth));
        Notify(nameof(SubjectFeather));
        QueuePreview();
    }
}
