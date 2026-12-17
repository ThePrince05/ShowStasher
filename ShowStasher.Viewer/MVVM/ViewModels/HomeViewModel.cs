using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ShowStasher.Viewer.Models;
using ShowStasher.Viewer.Services;
using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using Application = System.Windows.Application;

namespace ShowStasher.Viewer.MVVM.ViewModels
{
    /// <summary>Card item for the "Trending — not in your library" rail (raw TMDb candidate).</summary>
    public partial class TrendingCandidateItem : ObservableObject
    {
        public TmdbCandidate Candidate { get; }
        [ObservableProperty] private ImageSource? _posterImage;

        public TrendingCandidateItem(TmdbCandidate candidate) => Candidate = candidate;

        public string DisplayTitle => Candidate.DisplayTitle;
        public string TypeBadge => Candidate.MediaType == "tv" ? "TV" : "MOVIE";
        public string RatingText => Candidate.VoteAverage > 0 ? $"★ {(int)Math.Round(Candidate.VoteAverage * 10)}%" : string.Empty;
        public bool HasRating => Candidate.VoteAverage > 0;
        public string MetaLine
        {
            get
            {
                var parts = new System.Collections.Generic.List<string>();
                if (Candidate.Year.HasValue) parts.Add(Candidate.Year.Value.ToString());
                parts.Add(Candidate.MediaType == "tv" ? "TV Series" : "Movie");
                return string.Join("  •  ", parts);
            }
        }
    }

    /// <summary>One "Because you like X" rail on Home.</summary>
    public partial class GenreRailViewModel : ObservableObject
    {
        [ObservableProperty] private string _title = string.Empty;
        public ObservableCollection<LibraryTitle> Items { get; } = new();
        public bool HasItems => Items.Count > 0;
    }

    public partial class HomeViewModel : ObservableObject
    {
        private readonly MainViewModel _owner;
        private bool _refreshing;

        [ObservableProperty] private double _scrollOffset;

        /// <summary>Scroll target awaiting layout (set by GoBack, consumed by the view).</summary>
        public double PendingScrollOffset { get; set; }

        [ObservableProperty] private LibraryTitle? _hero;
        [ObservableProperty] private ImageSource? _heroBackdropImage;
        [ObservableProperty] private string _heroSynopsis = string.Empty;

        public ObservableCollection<LibraryTitle> Trending { get; } = new();
        public ObservableCollection<TrendingCandidateItem> TrendingNotOwned { get; } = new();
        public ObservableCollection<LibraryTitle> WatchLaterRow { get; } = new();
        public ObservableCollection<LibraryTitle> WatchedRow { get; } = new();
        public ObservableCollection<GenreRailViewModel> GenreRails { get; } = new();
        public ObservableCollection<LibraryTitle> ForYou { get; } = new();
        public ObservableCollection<LibraryTitle> RecentlyAdded { get; } = new();
        public ObservableCollection<LibraryTitle> ContinueWatching { get; } = new();
        public ObservableCollection<LibraryTitle> TopMovies { get; } = new();
        public ObservableCollection<LibraryTitle> TopSeries { get; } = new();

        public bool HasHero => Hero != null;
        public bool HasTrending => Trending.Count > 0;
        public bool HasTrendingNotOwned => TrendingNotOwned.Count > 0;
        public bool HasWatchLaterRow => WatchLaterRow.Count > 0;
        public bool HasWatchedRow => WatchedRow.Count > 0;
        public bool HasGenreRails => GenreRails.Count > 0;
        public bool HasForYou => ForYou.Count > 0;
        public bool HasRecentlyAdded => RecentlyAdded.Count > 0;
        public bool HasContinueWatching => ContinueWatching.Count > 0;
        public bool HasTopMovies => TopMovies.Count > 0;
        public bool HasTopSeries => TopSeries.Count > 0;

        public HomeViewModel(MainViewModel owner) => _owner = owner;

        [RelayCommand]
        private void OpenTitle(LibraryTitle? title) => _owner.OpenTitle(title);

        [RelayCommand]
        private void OpenNotOwned(TrendingCandidateItem? item)
        {
            if (item != null) _owner.OpenCandidate(item.Candidate);
        }

        [RelayCommand]
        private void OpenHero() => _owner.OpenTitle(Hero);

        [RelayCommand]
        private async Task PlayHeroAsync()
        {
            if (Hero == null) return;
            var episodes = await _owner.Scanner.EnumerateEpisodesAsync(Hero);
            var first = episodes.FirstOrDefault();
            if (first != null && PlaybackService.PlayFile(first.FilePath, (m, _) => _owner.StatusText = m))
                await _owner.Db.RecordPlaybackAsync(Hero.FolderPath, first.FilePath);
        }

