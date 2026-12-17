using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ShowStasher.Viewer.Models;
using ShowStasher.Viewer.Services;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using Application = System.Windows.Application;

namespace ShowStasher.Viewer.MVVM.ViewModels
{
    /// <summary>One poster card on What's Hot: either an owned title (opens the owned copy) or an online-only TMDb hit (opens preview).</summary>
    public partial class HotCardItem : ObservableObject
    {
        public TmdbCandidate Candidate { get; }
        public LibraryTitle? Owned { get; }

        [ObservableProperty] private ImageSource? _posterImage;

        public HotCardItem(TmdbCandidate candidate, LibraryTitle? owned)
        {
            Candidate = candidate;
            Owned = owned;
        }

        public string Key => $"{Candidate.MediaType}:{Candidate.Id}";
        public bool IsOwned => Owned != null;
        public bool HasOwnedBadge => IsOwned;
        public bool IsAnime => HotFeedService.IsAnime(Candidate) || (Owned?.IsAnime ?? false);
        public string DisplayTitle => Owned?.DisplayTitle ?? Candidate.DisplayTitle;

        public string TypeBadge => Candidate.MediaType == "tv"
            ? (IsAnime ? "ANIME TV" : "TV")
            : (IsAnime ? "ANIME FILM" : "MOVIE");

        public string RatingText => Candidate.VoteAverage > 0
            ? $"★ {(int)Math.Round(Candidate.VoteAverage * 10)}%"
            : string.Empty;

        public bool HasRating => Candidate.VoteAverage > 0;

        public string MetaLine
        {
            get
            {
                var parts = new List<string>();
                if (Candidate.Year.HasValue) parts.Add(Candidate.Year.Value.ToString());
                if (Owned != null && !string.IsNullOrWhiteSpace(Owned.ResolutionLabel))
                    parts.Add(Owned.ResolutionLabel);
                parts.Add(Candidate.MediaType == "tv" ? "TV Series" : "Movie");
                return string.Join("  •  ", parts);
            }
        }
    }

    /// <summary>One filtered rail on What's Hot (tab-specific children of a HotFeedSection).</summary>
    public class HotSectionViewModel
    {
        public string Key { get; }
        public string Title { get; }
        public string Subtitle { get; }
        public ObservableCollection<HotCardItem> Items { get; } = new();
        public bool HasItems => Items.Count > 0;

        public HotSectionViewModel(string key, string title, string subtitle, IEnumerable<HotCardItem> items)
        {
            Key = key;
            Title = title;
            Subtitle = subtitle;
            foreach (var item in items) Items.Add(item);
        }
    }

    /// <summary>
    /// Full-page "What's Hot": online trending/discovery (especially anime)
    /// from TMDb, cached for 6 hours. Unlike owned-only recommendation rails
    /// this deliberately shows online hits too (JUSTWATCH-style discovery);
    /// each card is resolved against the library and badged IN YOUR LIBRARY
    /// when owned, so owned hits open the local detail page and online-only
    /// hits open the preview detail page. Tabs (All / Movies / TV Series /
    /// Anime) filter the same cached snapshot without another network call.
    /// </summary>
    public partial class WhatsHotViewModel : ObservableObject
    {
        private readonly MainViewModel _owner;
        private HotFeedSnapshot? _snapshot;
        private Dictionary<string, HotCardItem> _cards = new(StringComparer.OrdinalIgnoreCase);
        private bool _refreshing;
        private CancellationTokenSource? _heroCts;

        [ObservableProperty] private string _selectedTab = "All";
        [ObservableProperty] private double _scrollOffset;
        [ObservableProperty] private HotCardItem? _hero;
        [ObservableProperty] private ImageSource? _heroBackdropImage;
        [ObservableProperty] private string _heroProviderText = string.Empty;
        [ObservableProperty] private string _statusText = "Loading online trends…";
        [ObservableProperty] private string _emptyMessage = string.Empty;
        [ObservableProperty] private bool _isRefreshing;
        [ObservableProperty] private bool _hasLoaded;

        public double PendingScrollOffset { get; set; }

