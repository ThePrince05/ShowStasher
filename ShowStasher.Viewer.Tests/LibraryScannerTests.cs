using ShowStasher.Viewer.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace ShowStasher.Viewer.Tests
{
    public class LibraryScannerTests : IDisposable
    {
        private readonly string _root;

        public LibraryScannerTests()
        {
            _root = Path.Combine(Path.GetTempPath(), "ShowStasherViewerTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
        }

        public void Dispose()
        {
            try { Directory.Delete(_root, recursive: true); } catch { }
        }

        private string Touch(params string[] parts)
        {
            string path = Path.Combine(new[] { _root }.Concat(parts).ToArray());
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, string.Empty);
            return path;
        }

        [Fact]
        public async Task Scan_FindsMovieAndSeriesTitles_InOrganiserLayout()
        {
            string movies = Path.Combine(_root, "Movies");
            string tv = Path.Combine(_root, "TV Series");

            Touch("Movies", "I", "Inception (2010)", "Inception.mkv");
            Touch("Movies", "1 - 1000", "1917 (2019)", "1917.2019.mkv");
            Touch("TV Series", "B", "Breaking Bad", "Season 1", "01 - Pilot.mkv");
            Touch("TV Series", "B", "Breaking Bad", "Season 1", "02 - Cat's in the Bag.mkv");
            Touch("TV Series", "B", "Breaking Bad", "Season 2", "01 - Seven Thirty-Seven.mkv");
            Touch("TV Series", "1 - 1000", "1883", "Season 1", "01 - 1883.mkv");
            // Non-video noise must be ignored.
            Touch("Movies", "I", "Inception (2010)", "poster.jpg");
            Touch("Movies", "I", "Inception (2010)", "notes.txt");

            var scanner = new LibraryScanner((_, _) => { });
            var titles = await scanner.ScanAsync(movies, tv);

            Assert.Equal(4, titles.Count);

            var inception = titles.Single(t => t.Type == "Movie" && t.ParsedTitle == "Inception");
            Assert.Equal(2010, inception.Year);
            Assert.Single(inception.SeasonsOnDisk.Count == 0 ? new[] { 1 } : Array.Empty<int>());

            var y1917 = titles.Single(t => t.LookupKey == "1917");
            Assert.Equal(2019, y1917.Year);

            var breakingBad = titles.Single(t => t.Type == "Series" && t.ParsedTitle == "Breaking Bad");
            Assert.Equal(3, breakingBad.FileCount);
            Assert.Equal(new[] { 1, 2 }, breakingBad.SeasonsOnDisk);

            var episodes = await scanner.EnumerateEpisodesAsync(breakingBad);
            Assert.Equal(3, episodes.Count);
            Assert.Equal("Pilot", episodes[0].EpisodeTitle);
            Assert.Equal(1, episodes[0].Season);
            Assert.Equal(1, episodes[0].Episode);
            Assert.Equal("Cat's in the Bag", episodes[1].EpisodeTitle);
            Assert.Equal(2, episodes[2].Season);
        }

        [Fact]
        public async Task Scan_MissingRoots_ReturnsEmpty()
        {
            var scanner = new LibraryScanner((_, _) => { });
            var titles = await scanner.ScanAsync(
                Path.Combine(_root, "does-not-exist-movies"),
                Path.Combine(_root, "does-not-exist-tv"));
            Assert.Empty(titles);
        }

        [Fact]
        public async Task Scan_DetectsFormatHintFromFolderNameThenFallsBackToFileName()
        {
            string movies = Path.Combine(_root, "Movies");
            string tv = Path.Combine(_root, "TV Series");

            Touch("Movies", "A", "Avatar (2009) (Animated)", "Avatar.mkv");
            Touch("Movies", "B", "Bolt (2008) (Live-Action)", "Bolt.mkv");
            Touch("Movies", "F", "Frozen (2013)", "Frozen.2013.Animated.1080p.mkv");
            Touch("TV Series", "A", "Avatar The Last Airbender (Animated)", "Season 1", "01 - The Boy in the Iceberg.mkv");

            var scanner = new LibraryScanner((_, _) => { });
            var titles = await scanner.ScanAsync(movies, tv);

            Assert.Equal("animated", titles.Single(t => t.FolderPath.Contains(@"\A\Avatar (2009)")).FormatHint);
            Assert.Equal("live-action", titles.Single(t => t.FolderPath.Contains(@"\B\Bolt")).FormatHint);
            Assert.Equal("animated", titles.Single(t => t.FolderPath.Contains(@"\F\Frozen")).FormatHint);
            Assert.Equal("animated", titles.Single(t => t.Type == "Series" && t.FolderPath.Contains("Airbender")).FormatHint);
        }
    }
}
