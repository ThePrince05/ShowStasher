using System.Collections.Generic;

namespace ShowStasher.Viewer.Models
{
    /// <summary>Full TMDb detail for one movie/tv id (cached as JSON in DetailCache).</summary>
    public class TmdbDetail
    {
        public int TmdbId { get; set; }
        public string MediaType { get; set; } = string.Empty; // "movie" | "tv"
        public string Title { get; set; } = string.Empty;
        public string Overview { get; set; } = string.Empty;
        public string? PosterPath { get; set; }
        public string? BackdropPath { get; set; }
        public int? Year { get; set; }
        public int? Rating { get; set; } // 0-100 (vote_average * 10, same as organiser)
        public string Pg { get; set; } = string.Empty; // South-African rating, see TmdbClient
        public List<string> Genres { get; set; } = new();
        public int? RuntimeMinutes { get; set; }
        public int? NumberOfSeasons { get; set; }
        public int? NumberOfEpisodes { get; set; }
        public string? TrailerYouTubeKey { get; set; }
        public List<CastMember> Cast { get; set; } = new();

        /// <summary>Similar + recommended TMDb ids/titles (NOT filtered to owned yet).</summary>
        public List<TmdbCandidate> Recommendations { get; set; } = new();

        public string PosterUrl =>
            string.IsNullOrWhiteSpace(PosterPath) ? string.Empty : $"https://image.tmdb.org/t/p/w500{PosterPath}";

        public string BackdropUrl =>
            string.IsNullOrWhiteSpace(BackdropPath) ? string.Empty : $"https://image.tmdb.org/t/p/w780{BackdropPath}";

        public string TrailerUrl =>
            string.IsNullOrWhiteSpace(TrailerYouTubeKey)
                ? string.Empty
                : $"https://www.youtube.com/embed/{TrailerYouTubeKey}?autoplay=1&rel=0";
    }
}
