using ShowStasher.Viewer.MVVM.ViewModels;
using System.Windows;
using System.Windows.Controls;

namespace ShowStasher.Viewer.MVVM.Views
{
    public partial class WatchLaterView : System.Windows.Controls.UserControl
    {
        public WatchLaterView() => InitializeComponent();

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (DataContext is WatchLaterViewModel vm && vm.ScrollOffset > 0)
                WatchLaterScroller.ScrollToVerticalOffset(vm.ScrollOffset);
        }

        private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (DataContext is WatchLaterViewModel vm)
                vm.ScrollOffset = e.VerticalOffset;
        }
    }
}