        public IReadOnlyList<string> Tabs { get; } = new[] { "All", "Movies", "TV Series", "Anime" };
        public ObservableCollection<HotSectionViewModel> Sections { get; } = new();
        public ObservableCollection<HotCardItem> OwnedHot { get; } = new();

        public bool HasHero => Hero != null;
        public bool HasHeroProviders => !string.IsNullOrWhiteSpace(HeroProviderText);
        public bool HasSections => Sections.Count > 0;
        public bool HasOwnedHot => OwnedHot.Count > 0;
        public bool HasEmptyMessage => !string.IsNullOrWhiteSpace(EmptyMessage);
        public bool HasAnyContent => HasHero || HasSections || HasOwnedHot;

        public string OwnedHotTitle => SelectedTab switch
        {
            "Movies" => "Hot movies in your library",
            "TV Series" => "Hot series in your library",
            "Anime" => "Hot anime in your library",
            _ => "Hot in your library",
        };

        public string HeroActionText => Hero?.IsOwned == true ? "▶ Open in your library" : "ⓘ Preview title";

        public WhatsHotViewModel(MainViewModel owner) => _owner = owner;

        partial void OnHeroChanged(HotCardItem? value)
        {
            OnPropertyChanged(nameof(HasHero));
            OnPropertyChanged(nameof(HeroActionText));
            OnPropertyChanged(nameof(HasHeroProviders));
            OnPropertyChanged(nameof(HasAnyContent));
        }

        partial void OnHeroProviderTextChanged(string value) => OnPropertyChanged(nameof(HasHeroProviders));

        partial void OnEmptyMessageChanged(string value) => OnPropertyChanged(nameof(HasEmptyMessage));

        partial void OnSelectedTabChanged(string value)
        {
            OnPropertyChanged(nameof(OwnedHotTitle));
            if (_snapshot == null || _refreshing) return;
            ApplyTab();
            _ = LoadHeroVisualsAsync(Hero);
        }

        [RelayCommand]
        private void OpenCard(HotCardItem? card)
        {
            if (card == null) return;
            if (card.Owned != null) _owner.OpenTitle(card.Owned);
            else _owner.OpenCandidate(card.Candidate);
        }

        [RelayCommand]
        private void OpenHero()
        {
            var card = Hero;
            if (card == null) return;
            if (card.Owned != null) _owner.OpenTitle(card.Owned);
            else _owner.OpenCandidate(card.Candidate);
        }

        [RelayCommand]
        private Task ReloadAsync() => RefreshAsync(force: true);

        public async Task RefreshAsync(bool force = false)
        {
            if (_refreshing || _owner.Recommendations == null) return;
            _refreshing = true;
            IsRefreshing = true;
            try
            {
                HotFeedSnapshot? snapshot = null;
                try
                {
                    snapshot = await _owner.Recommendations.GetHotFeedAsync(force);
                }
                catch (OperationCanceledException) { return; }
                catch (Exception ex)
                {
                    _owner.StatusText = $"What's Hot refresh failed: {ex.Message}";
                }

                if (snapshot != null && snapshot.Sections.Count > 0) _snapshot = snapshot;
                if (_snapshot == null || _snapshot.Sections.Count == 0)
                {
                    await OnUiAsync(() =>
                    {
                        _cards.Clear();
                        Sections.Clear();
                        OwnedHot.Clear();
                        Hero = null;
                        HeroBackdropImage = null;
                        HeroProviderText = string.Empty;
                        EmptyMessage = "What's Hot needs an internet connection once to load online trends. Connect and press Refresh.";
                        StatusText = "Offline — no cached trends yet";
                        HasLoaded = true;
                        NotifyVisibility();
                    });
                    return;
                }

                var library = _owner.LibrarySnapshot();
                var distinctCandidates = _snapshot.Sections
                    .SelectMany(s => s.Items ?? new List<TmdbCandidate>())
                    .Where(c => c != null && c.Id > 0)
                    .GroupBy(c => $"{c.MediaType}:{c.Id}", StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.First())
                    .ToList();
                var resolved = RecommendationService.ResolveCandidates(distinctCandidates, library);
                var ownedByKey = new Dictionary<string, LibraryTitle?>(StringComparer.OrdinalIgnoreCase);
                foreach (var (candidate, owned) in resolved)
                    ownedByKey[$"{candidate.MediaType}:{candidate.Id}"] = owned;

                var cards = new Dictionary<string, HotCardItem>(StringComparer.OrdinalIgnoreCase);
                foreach (var candidate in distinctCandidates)
                {
                    string key = $"{candidate.MediaType}:{candidate.Id}";
                    ownedByKey.TryGetValue(key, out var owned);
                    cards[key] = new HotCardItem(candidate, owned);
                }
                _cards = cards;

                await OnUiAsync(() =>
                {
                    StatusText = BuildStatusText(_snapshot!.FetchedAt);
                    EmptyMessage = string.Empty;
                    ApplyTabInternal();
                });

                // Poster decode/download for every distinct card (shared across
                // sections/tabs, so switching tabs is instant).
                var imageTasks = _cards.Values.Select(async card =>
                {
                    var image = await _owner.Posters.GetCandidatePosterImageAsync(card.Candidate);
                    if (image != null)
                        await OnUiAsync(() => card.PosterImage = image);
                }).ToList();
                await Task.WhenAll(imageTasks);

                await LoadHeroVisualsAsync(Hero);
                await OnUiAsync(() => { HasLoaded = true; });
            }
            finally
            {
                _refreshing = false;
                IsRefreshing = false;
            }
        }

