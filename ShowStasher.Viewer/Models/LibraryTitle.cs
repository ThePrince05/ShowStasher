using CommunityToolkit.Mvvm.ComponentModel;
using ShowStasher.Viewer.Helpers;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;

namespace ShowStasher.Viewer.Models
{
    /// <summary>
    /// One title folder on disk (a movie folder, or a series folder containing
    /// Season sub-folders) plus whatever metadata has been matched to it.
    /// </summary>
    public partial class LibraryTitle : ObservableObject
    {
        public string FolderPath { get; set; } = string.Empty;
        public string RootPath { get; set; } = string.Empty;

        /// <summary>"Movie" or "Series" (organiser vocabulary).</summary>
        public string Type { get; set; } = "Movie";

        /// <summary>Raw folder name, e.g. "Inception (2010)".</summary>
        public string FolderTitle { get; set; } = string.Empty;

        public string ParsedTitle { get; set; } = string.Empty;
        public int? ParsedYear { get; set; }
        public string LookupKey { get; set; } = string.Empty;

        public int FileCount { get; set; }

        /// <summary>
        /// PosterUrl the current PosterImage was successfully decoded from.
        /// Empty means no real poster is loaded yet (placeholder/none) — the loader
        /// retries on the next request and whenever PosterUrl changes. This stops a
        /// transient download failure from wedging the placeholder forever.
        /// </summary>
        public string PosterLoadedUrl { get; set; } = string.Empty;

        /// <summary>
        /// False only for ephemeral titles created from a TMDb candidate that is NOT
        /// in the scanned library (Home → "Trending — not in your library"). Such
        /// titles have metadata/trailer/cast but no file to play.
        /// </summary>
        public bool IsOnDisk { get; set; } = true;

        public List<int> SeasonsOnDisk { get; set; } = new();
        public DateTime AddedDate { get; set; }

        // --- metadata (filled from legacy cache / TMDb match) ---
        [ObservableProperty] private string _title = string.Empty;
        [ObservableProperty] private int? _year;
        [ObservableProperty] private int? _tmdbId;
        [ObservableProperty] private string _synopsis = string.Empty;
        [ObservableProperty] private string _posterUrl = string.Empty;
        [ObservableProperty] private string _backdropUrl = string.Empty;
        [ObservableProperty] private int? _rating;
        [ObservableProperty] private string _pg = string.Empty;
        [ObservableProperty] private string _trailerYouTubeKey = string.Empty;
        [ObservableProperty] private int? _runtimeMinutes;
        [ObservableProperty] private int? _numberOfSeasons;
        [ObservableProperty] private int? _numberOfEpisodes;
        [ObservableProperty] private ImageSource? _posterImage;
        [ObservableProperty] private ImageSource? _backdropImage;
        [ObservableProperty] private bool _isMatched;

        public List<string> Genres { get; set; } = new();
        public List<CastMember> Cast { get; set; } = new();

        /// <summary>TMDb media type: "movie" or "tv".</summary>
        public string TmdbMediaType => Type == "Series" ? "tv" : "movie";

        public string DisplayTitle => !string.IsNullOrWhiteSpace(Title) ? Title : ParsedTitleOrFolder();

        public string MetaLine
        {
            get
            {
                var parts = new List<string>();
                if (Year.HasValue) parts.Add(Year.Value.ToString());
                if (Rating.HasValue) parts.Add($"★ {Rating.Value}%");
                if (!string.IsNullOrWhiteSpace(Pg)) parts.Add(Pg);
                parts.Add(Type == "Series" ? "TV Series" : "Movie");
                return string.Join("  •  ", parts);
            }
        }

        public string RatingText => Rating.HasValue ? $"★ {Rating.Value}%" : string.Empty;
        public bool HasRating => Rating.HasValue;
        public string TypeBadge => Type == "Series" ? "TV" : "MOVIE";

        public string SeasonsText =>
            Type != "Series" ? string.Empty :
            NumberOfSeasons.HasValue ? $"{NumberOfSeasons.Value} Season{(NumberOfSeasons.Value == 1 ? "" : "s")}" :
            SeasonsOnDisk.Count > 0 ? $"{SeasonsOnDisk.Count} Season{(SeasonsOnDisk.Count == 1 ? "" : "s")} on disk" : string.Empty;

