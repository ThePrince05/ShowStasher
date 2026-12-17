using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ShowStasher.Viewer.Models;
using ShowStasher.Viewer.MVVM.Views;
using ShowStasher.Viewer.Services;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using Application = System.Windows.Application;

namespace ShowStasher.Viewer.MVVM.ViewModels
{
    public partial class CastItemViewModel : ObservableObject
    {
        public CastMember Member { get; }
        [ObservableProperty] private ImageSource? _profileImage;

        public CastItemViewModel(CastMember member) => Member = member;
        public string Name => Member.Name;
        public string Character => Member.DisplayCharacter;
        public bool HasProfile => !string.IsNullOrWhiteSpace(Member.ProfileUrl);
    }

    public partial class DetailViewModel : ObservableObject
    {
        private readonly MainViewModel _owner;
        private LibraryTitle? _title;
        private CancellationTokenSource? _loadCts;
        private Dictionary<int, string> _episodeTitles = new();

        // Trailers open in the user's default browser (shell association, e.g.
        // Brave) - no embedded WebView2 any more. (Binding WebView2.Source used
        // to throw on unload when WPF pushed null into it; see SCHEMA §6.)
        public string TrailerButtonText => "▶ Trailer";

        [ObservableProperty] private string _playButtonText = "▶ Play";
        [ObservableProperty] private int? _selectedSeason;
        [ObservableProperty] private bool _isSeries;
        [ObservableProperty] private bool _isMatched;
        [ObservableProperty] private bool _showEpisodes;
        [ObservableProperty] private string _diskPathText = string.Empty;
        [ObservableProperty] private bool _isInWatchLater;
        [ObservableProperty] private double _scrollOffset;
        [ObservableProperty] private string _whereToWatchText = string.Empty;
        [ObservableProperty] private string _watchProvidersLink = string.Empty;

        public bool HasWhereToWatch => !string.IsNullOrWhiteSpace(WhereToWatchText);
        public bool HasWatchLink => !string.IsNullOrWhiteSpace(WatchProvidersLink);

        partial void OnWhereToWatchTextChanged(string value) => OnPropertyChanged(nameof(HasWhereToWatch));
        partial void OnWatchProvidersLinkChanged(string value) => OnPropertyChanged(nameof(HasWatchLink));

        public double PendingScrollOffset { get; set; }

        public string WatchLaterButtonText => IsInWatchLater ? "✓ In Watch Later" : "＋ Watch Later";

        partial void OnIsInWatchLaterChanged(bool value) => OnPropertyChanged(nameof(WatchLaterButtonText));

        // Manual watched toggle (title level): movies toggle their file, series
        // mark/unmark ALL episodes. Text reflects full/partial/none state.
        [ObservableProperty] private string _watchedButtonText = "Mark watched";

        public string MatchButtonText => Title?.IsMatched == true ? "Change match…" : "Find match…";

        partial void OnIsMatchedChanged(bool value) => OnPropertyChanged(nameof(MatchButtonText));

        private string ComputeWatchedButtonText()
        {
            if (Title == null) return "Mark watched";
            if (Title.IsWatched) return "✓ Watched";
            if (Title.HasWatchedEpisode) return "Mark all watched";
            return "Mark watched";
        }

        private void RefreshWatchedButtonText() => WatchedButtonText = ComputeWatchedButtonText();

        public ObservableCollection<EpisodeFile> Episodes { get; } = new();
        public ObservableCollection<int> Seasons { get; } = new();
        public ObservableCollection<CastItemViewModel> CastItems { get; } = new();
        public ObservableCollection<LibraryTitle> MoreLikeThis { get; } = new();

        private List<EpisodeFile> _allEpisodes = new();

        public LibraryTitle? Title
        {
            get => _title;
            private set => SetProperty(ref _title, value);
        }

        public bool HasMoreLikeThis => MoreLikeThis.Count > 0;
        public bool HasCast => CastItems.Count > 0;
        public bool HasTrailer => Title != null && !string.IsNullOrWhiteSpace(Title.TrailerYouTubeKey);
        public string TrailerUrl => Title == null ? string.Empty : $"https://www.youtube.com/watch?v={Title.TrailerYouTubeKey}";

        public DetailViewModel(MainViewModel owner) => _owner = owner;

        [RelayCommand]
        private void OpenTitle(LibraryTitle? title) => _owner.OpenTitle(title);

        [RelayCommand]
        private void OpenPerson(CastItemViewModel? item)
        {
            if (item?.Member != null) _owner.OpenPerson(item.Member);
        }

