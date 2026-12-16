using ShowStasher.Viewer.MVVM.ViewModels;
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ShowStasher.Viewer.MVVM.Views
{
    public partial class HomeView : System.Windows.Controls.UserControl
    {
        public HomeView() => InitializeComponent();

        // Restore/remember scroll position across navigation (Back button).
        // Content can still be growing during restore (posters/rails loading),
        // so retry on layout passes until the target offset is reachable.
        private int _restoreAttempts;

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (DataContext is HomeViewModel vm && vm.PendingScrollOffset > 0)
            {
                _restoreAttempts = 0;
                LayoutUpdated += OnLayoutUpdatedRestore;
            }
        }

        private void OnLayoutUpdatedRestore(object? sender, EventArgs e)
        {
            if (DataContext is not HomeViewModel vm || vm.PendingScrollOffset <= 0)
            {
                LayoutUpdated -= OnLayoutUpdatedRestore;
                return;
            }
            HomeScroller.ScrollToVerticalOffset(vm.PendingScrollOffset);
            if (Math.Abs(HomeScroller.VerticalOffset - vm.PendingScrollOffset) < 1 || ++_restoreAttempts > 300)
            {
                vm.ScrollOffset = HomeScroller.VerticalOffset;
                vm.PendingScrollOffset = 0;
                LayoutUpdated -= OnLayoutUpdatedRestore;
            }
        }

        private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (DataContext is HomeViewModel vm && vm.PendingScrollOffset <= 0)
                vm.ScrollOffset = e.VerticalOffset;
        }

        // Mouse-wheel over a horizontal poster rail was swallowed by the rail's
        // own (horizontal) ScrollViewer, so the page wouldn't scroll down while
        // the cursor rested on a rail - i.e. most of the home screen. Redirect
        // wheel ticks that start inside a rail to the page scroller instead.
        private void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (e.Delta == 0) return;
            if (!IsInsideRail(e.OriginalSource as DependencyObject)) return;

            const double lines = 3; // Windows default wheel lines per notch
            double notches = Math.Abs(e.Delta) / 120.0;
            double offsetDelta = lines * 16 * notches * (e.Delta > 0 ? -1 : 1);
            HomeScroller.ScrollToVerticalOffset(
                Math.Max(0, HomeScroller.VerticalOffset + offsetDelta));
            e.Handled = true;
        }

        private static bool IsInsideRail(DependencyObject? source)
        {
            // Note: the rail's OWN internal ScrollViewer sits between the cards
            // and the ListBox in the visual tree, so we must walk past ScrollViewers
            // and only decide once we've seen (or not seen) a ListBox ancestor.
            bool insideListBox = false;
            for (DependencyObject? current = source; current != null; current = VisualTreeHelper.GetParent(current))
            {
                if (current is System.Windows.Controls.ListBox) insideListBox = true;
                if (current is HomeView) break;
            }
            return insideListBox;
        }
    }
}
