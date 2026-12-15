using ShowStasher.Viewer.MVVM.ViewModels;
using System.Windows;
using System.Windows.Controls;

namespace ShowStasher.Viewer.MVVM.Views
{
    public partial class BrowseView : System.Windows.Controls.UserControl
    {
        public BrowseView() => InitializeComponent();

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (DataContext is BrowseViewModel vm && vm.ScrollOffset > 0)
                BrowseScroller.ScrollToVerticalOffset(vm.ScrollOffset);
        }

        private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (DataContext is BrowseViewModel vm)
                vm.ScrollOffset = e.VerticalOffset;
        }
    }
}
