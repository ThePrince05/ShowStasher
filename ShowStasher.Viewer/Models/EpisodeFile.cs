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

        public string SeasonEpisodeLabel =>
            Season.HasValue && Episode.HasValue ? $"S{Season:00}E{Episode:00}" :
            Episode.HasValue ? $"E{Episode}" : string.Empty;

        public string DisplayTitle =>
            !string.IsNullOrWhiteSpace(EpisodeTitle) ? EpisodeTitle : FileName;
    }
}
