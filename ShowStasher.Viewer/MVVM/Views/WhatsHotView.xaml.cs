using ShowStasher.Viewer.MVVM.ViewModels;
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ShowStasher.Viewer.MVVM.Views
{
    public partial class WhatsHotView : System.Windows.Controls.UserControl
    {
        public WhatsHotView() => InitializeComponent();

        private int _restoreAttempts;

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (DataContext is WhatsHotViewModel vm && vm.PendingScrollOffset > 0)
            {
                _restoreAttempts = 0;
                LayoutUpdated += OnLayoutUpdatedRestore;
            }
        }

        private void OnLayoutUpdatedRestore(object? sender, EventArgs e)
        {
            if (DataContext is not WhatsHotViewModel vm || vm.PendingScrollOffset <= 0)
            {
                LayoutUpdated -= OnLayoutUpdatedRestore;
                return;
            }
            HotScroller.ScrollToVerticalOffset(vm.PendingScrollOffset);
            if (Math.Abs(HotScroller.VerticalOffset - vm.PendingScrollOffset) < 1 || ++_restoreAttempts > 300)
            {
                vm.ScrollOffset = HotScroller.VerticalOffset;
                vm.PendingScrollOffset = 0;
                LayoutUpdated -= OnLayoutUpdatedRestore;
            }
        }

        private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (DataContext is WhatsHotViewModel vm && vm.PendingScrollOffset <= 0)
                vm.ScrollOffset = e.VerticalOffset;
        }

        // Same rail wheel-redirect as Home/Detail: wheel ticks over a horizontal
        // poster rail scroll the page vertically instead of being swallowed.
        private void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (e.Delta == 0) return;
            if (!IsInsideRail(e.OriginalSource as DependencyObject)) return;

            const double lines = 3;
            double notches = Math.Abs(e.Delta) / 120.0;
            double offsetDelta = lines * 16 * notches * (e.Delta > 0 ? -1 : 1);
            HotScroller.ScrollToVerticalOffset(Math.Max(0, HotScroller.VerticalOffset + offsetDelta));
            e.Handled = true;
        }

        private static bool IsInsideRail(DependencyObject? source)
        {
            bool insideListBox = false;
            for (DependencyObject? current = source; current != null; current = VisualTreeHelper.GetParent(current))
            {
                if (current is System.Windows.Controls.ListBox) insideListBox = true;
                if (current is WhatsHotView) break;
            }
            return insideListBox;
        }
    }
}