        [RelayCommand]
        private void OpenWatchLink()
        {
            if (string.IsNullOrWhiteSpace(WatchProvidersLink)) return;
            PlaybackService.OpenUrl(WatchProvidersLink, (m, _) => _owner.StatusText = m);
        }

        [RelayCommand]
        private void Back() => _owner.GoBackCommand.Execute(null);

        [RelayCommand]
        private async Task PlayMainAsync()
        {
            if (Title == null) return;
            if (!Title.IsOnDisk)
            {
                _owner.StatusText = $"'{Title.DisplayTitle}' is not in your library — it's on the trending-not-owned rail. Trailer and details only.";
                return;
            }
            var file = _allEpisodes.FirstOrDefault(e =>
                !SelectedSeason.HasValue || e.Season == SelectedSeason)
                ?? _allEpisodes.FirstOrDefault();
            if (file == null)
            {
                var episodes = await _owner.Scanner.EnumerateEpisodesAsync(Title);
                file = episodes.FirstOrDefault();
            }
            if (file == null) { _owner.StatusText = "No media file found for this title."; return; }
            if (PlaybackService.PlayFile(file.FilePath, (m, l) => _owner.StatusText = m))
                await _owner.Db.RecordPlaybackAsync(Title.FolderPath, file.FilePath);
        }

        [RelayCommand]
        private async Task PlayEpisodeAsync(EpisodeFile? episode)
        {
            if (Title == null || episode == null || !Title.IsOnDisk) return;
            if (PlaybackService.PlayFile(episode.FilePath, (m, l) => _owner.StatusText = m))
                await _owner.Db.RecordPlaybackAsync(Title.FolderPath, episode.FilePath);
        }

        [RelayCommand]
        private async Task ToggleWatchLaterAsync()
        {
            if (Title == null) return;
            try
            {
                string key = WatchLaterItem.KeyForTitle(Title);
                if (IsInWatchLater)
                {
                    await _owner.Db.RemoveWatchLaterAsync(key);
                    IsInWatchLater = false;
                    _owner.StatusText = $"Removed '{Title.DisplayTitle}' from Watch Later.";
                }
                else
                {
                    await _owner.Db.AddWatchLaterAsync(WatchLaterItem.FromTitle(Title, DateTime.UtcNow));
                    IsInWatchLater = true;
                    _owner.StatusText = $"Added '{Title.DisplayTitle}' to Watch Later.";
                }
            }
            catch (Exception ex)
            {
                _owner.StatusText = $"Watch Later update failed: {ex.Message}";
            }
        }

        [RelayCommand]
        private async Task ToggleWatchedAsync()
        {
            if (Title == null) return;
            try
            {
                bool target = !Title.IsWatched;
                await _owner.SetTitleWatchedAsync(Title, target);
                RefreshWatchedButtonText();
            }
            catch (Exception ex)
            {
                _owner.StatusText = $"Watched update failed: {ex.Message}";
            }
        }

        [RelayCommand]
        private async Task ToggleEpisodeWatchedAsync(EpisodeFile? episode)
        {
            if (Title == null || episode == null) return;
            try
            {
                await _owner.SetEpisodeWatchedAsync(Title, episode, !episode.IsWatched);
                RefreshWatchedButtonText();
            }
            catch (Exception ex)
            {
                _owner.StatusText = $"Episode watched update failed: {ex.Message}";
            }
        }

        [RelayCommand]
        private void OpenFolder()
        {
            if (Title != null && Title.IsOnDisk)
                PlaybackService.OpenFolder(Title.FolderPath, (m, l) => _owner.StatusText = m);
        }

        [RelayCommand]
        private void OpenTrailerInBrowser()
        {
            if (Title == null || string.IsNullOrWhiteSpace(Title.TrailerYouTubeKey))
            {
                _owner.StatusText = "No trailer found on TMDb for this title yet.";
                return;
            }
            PlaybackService.OpenUrl(TrailerUrl, (m, l) => _owner.StatusText = m);
        }

        [RelayCommand]
        private async Task RematchAsync()
        {
            if (Title == null || _owner.Tmdb == null) return;
            var picker = new MatchPickerWindow(Title, _owner.Tmdb)
            {
                Owner = Application.Current.MainWindow,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
            };
            if (picker.ShowDialog() == true && picker.SelectedCandidate != null)
            {
                _owner.StatusText = $"Matched '{Title.DisplayTitle}' to {picker.SelectedCandidate.DisplayTitle}.";
                await _owner.ApplyManualMatchAsync(Title, picker.SelectedCandidate);
            }
        }