        public string RuntimeText =>
            RuntimeMinutes.HasValue && RuntimeMinutes.Value > 0
                ? $"{RuntimeMinutes.Value / 60}h {RuntimeMinutes.Value % 60}m"
                : string.Empty;

        public string GenresText => string.Join(" • ", Genres);

        public string CastText => Cast.Count == 0
            ? string.Empty
            : string.Join(", ", Cast.Take(5).Select(c => c.Name));

        public string ParsedTitleOrFolder() =>
            !string.IsNullOrWhiteSpace(ParsedTitle) ? ParsedTitle : FolderTitle;

        public void RefreshComputed()
        {
            OnPropertyChanged(nameof(DisplayTitle));
            OnPropertyChanged(nameof(MetaLine));
            OnPropertyChanged(nameof(RatingText));
            OnPropertyChanged(nameof(HasRating));
            OnPropertyChanged(nameof(SeasonsText));
            OnPropertyChanged(nameof(RuntimeText));
            OnPropertyChanged(nameof(GenresText));
            OnPropertyChanged(nameof(CastText));
        }

        public void ApplyDetail(TmdbDetail detail)
        {
            TmdbId = detail.TmdbId;
            IsMatched = true;
            if (!string.IsNullOrWhiteSpace(detail.Title)) Title = detail.Title;
            if (detail.Year.HasValue) Year = detail.Year;
            if (detail.Year == null && ParsedYear.HasValue) Year = ParsedYear;
            Synopsis = detail.Overview ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(detail.PosterUrl)) PosterUrl = detail.PosterUrl;
            if (!string.IsNullOrWhiteSpace(detail.BackdropUrl)) BackdropUrl = detail.BackdropUrl;
            Rating = detail.Rating;
            Pg = detail.Pg ?? string.Empty;
            Genres = detail.Genres ?? new List<string>();
            Cast = detail.Cast ?? new List<CastMember>();
            TrailerYouTubeKey = detail.TrailerYouTubeKey ?? string.Empty;
            RuntimeMinutes = detail.RuntimeMinutes;
            NumberOfSeasons = detail.NumberOfSeasons;
            NumberOfEpisodes = detail.NumberOfEpisodes;
            RefreshComputed();
        }

        public void ApplyLegacy(string? title, int? year, string? synopsis, string? castText,
            int? rating, string? pg, string? posterUrl)
        {
            if (!string.IsNullOrWhiteSpace(title)) Title = title;
            Year ??= year;
            if (!string.IsNullOrWhiteSpace(synopsis)) Synopsis = synopsis;
            if (!string.IsNullOrWhiteSpace(posterUrl)) PosterUrl = posterUrl;
            Rating ??= rating;
            if (!string.IsNullOrWhiteSpace(pg)) Pg = pg;
            if (!string.IsNullOrWhiteSpace(castText) && Cast.Count == 0)
            {
                Cast = castText.Split(',')
                    .Select(s => s.Trim())
                    .Where(s => s.Length > 0)
                    .Select(s => new CastMember { Name = s })
                    .Take(5)
                    .ToList();
            }
            RefreshComputed();
        }

        public static LibraryTitle FromFolder(string folderPath, string rootPath, string type)
        {
            var folderName = System.IO.Path.GetFileName(folderPath.TrimEnd(
                System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar));
            var parsed = FilenameParser.Parse(folderPath);
            DateTime added = DateTime.MinValue;
            try
            {
                var info = new System.IO.DirectoryInfo(folderPath);
                added = info.CreationTime != DateTime.MinValue ? info.CreationTime : info.LastWriteTime;
            }
            catch { /* best effort */ }

            var title = new LibraryTitle
            {
                FolderPath = folderPath,
                RootPath = rootPath,
                Type = type,
                FolderTitle = folderName,
                ParsedTitle = string.IsNullOrWhiteSpace(parsed.Title) ? folderName : parsed.Title,
                ParsedYear = parsed.Year,
                LookupKey = TitleNormalizer.Normalize(
                    string.IsNullOrWhiteSpace(parsed.Title) ? folderName : parsed.Title),
                Year = parsed.Year,
                AddedDate = added,
            };
            title.Title = title.ParsedTitleOrFolder();
            return title;
        }

        public override string ToString() => $"{DisplayTitle} ({Year?.ToString() ?? "?"}) [{Type}]";
    }
}
