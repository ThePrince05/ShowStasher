using ShowStasher.Viewer.MVVM.ViewModels;
using System.Windows;
using System.Windows.Controls;

namespace ShowStasher.Viewer.MVVM.Views
{
    public partial class BrowseView : System.Windows.Controls.UserControl
    {
        public BrowseView() => InitializeComponent();

        private int _restoreAttempts;

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (DataContext is BrowseViewModel vm && vm.PendingScrollOffset > 0)
            {
                _restoreAttempts = 0;
                LayoutUpdated += OnLayoutUpdatedRestore;
            }
        }

        private void OnLayoutUpdatedRestore(object? sender, System.EventArgs e)
        {
            if (DataContext is not BrowseViewModel vm || vm.PendingScrollOffset <= 0)
            {
                LayoutUpdated -= OnLayoutUpdatedRestore;
                return;
            }
            BrowseScroller.ScrollToVerticalOffset(vm.PendingScrollOffset);
            if (System.Math.Abs(BrowseScroller.VerticalOffset - vm.PendingScrollOffset) < 1 || ++_restoreAttempts > 300)
            {
                vm.ScrollOffset = BrowseScroller.VerticalOffset;
                vm.PendingScrollOffset = 0;
                LayoutUpdated -= OnLayoutUpdatedRestore;
            }
        }

        private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (DataContext is BrowseViewModel vm && vm.PendingScrollOffset <= 0)
                vm.ScrollOffset = e.VerticalOffset;
        }
    }
}
