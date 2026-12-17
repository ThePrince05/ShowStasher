using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ListBox = System.Windows.Controls.ListBox;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;

namespace ShowStasher.Viewer.Behaviors
{
    /// <summary>
    /// Netflix-style drifting for horizontal poster rails. Attach to a ListBox
    /// with <c>beh:AutoScrollBehavior.Enabled="True"</c>.
    ///
    /// Only the first visible rail on a page drifts (the other enabled rails on
    /// the same window stay still), so a page with many rails isn't constantly in
    /// motion. The first rail slowly scrolls to the right; on reaching the end it
    /// pauses, glides back (ping-pong - no jarring jump back to the start) and
    /// repeats. It only moves while the rail actually overflows, pauses while the
    /// pointer or keyboard focus is over it, and briefly yields after manual
    /// wheel/key interaction. Mouse-wheel over rails is still redirected to the
    /// page scroller by HomeView/DetailView, so vertical reading is unaffected.
    ///
    /// PosterRail uses pixel scrolling (CanContentScroll=False) so the fractional
    /// offsets used here are smooth regardless of card width; rails are capped
    /// at ~18-24 items so giving up logical scrolling costs nothing.
    /// </summary>
    public static class AutoScrollBehavior
    {
        public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
            "Enabled", typeof(bool), typeof(AutoScrollBehavior), new PropertyMetadata(false, OnEnabledChanged));

        public static bool GetEnabled(DependencyObject element) => (bool)element.GetValue(EnabledProperty);
        public static void SetEnabled(DependencyObject element, bool value) => element.SetValue(EnabledProperty, value);

        private static readonly DependencyProperty ControllerProperty = DependencyProperty.RegisterAttached(
            "Controller", typeof(RailAutoScroller), typeof(AutoScrollBehavior), new PropertyMetadata(null));

        private static readonly List<RailAutoScroller> ActiveRails = new();

