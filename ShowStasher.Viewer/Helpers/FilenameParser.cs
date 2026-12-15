using ShowStasher.Viewer.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace ShowStasher.Viewer.Helpers
{


    public static class FilenameParser
    {
        private static readonly Regex SeasonEpisodeRegex = new(
         @"\b[Ss](\d{1,2})[Ee](\d{1,2})(?![0-9])|\b(\d{1,2})[xX](\d{1,2})(?![0-9])",
         RegexOptions.Compiled);

        // Catch "- 02" as anime fallback if needed
        private static readonly Regex DashEpisodeRegex = new(
            @"-\s*(\d{1,2})$", RegexOptions.Compiled);

        // Absolute anime numbering, e.g. "One Piece E1080" or "Bleach E366".
        private static readonly Regex AbsoluteEpisodeRegex = new(
            @"\bE(\d{2,4})\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex YearRegex = new(
        @"\b(19|20)\d{2}\b", RegexOptions.Compiled);

        // A year in parentheses is the release year when a title contains another year
        // (e.g. "Blade Runner 2049 (2017)").
        private static readonly Regex ParenthesizedYearRegex = new(
            @"\((19|20)\d{2}\)", RegexOptions.Compiled);

        // Multi-part tags ("DDP5.1", "H.265") fall apart when dots become spaces and
        // leave fragments like "264" in the title, so strip them while still dotted.
        private static readonly Regex CompoundTagRegex = new(
            @"\b(?:DD[P+]?5\.1|AAC2?\.0|DTS[-.]?HD|H\.?26[45]|X\.?26[45]|5\.1|7\.1)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);


        // new: match "v2", "v10", etc. even when glued to digits
        private static readonly Regex VersionGarbageRegex = new(
            @"v\d+\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);


        private static readonly string[] KnownGarbageWords = {
            // Resolutions
            "1080p", "720p", "480p", "2160p", "4K",

            // Source and Release Groups
            "WEBRip", "WEB-DL", "BluRay", "BRRip","BrRip", "BDRip", "DVDRip", "HDTV", "CAM", "TS", "TC", "SCREENER",
            "NF", "AMZN", "HMAX", "DSNP", "HULU", "iT", "ATVP", "PCOK", "STAN", "MUBI", "PLAY", "BONE", "BLURAY","HEVC-PSA",

            // Encoding and Codecs
            "x264", "x265", "HEVC", "AVC", "H.264", "H.265", "10bit", "8bit",

            // Audio Formats
           "5.1", "DDP5.1", "DDP5.1", "DD5.1", "AAC","AAC2.0", "TrueHD", "Atmos", "Opus", "DTS-HD", "MA", "FLAC", "MP3", "OGG",

            // Miscellaneous
            "YIFY", "RARBG", "PSA", "GalaxyRG", "Subbed", "SUBBED", "SUB ","Dubbed", "DUBBED", "DUB", "Dual Audio", "Multi Sub", "Subs", "FanDub", "FanSub", "EngDub", "JapDub", "CMRG","UHD", "IAMABLE", "VXT", "FLUX", "DLWP", "REMASTERED",

            // Version and Edition Tags
            "Remux", "REPACK", "PROPER", "LIMITED", "EXTENDED", "UNRATED", "Director's Cut",

            // Video Quality
            "HDR", "HDR10", "HDR10+", "SDR", "DV", "DoVi", "DolbyVision",

            // Language Markers
            "H", "English", "AMZN", "GERMAN","SPANISH",
            "Spanish",
            "French",
            "German",
            "Italian",
            "Portuguese",
            "Russian",
            "Chinese",
            "Japanese",
            "Korean",
            "Hindi",
            "Arabic",
            "Bengali",
            "Turkish",
            "Dutch",
            "Polish",
            "Swedish",
            "Vietnamese",
            "Indonesian",
            "Thai"

        };

        // Exact match keeps short but meaningful titles safe ("It", "Ma", "Joy", "H").
        private static readonly HashSet<string> KnownGarbageExact =
            new(KnownGarbageWords, StringComparer.Ordinal);

        // Longer tags are commonly written in a different case ("KOREAN", "Bluray").
        private static readonly HashSet<string> KnownGarbageIgnoreCase =
            new(KnownGarbageWords.Where(w => w.Length >= 6), StringComparer.OrdinalIgnoreCase);


        public static ParsedMediaInfo Parse(string filePath)
        {
            var fileName = Path.GetFileNameWithoutExtension(filePath);

            // Pick the release year. A parenthesised year wins, otherwise the last
            // year-shaped number is used ("Blade Runner 2049 2017" → 2017).
            int? year = null;
            MatchCollection yearMatches = YearRegex.Matches(fileName);

            if (yearMatches.Count > 0)
            {
                Match chosen = ParenthesizedYearRegex.Match(fileName);
                if (!chosen.Success)
                    chosen = yearMatches[yearMatches.Count - 1];

                int candidateYear = int.Parse(Regex.Match(chosen.Value, @"(19|20)\d{2}").Value);

                // Some films are named after a year ("1917", "2012"). A lone year that
                // is also the whole title is the title, not a release year.
                string withoutCandidate = Regex.Replace(fileName, $@"\b{candidateYear}\b", " ");
                bool candidateIsWholeTitle = yearMatches.Count == 1 &&
                                             string.IsNullOrWhiteSpace(CleanFilenamePreservingTokens(withoutCandidate));

                if (!candidateIsWholeTitle)
                    year = candidateYear;
            }

            // Remove version tokens (e.g., "v2")
            var cleaned = Regex.Replace(fileName, @"\bv\d+\b", "", RegexOptions.IgnoreCase);
            cleaned = CleanFilenamePreservingTokens(cleaned);

            int? season = null, episode = null;
            Match match = SeasonEpisodeRegex.Match(cleaned);

            if (match.Success)
            {
                if (match.Groups[1].Success && match.Groups[2].Success)
                {
                    season = int.Parse(match.Groups[1].Value);
                    episode = int.Parse(match.Groups[2].Value);
                }
                else if (match.Groups[3].Success && match.Groups[4].Success)
                {
                    season = int.Parse(match.Groups[3].Value);
                    episode = int.Parse(match.Groups[4].Value);
                }
            }
            else
            {
                match = DashEpisodeRegex.Match(cleaned);
                if (match.Success)
                {
                    season = 1;
                    episode = int.Parse(match.Groups[1].Value);
                }
                else
                {
                    // Absolute anime numbering. The alphanumeric token is dropped from
                    // the cleaned text, so look at the raw file name instead.
                    Match absolute = AbsoluteEpisodeRegex.Match(fileName);
                    if (absolute.Success)
                    {
                        season = 1;
                        episode = int.Parse(absolute.Groups[1].Value);
                    }
                }
            }

            string title = match.Success && match.Index >= 0 && match.Index <= cleaned.Length
                ? cleaned.Substring(0, match.Index).Trim()
                : cleaned;

            // Clean trailing dashes/dots/spaces
            title = Regex.Replace(title, @"[-._\s]+$", "").Trim();

            // Remove embedded year from title (e.g. "Anaconda 1997")
            if (year.HasValue)
            {
                string withoutYear = Regex.Replace(title, $@"\b{year.Value}\b", "", RegexOptions.IgnoreCase);
                withoutYear = Regex.Replace(withoutYear, @"\s{2,}", " ").Trim();

                if (!string.IsNullOrWhiteSpace(withoutYear))
                    title = withoutYear;
            }

            // Anime detection
            string lower = fileName.ToLowerInvariant();
            bool isAnime = lower.Contains("anime") ||
                           lower.Contains("fansub") ||
                           lower.Contains("subbed") ||
                           lower.Contains("japan") ||
                           lower.Contains("crunchyroll") ||
                           Regex.IsMatch(lower, @"\[.*?\]") ||
                           Regex.IsMatch(lower, @"\b(cr|funimation|hidive|bd|bluray)\b", RegexOptions.IgnoreCase) ||
                           Regex.IsMatch(lower, @"\b(ep|s\d+e\d+)\b", RegexOptions.IgnoreCase) && lower.Contains("720p") && lower.Contains("hevc");

            string type = (season.HasValue && episode.HasValue) ? "Series" : "Movie";

            return new ParsedMediaInfo
            {
                Title = title,
                Season = season,
                Episode = episode,
                Type = type,
                Year = year
            };
        }




        public static string CleanFilenamePreservingTokens(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return "";

            // 0. Remove multi-part tags while the dot still holds them together
            //    ("DDP5.1", "H.265"); otherwise only fragments like "264" survive.
            name = CompoundTagRegex.Replace(name, " ");

            // 1. Remove parenthesis content (and the parentheses)
            name = Regex.Replace(name, @"\([^)]*\)", "", RegexOptions.IgnoreCase);

            // 2. Replace dots and underscores with spaces
            name = name.Replace('.', ' ').Replace('_', ' ');

            // 3. Remove bracketed groups [like this]
            name = Regex.Replace(name, @"\[[^\]]+\]", "", RegexOptions.IgnoreCase);

            // 4. Remove known garbage words. Short words must match exactly so real
            //    titles like "It", "Ma" or "Joy" are not eaten; longer tags may differ
            //    in case ("KOREAN", "Bluray").
            var tokens = name.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
            tokens = tokens
                .Where(t => !KnownGarbageExact.Contains(t) && !KnownGarbageIgnoreCase.Contains(t))
                .ToList();

            // 5. Remove version tokens like v1, v2, v3
            tokens = tokens.Where(t => !VersionGarbageRegex.IsMatch(t)).ToList();

            // Helper to check if token is a valid numeric token to keep
            bool IsValidToken(string token)
            {
                // Allow 4-digit years like 1999 or 2025
                if (Regex.IsMatch(token, @"^(19|20)\d{2}$"))
                    return true;

                // Allow season/episode codes like S01E01, S01E01E02, S01E01-E02 or 01x05
                if (Regex.IsMatch(token, @"^S\d{1,2}E\d{1,2}(?:[-~]?E\d{1,2})*$", RegexOptions.IgnoreCase))
                    return true;
                if (Regex.IsMatch(token, @"^\d{1,2}x\d{1,2}$", RegexOptions.IgnoreCase))
                    return true;

                // Allow pure numbers like "86", "12"
                if (Regex.IsMatch(token, @"^\d+$"))
                    return true;

                // Allow decimal numbers like "3.10"
                if (Regex.IsMatch(token, @"^\d+\.\d+$"))
                    return true;

                return false;
            }

            // 6. Remove tokens with digits that are not valid (except the above)
            tokens = tokens.Where(t => !Regex.IsMatch(t, @"\d") || IsValidToken(t)).ToList();

            // 7. Join tokens with a single space and trim
            string cleaned = string.Join(" ", tokens).Trim();

            return cleaned;
        }
    }



    }
