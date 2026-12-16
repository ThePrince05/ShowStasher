using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ShowStasher.Viewer.Models;
using ShowStasher.Viewer.MVVM.Views;
using ShowStasher.Viewer.Services;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Application = System.Windows.Application;

namespace ShowStasher.Viewer.MVVM.ViewModels
{
    public partial class MainViewModel : ObservableObject, IDisposable
    {
        private readonly List<LibraryTitle> _library = new();
        private ViewerDbService? _db;
        private TmdbClient? _tmdb;
        private PosterCacheService? _posters;
        private RecommendationService? _recommendations;
        private LibraryScanner? _scanner;
        private PlaybackTrackerService? _mpcTracker;
        private DispatcherTimer? _mpcTimer;
        private bool _mpcPolling;
        private HashSet<string> _watchedFiles = new(StringComparer.OrdinalIgnoreCase);
        private CancellationTokenSource? _enrichCts;
        private bool _initialized;

        // Navigation history for the detail page's Back button: every page
        // transition records where we came from (view + nav selection + detail
        // title + scroll offset) so Back returns to the PREVIOUS window
        // (Movies grid, Watch Later, previous title's detail...) instead of
        // always dumping the user on Home.
        private readonly Stack<NavEntry> _backStack = new();
        private bool _isNavigatingBack;

        private sealed record NavEntry(object View, string SelectedNav, LibraryTitle? DetailTitle, double ScrollOffset);

        public bool CanGoBack => _backStack.Count > 0;

        [ObservableProperty] private object? _currentView;
        [ObservableProperty] private string _searchText = string.Empty;
        [ObservableProperty] private string _statusText = "Starting…";
        [ObservableProperty] private string _librarySummary = string.Empty;
        [ObservableProperty] private bool _isBusy;

        /// <summary>True until the initial scan/index paint completes; drives the loading overlay.</summary>
        [ObservableProperty] private bool _isLoading = true;
        [ObservableProperty] private double _progressValue;
        [ObservableProperty] private string _moviesPath = string.Empty;
        [ObservableProperty] private string _tvPath = string.Empty;
        [ObservableProperty] private string _tmdbApiKey = string.Empty;

        [ObservableProperty] private bool _trackMpcHc = true;

        partial void OnTrackMpcHcChanged(bool value)
        {
            if (_db != null) _ = _db.SaveSettingAsync("ViewerTrackMpcHc", value ? "true" : "false");
            if (value) StartMpcTimer(); else StopMpcTimer();
        }

        public bool IsFileWatched(string filePath) =>
            !string.IsNullOrEmpty(filePath) && _watchedFiles.Contains(filePath);
        [ObservableProperty] private string _selectedNav = "Home";

        public HomeViewModel Home { get; private set; } = null!;
        public BrowseViewModel Browse { get; private set; } = null!;
        public DetailViewModel Detail { get; private set; } = null!;
        public WatchLaterViewModel WatchLater { get; private set; } = null!;

        public IReadOnlyList<LibraryTitle> Library => _library;
        public ViewerDbService Db => _db!;
        public TmdbClient? Tmdb => _tmdb;
        public PosterCacheService Posters => _posters!;
        public RecommendationService Recommendations => _recommendations!;
        public LibraryScanner Scanner => _scanner!;

        public bool IsHomeActive => SelectedNav == "Home";
        public bool IsMoviesActive => SelectedNav == "Movies";
        public bool IsTvActive => SelectedNav == "TV";
        public bool IsWatchLaterActive => SelectedNav == "WatchLater";

        public MainViewModel()
        {
            Home = new HomeViewModel(this);
            Browse = new BrowseViewModel(this);
            Detail = new DetailViewModel(this);
            WatchLater = new WatchLaterViewModel(this);
            CurrentView = Home;
            _ = InitializeAsync();
        }

        partial void OnSelectedNavChanged(string value)
        {
            OnPropertyChanged(nameof(IsHomeActive));
            OnPropertyChanged(nameof(IsMoviesActive));
            OnPropertyChanged(nameof(IsTvActive));
            OnPropertyChanged(nameof(IsWatchLaterActive));
        }

        partial void OnSearchTextChanged(string value)
        {
            if (!_initialized) return;
            Browse.SearchText = value;
            if (SelectedNav != "Search") SelectedNav = "Search";
            if (!ReferenceEquals(CurrentView, Browse))
            {
                PushCurrentIfChanged(Browse);
                CurrentView = Browse;
            }
        }

