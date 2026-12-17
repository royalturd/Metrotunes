using System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;

namespace MetroTunes
{
    /// <summary>
    /// Windows Phone (Metro) motion used across the app, besides the page turnstiles in Nav.
    ///
    /// Everything here animates only RenderTransform, Projection and Opacity, which XAML runs as
    /// independent animations on the compositor thread: they stay at 60 fps even while the UI
    /// thread is busy parsing a reply or decoding art. Nothing animates size or layout.
    ///
    /// Timings follow WP8: things leave fast with an ease-in (0.2-0.25 s) and arrive with a long
    /// exponential ease-out (0.35-0.45 s, exponent 6), so motion "settles" rather than stops.
    /// </summary>
    public static class Motion
    {
        private const double OutSecs = 0.2, InSecs = 0.42;

        /// <summary>
        /// Rise in: the element slides up 40 px and fades in after <paramref name="delay"/> seconds.
        /// Used for the continuum landing on now playing (art first, then the title).
        /// </summary>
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
        /// Swap: the element slides out sideways and fades, <paramref name="midpoint"/> changes its
        /// content, then it slides back in from the other side. dir 1 = to the next item (out to
        /// the left), -1 = to the previous one. Each element runs its own swap; a newer swap on the
        /// same element replaces an unfinished one and its midpoint never runs.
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

        /// <summary>
        /// Live tile flip: the tile turns about its horizontal axis, <paramref name="midpoint"/>
        /// swaps the face while it is edge-on, and it turns back down.
        /// </summary>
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

        /// <summary>
        /// Continuum exit: the tapped element drops down and to the right while it fades, as the
        /// rest of the page fades away. Calls <paramref name="done"/> when it has gone.
        /// </summary>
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
                // Hold the end state as local values, so Restore can put it back later.
                sb.Stop();
                el.Opacity = 0;
                t.X = 36;
                t.Y = 90;
                done();
            };
            sb.Begin();
        }

        /// <summary>Puts an element moved by FlyOut back where it was.</summary>
        public static void Restore(UIElement el)
        {
            if (el == null) return;
            el.Opacity = 1;
            var t = el.RenderTransform as TranslateTransform;
            if (t != null) { t.X = 0; t.Y = 0; }
        }

        /// <summary>Fades an element to <paramref name="to"/> opacity (independent animation).</summary>
        public static Storyboard Fade(UIElement el, double from, double to, double secs, Action done = null)
        {
            var sb = new Storyboard();
            sb.Children.Add(Key(el, "Opacity", from, to, 0, secs, to < from ? EasingMode.EaseIn : EasingMode.EaseOut));
            sb.Completed += (s, e) => { sb.Stop(); el.Opacity = to; done?.Invoke(); };
            sb.Begin();
            return sb;
        }

        /// <summary>
        /// Slides a bottom sheet down out of view, then calls <paramref name="done"/> (which
        /// closes its popup). The sheet came up with a PaneThemeTransition.
        /// </summary>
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

        // A per-element counter so an older animation's callbacks do nothing once a newer one started.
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
