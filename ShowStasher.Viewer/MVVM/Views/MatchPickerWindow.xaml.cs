using ShowStasher.Viewer.Models;
using ShowStasher.Viewer.MVVM.ViewModels;
using ShowStasher.Viewer.Services;
using System.Windows;
using System.Windows.Input;

namespace ShowStasher.Viewer.MVVM.Views
{
    public partial class MatchPickerWindow : Window
    {
        private readonly MatchPickerViewModel _vm;

        public TmdbCandidate? SelectedCandidate => _vm.SelectedCandidate;

        public MatchPickerWindow(LibraryTitle title, TmdbClient tmdb)
        {
            InitializeComponent();
            _vm = new MatchPickerViewModel(title, tmdb);
            DataContext = _vm;
            Loaded += async (_, _) => await _vm.SearchCommand.ExecuteAsync(null);
        }

        private void Confirm_Click(object sender, RoutedEventArgs e)
        {
            if (_vm.SelectedCandidate == null)
            {
                System.Windows.MessageBox.Show(this, "Pick a result first.", "Find TMDb match", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            DialogResult = true;
            Close();
        }

        private void ResultsList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (_vm.SelectedCandidate != null)
            {
                DialogResult = true;
                Close();
            }
        }
    }
}
