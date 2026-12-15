using ShowStasher.Viewer.MVVM.ViewModels;
using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;

namespace ShowStasher.Viewer.MVVM.Views
{
    // Custom chrome mirrors the organiser's MainWindow: drag by the header,
    // min/max/close title-bar buttons, and an 8px inset while maximised so the
    // rounded root border is not clipped by the screen edges.
    public partial class MainWindow : Window
    {
        public MainWindow()
        {
            InitializeComponent();
            DataContext = new MainViewModel();
            StateChanged += OnStateChanged;
        }

        private void OnStateChanged(object? sender, EventArgs e)
        {
            if (WindowState == WindowState.Maximized)
            {
                RootBorder.BorderThickness = new Thickness(8);
                MaximizeButton.ToolTip = "Restore";
            }
            else
            {
                RootBorder.BorderThickness = new Thickness(1);
                MaximizeButton.ToolTip = "Maximize";
            }
        }

        private void TitleBar_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.LeftButton == MouseButtonState.Pressed)
            {
                if (e.ClickCount == 2)
                {
                    ToggleMaximize();
                    return;
                }
                try { DragMove(); } catch (InvalidOperationException) { /* not in a drag-able state */ }
            }
        }

        private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

        private void MaximizeRestore_Click(object sender, RoutedEventArgs e) => ToggleMaximize();

        private void ToggleMaximize() =>
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        protected override void OnClosing(CancelEventArgs e)
        {
            if (DataContext is MainViewModel vm) vm.Dispose();
            base.OnClosing(e);
        }
    }
}
