using System.Collections.Generic;

namespace ShowStasher.Viewer.Models
{
    /// <summary>A TMDb search / trending / similar hit, before it is matched to a folder.</summary>
    public class TmdbCandidate
    {
        public int Id { get; set; }
        public string MediaType { get; set; } = string.Empty; // "movie" | "tv"
        public string Title { get; set; } = string.Empty;
        public int? Year { get; set; }
        public string? PosterPath { get; set; }
        public string? BackdropPath { get; set; }
        public string Overview { get; set; } = string.Empty;
        public double VoteAverage { get; set; }
        public double Popularity { get; set; }
        public double MatchScore { get; set; }

        /// <summary>TMDb genre ids from search results (16 = Animation for both movie and tv).</summary>
        public List<int> GenreIds { get; set; } = new();
        public string OriginalLanguage { get; set; } = string.Empty;

        public const int AnimationGenreId = 16;
        public bool HasGenreInfo => GenreIds != null && GenreIds.Count > 0;
        /// <summary>True only when genre ids are known AND include Animation.</summary>
        public bool IsAnimation => HasGenreInfo && GenreIds.Contains(AnimationGenreId);

        public string PosterUrl =>
            string.IsNullOrWhiteSpace(PosterPath) ? string.Empty : $"https://image.tmdb.org/t/p/w185{PosterPath}";

        public string BackdropUrl =>
            string.IsNullOrWhiteSpace(BackdropPath) ? string.Empty : $"https://image.tmdb.org/t/p/w780{BackdropPath}";

        public string DisplayTitle => Year.HasValue ? $"{Title.Trim()} ({Year})" : Title.Trim();
        public string TypeLabel => MediaType == "tv" ? "TV Series" : "Movie";
    }
}
