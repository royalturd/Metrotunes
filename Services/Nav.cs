using System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;

namespace MetroTunes
{
    /// <summary>
    /// Page navigation with MixRadio's page transitions. Every navigation goes through here:
    /// the old page plays its "out" animation, then the frame navigates (with the system
    /// transition suppressed) and the new page plays its "in" animation.
    ///
    /// Rules, as in MixRadio:
    ///   hub -> page        hub turnstiles out, page turnstiles in
    ///   page -> hub (back) page turnstiles out, hub turnstiles back in
    ///   page -> page       slide down + fade out, slide up + fade in (both directions)
    /// Timings: turnstile in 0.35 s, out 0.25 s, exponential ease (exponent 6), rotating
    /// about the left edge; slide 150 px, in 0.35 s, out 0.25 s.
    /// </summary>
    /// <summary>A page that lands its own parts after a continuum navigation (see Nav.Go).</summary>
    public interface IContinuumTarget
    {
        void LandContinuum();
    }

    public static class Nav
    {
        private enum Anim { TurnForwardIn, TurnForwardOut, TurnBackwardIn, TurnBackwardOut, SlideUpIn, SlideDownOut }

        private static bool _busy;

        private static Frame Frame => Window.Current.Content as Frame;

        /// <summary>
        /// Navigates to a page. With <paramref name="continuum"/> (the tile or text that was
        /// tapped) it plays WP8's continuum instead: that element drops away while the page fades,
        /// then the new page fades in and, if it is an <see cref="IContinuumTarget"/>, lands its
        /// own parts one after another.
        /// </summary>
        public static void Go(Type page, object parameter = null, UIElement continuum = null)
        {
            var f = Frame;
            if (f == null || _busy) return;
            var from = f.Content as UIElement;
            bool fromHub = f.Content is MainPage;
            _busy = true;
            if (continuum != null)
            {
                GoContinuum(f, from, page, parameter, continuum);
                return;
            }
            Play(from, fromHub ? Anim.TurnForwardOut : Anim.SlideDownOut, () =>
            {
                try
                {
                    f.Navigate(page, parameter, new SuppressNavigationTransitionInfo());
                }
                catch (Exception e)
                {
                    // Stay on the old page, visible again.
                    System.Diagnostics.Debug.WriteLine("navigation failed: " + e);
                    ErrorLog.Append(e);
                    Reset(from);
                    _busy = false;
                    return;
                }
                Play(f.Content as UIElement, fromHub ? Anim.TurnForwardIn : Anim.SlideUpIn, Done);
            });
        }

        /// <summary>Animated back. Returns false when there is nowhere to go back to.</summary>
        public static bool Back()
        {
            var f = Frame;
            if (f == null || !f.CanGoBack) return false;
            if (_busy) return true;
            var from = f.Content as UIElement;
            bool toHub = f.BackStack.Count > 0 && f.BackStack[f.BackStack.Count - 1].SourcePageType == typeof(MainPage);
            _busy = true;
            Play(from, toHub ? Anim.TurnBackwardOut : Anim.SlideDownOut, () =>
            {
                f.GoBack(new SuppressNavigationTransitionInfo());
                Play(f.Content as UIElement, toHub ? Anim.TurnBackwardIn : Anim.SlideUpIn, Done);
            });
            return true;
        }

        /// <summary>
        /// The title bar's home button: back to the hub in one step (MixRadio navigated to
        /// MainPage). Pages between here and the hub are dropped from the back stack first.
        /// </summary>
        public static void Home()
        {
            var f = Frame;
            if (f == null || _busy || f.Content is MainPage) return;
            int hub = -1;
            for (int i = 0; i < f.BackStack.Count; i++)
                if (f.BackStack[i].SourcePageType == typeof(MainPage)) hub = i;
            if (hub < 0)
            {
                Go(typeof(MainPage));
                return;
            }
            while (f.BackStack.Count > hub + 1) f.BackStack.RemoveAt(f.BackStack.Count - 1);
            Back();
        }

