using ShowStasher.Viewer.MVVM.ViewModels;
using System.Windows;
using Forms = System.Windows.Forms;

namespace ShowStasher.Viewer.MVVM.Views
{
    public partial class SettingsWindow : Window
    {
        private readonly MainViewModel _vm;

        public SettingsWindow(MainViewModel vm)
        {
            InitializeComponent();
            _vm = vm;
            DataContext = vm;
            MoviesPathBox.Text = vm.MoviesPath;
            TvPathBox.Text = vm.TvPath;
            ApiKeyBox.Password = vm.TmdbApiKey ?? string.Empty;
        }

        private void BrowseMovies_Click(object sender, RoutedEventArgs e) => BrowseInto(MoviesPathBox);
        private void BrowseTv_Click(object sender, RoutedEventArgs e) => BrowseInto(TvPathBox);

        private void BrowseInto(System.Windows.Controls.TextBox target)
        {
            using var dialog = new Forms.FolderBrowserDialog();
            if (dialog.ShowDialog() == Forms.DialogResult.OK)
                target.Text = dialog.SelectedPath;
        }

        private void Rescan_Click(object sender, RoutedEventArgs e)
        {
            _vm.RescanLibraryCommand.Execute(null);
            DialogResult = true;
            Close();
        }

        private async void Save_Click(object sender, RoutedEventArgs e)
        {
            await _vm.SaveSettingsAsync(MoviesPathBox.Text.Trim(), TvPathBox.Text.Trim(), ApiKeyBox.Password.Trim(), rescan: false);
            DialogResult = true;
            Close();
        }

        private async void SaveRescan_Click(object sender, RoutedEventArgs e)
        {
            await _vm.SaveSettingsAsync(MoviesPathBox.Text.Trim(), TvPathBox.Text.Trim(), ApiKeyBox.Password.Trim(), rescan: true);
            DialogResult = true;
            Close();
        }
    }
}