        private async Task InitializeAsync()
        {
            try
            {
                _db = new ViewerDbService(Log);
                _scanner = new LibraryScanner(Log);
                _enrichCts = new CancellationTokenSource();

                string? savedMoviesPath = await _db.GetSettingAsync("ViewerMoviesPath");
                string? savedTvPath = await _db.GetSettingAsync("ViewerTvPath");
                MoviesPath = savedMoviesPath ?? DefaultPath(@"E:\Movies");
                TvPath = savedTvPath ?? DefaultPath(@"E:\TV Series");
                TmdbApiKey = await _db.GetSettingAsync("TMDbApiKey") ?? string.Empty;
                TrackMpcHc = await _db.GetSettingAsync("ViewerTrackMpcHc") != "false";

                // Persist defaults on first run so Settings shows the real paths.
                if (savedMoviesPath == null) await _db.SaveSettingAsync("ViewerMoviesPath", MoviesPath);
                if (savedTvPath == null) await _db.SaveSettingAsync("ViewerTvPath", TvPath);

                var api = new ApiHttpClient(Log, new ApiThrottle(25, TimeSpan.FromSeconds(1)));
                // Images use a separate, unthrottled client: sharing the TMDb API
                // throttle queued poster downloads behind metadata calls, so pages
                // rendered with placeholders for a long time.
                var imageApi = new ApiHttpClient(Log);
                _posters = new PosterCacheService(imageApi, Log);
                _tmdb = new TmdbClient(TmdbApiKey, api, Log);
                _recommendations = new RecommendationService(_tmdb, _db, Log);
                _mpcTracker = new PlaybackTrackerService(new MpcHcClient(), ResolveTitleByPath, ResolveByFileName, OnPlaybackFinishedAsync, Log);
                if (TrackMpcHc) StartMpcTimer();

                if (!_tmdb.HasApiKey)
                    Log("No TMDb API key saved — artwork/metadata enrichment is disabled. Open Settings to add the key you use in ShowStasher.", "WARN");

                _initialized = true;

                // 1) Instant paint from the last scan index, if any.
                var indexed = await _db.LoadLibraryIndexAsync();
                if (indexed.Count > 0)
                {
                    SetLibrary(indexed);
                    await ApplyCachedMetadataAsync(indexed);
                    Log($"Loaded {indexed.Count} titles from the last scan.", "INFO");
                }

                // 2) Start background enrichment NOW (on the index objects).
                //    Everything it learns is persisted to the DB immediately, so
                //    it is not wasted when the fresh scan below replaces the
                //    title objects - the post-scan cache apply picks it all up.
                //    Waiting for the scan first delayed metadata (and with it
                //    genre/language/anime filtering) by a minute or more.
                _ = Task.Run(async () =>
                {
                    await EnrichLibraryAsync(_enrichCts.Token);
                    await Home.RefreshAsync();
                });

                // 3) Fresh scan (never blocks the visible UI).
                await RescanAsync();
                _ = Home.RefreshAsync();

                // Initialise complete: dismiss the loading overlay (enrichment
                // continues in the background behind the footer progress bar).
                if (Application.Current?.Dispatcher is { } dispatcher)
                    await dispatcher.InvokeAsync(() => IsLoading = false);
                else
                    IsLoading = false;
            }
            catch (Exception ex)
            {
                Log($"Startup failed: {ex.Message}", "ERROR");
                try { IsLoading = false; } catch { }
            }
        }

        private static string DefaultPath(string path) => Directory.Exists(path) ? path : path;

        public async Task RescanAsync()
        {
            if (_scanner == null || _db == null) return;
            IsBusy = true;
            try
            {
                Log($"Scanning {MoviesPath} and {TvPath}…", "INFO");
                var scanned = await _scanner.ScanAsync(MoviesPath, TvPath, _enrichCts?.Token ?? default);
                var merged = MergeWithExisting(scanned);
                SetLibrary(merged);
                await _db.SaveLibraryIndexAsync(merged);
                await ApplyCachedMetadataAsync(merged);
                await LoadWatchedFlagsAsync();
                if (TrackMpcHc) _ = BuildFileNameIndexAsync();
                Log($"Scan complete: {merged.Count(t => t.Type == "Movie")} movies, {merged.Count(t => t.Type == "Series")} series.", "INFO");
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Log($"Scan failed: {ex.Message}", "ERROR"); }
            finally { IsBusy = false; }
        }

