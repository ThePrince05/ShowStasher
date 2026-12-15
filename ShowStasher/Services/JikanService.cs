using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ShowStasher.Helpers;
using ShowStasher.MVVM.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Windows.Media.Protection.PlayReady;
using static ShowStasher.MVVM.ViewModels.MainViewModel;

namespace ShowStasher.Services
{
    public class JikanService
    {
        private readonly ApiHttpClient _api;
        private readonly Action<string, AppLogLevel> _log;
        private readonly SqliteDbService _dbService;

        public JikanService(SqliteDbService cache, Action<string, AppLogLevel> log, ApiHttpClient? apiClient = null)
        {
            _dbService = cache;
            _log = log;

            // Jikan's published limits: at most 3 requests per second and 60 per minute.
            _api = apiClient ?? new ApiHttpClient(
                log,
                new ApiThrottle(3, TimeSpan.FromSeconds(1)),
                new ApiThrottle(55, TimeSpan.FromMinutes(1)));
        }

        public async Task<MediaMetadata?> GetAnimeMetadataAsync(string title, int? season, int? episode)
        {
            var cached = await _dbService.GetCachedMetadataAsync(title, "Series", season, episode).ConfigureAwait(false);
            if (cached != null)
            {
                return cached;
            }

            var anime = await SearchAnimeByTitleAsync(title).ConfigureAwait(false);
            if (anime == null)
            {
                _log($"No Jikan match for '{title}'", AppLogLevel.Warning);
                return null;
            }

            // Prefer English title, then TitleEnglish, then Title
            string displayTitle = anime.Titles?.FirstOrDefault(t => t.Type == "English")?.Title
                ?? anime.TitleEnglish
                ?? anime.Title
                ?? title;
            string normalizedTitle = NormalizeTitleKey(displayTitle);
            string synopsis = anime.Synopsis ?? "No synopsis available.";
            string posterUrl = anime.Images?.Jpg?.ImageUrl ?? "";
            string pgRating = anime.Rating ?? "N/A";
            int animeId = anime.MalId;

            int fetchMalId = animeId;
            if (season.HasValue && season.Value > 1)
            {
                fetchMalId = await GetSeasonMalIdAsync(animeId, season.Value).ConfigureAwait(false);
            }


            var episodes = await FetchAllEpisodesAsync(fetchMalId, 50).ConfigureAwait(false); // Limit to 50 episodes
            MediaMetadata? requestedEpisodeMetadata = null;

            foreach (var ep in episodes)
            {
                if (string.IsNullOrWhiteSpace(ep.Title) || ep.EpisodeId == 0)
                    continue;

                var metadata = new MediaMetadata
                {
                    LookupKey = NormalizeTitleKey(title),
                    Title = displayTitle, // Always use best display title
                    Type = "Series",
                    Synopsis = synopsis,
                    PosterUrl = posterUrl,
                    PG = pgRating,
                    Rating = null,
                    Season = season ?? 1,
                    Episode = ep.EpisodeId,
                    EpisodeTitle = ep.Title
                };

                string normalizedKey = NormalizeTitleKey(title);
                await _dbService.SaveMetadataAsync(normalizedKey, metadata).ConfigureAwait(false);


                if (episode.HasValue && ep.EpisodeId == episode.Value)
                    requestedEpisodeMetadata = metadata;
            }

            if (requestedEpisodeMetadata != null)
            {
                return requestedEpisodeMetadata;
            }


            var genericMetadata = new MediaMetadata
            {
                LookupKey = normalizedTitle,
                Title = displayTitle,
                Type = "Series",
                Synopsis = synopsis,
                PosterUrl = posterUrl,
                PG = pgRating,
                Rating = null,
                Season = null,
                Episode = null
            };

            await _dbService.SaveMetadataAsync(normalizedTitle, genericMetadata).ConfigureAwait(false);
            return genericMetadata;
        }


