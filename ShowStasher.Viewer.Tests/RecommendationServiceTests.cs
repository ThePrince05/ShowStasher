using ShowStasher.Viewer.Models;
using ShowStasher.Viewer.Services;
using System.Collections.Generic;
using Xunit;

namespace ShowStasher.Viewer.Tests
{
    public class RecommendationServiceTests
    {
        private static LibraryTitle Movie(string folder, string title, int? year, int? tmdbId) => new()
        {
            FolderPath = folder,
            RootPath = @"E:\Movies",
            Type = "Movie",
            Title = title,
            ParsedTitle = title,
            FolderTitle = title,
            Year = year,
            TmdbId = tmdbId,
        };

        private static LibraryTitle Series(string folder, string title, int? year, int? tmdbId) => new()
        {
            FolderPath = folder,
            RootPath = @"E:\TV Series",
            Type = "Series",
            Title = title,
            ParsedTitle = title,
            FolderTitle = title,
            Year = year,
            TmdbId = tmdbId,
        };

        private static List<LibraryTitle> Library() => new()
        {
            Movie(@"E:\Movies\I\Inception (2010)", "Inception", 2010, 27205),
            Movie(@"E:\Movies\D\Dune (2021)", "Dune", 2021, null),
            Series(@"E:\TV Series\B\Breaking Bad", "Breaking Bad", 2008, 1396),
        };

        [Fact]
        public void FilterOwned_KeepsTmdbIdMatches()
        {
            var candidates = new[]
            {
                new TmdbCandidate { Id = 27205, MediaType = "movie", Title = "Inception", Year = 2010 },
            };
            var owned = RecommendationService.FilterOwned(candidates, Library());
            Assert.Single(owned);
            Assert.Equal("Inception", owned[0].DisplayTitle);
        }

        [Fact]
        public void FilterOwned_KeepsTitleAndYearMatches_WhenTmdbIdUnknown()
        {
            var candidates = new[]
            {
                new TmdbCandidate { Id = 438631, MediaType = "movie", Title = "Dune", Year = 2021 },
            };
            var owned = RecommendationService.FilterOwned(candidates, Library());
            Assert.Single(owned);
            Assert.Equal(@"E:\Movies\D\Dune (2021)", owned[0].FolderPath);
        }

        [Fact]
        public void FilterOwned_DropsTitlesNotOnDisk()
        {
            var candidates = new[]
            {
                new TmdbCandidate { Id = 999999, MediaType = "movie", Title = "Some Film I Do Not Own", Year = 2024 },
                new TmdbCandidate { Id = 1396, MediaType = "tv", Title = "Breaking Bad", Year = 2008 },
            };
            var owned = RecommendationService.FilterOwned(candidates, Library());
            Assert.Single(owned);
            Assert.Equal("Breaking Bad", owned[0].DisplayTitle);
        }

        [Fact]
        public void FilterOwned_ExcludesSelfAndDeduplicates()
        {
            var candidates = new[]
            {
                new TmdbCandidate { Id = 27205, MediaType = "movie", Title = "Inception", Year = 2010 },
                new TmdbCandidate { Id = 438631, MediaType = "movie", Title = "Dune", Year = 2021 },
                new TmdbCandidate { Id = 438631, MediaType = "movie", Title = "Dune", Year = 2021 },
            };
            var owned = RecommendationService.FilterOwned(candidates, Library(), excludeFolder: @"E:\Movies\I\Inception (2010)");
            Assert.Single(owned);
            Assert.Equal("Dune", owned[0].DisplayTitle);
        }

        [Fact]
        public void FilterNotOwned_KeepsOnlyCandidatesWithNoLibraryMatch()
        {
            var candidates = new[]
            {
                new TmdbCandidate { Id = 27205, MediaType = "movie", Title = "Inception", Year = 2010 },
                new TmdbCandidate { Id = 999999, MediaType = "movie", Title = "Some Film I Do Not Own", Year = 2024 },
                new TmdbCandidate { Id = 999999, MediaType = "movie", Title = "Some Film I Do Not Own", Year = 2024 },
                new TmdbCandidate { Id = 438631, MediaType = "movie", Title = "Dune", Year = 2021 },
            };
            var notOwned = RecommendationService.FilterNotOwned(candidates, Library());
            Assert.Single(notOwned);
            Assert.Equal("Some Film I Do Not Own", notOwned[0].Title);
        }

        [Fact]
        public void FilterNotOwned_TypeMismatchCountsAsNotOwned()
        {
            var candidates = new[]
            {
                new TmdbCandidate { Id = 555, MediaType = "movie", Title = "Breaking Bad", Year = 2008 },
            };
            var notOwned = RecommendationService.FilterNotOwned(candidates, Library());
            Assert.Single(notOwned);
        }

        [Fact]
        public void FilterOwned_DoesNotMatchMovieCandidateToSeriesFolder()
        {
            var candidates = new[]
            {
                new TmdbCandidate { Id = 555, MediaType = "movie", Title = "Breaking Bad", Year = 2008 },
            };
            // No movie titled Breaking Bad with that id exists in the library; the
            // series folder must not be recommended as a movie.
            var owned = RecommendationService.FilterOwned(candidates, Library());
            Assert.Empty(owned);
        }
    }
}
