using ShowStasher.Viewer.MVVM.ViewModels;
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ShowStasher.Viewer.MVVM.Views
{
    public partial class DetailView : System.Windows.Controls.UserControl
    {
        public DetailView() => InitializeComponent();

        // Capture only: returning to a detail title starts at the top, but the
        // outgoing title's offset is recorded in the back-stack entry.
        private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (DataContext is DetailViewModel vm)
                vm.ScrollOffset = e.VerticalOffset;
        }

        // Same rail wheel-redirect as Home: ticks starting over the cast rail or
        // "More like this" rail must scroll the page, not vanish into the rail's
        // horizontal ScrollViewer.
        private void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (e.Delta == 0) return;
            if (!IsInsideRail(e.OriginalSource as DependencyObject)) return;

            const double lines = 3; // Windows default wheel lines per notch
            double notches = Math.Abs(e.Delta) / 120.0;
            double offsetDelta = lines * 16 * notches * (e.Delta > 0 ? -1 : 1);
            DetailScroller.ScrollToVerticalOffset(
                Math.Max(0, DetailScroller.VerticalOffset + offsetDelta));
            e.Handled = true;
        }

        private static bool IsInsideRail(DependencyObject? source)
        {
            // The rail's own internal ScrollViewer sits between the content and
            // the ListBox, so walk the whole chain and only decide on a ListBox.
            bool insideListBox = false;
            for (DependencyObject? current = source; current != null; current = VisualTreeHelper.GetParent(current))
            {
                if (current is System.Windows.Controls.ListBox) insideListBox = true;
                if (current is DetailView) break;
            }
            return insideListBox;
        }
    }
}
