using System.Diagnostics;
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI.ViewManagement;

namespace OpenBoard.App;

internal static class Motion
{
    private static readonly UISettings Settings = new();
    public static bool Enabled => Settings.AnimationsEnabled;
    public static double EaseOut(double progress) => 1 - Math.Pow(1 - progress, 3);

    public static void Reveal(UIElement element, float x = 0, float y = 8, int milliseconds = 110)
    {
        if (!Enabled) return;
        var compositor = CompositionTarget.GetCompositorForCurrentThread();
        var duration = TimeSpan.FromMilliseconds(milliseconds);
        var easing = compositor.CreateCubicBezierEasingFunction(new Vector2(0.15f, 0.85f), new Vector2(0.2f, 1));
        var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0, 0);
        fade.InsertKeyFrame(1, (float)element.Opacity, easing);
        fade.Duration = duration;
        fade.Target = "Opacity";
        element.StartAnimation(fade);
        var slide = Spring(compositor, "Translation", element.Translation);
        slide.InitialValue = element.Translation + new Vector3(x, y, 0);
        slide.DampingRatio = 0.92f;
        element.StartAnimation(slide);
    }

    public static void Nudge(UIElement element, float x = 0, float y = 0)
    {
        if (!Enabled) return;
        var compositor = CompositionTarget.GetCompositorForCurrentThread();
        var slide = Spring(compositor, "Translation", element.Translation);
        slide.InitialValue = element.Translation + new Vector3(x, y, 0);
        slide.DampingRatio = 0.94f;
        slide.Period = TimeSpan.FromMilliseconds(50);
        element.StartAnimation(slide);
    }

    public static void Scale(FrameworkElement element, float size)
    {
        if (!Enabled) return;
        element.CenterPoint = new Vector3((float)element.ActualWidth / 2, (float)element.ActualHeight / 2, 0);
        var compositor = CompositionTarget.GetCompositorForCurrentThread();
        element.StartAnimation(Spring(compositor, "Scale", new Vector3(size, size, 1)));
    }

    private static SpringVector3NaturalMotionAnimation Spring(Compositor compositor, string target, Vector3 final)
    {
        var spring = compositor.CreateSpringVector3Animation();
        spring.Target = target;
        spring.FinalValue = final;
        spring.DampingRatio = 0.82f;
        spring.Period = TimeSpan.FromMilliseconds(55);
        return spring;
    }
}

internal sealed class FrameAnimation
{
    private EventHandler<object>? rendering;

    public bool IsRunning => rendering is not null;

    public void Start(int milliseconds, Action<double> update, Action? completed = null)
    {
        Stop();
        if (!Motion.Enabled)
        {
            update(1);
            completed?.Invoke();
            return;
        }

        var clock = Stopwatch.StartNew();
        rendering = (_, _) =>
        {
            var progress = Math.Min(1, clock.Elapsed.TotalMilliseconds / milliseconds);
            update(Motion.EaseOut(progress));
            if (progress < 1) return;
            Stop();
            completed?.Invoke();
        };
        CompositionTarget.Rendering += rendering;
    }

    public void Stop()
    {
        if (rendering is null) return;
        CompositionTarget.Rendering -= rendering;
        rendering = null;
    }
}
