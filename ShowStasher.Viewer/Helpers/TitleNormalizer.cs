using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace ShowStasher.Viewer.Helpers
{
    /// <summary>
    /// The one place that turns a title into a lookup key. Extracted from the organiser's
    /// TMDbService/SqliteDbService, which each carried a private copy of this regex.
    /// Keeping a single implementation matters: the shared DB cache and the recommendation
    /// index are both keyed by it.
    /// </summary>
    public static class TitleNormalizer
    {
        public static string Normalize(string? title)
        {
            if (string.IsNullOrWhiteSpace(title)) return string.Empty;
            var normalized = Regex.Replace(title.ToLowerInvariant(), @"[^\w\s]", "").Trim();
            normalized = Regex.Replace(normalized, @"\s+", " ");
            return normalized;
        }

        /// <summary>Alternate keys worth trying when matching (drops a leading "the").</summary>
        public static IEnumerable<string> Variants(string? title)
        {
            var key = Normalize(title);
            if (key.Length == 0) yield break;
            yield return key;
            if (key.StartsWith("the "))
                yield return key.Substring(4);
        }

        public static bool KeysMatch(string? a, string? b) =>
            Normalize(a).Length > 0 && Normalize(a) == Normalize(b);
    }
}