        private List<LibraryTitle> MergeWithExisting(List<LibraryTitle> scanned)
        {
            if (_library.Count == 0) return scanned;
            var previous = _library.ToDictionary(t => t.FolderPath, StringComparer.OrdinalIgnoreCase);
            foreach (var title in scanned)
            {
                if (!previous.TryGetValue(title.FolderPath, out var old)) continue;
                title.TmdbId = old.TmdbId;
                title.IsMatched = old.IsMatched;
                title.PosterUrl = old.PosterUrl;
                title.BackdropUrl = old.BackdropUrl;
                title.PosterImage = old.PosterImage;
                title.BackdropImage = old.BackdropImage;
                if (old.Rating.HasValue) title.Rating = old.Rating;
                if (!string.IsNullOrEmpty(old.Synopsis)) title.Synopsis = old.Synopsis;
                if (!string.IsNullOrEmpty(old.Pg)) title.Pg = old.Pg;
                title.Genres = old.Genres;
                title.Cast = old.Cast;
                title.OriginalLanguage = old.OriginalLanguage;
                title.OriginCountries = old.OriginCountries;
                title.Keywords = old.Keywords;
                title.VoteCount = old.VoteCount;
                title.Popularity = old.Popularity;
                title.TrailerYouTubeKey = old.TrailerYouTubeKey;
                title.RuntimeMinutes = old.RuntimeMinutes;
                title.NumberOfSeasons = old.NumberOfSeasons;
                title.NumberOfEpisodes = old.NumberOfEpisodes;
                title.PosterLoadedUrl = old.PosterLoadedUrl;
                title.RefreshComputed();
            }
            return scanned;
        }

        private void SetLibrary(List<LibraryTitle> titles)
        {
            lock (_library)
            {
                _library.Clear();
                _library.AddRange(titles);
            }
            int movies = titles.Count(t => t.Type == "Movie");
            int series = titles.Count(t => t.Type == "Series");
            LibrarySummary = $"{movies:N0} movies  •  {series:N0} TV series";
            Application.Current?.Dispatcher.InvokeAsync(() =>
            {
                Browse.ApplyFilters();
                Home.NotifyLibraryChanged();
            });
        }

        public List<LibraryTitle> LibrarySnapshot()
        {
            lock (_library) return _library.ToList();
        }

