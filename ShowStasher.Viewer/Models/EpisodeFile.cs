using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace ShowStasher.Viewer.Models
{
    /// <summary>One media file belonging to a LibraryTitle (movie file or episode).</summary>
    public class EpisodeFile : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        private bool _isWatched;

        public string FilePath { get; set; } = string.Empty;
        public string FileName { get; set; } = string.Empty;
        public int? Season { get; set; }
        public int? Episode { get; set; }

        /// <summary>TMDb episode title when known, else the cleaned file-name label.</summary>
        public string EpisodeTitle { get; set; } = string.Empty;

        /// <summary>Resolution tag from the file name ("4K", "1080p", ...), empty if unknown.</summary>
        public string ResolutionLabel { get; set; } = string.Empty;

        public bool Has4K => string.Equals(ResolutionLabel, "4K", StringComparison.OrdinalIgnoreCase);

        /// <summary>Manually marked-watched flag (persisted in WatchedHistory).</summary>
        public bool IsWatched
        {
            get => _isWatched;
            set
            {
                if (_isWatched == value) return;
                _isWatched = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(WatchedButtonText));
            }
        }

        public string WatchedButtonText => IsWatched ? "✓ Watched" : "Mark watched";

        public string SeasonEpisodeLabel =>
            Season.HasValue && Episode.HasValue ? $"S{Season:00}E{Episode:00}" :
            Episode.HasValue ? $"E{Episode}" : string.Empty;

        public string DisplayTitle =>
            !string.IsNullOrWhiteSpace(EpisodeTitle) ? EpisodeTitle : FileName;

        private void OnPropertyChanged([CallerMemberName] string? name = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