        private static void GoContinuum(Frame f, UIElement from, Type page, object parameter, UIElement el)
        {
            int left = 2;
            Action next = () =>
            {
                if (--left > 0) return;
                try
                {
                    f.Navigate(page, parameter, new SuppressNavigationTransitionInfo());
                }
                catch (Exception e)
                {
                    System.Diagnostics.Debug.WriteLine("navigation failed: " + e);
                    ErrorLog.Append(e);
                    Reset(from);
                    Motion.Restore(el);
                    _busy = false;
                    return;
                }
                // The old page may be the cached hub: put the tapped tile back for next time.
                Reset(from);
                Motion.Restore(el);
                var to = f.Content as UIElement;
                if (to == null) { _busy = false; return; }
                (to as IContinuumTarget)?.LandContinuum();
                Motion.Fade(to, 0, 1, 0.15, Done);
            };
            Motion.FlyOut(el, next);
            if (from == null) next();
            else Motion.Fade(from, 1, 0, 0.22, next);
        }

        private static void Done() => _busy = false;

        private static void Play(UIElement el, Anim kind, Action done)
        {
            if (el == null) { done(); return; }
            Reset(el);
            var sb = new Storyboard();
            bool turnstile = kind <= Anim.TurnBackwardOut;
            bool isIn = kind == Anim.TurnForwardIn || kind == Anim.TurnBackwardIn || kind == Anim.SlideUpIn;

            if (turnstile)
            {
                el.Projection = new PlaneProjection { CenterOfRotationX = 0 };
                double from, to, secs;
                switch (kind)
                {
                    case Anim.TurnForwardIn: from = -80; to = 0; secs = 0.35; break;
                    case Anim.TurnForwardOut: from = 0; to = 50; secs = 0.25; break;
                    case Anim.TurnBackwardIn: from = 50; to = 0; secs = 0.35; break;
                    default: from = 0; to = -80; secs = 0.25; break; // TurnBackwardOut
                }
                sb.Children.Add(Ease(el, "(UIElement.Projection).(PlaneProjection.RotationY)", from, to, secs,
                    isIn ? EasingMode.EaseOut : EasingMode.EaseIn));
                if (!isIn) sb.Children.Add(HideAtEnd(el, secs));
            }
            else
            {
                el.RenderTransform = new CompositeTransform();
                if (isIn)
                {
                    sb.Children.Add(Ease(el, "(UIElement.RenderTransform).(CompositeTransform.TranslateY)", 150, 0, 0.35, EasingMode.EaseOut));
                    sb.Children.Add(Ease(el, "Opacity", 0, 1, 0.35, EasingMode.EaseOut));
                }
                else
                {
                    sb.Children.Add(Ease(el, "(UIElement.RenderTransform).(CompositeTransform.TranslateY)", 0, 150, 0.25, EasingMode.EaseIn));
                    sb.Children.Add(Ease(el, "Opacity", 1, 0, 0.25, EasingMode.EaseIn));
                }
            }

            sb.Completed += (s, e) =>
            {
                // Stop so the animated values no longer override local values (the hub page is
                // cached and reused), then leave the element in its final state.
                sb.Stop();
                if (isIn) Reset(el);
                else el.Opacity = 0;
                done();
            };
            sb.Begin();
        }

        private static void Reset(UIElement el)
        {
            if (el == null) return;
            el.Opacity = 1;
            el.Projection = null;
            el.RenderTransform = null;
        }

        private static DoubleAnimationUsingKeyFrames Ease(UIElement el, string path, double from, double to,
            double secs, EasingMode mode)
        {
            var a = new DoubleAnimationUsingKeyFrames();
            a.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = TimeSpan.Zero, Value = from });
            a.KeyFrames.Add(new EasingDoubleKeyFrame
            {
                KeyTime = TimeSpan.FromSeconds(secs),
                Value = to,
                EasingFunction = new ExponentialEase { EasingMode = mode, Exponent = 6 },
            });
            Storyboard.SetTarget(a, el);
            Storyboard.SetTargetProperty(a, path);
            return a;
        }

        private static DoubleAnimationUsingKeyFrames HideAtEnd(UIElement el, double secs)
        {
            var a = new DoubleAnimationUsingKeyFrames();
            a.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = TimeSpan.FromSeconds(secs), Value = 0 });
            Storyboard.SetTarget(a, el);
            Storyboard.SetTargetProperty(a, "Opacity");
            return a;
        }
    }
}
