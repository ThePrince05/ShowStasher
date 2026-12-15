using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ShowStasher.Viewer.Models;
using ShowStasher.Viewer.Services;
using System.Collections.ObjectModel;
using System.Threading.Tasks;

namespace ShowStasher.Viewer.MVVM.ViewModels
{
    public partial class MatchPickerViewModel : ObservableObject
    {
        private readonly TmdbClient _tmdb;
        private readonly string _mediaType;

        [ObservableProperty] private string _searchText;
        [ObservableProperty] private TmdbCandidate? _selectedCandidate;
        [ObservableProperty] private string _statusText = "Search TMDb, then pick the correct match.";
        [ObservableProperty] private bool _isSearching;

        public ObservableCollection<TmdbCandidate> Results { get; } = new();

        public MatchPickerViewModel(LibraryTitle title, TmdbClient tmdb)
        {
            _tmdb = tmdb;
            _mediaType = title.TmdbMediaType;
            _searchText = title.ParsedTitleOrFolder();
        }

        [RelayCommand]
        private async Task SearchAsync()
        {
            if (string.IsNullOrWhiteSpace(SearchText)) return;
            IsSearching = true;
            StatusText = "Searching TMDb…";
            try
            {
                var results = await _tmdb.SearchAsync(SearchText.Trim(), _mediaType);
                Results.Clear();
                foreach (var r in results) Results.Add(r);
                StatusText = results.Count == 0
                    ? "No TMDb results. Try a different title."
                    : $"{results.Count} result(s) — double-click or pick one and confirm.";
            }
            finally { IsSearching = false; }
        }
    }
}
