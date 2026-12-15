using ShowStasher.Viewer.Models;
using ShowStasher.Viewer.MVVM.ViewModels;
using ShowStasher.Viewer.Services;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Xunit;

namespace ShowStasher.Viewer.Tests
{
    public class FilterExpansionTests
    {
        [Theory]
        [InlineData(new[] { "Animation" }, "ja", new[] { "JP" }, true)]
        [InlineData(new[] { "Animation" }, "en", new[] { "US" }, false)]
        [InlineData(new[] { "Animation" }, "", new[] { "JP" }, true)]
        [InlineData(new[] { "Animation", "Action" }, "ja", new string[0], true)]
        [InlineData(new[] { "Drama" }, "ja", new[] { "JP" }, false)]
        [InlineData(new[] { "Animation" }, "ko", new[] { "KR" }, false)]
        [InlineData(new string[0], "ja", new[] { "JP" }, false)]
        public void ComputeIsAnime_RequiresAnimationPlusJapanese(string[] genres, string language, string[] countries, bool expected)
        {
            Assert.Equal(expected, LibraryTitle.ComputeIsAnime(genres, language, countries));
        }

        [Theory]
        [InlineData("Any rating", null)]
        [InlineData("80% +", 80)]
        [InlineData("70% +", 70)]
        [InlineData("50% +", 50)]
        [InlineData("", null)]
        public void ParseMinRating_ExtractsThreshold(string filter, int? expected)
        {
            Assert.Equal(expected, BrowseViewModel.ParseMinRating(filter));
        }

        [Theory]
        [InlineData(2024, "2020s", true)]
        [InlineData(2024, "2010s", false)]
        [InlineData(1999, "1990s", true)]
        [InlineData(1975, "Before 1980", true)]
        [InlineData(1985, "Before 1980", false)]
        [InlineData(1985, "1980s", true)]
        [InlineData(null, "Any year", true)]
        [InlineData(null, "2020s", false)]
        public void YearMatches_DecadeBuckets(int? year, string filter, bool expected)
        {
            Assert.Equal(expected, BrowseViewModel.YearMatches(year, filter));
        }

        private static LibraryTitle Movie(string folder, string title, int? tmdbId, int? rating,
            List<string>? keywords = null, List<CastMember>? cast = null)
        {
            return new LibraryTitle
            {
                FolderPath = folder,
                RootPath = @"E:\Movies",
                Type = "Movie",
                Title = title,
                ParsedTitle = title,
                FolderTitle = title,
                TmdbId = tmdbId,
                Rating = rating,
                Keywords = keywords ?? new List<string>(),
                Cast = cast ?? new List<CastMember>(),
            };
        }

        [Fact]
        public async Task MoreLikeThis_LayersRecommendationsThenKeywordsThenCast()
        {
            var current = Movie(@"E:\Movies\A\Current (2020)", "Current", 1, 90,
                keywords: new List<string> { "time travel" },
                cast: new List<CastMember> { new() { Name = "Keanu Reeves" } });

            var viaRecommendation = Movie(@"E:\Movies\B\Beta (2021)", "Beta", 2, 70);
            var viaKeyword = Movie(@"E:\Movies\G\Gamma (2022)", "Gamma", 3, 80,
                keywords: new List<string> { "Time Travel", "robot" });
            var viaCast = Movie(@"E:\Movies\D\Delta (2023)", "Delta", 4, 85,
                cast: new List<CastMember> { new() { Name = "Keanu Reeves (John Wick)" } });
            var unrelated = Movie(@"E:\Movies\U\Unrelated (2024)", "Unrelated", 5, 95,
                keywords: new List<string> { "cooking" });

            var detail = new TmdbDetail
            {
                TmdbId = 1,
                MediaType = "movie",
                Title = "Current",
                Keywords = new List<string> { "time travel" },
                Cast = new List<CastMember> { new() { Name = "Keanu Reeves" } },
                Recommendations = new List<TmdbCandidate>
                {
                    new() { Id = 2, MediaType = "movie", Title = "Beta", Year = 2021 },
                },
            };

            var library = new List<LibraryTitle> { current, viaRecommendation, viaKeyword, viaCast, unrelated };
            var service = new RecommendationService(null!, null!, (_, _) => { });

            var results = await service.GetMoreLikeThisAsync(current, detail, library);

            Assert.Equal(3, results.Count);
            Assert.Same(viaRecommendation, results[0]);
            Assert.Contains(viaKeyword, results);
            Assert.Contains(viaCast, results);
            Assert.DoesNotContain(unrelated, results);
            Assert.DoesNotContain(current, results);
        }

        [Fact]
        public void NormalizePersonName_StripsCharacterSuffix()
        {
            Assert.Equal("keanu reeves", RecommendationService.NormalizePersonName("Keanu Reeves (John Wick)"));
            Assert.Equal("keanu reeves", RecommendationService.NormalizePersonName("  Keanu Reeves "));
        }
    }
}