        /// <summary>Re-resolves ownership badges from the current library without refetching TMDb.</summary>
        public void NotifyLibraryChanged()
        {
            if (_snapshot == null) return;
            void Work()
            {
                if (_snapshot == null) return;
                var library = _owner.LibrarySnapshot();
                var candidates = _snapshot.Sections
                    .SelectMany(s => s.Items ?? new List<TmdbCandidate>())
                    .Where(c => c != null && c.Id > 0)
                    .GroupBy(c => $"{c.MediaType}:{c.Id}", StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.First())
                    .ToList();
                var resolved = RecommendationService.ResolveCandidates(candidates, library);
                var ownedByKey = new Dictionary<string, LibraryTitle?>(StringComparer.OrdinalIgnoreCase);
                foreach (var (candidate, owned) in resolved)
                    ownedByKey[$"{candidate.MediaType}:{candidate.Id}"] = owned;

                var old = _cards;
                var cards = new Dictionary<string, HotCardItem>(StringComparer.OrdinalIgnoreCase);
                foreach (var candidate in candidates)
                {
                    string key = $"{candidate.MediaType}:{candidate.Id}";
                    ownedByKey.TryGetValue(key, out var owned);
                    var card = new HotCardItem(candidate, owned);
                    if (old.TryGetValue(key, out var previous)) card.PosterImage = previous.PosterImage;
                    cards[key] = card;
                }
                _cards = cards;
                if (!_refreshing) ApplyTabInternal();
            }

            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.CheckAccess()) dispatcher.InvokeAsync(Work);
            else Work();
        }

        private void ApplyTab()
        {
            CheckOnUi();
            ApplyTabInternal();
        }

