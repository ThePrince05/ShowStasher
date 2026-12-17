using System;
using System.Collections.Generic;

namespace ShowStasher.Viewer.Models
{
    /// <summary>One rail on the What's Hot page (Trending, Hot anime, ...).</summary>
    public class HotFeedSection
    {
        public string Key { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string Subtitle { get; set; } = string.Empty;
        public List<TmdbCandidate> Items { get; set; } = new();
    }

    /// <summary>Snapshot of online trending/discovery rails, cached in ApiCache.</summary>
    public class HotFeedSnapshot
    {
        public DateTime FetchedAt { get; set; }
        public List<HotFeedSection> Sections { get; set; } = new();
    }
}
