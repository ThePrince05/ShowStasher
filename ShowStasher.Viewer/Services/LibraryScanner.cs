using ShowStasher.Viewer.Helpers;
using ShowStasher.Viewer.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace ShowStasher.Viewer.Services
{
    /// <summary>
    /// Enumerates the organiser's output layout (read-only):
    ///   Movies:   &lt;root&gt;\&lt;Letter&gt;\&lt;Title&gt; (&lt;Year&gt;)\file.mkv
    ///   TV Series:&lt;root&gt;\&lt;Letter&gt;\&lt;Show&gt;\Season N\file.mkv
    /// One LibraryTitle per title folder. Episode lists are enumerated on demand.
    /// </summary>
    public class LibraryScanner
    {
        public static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".mkv", ".mp4", ".avi", ".mov", ".wmv", ".m4v", ".ts", ".mpg", ".mpeg", ".webm", ".flv"
        };

        private static readonly Regex SeasonFolderRegex = new(@"Season\s*(\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex LeadingEpisodeRegex = new(@"^\s*(\d{1,3})\b", RegexOptions.Compiled);

        private readonly Action<string, string> _log;

        public LibraryScanner(Action<string, string> log) => _log = log;

        public Task<List<LibraryTitle>> ScanAsync(string? moviesRoot, string? tvRoot, CancellationToken cancellationToken = default)
        {
            return Task.Run(() =>
            {
                var results = new List<LibraryTitle>();
                if (!string.IsNullOrWhiteSpace(moviesRoot))
                    results.AddRange(ScanMovies(moviesRoot, cancellationToken));
                if (!string.IsNullOrWhiteSpace(tvRoot))
                    results.AddRange(ScanSeries(tvRoot, cancellationToken));
                return results;
            }, cancellationToken);
        }

        private List<LibraryTitle> ScanMovies(string root, CancellationToken ct)
        {
            var results = new List<LibraryTitle>();
            if (!Directory.Exists(root))
            {
                _log($"Movies library not found: {root}", "WARN");
                return results;
            }

            foreach (string letterDir in SafeEnumerateDirectories(root))
            {
                ct.ThrowIfCancellationRequested();
                // Title folders directly under the root (un-lettered libraries).
                var directFiles = VideoFilesIn(letterDir);
                if (directFiles.Count > 0 && letterDir.TrimEnd(Path.DirectorySeparatorChar) != root.TrimEnd(Path.DirectorySeparatorChar))
                {
                    // Only treat root-level dirs as titles when they are not letter buckets:
                    // a letter bucket contains title sub-folders, detected below anyway.
                    bool hasTitleSubDirs = SafeEnumerateDirectories(letterDir)
                        .Any(d => VideoFilesIn(d).Count > 0);
                    if (!hasTitleSubDirs)
                    {
                        results.Add(MakeTitle(letterDir, root, "Movie", directFiles.Count, BestResolution(directFiles), directFiles));
                        continue;
                    }
                }

                foreach (string titleDir in SafeEnumerateDirectories(letterDir))
                {
                    ct.ThrowIfCancellationRequested();
                    var files = VideoFilesIn(titleDir);
                    if (files.Count == 0) continue;
                    results.Add(MakeTitle(titleDir, root, "Movie", files.Count, BestResolution(files), files));
                }
            }
            return results;
        }

        private List<LibraryTitle> ScanSeries(string root, CancellationToken ct)
        {
            var results = new List<LibraryTitle>();
            if (!Directory.Exists(root))
            {
                _log($"TV library not found: {root}", "WARN");
                return results;
            }

            foreach (string letterDir in SafeEnumerateDirectories(root))
            {
                ct.ThrowIfCancellationRequested();
                foreach (string showDir in SafeEnumerateDirectories(letterDir))
                {
                    ct.ThrowIfCancellationRequested();
                    var episodes = EnumerateEpisodesInternal(showDir);
                    if (episodes.Count == 0) continue;

                    var title = MakeTitle(showDir, root, "Series", episodes.Count, BestResolution(episodes.Select(e => e.FilePath)), episodes.Select(e => e.FilePath));
                    title.SeasonsOnDisk = episodes
                        .Where(e => e.Season.HasValue)
                        .Select(e => e.Season!.Value)
                        .Distinct()
                        .OrderBy(s => s)
                        .ToList();
                    results.Add(title);
                }
            }
            return results;
        }

        private LibraryTitle MakeTitle(string folderPath, string root, string type, int fileCount, string resolutionLabel = "", IEnumerable<string>? fileNames = null)
        {
            var title = LibraryTitle.FromFolder(folderPath, root, type);
            title.FileCount = fileCount;
            title.ResolutionLabel = resolutionLabel;
            title.LookupKey = TitleNormalizer.Normalize(
                string.IsNullOrWhiteSpace(title.ParsedTitle) ? title.FolderTitle : title.ParsedTitle);
            // Folder name is the primary format signal; fall back to file names
            // (e.g. a movie file still carrying an "Animated" tag).
            if (string.IsNullOrWhiteSpace(title.FormatHint) && fileNames != null)
            {
                foreach (string file in fileNames)
                {
                    string hint = LibraryTitle.DetectFormatHint(Path.GetFileName(file));
                    if (!string.IsNullOrWhiteSpace(hint)) { title.FormatHint = hint; break; }
                }
            }
            return title;
        }

        /// <summary>Resolution tag recognised in a media file name ("4K" for 2160p/UHD).</summary>
        public static string DetectResolution(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName)) return string.Empty;
            if (Regex.IsMatch(fileName, @"2160p|\b4k\b|\buhd\b", RegexOptions.IgnoreCase)) return "4K";
            if (Regex.IsMatch(fileName, @"1080p", RegexOptions.IgnoreCase)) return "1080p";
            if (Regex.IsMatch(fileName, @"720p", RegexOptions.IgnoreCase)) return "720p";
            if (Regex.IsMatch(fileName, @"480p", RegexOptions.IgnoreCase)) return "480p";
            return string.Empty;
        }

        /// <summary>Highest resolution tag among a title's files (4K &gt; 1080p &gt; 720p &gt; 480p).</summary>
        public static string BestResolution(IEnumerable<string> fileNames)
        {
            string best = string.Empty;
            foreach (string name in fileNames)
            {
                string tag = DetectResolution(Path.GetFileName(name));
                if (ResolutionRank(tag) > ResolutionRank(best)) best = tag;
            }
            return best;
        }

        private static int ResolutionRank(string tag) => tag switch
        {
            "4K" => 4,
            "1080p" => 3,
            "720p" => 2,
            "480p" => 1,
            _ => 0,
        };

        /// <summary>All media files of one title folder, sorted by season/episode.</summary>
        public Task<List<EpisodeFile>> EnumerateEpisodesAsync(LibraryTitle title)
        {
            return Task.Run(() => EnumerateEpisodesInternal(title.FolderPath, isSeries: title.Type == "Series"));
        }

        private List<EpisodeFile> EnumerateEpisodesInternal(string folderPath, bool isSeries = true)
        {
            var results = new List<EpisodeFile>();
            if (!Directory.Exists(folderPath)) return results;

            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(folderPath, "*.*", isSeries ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly)
                    .Where(f => VideoExtensions.Contains(Path.GetExtension(f)));
            }
            catch (Exception ex)
            {
                _log($"Could not enumerate '{folderPath}': {ex.Message}", "WARN");
                return results;
            }

            foreach (string file in files)
            {
                var fileName = Path.GetFileName(file);
                int? season = null, episode = null;

                var parentName = Path.GetFileName(Path.GetDirectoryName(file) ?? string.Empty);
                var seasonMatch = SeasonFolderRegex.Match(parentName ?? string.Empty);
                if (seasonMatch.Success && int.TryParse(seasonMatch.Groups[1].Value, out int folderSeason))
                    season = folderSeason;

                var parsed = FilenameParser.Parse(file);
                if (parsed.Season.HasValue) season ??= parsed.Season;
                if (parsed.Episode.HasValue) episode = parsed.Episode;

                if (!episode.HasValue)
                {
                    var leading = LeadingEpisodeRegex.Match(Path.GetFileNameWithoutExtension(fileName));
                    if (leading.Success && int.TryParse(leading.Groups[1].Value, out int ep))
                        episode = ep;
                }

                if (isSeries && !season.HasValue) season = 1;

                results.Add(new EpisodeFile
                {
                    FilePath = file,
                    FileName = fileName,
                    Season = season,
                    Episode = episode,
                    EpisodeTitle = CleanEpisodeLabel(fileName, episode),
                    ResolutionLabel = DetectResolution(fileName)
                });
            }

            return results
                .OrderBy(e => e.Season ?? 0)
                .ThenBy(e => e.Episode ?? int.MaxValue)
                .ThenBy(e => e.FileName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static string CleanEpisodeLabel(string fileName, int? episode)
        {
            var parsed = FilenameParser.Parse(fileName);
            // Organised files look like "01 - Pilot.mkv": prefer the part after "NN - ".
            var withoutExt = Path.GetFileNameWithoutExtension(fileName);
            var dash = Regex.Match(withoutExt, @"^\s*\d{1,3}\s*-\s*(.+)$");
            if (dash.Success) return dash.Groups[1].Value.Trim();
            if (episode.HasValue && !string.IsNullOrWhiteSpace(parsed.Title) &&
                parsed.Title.Length <= 80 && !parsed.Title.Equals(withoutExt, StringComparison.OrdinalIgnoreCase))
            {
                // Only trust the parser label for short cleaned names.
                if (!Regex.IsMatch(parsed.Title, @"\d{3,}"))
                    return parsed.Title.Trim();
            }
            return withoutExt.Trim();
        }

        private static List<string> VideoFilesIn(string folder)
        {
            try
            {
                return Directory.EnumerateFiles(folder)
                    .Where(f => VideoExtensions.Contains(Path.GetExtension(f)))
                    .ToList();
            }
            catch { return new List<string>(); }
        }

        private static IEnumerable<string> SafeEnumerateDirectories(string folder)
        {
            try { return Directory.EnumerateDirectories(folder).ToList(); }
            catch { return Enumerable.Empty<string>(); }
        }
    }
}
