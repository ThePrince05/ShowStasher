using ShowStasher.Viewer.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ShowStasher.Viewer.Services
{
    /// <summary>
    /// Builds the online What's Hot snapshot from TMDb: this week's trending
    /// titles, popular movies/TV and several anime discovery rails (hot anime,
    /// airing now, top rated). Unlike the owned-only recommendation rails this
    /// is deliberately online discovery (like Home's "Trending - not in your
    /// library"); the What's Hot view resolves each candidate against the
    /// library and badges whether it is owned or not on disk.
    /// </summary>
    public class HotFeedService
    {
        private readonly TmdbClient _tmdb;

        public HotFeedService(TmdbClient tmdb) => _tmdb = tmdb;

        public async Task<HotFeedSnapshot?> FetchAsync(CancellationToken ct = default)
        {
            if (_tmdb == null || _tmdb.IsOffline || !_tmdb.HasApiKey) return null;

            var trendingTask = _tmdb.GetTrendingAsync("week", pages: 2, ct);
            var popularMoviesTask = _tmdb.DiscoverAsync("movie", new Dictionary<string, string>
            {
                ["sort_by"] = "popularity.desc",
                ["vote_count.gte"] = "100",
            }, 1, ct);
            var popularTvTask = _tmdb.DiscoverAsync("tv", new Dictionary<string, string>
            {
                ["sort_by"] = "popularity.desc",
                ["vote_count.gte"] = "100",
            }, 1, ct);
            var animeTvTask = _tmdb.DiscoverAsync("tv", new Dictionary<string, string>
            {
                ["sort_by"] = "popularity.desc",
                ["vote_count.gte"] = "30",
                ["with_genres"] = "16",
                ["with_original_language"] = "ja",
            }, 1, ct);
            var animeMovieTask = _tmdb.DiscoverAsync("movie", new Dictionary<string, string>
            {
                ["sort_by"] = "popularity.desc",
                ["vote_count.gte"] = "30",
                ["with_genres"] = "16",
                ["with_original_language"] = "ja",
            }, 1, ct);
            var airingAnimeTask = _tmdb.DiscoverAsync("tv", new Dictionary<string, string>
            {
                ["sort_by"] = "popularity.desc",
                ["vote_count.gte"] = "10",
                ["with_genres"] = "16",
                ["with_original_language"] = "ja",
                ["with_status"] = "0",
            }, 1, ct);
            var topAnimeTask = _tmdb.DiscoverAsync("tv", new Dictionary<string, string>
            {
                ["sort_by"] = "vote_average.desc",
                ["vote_count.gte"] = "200",
                ["with_genres"] = "16",
                ["with_original_language"] = "ja",
            }, 1, ct);

            await Task.WhenAll(trendingTask, popularMoviesTask, popularTvTask,
                animeTvTask, animeMovieTask, airingAnimeTask, topAnimeTask);

            var trending = await trendingTask;
            var popularMovies = await popularMoviesTask;
            var popularTv = await popularTvTask;
            var animeTv = await animeTvTask;
            var animeMovies = await animeMovieTask;
            var airingAnime = await airingAnimeTask;
            var topAnime = await topAnimeTask;

            var snapshot = new HotFeedSnapshot { FetchedAt = DateTime.UtcNow };
            AddSection(snapshot, "trending", "Trending this week",
                "What everyone is watching online right now — movies, TV and anime.", trending, 24);
            AddSection(snapshot, "hot-anime", "Hot anime",
                "Japanese animation everyone is talking about — hit series and films.",
                MergeByPopularity(animeTv, animeMovies), 24);
            AddSection(snapshot, "airing-anime", "Airing anime now",
                "Currently airing anime series, ranked by popularity.", airingAnime, 24);
            AddSection(snapshot, "top-anime", "Top rated anime",
                "The highest-rated anime series on TMDb.", topAnime, 24);
            AddSection(snapshot, "popular-movies", "Popular movies right now",
                "The films making the most noise online this week.", popularMovies, 24);
            AddSection(snapshot, "popular-tv", "Popular TV right now",
                "The series everyone is bingeing online.", popularTv, 24);

            return snapshot.Sections.Count > 0 ? snapshot : null;
        }

        /// <summary>Anime = Animation genre id 16 + original language Japanese.</summary>
        public static bool IsAnime(TmdbCandidate? candidate)
        {
            if (candidate == null) return false;
            return candidate.GenreIds != null
                && candidate.GenreIds.Contains(TmdbCandidate.AnimationGenreId)
                && string.Equals(candidate.OriginalLanguage, "ja", StringComparison.OrdinalIgnoreCase);
        }

        public static List<TmdbCandidate> MergeByPopularity(IEnumerable<TmdbCandidate> first, IEnumerable<TmdbCandidate> second, int take = 24)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var merged = new List<TmdbCandidate>();
            foreach (var candidate in first.Concat(second))
            {
                if (candidate == null || candidate.Id <= 0) continue;
                if (!seen.Add($"{candidate.MediaType}:{candidate.Id}")) continue;
                merged.Add(candidate);
            }
            return merged
                .OrderByDescending(c => c.Popularity)
                .ThenByDescending(c => c.VoteAverage)
                .Take(take)
                .ToList();
        }

        private static void AddSection(HotFeedSnapshot snapshot, string key, string title, string subtitle,
            IEnumerable<TmdbCandidate> items, int take)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var list = new List<TmdbCandidate>();
            foreach (var candidate in items ?? Enumerable.Empty<TmdbCandidate>())
            {
                if (candidate == null || candidate.Id <= 0 || string.IsNullOrWhiteSpace(candidate.Title)) continue;
                if (!seen.Add($"{candidate.MediaType}:{candidate.Id}")) continue;
                list.Add(candidate);
                if (list.Count >= take) break;
            }
            if (list.Count == 0) return;
            snapshot.Sections.Add(new HotFeedSection
            {
                Key = key,
                Title = title,
                Subtitle = subtitle,
                Items = list,
            });
        }
    }
}
