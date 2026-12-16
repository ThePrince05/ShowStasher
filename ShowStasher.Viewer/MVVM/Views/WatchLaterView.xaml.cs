using ShowStasher.Viewer.MVVM.ViewModels;
using System.Windows;
using System.Windows.Controls;

namespace ShowStasher.Viewer.MVVM.Views
{
    public partial class WatchLaterView : System.Windows.Controls.UserControl
    {
        public WatchLaterView() => InitializeComponent();

        private int _restoreAttempts;

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (DataContext is WatchLaterViewModel vm && vm.PendingScrollOffset > 0)
            {
                _restoreAttempts = 0;
                LayoutUpdated += OnLayoutUpdatedRestore;
            }
        }

        private void OnLayoutUpdatedRestore(object? sender, System.EventArgs e)
        {
            if (DataContext is not WatchLaterViewModel vm || vm.PendingScrollOffset <= 0)
            {
                LayoutUpdated -= OnLayoutUpdatedRestore;
                return;
            }
            WatchLaterScroller.ScrollToVerticalOffset(vm.PendingScrollOffset);
            if (System.Math.Abs(WatchLaterScroller.VerticalOffset - vm.PendingScrollOffset) < 1 || ++_restoreAttempts > 300)
            {
                vm.ScrollOffset = WatchLaterScroller.VerticalOffset;
                vm.PendingScrollOffset = 0;
                LayoutUpdated -= OnLayoutUpdatedRestore;
            }
        }

        private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (DataContext is WatchLaterViewModel vm && vm.PendingScrollOffset <= 0)
                vm.ScrollOffset = e.VerticalOffset;
        }
    }
}
