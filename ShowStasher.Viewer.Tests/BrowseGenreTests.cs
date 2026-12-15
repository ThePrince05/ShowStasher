using ShowStasher.Viewer.MVVM.ViewModels;
using Xunit;

namespace ShowStasher.Viewer.Tests
{
    public class BrowseGenreTests
    {
        [Theory]
        // Exact matches (movies split Fantasy / Science Fiction)
        [InlineData(new[] { "Fantasy" }, "Fantasy", true)]
        [InlineData(new[] { "Science Fiction" }, "Science Fiction", true)]
        // Series use the combined TMDb genre - must match both halves
        [InlineData(new[] { "Sci-Fi & Fantasy" }, "Fantasy", true)]
        [InlineData(new[] { "Sci-Fi & Fantasy" }, "Science Fiction", true)]
        [InlineData(new[] { "Sci-Fi & Fantasy" }, "Sci-Fi & Fantasy", true)]
        // Reverse: a movie with separate genres matches the combined filter
        [InlineData(new[] { "Fantasy", "Adventure" }, "Sci-Fi & Fantasy", true)]
        [InlineData(new[] { "Science Fiction", "Action" }, "Sci-Fi & Fantasy", true)]
        // Case-insensitive
        [InlineData(new[] { "sci-fi & fantasy" }, "FANTASY", true)]
        // Unrelated genres don't match
        [InlineData(new[] { "Drama" }, "Fantasy", false)]
        [InlineData(new[] { "Sci-Fi & Fantasy" }, "Comedy", false)]
        [InlineData(new[] { "Fantasy" }, "Science Fiction", false)]
        // All always matches, empty genres never match a real filter
        [InlineData(new[] { "Drama" }, "All", true)]
        [InlineData(new string[0], "Fantasy", false)]
        public void GenreMatches_AliasesFantasyAndSciFi(string[] titleGenres, string selected, bool expected)
        {
            Assert.Equal(expected, BrowseViewModel.GenreMatches(titleGenres, selected));
        }
    }
}
