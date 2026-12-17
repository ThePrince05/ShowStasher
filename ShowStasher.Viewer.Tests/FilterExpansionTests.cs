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

        [Fact]
        public void GetTitlesFeaturing_MatchesMoviesAndSeriesByIdWithoutNameCollisions()
        {
            var matrix = Movie(@"E:\Movies\M\The Matrix (1999)", "The Matrix", 603, null);
            matrix.Year = 1999;
            matrix.Cast = new List<CastMember> { new() { TmdbPersonId = 6384, Name = "Keanu Reeves", Character = "Neo" } };

            var series = new LibraryTitle
            {
                FolderPath = @"E:\TV Series\A\Andor",
                RootPath = @"E:\TV Series",
                Type = "Series",
                Title = "Andor",
                ParsedTitle = "Andor",
                FolderTitle = "Andor",
                Year = 2022,
                Cast = new List<CastMember> { new() { TmdbPersonId = 6384, Name = "Keanu Reeves" } },
            };

            var legacy = Movie(@"E:\Movies\L\Legacy (2005)", "Legacy", 700, null);
            legacy.Year = 2005;
            legacy.Cast = new List<CastMember> { new() { TmdbPersonId = 0, Name = "Keanu Reeves (as Himself)" } };

            // Different known TMDb id with the same display name must NOT match
            // by name - ids win whenever both are known.
            var collision = Movie(@"E:\Movies\C\Collision (2010)", "Collision", 701, null);
            collision.Cast = new List<CastMember> { new() { TmdbPersonId = 9999, Name = "Keanu Reeves" } };

            var library = new List<LibraryTitle> { matrix, series, legacy, collision };
            var person = new CastMember { TmdbPersonId = 6384, Name = "Keanu Reeves" };

            var matches = RecommendationService.GetTitlesFeaturing(person, library);

            Assert.Equal(3, matches.Count);
            Assert.Contains(matrix, matches);
            Assert.Contains(series, matches);
            Assert.Contains(legacy, matches);
            Assert.DoesNotContain(collision, matches);
            Assert.True(RecommendationService.SamePerson(person, legacy.Cast[0]));
            Assert.False(RecommendationService.SamePerson(person, collision.Cast[0]));
        }

        [Fact]
        public void GetTitlesFeaturing_ExcludesSourceFolderAndSortsNewestFirst()
        {
            var older = Movie(@"E:\Movies\O\Older (1999)", "Older", 1, null);
            older.Year = 1999;
            older.Cast = new List<CastMember> { new() { TmdbPersonId = 5, Name = "Person" } };
            var newer = Movie(@"E:\Movies\N\Newer (2024)", "Newer", 2, null);
            newer.Year = 2024;
            newer.Cast = new List<CastMember> { new() { TmdbPersonId = 5, Name = "Person" } };

            var matches = RecommendationService.GetTitlesFeaturing(
                new CastMember { TmdbPersonId = 5, Name = "Person" },
                new List<LibraryTitle> { older, newer },
                excludeFolder: older.FolderPath);

            Assert.Single(matches);
            Assert.Same(newer, matches[0]);
        }

        [Fact]
        public async Task MoreLikeThis_PutsCastCrossTypeBeforeKeywords_AndDoesNotStopOnDuplicateCast()
        {
            var current = Movie(@"E:\Movies\C\Current (2020)", "Current", 1, 80,
                keywords: new List<string> { "space" },
                cast: new List<CastMember> { new() { TmdbPersonId = 10, Name = "Actor A" } });
            current.Year = 2020;
            var rec = Movie(@"E:\Movies\R\Rec (2021)", "Rec", 2, 90,
                cast: new List<CastMember> { new() { TmdbPersonId = 10, Name = "Actor A" } });
            rec.Year = 2021;
            var castSeries = new LibraryTitle
            {
                FolderPath = @"E:\TV Series\C\Cast Series",
                RootPath = @"E:\TV Series",
                Type = "Series",
                Title = "Cast Series",
                ParsedTitle = "Cast Series",
                FolderTitle = "Cast Series",
                Year = 2022,
                Rating = 80,
                Cast = new List<CastMember> { new() { TmdbPersonId = 10, Name = "Actor A" } },
            };
            var keywordMovie = Movie(@"E:\Movies\K\Keyword Movie (2023)", "Keyword Movie", 3, 95,
                keywords: new List<string> { "space" });
            keywordMovie.Year = 2023;
            var keywordSeries = new LibraryTitle
            {
                FolderPath = @"E:\TV Series\K\Keyword Series",
                RootPath = @"E:\TV Series",
                Type = "Series",
                Title = "Keyword Series",
                ParsedTitle = "Keyword Series",
                FolderTitle = "Keyword Series",
                Year = 2023,
                Keywords = new List<string> { "space" },
            };

            var detail = new TmdbDetail
            {
                TmdbId = 1,
                MediaType = "movie",
                Title = "Current",
                Keywords = new List<string> { "space" },
                Cast = new List<CastMember> { new() { TmdbPersonId = 10, Name = "Actor A" } },
                Recommendations = new List<TmdbCandidate>
                {
                    new() { Id = 2, MediaType = "movie", Title = "Rec", Year = 2021 },
                },
            };
            var library = new List<LibraryTitle> { current, rec, castSeries, keywordMovie, keywordSeries };
            var service = new RecommendationService(null!, null!, (_, _) => { });

            var results = await service.GetMoreLikeThisAsync(current, detail, library);

            Assert.Equal(3, results.Count);
            Assert.Same(rec, results[0]);          // TMDb recommendation layer
            Assert.Same(castSeries, results[1]);   // cast layer continues past duplicate rec
            Assert.Same(keywordMovie, results[2]); // keyword layer is same-type only (movie)
            Assert.DoesNotContain(keywordSeries, results);
            Assert.DoesNotContain(current, results);
        }

        [Fact]
        public async Task MoreLikeThis_CapsAt18OwnedTitles()
        {
            var current = Movie(@"E:\Movies\C\Current (2020)", "Current", 1, 80,
                cast: new List<CastMember> { new() { TmdbPersonId = 10, Name = "Actor A" } });
            var library = new List<LibraryTitle> { current };
            for (int i = 0; i < 25; i++)
            {
                var t = Movie($@"E:\Movies\X\Title {i} (2021)", $"Title {i}", 100 + i, null,
                    cast: new List<CastMember> { new() { TmdbPersonId = 10, Name = "Actor A" } });
                library.Add(t);
            }
            var detail = new TmdbDetail
            {
                TmdbId = 1,
                MediaType = "movie",
                Title = "Current",
                Cast = new List<CastMember> { new() { TmdbPersonId = 10, Name = "Actor A" } },
            };
            var service = new RecommendationService(null!, null!, (_, _) => { });

            var results = await service.GetMoreLikeThisAsync(current, detail, library);

            Assert.Equal(18, results.Count);
            Assert.DoesNotContain(current, results);
        }

        [Fact]
        public void MatchesSearch_CoversCastPgKeywordsAndScopes()
        {
            var title = Movie(@"E:\Movies\M\The Matrix (1999)", "The Matrix", 603, 82,
                keywords: new List<string> { "dystopia", "simulation" },
                cast: new List<CastMember> { new() { Name = "Keanu Reeves", Character = "Neo" } });
            title.Year = 1999;
            title.Pg = "16";
            title.Genres = new List<string> { "Action", "Science Fiction" };
            title.OriginalLanguage = "en";
            title.ResolutionLabel = "4K";
            title.RuntimeMinutes = 136;

            Assert.True(BrowseViewModel.MatchesSearch(title, "Matrix"));
            Assert.True(BrowseViewModel.MatchesSearch(title, "Reeves"));
            Assert.True(BrowseViewModel.MatchesSearch(title, "dystopia"));
            Assert.True(BrowseViewModel.MatchesSearch(title, "1999"));
            Assert.True(BrowseViewModel.MatchesSearch(title, "4K"));
            Assert.True(BrowseViewModel.MatchesSearch(title, "16"));
            Assert.True(BrowseViewModel.MatchesSearch(title, "Keanu", "Cast"));
            Assert.False(BrowseViewModel.MatchesSearch(title, "Matrix", "Cast"));
            Assert.False(BrowseViewModel.MatchesSearch(title, "Drama", "Genre"));
            Assert.True(BrowseViewModel.MatchesSearch(title, "Action", "Genre"));
            Assert.True(BrowseViewModel.MatchesSearch(title, "16", "PG rating"));
            Assert.True(BrowseViewModel.MatchesSearch(title, "simulation", "Keywords"));
            Assert.False(BrowseViewModel.MatchesSearch(title, "simulation", "Title"));
            Assert.False(BrowseViewModel.MatchesSearch(title, "Dune", "Everything"));
            Assert.True(BrowseViewModel.MatchesSearch(title, "  "));
        }

        [Theory]
        [InlineData("A", "A", true)]
        [InlineData("PG", "PG", true)]
        [InlineData("16", "16", true)]
        [InlineData(" 13 ", "13", true)]
        [InlineData("16", "18", false)]
        [InlineData(null, "Unrated", true)]
        [InlineData("", "Unrated", true)]
        [InlineData("NR", "Unrated", true)]
        [InlineData("PG", "Unrated", false)]
        [InlineData("18", "Any parental rating", true)]
        [InlineData(null, "Any parental rating", true)]
        public void PgMatches_RatingBuckets(string? pg, string filter, bool expected)
        {
            Assert.Equal(expected, BrowseViewModel.PgMatches(pg, filter));
        }

        [Theory]
        [InlineData(89, "Under 90 min", true)]
        [InlineData(90, "Under 90 min", false)]
        [InlineData(95, "90-119 min", true)]
        [InlineData(120, "90-119 min", false)]
        [InlineData(136, "120-179 min", true)]
        [InlineData(180, "120-179 min", false)]
        [InlineData(200, "180+ min", true)]
        [InlineData(null, "180+ min", false)]
        [InlineData(0, "Under 90 min", false)]
        [InlineData(null, "Any length", true)]
        public void RuntimeMatches_Buckets(int? minutes, string filter, bool expected)
        {
            Assert.Equal(expected, BrowseViewModel.RuntimeMatches(minutes, filter));
        }
    }
}
