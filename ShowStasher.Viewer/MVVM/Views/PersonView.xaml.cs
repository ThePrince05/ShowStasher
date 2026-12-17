using ShowStasher.Viewer.MVVM.ViewModels;
using System;
using System.Windows;
using System.Windows.Controls;

namespace ShowStasher.Viewer.MVVM.Views
{
    public partial class PersonView : System.Windows.Controls.UserControl
    {
        public PersonView() => InitializeComponent();

        private int _restoreAttempts;

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (DataContext is PersonViewModel vm && vm.PendingScrollOffset > 0)
            {
                _restoreAttempts = 0;
                LayoutUpdated += OnLayoutUpdatedRestore;
            }
        }

        private void OnLayoutUpdatedRestore(object? sender, EventArgs e)
        {
            if (DataContext is not PersonViewModel vm || vm.PendingScrollOffset <= 0)
            {
                LayoutUpdated -= OnLayoutUpdatedRestore;
                return;
            }
            PersonScroller.ScrollToVerticalOffset(vm.PendingScrollOffset);
            if (Math.Abs(PersonScroller.VerticalOffset - vm.PendingScrollOffset) < 1 || ++_restoreAttempts > 300)
            {
                vm.ScrollOffset = PersonScroller.VerticalOffset;
                vm.PendingScrollOffset = 0;
                LayoutUpdated -= OnLayoutUpdatedRestore;
            }
        }

        private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (DataContext is PersonViewModel vm && vm.PendingScrollOffset <= 0)
                vm.ScrollOffset = e.VerticalOffset;
        }
    }
}
