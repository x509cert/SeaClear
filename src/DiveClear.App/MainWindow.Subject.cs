using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Shapes;
using DiveClear.Core;

namespace DiveClear.App;

public partial class MainWindow
{
    private SubjectAdjustment? dragSubject;
    private Point dragOrigin;
    private bool moveSubject;

    private void PinReference_Click(object sender, RoutedEventArgs e) => Editor.TogglePinnedReference();
    private void RemoveSubject_Click(object sender, RoutedEventArgs e) => Editor.SetSubject(null);
    private void SubjectToggle_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!SubjectToggle.IsVisible && IsInitialized)
            Editor.IsEditingSubject = false;
    }

    private void SubjectOverlay_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateSubjectOverlay();

    private void UpdateSubjectOverlay()
    {
        if (!IsInitialized)
            return;
        if (!Editor.IsEditingSubject || Editor.Subject is not { } oval)
        {
            if (dragSubject is not null)
                PreviewSurface.ReleaseMouseCapture();
            return;
        }
        var bounds = PixelInspector.BitmapBounds(EditedPreviewImage);
        if (bounds.IsEmpty)
            return;
        Point Map(double x, double y) => EditedPreviewImage.TranslatePoint(
            new Point(bounds.Left + x * bounds.Width, bounds.Top + y * bounds.Height), SubjectOverlay);
        var box = new Rect(Map(oval.X, oval.Y), Map(oval.X + oval.Width, oval.Y + oval.Height));
        void Place(Ellipse guide, double inset)
        {
            guide.Width = box.Width * (1 - inset);
            guide.Height = box.Height * (1 - inset);
            Canvas.SetLeft(guide, box.Left + box.Width * inset / 2);
            Canvas.SetTop(guide, box.Top + box.Height * inset / 2);
        }
        Place(SubjectOutline, 0);
        Place(SubjectInner, oval.Feather);
    }

    private void BeginSubjectDrag(MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (Editor.Subject is not { } oval || !Editor.CanEdit
            || !PixelInspector.TryGetBitmapPosition(EditedPreviewImage, e.GetPosition(EditedPreviewImage), out double x, out double y))
            return;
        PreviewSurface.Focus();
        if (!PreviewSurface.CaptureMouse())
            return;
        dragSubject = oval;
        dragOrigin = new Point(x, y);
        double dx = (x - oval.X) * 2 / oval.Width - 1, dy = (y - oval.Y) * 2 / oval.Height - 1;
        moveSubject = dx * dx + dy * dy <= 1 && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        Editor.BeginEdit();
    }

    private void MoveSubject(Point point)
    {
        var bounds = PixelInspector.BitmapBounds(EditedPreviewImage);
        if (bounds.IsEmpty || dragSubject is not { } oval)
            return;
        double x = Math.Clamp((point.X - bounds.Left) / bounds.Width, 0, 1);
        double y = Math.Clamp((point.Y - bounds.Top) / bounds.Height, 0, 1);
        if (moveSubject)
            Editor.SetSubject(oval with
            {
                X = Math.Clamp(oval.X + x - dragOrigin.X, 0, 1 - oval.Width),
                Y = Math.Clamp(oval.Y + y - dragOrigin.Y, 0, 1 - oval.Height)
            });
        else if (Math.Abs(x - dragOrigin.X) * bounds.Width >= 3 && Math.Abs(y - dragOrigin.Y) * bounds.Height >= 3)
            Editor.SetSubject(oval with
            {
                X = Math.Min(x, dragOrigin.X),
                Y = Math.Min(y, dragOrigin.Y),
                Width = Math.Abs(x - dragOrigin.X),
                Height = Math.Abs(y - dragOrigin.Y)
            });
    }
}
