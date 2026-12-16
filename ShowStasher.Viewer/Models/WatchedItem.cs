using System;

namespace ShowStasher.Viewer.Models
{
    /// <summary>One finished-watch record (movie file or episode file), from MPC-HC tracking.</summary>
    public class WatchedItem
    {
        public string FolderPath { get; set; } = string.Empty;
        public string FilePath { get; set; } = string.Empty;
        public int? TmdbId { get; set; }
        public string MediaType { get; set; } = string.Empty; // "movie" | "tv"
        public string Title { get; set; } = string.Empty;
        public string Type { get; set; } = string.Empty; // "Movie" | "Series"
        public int? Season { get; set; }
        public int? Episode { get; set; }
        public DateTime FinishedAt { get; set; }
        public int? DurationSeconds { get; set; }
        public int? WatchedSeconds { get; set; }
    }
}