        public void NotifyLibraryChanged()
        {
            // Cheap rows can refresh immediately; network rows refresh on RefreshAsync.
            Replace(RecentlyAdded, _owner.LibrarySnapshot().OrderByDescending(t => t.AddedDate).Take(18).ToList());
            OnPropertyChanged(nameof(HasRecentlyAdded));
        }

        public async Task RefreshAsync()
        {
            if (_refreshing || _owner.Recommendations == null) return;
            _refreshing = true;
            try
            {
                var library = _owner.LibrarySnapshot();
                if (library.Count == 0) return;

                // Trending / For-you need TMDb; when offline skip the calls
                // entirely and still populate the local rows below.
                var trending = new System.Collections.Generic.List<LibraryTitle>();
                var trendingNotOwned = new System.Collections.Generic.List<TmdbCandidate>();
                var forYou = new System.Collections.Generic.List<LibraryTitle>();
                if (!_owner.Recommendations.IsOffline)
                {
                    var splitTask = _owner.Recommendations.GetTrendingSplitAsync(library);
                    var forYouTask = _owner.Recommendations.GetRecommendedForYouAsync(library);
                    (trending, trendingNotOwned) = await splitTask;
                    forYou = await forYouTask;
                }

                var warmTitles = new System.Collections.Generic.HashSet<LibraryTitle>();

                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    Replace(Trending, trending);
                    TrendingNotOwned.Clear();
                    foreach (var c in trendingNotOwned.Take(24))
                        TrendingNotOwned.Add(new TrendingCandidateItem(c));
                    Replace(ForYou, forYou);
                    var recentlyAdded = library.OrderByDescending(t => t.AddedDate).Take(18).ToList();
                    Replace(RecentlyAdded, recentlyAdded);
                    var topMovies = library.Where(t => t.Type == "Movie" && t.Rating.HasValue)
                        .OrderByDescending(t => t.Rating!.Value).Take(18).ToList();
                    Replace(TopMovies, topMovies);
                    var topSeries = library.Where(t => t.Type == "Series" && t.Rating.HasValue)
                        .OrderByDescending(t => t.Rating!.Value).Take(18).ToList();
                    Replace(TopSeries, topSeries);

                    // Genre-affinity rails: top primary genres in the rated library.
                    GenreRails.Clear();
                    var genreGroups = library
                        .Where(t => t.TmdbId.HasValue && t.Rating.HasValue && t.Genres.Count > 0)
                        .GroupBy(t => t.Genres[0], StringComparer.OrdinalIgnoreCase)
                        .Where(g => g.Count() >= 8)
                        .OrderByDescending(g => g.Count())
                        .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                        .Take(3);
                    foreach (var group in genreGroups)
                    {
                        var rail = new GenreRailViewModel { Title = $"Because you like {group.Key}" };
                        foreach (var t in group.OrderByDescending(x => x.Rating!.Value).Take(18))
                            rail.Items.Add(t);
                        if (rail.HasItems) GenreRails.Add(rail);
                    }

                    foreach (var t in Trending) warmTitles.Add(t);
                    foreach (var t in ForYou) warmTitles.Add(t);
                    foreach (var t in RecentlyAdded) warmTitles.Add(t);
                    foreach (var t in TopMovies) warmTitles.Add(t);
                    foreach (var t in TopSeries) warmTitles.Add(t);
                    foreach (var rail in GenreRails)
                        foreach (var t in rail.Items) warmTitles.Add(t);

                    NotifyRowVisibility();
                });

                // Finished-watch records first: a finished title must leave
                // Continue Watching even if its Play-click history row remains.
                var watchedEntries = await _owner.Db.GetWatchedAsync();
                var watchedMovieFolders = new HashSet<string>(
                    watchedEntries.Where(e => e.Type == "Movie").Select(e => e.FolderPath),
                    StringComparer.OrdinalIgnoreCase);

