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
        private readonly Func<bool> _isOnline;

        public TmdbClient(string apiKey, ApiHttpClient api, Action<string, string> log, Func<bool>? isOnline = null)
        {
            _apiKey = apiKey ?? string.Empty;
            _api = api;
            _log = log;
            _isOnline = isOnline ?? (() => NetworkState.IsOnline);
        }

        public bool HasApiKey => !string.IsNullOrWhiteSpace(_apiKey);

        // Request health counters (thread-safe): enrichment and background
        // refreshes use them as a circuit breaker so a dead network aborts the
        // pass quickly instead of queueing a doomed request per title.
        private const int CircuitFailureThreshold = 5;
        private static readonly TimeSpan CircuitCooldown = TimeSpan.FromSeconds(20);

        private int _consecutiveFailures;
        private int _successfulRequests;
        private long _circuitOpenedTicks;
        public int ConsecutiveFailures => Volatile.Read(ref _consecutiveFailures);
        public int SuccessfulRequests => Volatile.Read(ref _successfulRequests);

        /// <summary>
        /// True after several consecutive request failures. Stays open for a
        /// short cooldown (so a background loop cannot hammer a dead network)
        /// and then resets to allow one probe request through.
        /// </summary>
        public bool IsCircuitOpen
        {
            get
            {
                if (Volatile.Read(ref _consecutiveFailures) < CircuitFailureThreshold) return false;
                long opened = Interlocked.Read(ref _circuitOpenedTicks);
                if (opened != 0 && DateTime.UtcNow.Ticks - opened > CircuitCooldown.Ticks)
                {
                    Interlocked.Exchange(ref _consecutiveFailures, 0);
                    Interlocked.Exchange(ref _circuitOpenedTicks, 0);
                    return false;
                }
                return true;
            }
        }

        /// <summary>No network interface, no route to the internet, or the request circuit is currently open.</summary>
        public bool IsOffline => !_isOnline() || IsCircuitOpen;

        private void NoteSuccess()
        {
            Interlocked.Increment(ref _successfulRequests);
            Volatile.Write(ref _consecutiveFailures, 0);
            Interlocked.Exchange(ref _circuitOpenedTicks, 0);
        }

        private void NoteFailure()
        {
            int failures = Interlocked.Increment(ref _consecutiveFailures);
            if (failures >= CircuitFailureThreshold)
                Interlocked.Exchange(ref _circuitOpenedTicks, DateTime.UtcNow.Ticks);
        }

        private string Url(string path) => $"{ApiBase}{path}{(path.Contains('?') ? '&' : '?')}api_key={_apiKey}";

        // ---------------- Search / auto-match ----------------
        public async Task<List<TmdbCandidate>> SearchAsync(string query, string mediaType, CancellationToken ct = default)
        {
            var results = new List<TmdbCandidate>();
            if (!HasApiKey || string.IsNullOrWhiteSpace(query) || IsCircuitOpen || !_isOnline()) return results;
            string type = mediaType == "tv" ? "tv" : "movie";
            try
            {
                var response = await _api.GetStringAsync(Url($"/search/{type}?query={Uri.EscapeDataString(query)}&include_adult=false"), ct);
                response.EnsureSuccess();
                NoteSuccess();
                var obj = JObject.Parse(response.Body);
                if (obj["results"] is JArray arr)
                    foreach (var r in arr)
                        results.Add(ParseCandidate(r, type));
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                NoteFailure();
                _log($"TMDb search failed for '{query}': {ex.Message}", "WARN");
            }
            return results;
        }

        /// <summary>
        /// Scores one candidate against what is known about the folder on disk.
        /// Exact normalised title ≫ year ≫ format hint ≫ popularity. The format
        /// hint separates same-name animated vs live-action titles (TMDb search
        /// results carry genre_ids; 16 = Animation) when the folder name says so.
        /// Extracted as a pure function so the disambiguation rules are testable
        /// without network access.
        /// </summary>
        public static double ScoreCandidate(TmdbCandidate candidate, string wantedKey, int? year, string? formatHint)
        {
            double score = 0;
            string key = TitleNormalizer.Normalize(candidate.Title);
            if (key == wantedKey && wantedKey.Length > 0) score += 100;
            else if (key.Length > 0 && wantedKey.Length > 0 && (key.Contains(wantedKey) || wantedKey.Contains(key))) score += 40;

            if (year.HasValue && candidate.Year.HasValue)
            {
                int diff = Math.Abs(candidate.Year.Value - year.Value);
                score += diff == 0 ? 50 : diff == 1 ? 25 : diff == 2 ? 8 : -60;
            }

            if (!string.IsNullOrWhiteSpace(formatHint) && candidate.HasGenreInfo)
            {
                bool hintAnimated = string.Equals(formatHint, "animated", StringComparison.OrdinalIgnoreCase);
                bool hintLiveAction = string.Equals(formatHint, "live-action", StringComparison.OrdinalIgnoreCase);
                if (hintAnimated) score += candidate.IsAnimation ? 45 : -45;
                else if (hintLiveAction) score += candidate.IsAnimation ? -45 : 45;
            }

            score += Math.Min(10, Math.Max(0, candidate.Popularity) / 500.0);
            return score;
        }

        /// <summary>
        /// Best automatic match for a folder that may share its name with other
        /// titles (remakes, an animated series vs a live-action one): exact
        /// normalised title ≫ same year ≫ format hint ≫ popularity, and returns
        /// null when nothing scores well enough (title stays unmatched rather
        /// than being matched to the wrong film — see SCHEMA §5).
        /// Beyond title/year/format scoring, when several near-tied candidates
        /// remain for a series and the on-disk season/episode footprint is known,
        /// the top candidates' details are fetched and scored by season count
        /// (exact match is a strong signal; a mismatch is only a modest penalty
        /// because a library folder can legitimately hold a partial series).
        /// </summary>
        public async Task<TmdbCandidate?> SearchBestAsync(
            string title, int? year, string type, CancellationToken ct = default,
            int? seasonsOnDisk = null, int? episodeCountOnDisk = null, string? formatHint = null,
            Func<string, int, CancellationToken, Task<TmdbDetail?>>? detailFetcher = null,
            IReadOnlyCollection<int>? excludeTmdbIds = null)
        {
            var candidates = await SearchAsync(title, type, ct);
            if (candidates.Count == 0) return null;

            // A folder twin that shares title+type may already own a TMDb id
            // (e.g. the animated vs live-action series, or two folders that
            // only differ by on-disk seasons). Never assign the same id to
            // both: match against the remaining candidates, and leave this
            // folder unmatched when nothing distinct is left (manual pick).
            var pool = candidates;
            if (excludeTmdbIds != null && excludeTmdbIds.Count > 0)
            {
                var excluded = excludeTmdbIds as HashSet<int> ?? new HashSet<int>(excludeTmdbIds);
                pool = candidates.Where(c => !excluded.Contains(c.Id)).ToList();
                if (pool.Count == 0)
                {
                    _log($"No distinct TMDb match left for '{title}' (another same-name folder already owns every result).", "WARN");
                    return null;
                }
            }

            string wanted = TitleNormalizer.Normalize(title);
            foreach (var c in pool)
                c.MatchScore = ScoreCandidate(c, wanted, year, formatHint);

            bool isTv = string.Equals(type, "tv", StringComparison.OrdinalIgnoreCase);
            var ranked = pool.OrderByDescending(c => c.MatchScore).ToList();

            // Season/episode disambiguation: only worth detail fetches when the
            // result is genuinely ambiguous (near-tied top candidates) and we
            // actually know something about the folder's season footprint.
            if (isTv && detailFetcher != null && (seasonsOnDisk.HasValue || episodeCountOnDisk.HasValue) && ranked.Count > 1)
            {
                double top = ranked[0].MatchScore;
                var contenders = ranked.Where(c => c.MatchScore >= top - 40).Take(5).ToList();
                if (contenders.Count > 1)
                {
                    foreach (var contender in contenders)
                    {
                        ct.ThrowIfCancellationRequested();
                        TmdbDetail? detail = null;
                        try { detail = await detailFetcher(contender.MediaType, contender.Id, ct); }
                        catch (OperationCanceledException) { throw; }
                        catch { /* detail fetch is best-effort disambiguation only */ }
                        if (detail == null) continue;

                        if (seasonsOnDisk.HasValue && detail.NumberOfSeasons.HasValue)
                        {
                            int diff = Math.Abs(detail.NumberOfSeasons.Value - seasonsOnDisk.Value);
                            contender.MatchScore += diff == 0 ? 60 : diff == 1 ? 20 : diff == 2 ? 0 : -15;
                        }
                        if (episodeCountOnDisk.HasValue && detail.NumberOfEpisodes.HasValue && episodeCountOnDisk.Value > 0)
                        {
                            // On-disk episodes can be a subset of the full series,
                            // so only reward closeness, never heavily penalise.
                            double ratio = (double)episodeCountOnDisk.Value / Math.Max(1, detail.NumberOfEpisodes.Value);
                            if (ratio is >= 0.8 and <= 1.05) contender.MatchScore += 15;
                        }
                        // Detail genres are authoritative when search genre_ids
                        // were missing: apply the format hint against them.
                        if (!string.IsNullOrWhiteSpace(formatHint) && !contender.HasGenreInfo && detail.Genres != null)
                        {
                            bool isAnimation = detail.Genres.Any(g => string.Equals(g, "Animation", StringComparison.OrdinalIgnoreCase));
                            bool hintAnimated = string.Equals(formatHint, "animated", StringComparison.OrdinalIgnoreCase);
                            if (hintAnimated) contender.MatchScore += isAnimation ? 45 : -45;
                            else if (string.Equals(formatHint, "live-action", StringComparison.OrdinalIgnoreCase))
                                contender.MatchScore += isAnimation ? -45 : 45;
                        }
                        ranked = pool.OrderByDescending(c => c.MatchScore).ToList();
                    }
                }
            }

            var best = ranked[0];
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
            if (!HasApiKey || tmdbId <= 0 || IsCircuitOpen || !_isOnline()) return null;
            string type = mediaType == "tv" ? "tv" : "movie";
            string append = type == "movie"
                ? "videos,credits,similar,recommendations,release_dates,keywords"
                : "videos,credits,similar,recommendations,content_ratings,keywords";

            try
            {
                var response = await _api.GetStringAsync(Url($"/{type}/{tmdbId}?append_to_response={append}"), ct);
                if (response.StatusCode == HttpStatusCode.NotFound) return null;
                response.EnsureSuccess();
                NoteSuccess();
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
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                NoteFailure();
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
                if (IsCircuitOpen || !_isOnline()) break;
                try
                {
                    var response = await _api.GetStringAsync(Url($"/trending/all/{window}?page={page}"), ct);
                    response.EnsureSuccess();
                    NoteSuccess();
                    var obj = JObject.Parse(response.Body);
                    if (obj["results"] is JArray arr)
                        foreach (var r in arr)
                        {
                            string mt = r["media_type"]?.ToString() ?? string.Empty;
                            if (mt != "movie" && mt != "tv") continue;
                            results.Add(ParseCandidate(r, mt));
                        }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    NoteFailure();
                    _log($"TMDb trending failed: {ex.Message}", "WARN");
                    break;
                }
            }
            return results;
        }

        // ---------------- Discover / person credits / watch providers ----------------
        /// <summary>
        /// TMDb /discover/{movie|tv} with arbitrary filters (sort_by,
        /// with_genres, with_original_language, vote_count.gte, ...). Used by
        /// What's Hot for popular and anime rails.
        /// </summary>
        public async Task<List<TmdbCandidate>> DiscoverAsync(
            string mediaType, IReadOnlyDictionary<string, string>? filters = null, int pages = 1, CancellationToken ct = default)
        {
            var results = new List<TmdbCandidate>();
            if (!HasApiKey || pages <= 0) return results;
            string type = mediaType == "tv" ? "tv" : "movie";
            for (int page = 1; page <= pages; page++)
            {
                if (IsCircuitOpen || !_isOnline()) break;
                var query = new List<string>();
                if (filters != null)
                {
                    foreach (var pair in filters)
                    {
                        if (string.IsNullOrWhiteSpace(pair.Key) || string.IsNullOrWhiteSpace(pair.Value)) continue;
                        query.Add($"{Uri.EscapeDataString(pair.Key)}={Uri.EscapeDataString(pair.Value)}");
                    }
                }
                query.Add($"page={page}");
                try
                {
                    var response = await _api.GetStringAsync(
                        Url($"/discover/{type}?{string.Join("&", query)}"), ct);
                    response.EnsureSuccess();
                    NoteSuccess();
                    var obj = JObject.Parse(response.Body);
                    if (obj["results"] is JArray arr)
                        foreach (var r in arr)
                            results.Add(ParseCandidate(r, type));
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    NoteFailure();
                    _log($"TMDb discover failed ({type}): {ex.Message}", "WARN");
                    break;
                }
            }
            return results;
        }

        /// <summary>
        /// Full cast filmography for a person: /person/{id}/combined_credits
        /// (cast only, movie+tv combined). The Person page intersects this with
        /// the on-disk library so owned titles where the person was below the
        /// top-billed cast in cached metadata are still found.
        /// </summary>
        public async Task<List<TmdbCandidate>> GetPersonCombinedCreditsAsync(int personId, CancellationToken ct = default)
        {
            var results = new List<TmdbCandidate>();
            if (!HasApiKey || personId <= 0 || IsCircuitOpen || !_isOnline()) return results;
            try
            {
                var response = await _api.GetStringAsync(Url($"/person/{personId}/combined_credits"), ct);
                response.EnsureSuccess();
                NoteSuccess();
                var obj = JObject.Parse(response.Body);
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (obj["cast"] is JArray cast)
                {
                    foreach (var r in cast)
                    {
                        string mt = r["media_type"]?.ToString() ?? string.Empty;
                        if (mt != "movie" && mt != "tv") continue;
                        var candidate = ParseCandidate(r, mt);
                        if (candidate.Id <= 0 || string.IsNullOrWhiteSpace(candidate.Title)) continue;
                        if (seen.Add($"{mt}:{candidate.Id}")) results.Add(candidate);
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                NoteFailure();
                _log($"TMDb person credits failed for person/{personId}: {ex.Message}", "WARN");
            }
            return results;
        }

        /// <summary>
        /// Where to watch a title in one region (TMDb /watch/providers,
        /// region "ZA" = South Africa by default). Returns null when TMDb has
        /// no region entry; the link/provider lists are populated otherwise.
        /// </summary>
        public async Task<WatchProviderInfo?> GetWatchProvidersAsync(
            string mediaType, int tmdbId, string region = "ZA", CancellationToken ct = default)
        {
            if (!HasApiKey || tmdbId <= 0 || IsCircuitOpen || !_isOnline()) return null;
            string type = mediaType == "tv" ? "tv" : "movie";
            string regionKey = string.IsNullOrWhiteSpace(region) ? "ZA" : region.Trim().ToUpperInvariant();
            try
            {
                var response = await _api.GetStringAsync(Url($"/{type}/{tmdbId}/watch/providers"), ct);
                if (response.StatusCode == HttpStatusCode.NotFound) return null;
                response.EnsureSuccess();
                NoteSuccess();
                var obj = JObject.Parse(response.Body);
                var regionObj = obj["results"]?[regionKey] as JObject;
                if (regionObj == null) return null;
                var info = new WatchProviderInfo
                {
                    Link = regionObj["link"]?.ToString() ?? string.Empty,
                    Flatrate = ParseProviders(regionObj["flatrate"] as JArray),
                    Free = ParseProviders(regionObj["free"] as JArray),
                    Ads = ParseProviders(regionObj["ads"] as JArray),
                    Rent = ParseProviders(regionObj["rent"] as JArray),
                    Buy = ParseProviders(regionObj["buy"] as JArray),
                };
                return info.HasAny || !string.IsNullOrWhiteSpace(info.Link) ? info : null;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                NoteFailure();
                _log($"TMDb watch providers failed for {type}/{tmdbId}: {ex.Message}", "WARN");
                return null;
            }
        }

        private static List<WatchProvider> ParseProviders(JArray? providers)
        {
            if (providers == null) return new List<WatchProvider>();
            return providers
                .Select(p => new WatchProvider
                {
                    ProviderId = p["provider_id"]?.ToObject<int>() ?? 0,
                    Name = p["provider_name"]?.ToString() ?? string.Empty,
                    LogoPath = p["logo_path"]?.ToString(),
                })
                .Where(p => !string.IsNullOrWhiteSpace(p.Name))
                .ToList();
        }

        // ---------------- Season episode titles ----------------
        public async Task<Dictionary<int, string>> GetSeasonEpisodeTitlesAsync(int tvId, int season, CancellationToken ct = default)
        {
            var map = new Dictionary<int, string>();
            if (!HasApiKey || tvId <= 0 || IsCircuitOpen || !_isOnline()) return map;
            try
            {
                var response = await _api.GetStringAsync(Url($"/tv/{tvId}/season/{season}"), ct);
                response.EnsureSuccess();
                NoteSuccess();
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
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                NoteFailure();
                _log($"TMDb season {season} failed for tv/{tvId}: {ex.Message}", "WARN");
            }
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
                BackdropPath = r["backdrop_path"]?.ToString(),
                Overview = r["overview"]?.ToString() ?? string.Empty,
                VoteAverage = r["vote_average"]?.ToObject<double>() ?? 0,
                Popularity = r["popularity"]?.ToObject<double>() ?? 0,
                GenreIds = (r["genre_ids"] as JArray)?
                    .Select(g => g.ToObject<int>()).ToList() ?? new List<int>(),
                OriginalLanguage = r["original_language"]?.ToString() ?? string.Empty,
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
