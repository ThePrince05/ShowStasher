using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ShowStasher.Viewer.Models;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace ShowStasher.Viewer.MVVM.ViewModels
{
    public partial class BrowseViewModel : ObservableObject
    {
        private const int PageSize = 96;

        private readonly MainViewModel _owner;
        private List<LibraryTitle> _filtered = new();
        private bool _applyingProgrammatic;

        [ObservableProperty] private string _searchText = string.Empty;
        [ObservableProperty] private string _typeFilter = "All";
        [ObservableProperty] private string _sortMode = "Title";
        [ObservableProperty] private string _genreFilter = "All";
        [ObservableProperty] private bool _onlyMatched;
        [ObservableProperty] private string _statusLine = string.Empty;

        public ObservableCollection<LibraryTitle> Items { get; } = new();
        public ObservableCollection<string> GenresAvailable { get; } = new() { "All" };
        public IReadOnlyList<string> TypeFilters { get; } = new[] { "All", "Movie", "Series" };
        public IReadOnlyList<string> SortModes { get; } = new[] { "Title", "Year", "Rating", "Recent" };

        public bool HasMore => Items.Count < _filtered.Count;
        public string Heading => TypeFilter switch
        {
            "Movie" => "Movies",
            "Series" => "TV Series",
            _ => "All Titles",
        };

        public BrowseViewModel(MainViewModel owner) => _owner = owner;

        [RelayCommand]
        private void OpenTitle(LibraryTitle? title) => _owner.OpenTitle(title);

        [RelayCommand]
        private void LoadMore() => AppendNextPage();

        [RelayCommand]
        private void ClearFilters()
        {
            _applyingProgrammatic = true;
            SearchText = string.Empty;
            TypeFilter = "All";
            GenreFilter = "All";
            SortMode = "Title";
            OnlyMatched = false;
            _owner.SearchText = string.Empty;
            _applyingProgrammatic = false;
            ApplyFilters();
        }

        public void SetTypeFilter(string type)
        {
            if (TypeFilter == type) { ApplyFilters(); return; }
            TypeFilter = type; // partial handler applies filters
        }

        partial void OnSearchTextChanged(string value)
        {
            if (!_applyingProgrammatic && _owner.SearchText != value)
                _owner.SearchText = value; // MainViewModel mirrors back safely (equality guard)
            if (!_applyingProgrammatic) ApplyFilters();
        }

        partial void OnTypeFilterChanged(string value)
        {
            OnPropertyChanged(nameof(Heading));
            if (!_applyingProgrammatic) ApplyFilters();
        }

        partial void OnSortModeChanged(string value) { if (!_applyingProgrammatic) ApplyFilters(); }
        partial void OnGenreFilterChanged(string value) { if (!_applyingProgrammatic) ApplyFilters(); }
        partial void OnOnlyMatchedChanged(bool value) { if (!_applyingProgrammatic) ApplyFilters(); }

        // TMDb splits genres differently per media type: movies get separate
        // "Fantasy" and "Science Fiction", series get the combined
        // "Sci-Fi & Fantasy". Exact matching made Fantasy filtering hide most
        // series. These overlapping groups make Fantasy <-> Sci-Fi & Fantasy
        // (and Science Fiction <-> Sci-Fi & Fantasy) match in both directions.
        private static readonly string[][] GenreGroups =
        {
            new[] { "Fantasy", "Sci-Fi & Fantasy" },
            new[] { "Science Fiction", "Sci-Fi", "Sci-Fi & Fantasy" },
        };

        public static bool GenreMatches(IEnumerable<string> titleGenres, string selectedGenre)
        {
            if (string.IsNullOrWhiteSpace(selectedGenre) ||
                string.Equals(selectedGenre, "All", StringComparison.OrdinalIgnoreCase))
                return true;
            if (titleGenres == null) return false;

            var genres = titleGenres.ToList();
            if (genres.Any(g => string.Equals(g, selectedGenre, StringComparison.OrdinalIgnoreCase)))
                return true;

            foreach (var group in GenreGroups)
            {
                bool selectedInGroup = group.Any(g => string.Equals(g, selectedGenre, StringComparison.OrdinalIgnoreCase));
                if (!selectedInGroup) continue;
                if (genres.Any(g => group.Any(a => string.Equals(a, g, StringComparison.OrdinalIgnoreCase))))
                    return true;
            }
            return false;
        }

        public void RefreshGenres()
        {
            var genres = _owner.LibrarySnapshot()
                .SelectMany(t => t.Genres)
                .Where(g => !string.IsNullOrWhiteSpace(g))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g, StringComparer.OrdinalIgnoreCase)
                .ToList();

            System.Windows.Application.Current?.Dispatcher.InvokeAsync(() =>
            {
                string selected = GenreFilter;
                GenresAvailable.Clear();
                GenresAvailable.Add("All");
                foreach (string g in genres) GenresAvailable.Add(g);
                if (selected != "All" && !genres.Contains(selected, StringComparer.OrdinalIgnoreCase))
                    GenreFilter = "All";
                else if (selected != GenreFilter)
                    GenreFilter = selected;

                // Newly enriched titles gained genres since the current results
                // were computed - recompute so they appear under the active filter
                // without the user having to touch it again.
                ApplyFilters();
            });
        }

        public void ApplyFilters()
        {
            var library = _owner.LibrarySnapshot();
            IEnumerable<LibraryTitle> query = library;

            if (TypeFilter == "Movie") query = query.Where(t => t.Type == "Movie");
            else if (TypeFilter == "Series") query = query.Where(t => t.Type == "Series");

            if (OnlyMatched) query = query.Where(t => t.TmdbId.HasValue);

            if (!string.IsNullOrWhiteSpace(GenreFilter) && GenreFilter != "All")
            {
                string selected = GenreFilter;
                query = query.Where(t => GenreMatches(t.Genres, selected));
            }

            if (!string.IsNullOrWhiteSpace(SearchText))
            {
                string needle = SearchText.Trim();
                query = query.Where(t =>
                    t.DisplayTitle.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                    t.ParsedTitle.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                    t.FolderTitle.Contains(needle, StringComparison.OrdinalIgnoreCase));
            }

            query = SortMode switch
            {
                "Year" => query.OrderByDescending(t => t.Year ?? t.ParsedYear ?? 0).ThenBy(t => t.DisplayTitle, StringComparer.OrdinalIgnoreCase),
                "Rating" => query.OrderByDescending(t => t.Rating ?? -1).ThenBy(t => t.DisplayTitle, StringComparer.OrdinalIgnoreCase),
                "Recent" => query.OrderByDescending(t => t.AddedDate),
                _ => query.OrderBy(t => t.DisplayTitle, StringComparer.OrdinalIgnoreCase),
            };

            _filtered = query.ToList();

            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            Action rebuild = () =>
            {
                // Release decoded posters for cards leaving the grid so paging
                // through the whole library doesn't retain every bitmap forever.
                // (They reload on demand when shown again.)
                var keep = new System.Collections.Generic.HashSet<LibraryTitle>(_filtered.Take(PageSize));
                foreach (var old in Items)
                {
                    if (!keep.Contains(old)) old.PosterImage = null;
                }
                Items.Clear();
                AppendNextPageInternal();
                UpdateStatus();
            };
            if (dispatcher != null && !dispatcher.CheckAccess())
                dispatcher.InvokeAsync(rebuild);
            else
                rebuild();
        }

        private void AppendNextPage() => AppendNextPageInternal();

        private void AppendNextPageInternal()
        {
            var next = _filtered.Skip(Items.Count).Take(PageSize).ToList();
            foreach (var t in next) Items.Add(t);
            _owner.RequestPosters(next);
            UpdateStatus();
            OnPropertyChanged(nameof(HasMore));
        }

        private void UpdateStatus()
        {
            StatusLine = _filtered.Count == 0
                ? "No titles match your filters."
                : $"Showing {Items.Count:N0} of {_filtered.Count:N0} titles";
        }
    }
}
