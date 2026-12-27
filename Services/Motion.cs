using System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;

namespace MetroTunes
{
    /// <summary>
    /// Windows Phone style animations. They only move, turn and fade things, never resize them, so they
    /// stay smooth while the app is busy. Things leave fast and arrive slowly.
    /// </summary>
    public static class Motion
    {
        private const double OutSecs = 0.2, InSecs = 0.42;

        /// <summary>Slides an element up and fades it in. delay: seconds to wait.</summary>
        public static void RiseIn(UIElement el, double delay)
        {
            if (el == null) return;
            var t = Translate(el);
            var sb = new Storyboard();
            sb.Children.Add(Key(t, "Y", 40, 0, delay, InSecs, EasingMode.EaseOut));
            sb.Children.Add(Key(el, "Opacity", 0, 1, delay, InSecs * 0.7, EasingMode.EaseOut));
            sb.Completed += (s, e) => { sb.Stop(); el.Opacity = 1; t.X = 0; t.Y = 0; };
            sb.Begin();
        }

        /// <summary>
        /// Slides an element out, changes it in midpoint, and slides it in from the other side. dir: 1 =
        /// next, -1 = previous. A newer swap replaces an unfinished one, and the old midpoint never runs.
        /// </summary>
        public static void Swap(UIElement el, int dir, double delay, Action midpoint)
        {
            if (el == null) { midpoint?.Invoke(); return; }
            var t = Translate(el);
            int gen = Bump(el);
            double d = 110 * (dir < 0 ? -1 : 1);

            var outSb = new Storyboard();
            outSb.Children.Add(Key(t, "X", t.X, -d, delay, OutSecs, EasingMode.EaseIn));
            outSb.Children.Add(Key(el, "Opacity", el.Opacity, 0, delay, OutSecs, EasingMode.EaseIn));
            outSb.Completed += (s, e) =>
            {
                if (Gen(el) != gen) return;
                midpoint?.Invoke();
                var inSb = new Storyboard();
                inSb.Children.Add(Key(t, "X", d, 0, 0, InSecs, EasingMode.EaseOut));
                inSb.Children.Add(Key(el, "Opacity", 0, 1, 0, InSecs * 0.7, EasingMode.EaseOut));
                inSb.Completed += (s2, e2) =>
                {
                    if (Gen(el) != gen) return;
                    inSb.Stop();
                    el.Opacity = 1;
                    t.X = 0;
                };
                outSb.Stop();
                el.Opacity = 0;
                t.X = d;
                inSb.Begin();
            };
            outSb.Begin();
        }

        /// <summary>Turns a tile around. midpoint changes what it shows halfway.</summary>
        public static void Flip(UIElement el, Action midpoint)
        {
            if (el == null) { midpoint?.Invoke(); return; }
            var p = el.Projection as PlaneProjection;
            if (p == null) el.Projection = p = new PlaneProjection();
            int gen = Bump(el);

            var up = new Storyboard();
            up.Children.Add(Key(p, "RotationX", 0, 90, 0, 0.25, EasingMode.EaseIn));
            up.Completed += (s, e) =>
            {
                if (Gen(el) != gen) return;
                midpoint?.Invoke();
                up.Stop();
                p.RotationX = -90;
                var down = new Storyboard();
                down.Children.Add(Key(p, "RotationX", -90, 0, 0, 0.45, EasingMode.EaseOut));
                down.Completed += (s2, e2) => { down.Stop(); p.RotationX = 0; };
                down.Begin();
            };
            up.Begin();
        }

        /// <summary>The tapped element drops away and fades. Calls done at the end.</summary>
        public static void FlyOut(UIElement el, Action done)
        {
            if (el == null) { done(); return; }
            var t = Translate(el);
            var sb = new Storyboard();
            sb.Children.Add(Key(t, "X", 0, 36, 0, 0.25, EasingMode.EaseIn));
            sb.Children.Add(Key(t, "Y", 0, 90, 0, 0.25, EasingMode.EaseIn));
            sb.Children.Add(Key(el, "Opacity", 1, 0, 0.05, 0.2, EasingMode.EaseIn));
            sb.Completed += (s, e) =>
            {
                // Keep the end position, so Restore can undo it later.
                sb.Stop();
                el.Opacity = 0;
                t.X = 36;
                t.Y = 90;
                done();
            };
            sb.Begin();
        }

        /// <summary>Puts back an element that FlyOut moved.</summary>
        public static void Restore(UIElement el)
        {
            if (el == null) return;
            el.Opacity = 1;
            var t = el.RenderTransform as TranslateTransform;
            if (t != null) { t.X = 0; t.Y = 0; }
        }

        /// <summary>Fades an element to the given opacity.</summary>
        public static Storyboard Fade(UIElement el, double from, double to, double secs, Action done = null)
        {
            var sb = new Storyboard();
            sb.Children.Add(Key(el, "Opacity", from, to, 0, secs, to < from ? EasingMode.EaseIn : EasingMode.EaseOut));
            sb.Completed += (s, e) => { sb.Stop(); el.Opacity = to; done?.Invoke(); };
            sb.Begin();
            return sb;
        }

        /// <summary>Slides a bottom list out of view, then calls done.</summary>
        public static void SheetDown(UIElement sheet, UIElement dim, Action done)
        {
            var t = Translate(sheet);
            double h = (sheet as FrameworkElement)?.ActualHeight ?? 300;
            var sb = new Storyboard();
            sb.Children.Add(Key(t, "Y", 0, h, 0, 0.2, EasingMode.EaseIn));
            if (dim != null) sb.Children.Add(Key(dim, "Opacity", 1, 0, 0, 0.2, EasingMode.EaseIn));
            sb.Completed += (s, e) => done();
            sb.Begin();
        }

        // ------------------------------------------------------------ helpers

        private static TranslateTransform Translate(UIElement el)
        {
            var t = el.RenderTransform as TranslateTransform;
            if (t == null) el.RenderTransform = t = new TranslateTransform();
            return t;
        }

        private static DoubleAnimationUsingKeyFrames Key(DependencyObject target, string path, double from, double to,
            double delay, double secs, EasingMode mode)
        {
            var a = new DoubleAnimationUsingKeyFrames { BeginTime = TimeSpan.FromSeconds(delay) };
            a.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = TimeSpan.Zero, Value = from });
            a.KeyFrames.Add(new EasingDoubleKeyFrame
            {
                KeyTime = TimeSpan.FromSeconds(secs),
                Value = to,
                EasingFunction = new ExponentialEase { EasingMode = mode, Exponent = 6 },
            });
            Storyboard.SetTarget(a, target);
            Storyboard.SetTargetProperty(a, path);
            return a;
        }

        // Counts animations per element, so an old one does nothing once a newer one started.
        private static readonly DependencyProperty GenProperty =
            DependencyProperty.RegisterAttached("MotionGen", typeof(int), typeof(Motion), new PropertyMetadata(0));

        private static int Gen(UIElement el) => (int)el.GetValue(GenProperty);

        private static int Bump(UIElement el)
        {
            int g = Gen(el) + 1;
            el.SetValue(GenProperty, g);
            return g;
        }
    }
}
