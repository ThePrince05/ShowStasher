using ShowStasher.Viewer.MVVM.ViewModels;
using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace ShowStasher.Viewer.MVVM.Views
{
    // Custom chrome mirrors the organiser's MainWindow: drag by the header,
    // min/max/close title-bar buttons, and an 8px inset while maximised so the
    // rounded root border is not clipped by the screen edges.
    //
    // Placement: the window used to open with WindowStartupLocation=CenterScreen at
    // a fixed 1420x880, which at >100% display scaling is larger than the screen —
    // it centred partly off-screen, pushing the caption buttons out of reach.
    // Instead we size to 92% of the work area on first run and remember the
    // last position/size (clamped to the virtual screen) in Settings.
    public partial class MainWindow : Window
    {
        private const string KeyLeft = "ViewerWindowLeft";
        private const string KeyTop = "ViewerWindowTop";
        private const string KeyWidth = "ViewerWindowWidth";
        private const string KeyHeight = "ViewerWindowHeight";
        private const string KeyMaximized = "ViewerWindowMaximized";

        private bool _loadingDismissed;
        private double _lastCardWidth;

        public MainWindow()
        {
            InitializeComponent();
            DataContext = new MainViewModel();
            StateChanged += OnStateChanged;
            RestorePlacement();
            SizeChanged += OnSizeChanged;
            TaskbarItemInfo = new System.Windows.Shell.TaskbarItemInfo();
            if (ViewModel is MainViewModel vm)
                vm.PropertyChanged += OnViewModelPropertyChanged;
            UpdateTaskbarProgress();
        }

        private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MainViewModel.IsLoading) &&
                ViewModel?.IsLoading == false)
            {
                DismissLoadingOverlay();
            }
            if (e.PropertyName is nameof(MainViewModel.IsLoading)
                or nameof(MainViewModel.ProgressValue)
                or nameof(MainViewModel.IsBusy))
            {
                UpdateTaskbarProgress();
            }
        }

        // Taskbar progress mirrors startup: indeterminate while preparing,
        // a percentage during enrichment, and cleared once Home is ready.
        // Updates while minimized too, so the user can watch progress from the
        // taskbar without keeping the loading screen in front.
        private void UpdateTaskbarProgress()
        {
            var bar = TaskbarItemInfo;
            var vm = ViewModel;
            if (bar == null || vm == null) return;
            if (!vm.IsLoading)
            {
                bar.ProgressState = System.Windows.Shell.TaskbarItemProgressState.None;
                return;
            }
            double pct = Math.Clamp(vm.ProgressValue, 0, 100);
            bar.ProgressValue = pct / 100.0;
            bar.ProgressState = pct > 0
                ? System.Windows.Shell.TaskbarItemProgressState.Normal
                : System.Windows.Shell.TaskbarItemProgressState.Indeterminate;
        }

        private void DismissLoadingOverlay()
        {
            if (_loadingDismissed) return;
            _loadingDismissed = true;
            // Fade animations do not tick while minimized; collapse immediately
            // so restoring the window later does not show a stale loading screen.
            if (!IsVisible || WindowState == WindowState.Minimized)
            {
                LoadingOverlay.BeginAnimation(OpacityProperty, null);
                LoadingOverlay.Opacity = 0;
                LoadingOverlay.Visibility = Visibility.Collapsed;
                return;
            }
            var animation = new System.Windows.Media.Animation.DoubleAnimation(
                1.0, 0.0, new Duration(TimeSpan.FromMilliseconds(450)));
            animation.Completed += (_, _) => LoadingOverlay.Visibility = Visibility.Collapsed;
            LoadingOverlay.BeginAnimation(OpacityProperty, animation);
        }

        // Poster cards scale with window width so they stay readable on large
        // TVs viewed from across a room (150px on laptop widths up to 300px at
        // 4K-class widths), with title/meta type scaling to match.
        private void OnSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (ActualWidth < 200 || System.Windows.Application.Current == null) return;
            double cardWidth = Math.Clamp(ActualWidth / 8.5, 150, 300);
            if (Math.Abs(cardWidth - _lastCardWidth) < 2) return;
            _lastCardWidth = cardWidth;
            System.Windows.Application.Current.Resources["PosterCardWidth"] = cardWidth;
            System.Windows.Application.Current.Resources["PosterCardHeight"] = cardWidth * 1.5;
            System.Windows.Application.Current.Resources["PosterCardTitleFont"] = Math.Clamp(cardWidth / 11.5, 13, 20);
            System.Windows.Application.Current.Resources["PosterCardMetaFont"] = Math.Clamp(cardWidth / 15, 11, 14);
        }

        private MainViewModel? ViewModel => DataContext as MainViewModel;

        private void RestorePlacement()
        {
            var workArea = SystemParameters.WorkArea;
            double virtualLeft = SystemParameters.VirtualScreenLeft;
            double virtualTop = SystemParameters.VirtualScreenTop;
            double virtualRight = virtualLeft + SystemParameters.VirtualScreenWidth;
            double virtualBottom = virtualTop + SystemParameters.VirtualScreenHeight;

            // Never let MinWidth/MinHeight push the window off a small or scaled screen.
            MinWidth = Math.Min(900, workArea.Width);
            MinHeight = Math.Min(600, workArea.Height);

            var vm = ViewModel;
            string? savedLeft = vm?.Db?.GetSettingSync(KeyLeft);
            string? savedTop = vm?.Db?.GetSettingSync(KeyTop);
            string? savedWidth = vm?.Db?.GetSettingSync(KeyWidth);
            string? savedHeight = vm?.Db?.GetSettingSync(KeyHeight);

            // Placement is SAVED with InvariantCulture; it must be parsed the same
            // way — under comma-decimal locales (e.g. en-ZA) "1177.33" otherwise
            // fails to parse and the window silently falls back to centred defaults.
            var culture = System.Globalization.CultureInfo.InvariantCulture;
            if (double.TryParse(savedLeft, culture, out double left) &&
                double.TryParse(savedTop, culture, out double top) &&
                double.TryParse(savedWidth, culture, out double width) &&
                double.TryParse(savedHeight, culture, out double height))
            {
                Width = Math.Clamp(width, MinWidth, SystemParameters.VirtualScreenWidth);
                Height = Math.Clamp(height, MinHeight, SystemParameters.VirtualScreenHeight);
                // Keep at least part of the title bar reachable on some screen.
                Left = Math.Clamp(left, virtualLeft - Width + 160, virtualRight - 160);
                Top = Math.Clamp(top, virtualTop, virtualBottom - 60);
            }
            else
            {
                Width = Math.Clamp(workArea.Width * 0.92, MinWidth, workArea.Width);
                Height = Math.Clamp(workArea.Height * 0.92, MinHeight, workArea.Height);
                Left = workArea.Left + (workArea.Width - Width) / 2;
                Top = workArea.Top + (workArea.Height - Height) / 2;
            }

            if (vm?.Db?.GetSettingSync(KeyMaximized) == "true")
                WindowState = WindowState.Maximized;
        }

        private void SavePlacement()
        {
            var db = ViewModel?.Db;
            if (db == null) return;

            bool maximized = WindowState == WindowState.Maximized;
            Rect bounds = maximized ? RestoreBounds : new Rect(Left, Top, Width, Height);
            if (bounds.Width < MinWidth || bounds.Height < MinHeight) return;

            db.SaveWindowPlacementSync(bounds.Left, bounds.Top, bounds.Width, bounds.Height, maximized);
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
            // Dragging must never steal clicks from the header buttons
            // (Min/Max/Close, nav, Settings): if the press started on a button,
            // let the button handle it.
            if (IsOnButton(e.OriginalSource as DependencyObject)) return;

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

        private static bool IsOnButton(DependencyObject? source)
        {
            for (DependencyObject? current = source; current != null; current = VisualTreeHelper.GetParent(current))
            {
                if (current is System.Windows.Controls.Primitives.ButtonBase) return true;
            }
            return false;
        }

        private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

        private void MaximizeRestore_Click(object sender, RoutedEventArgs e) => ToggleMaximize();

        private void ToggleMaximize() =>
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        protected override void OnClosing(CancelEventArgs e)
        {
            SavePlacement();
            if (DataContext is MainViewModel vm) vm.Dispose();
            base.OnClosing(e);
        }
    }
}