        partial void OnSelectedSeasonChanged(int? value)
        {
            if (_title == null || !value.HasValue) return;
            _ = ApplySeasonAsync(value.Value);
        }

        /// <summary>
        /// Opens a TMDb candidate that is not in the library as an ephemeral,
        /// metadata-only title (FolderPath empty, IsOnDisk=false). Detail fetch,
        /// cast, trailer and owned "More like this" all work; playback is hidden.
        /// </summary>
        public Task LoadCandidateAsync(TmdbCandidate candidate)
        {
            var title = new LibraryTitle
            {
                FolderPath = string.Empty,
                RootPath = string.Empty,
                Type = candidate.MediaType == "tv" ? "Series" : "Movie",
                FolderTitle = candidate.Title,
                ParsedTitle = candidate.Title,
                Title = candidate.Title,
                ParsedYear = candidate.Year,
                Year = candidate.Year,
                LookupKey = ShowStasher.Viewer.Helpers.TitleNormalizer.Normalize(candidate.Title),
                TmdbId = candidate.Id,
                IsMatched = true,
                IsOnDisk = false,
                Synopsis = candidate.Overview,
                PosterUrl = candidate.PosterUrl,
                Rating = candidate.VoteAverage > 0 ? (int)Math.Round(candidate.VoteAverage * 10) : null,
            };
            title.RefreshComputed();
            return LoadAsync(title);
        }

        public async Task LoadAsync(LibraryTitle title, bool force = false, double restoreOffset = 0)
        {
            _loadCts?.Cancel();
            _loadCts = new CancellationTokenSource();
            var ct = _loadCts.Token;

            // Release the previous title's decoded images so browsing many detail
            // pages doesn't retain a bitmap per title for the whole session.
            if (_title != null && !ReferenceEquals(_title, title))
            {
                _title.BackdropImage = null;
                _title.PosterImage = null;
                _title.PosterLoadedUrl = string.Empty;
            }

            Title = title;
            ScrollOffset = 0;
            PendingScrollOffset = restoreOffset;
            WhereToWatchText = string.Empty;
            WatchProvidersLink = string.Empty;

            try
            {
                IsInWatchLater = await _owner.Db.IsInWatchLaterAsync(WatchLaterItem.KeyForTitle(title));
            }
            catch { IsInWatchLater = false; }
            IsSeries = title.Type == "Series";
            ShowEpisodes = title.Type == "Series" && title.IsOnDisk;
            DiskPathText = title.IsOnDisk && !string.IsNullOrWhiteSpace(title.FolderPath)
                ? $"On disk: {title.FolderPath}"
                : string.Empty;
            IsMatched = title.IsMatched || title.TmdbId.HasValue;
            RefreshWatchedButtonText();
            PlayButtonText = title.Type == "Series" ? "▶ Play first episode" : "▶ Play";

            // Enrich on demand if this title has not been matched yet.
            if (!title.TmdbId.HasValue)
            {
                _ = _owner.EnrichTitleAsync(title, ct).ContinueWith(async _ =>
                {
                    await Application.Current.Dispatcher.InvokeAsync(() =>
                    {
                        IsMatched = title.IsMatched;
                        OnPropertyChanged(nameof(HasTrailer));
                        Title?.RefreshComputed();
                        RefreshCastItems();
                        _ = LoadExtrasAsync(title, ct);
                    });
                }, TaskScheduler.Default);
            }

            await LoadExtrasAsync(title, ct);

            // Poster/backdrop images.
            _ = _owner.LoadPosterAsync(title);
            _ = LoadBackdropAsync(title, ct);
        }

