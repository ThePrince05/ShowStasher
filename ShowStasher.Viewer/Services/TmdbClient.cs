using Newtonsoft.Json.Linq;
using ShowStasher.Viewer.Helpers;
using ShowStasher.Viewer.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

namespace ShowStasher.Viewer.Services
{
    /// <summary>
    /// Refactored TMDb layer. Unlike the organiser's TMDbService it never prompts the
    /// user (that service blocks on a selection dialog per file); it auto-picks the best
    /// search hit by title/year/popularity score. The South-African age-rating conversion
    /// and the 0-100 rating scale are kept from the original for consistency.
    /// </summary>
    public class TmdbClient
    {
        private const string ApiBase = "https://api.themoviedb.org/3";
        private readonly string _apiKey;
        private readonly ApiHttpClient _api;
        private readonly Action<string, string> _log;

        public TmdbClient(string apiKey, ApiHttpClient api, Action<string, string> log)
        {
            _apiKey = apiKey ?? string.Empty;
            _api = api;
            _log = log;
        }

        public bool HasApiKey => !string.IsNullOrWhiteSpace(_apiKey);

        private string Url(string path) => $"{ApiBase}{path}{(path.Contains('?') ? '&' : '?')}api_key={_apiKey}";

        // ---------------- Search / auto-match ----------------
        public async Task<List<TmdbCandidate>> SearchAsync(string query, string mediaType, CancellationToken ct = default)
        {
            var results = new List<TmdbCandidate>();
            if (!HasApiKey || string.IsNullOrWhiteSpace(query)) return results;
            string type = mediaType == "tv" ? "tv" : "movie";
            try
            {
                var response = await _api.GetStringAsync(Url($"/search/{type}?query={Uri.EscapeDataString(query)}&include_adult=false"), ct);
                response.EnsureSuccess();
                var obj = JObject.Parse(response.Body);
                if (obj["results"] is JArray arr)
                    foreach (var r in arr)
                        results.Add(ParseCandidate(r, type));
            }
            catch (Exception ex) { _log($"TMDb search failed for '{query}': {ex.Message}", "WARN"); }
            return results;
        }

        /// <summary>
        /// Best automatic match: exact normalised title ≫ same year ≫ popularity.
        /// Returns null when nothing scores well enough (title stays unmatched rather
        /// than being matched to the wrong film — see SCHEMA §5).
        /// </summary>
        public async Task<TmdbCandidate?> SearchBestAsync(string title, int? year, string type, CancellationToken ct = default)
        {
            var candidates = await SearchAsync(title, type, ct);
            if (candidates.Count == 0) return null;

            string wanted = TitleNormalizer.Normalize(title);
            foreach (var c in candidates)
            {
                double score = 0;
                string key = TitleNormalizer.Normalize(c.Title);
                if (key == wanted) score += 100;
                else if (key.Length > 0 && (key.Contains(wanted) || wanted.Contains(key))) score += 40;

                if (year.HasValue && c.Year.HasValue)
                {
                    int diff = Math.Abs(c.Year.Value - year.Value);
                    score += diff == 0 ? 50 : diff == 1 ? 25 : diff == 2 ? 8 : -60;
                }
                score += Math.Min(10, c.Popularity / 500.0);
                c.MatchScore = score;
            }

            var best = candidates.OrderByDescending(c => c.MatchScore).First();
            if (best.MatchScore < 65)
            {
                _log($"No confident TMDb match for '{title}' (best '{best.Title}' {best.MatchScore:0}).", "WARN");
                return null;
            }
            return best;
        }

