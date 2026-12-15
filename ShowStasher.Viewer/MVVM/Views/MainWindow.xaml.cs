using ShowStasher.Viewer.MVVM.ViewModels;
using System.ComponentModel;
using System.Windows;

namespace ShowStasher.Viewer.MVVM.Views
{
    public partial class MainWindow : Window
    {
        public MainWindow()
        {
            InitializeComponent();
            DataContext = new MainViewModel();
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            if (DataContext is MainViewModel vm) vm.Dispose();
            base.OnClosing(e);
        }
    }
}