        private string NormalizeTitleKey(string title)
        {
            return Regex.Replace(title.ToLowerInvariant(), @"[^\w\s]", "") // remove punctuation
                        .Trim(); // remove surrounding whitespace
        }
        private async Task<JikanAnimeData?> SearchAnimeByTitleAsync(string title)
        {
            try
            {
                string query = Uri.EscapeDataString(title);
                var response = await _api.GetFromJsonAsync<JikanAnimeSearchResponse>(
                    $"https://api.jikan.moe/v4/anime?q={query}&limit=5");

                var animeList = response?.Data;

                if (animeList == null || animeList.Count == 0)
                {
                    return null;
                }

                var bestMatch = animeList
                    .FirstOrDefault(a =>
                        string.Equals(a.Title, title, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(a.TitleEnglish, title, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(a.TitleJapanese, title, StringComparison.OrdinalIgnoreCase)) ?? animeList.First();

                return bestMatch;
            }
            catch (Exception ex)
            {
                _log($"Jikan search failed for '{title}': {ex.Message}", AppLogLevel.Warning);
                return null;
            }
        }

        public async Task<string> GetDisplayTitleAsync(string title, int? year = null, int? season = null, int? episode = null)
        {
            if (string.IsNullOrWhiteSpace(title))
                return string.Empty;

            try
            {
                // First, check cache (season/episode-aware)
                var cached = await _dbService.GetCachedMetadataAsync(title, "Series", season, episode).ConfigureAwait(false);
                if (cached != null)
                    return cached.Title ?? title;

                // Search via Jikan
                var anime = await SearchAnimeByTitleAsync(title).ConfigureAwait(false);
                if (anime != null)
                {
                    // Pick best display title: English > TitleEnglish > original filename
                    string displayTitle = anime.Titles?.FirstOrDefault(t => t.Type == "English")?.Title
                                          ?? anime.TitleEnglish
                                          ?? anime.Title
                                          ?? title;

                    return displayTitle;
                }
            }
            catch (Exception ex)
            {
                _log?.Invoke($"Could not resolve display title for '{title}': {ex.Message}", AppLogLevel.Warning);
            }

            // Fallback to input title if nothing else
            return title;
        }



        private async Task<List<JikanEpisode>> FetchAllEpisodesAsync(int malId, int maxEpisodes = 50)
        {
            var allEpisodes = new List<JikanEpisode>();
            int currentPage = 1;
            bool hasNextPage;

            do
            {
                try
                {
                    string url = $"https://api.jikan.moe/v4/anime/{malId}/episodes?page={currentPage}";
                    var response = await _api.GetFromJsonAsync<JikanEpisodeListResponse>(url).ConfigureAwait(false);

                    if (response?.Data != null)
                    {
                        allEpisodes.AddRange(response.Data);
                    }

                    hasNextPage = response?.Pagination?.HasNextPage ?? false;
                    currentPage++;
                }
                catch (Exception ex)
                {
                    _log($"Episode list fetch failed (page {currentPage}): {ex.Message}", AppLogLevel.Error);
                    break;
                }

                // Pacing is handled by the API gates, not a fixed delay.

                // Stop if we've reached the max episode limit
                if (allEpisodes.Count >= maxEpisodes)
                {
                    hasNextPage = false;
                }
            }
            while (hasNextPage);

            return allEpisodes.Take(maxEpisodes).ToList();
        }

        private async Task<int> GetSeasonMalIdAsync(int baseMalId, int season)
        {
            var relResponse = await _api.GetFromJsonAsync<JikanRelationResponse>(
                $"https://api.jikan.moe/v4/anime/{baseMalId}/relations");
            if (relResponse?.Data == null)
                throw new Exception($"No relations for anime ID {baseMalId}");

            var seRel = relResponse.Data
                .FirstOrDefault(r => r.RelationType.Equals("Sequel", StringComparison.OrdinalIgnoreCase)
                                     && r.Entry.Any(e => e.Name.Contains($"Season {season}")));
            if (seRel != null)
                return seRel.Entry.First().MalId;

            throw new Exception($"Season {season} not found in relations of anime {baseMalId}");
        }




    }
}