        /// <summary>Applies legacy organiser cache + shared matches + detail cache (no network).</summary>
        public async Task ApplyCachedMetadataAsync(IReadOnlyList<LibraryTitle> titles)
        {
            if (_db == null) return;
            foreach (var title in titles)
            {
                string organiserType = title.Type == "Series" ? "series" : "movie";
                var legacy = await _db.GetLegacyMetadataAsync(title.LookupKey, organiserType);
                var match = await _db.GetMetadataMatchAsync(title.LookupKey, organiserType);
                TmdbDetail? detail = null;
                if (match != null)
                    detail = await _db.GetDetailCacheAsync(match.ProviderId, title.TmdbMediaType, allowStaleSchema: true);

                var t = title;
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    if (legacy != null)
                        t.ApplyLegacy(legacy.Title, legacy.Year, legacy.Synopsis, legacy.Cast, legacy.Rating, legacy.Pg, legacy.PosterUrl);
                    if (match != null)
                    {
                        t.TmdbId = match.ProviderId;
                        if (detail != null) t.ApplyDetail(detail);
                        else t.IsMatched = true;
                    }
                    if (t.Year == null) t.Year = t.ParsedYear;
                    t.RefreshComputed();
                });
            }
            Browse.RefreshGenres();
        }

        /// <summary>Background auto-match + detail fetch for every title without a TMDb id.</summary>
        public async Task EnrichLibraryAsync(CancellationToken ct)
        {
            if (_tmdb == null || !_tmdb.HasApiKey || _db == null) return;
            var pending = LibrarySnapshot()
                .Where(t => !t.TmdbId.HasValue || string.IsNullOrWhiteSpace(t.OriginalLanguage))
                .OrderBy(t => t.DisplayTitle, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (pending.Count == 0) return;

            Log($"Matching artwork/metadata for {pending.Count} titles in the background…", "INFO");
            IsBusy = true;
            int done = 0;
            try
            {
                var gate = new SemaphoreSlim(4, 4);
                var tasks = pending.Select(async title =>
                {
                    await gate.WaitAsync(ct);
                    try
                    {
                        await EnrichTitleAsync(title, ct);
                    }
                    finally
                    {
                        gate.Release();
                        int n = Interlocked.Increment(ref done);
                        // Periodically refresh filter options/results so genre,
                        // language and anime filters fill in live during the pass
                        // instead of only when the whole enrichment finishes.
                        if (n % 50 == 0) Browse.RefreshGenres();
                        if (n % 10 == 0 || n == pending.Count)
                        {
                            double pct = pending.Count == 0 ? 100 : 100.0 * n / pending.Count;
                            Application.Current?.Dispatcher.InvokeAsync(() =>
                            {
                                ProgressValue = pct;
                                StatusText = $"Matching titles… {n:N0} / {pending.Count:N0}";
                            });
                        }
                    }
                });
                await Task.WhenAll(tasks);
                Log($"Enrichment complete — {LibrarySnapshot().Count(t => t.TmdbId.HasValue):N0} titles matched on TMDb.", "INFO");
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Log($"Enrichment stopped: {ex.Message}", "WARN"); }
            finally
            {
                await Application.Current.Dispatcher.InvokeAsync(() => { IsBusy = false; ProgressValue = 0; });
                Browse.RefreshGenres();
                // Titles enriched since their cards were first shown may still be
                // sitting on a placeholder; re-request posters for what's visible.
                RequestPosters(Browse.Items.ToList());
                RequestPosters(Home.Trending.Concat(Home.ForYou).ToList());
            }
        }

        // The library list is replaced wholesale by the post-startup rescan;
        // enrichment may be holding pre-scan title objects. Always apply results
        // to the CURRENT object for the folder (and the captured one) so live
        // filters/posters see them without waiting for the next launch.
        private LibraryTitle CurrentFor(LibraryTitle captured) =>
            LibrarySnapshot().FirstOrDefault(t =>
                string.Equals(t.FolderPath, captured.FolderPath, StringComparison.OrdinalIgnoreCase)) ?? captured;

        public async Task<bool> EnrichTitleAsync(LibraryTitle title, CancellationToken ct = default)
        {
            if (_tmdb == null || _db == null) return false;
            try
            {
                // Already matched, but the cached detail predates schema v2
                // (no language/countries/keywords): refetch once to backfill the
                // fields the anime/language/keyword filters need.
                if (title.TmdbId.HasValue)
                {
                    if (!string.IsNullOrWhiteSpace(title.OriginalLanguage)) return true;
                    var existing = await _recommendations!.GetDetailCachedOrFetchAsync(title.TmdbMediaType, title.TmdbId.Value, ct);
                    if (existing != null)
                    {
                        var current = CurrentFor(title);
                        await Application.Current.Dispatcher.InvokeAsync(() =>
                        {
                            title.ApplyDetail(existing);
                            if (!ReferenceEquals(current, title)) current.ApplyDetail(existing);
                        });
                        _ = LoadPosterAsync(current);
                    }
                    return existing != null;
                }
                var best = await _tmdb.SearchBestAsync(title.ParsedTitleOrFolder(), title.ParsedYear ?? title.Year, title.TmdbMediaType, ct);
                if (best == null) return false;

                await _db.SaveMetadataMatchAsync(title.LookupKey, title.Type == "Series" ? "series" : "movie",
                    best.Id, best.Title, best.Year);

                var detail = await _recommendations!.GetDetailCachedOrFetchAsync(title.TmdbMediaType, best.Id, ct);
                var currentTitle = CurrentFor(title);
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    void ApplyTo(LibraryTitle target)
                    {
                        target.TmdbId = best.Id;
                        target.IsMatched = true;
                        if (detail != null) target.ApplyDetail(detail);
                        else
                        {
                            target.Title = best.Title;
                            if (best.Year.HasValue) target.Year = best.Year;
                            if (!string.IsNullOrWhiteSpace(best.PosterUrl)) target.PosterUrl = best.PosterUrl;
                            target.Rating = best.VoteAverage > 0 ? (int)Math.Round(best.VoteAverage * 10) : target.Rating;
                            target.RefreshComputed();
                        }
                    }
                    ApplyTo(title);
                    if (!ReferenceEquals(currentTitle, title)) ApplyTo(currentTitle);
                });
                // A poster that was a placeholder (or never requested) now has a URL.
                _ = LoadPosterAsync(title);
                return true;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                Log($"Matching '{title.DisplayTitle}' failed: {ex.Message}", "WARN");
                return false;
            }
        }

        public async Task ApplyManualMatchAsync(LibraryTitle title, TmdbCandidate candidate)
        {
            if (_db == null) return;
            await _db.SaveMetadataMatchAsync(title.LookupKey, title.Type == "Series" ? "series" : "movie",
                candidate.Id, candidate.Title, candidate.Year);
            var detail = _recommendations != null
                ? await _recommendations.GetDetailCachedOrFetchAsync(candidate.MediaType, candidate.Id)
                : null;
            await Application.Current.Dispatcher.InvokeAsync(() =>
            {
                title.TmdbId = candidate.Id;
                title.IsMatched = true;
                title.PosterImage = null;
                title.BackdropImage = null;
                if (detail != null) title.ApplyDetail(detail);
                else
                {
                    title.Title = candidate.Title;
                    if (!string.IsNullOrWhiteSpace(candidate.PosterUrl)) title.PosterUrl = candidate.PosterUrl;
                    title.RefreshComputed();
                }
            });
            _ = LoadPosterAsync(title);
            await Detail.LoadAsync(title, force: true);
        }

        // ---------------- MPC-HC finished-watch tracking ----------------
        // Filename -> (title, full path) index for window-title tracking.
        // Built once in the background (series enumeration is the slow part).
        private Dictionary<string, (LibraryTitle Title, string FilePath)>? _fileNameIndex;
        private bool _fileIndexBuilding;

        private (LibraryTitle? Title, string? FilePath) ResolveByFileName(string fileName)
        {
            var index = _fileNameIndex;
            if (index == null)
            {
                _ = BuildFileNameIndexAsync();
                return (null, null);
            }
            return index.TryGetValue(fileName, out var hit) ? (hit.Title, hit.FilePath) : (null, null);
        }

        private async Task BuildFileNameIndexAsync()
        {
            if (_fileIndexBuilding || _fileNameIndex != null || _scanner == null) return;
            _fileIndexBuilding = true;
            try
            {
                var map = new Dictionary<string, (LibraryTitle, string)>(StringComparer.OrdinalIgnoreCase);
                foreach (var t in LibrarySnapshot())
                {
                    try
                    {
                        if (t.Type == "Series")
                        {
                            var episodes = await _scanner.EnumerateEpisodesAsync(t);
                            foreach (var ep in episodes)
                            {
                                if (!map.ContainsKey(ep.FileName)) map[ep.FileName] = (t, ep.FilePath);
                            }
                        }
                        else if (Directory.Exists(t.FolderPath))
                        {
                            foreach (string file in Directory.EnumerateFiles(t.FolderPath))
                            {
                                string name = Path.GetFileName(file);
                                if (!map.ContainsKey(name)) map[name] = (t, file);
                            }
                        }
                    }
                    catch { }
                }
                _fileNameIndex = map;
                Log($"MPC-HC window-tracking index ready ({map.Count} files).", "INFO");
            }
            catch { }
            finally { _fileIndexBuilding = false; }
        }

        private LibraryTitle? ResolveTitleByPath(string filePath)
        {
            LibraryTitle? best = null;
            foreach (var t in LibrarySnapshot())
            {
                string folder = t.FolderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    + Path.DirectorySeparatorChar;
                if (filePath.StartsWith(folder, StringComparison.OrdinalIgnoreCase) &&
                    (best == null || t.FolderPath.Length > best.FolderPath.Length))
                    best = t;
            }
            return best;
        }

        private void StartMpcTimer()
        {
            if (_mpcTracker == null || Application.Current == null) return;
            _mpcTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _mpcTimer.Tick -= OnMpcTick;
            _mpcTimer.Tick += OnMpcTick;
            if (!_mpcTimer.IsEnabled)
            {
                _mpcTimer.Start();
                Log("MPC-HC finished-watch tracking started (localhost:13579).", "INFO");
            }
        }

        private void StopMpcTimer() => _mpcTimer?.Stop();

        /// <summary>Live MPC-HC connection state shown in Settings (diagnoses "tracking not working").</summary>
        [ObservableProperty] private string _mpcStatusText = "MPC-HC: not checked yet";

        private async void OnMpcTick(object? sender, EventArgs e)
        {
            if (_mpcPolling || _mpcTracker == null) return;
            _mpcPolling = true;
            try
            {
                var status = await _mpcTracker.PollOnceAsync(_enrichCts?.Token ?? default);
                string text;
                if (status == null && _mpcTracker.LastMode == "window")
                    text = $"MPC-HC: tracking via window title (web interface unreachable) — {_mpcTracker.LastWindowFile}.";
                else if (status == null)
                    text = "MPC-HC: not connected — open MPC-HC with the web interface enabled (Options > Player, port 13579).";
                else if (status.State == 0)
                    text = "MPC-HC: connected (stopped).";
                else
                {
                    string stateLabel = status.State == 1 ? "paused" : "playing";
                    string file = string.IsNullOrWhiteSpace(status.FilePath) ? "" : $" — {Path.GetFileName(status.FilePath)}";
                    text = $"MPC-HC: connected ({stateLabel}{file}).";
                }
                if (MpcStatusText != text) MpcStatusText = text;
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Log($"MPC-HC poll failed: {ex.Message}", "WARN"); }
            finally { _mpcPolling = false; }
        }

        private async Task OnPlaybackFinishedAsync(PlaybackSession session)
        {
            if (_db == null) return;

            var title = session.Title != null
                ? CurrentFor(session.Title)
                : LibrarySnapshot().FirstOrDefault(t =>
                    string.Equals(t.FolderPath, session.FolderPath, StringComparison.OrdinalIgnoreCase));
            string display = title?.DisplayTitle ?? Path.GetFileNameWithoutExtension(session.FilePath);
            string folderPath = !string.IsNullOrEmpty(session.FolderPath) ? session.FolderPath : title?.FolderPath ?? string.Empty;

            var item = new WatchedItem
            {
                FilePath = session.FilePath,
                FolderPath = folderPath,
                TmdbId = title?.TmdbId ?? session.Title?.TmdbId,
                MediaType = title?.TmdbMediaType ?? session.Title?.TmdbMediaType ?? string.Empty,
                Title = display,
                Type = title?.Type ?? session.Title?.Type ?? "Movie",
                Season = session.Season,
                Episode = session.Episode,
                FinishedAt = DateTime.UtcNow,
                DurationSeconds = session.DurationSeconds.HasValue ? (int)session.DurationSeconds.Value : null,
                WatchedSeconds = (int)session.MaxPositionSeconds,
            };

            await _db.RecordWatchedAsync(item);
            _watchedFiles.Add(session.FilePath);
            // A finished watch must leave Continue Watching immediately.
            await _db.DeletePlaybackHistoryAsync(session.FilePath);

            // Finished watching removes it from Watch Later (both key shapes).
            if (!string.IsNullOrEmpty(folderPath))
                await _db.RemoveWatchLaterAsync(WatchLaterItem.KeyForOwned(folderPath));
            if (item.TmdbId.HasValue && !string.IsNullOrEmpty(item.MediaType))
                await _db.RemoveWatchLaterAsync(WatchLaterItem.KeyForCandidate(item.MediaType, item.TmdbId.Value));

            bool seriesCompleted = false;
            if (title != null && title.Type == "Series" && _scanner != null)
            {
                try
                {
                    var episodes = await _scanner.EnumerateEpisodesAsync(title);
                    seriesCompleted = episodes.Count > 0 && episodes.All(ep => _watchedFiles.Contains(ep.FilePath));
                }
                catch { }
            }

            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher != null)
            {
                await dispatcher.InvokeAsync(() =>
                {
                    if (title != null)
                    {
                        if (title.Type == "Series")
                        {
                            title.HasWatchedEpisode = true;
                            if (seriesCompleted) title.IsWatched = true;
                        }
                        else
                        {
                            title.IsWatched = true;
                        }
                        title.RefreshComputed();
                    }
                    StatusText = $"Finished watching '{display}' ✓ marked watched";
                    if (Browse.HideWatched) Browse.ApplyFilters();
                });
            }

            _ = Home.RefreshAsync();
            _ = WatchLater.RefreshAsync();
        }

        private async Task LoadWatchedFlagsAsync()
        {
            if (_db == null || _scanner == null) return;
            var entries = await _db.GetWatchedAsync();
            _watchedFiles = new HashSet<string>(
                entries.Select(e => e.FilePath).Where(f => !string.IsNullOrEmpty(f)),
                StringComparer.OrdinalIgnoreCase);
            var folders = new HashSet<string>(
                entries.Select(e => e.FolderPath).Where(f => !string.IsNullOrEmpty(f)),
                StringComparer.OrdinalIgnoreCase);

            foreach (var t in LibrarySnapshot())
            {
                if (!folders.Contains(t.FolderPath)) continue;
                bool completed = false;
                if (t.Type == "Series")
                {
                    try
                    {
                        var episodes = await _scanner.EnumerateEpisodesAsync(t);
                        completed = episodes.Count > 0 && episodes.All(ep => _watchedFiles.Contains(ep.FilePath));
                    }
                    catch { }
                }
                var title = t;
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    if (title.Type == "Series")
                    {
                        title.HasWatchedEpisode = true;
                        if (completed) title.IsWatched = true;
                    }
                    else
                    {
                        title.IsWatched = true;
                    }
                    title.RefreshComputed();
                });
            }
        }

        public async Task LoadPosterAsync(LibraryTitle title)
        {
            if (_posters == null || title == null) return;
            try
            {
                if (string.IsNullOrWhiteSpace(title.PosterUrl))
                {
                    if (title.PosterImage == null)
                    {
                        var placeholder = _posters.PlaceholderImage;
                        var d0 = Application.Current?.Dispatcher;
                        if (d0 != null) await d0.InvokeAsync(() => title.PosterImage = placeholder);
                    }
                    return;
                }

                // Already showing the real poster for this exact URL?
                if (title.PosterImage != null && title.PosterLoadedUrl == title.PosterUrl) return;

                var image = await _posters.GetPosterImageAsync(title);
                var dispatcher = Application.Current?.Dispatcher;
                if (dispatcher == null) return;
                await dispatcher.InvokeAsync(() =>
                {
                    if (image != null)
                    {
                        // Mark loaded BEFORE assigning so hover/re-components see a consistent pair.
                        title.PosterLoadedUrl = title.PosterUrl;
                        title.PosterImage = image;
                    }
                    else if (title.PosterImage == null)
                    {
                        // Transient failure: show placeholder but leave PosterLoadedUrl
                        // unset so the next request retries the real poster.
                        title.PosterImage = _posters!.PlaceholderImage;
                    }
                });
            }
            catch (Exception ex)
            {
                Log($"Poster load failed for '{title.DisplayTitle}': {ex.Message}", "WARN");
            }
        }

        public void RequestPosters(IEnumerable<LibraryTitle> titles)
        {
            foreach (var t in titles) _ = LoadPosterAsync(t);
        }

        public void OpenTitle(LibraryTitle? title)
        {
            if (title == null) return;
            PushCurrent();
            SelectedNav = string.Empty;
            CurrentView = Detail;
            _ = OpenDetailSafeAsync(() => Detail.LoadAsync(title));
        }

        /// <summary>Opens a TMDb candidate that is not in the library (metadata-only detail: trailer/cast, no playback).</summary>
        public void OpenCandidate(TmdbCandidate? candidate)
        {
            if (candidate == null) return;
            PushCurrent();
            SelectedNav = string.Empty;
            CurrentView = Detail;
            _ = OpenDetailSafeAsync(() => Detail.LoadCandidateAsync(candidate));
        }

        private NavEntry CaptureCurrent()
        {
            double offset = CurrentView switch
            {
                HomeViewModel h => h.PendingScrollOffset > 0 ? h.PendingScrollOffset : h.ScrollOffset,
                BrowseViewModel b => b.PendingScrollOffset > 0 ? b.PendingScrollOffset : b.ScrollOffset,
                WatchLaterViewModel w => w.PendingScrollOffset > 0 ? w.PendingScrollOffset : w.ScrollOffset,
                DetailViewModel d => d.PendingScrollOffset > 0 ? d.PendingScrollOffset : d.ScrollOffset,
                _ => 0,
            };
            LibraryTitle? detailTitle = CurrentView is DetailViewModel dvm ? dvm.Title : null;
            return new NavEntry(CurrentView!, SelectedNav, detailTitle, offset);
        }

        private void PushCurrent()
        {
            if (_isNavigatingBack) return;
            _backStack.Push(CaptureCurrent());
            OnPropertyChanged(nameof(CanGoBack));
        }

        private void PushCurrentIfChanged(object targetView)
        {
            if (_isNavigatingBack) return;
            if (ReferenceEquals(CurrentView, targetView)) return;
            PushCurrent();
        }

        /// <summary>Returns to the previous window (and previous detail title, if any).</summary>
        [RelayCommand]
        private void GoBack()
        {
            if (_backStack.Count == 0)
            {
                SelectedNav = "Home";
                CurrentView = Home;
                return;
            }

            var entry = _backStack.Pop();
            _isNavigatingBack = true;
            try
            {
                SelectedNav = entry.SelectedNav;
                CurrentView = entry.View;
                switch (entry.View)
                {
                    case HomeViewModel home:
                        home.PendingScrollOffset = entry.ScrollOffset;
                        break;
                    case BrowseViewModel browse:
                        browse.PendingScrollOffset = entry.ScrollOffset;
                        break;
                    case WatchLaterViewModel watchLater:
                        watchLater.PendingScrollOffset = entry.ScrollOffset;
                        _ = watchLater.RefreshAsync();
                        break;
                    case DetailViewModel detail:
                        if (entry.DetailTitle != null)
                            _ = OpenDetailSafeAsync(() => detail.LoadAsync(entry.DetailTitle, restoreOffset: entry.ScrollOffset));
                        break;
                }
            }
            finally
            {
                _isNavigatingBack = false;
                OnPropertyChanged(nameof(CanGoBack));
            }
        }

        // Fire-and-forget detail loads must never surface as unobserved faults.
        private async Task OpenDetailSafeAsync(Func<Task> load)
        {
            try { await load(); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Log($"Could not open details: {ex.Message}", "ERROR"); }
        }

        [RelayCommand]
        private async Task GoWatchLaterAsync()
        {
            PushCurrentIfChanged(WatchLater);
            SelectedNav = "WatchLater";
            CurrentView = WatchLater;
            await WatchLater.RefreshAsync();
        }

        [RelayCommand]
        private void GoHome()
        {
            PushCurrentIfChanged(Home);
            SelectedNav = "Home";
            CurrentView = Home;
            _ = Home.RefreshAsync();
        }

        [RelayCommand]
        private void GoMovies()
        {
            PushCurrentIfChanged(Browse);
            SelectedNav = "Movies";
            Browse.SetTypeFilter("Movie");
            CurrentView = Browse;
        }

        [RelayCommand]
        private void GoTv()
        {
            PushCurrentIfChanged(Browse);
            SelectedNav = "TV";
            Browse.SetTypeFilter("Series");
            CurrentView = Browse;
        }

        [RelayCommand]
        private void OpenSettings()
        {
            var window = new SettingsWindow(this) { Owner = Application.Current.MainWindow };
            window.ShowDialog();
        }

        public async Task SaveSettingsAsync(string moviesPath, string tvPath, string tmdbApiKey, bool rescan)
        {
            if (_db == null) return;
            MoviesPath = moviesPath;
            TvPath = tvPath;
            TmdbApiKey = tmdbApiKey;
            await _db.SaveSettingAsync("ViewerMoviesPath", moviesPath);
            await _db.SaveSettingAsync("ViewerTvPath", tvPath);
            await _db.SaveSettingAsync("TMDbApiKey", tmdbApiKey);

            if (_tmdb != null && _tmdb.HasApiKey != !string.IsNullOrWhiteSpace(tmdbApiKey))
            {
                var api = new ApiHttpClient(Log, new ApiThrottle(25, TimeSpan.FromSeconds(1)));
                var imageApi = new ApiHttpClient(Log);
                _posters = new PosterCacheService(imageApi, Log);
                _tmdb = new TmdbClient(tmdbApiKey, api, Log);
                _recommendations = new RecommendationService(_tmdb, _db, Log);
            }
            Log("Settings saved.", "INFO");
            if (rescan) _ = RescanAsync();
        }

        private void Log(string message, string level = "INFO")
        {
            try { System.Diagnostics.Debug.WriteLine($"[{level}] {message}"); } catch { }
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) { StatusText = message; return; }
            if (dispatcher.CheckAccess()) StatusText = message;
            else dispatcher.InvokeAsync(() => StatusText = message);
        }

        public void Dispose()
        {
            try { _enrichCts?.Cancel(); } catch { }
        }
    }
}
