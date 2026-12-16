namespace ShowStasher.Viewer.Models
{
    /// <summary>One media file belonging to a LibraryTitle (movie file or episode).</summary>
    public class EpisodeFile
    {
        public string FilePath { get; set; } = string.Empty;
        public string FileName { get; set; } = string.Empty;
        public int? Season { get; set; }
        public int? Episode { get; set; }

        /// <summary>TMDb episode title when known, else the cleaned file-name label.</summary>
        public string EpisodeTitle { get; set; } = string.Empty;

        /// <summary>Resolution tag from the file name ("4K", "1080p", ...), empty if unknown.</summary>
        public string ResolutionLabel { get; set; } = string.Empty;

        public bool Has4K => string.Equals(ResolutionLabel, "4K", StringComparison.OrdinalIgnoreCase);

        /// <summary>Finished-watching flag (set from WatchedHistory when listing episodes).</summary>
        public bool IsWatched { get; set; }

        public string SeasonEpisodeLabel =>
            Season.HasValue && Episode.HasValue ? $"S{Season:00}E{Episode:00}" :
            Episode.HasValue ? $"E{Episode}" : string.Empty;

        public string DisplayTitle =>
            !string.IsNullOrWhiteSpace(EpisodeTitle) ? EpisodeTitle : FileName;
    }
}
