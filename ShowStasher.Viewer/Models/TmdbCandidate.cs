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
        public string Overview { get; set; } = string.Empty;
        public double VoteAverage { get; set; }
        public double Popularity { get; set; }
        public double MatchScore { get; set; }

        public string PosterUrl =>
            string.IsNullOrWhiteSpace(PosterPath) ? string.Empty : $"https://image.tmdb.org/t/p/w185{PosterPath}";

        public string DisplayTitle => Year.HasValue ? $"{Title.Trim()} ({Year})" : Title.Trim();
        public string TypeLabel => MediaType == "tv" ? "TV Series" : "Movie";
    }
}