        private async Task LoadExtrasAsync(LibraryTitle title, CancellationToken ct)
        {
            // Episodes from disk.
            var episodes = await _owner.Scanner.EnumerateEpisodesAsync(title);
            foreach (var ep in episodes)
                ep.IsWatched = _owner.IsFileWatched(ep.FilePath);
            _allEpisodes = episodes;

            await Application.Current.Dispatcher.InvokeAsync(() =>
            {
                Seasons.Clear();
                foreach (int s in episodes.Where(e => e.Season.HasValue).Select(e => e.Season!.Value).Distinct().OrderBy(s => s))
                    Seasons.Add(s);
                SelectedSeason = Seasons.FirstOrDefault();
            });

            if (ct.IsCancellationRequested) return;
            await ApplySeasonAsync(SelectedSeason ?? 1);

            // Fresh detail (cast/trailer/recommendations) when matched.
            TmdbDetail? detail = null;
            if (title.TmdbId.HasValue)
            {
                detail = await _owner.Recommendations.GetDetailCachedOrFetchAsync(title.TmdbMediaType, title.TmdbId.Value, ct);
                if (detail != null)
                {
                    await Application.Current.Dispatcher.InvokeAsync(() =>
                    {
                        title.ApplyDetail(detail);
                        IsMatched = true;
                        OnPropertyChanged(nameof(HasTrailer));
                        RefreshCastItems();
                        _ = LoadCastImagesAsync(title, ct);
                        _ = _owner.LoadPosterAsync(title);
                        _ = LoadBackdropAsync(title, ct);
                    });
                }
            }

            // More like this — owned titles only (RecommendationService rule).
            if (detail != null)
            {
                var like = await _owner.Recommendations.GetMoreLikeThisAsync(title, detail, _owner.LibrarySnapshot(), ct);
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    MoreLikeThis.Clear();
                    foreach (var t in like) MoreLikeThis.Add(t);
                    OnPropertyChanged(nameof(HasMoreLikeThis));
                });
                _owner.RequestPosters(like);
            }
            else
            {
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    MoreLikeThis.Clear();
                    OnPropertyChanged(nameof(HasMoreLikeThis));
                });
            }

            // Where to watch in South Africa (TMDb /watch/providers, JustWatch data).
            if (title.TmdbId.HasValue)
            {
                WatchProviderInfo? info = null;
                try
                {
                    info = await _owner.Recommendations.GetWatchProvidersCachedOrFetchAsync(
                        title.TmdbMediaType, title.TmdbId.Value, RecommendationService.WatchRegion, ct);
                }
                catch (OperationCanceledException) { throw; }
                catch { info = null; }

                if (ct.IsCancellationRequested) return;
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    if (!ReferenceEquals(_title, title)) return;
                    if (info == null)
                    {
                        WhereToWatchText = string.Empty;
                        WatchProvidersLink = string.Empty;
                        return;
                    }
                    string summary = info.SummaryText;
                    WhereToWatchText = summary.Length > 0
                        ? summary
                        : "No streaming services listed for South Africa — check JustWatch for availability.";
                    WatchProvidersLink = info.Link ?? string.Empty;
                });
            }

            RefreshCastItems();
            _ = LoadCastImagesAsync(title, ct);
        }

        private async Task ApplySeasonAsync(int season)
        {
            if (_title == null) return;
            var title = _title;

            if (title.Type == "Series" && title.TmdbId.HasValue)
            {
                var titles = await _owner.Tmdb!.GetSeasonEpisodeTitlesAsync(title.TmdbId.Value, season);
                _episodeTitles = titles;
                foreach (var ep in _allEpisodes)
                {
                    if (ep.Season == season && ep.Episode.HasValue &&
                        titles.TryGetValue(ep.Episode.Value, out string? tmdbTitle) &&
                        !string.IsNullOrWhiteSpace(tmdbTitle))
                        ep.EpisodeTitle = tmdbTitle;
                }
            }

            var filtered = _allEpisodes
                .Where(e => e.Season == null || e.Season == season)
                .OrderBy(e => e.Episode ?? int.MaxValue)
                .ToList();

            await Application.Current.Dispatcher.InvokeAsync(() =>
            {
                if (!ReferenceEquals(_title, title)) return;
                Episodes.Clear();
                foreach (var ep in filtered) Episodes.Add(ep);
            });
        }

        private void RefreshCastItems()
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.CheckAccess())
            {
                dispatcher.InvokeAsync(RefreshCastItems);
                return;
            }

            CastItems.Clear();
            if (_title == null) return;
            foreach (var member in _title.Cast.Take(14))
                CastItems.Add(new CastItemViewModel(member));
            OnPropertyChanged(nameof(HasCast));
        }

        private async Task LoadCastImagesAsync(LibraryTitle title, CancellationToken ct)
        {
            foreach (var item in CastItems.ToList())
            {
                if (ct.IsCancellationRequested) return;
                var image = await _owner.Posters.GetProfileImageAsync(item.Member);
                if (image != null && !ct.IsCancellationRequested)
                    await Application.Current.Dispatcher.InvokeAsync(() => item.ProfileImage = image);
            }
        }

        private async Task LoadBackdropAsync(LibraryTitle title, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(title.BackdropUrl)) return;
            var image = await _owner.Posters.GetBackdropImageAsync(title, 1280);
            if (image != null && !ct.IsCancellationRequested)
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    if (ReferenceEquals(_title, title)) title.BackdropImage = image;
                });
        }
    }
}
