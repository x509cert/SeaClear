using Android.Views;
using Android.Widget;

namespace SeaClear.Pocket;

internal sealed class PhotoTouch : Java.Lang.Object, View.IOnTouchListener
{
    private readonly ImageView image;
    private readonly Action<int> navigate;
    private readonly int threshold;
    private readonly ScaleGestureDetector detector;
    private float zoom = 1, downX, downY, lastX, lastY;
    private bool pinched;

    public PhotoTouch(ImageView image, Action<int> navigate, int threshold)
    {
        this.image = image;
        this.navigate = navigate;
        this.threshold = threshold;
        detector = new ScaleGestureDetector(image.Context!, new ScaleListener(this));
    }

    private sealed class ScaleListener(PhotoTouch owner) : ScaleGestureDetector.SimpleOnScaleGestureListener
    {
        public override bool OnScale(ScaleGestureDetector detector)
        {
            owner.pinched = true;
            owner.zoom = Math.Clamp(owner.zoom * detector.ScaleFactor, 1, 5);
            owner.image.ScaleX = owner.image.ScaleY = owner.zoom;
            owner.Pan(0, 0);
            return true;
        }
    }

    private void Pan(float dx, float dy)
    {
        float maxX = image.Width * (zoom - 1) / 2, maxY = image.Height * (zoom - 1) / 2;
        image.TranslationX = Math.Clamp(image.TranslationX + dx, -maxX, maxX);
        image.TranslationY = Math.Clamp(image.TranslationY + dy, -maxY, maxY);
    }

    public bool OnTouch(View? v, MotionEvent? e)
    {
        if (e is null)
            return false;
        detector.OnTouchEvent(e);
        float x = e.RawX, y = e.RawY;
        if (e.ActionMasked == MotionEventActions.Down)
        {
            downX = x;
            downY = y;
            pinched = false;
        }
        else if (e.ActionMasked == MotionEventActions.Move && zoom > 1 && !detector.IsInProgress)
            Pan(x - lastX, y - lastY);
        else if (e.ActionMasked == MotionEventActions.Up && !pinched && zoom == 1 && Math.Abs(x - downX) > threshold
            && Math.Abs(x - downX) > Math.Abs(y - downY))
            navigate(x < downX ? 1 : -1);
        lastX = x;
        lastY = y;
        return true;
    }
}
