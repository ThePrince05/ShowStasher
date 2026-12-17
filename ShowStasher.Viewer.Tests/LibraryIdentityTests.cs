using ShowStasher.Viewer.Models;
using Xunit;

namespace ShowStasher.Viewer.Tests
{
    public class LibraryIdentityTests
    {
        [Theory]
        [InlineData("Avatar: The Last Airbender (Animated)", "animated")]
        [InlineData("Attack on Titan (Anime)", "animated")]
        [InlineData("The Simpsons Cartoon", "animated")]
        [InlineData("Avatar (Live-Action)", "live-action")]
        [InlineData("One Piece [Live Action]", "live-action")]
        [InlineData("Breaking Bad (2008)", "")]
        [InlineData("Dune", "")]
        [InlineData("", "")]
        [InlineData(null, "")]
        public void DetectFormatHint_ReadsAnimatedOrLiveActionFromNames(string? text, string expected)
        {
            Assert.Equal(expected, LibraryTitle.DetectFormatHint(text));
        }

        [Fact]
        public void IdentityKey_SeparatesSameNameByYearAndFormat()
        {
            var sixtyThree = new LibraryTitle { LookupKey = "doctor who", Type = "Series", ParsedYear = 1963 };
            var twoThousandFive = new LibraryTitle { LookupKey = "doctor who", Type = "Series", ParsedYear = 2005 };
            var animated = new LibraryTitle { LookupKey = "doctor who", Type = "Series", ParsedYear = 2005, FormatHint = "animated" };
            var liveAction = new LibraryTitle { LookupKey = "doctor who", Type = "Series", ParsedYear = 2005, FormatHint = "live-action" };

            Assert.NotEqual(sixtyThree.IdentityKey, twoThousandFive.IdentityKey);
            Assert.NotEqual(twoThousandFive.IdentityKey, animated.IdentityKey);
            Assert.NotEqual(animated.IdentityKey, liveAction.IdentityKey);
            Assert.Equal("doctor who|series|1963|any", sixtyThree.IdentityKey);
            Assert.Equal("doctor who|series|2005|animated", animated.IdentityKey);
        }

        [Fact]
        public void IdentityKey_NormalizesCaseAndWhitespace()
        {
            string a = LibraryTitle.ComputeIdentityKey(" Doctor Who ", "Series", 2005, "Animated");
            string b = LibraryTitle.ComputeIdentityKey("doctor who", "series", 2005, "animated");
            Assert.Equal(a, b);
        }

        [Fact]
        public void IdentityKey_FallsBackToParsedTitleWhenLookupKeyMissing()
        {
            var title = new LibraryTitle { FolderTitle = "Doctor Who (1963)", Type = "Series", ParsedYear = 1963 };
            Assert.Contains("1963", title.IdentityKey);
            Assert.Contains("series", title.IdentityKey);
            Assert.Equal(title.IdentityKey, new LibraryTitle { FolderTitle = "Doctor Who (1963)", Type = "Series", ParsedYear = 1963 }.IdentityKey);
        }

        [Fact]
        public void CanUseSharedMetadata_TrustsUniqueFolderRegardlessOfYear()
        {
            var title = new LibraryTitle { ParsedYear = 2020 };
            Assert.True(LibraryTitle.CanUseSharedMetadata(title, null, duplicateGroupCount: 1));
            Assert.True(LibraryTitle.CanUseSharedMetadata(title, 1999, duplicateGroupCount: 1));
        }

        [Fact]
        public void CanUseSharedMetadata_RejectsMismatchedOrSameYearTwins()
        {
            var title = new LibraryTitle { ParsedYear = 2020 };
            // Different year in the group: stored row belongs to the other folder.
            Assert.False(LibraryTitle.CanUseSharedMetadata(title, 1980, duplicateGroupCount: 2, sameYearGroupCount: 1));
            // Two folders share the year too (animated vs live-action): year cannot tell them apart.
            Assert.False(LibraryTitle.CanUseSharedMetadata(title, 2020, duplicateGroupCount: 2, sameYearGroupCount: 2));
            // Neither side has a year: cannot prove the row belongs to this folder.
            Assert.False(LibraryTitle.CanUseSharedMetadata(title, null, duplicateGroupCount: 2, sameYearGroupCount: 1));
            Assert.False(LibraryTitle.CanUseSharedMetadata(new LibraryTitle(), 2020, duplicateGroupCount: 2, sameYearGroupCount: 1));
        }

        [Fact]
        public void CanUseSharedMetadata_AcceptsExactYearMatchWhenNoSameYearTwin()
        {
            var title = new LibraryTitle { ParsedYear = 2020 };
            Assert.True(LibraryTitle.CanUseSharedMetadata(title, 2020, duplicateGroupCount: 2, sameYearGroupCount: 1));
        }

        [Fact]
        public void CanUseSharedMetadata_NullTitleIsRejected()
        {
            Assert.False(LibraryTitle.CanUseSharedMetadata(null, 2020, 1));
        }

        [Theory]
        [InlineData("animated", new[] { "Drama" }, "Animated")]
        [InlineData("live-action", new[] { "Animation" }, "Live Action")]
        [InlineData("", new[] { "Animation", "Action" }, "Animated")]
        [InlineData("", new[] { "Drama", "Comedy" }, "Live Action")]
        [InlineData("", new string[0], "")]
        public void FormatLabel_PrefersFolderHintThenGenres(string hint, string[] genres, string expected)
        {
            var title = new LibraryTitle { FormatHint = hint, Genres = new System.Collections.Generic.List<string>(genres) };
            Assert.Equal(expected, title.FormatLabel);
        }

        [Fact]
        public void MetaLine_ShowsFormatSoSameNameTitlesCanBeToldApart()
        {
            var title = new LibraryTitle
            {
                Type = "Series",
                Year = 2005,
                Genres = new System.Collections.Generic.List<string> { "Animation" },
            };
            string line = title.MetaLine;
            Assert.Contains("2005", line);
            Assert.Contains("Animated", line);
            Assert.Contains("TV Series", line);
        }
    }
}
