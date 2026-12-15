using ShowStasher.Viewer.MVVM.ViewModels;
using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace ShowStasher.Viewer.MVVM.Views
{
    public partial class DetailView : System.Windows.Controls.UserControl
    {
        private bool _webViewReady;
        private bool _webViewFailed;
        private Task? _webViewInitTask;

        public DetailView()
        {
            InitializeComponent();
            Loaded += OnLoaded;
            DataContextChanged += OnDataContextChanged;
        }

        private async void OnLoaded(object sender, RoutedEventArgs e)
        {
            await EnsureWebViewAsync();
        }

        private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (e.OldValue is DetailViewModel oldVm)
                oldVm.PropertyChanged -= OnViewModelPropertyChanged;
            if (e.NewValue is DetailViewModel newVm)
                newVm.PropertyChanged += OnViewModelPropertyChanged;
        }

        private async void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(DetailViewModel.TrailerUri))
            {
                ApplyTrailerSource();
                return;
            }

            if (e.PropertyName == nameof(DetailViewModel.TrailerVisible) &&
                DataContext is DetailViewModel vm && vm.TrailerVisible)
            {
                await EnsureWebViewAsync();
                ApplyTrailerSource();
            }
        }

        private void ApplyTrailerSource()
        {
            if (!_webViewReady) return;
            if (DataContext is DetailViewModel vm && vm.TrailerUri != null &&
                TrailerWebView.Source != vm.TrailerUri)
            {
                TrailerWebView.Source = vm.TrailerUri;
            }
        }

        private async Task EnsureWebViewAsync()
        {
            if (_webViewReady || _webViewFailed) return;
            // Loaded + TrailerVisible can race here; share one in-flight init
            // instead of calling EnsureCoreWebView2Async concurrently.
            _webViewInitTask ??= InitWebViewAsync();
            await _webViewInitTask;
        }

        private async Task InitWebViewAsync()
        {
            try
            {
                await TrailerWebView.EnsureCoreWebView2Async(null);
                _webViewReady = true;
                TrailerFallback.Visibility = Visibility.Collapsed;
                TrailerWebView.Visibility = Visibility.Visible;
                ApplyTrailerSource();
            }
            catch (Exception)
            {
                _webViewFailed = true;
                TrailerWebView.Visibility = Visibility.Collapsed;
                TrailerFallback.Visibility = Visibility.Visible;
            }
        }
    }
}
