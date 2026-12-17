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

        private sealed record NavEntry(object View, string SelectedNav, LibraryTitle? DetailTitle, CastMember? Person, double ScrollOffset);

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

        partial void OnMoviesPathChanged(string value) => OnPropertyChanged(nameof(LoadingSubtitle));
        partial void OnTvPathChanged(string value) => OnPropertyChanged(nameof(LoadingSubtitle));

        /// <summary>Subtitle on the loading overlay (real paths once settings are read).</summary>
        public string LoadingSubtitle =>
            string.IsNullOrWhiteSpace(MoviesPath) && string.IsNullOrWhiteSpace(TvPath)
                ? "Preparing your library, artwork and details…"
                : $"Preparing your library from {MoviesPath} and {TvPath}…";

        public bool IsFileWatched(string filePath) =>
            !string.IsNullOrEmpty(filePath) && _watchedFiles.Contains(filePath);
        [ObservableProperty] private string _selectedNav = "Home";

        public HomeViewModel Home { get; private set; } = null!;
        public BrowseViewModel Browse { get; private set; } = null!;
        public DetailViewModel Detail { get; private set; } = null!;
        public WatchLaterViewModel WatchLater { get; private set; } = null!;
        public WhatsHotViewModel WhatsHot { get; private set; } = null!;
        public PersonViewModel Person { get; private set; } = null!;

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
        public bool IsWhatsHotActive => SelectedNav == "WhatsHot";

        public MainViewModel()
        {
            Home = new HomeViewModel(this);
            Browse = new BrowseViewModel(this);
            Detail = new DetailViewModel(this);
            WatchLater = new WatchLaterViewModel(this);
            WhatsHot = new WhatsHotViewModel(this);
            Person = new PersonViewModel(this);
            CurrentView = Home;
            _ = InitializeAsync();
        }

        partial void OnSelectedNavChanged(string value)
        {
            OnPropertyChanged(nameof(IsHomeActive));
            OnPropertyChanged(nameof(IsMoviesActive));
            OnPropertyChanged(nameof(IsTvActive));
            OnPropertyChanged(nameof(IsWatchLaterActive));
            OnPropertyChanged(nameof(IsWhatsHotActive));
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

                if (!_tmdb.HasApiKey)
                    Log("No TMDb API key saved — artwork/metadata enrichment is disabled. Open Settings to add the key you use in ShowStasher.", "WARN");

                _initialized = true;

                // Probe connectivity in parallel with the scan: a live network
                // interface with no route to the internet would otherwise make
                // every metadata/image request wait out its HTTP timeout.
                var onlineProbe = NetworkState.ProbeAsync();

                // 1) Instant paint from the last scan index (still behind the
                //    loading overlay; the fresh scan below replaces it).
                var indexed = await _db.LoadLibraryIndexAsync();
                if (indexed.Count > 0)
                {
                    SetLibrary(indexed);
                    await ApplyCachedMetadataAsync(indexed);
                    Log($"Loaded {indexed.Count:N0} titles from the last scan.", "INFO");
                }

                // 2) Fresh scan while the loading overlay stays up.
                Log("Scanning library folders…", "INFO");
                await RescanAsync();

                bool online = await onlineProbe;

                // 3) Match every not-yet-matched title (awaited so the loading
                //    screen does not hand over to a half-matched library).
                if (online && _tmdb.HasApiKey)
                {
                    await EnrichLibraryAsync(_enrichCts.Token);
                }
                else if (!online)
                {
                    Log("No internet connection — skipping online matching; using cached artwork and details.", "WARN");
                }
                else
                {
                    Log("No TMDb API key — skipping online matching; showing cached artwork and local titles.", "WARN");
                }

                // 4) Physically cache poster/backdrop files for every title so
                //    the rails paint immediately and the library still shows
                //    artwork with no internet later.
                await PrefetchLibraryImagesAsync();

                // 5) Build Home (hero + rails), Watch Later and What's Hot in
                //    parallel and wait for their images to decode plus Browse
                //    posters so navigation needs no further wait.
                await Task.WhenAll(Home.RefreshAsync(), WatchLater.RefreshAsync(), WhatsHot.RefreshAsync());
                await LoadPostersAsync(Browse.Items.ToList());

                // 6) Everything is ready: dismiss the loading overlay.
                if (Application.Current?.Dispatcher is { } dispatcher)
                    await dispatcher.InvokeAsync(() =>
                    {
                        ProgressValue = 0;
                        StatusText = $"Ready — {LibrarySummary}";
                        IsLoading = false;
                    });
                else
                {
                    IsLoading = false;
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Log($"Startup failed: {ex.Message}", "ERROR");
                try { IsLoading = false; } catch { }
            }
        }

        private async Task PrefetchLibraryImagesAsync()
        {
            if (_posters == null) return;
            var snapshot = LibrarySnapshot();
            if (snapshot.Count == 0) return;

            bool online = NetworkState.IsOnline;
            Log($"Caching artwork for {snapshot.Count:N0} titles…", "INFO");
            IsBusy = true;
            ProgressValue = 0;
            int lastPercent = -1;
            void Report(int done, int total)
            {
                if (total <= 0) return;
                int percent = (int)Math.Round(100.0 * done / total);
                if (percent == lastPercent) return;
                lastPercent = percent;
                double value = percent;
                string text = $"Caching artwork… {done:N0} / {total:N0}";
                var dispatcher = Application.Current?.Dispatcher;
                if (dispatcher == null) { StatusText = text; ProgressValue = value; return; }
                dispatcher.InvokeAsync(() => { StatusText = text; ProgressValue = value; });
            }

            try
            {
                var (cached, total) = await _posters.PrefetchImagesAsync(
                    snapshot,
                    allowNetwork: online,
                    includeBackdrops: true,
                    onProgress: Report,
                    cancellationToken: _enrichCts?.Token ?? default);
                Log($"Artwork cached: {cached:N0} / {total:N0} image files ready{(online ? string.Empty : " (offline)")}.", "INFO");
            }
            finally
            {
                if (Application.Current?.Dispatcher is { } dispatcher)
                    await dispatcher.InvokeAsync(() => { IsBusy = false; ProgressValue = 0; });
                else { IsBusy = false; ProgressValue = 0; }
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
                WhatsHot.NotifyLibraryChanged();
            });
        }

        public List<LibraryTitle> LibrarySnapshot()
        {
            lock (_library) return _library.ToList();
        }

        private sealed record DuplicateGroupInfo(int GroupCount, int SameYearCount);

        /// <summary>
        /// For each folder, how many folders in the library share its
        /// LookupKey+type (organiser cache key) and how many of those also share
        /// its folder year. Used to decide whether shared metadata stored under
        /// that key can be trusted for this specific folder.
        /// </summary>
        private static Dictionary<string, DuplicateGroupInfo> BuildDuplicateGroups(IReadOnlyList<LibraryTitle> titles)
        {
            var result = new Dictionary<string, DuplicateGroupInfo>(StringComparer.OrdinalIgnoreCase);
            var groups = titles.GroupBy(t =>
                $"{(t.LookupKey ?? string.Empty).Trim().ToLowerInvariant()}|{(t.Type == "Series" ? "series" : "movie")}",
                StringComparer.OrdinalIgnoreCase);
            foreach (var group in groups)
            {
                var list = group.ToList();
                int count = list.Count;
                foreach (var title in list)
                {
                    int? year = title.ParsedYear ?? title.Year;
                    int sameYear = year.HasValue
                        ? list.Count(other => (other.ParsedYear ?? other.Year) == year)
                        : 1;
                    if (!string.IsNullOrEmpty(title.FolderPath))
                        result[title.FolderPath] = new DuplicateGroupInfo(count, sameYear);
                }
            }
            return result;
        }

        /// <summary>
        /// True when no other library folder shares this folder's shared-cache
        /// key (LookupKey+type), so writing MetadataMatches cannot clobber a twin.
        /// </summary>
        private bool IsUniqueLookupGroup(LibraryTitle title)
        {
            string organiserType = title.Type == "Series" ? "series" : "movie";
            return LibrarySnapshot().Count(t =>
                string.Equals(t.Type, title.Type, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(t.LookupKey, title.LookupKey, StringComparison.OrdinalIgnoreCase)) <= 1;
        }

        /// <summary>
        /// Applies legacy organiser cache + shared matches + detail cache (no network).
        /// Same-name folders (different year, or animated vs live-action) are
        /// resolved per-folder via ViewerMetadataMatches and duplicate-aware
        /// shared-metadata guards so twins never inherit each other's match.
        /// </summary>
        public async Task ApplyCachedMetadataAsync(IReadOnlyList<LibraryTitle> titles)
        {
            if (_db == null) return;

            var viewerMatches = await _db.GetAllViewerMatchesAsync();
            var viewerByFolder = new Dictionary<string, ViewerMatchRecord>(StringComparer.OrdinalIgnoreCase);
            var viewerByIdentity = new Dictionary<string, ViewerMatchRecord>(StringComparer.OrdinalIgnoreCase);
            foreach (var match in viewerMatches)
            {
                if (!string.IsNullOrWhiteSpace(match.FolderPath))
                    viewerByFolder[match.FolderPath] = match;
                if (!string.IsNullOrWhiteSpace(match.IdentityKey) && !viewerByIdentity.ContainsKey(match.IdentityKey))
                    viewerByIdentity[match.IdentityKey] = match;
            }
            var duplicateGroups = BuildDuplicateGroups(titles);

            foreach (var title in titles)
            {
                string organiserType = title.Type == "Series" ? "series" : "movie";
                var dup = duplicateGroups.TryGetValue(title.FolderPath, out var info)
                    ? info
                    : new DuplicateGroupInfo(1, 1);
                var t = title;

                ViewerMatchRecord? viewerMatch = null;
                if (!string.IsNullOrEmpty(t.FolderPath))
                    viewerByFolder.TryGetValue(t.FolderPath, out viewerMatch);
                if (viewerMatch == null && !string.IsNullOrEmpty(t.IdentityKey))
                    viewerByIdentity.TryGetValue(t.IdentityKey, out viewerMatch);

                var legacy = await _db.GetLegacyMetadataAsync(t.LookupKey, organiserType);
                bool applyLegacy = legacy != null &&
                    LibraryTitle.CanUseSharedMetadata(t, legacy.Year, dup.GroupCount, dup.SameYearCount);

                MetadataMatchRecord? sharedMatch = null;
                if (viewerMatch == null)
                {
                    var candidate = await _db.GetMetadataMatchAsync(t.LookupKey, organiserType);
                    if (candidate != null &&
                        LibraryTitle.CanUseSharedMetadata(t, candidate.Year, dup.GroupCount, dup.SameYearCount))
                        sharedMatch = candidate;
                }

                int? tmdbId = viewerMatch?.ProviderId ?? sharedMatch?.ProviderId;
                string matchedTitle = viewerMatch?.Title ?? sharedMatch?.Title ?? string.Empty;
                int? matchedYear = viewerMatch?.Year ?? sharedMatch?.Year;

                TmdbDetail? detail = null;
                if (tmdbId.HasValue)
                    detail = await _db.GetDetailCacheAsync(tmdbId.Value, t.TmdbMediaType, allowStaleSchema: true);

                void Apply()
                {
                    if (applyLegacy && legacy != null)
                        t.ApplyLegacy(legacy.Title, legacy.Year, legacy.Synopsis, legacy.Cast, legacy.Rating, legacy.Pg, legacy.PosterUrl);
                    if (tmdbId.HasValue)
                    {
                        t.TmdbId = tmdbId.Value;
                        if (detail != null)
                        {
                            t.ApplyDetail(detail);
                        }
                        else
                        {
                            t.IsMatched = true;
                            if (!string.IsNullOrWhiteSpace(matchedTitle)) t.Title = matchedTitle;
                            if (matchedYear.HasValue) t.Year = matchedYear;
                        }
                    }
                    if (t.Year == null) t.Year = t.ParsedYear;
                    t.RefreshComputed();
                }

                var dispatcher = Application.Current?.Dispatcher;
                if (dispatcher == null) Apply();
                else await dispatcher.InvokeAsync(Apply);
            }
            Browse.RefreshGenres();
            WhatsHot.NotifyLibraryChanged();
        }

        /// <summary>Match + fetch details for every title without a TMDb id (or missing schema-v2 metadata).</summary>
        public async Task EnrichLibraryAsync(CancellationToken ct)
        {
            if (_tmdb == null || !_tmdb.HasApiKey || _db == null) return;
            var pending = LibrarySnapshot()
                .Where(t => !t.TmdbId.HasValue || string.IsNullOrWhiteSpace(t.OriginalLanguage))
                .OrderBy(t => t.DisplayTitle, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (pending.Count == 0) return;
            if (!NetworkState.IsOnline)
            {
                Log("No internet connection — skipping online matching; using cached artwork and details.", "WARN");
                return;
            }

            Log($"Matching artwork/metadata for {pending.Count:N0} titles…", "INFO");
            IsBusy = true;
            int done = 0, skippedOffline = 0;
            try
            {
                var gate = new SemaphoreSlim(4, 4);
                var tasks = pending.Select(async title =>
                {
                    await gate.WaitAsync(ct);
                    try
                    {
                        if (_tmdb.IsCircuitOpen || !NetworkState.IsOnline)
                        {
                            Interlocked.Increment(ref skippedOffline);
                            return;
                        }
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
                if (Volatile.Read(ref skippedOffline) > 0)
                    Log($"Network unreachable — stopped matching early ({skippedOffline:N0} titles left for a later launch). Cached artwork and metadata remain available offline.", "WARN");
                else
                    Log($"Enrichment complete — {LibrarySnapshot().Count(t => t.TmdbId.HasValue):N0} titles matched on TMDb.", "INFO");
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Log($"Enrichment stopped: {ex.Message}", "WARN"); }
            finally
            {
                await Application.Current.Dispatcher.InvokeAsync(() => { IsBusy = false; ProgressValue = 0; });
                Browse.RefreshGenres();
                WhatsHot.NotifyLibraryChanged();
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

        private readonly Dictionary<string, SemaphoreSlim> _matchGroupLocks = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// A gate shared by every folder with the same title+type when the library
        /// contains more than one of them; auto-matching runs one at a time per
        /// group so the second twin can see the TMDb id the first one claimed.
        /// </summary>
        private SemaphoreSlim? GetDuplicateGroupLock(LibraryTitle title)
        {
            var snapshot = LibrarySnapshot();
            int siblings = snapshot.Count(t =>
                string.Equals(t.Type, title.Type, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(t.LookupKey, title.LookupKey, StringComparison.OrdinalIgnoreCase));
            if (siblings <= 1) return null;
            string key = $"{(title.Type == "Series" ? "series" : "movie")}|{title.LookupKey}".ToLowerInvariant();
            lock (_matchGroupLocks)
            {
                if (!_matchGroupLocks.TryGetValue(key, out var gate))
                    _matchGroupLocks[key] = gate = new SemaphoreSlim(1, 1);
                return gate;
            }
        }

        private HashSet<int> GetSiblingMatchedTmdbIds(LibraryTitle title)
        {
            var ids = new HashSet<int>();
            foreach (var t in LibrarySnapshot())
            {
                if (string.Equals(t.FolderPath, title.FolderPath, StringComparison.OrdinalIgnoreCase)) continue;
                if (!string.Equals(t.Type, title.Type, StringComparison.OrdinalIgnoreCase)) continue;
                if (!string.Equals(t.LookupKey, title.LookupKey, StringComparison.OrdinalIgnoreCase)) continue;
                if (t.TmdbId.HasValue) ids.Add(t.TmdbId.Value);
            }
            return ids;
        }

        public async Task<bool> EnrichTitleAsync(LibraryTitle title, CancellationToken ct = default)
        {
            if (_tmdb == null || _db == null || _tmdb.IsCircuitOpen || !NetworkState.IsOnline) return false;
            SemaphoreSlim? groupLock = null;
            bool lockTaken = false;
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

                // Same-name folders (different years / animated vs live-action)
                // must be matched one at a time so the second one excludes the
                // first one's TMDb id instead of taking the same candidate.
                groupLock = GetDuplicateGroupLock(title);
                if (groupLock != null)
                {
                    await groupLock.WaitAsync(ct);
                    lockTaken = true;
                }
                if (title.TmdbId.HasValue) return true;
                if (_tmdb.IsCircuitOpen || !NetworkState.IsOnline) return false;

                // Series folders can be matched more reliably when the on-disk
                // footprint (season/episode count) and the folder's format hint
                // separate same-name twins (remake vs original, animated vs
                // live-action). The extra detail fetch only runs when the
                // search results are genuinely near-tied.
                int? seasonsOnDisk = null, episodeCountOnDisk = null;
                if (title.Type == "Series")
                {
                    if (title.SeasonsOnDisk.Count > 0) seasonsOnDisk = title.SeasonsOnDisk.Count;
                    if (title.FileCount > 0) episodeCountOnDisk = title.FileCount;
                }
                var siblingIds = GetSiblingMatchedTmdbIds(title);
                var best = await _tmdb.SearchBestAsync(
                    title.ParsedTitleOrFolder(),
                    title.ParsedYear ?? title.Year,
                    title.TmdbMediaType,
                    ct,
                    seasonsOnDisk,
                    episodeCountOnDisk,
                    title.FormatHint,
                    (mediaType, id, token) => _recommendations!.GetDetailCachedOrFetchAsync(mediaType, id, token),
                    siblingIds.Count > 0 ? siblingIds : null);
                if (best == null) return false;

                string organiserType = title.Type == "Series" ? "series" : "movie";
                // Folder-exact match is authoritative (twins never clobber each
                // other); the shared organiser table is only updated when this
                // folder is the sole owner of its LookupKey+type.
                await _db.SaveViewerMatchAsync(title.FolderPath, title.IdentityKey, title.LookupKey,
                    organiserType, best.Id, best.Title, best.Year, title.FormatHint);
                if (IsUniqueLookupGroup(title))
                    await _db.SaveMetadataMatchAsync(title.LookupKey, organiserType, best.Id, best.Title, best.Year);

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
            finally
            {
                if (lockTaken) groupLock?.Release();
            }
        }

        public async Task ApplyManualMatchAsync(LibraryTitle title, TmdbCandidate candidate)
        {
            if (_db == null) return;
            string organiserType = title.Type == "Series" ? "series" : "movie";
            await _db.SaveViewerMatchAsync(title.FolderPath, title.IdentityKey, title.LookupKey,
                organiserType, candidate.Id, candidate.Title, candidate.Year, title.FormatHint);
            if (IsUniqueLookupGroup(title))
                await _db.SaveMetadataMatchAsync(title.LookupKey, organiserType, candidate.Id, candidate.Title, candidate.Year);
            var detail = _recommendations != null
                ? await _recommendations.GetDetailCachedOrFetchAsync(candidate.MediaType, candidate.Id)
                : null;
            await Application.Current.Dispatcher.InvokeAsync(() =>
            {
                title.TmdbId = candidate.Id;
                title.IsMatched = true;
                title.PosterLoadedUrl = string.Empty;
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

        // ---------------- Manual watched marking ----------------
        public async Task SetTitleWatchedAsync(LibraryTitle title, bool watched)
        {
            if (_db == null || title == null) return;
            var current = CurrentFor(title);

            if (watched)
            {
                var files = _scanner != null
                    ? await _scanner.EnumerateEpisodesAsync(current)
                    : new List<EpisodeFile>();
                if (files.Count == 0)
                {
                    await _db.RecordWatchedAsync(new WatchedItem
                    {
                        FilePath = current.FolderPath,
                        FolderPath = current.FolderPath,
                        TmdbId = current.TmdbId,
                        MediaType = current.TmdbMediaType,
                        Title = current.DisplayTitle,
                        Type = current.Type,
                        FinishedAt = DateTime.UtcNow,
                    });
                    _watchedFiles.Add(current.FolderPath);
                }
                foreach (var ep in files)
                {
                    await _db.RecordWatchedAsync(new WatchedItem
                    {
                        FilePath = ep.FilePath,
                        FolderPath = current.FolderPath,
                        TmdbId = current.TmdbId,
                        MediaType = current.TmdbMediaType,
                        Title = current.DisplayTitle,
                        Type = current.Type,
                        Season = ep.Season,
                        Episode = ep.Episode,
                        FinishedAt = DateTime.UtcNow,
                    });
                    _watchedFiles.Add(ep.FilePath);
                    await _db.DeletePlaybackHistoryAsync(ep.FilePath);
                }
                // Watched titles leave Watch Later (both key shapes).
                await _db.RemoveWatchLaterAsync(WatchLaterItem.KeyForOwned(current.FolderPath));
                if (current.TmdbId.HasValue)
                    await _db.RemoveWatchLaterAsync(WatchLaterItem.KeyForCandidate(current.TmdbMediaType, current.TmdbId.Value));
            }
            else
            {
                await _db.DeleteWatchedByFolderAsync(current.FolderPath);
                _watchedFiles.RemoveWhere(f => IsPathUnderFolder(f, current.FolderPath));
            }

            await RefreshWatchedFlagsAsync(current, title);
            StatusText = watched
                ? $"Marked '{current.DisplayTitle}' as watched \u2713"
                : $"Unmarked '{current.DisplayTitle}' as watched";
            if (Browse.HideWatched) Browse.ApplyFilters();
            _ = Home.RefreshAsync();
            _ = WatchLater.RefreshAsync();
        }

        public async Task SetEpisodeWatchedAsync(LibraryTitle title, EpisodeFile episode, bool watched)
        {
            if (_db == null || title == null || episode == null) return;
            var current = CurrentFor(title);
            if (watched)
            {
                await _db.RecordWatchedAsync(new WatchedItem
                {
                    FilePath = episode.FilePath,
                    FolderPath = current.FolderPath,
                    TmdbId = current.TmdbId,
                    MediaType = current.TmdbMediaType,
                    Title = current.DisplayTitle,
                    Type = current.Type,
                    Season = episode.Season,
                    Episode = episode.Episode,
                    FinishedAt = DateTime.UtcNow,
                });
                _watchedFiles.Add(episode.FilePath);
                await _db.DeletePlaybackHistoryAsync(episode.FilePath);
            }
            else
            {
                await _db.DeleteWatchedAsync(episode.FilePath);
                _watchedFiles.Remove(episode.FilePath);
            }
            episode.IsWatched = watched;
            await RefreshWatchedFlagsAsync(current, title);
            if (Browse.HideWatched) Browse.ApplyFilters();
            _ = Home.RefreshAsync();
        }

        private static bool IsPathUnderFolder(string filePath, string folderPath) =>
            string.Equals(filePath, folderPath, StringComparison.OrdinalIgnoreCase) ||
            filePath.StartsWith(folderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

        /// <summary>Recomputes IsWatched/HasWatchedEpisode on the given instances from _watchedFiles.</summary>
        private async Task RefreshWatchedFlagsAsync(params LibraryTitle[] titles)
        {
            foreach (var t in titles.Distinct())
            {
                bool hasEpisode = false, complete = false;
                if (t.Type == "Series" && _scanner != null)
                {
                    try
                    {
                        var eps = await _scanner.EnumerateEpisodesAsync(t);
                        hasEpisode = eps.Any(e => _watchedFiles.Contains(e.FilePath));
                        complete = eps.Count > 0 && eps.All(e => _watchedFiles.Contains(e.FilePath));
                    }
                    catch { }
                }
                bool isWatched = t.Type == "Series" ? complete : _watchedFiles.Any(f => IsPathUnderFolder(f, t.FolderPath));
                var target = t;
                var dispatcher = Application.Current?.Dispatcher;
                if (dispatcher == null)
                {
                    target.HasWatchedEpisode = hasEpisode;
                    target.IsWatched = isWatched;
                    target.RefreshComputed();
                }
                else
                {
                    await dispatcher.InvokeAsync(() =>
                    {
                        target.HasWatchedEpisode = hasEpisode;
                        target.IsWatched = isWatched;
                        target.RefreshComputed();
                    });
                }
            }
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

        /// <summary>Awaits poster loading/decoding for a set of titles (used before dismissing the loading overlay).</summary>
        public async Task LoadPostersAsync(IEnumerable<LibraryTitle> titles)
        {
            var tasks = titles
                .Where(t => t != null)
                .Distinct()
                .Select(LoadPosterAsync)
                .ToList();
            if (tasks.Count == 0) return;
            await Task.WhenAll(tasks);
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

        /// <summary>Opens the cast/person page: owned titles featuring that person.</summary>
        public void OpenPerson(CastMember? person)
        {
            if (person == null) return;
            PushCurrent();
            SelectedNav = string.Empty;
            CurrentView = Person;
            _ = OpenDetailSafeAsync(() => Person.LoadAsync(person));
        }

        private NavEntry CaptureCurrent()
        {
            double offset = CurrentView switch
            {
                HomeViewModel h => h.PendingScrollOffset > 0 ? h.PendingScrollOffset : h.ScrollOffset,
                BrowseViewModel b => b.PendingScrollOffset > 0 ? b.PendingScrollOffset : b.ScrollOffset,
                WatchLaterViewModel w => w.PendingScrollOffset > 0 ? w.PendingScrollOffset : w.ScrollOffset,
                DetailViewModel d => d.PendingScrollOffset > 0 ? d.PendingScrollOffset : d.ScrollOffset,
                PersonViewModel p => p.PendingScrollOffset > 0 ? p.PendingScrollOffset : p.ScrollOffset,
                WhatsHotViewModel wh => wh.PendingScrollOffset > 0 ? wh.PendingScrollOffset : wh.ScrollOffset,
                _ => 0,
            };
            LibraryTitle? detailTitle = CurrentView is DetailViewModel dvm ? dvm.Title : null;
            CastMember? person = CurrentView is PersonViewModel pvm ? pvm.Person : null;
            return new NavEntry(CurrentView!, SelectedNav, detailTitle, person, offset);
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
                    case PersonViewModel person:
                        if (entry.Person != null)
                            _ = OpenDetailSafeAsync(() => person.LoadAsync(entry.Person, restoreOffset: entry.ScrollOffset));
                        break;
                    case WhatsHotViewModel hot:
                        hot.PendingScrollOffset = entry.ScrollOffset;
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

        /// <summary>Re-scans the library folders (also re-applies matches/watched flags).</summary>
        [RelayCommand]
        private async Task RescanLibraryAsync()
        {
            await RescanAsync();
            await Home.RefreshAsync();
            StatusText = $"Rescan complete — {LibrarySummary}";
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
        private async Task GoWhatsHotAsync()
        {
            PushCurrentIfChanged(WhatsHot);
            SelectedNav = "WhatsHot";
            CurrentView = WhatsHot;
            await WhatsHot.RefreshAsync();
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
