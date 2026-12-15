using ShowStasher.MVVM.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace ShowStasher.Services
{
    /// <summary>
    /// The single source of truth for where a file goes and what it is called.
    /// Both the dry-run preview and the real transfer use this class, so what
    /// the user sees is exactly what gets created on disk.
    /// </summary>
    public sealed class DestinationPlan
    {
        public DestinationPlan(
            string folderPath,
            string fileName,
            string extrasFolderPath,
            string relativeFolderPath,
            string relativeExtrasFolderPath,
            bool isSeries)
        {
            FolderPath = folderPath;
            FileName = fileName;
            ExtrasFolderPath = extrasFolderPath;
            RelativeFolderPath = relativeFolderPath;
            RelativeExtrasFolderPath = relativeExtrasFolderPath;
            IsSeries = isSeries;
        }

        /// <summary>Absolute folder the media file is written to.</summary>
        public string FolderPath { get; }

        /// <summary>Final file name (not including the folder).</summary>
        public string FileName { get; }

        /// <summary>Folder that receives poster.jpg / synopsis.txt.</summary>
        public string ExtrasFolderPath { get; }

        /// <summary>Folder path relative to the destination root (used by the preview tree).</summary>
        public string RelativeFolderPath { get; }

        /// <summary>Extras folder relative to the destination root (used by the preview tree).</summary>
        public string RelativeExtrasFolderPath { get; }

        public bool IsSeries { get; }
    }

    /// <summary>A subtitle/NFO file that travels with a video file.</summary>
    public sealed class SidecarFile
    {
        public SidecarFile(string sourcePath, string suffix, string extension)
        {
            SourcePath = sourcePath;
            Suffix = suffix;
            Extension = extension;
        }

        public string SourcePath { get; }

        /// <summary>Language/flag suffix, e.g. ".en" or ".forced". Empty when the base name matches exactly.</summary>
        public string Suffix { get; }

        public string Extension { get; }
    }

    public class DestinationPlanner
    {
        public const string MovieRoot = "Movies";
        public const string SeriesRoot = "TV Series";
        public const string DigitsBucket = "1 - 1000";

        private static readonly HashSet<string> MediaExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".mkv", ".mp4", ".avi", ".m4v", ".mov", ".wmv", ".mpg", ".mpeg", ".webm", ".ts",
            ".m2ts", ".mts", ".flv", ".ogv", ".divx", ".vob", ".3gp", ".f4v", ".rmvb", ".asf"
        };

        private static readonly HashSet<string> SidecarExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".srt", ".ass", ".ssa", ".sub", ".idx", ".vtt", ".smi", ".sup", ".nfo"
        };

        private static readonly HashSet<string> MovieTokens = new(StringComparer.OrdinalIgnoreCase)
        {
            "title", "year", "bucket", "ext", "rating", "pg", "type"
        };

        private static readonly HashSet<string> SeriesTokens = new(MovieTokens, StringComparer.OrdinalIgnoreCase)
        {
            "season", "episode", "episodeTitle"
        };

        private static readonly Regex GenericEpisodeTitleRegex =
            new(@"^(Episode|Ep|E)\s*\d+$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex TokenRegex =
            new(@"\{([A-Za-z]+)\}", RegexOptions.Compiled);

        private readonly OrganizationOptions _options;

        public DestinationPlanner(OrganizationOptions options)
        {
            _options = options ?? throw new ArgumentNullException(nameof(options));
        }

        public static bool IsMediaFile(string path) =>
            MediaExtensions.Contains(Path.GetExtension(path));

        public static bool IsSidecarExtension(string path) =>
            SidecarExtensions.Contains(Path.GetExtension(path));

        public DestinationPlan Plan(MediaMetadata metadata, string sourceFilePath, string destinationRoot, bool isOfflineMode)
        {
            // Prefer the resolved display title; fall back to the lookup key when a
            // cached entry has no title (e.g. minimal offline metadata).
            string rawTitle = !string.IsNullOrWhiteSpace(metadata.Title)
                ? metadata.Title
                : metadata.LookupKey;

            string safeTitle = SanitizeFilename(ToTitleCase(rawTitle));
            if (string.IsNullOrWhiteSpace(safeTitle))
                safeTitle = "Unknown";

            bool isSeries = !string.Equals(metadata.Type, "Movie", StringComparison.OrdinalIgnoreCase);
            string extension = Path.GetExtension(sourceFilePath);
            string episodeTitle = isSeries ? ResolveEpisodeTitle(metadata.EpisodeTitle) : string.Empty;
            int season = metadata.Season ?? 1;

            var tokens = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["title"] = safeTitle,
                ["year"] = metadata.Year?.ToString() ?? string.Empty,
                ["bucket"] = GetBucket(safeTitle),
                ["ext"] = extension,
                ["rating"] = metadata.Rating?.ToString() ?? string.Empty,
                ["pg"] = metadata.PG ?? string.Empty,
                ["type"] = metadata.Type ?? string.Empty,
                ["season"] = isSeries ? season.ToString() : string.Empty,
                ["episode"] = isSeries ? (metadata.Episode ?? 0).ToString("D2") : string.Empty,
                ["episodeTitle"] = episodeTitle
            };

            // Invalid templates must never create broken paths: fall back to defaults.
            string folderTemplate = isSeries ? _options.SeriesFolderTemplate : _options.MovieFolderTemplate;
            string fileTemplate = isSeries ? _options.SeriesFileTemplate : _options.MovieFileTemplate;

            if (ValidateTemplate(folderTemplate, isSeries) != null)
                folderTemplate = isSeries
                    ? OrganizationOptions.DefaultSeriesFolderTemplate
                    : OrganizationOptions.DefaultMovieFolderTemplate;

            if (ValidateTemplate(fileTemplate, isSeries) != null)
                fileTemplate = isSeries
                    ? OrganizationOptions.DefaultSeriesFileTemplate
                    : OrganizationOptions.DefaultMovieFileTemplate;

            (string relativeFolder, string extrasRelative) = RenderFolder(folderTemplate, tokens, isSeries);
            string fileName = RenderFileName(fileTemplate, tokens, safeTitle, extension);

            return new DestinationPlan(
                Path.Combine(destinationRoot, relativeFolder),
                fileName,
                Path.Combine(destinationRoot, extrasRelative),
                relativeFolder,
                extrasRelative,
                isSeries);
        }

        public static string GetAllowedTokensText(bool isSeries) =>
            isSeries
                ? "{title} {year} {bucket} {season} {episode} {episodeTitle} {ext} {rating} {pg} {type}"
                : "{title} {year} {bucket} {ext} {rating} {pg} {type}";

        /// <summary>Returns an error message, or null when the template is valid.</summary>
        public static string? ValidateTemplate(string? template, bool isSeries)
        {
            if (string.IsNullOrWhiteSpace(template))
                return "Template cannot be empty.";

            HashSet<string> allowed = isSeries ? SeriesTokens : MovieTokens;

            foreach (Match match in TokenRegex.Matches(template))
            {
                string token = match.Groups[1].Value;
                if (!allowed.Contains(token))
                    return $"Unknown token {{{token}}}.";
            }

            return null;
        }

        private static (string RelativeFolder, string ExtrasRelative) RenderFolder(
            string template,
            IReadOnlyDictionary<string, string> tokens,
            bool isSeries)
        {
            string[] parts = template
                .Replace('/', '\\')
                .Split('\\', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            var segments = new List<string>();
            int extrasIndex = -1;

            foreach (string part in parts)
            {
                // A template like "D:\Movies\{title}" must not create a literal "D" folder.
                if (Regex.IsMatch(part, @"^[A-Za-z]:$"))
                    continue;

                string rendered = SanitizeFilename(CleanRenderedText(ApplyTokens(part, tokens)));
                if (string.IsNullOrWhiteSpace(rendered) || rendered == "." || rendered == "..")
                    continue;

                segments.Add(rendered);

                // Poster/synopsis belong to the folder that carries the title, so a
                // season folder does not get its own copy.
                if (part.Contains("{title}", StringComparison.OrdinalIgnoreCase))
                    extrasIndex = segments.Count - 1;
            }

            if (segments.Count == 0)
                segments.Add(isSeries ? SeriesRoot : MovieRoot);

            string relativeFolder = Path.Combine(segments.ToArray());
            string extrasRelative = extrasIndex >= 0
                ? Path.Combine(segments.Take(extrasIndex + 1).ToArray())
                : relativeFolder;

            return (relativeFolder, extrasRelative);
        }

        private static string RenderFileName(
            string template,
            IReadOnlyDictionary<string, string> tokens,
            string fallbackTitle,
            string extension)
        {
            string rendered = SanitizeFilename(CleanRenderedText(ApplyTokens(template, tokens)));

            if (string.IsNullOrWhiteSpace(rendered))
                rendered = fallbackTitle;

            if (!string.IsNullOrEmpty(extension) &&
                !rendered.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            {
                rendered += extension;
            }

            return rendered;
        }

        private static string ApplyTokens(string template, IReadOnlyDictionary<string, string> tokens) =>
            TokenRegex.Replace(template, match =>
                tokens.TryGetValue(match.Groups[1].Value, out string? value) ? value ?? string.Empty : string.Empty);

        private static string CleanRenderedText(string value)
        {
            string result = value;

            result = Regex.Replace(result, @"\(\s*\)", string.Empty);
            result = Regex.Replace(result, @"\[\s*\]", string.Empty);
            result = Regex.Replace(result, @"\s+-\s+(?=\.)", string.Empty);
            result = Regex.Replace(result, @"\s+\.", ".");
            result = Regex.Replace(result, @"\s{2,}", " ");
            result = result.Trim().TrimEnd('.', '-', ' ', '_');

            return result;
        }

        private static string ResolveEpisodeTitle(string? rawTitle)
        {
            string title = rawTitle ?? string.Empty;

            if (GenericEpisodeTitleRegex.IsMatch(title.Trim()))
                title = string.Empty;

            return SanitizeFilename(ToTitleCase(title));
        }

        /// <summary>Returns a free "name (2).ext" style path when the desired path is taken.</summary>
        public static string GetUniqueFilePath(string path, int maxAttempts = 1000)
        {
            if (!File.Exists(path))
                return path;

            string? directory = Path.GetDirectoryName(path);
            string stem = Path.GetFileNameWithoutExtension(path);
            string extension = Path.GetExtension(path);

            for (int i = 2; i < maxAttempts + 2; i++)
            {
                string candidate = Path.Combine(directory ?? string.Empty, $"{stem} ({i}){extension}");
                if (!File.Exists(candidate))
                    return candidate;
            }

            throw new IOException($"Could not find a free file name for '{path}'.");
        }

        /// <summary>
        /// Finds subtitle/flag/NFO files that belong to a video file, e.g.
        /// "Show.S01E01.en.srt" for "Show.S01E01.mkv" gives suffix ".en".
        /// </summary>
        public IReadOnlyList<SidecarFile> FindSidecars(string videoPath)
        {
            var results = new List<SidecarFile>();

            try
            {
                string? directory = Path.GetDirectoryName(videoPath);
                string sourceStem = Path.GetFileNameWithoutExtension(videoPath);

                if (string.IsNullOrEmpty(directory) || string.IsNullOrEmpty(sourceStem) || !Directory.Exists(directory))
                    return results;

                foreach (string candidate in Directory.EnumerateFiles(directory))
                {
                    string extension = Path.GetExtension(candidate);
                    if (!SidecarExtensions.Contains(extension))
                        continue;

                    string stem = Path.GetFileNameWithoutExtension(candidate);
                    string suffix;

                    if (stem.Equals(sourceStem, StringComparison.OrdinalIgnoreCase))
                    {
                        suffix = string.Empty;
                    }
                    else if (stem.StartsWith(sourceStem + ".", StringComparison.OrdinalIgnoreCase))
                    {
                        suffix = stem.Substring(sourceStem.Length);
                    }
                    else
                    {
                        continue;
                    }

                    results.Add(new SidecarFile(candidate, suffix, extension));
                }
            }
            catch
            {
                // A locked/inaccessible folder should never block the main transfer.
            }

            return results;
        }

        public static string BuildSidecarFileName(string targetVideoFileName, SidecarFile sidecar)
        {
            string stem = Path.GetFileNameWithoutExtension(targetVideoFileName);
            return stem + sidecar.Suffix + sidecar.Extension;
        }

        /// <summary>Maps a sidecar in the destination folder back to its original file name.</summary>
        public static bool TryGetSidecarRestoreName(
            string destinationVideoFileName,
            string sidecarPath,
            string originalVideoFileName,
            out string restoredFileName)
        {
            restoredFileName = string.Empty;

            string extension = Path.GetExtension(sidecarPath);
            if (!SidecarExtensions.Contains(extension))
                return false;

            string destinationStem = Path.GetFileNameWithoutExtension(destinationVideoFileName);
            string sidecarStem = Path.GetFileNameWithoutExtension(sidecarPath);

            string suffix;
            if (sidecarStem.Equals(destinationStem, StringComparison.OrdinalIgnoreCase))
            {
                suffix = string.Empty;
            }
            else if (sidecarStem.StartsWith(destinationStem + ".", StringComparison.OrdinalIgnoreCase))
            {
                suffix = sidecarStem.Substring(destinationStem.Length);
            }
            else
            {
                return false;
            }

            string originalStem = Path.GetFileNameWithoutExtension(originalVideoFileName);
            restoredFileName = originalStem + suffix + extension;
            return true;
        }

        public static bool IsSameVolume(string pathA, string pathB)
        {
            try
            {
                string rootA = Path.GetPathRoot(Path.GetFullPath(pathA)) ?? string.Empty;
                string rootB = Path.GetPathRoot(Path.GetFullPath(pathB)) ?? string.Empty;
                return rootA.Equals(rootB, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        public static string GetBucket(string title)
        {
            if (string.IsNullOrWhiteSpace(title))
                return "#";

            char first = title.TrimStart()[0];

            if (char.IsDigit(first))
                return DigitsBucket;

            if (char.IsLetter(first))
                return char.ToUpperInvariant(first).ToString();

            return "#";
        }

        public static string SanitizeFilename(string? name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return string.Empty;

            foreach (char c in Path.GetInvalidFileNameChars())
            {
                if (c == '\'') // Keep apostrophes; they are valid and common in titles.
                    continue;

                name = name.Replace(c, ' ');
            }

            name = name.Replace('_', ' ');
            name = Regex.Replace(name, @"\s{2,}", " ").Trim();
            // A value that renders to ".." or ".hidden" must not look like a path hop
            // or a hidden file; dots at the edges are never meaningful in a title.
            return name.TrimStart('.', ' ').TrimEnd('.', ' ');
        }

        public static string ToTitleCase(string? input)
        {
            if (string.IsNullOrWhiteSpace(input))
                return string.Empty;

            var words = input.Split(' ');
            var result = new List<string>(words.Length);

            foreach (string word in words)
            {
                if (string.IsNullOrWhiteSpace(word))
                {
                    result.Add(word);
                    continue;
                }

                result.Add(word.Length == 1
                    ? char.ToUpper(word[0]).ToString()
                    : char.ToUpper(word[0]) + word.Substring(1));
            }

            return string.Join(" ", result);
        }
    }
}
