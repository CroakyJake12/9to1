using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Views;
using AndroidX.Core.View;

namespace Haven.Android;

public sealed partial class HavenLauncherActivity
{
    private void ApplySystemBarInsets(View root)
    {
        // Android 15 (API 35) enforces edge-to-edge for this target. Earlier releases keep
        // the activity's normal system-bar layout, so only the forced edge-to-edge case needs
        // explicit safe-area padding around the launcher surface.
        if (!OperatingSystem.IsAndroidVersionAtLeast(35))
            return;

        ViewCompat.SetOnApplyWindowInsetsListener(
            root,
            new LauncherWindowInsetsListener(root, Dp(12), Dp(10), Dp(12), Dp(10)));
    }

    private int DefaultRows()
    {
        var metrics = Resources?.DisplayMetrics;
        var heightDp = metrics is null
            ? 640f
            : metrics.HeightPixels / Math.Max(1f, metrics.Density);
        return heightDp >= 900f ? 6 : 5;
    }

    private int DefaultColumns()
    {
        var metrics = Resources?.DisplayMetrics;
        var widthDp = metrics is null
            ? 360f
            : metrics.WidthPixels / Math.Max(1f, metrics.Density);
        return widthDp >= 720f ? 6 : widthDp >= 600f ? 5 : 4;
    }

    private sealed class LauncherWindowInsetsListener : Java.Lang.Object, IOnApplyWindowInsetsListener
    {
        private readonly View _view;
        private readonly int _left;
        private readonly int _top;
        private readonly int _right;
        private readonly int _bottom;

        public LauncherWindowInsetsListener(View view, int left, int top, int right, int bottom)
        {
            _view = view;
            _left = left;
            _top = top;
            _right = right;
            _bottom = bottom;
        }

        public WindowInsetsCompat? OnApplyWindowInsets(View? view, WindowInsetsCompat? insets)
        {
            if (insets is null)
                return null;

            var bars = insets.GetInsets(
                WindowInsetsCompat.Type.StatusBars()
                | WindowInsetsCompat.Type.NavigationBars()
                | WindowInsetsCompat.Type.DisplayCutout());
            var left = bars?.Left ?? 0;
            var top = bars?.Top ?? 0;
            var right = bars?.Right ?? 0;
            var bottom = bars?.Bottom ?? 0;
            _view.SetPadding(
                _left + left,
                _top + top,
                _right + right,
                _bottom + bottom);
            return ViewCompat.OnApplyWindowInsets(_view, insets);
        }
    }

    private GradientDrawable MagicalBackground(int radius)
    {
        var background = HavenNativeAccentPalette.Launcher.Primary.Create(radius);
        background.SetStroke(Dp(1), Color.Argb(210, 213, 165, 255));
        return background;
    }

    private static GradientDrawable RoundedBackground(Color color, int radius)
    {
        var background = new GradientDrawable();
        background.SetColor(color);
        background.SetCornerRadius(radius);
        return background;
    }

    private int Dp(int value)
        => (int)Math.Round(value * (Resources?.DisplayMetrics?.Density ?? 1f));

    private sealed record LauncherApp(
        string Label,
        string PackageName,
        string ActivityName,
        Drawable? Icon)
    {
        public string Key => PackageName + "/" + ActivityName;
    }

    private sealed class SwipeTouchListener(
        float swipeThresholdPixels,
        Action onSwipeUp,
        Action onSwipeLeft,
        Action onSwipeRight) : Java.Lang.Object, View.IOnTouchListener
    {
        private readonly float _swipeThresholdPixels = Math.Max(1f, swipeThresholdPixels);
        private float _downX;
        private float _downY;

        public bool OnTouch(View? view, MotionEvent? e)
        {
            if (e is null)
                return false;

            if (e.Action == MotionEventActions.Down)
            {
                _downX = e.RawX;
                _downY = e.RawY;
                return true;
            }

            if (e.Action != MotionEventActions.Up)
                return true;

            var deltaX = e.RawX - _downX;
            var deltaY = e.RawY - _downY;
            if (Math.Abs(deltaY) > Math.Abs(deltaX) && deltaY < -_swipeThresholdPixels)
                onSwipeUp();
            else if (Math.Abs(deltaX) > _swipeThresholdPixels)
            {
                if (deltaX < 0)
                    onSwipeLeft();
                else
                    onSwipeRight();
            }
            else
            {
                view?.PerformClick();
            }

            return true;
        }
    }
}
