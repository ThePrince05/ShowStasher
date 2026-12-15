using ShowStasher.Viewer.Helpers;
using System.Linq;
using Xunit;

namespace ShowStasher.Viewer.Tests
{
    public class TitleNormalizerTests
    {
        [Theory]
        [InlineData("Inception (2010)", "inception 2010")]
        [InlineData("Spider-Man: Across the Spider-Verse", "spiderman across the spiderverse")]
        [InlineData("  The   Matrix  ", "the matrix")]
        [InlineData("1917", "1917")]
        [InlineData("", "")]
        [InlineData(null, "")]
        public void Normalize_StripsPunctuationAndLowercases(string? input, string expected)
        {
            Assert.Equal(expected, TitleNormalizer.Normalize(input));
        }

        [Fact]
        public void Variants_IncludesKeyWithoutLeadingThe()
        {
            var variants = TitleNormalizer.Variants("The Dark Knight").ToList();
            Assert.Contains("the dark knight", variants);
            Assert.Contains("dark knight", variants);
        }

        [Fact]
        public void KeysMatch_IgnoresCaseAndPunctuation()
        {
            Assert.True(TitleNormalizer.KeysMatch("Breaking Bad", "breaking bad!"));
            Assert.False(TitleNormalizer.KeysMatch("Breaking Bad", "Better Call Saul"));
        }
    }
}