        // ---------------- Full detail ----------------
        public async Task<TmdbDetail?> GetDetailsAsync(string mediaType, int tmdbId, CancellationToken ct = default)
        {
            if (!HasApiKey || tmdbId <= 0) return null;
            string type = mediaType == "tv" ? "tv" : "movie";
            string append = type == "movie"
                ? "videos,credits,similar,recommendations,release_dates,keywords"
                : "videos,credits,similar,recommendations,content_ratings,keywords";

            try
            {
                var response = await _api.GetStringAsync(Url($"/{type}/{tmdbId}?append_to_response={append}"), ct);
                if (response.StatusCode == HttpStatusCode.NotFound) return null;
                response.EnsureSuccess();
                var obj = JObject.Parse(response.Body);

                var detail = new TmdbDetail
                {
                    TmdbId = tmdbId,
                    MediaType = type,
                    Title = obj["title"]?.ToString() ?? obj["name"]?.ToString() ?? string.Empty,
                    Overview = obj["overview"]?.ToString() ?? string.Empty,
                    PosterPath = obj["poster_path"]?.ToString(),
                    BackdropPath = obj["backdrop_path"]?.ToString(),
                    Year = ParseYear(obj["release_date"]?.ToString() ?? obj["first_air_date"]?.ToString()),
                    Rating = Percent(obj["vote_average"]),
                    Genres = (obj["genres"] as JArray)?
                        .Select(g => g["name"]?.ToString() ?? string.Empty).Where(s => !string.IsNullOrWhiteSpace(s)).ToList()
                        ?? new List<string>(),
                    TrailerYouTubeKey = PickTrailerKey(obj["videos"]?["results"] as JArray),
                    Cast = ParseCast(obj["credits"]?["cast"] as JArray),
                    Recommendations = MergeCandidates(
                        obj["similar"]?["results"] as JArray,
                        obj["recommendations"]?["results"] as JArray, type),
                    SchemaVersion = 2,
                    OriginalLanguage = obj["original_language"]?.ToString() ?? string.Empty,
                    OriginCountries = (obj["origin_country"] as JArray)?
                        .Select(c => c.ToString()).Where(s => !string.IsNullOrWhiteSpace(s)).ToList()
                        ?? new List<string>(),
                    Keywords = ParseKeywords(obj["keywords"] as JObject),
                    VoteCount = obj["vote_count"]?.ToObject<int?>(),
                    Popularity = obj["popularity"]?.ToObject<double?>(),
                };

                if (type == "movie")
                {
                    detail.RuntimeMinutes = obj["runtime"]?.ToObject<int?>();
                    detail.Pg = ConvertUsToSouthAfricaRating(UsMovieCertification(obj["release_dates"]?["results"] as JArray));
                }
                else
                {
                    var runtimes = obj["episode_run_time"] as JArray;
                    detail.RuntimeMinutes = runtimes?.FirstOrDefault()?.ToObject<int?>();
                    detail.NumberOfSeasons = obj["number_of_seasons"]?.ToObject<int?>();
                    detail.NumberOfEpisodes = obj["number_of_episodes"]?.ToObject<int?>();
                    detail.Pg = ConvertUsToSouthAfricaRating(UsTvRating(obj["content_ratings"]?["results"] as JArray));
                }
                return detail;
            }
            catch (Exception ex)
            {
                _log($"TMDb detail failed for {type}/{tmdbId}: {ex.Message}", "WARN");
                return null;
            }
        }

        // ---------------- Trending ----------------
        public async Task<List<TmdbCandidate>> GetTrendingAsync(string window = "week", int pages = 2, CancellationToken ct = default)
        {
            var results = new List<TmdbCandidate>();
            if (!HasApiKey) return results;
            for (int page = 1; page <= pages; page++)
            {
                try
                {
                    var response = await _api.GetStringAsync(Url($"/trending/all/{window}?page={page}"), ct);
                    response.EnsureSuccess();
                    var obj = JObject.Parse(response.Body);
                    if (obj["results"] is JArray arr)
                        foreach (var r in arr)
                        {
                            string mt = r["media_type"]?.ToString() ?? string.Empty;
                            if (mt != "movie" && mt != "tv") continue;
                            results.Add(ParseCandidate(r, mt));
                        }
                }
                catch (Exception ex) { _log($"TMDb trending failed: {ex.Message}", "WARN"); break; }
            }
            return results;
        }

        // ---------------- Season episode titles ----------------
        public async Task<Dictionary<int, string>> GetSeasonEpisodeTitlesAsync(int tvId, int season, CancellationToken ct = default)
        {
            var map = new Dictionary<int, string>();
            if (!HasApiKey || tvId <= 0) return map;
            try
            {
                var response = await _api.GetStringAsync(Url($"/tv/{tvId}/season/{season}"), ct);
                response.EnsureSuccess();
                var episodes = JObject.Parse(response.Body)["episodes"] as JArray;
                if (episodes == null) return map;
                foreach (var ep in episodes)
                {
                    int num = ep["episode_number"]?.ToObject<int>() ?? -1;
                    string name = ep["name"]?.ToString()?.Trim() ?? string.Empty;
                    string air = ep["air_date"]?.ToString() ?? string.Empty;
                    if (num < 0 || string.IsNullOrWhiteSpace(name)) continue;
                    if (!string.IsNullOrWhiteSpace(air) && DateTime.TryParse(air, out var dt) && dt > DateTime.Today) continue;
                    map[num] = name;
                }
            }
            catch (Exception ex) { _log($"TMDb season {season} failed for tv/{tvId}: {ex.Message}", "WARN"); }
            return map;
        }