        private void ApplyTabInternal()
        {
            if (_snapshot == null) return;
            string tab = SelectedTab ?? "All";
            Sections.Clear();
            OwnedHot.Clear();

            var visible = new List<HotCardItem>();
            foreach (var section in _snapshot.Sections)
            {
                if (string.Equals(tab, "Anime", StringComparison.OrdinalIgnoreCase) &&
                    !(section.Key ?? string.Empty).Contains("anime", StringComparison.OrdinalIgnoreCase))
                    continue;

                var items = new List<HotCardItem>();
                foreach (var candidate in section.Items ?? new List<TmdbCandidate>())
                {
                    if (candidate == null) continue;
                    string key = $"{candidate.MediaType}:{candidate.Id}";
                    if (!_cards.TryGetValue(key, out var card)) continue;
                    if (string.Equals(tab, "Movies", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(candidate.MediaType, "movie", StringComparison.OrdinalIgnoreCase)) continue;
                    if (string.Equals(tab, "TV Series", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(candidate.MediaType, "tv", StringComparison.OrdinalIgnoreCase)) continue;
                    if (string.Equals(tab, "Anime", StringComparison.OrdinalIgnoreCase) && !card.IsAnime) continue;
                    items.Add(card);
                    visible.Add(card);
                }
                if (items.Count > 0)
                    Sections.Add(new HotSectionViewModel(section.Key ?? string.Empty, section.Title, section.Subtitle, items));
            }

            var seenFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var card in visible)
            {
                if (card.Owned == null) continue;
                if (!seenFolders.Add(card.Owned.FolderPath)) continue;
                OwnedHot.Add(card);
            }

            HotCardItem? hero = null;
            foreach (var card in visible)
            {
                if (!string.IsNullOrWhiteSpace(card.Candidate.BackdropUrl)) { hero = card; break; }
            }
            hero ??= visible.FirstOrDefault();
            Hero = hero;
            NotifyVisibility();
        }

        private async Task LoadHeroVisualsAsync(HotCardItem? card)
        {
            _heroCts?.Cancel();
            var cts = new CancellationTokenSource();
            _heroCts = cts;
            var ct = cts.Token;
            if (card == null)
            {
                await OnUiAsync(() =>
                {
                    HeroBackdropImage = null;
                    HeroProviderText = string.Empty;
                });
                return;
            }

            await OnUiAsync(() =>
            {
                HeroBackdropImage = null;
                HeroProviderText = string.Empty;
            });

            ImageSource? backdrop = null;
            try { backdrop = await _owner.Posters.GetCandidateBackdropImageAsync(card.Candidate, 1280); }
            catch { backdrop = null; }
            if (ct.IsCancellationRequested) return;
            if (backdrop != null)
            {
                await OnUiAsync(() =>
                {
                    if (ReferenceEquals(Hero, card)) HeroBackdropImage = backdrop;
                });
            }

            WatchProviderInfo? info = null;
            try
            {
                info = await _owner.Recommendations.GetWatchProvidersCachedOrFetchAsync(
                    card.Candidate.MediaType, card.Candidate.Id, RecommendationService.WatchRegion, ct);
            }
            catch (OperationCanceledException) { return; }
            catch { info = null; }
            if (ct.IsCancellationRequested) return;
            string summary = info?.SummaryText ?? string.Empty;
            await OnUiAsync(() =>
            {
                if (ReferenceEquals(Hero, card)) HeroProviderText = summary;
            });
        }

        private string BuildStatusText(DateTime fetchedAtUtc)
        {
            var utc = fetchedAtUtc.Kind == DateTimeKind.Local
                ? fetchedAtUtc.ToUniversalTime()
                : DateTime.SpecifyKind(fetchedAtUtc, DateTimeKind.Utc);
            var age = DateTime.UtcNow - utc;
            if (age < TimeSpan.Zero) age = TimeSpan.Zero;
            string when = age < TimeSpan.FromMinutes(2) ? "just now"
                : age < TimeSpan.FromHours(1) ? $"{(int)age.TotalMinutes} min ago"
                : age < TimeSpan.FromDays(1) ? $"{(int)age.TotalHours} h ago"
                : utc.ToLocalTime().ToString("d MMM yyyy");
            bool offline = _owner.Recommendations != null && _owner.Recommendations.IsOffline;
            return offline
                ? $"Showing cached online trends ({when}) — offline"
                : $"Updated {when}  •  trending movies, TV and anime";
        }

        private void NotifyVisibility()
        {
            OnPropertyChanged(nameof(HasHero));
            OnPropertyChanged(nameof(HeroActionText));
            OnPropertyChanged(nameof(HasHeroProviders));
            OnPropertyChanged(nameof(HasSections));
            OnPropertyChanged(nameof(HasOwnedHot));
            OnPropertyChanged(nameof(HasEmptyMessage));
            OnPropertyChanged(nameof(HasAnyContent));
            OnPropertyChanged(nameof(OwnedHotTitle));
        }

        private static void CheckOnUi()
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.CheckAccess())
                throw new InvalidOperationException("WhatsHotViewModel UI update must run on the dispatcher thread.");
        }

        private static Task OnUiAsync(Action action)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) { action(); return Task.CompletedTask; }
            if (dispatcher.CheckAccess()) { action(); return Task.CompletedTask; }
            return dispatcher.InvokeAsync(action).Task;
        }
    }
}
