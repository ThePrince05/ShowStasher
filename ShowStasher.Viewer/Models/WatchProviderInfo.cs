using System.Collections.Generic;
using System.Linq;

namespace ShowStasher.Viewer.Models
{
    /// <summary>One TMDb /watch/providers entry (Netflix, Prime Video, ...).</summary>
    public class WatchProvider
    {
        public int ProviderId { get; set; }
        public string Name { get; set; } = string.Empty;
        public string? LogoPath { get; set; }

        public string LogoUrl =>
            string.IsNullOrWhiteSpace(LogoPath) ? string.Empty : $"https://image.tmdb.org/t/p/w92{LogoPath}";
    }

    /// <summary>
    /// Streaming/rental/buy availability for one title in one region (TMDb
    /// watch/providers, region ZA by default - JustWatch-style "where to watch").
    /// </summary>
    public class WatchProviderInfo
    {
        public string Link { get; set; } = string.Empty;
        public List<WatchProvider> Flatrate { get; set; } = new();
        public List<WatchProvider> Free { get; set; } = new();
        public List<WatchProvider> Ads { get; set; } = new();
        public List<WatchProvider> Rent { get; set; } = new();
        public List<WatchProvider> Buy { get; set; } = new();

        public bool HasAny =>
            Flatrate.Count + Free.Count + Ads.Count + Rent.Count + Buy.Count > 0;

        /// <summary>Subscription/free/ad-supported services as one de-duplicated list.</summary>
        public List<WatchProvider> StreamProviders
        {
            get
            {
                var seen = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
                var list = new List<WatchProvider>();
                foreach (var provider in Flatrate.Concat(Free).Concat(Ads))
                {
                    if (!seen.Add(provider.Name)) continue;
                    list.Add(provider);
                }
                return list;
            }
        }

        /// <summary>Names of providers in one category, de-duplicated, in order.</summary>
        private static string JoinNames(IEnumerable<WatchProvider> providers)
        {
            var seen = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
            var names = new List<string>();
            foreach (var provider in providers)
            {
                if (string.IsNullOrWhiteSpace(provider?.Name) || !seen.Add(provider.Name)) continue;
                names.Add(provider.Name);
            }
            return string.Join(", ", names);
        }

        /// <summary>
        /// Human summary for the Detail page / hero, e.g.
        /// "Stream: Netflix, Showmax  •  Rent: Apple TV". Free and ad-supported
        /// services share the "Free" bucket so the line stays short.
        /// </summary>
        public string SummaryText
        {
            get
            {
                var parts = new List<string>();
                void Add(string label, IEnumerable<WatchProvider> providers)
                {
                    string names = JoinNames(providers);
                    if (names.Length > 0) parts.Add($"{label}: {names}");
                }
                Add("Stream", Flatrate);
                Add("Free", Free.Concat(Ads));
                Add("Rent", Rent);
                Add("Buy", Buy);
                return string.Join("  •  ", parts);
            }
        }
    }
}