        private static void OnEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not ListBox listBox) return;
            var existing = (RailAutoScroller?)listBox.GetValue(ControllerProperty);
            if (e.NewValue is true)
            {
                if (existing != null) return;
                var controller = new RailAutoScroller(listBox);
                listBox.SetValue(ControllerProperty, controller);
                controller.Attach();
            }
            else
            {
                existing?.Dispose();
                listBox.ClearValue(ControllerProperty);
            }
        }

        private sealed class RailAutoScroller : IDisposable
        {
            private const double PixelsPerSecond = 34.0;
            private static readonly TimeSpan StartDelay = TimeSpan.FromSeconds(1.2);
            private static readonly TimeSpan EdgePause = TimeSpan.FromSeconds(1.8);
            private static readonly TimeSpan ResumeDelay = TimeSpan.FromMilliseconds(700);
            private static readonly TimeSpan InteractionPause = TimeSpan.FromSeconds(2.5);

            private readonly ListBox _listBox;
            private readonly DispatcherTimer _timer;
            private ScrollViewer? _scroller;
            private DateTime _lastTickUtc = DateTime.UtcNow;
            private DateTime _pauseUntilUtc;
            private int _direction = 1;
            private bool _attached;
            private bool _disposed;

            public RailAutoScroller(ListBox listBox)
            {
                _listBox = listBox;
                _timer = new DispatcherTimer(DispatcherPriority.Render)
                {
                    Interval = TimeSpan.FromMilliseconds(16),
                };
                _timer.Tick += OnTick;
                lock (ActiveRails) ActiveRails.Add(this);
            }

            public void Attach()
            {
                if (_attached || _disposed) return;
                _attached = true;
                _listBox.Loaded += OnLoaded;
                _listBox.Unloaded += OnUnloaded;
                _listBox.MouseLeave += OnMouseLeave;
                _listBox.PreviewMouseDown += OnUserInteraction;
                _listBox.PreviewMouseWheel += OnUserInteraction;
                _listBox.PreviewKeyDown += OnUserInteraction;
                if (_listBox.IsLoaded) Start();
            }

            private void OnLoaded(object sender, RoutedEventArgs e) => Start();

            private void Start()
            {
                if (_disposed) return;
                _scroller = null; // template may have been re-applied
                var now = DateTime.UtcNow;
                _lastTickUtc = now;
                _pauseUntilUtc = now + StartDelay;
                _direction = 1;
                _timer.Start();
            }

            private void OnUnloaded(object sender, RoutedEventArgs e)
            {
                _timer.Stop();
                _scroller = null;
            }

            private void OnMouseLeave(object sender, MouseEventArgs e)
            {
                // Grace period after the pointer leaves so a quick pass across
                // the row doesn't make it jump straight away.
                _pauseUntilUtc = DateTime.UtcNow + ResumeDelay;
                _lastTickUtc = DateTime.UtcNow;
            }

            private void OnUserInteraction(object sender, InputEventArgs e)
            {
                _pauseUntilUtc = DateTime.UtcNow + InteractionPause;
                _lastTickUtc = DateTime.UtcNow;
            }

            private void OnTick(object? sender, EventArgs e)
            {
                var now = DateTime.UtcNow;
                double elapsed = Math.Min(0.05, Math.Max(0.001, (now - _lastTickUtc).TotalSeconds));
                _lastTickUtc = now;

                if (_disposed || !_listBox.IsLoaded || !_listBox.IsVisible) return;
                if (!IsFirstVisibleRail()) return;
                if (_listBox.IsMouseOver || _listBox.IsKeyboardFocusWithin || now < _pauseUntilUtc) return;

                _scroller ??= FindScrollViewer(_listBox);
                if (_scroller == null) return;

                double max = _scroller.ScrollableWidth;
                if (double.IsNaN(max) || max <= 1) return;

                double offset = Math.Clamp(_scroller.HorizontalOffset, 0, max);
                if (_direction > 0 && offset >= max - 0.5)
                {
                    _direction = -1;
                    _pauseUntilUtc = now + EdgePause;
                    return;
                }
                if (_direction < 0 && offset <= 0.5)
                {
                    _direction = 1;
                    _pauseUntilUtc = now + EdgePause;
                    return;
                }

                double next = Math.Clamp(offset + _direction * PixelsPerSecond * elapsed, 0, max);
                _scroller.ScrollToHorizontalOffset(next);
            }

            /// <summary>
            /// True only for the topmost visible enabled rail in this window (page).
            /// Visibility is dynamic (rows appear as history loads, tabs switch
            /// sections), so this is re-evaluated every tick rather than latched.
            /// </summary>
            private bool IsFirstVisibleRail()
            {
                var window = Window.GetWindow(_listBox);
                if (window == null) return true;
                double myTop;
                try
                {
                    myTop = _listBox.TranslatePoint(new System.Windows.Point(0, 0), window).Y;
                }
                catch
                {
                    return true;
                }
                if (double.IsNaN(myTop)) return true;

                RailAutoScroller[] snapshot;
                lock (ActiveRails) snapshot = ActiveRails.ToArray();

                foreach (var other in snapshot)
                {
                    if (ReferenceEquals(other, this) || other._disposed) continue;
                    var rail = other._listBox;
                    if (!rail.IsLoaded || !rail.IsVisible) continue;
                    if (!ReferenceEquals(Window.GetWindow(rail), window)) continue;
                    try
                    {
                        double top = rail.TranslatePoint(new System.Windows.Point(0, 0), window).Y;
                        if (!double.IsNaN(top) && top < myTop - 0.5) return false;
                    }
                    catch
                    {
                        // A rail being re-templated cannot block this one.
                    }
                }
                return true;
            }

            private static ScrollViewer? FindScrollViewer(DependencyObject root)
            {
                int count = VisualTreeHelper.GetChildrenCount(root);
                for (int i = 0; i < count; i++)
                {
                    var child = VisualTreeHelper.GetChild(root, i);
                    if (child is ScrollViewer sv) return sv;
                    var nested = FindScrollViewer(child);
                    if (nested != null) return nested;
                }
                return null;
            }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                lock (ActiveRails) ActiveRails.Remove(this);
                _timer.Stop();
                _timer.Tick -= OnTick;
                if (_attached)
                {
                    _listBox.Loaded -= OnLoaded;
                    _listBox.Unloaded -= OnUnloaded;
                    _listBox.MouseLeave -= OnMouseLeave;
                    _listBox.PreviewMouseDown -= OnUserInteraction;
                    _listBox.PreviewMouseWheel -= OnUserInteraction;
                    _listBox.PreviewKeyDown -= OnUserInteraction;
                }
                _attached = false;
                _scroller = null;
            }
        }
    }
}
