using ShowStasher.Viewer.Helpers;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ShowStasher.Viewer.Models
{
    /// <summary>One Watch Later entry as persisted in the WatchLater table.</summary>
    public class WatchLaterItem
    {
        /// <summary>"path:&lt;folder&gt;" for library titles, "tmdb:&lt;type&gt;:&lt;id&gt;" for candidates.</summary>
        public string Key { get; set; } = string.Empty;
        public string FolderPath { get; set; } = string.Empty;
        public int? TmdbId { get; set; }
        public string MediaType { get; set; } = string.Empty; // "movie" | "tv"
        public string Title { get; set; } = string.Empty;
        public int? Year { get; set; }
        public string Type { get; set; } = string.Empty; // "Movie" | "Series"
        public string PosterUrl { get; set; } = string.Empty;
        public DateTime AddedAt { get; set; }

        public static string KeyForOwned(string folderPath) => "path:" + folderPath;
        public static string KeyForCandidate(string mediaType, int tmdbId) => $"tmdb:{mediaType}:{tmdbId}";

        public static string KeyForTitle(LibraryTitle title) =>
            title.IsOnDisk ? KeyForOwned(title.FolderPath) : KeyForCandidate(title.TmdbMediaType, title.TmdbId ?? 0);

        public static WatchLaterItem FromTitle(LibraryTitle title, DateTime addedAt)
        {
            return new WatchLaterItem
            {
                Key = KeyForTitle(title),
                FolderPath = title.IsOnDisk ? title.FolderPath : string.Empty,
                TmdbId = title.TmdbId,
                MediaType = title.TmdbMediaType,
                Title = title.DisplayTitle,
                Year = title.Year ?? title.ParsedYear,
                Type = title.Type,
                PosterUrl = title.PosterUrl ?? string.Empty,
                AddedAt = addedAt,
            };
        }
    }

    /// <summary>A resolved Watch Later row: the title to show plus the DB key to remove by.</summary>
    public class WatchLaterCardItem
    {
        public LibraryTitle Title { get; set; } = null!;
        public string Key { get; set; } = string.Empty;
    }

    /// <summary>
    /// Resolves persisted Watch Later entries to displayable titles: live library
    /// titles when the folder/TMDb id is still in the scan, otherwise an ephemeral
    /// title built from the stored metadata (candidate, or a folder that has moved).
    /// </summary>
    public static class WatchLaterResolver
    {
        public static List<WatchLaterCardItem> Resolve(IReadOnlyList<WatchLaterItem> entries, IReadOnlyList<LibraryTitle> library)
        {
            var byFolder = new Dictionary<string, LibraryTitle>(StringComparer.OrdinalIgnoreCase);
            var byTmdb = new Dictionary<string, LibraryTitle>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in library)
            {
                if (!string.IsNullOrEmpty(t.FolderPath) && !byFolder.ContainsKey(t.FolderPath))
                    byFolder[t.FolderPath] = t;
                if (t.TmdbId.HasValue)
                    byTmdb[$"{t.TmdbMediaType}:{t.TmdbId.Value}"] = t;
            }

            var results = new List<WatchLaterCardItem>();
            foreach (var entry in entries)
            {
                LibraryTitle? title = null;
                if (!string.IsNullOrEmpty(entry.FolderPath) && byFolder.TryGetValue(entry.FolderPath, out var byPath))
                    title = byPath;
                else if (entry.TmdbId.HasValue && byTmdb.TryGetValue($"{entry.MediaType}:{entry.TmdbId.Value}", out var byId))
                    title = byId;

                title ??= Synthesize(entry);
                results.Add(new WatchLaterCardItem { Title = title, Key = entry.Key });
            }
            return results;
        }

        private static LibraryTitle Synthesize(WatchLaterItem entry)
        {
            bool folderExists = !string.IsNullOrEmpty(entry.FolderPath) && Directory.Exists(entry.FolderPath);
            var title = new LibraryTitle
            {
                FolderPath = entry.FolderPath ?? string.Empty,
                RootPath = string.Empty,
                Type = !string.IsNullOrEmpty(entry.Type) ? entry.Type : (entry.MediaType == "tv" ? "Series" : "Movie"),
                FolderTitle = entry.Title,
                ParsedTitle = entry.Title,
                Title = entry.Title,
                Year = entry.Year,
                ParsedYear = entry.Year,
                LookupKey = TitleNormalizer.Normalize(entry.Title),
                TmdbId = entry.TmdbId,
                IsMatched = entry.TmdbId.HasValue,
                IsOnDisk = folderExists,
                PosterUrl = entry.PosterUrl ?? string.Empty,
            };
            title.RefreshComputed();
            return title;
        }
    }
}
