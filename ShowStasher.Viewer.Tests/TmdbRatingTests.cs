using ShowStasher.Viewer.Services;
using Xunit;

namespace ShowStasher.Viewer.Tests
{
    public class TmdbRatingTests
    {
        [Theory]
        [InlineData("G", "A")]
        [InlineData("PG", "PG")]
        [InlineData("PG-13", "13")]
        [InlineData("R", "16")]
        [InlineData("NC-17", "18")]
        [InlineData("TV-Y", "A")]
        [InlineData("TV-Y7", "7")]
        [InlineData("TV-G", "PG")]
        [InlineData("TV-PG", "13")]
        [InlineData("TV-14", "16")]
        [InlineData("TV-MA", "18")]
        [InlineData("", "PG")]
        [InlineData("something-new", "PG")]
        public void ConvertUsToSouthAfricaRating_MatchesOrganiserBehaviour(string us, string expected)
        {
            Assert.Equal(expected, TmdbClient.ConvertUsToSouthAfricaRating(us));
        }
    }
}
