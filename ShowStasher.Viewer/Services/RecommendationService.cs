using ShowStasher.Viewer.Helpers;
using ShowStasher.Viewer.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ShowStasher.Viewer.Services
{
    /// <summary>
    /// Trending / recommendations with the hard rule from the requirements:
    /// a title is only ever recommended when it resolves to a folder actually
    /// present in the scanned library (on the E: "Mr Legend" drive). Everything
    /// TMDb suggests that is not owned is dropped silently.
    /// </summary>
    public class RecommendationService
    {
        private readonly TmdbClient _tmdb;
        private readonly ViewerDbService _db;
        private readonly Action<string, string> _log;

        public bool IsOffline => _tmdb.IsOffline;

        public RecommendationService(TmdbClient tmdb, ViewerDbService db, Action<string, string> log)
        {
            _tmdb = tmdb;
            _db = db;
            _log = log;
        }

        private sealed class LibraryIndex
        {
            public Dictionary<string, LibraryTitle> ByTmdbId { get; } = new(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, List<LibraryTitle>> ByKey { get; } = new(StringComparer.OrdinalIgnoreCase);
            // Key+year maps to a LIST: two folders can share title+year+type and
            // differ only by format (animated vs live-action). A single-entry
            // map silently kept whichever was enumerated last.
            public Dictionary<string, List<LibraryTitle>> ByKeyYear { get; } = new(StringComparer.OrdinalIgnoreCase);

            public static LibraryIndex Build(IReadOnlyList<LibraryTitle> library)
            {
                var index = new LibraryIndex();
                foreach (var t in library)
                {
                    if (t.TmdbId.HasValue)
                        index.ByTmdbId[$"{t.TmdbMediaType}:{t.TmdbId.Value}"] = t;

                    foreach (string variant in TitleNormalizer.Variants(t.DisplayTitleClean()))
                    {
                        if (variant.Length == 0) continue;
                        if (!index.ByKey.TryGetValue(variant, out var list))
                        {
                            list = new List<LibraryTitle>();
                            index.ByKey[variant] = list;
                        }
                        if (!list.Contains(t)) list.Add(t);

                        int? year = t.Year ?? t.ParsedYear;
                        if (year.HasValue)
                        {
                            string key = $"{variant}|{year.Value}";
                            if (!index.ByKeyYear.TryGetValue(key, out var yearList))
                            {
                                yearList = new List<LibraryTitle>();
                                index.ByKeyYear[key] = yearList;
                            }
                            if (!yearList.Contains(t)) yearList.Add(t);
                        }
                    }
                }
                return index;
            }
        }

        /// <summary>Resolve one TMDb candidate to an on-disk title, or null when not owned.</summary>
        public static LibraryTitle? Resolve(TmdbCandidate candidate, IReadOnlyList<LibraryTitle> library) =>
            Resolve(candidate, LibraryIndex.Build(library));

        private static LibraryTitle? Resolve(TmdbCandidate candidate, LibraryIndex index)
        {
            if (candidate == null || candidate.Id <= 0) return null;

            if (index.ByTmdbId.TryGetValue($"{candidate.MediaType}:{candidate.Id}", out var byId))
                return byId;

            foreach (string variant in TitleNormalizer.Variants(candidate.Title))
            {
                if (candidate.Year.HasValue &&
                    index.ByKeyYear.TryGetValue($"{variant}|{candidate.Year.Value}", out var byYearList))
                {
                    var byYear = byYearList.Where(m => m.TmdbMediaType == candidate.MediaType).ToList();
                    if (byYear.Count == 1) return byYear[0];
                    if (byYear.Count > 1)
                    {
                        // Same title+year+type on disk more than once (e.g. animated
                        // vs live-action): only resolve when format tells them apart.
                        var formatMatch = PickByFormat(byYear, candidate);
                        if (formatMatch != null) return formatMatch;
                        return null; // ambiguous - never guess the wrong folder
                    }
                }

                if (index.ByKey.TryGetValue(variant, out var matches))
                {
                    // Type-strict: a movie candidate must never resolve to a series
                    // folder (or vice versa) just because the titles collide.
                    var pool = matches.Where(m => m.TmdbMediaType == candidate.MediaType).ToList();
                    if (pool.Count == 0) continue;
                    if (pool.Count == 1) return pool[0];
                    if (candidate.Year.HasValue)
                    {
                        var yearMatches = pool.Where(m =>
                            (m.Year ?? m.ParsedYear).HasValue &&
                            Math.Abs((m.Year ?? m.ParsedYear)!.Value - candidate.Year.Value) <= 1).ToList();
                        if (yearMatches.Count == 1) return yearMatches[0];
                        if (yearMatches.Count > 1)
                        {
                            var formatMatch = PickByFormat(yearMatches, candidate);
                            if (formatMatch != null) return formatMatch;
                            continue; // ambiguous for this variant; try the next
                        }
                    }
                    var noYear = pool.Where(m => !(m.Year ?? m.ParsedYear).HasValue).ToList();
                    if (noYear.Count == 1) return noYear[0];
                }
            }
            return null;
        }

        /// <summary>
        /// Among same-name folder twins, picks the one whose format matches the
        /// candidate (Animation genre / folder hint vs the candidate's genre_ids),
        /// or null when format cannot separate them.
        /// </summary>
        private static LibraryTitle? PickByFormat(List<LibraryTitle> pool, TmdbCandidate candidate)
        {
            if (!candidate.HasGenreInfo) return null;
            var matching = pool.Where(t =>
            {
                bool? titleAnimated = TitleIsAnimated(t);
                return titleAnimated.HasValue && titleAnimated.Value == candidate.IsAnimation;
            }).ToList();
            return matching.Count == 1 ? matching[0] : null;
        }

        private static bool? TitleIsAnimated(LibraryTitle title)
        {
            if (string.Equals(title.FormatHint, "animated", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(title.FormatHint, "live-action", StringComparison.OrdinalIgnoreCase)) return false;
            if (title.Genres != null && title.Genres.Count > 0)
                return title.Genres.Any(g => string.Equals(g, "Animation", StringComparison.OrdinalIgnoreCase));
            return null; // unknown - cannot separate by format
        }

        /// <summary>Filter TMDb candidates down to owned library titles, order-preserving, de-duplicated.</summary>
        public static List<LibraryTitle> FilterOwned(IEnumerable<TmdbCandidate> candidates, IReadOnlyList<LibraryTitle> library, string? excludeFolder = null)
        {
            var index = LibraryIndex.Build(library);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var results = new List<LibraryTitle>();
            foreach (var c in candidates)
            {
                var hit = Resolve(c, index);
                if (hit == null) continue;
                if (!string.IsNullOrEmpty(excludeFolder) &&
                    string.Equals(hit.FolderPath, excludeFolder, StringComparison.OrdinalIgnoreCase)) continue;
                if (seen.Add(hit.FolderPath)) results.Add(hit);
            }
            return results;
        }

        /// <summary>Trending this week, but only the trending titles the user actually owns.</summary>
        public async Task<List<LibraryTitle>> GetTrendingOwnedAsync(IReadOnlyList<LibraryTitle> library, CancellationToken ct = default)
        {
            var (owned, _) = await GetTrendingSplitAsync(library, ct);
            return owned;
        }

        /// <summary>
        /// Splits one trending fetch into (owned library titles, not-owned TMDb
        /// candidates). The not-owned half feeds Home's "Trending — not in your
        /// library" discovery rail; it is never mixed into owned recommendations.
        /// </summary>
        public async Task<(List<LibraryTitle> Owned, List<TmdbCandidate> NotOwned)> GetTrendingSplitAsync(
            IReadOnlyList<LibraryTitle> library, CancellationToken ct = default)
        {
            var trending = await _tmdb.GetTrendingAsync("week", pages: 2, ct);
            var owned = FilterOwned(trending, library);
            var notOwned = FilterNotOwned(trending, library);
            _log($"Trending: {owned.Count} owned, {notOwned.Count} not in library (of {trending.Count}).", "INFO");
            return (owned, notOwned);
        }

        /// <summary>Candidates that do NOT resolve to any folder in the library, order-preserving, de-duplicated.</summary>
        public static List<TmdbCandidate> FilterNotOwned(IEnumerable<TmdbCandidate> candidates, IReadOnlyList<LibraryTitle> library)
        {
            var index = LibraryIndex.Build(library);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var results = new List<TmdbCandidate>();
            foreach (var c in candidates)
            {
                if (c == null || c.Id <= 0) continue;
                if (Resolve(c, index) != null) continue;
                if (seen.Add($"{c.MediaType}:{c.Id}")) results.Add(c);
            }
            return results;
        }

        /// <summary>
        /// "Recommended for you": takes the user's highest-rated matched titles, pulls
        /// their TMDb similar/recommendations, keeps only owned hits, ranks by how many
        /// of the seed titles suggested them.
        /// </summary>
        public async Task<List<LibraryTitle>> GetRecommendedForYouAsync(IReadOnlyList<LibraryTitle> library, CancellationToken ct = default)
        {
            var rated = library
                .Where(t => t.TmdbId.HasValue && t.Rating.HasValue)
                .OrderByDescending(t => t.Rating!.Value)
                .ToList();

            // Seeds: overall top-rated titles PLUS the top-rated titles from the
            // user's most-watched genres, so niche tastes (e.g. anime) contribute
            // recommendations instead of being drowned out by global top-rated.
            var seeds = new List<LibraryTitle>();
            var seedFolderSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void AddSeed(LibraryTitle t)
            {
                if (seedFolderSet.Add(t.FolderPath)) seeds.Add(t);
            }
            foreach (var t in rated.Take(6)) AddSeed(t);

            var topGenres = rated
                .Where(t => t.Genres.Count > 0)
                .GroupBy(t => t.Genres[0], StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(g => g.Count())
                .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                .Take(2)
                .Select(g => g.Key)
                .ToList();
            foreach (string genre in topGenres)
            {
                foreach (var t in rated.Where(t => t.Genres.Count > 0 &&
                    string.Equals(t.Genres[0], genre, StringComparison.OrdinalIgnoreCase)).Take(3))
                {
                    AddSeed(t);
                    if (seeds.Count >= 10) break;
                }
                if (seeds.Count >= 10) break;
            }

            var scores = new Dictionary<string, (LibraryTitle Title, double Score)>(StringComparer.OrdinalIgnoreCase);
            var index = LibraryIndex.Build(library);
            var seedFolders = new HashSet<string>(seeds.Select(s => s.FolderPath), StringComparer.OrdinalIgnoreCase);

            foreach (var seed in seeds)
            {
                ct.ThrowIfCancellationRequested();
                var detail = await GetDetailCachedOrFetchAsync(seed.TmdbMediaType, seed.TmdbId!.Value, ct);
                if (detail == null) continue;
                foreach (var candidate in detail.Recommendations)
                {
                    var hit = Resolve(candidate, index);
                    if (hit == null || seedFolders.Contains(hit.FolderPath)) continue;
                    double weight = 1.0 + (candidate.VoteAverage / 10.0);
                    if (scores.TryGetValue(hit.FolderPath, out var existing))
                        scores[hit.FolderPath] = (hit, existing.Score + weight);
                    else
                        scores[hit.FolderPath] = (hit, weight);
                }
            }

            return scores.Values
                .OrderByDescending(s => s.Score)
                .ThenByDescending(s => s.Title.Rating ?? 0)
                .Select(s => s.Title)
                .Take(24)
                .ToList();
        }

        /// <summary>
        /// "More like this" on the detail page — owned titles only, layered:
        /// 1) TMDb similar/recommendations, 2) owned titles sharing keywords with
        /// this title, 3) owned titles sharing a cast member. Capped at 18.
        /// </summary>
        public async Task<List<LibraryTitle>> GetMoreLikeThisAsync(LibraryTitle title, TmdbDetail detail, IReadOnlyList<LibraryTitle> library, CancellationToken ct = default)
        {
            _ = ct;
            const int MaxResults = 18;
            var results = FilterOwned(detail.Recommendations, library, excludeFolder: title.FolderPath)
                .Take(12)
                .ToList();
            var seen = new HashSet<string>(
                results.Select(r => r.FolderPath).Concat(new[] { title.FolderPath }),
                StringComparer.OrdinalIgnoreCase);

            bool TryAdd(LibraryTitle candidate)
            {
                if (results.Count >= MaxResults) return false;
                if (!seen.Add(candidate.FolderPath)) return false;
                results.Add(candidate);
                return true;
            }

            bool SameType(LibraryTitle t) =>
                string.Equals(t.TmdbMediaType, title.TmdbMediaType, StringComparison.OrdinalIgnoreCase);

            // 2) Keyword neighbours (same media type, most shared keywords first).
            if (detail.Keywords != null && detail.Keywords.Count > 0)
            {
                var keywordSet = new HashSet<string>(detail.Keywords, StringComparer.OrdinalIgnoreCase);
                var keywordMatches = library
                    .Where(t => SameType(t) && !string.Equals(t.FolderPath, title.FolderPath, StringComparison.OrdinalIgnoreCase))
                    .Select(t => (Title: t, Shared: t.Keywords.Count(k => keywordSet.Contains(k))))
                    .Where(x => x.Shared > 0)
                    .OrderByDescending(x => x.Shared)
                    .ThenByDescending(x => x.Title.Rating ?? 0)
                    .Select(x => x.Title);
                foreach (var match in keywordMatches)
                {
                    if (!TryAdd(match)) break;
                }
            }

            // 3) Cast neighbours (legacy cache cast strings may carry "(Character)").
            if (detail.Cast != null && detail.Cast.Count > 0)
            {
                var castNames = new HashSet<string>(
                    detail.Cast.Select(c => NormalizePersonName(c.Name)).Where(n => n.Length > 0),
                    StringComparer.OrdinalIgnoreCase);
                if (castNames.Count > 0)
                {
                    var castMatches = library
                        .Where(t => SameType(t) && !string.Equals(t.FolderPath, title.FolderPath, StringComparison.OrdinalIgnoreCase))
                        .Where(t => t.Cast.Any(c => castNames.Contains(NormalizePersonName(c.Name))))
                        .OrderByDescending(t => t.Rating ?? 0);
                    foreach (var match in castMatches)
                    {
                        if (!TryAdd(match)) break;
                    }
                }
            }

            return results;
        }

        /// <summary>"Keanu Reeves (John Wick)" -> "keanu reeves" for cast matching.</summary>
        public static string NormalizePersonName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return string.Empty;
            string cleaned = System.Text.RegularExpressions.Regex.Replace(name, @"\s*\([^)]*\)\s*$", "").Trim();
            return cleaned.ToLowerInvariant();
        }

        public async Task<TmdbDetail?> GetDetailCachedOrFetchAsync(string mediaType, int tmdbId, CancellationToken ct = default)
        {
            var cached = await _db.GetDetailCacheAsync(tmdbId, mediaType);
            if (cached != null) return cached;
            var fetched = await _tmdb.GetDetailsAsync(mediaType, tmdbId, ct);
            if (fetched != null) await _db.SaveDetailCacheAsync(fetched);
            return fetched;
        }
    }

    internal static class LibraryTitleTextExtensions
    {
        public static string DisplayTitleClean(this LibraryTitle title) =>
            title.DisplayTitle;
    }
}