        // ---------------- Parsing helpers ----------------
        private static TmdbCandidate ParseCandidate(JToken r, string mediaType)
        {
            bool isTv = mediaType == "tv";
            return new TmdbCandidate
            {
                Id = r["id"]?.ToObject<int>() ?? 0,
                MediaType = mediaType,
                Title = (isTv ? r["name"]?.ToString() : r["title"]?.ToString()) ?? string.Empty,
                Year = ParseYear(isTv ? r["first_air_date"]?.ToString() : r["release_date"]?.ToString()),
                PosterPath = r["poster_path"]?.ToString(),
                Overview = r["overview"]?.ToString() ?? string.Empty,
                VoteAverage = r["vote_average"]?.ToObject<double>() ?? 0,
                Popularity = r["popularity"]?.ToObject<double>() ?? 0,
            };
        }

        private static List<TmdbCandidate> MergeCandidates(JArray? first, JArray? second, string mediaType)
        {
            var seen = new HashSet<int>();
            var list = new List<TmdbCandidate>();
            foreach (var arr in new[] { first, second })
            {
                if (arr == null) continue;
                foreach (var r in arr)
                {
                    var c = ParseCandidate(r, mediaType);
                    if (c.Id > 0 && seen.Add(c.Id)) list.Add(c);
                }
            }
            return list;
        }

        private static string PickTrailerKey(JArray? videos)
        {
            if (videos == null || videos.Count == 0) return string.Empty;
            var youTube = videos.Where(v => string.Equals(v["site"]?.ToString(), "YouTube", StringComparison.OrdinalIgnoreCase)).ToList();
            if (youTube.Count == 0) return string.Empty;
            var pick =
                youTube.FirstOrDefault(v => IsVideoType(v, "Trailer") && v["official"]?.ToObject<bool>() == true) ??
                youTube.FirstOrDefault(v => IsVideoType(v, "Trailer")) ??
                youTube.FirstOrDefault(v => IsVideoType(v, "Teaser")) ??
                youTube.First();
            return pick["key"]?.ToString() ?? string.Empty;
        }

        private static bool IsVideoType(JToken v, string type) =>
            string.Equals(v["type"]?.ToString(), type, StringComparison.OrdinalIgnoreCase);

        private static List<string> ParseKeywords(JObject? keywordsObj)
        {
            // Movies return {"keywords": [...]}, TV returns {"results": [...]}.
            var arr = keywordsObj?["results"] as JArray ?? keywordsObj?["keywords"] as JArray;
            if (arr == null) return new List<string>();
            return arr.Take(15)
                .Select(k => k["name"]?.ToString() ?? string.Empty)
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .ToList();
        }

        private static List<CastMember> ParseCast(JArray? cast)
        {
            if (cast == null) return new List<CastMember>();
            return cast.Take(14)
                .Select(c => new CastMember
                {
                    TmdbPersonId = c["id"]?.ToObject<int>() ?? 0,
                    Name = c["name"]?.ToString() ?? string.Empty,
                    Character = c["character"]?.ToString() ?? string.Empty,
                    ProfilePath = c["profile_path"]?.ToString(),
                })
                .Where(c => !string.IsNullOrWhiteSpace(c.Name))
                .ToList();
        }

        private static string UsMovieCertification(JArray? releaseDates)
        {
            var us = releaseDates?.FirstOrDefault(x => x["iso_3166_1"]?.ToString() == "US");
            return us?["release_dates"]?[0]?["certification"]?.ToString() ?? string.Empty;
        }

        private static string UsTvRating(JArray? contentRatings)
        {
            var us = contentRatings?.FirstOrDefault(x => x["iso_3166_1"]?.ToString() == "US");
            return us?["rating"]?.ToString() ?? string.Empty;
        }

        public static int? ParseYear(string? date) =>
            DateTime.TryParse(date, out var dt) ? dt.Year : null;

        private static int? Percent(JToken? voteAverage)
        {
            if (voteAverage == null || voteAverage.Type == JTokenType.Null) return null;
            double v = voteAverage.ToObject<double>();
            return v > 0 ? (int)Math.Round(v * 10) : null;
        }

        /// <summary>Kept verbatim from the organiser's TMDbService (US -> South Africa).</summary>
        public static string ConvertUsToSouthAfricaRating(string usRating)
        {
            if (string.IsNullOrWhiteSpace(usRating)) return "PG";
            return usRating.ToUpperInvariant() switch
            {
                "G" => "A",
                "PG" => "PG",
                "PG-13" => "13",
                "R" => "16",
                "NC-17" => "18",
                "X" => "X18",
                "XX" => "XX",
                "MATURE" => "16",
                "TV-Y" => "A",
                "TV-Y7" => "7",
                "TV-G" => "PG",
                "TV-PG" => "13",
                "TV-14" => "16",
                "TV-MA" => "18",
                _ => "PG",
            };
        }
    }
}
