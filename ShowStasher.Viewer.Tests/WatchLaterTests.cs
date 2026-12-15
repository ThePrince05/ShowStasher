using ShowStasher.Viewer.Models;
using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace ShowStasher.Viewer.Tests
{
    public class WatchLaterTests
    {
        private static LibraryTitle OwnedMovie() => new()
        {
            FolderPath = @"E:\Movies\I\Inception (2010)",
            Type = "Movie",
            Title = "Inception",
            ParsedTitle = "Inception",
            FolderTitle = "Inception (2010)",
            Year = 2010,
            TmdbId = 27205,
        };

        private static LibraryTitle CandidateMovie() => new()
        {
            FolderPath = string.Empty,
            Type = "Movie",
            Title = "Avengers: Doomsday",
            ParsedTitle = "Avengers: Doomsday",
            FolderTitle = "Avengers: Doomsday",
            Year = 2026,
            TmdbId = 999,
            IsOnDisk = false,
        };

        [Fact]
        public void KeyForTitle_OwnedUsesFolderPath_CandidateUsesTmdbId()
        {
            Assert.Equal("path:E:\\Movies\\I\\Inception (2010)", WatchLaterItem.KeyForTitle(OwnedMovie()));
            Assert.Equal("tmdb:movie:999", WatchLaterItem.KeyForTitle(CandidateMovie()));
        }

        [Fact]
        public void FromTitle_RoundTripsKeyAndMetadata()
        {
            var now = new DateTime(2026, 12, 15, 10, 30, 0, DateTimeKind.Utc);
            var item = WatchLaterItem.FromTitle(CandidateMovie(), now);
            Assert.Equal("tmdb:movie:999", item.Key);
            Assert.Equal(string.Empty, item.FolderPath);
            Assert.Equal(999, item.TmdbId);
            Assert.Equal("movie", item.MediaType);
            Assert.Equal(now, item.AddedAt);
        }

        [Fact]
        public void Resolver_PrefersLiveLibraryTitle_ByFolderThenTmdbId()
        {
            var library = new List<LibraryTitle> { OwnedMovie() };
            var entries = new List<WatchLaterItem>
            {
                WatchLaterItem.FromTitle(OwnedMovie(), DateTime.UnixEpoch),
                new WatchLaterItem
                {
                    Key = "path:E:\\Movies\\GONE\\Gone (2000)",
                    FolderPath = @"E:\Movies\GONE\Gone (2000)",
                    TmdbId = 27205,
                    MediaType = "movie",
                    Title = "Gone",
                    Type = "Movie",
                },
            };

            var resolved = WatchLaterResolver.Resolve(entries, library);

            Assert.Equal(2, resolved.Count);
            Assert.Same(library[0], resolved[0].Title);
            // Second entry's folder is gone, but its TMDb id resolves to the live title.
            Assert.Same(library[0], resolved[1].Title);
            Assert.Equal(entries[1].Key, resolved[1].Key);
        }

        [Fact]
        public void Resolver_SynthesizesCandidateAsNotOnDisk()
        {
            var entry = WatchLaterItem.FromTitle(CandidateMovie(), DateTime.UnixEpoch);
            var resolved = WatchLaterResolver.Resolve(new List<WatchLaterItem> { entry }, new List<LibraryTitle>());

            Assert.Single(resolved);
            Assert.False(resolved[0].Title.IsOnDisk);
            Assert.Equal(999, resolved[0].Title.TmdbId);
            Assert.Equal("tmdb:movie:999", resolved[0].Key);
        }

        [Fact]
        public void Resolver_SynthesizesMissingFolderAsNotOnDisk()
        {
            var entry = new WatchLaterItem
            {
                Key = WatchLaterItem.KeyForOwned(Path.Combine(Path.GetTempPath(), "definitely-missing-" + Guid.NewGuid().ToString("N"))),
                FolderPath = Path.Combine(Path.GetTempPath(), "definitely-missing-" + Guid.NewGuid().ToString("N")),
                Title = "Moved Away",
                Type = "Movie",
            };

            var resolved = WatchLaterResolver.Resolve(new List<WatchLaterItem> { entry }, new List<LibraryTitle>());

            Assert.Single(resolved);
            Assert.False(resolved[0].Title.IsOnDisk);
        }
    }
}