                // Continue watching (playback history -> folders still on disk)
                var folders = await _owner.Db.GetContinueWatchingFoldersAsync();
                var byFolder = library.ToDictionary(t => t.FolderPath, StringComparer.OrdinalIgnoreCase);
                var continueWatching = folders
                    .Where(byFolder.ContainsKey)
                    .Select(f => byFolder[f])
                    .Where(t => !t.IsWatched &&
                                !(t.Type == "Movie" && watchedMovieFolders.Contains(t.FolderPath)))
                    .Take(18)
                    .ToList();
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    Replace(ContinueWatching, continueWatching);
                    OnPropertyChanged(nameof(HasContinueWatching));
                });
                foreach (var t in continueWatching) warmTitles.Add(t);

                // Watch Later preview row
                var wlEntries = await _owner.Db.GetWatchLaterAsync();
                var wlResolved = WatchLaterResolver.Resolve(wlEntries, library);
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    Replace(WatchLaterRow, wlResolved.Select(r => r.Title).Take(18).ToList());
                    OnPropertyChanged(nameof(HasWatchLaterRow));
                });
                foreach (var r in wlResolved.Take(18)) warmTitles.Add(r.Title);

                // Finished-watching row (MPC-HC tracked), most recent first.
                var watchedByFolder = library
                    .GroupBy(t => t.FolderPath, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
                var watchedTitles = watchedEntries
                    .Select(e => e.FolderPath)
                    .Where(f => !string.IsNullOrEmpty(f))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Where(f => watchedByFolder.ContainsKey(f))
                    .Select(f => watchedByFolder[f])
                    .Take(18)
                    .ToList();
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    Replace(WatchedRow, watchedTitles);
                    OnPropertyChanged(nameof(HasWatchedRow));
                });
                foreach (var t in watchedTitles) warmTitles.Add(t);

                // Hero: first trending title that has (or can get) a backdrop.
                LibraryTitle? hero = null;
                foreach (var candidate in trending)
                {
                    if (!string.IsNullOrWhiteSpace(candidate.BackdropUrl)) { hero = candidate; break; }
                    if (candidate.TmdbId.HasValue)
                    {
                        var detail = await _owner.Recommendations.GetDetailCachedOrFetchAsync(candidate.TmdbMediaType, candidate.TmdbId.Value);
                        if (detail?.BackdropUrl.Length > 0)
                        {
                            await Application.Current.Dispatcher.InvokeAsync(() => candidate.ApplyDetail(detail));
                            hero = candidate;
                            break;
                        }
                    }
                }
                hero ??= trending.FirstOrDefault()
                         ?? library.Where(t => t.Rating.HasValue).OrderByDescending(t => t.Rating!.Value).FirstOrDefault();

                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    if (!ReferenceEquals(Hero, hero)) HeroBackdropImage = null;
                    Hero = hero;
                    HeroSynopsis = hero?.Synopsis ?? string.Empty;
                    OnPropertyChanged(nameof(HasHero));
                });

                // Wait for every visible image (rail posters, discovery posters,
                // hero backdrop) so the loading overlay only drops once Home is
                // fully painted; on a warm cache these read straight from disk.
                var imageTasks = new System.Collections.Generic.List<Task>
                {
                    _owner.LoadPostersAsync(warmTitles),
                };
                foreach (var item in TrendingNotOwned.ToList())
                    imageTasks.Add(LoadCandidatePosterAsync(item));
                if (hero != null)
                {
                    imageTasks.Add(LoadHeroBackdropAsync(hero));
                    imageTasks.Add(_owner.LoadPosterAsync(hero));
                }
                await Task.WhenAll(imageTasks);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                await Application.Current.Dispatcher.InvokeAsync(() => _owner.StatusText = $"Home refresh failed: {ex.Message}");
            }
            finally { _refreshing = false; }
        }

        private async Task LoadCandidatePosterAsync(TrendingCandidateItem item)
        {
            var image = await _owner.Posters.GetCandidatePosterImageAsync(item.Candidate);
            if (image != null)
                await Application.Current.Dispatcher.InvokeAsync(() => item.PosterImage = image);
        }

        private async Task LoadHeroBackdropAsync(LibraryTitle hero)
        {
            var image = await _owner.Posters.GetBackdropImageAsync(hero, 1280);
            if (image != null)
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    if (ReferenceEquals(Hero, hero)) HeroBackdropImage = image;
                });
        }

        private void Replace(ObservableCollection<LibraryTitle> target, System.Collections.Generic.List<LibraryTitle> items)
        {
            target.Clear();
            foreach (var item in items) target.Add(item);
        }

        private void NotifyRowVisibility()
        {
            OnPropertyChanged(nameof(HasTrending));
            OnPropertyChanged(nameof(HasTrendingNotOwned));
            OnPropertyChanged(nameof(HasWatchLaterRow));
            OnPropertyChanged(nameof(HasGenreRails));
            OnPropertyChanged(nameof(HasForYou));
            OnPropertyChanged(nameof(HasRecentlyAdded));
            OnPropertyChanged(nameof(HasTopMovies));
            OnPropertyChanged(nameof(HasTopSeries));
        }
    }
}
