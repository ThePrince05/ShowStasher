using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ShowStasher.Viewer.Models;
using ShowStasher.Viewer.Services;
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
        [ObservableProperty] private string _ratingFilter = "Any rating";
        [ObservableProperty] private string _yearFilter = "Any year";
        [ObservableProperty] private string _languageFilter = "All";
        [ObservableProperty] private string _searchField = "Everything";
        [ObservableProperty] private string _pgFilter = "Any parental rating";
        [ObservableProperty] private string _castFilter = string.Empty;
        [ObservableProperty] private string _runtimeFilter = "Any length";
        [ObservableProperty] private bool _animeOnly;
        [ObservableProperty] private bool _fourKOnly;
        [ObservableProperty] private bool _hideWatched;
        [ObservableProperty] private bool _onlyMatched;
        [ObservableProperty] private string _statusLine = string.Empty;
        [ObservableProperty] private double _scrollOffset;

        public double PendingScrollOffset { get; set; }

        public ObservableCollection<LibraryTitle> Items { get; } = new();
        public ObservableCollection<string> GenresAvailable { get; } = new() { "All" };
        public ObservableCollection<string> LanguagesAvailable { get; } = new() { "All" };
        public IReadOnlyList<string> TypeFilters { get; } = new[] { "All", "Movie", "Series" };
        public IReadOnlyList<string> SortModes { get; } = new[] { "Title", "Year", "Rating", "Popular", "Recent" };
        public IReadOnlyList<string> RatingFilters { get; } = new[] { "Any rating", "80% +", "70% +", "60% +", "50% +" };
        public IReadOnlyList<string> YearFilters { get; } = new[] { "Any year", "2020s", "2010s", "2000s", "1990s", "1980s", "Before 1980" };
        public IReadOnlyList<string> SearchFields { get; } = new[] { "Everything", "Title", "Cast", "Genre", "PG rating", "Keywords" };
        public IReadOnlyList<string> PgFilters { get; } = new[] { "Any parental rating", "A", "PG", "7", "13", "16", "18", "Unrated" };
        public IReadOnlyList<string> RuntimeFilters { get; } = new[] { "Any length", "Under 90 min", "90-119 min", "120-179 min", "180+ min" };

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
            RatingFilter = "Any rating";
            YearFilter = "Any year";
            LanguageFilter = "All";
            SearchField = "Everything";
            PgFilter = "Any parental rating";
            CastFilter = string.Empty;
            RuntimeFilter = "Any length";
            FourKOnly = false;
            AnimeOnly = false;
            HideWatched = false;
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
        partial void OnRatingFilterChanged(string value) { if (!_applyingProgrammatic) ApplyFilters(); }
        partial void OnYearFilterChanged(string value) { if (!_applyingProgrammatic) ApplyFilters(); }
        partial void OnLanguageFilterChanged(string value) { if (!_applyingProgrammatic) ApplyFilters(); }
        partial void OnSearchFieldChanged(string value) { if (!_applyingProgrammatic) ApplyFilters(); }
        partial void OnPgFilterChanged(string value) { if (!_applyingProgrammatic) ApplyFilters(); }
        partial void OnCastFilterChanged(string value) { if (!_applyingProgrammatic) ApplyFilters(); }
        partial void OnRuntimeFilterChanged(string value) { if (!_applyingProgrammatic) ApplyFilters(); }
        partial void OnAnimeOnlyChanged(bool value) { if (!_applyingProgrammatic) ApplyFilters(); }
        partial void OnFourKOnlyChanged(bool value) { if (!_applyingProgrammatic) ApplyFilters(); }
        partial void OnHideWatchedChanged(bool value) { if (!_applyingProgrammatic) ApplyFilters(); }
        partial void OnOnlyMatchedChanged(bool value) { if (!_applyingProgrammatic) ApplyFilters(); }

        /// <summary>"80% +" -> 80, "Any rating" -> null.</summary>
        public static int? ParseMinRating(string? filter)
        {
            if (string.IsNullOrWhiteSpace(filter)) return null;
            var digits = new string(filter.Where(char.IsDigit).ToArray());
            return int.TryParse(digits, out int value) && digits.Length > 0 ? value : null;
        }

        public static bool YearMatches(int? year, string? filter)
        {
            if (string.IsNullOrWhiteSpace(filter) ||
                string.Equals(filter, "Any year", StringComparison.OrdinalIgnoreCase))
                return true;
            if (!year.HasValue) return false;
            if (string.Equals(filter, "Before 1980", StringComparison.OrdinalIgnoreCase))
                return year.Value < 1980;
            var digits = new string(filter.Where(char.IsDigit).ToArray());
            if (int.TryParse(digits, out int decade))
                return year.Value >= decade && year.Value <= decade + 9;
            return true;
        }

        /// <summary>Parental (South African) rating filter: A / PG / 7 / 13 / 16 / 18 / Unrated.</summary>
        public static bool PgMatches(string? pg, string? filter)
        {
            if (string.IsNullOrWhiteSpace(filter) ||
                string.Equals(filter, "Any parental rating", StringComparison.OrdinalIgnoreCase))
                return true;
            string value = (pg ?? string.Empty).Trim();
            if (string.Equals(filter.Trim(), "Unrated", StringComparison.OrdinalIgnoreCase))
                return value.Length == 0
                    || string.Equals(value, "NR", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(value, "Unrated", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(value, "Not Rated", StringComparison.OrdinalIgnoreCase);
            return string.Equals(value, filter.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Runtime buckets (movie length, or per-episode length for series).</summary>
        public static bool RuntimeMatches(int? runtimeMinutes, string? filter)
        {
            if (string.IsNullOrWhiteSpace(filter) ||
                string.Equals(filter, "Any length", StringComparison.OrdinalIgnoreCase))
                return true;
            if (!runtimeMinutes.HasValue || runtimeMinutes.Value <= 0) return false;
            int minutes = runtimeMinutes.Value;
            if (filter.StartsWith("Under 90", StringComparison.OrdinalIgnoreCase)) return minutes < 90;
            if (filter.StartsWith("90", StringComparison.OrdinalIgnoreCase)) return minutes >= 90 && minutes < 120;
            if (filter.StartsWith("120", StringComparison.OrdinalIgnoreCase)) return minutes >= 120 && minutes < 180;
            if (filter.StartsWith("180", StringComparison.OrdinalIgnoreCase)) return minutes >= 180;
            return true;
        }

        public static bool CastMatches(IEnumerable<CastMember>? cast, string? query)
        {
            if (string.IsNullOrWhiteSpace(query)) return true;
            if (cast == null) return false;
            string rawQuery = query.Trim();
            string normalizedQuery = RecommendationService.NormalizePersonName(rawQuery);
            foreach (var person in cast)
            {
                if (person == null || string.IsNullOrWhiteSpace(person.Name)) continue;
                if (person.Name.IndexOf(rawQuery, StringComparison.OrdinalIgnoreCase) >= 0) return true;
                string normalized = RecommendationService.NormalizePersonName(person.Name);
                if (normalizedQuery.Length > 0 && normalized.Length > 0 &&
                    normalized.Contains(normalizedQuery, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static bool PgQueryMatches(string? pg, string query)
        {
            string value = (pg ?? string.Empty).Trim();
            if (string.Equals(query, "unrated", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(query, "not rated", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(query, "nr", StringComparison.OrdinalIgnoreCase))
                return value.Length == 0
                    || string.Equals(value, "NR", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(value, "Unrated", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(value, "Not Rated", StringComparison.OrdinalIgnoreCase);
            return value.Length > 0 && string.Equals(value, query, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Search across useful fields. Default "Everything" matches title,
        /// cast, genres, parental rating, keywords, language, resolution tag
        /// and exact year; a SearchField scope narrows it to one of those
        /// (Cast, PG rating, ...) so results stay predictable.
        /// </summary>
        public static bool MatchesSearch(LibraryTitle? title, string? query, string? searchField = "Everything")
        {
            if (title == null) return false;
            if (string.IsNullOrWhiteSpace(query)) return true;
            string q = query.Trim();
            string field = string.IsNullOrWhiteSpace(searchField) ? "Everything" : searchField.Trim();
            bool everything = string.Equals(field, "Everything", StringComparison.OrdinalIgnoreCase);

            bool Contains(string? text) =>
                !string.IsNullOrWhiteSpace(text) && text.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0;

            if (everything || string.Equals(field, "Title", StringComparison.OrdinalIgnoreCase))
            {
                if (Contains(title.DisplayTitle) || Contains(title.ParsedTitle) || Contains(title.FolderTitle))
                    return true;
            }
            if (everything || string.Equals(field, "Cast", StringComparison.OrdinalIgnoreCase))
            {
                if (CastMatches(title.Cast, q)) return true;
            }
            if (everything || string.Equals(field, "Genre", StringComparison.OrdinalIgnoreCase))
            {
                if (title.Genres != null && title.Genres.Any(g => Contains(g))) return true;
            }
            if (everything || string.Equals(field, "PG rating", StringComparison.OrdinalIgnoreCase))
            {
                if (PgQueryMatches(title.Pg, q)) return true;
            }
            if (everything || string.Equals(field, "Keywords", StringComparison.OrdinalIgnoreCase))
            {
                if (title.Keywords != null && title.Keywords.Any(k => Contains(k))) return true;
            }
            if (everything)
            {
                if (Contains(title.LanguageName) || Contains(title.OriginalLanguage)) return true;
                if (Contains(title.ResolutionLabel)) return true;
                if (title.Year.HasValue && string.Equals(title.Year.Value.ToString(), q, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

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
            var snapshot = _owner.LibrarySnapshot();
            var genres = snapshot
                .SelectMany(t => t.Genres)
                .Where(g => !string.IsNullOrWhiteSpace(g))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var languages = snapshot
                .Select(t => t.LanguageName)
                .Where(l => !string.IsNullOrWhiteSpace(l))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(l => l, StringComparer.OrdinalIgnoreCase)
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

                string selectedLanguage = LanguageFilter;
                LanguagesAvailable.Clear();
                LanguagesAvailable.Add("All");
                foreach (string l in languages) LanguagesAvailable.Add(l);
                if (selectedLanguage != "All" && !languages.Contains(selectedLanguage, StringComparer.OrdinalIgnoreCase))
                    LanguageFilter = "All";
                else if (selectedLanguage != LanguageFilter)
                    LanguageFilter = selectedLanguage;

                // Newly enriched titles gained genres/language since the current
                // results were computed - recompute so they appear under the
                // active filters without the user having to touch them again.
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

            if (AnimeOnly)
                query = query.Where(t => t.IsAnime);

            if (HideWatched)
                query = query.Where(t => !t.IsWatched);

            int? minRating = ParseMinRating(RatingFilter);
            if (minRating.HasValue)
                query = query.Where(t => t.Rating.HasValue && t.Rating.Value >= minRating.Value);

            if (!string.IsNullOrWhiteSpace(YearFilter) &&
                !string.Equals(YearFilter, "Any year", StringComparison.OrdinalIgnoreCase))
            {
                string yearSel = YearFilter;
                query = query.Where(t => YearMatches(t.Year ?? t.ParsedYear, yearSel));
            }

            if (!string.IsNullOrWhiteSpace(LanguageFilter) &&
                !string.Equals(LanguageFilter, "All", StringComparison.OrdinalIgnoreCase))
            {
                string langSel = LanguageFilter;
                query = query.Where(t => string.Equals(t.LanguageName, langSel, StringComparison.OrdinalIgnoreCase));
            }

            if (!string.IsNullOrWhiteSpace(PgFilter) &&
                !string.Equals(PgFilter, "Any parental rating", StringComparison.OrdinalIgnoreCase))
            {
                string pgSel = PgFilter;
                query = query.Where(t => PgMatches(t.Pg, pgSel));
            }

            if (!string.IsNullOrWhiteSpace(CastFilter))
            {
                string castSel = CastFilter;
                query = query.Where(t => CastMatches(t.Cast, castSel));
            }

            if (!string.IsNullOrWhiteSpace(RuntimeFilter) &&
                !string.Equals(RuntimeFilter, "Any length", StringComparison.OrdinalIgnoreCase))
            {
                string runtimeSel = RuntimeFilter;
                query = query.Where(t => RuntimeMatches(t.RuntimeMinutes, runtimeSel));
            }

            if (FourKOnly)
                query = query.Where(t => t.Has4K);

            if (!string.IsNullOrWhiteSpace(SearchText))
            {
                string needle = SearchText.Trim();
                string field = SearchField;
                query = query.Where(t => MatchesSearch(t, needle, field));
            }

            query = SortMode switch
            {
                "Year" => query.OrderByDescending(t => t.Year ?? t.ParsedYear ?? 0).ThenBy(t => t.DisplayTitle, StringComparer.OrdinalIgnoreCase),
                "Rating" => query.OrderByDescending(t => t.Rating ?? -1).ThenBy(t => t.DisplayTitle, StringComparer.OrdinalIgnoreCase),
                "Popular" => query.OrderByDescending(t => t.Popularity ?? 0).ThenBy(t => t.DisplayTitle, StringComparer.OrdinalIgnoreCase),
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
