using ShowStasher.Viewer.Services;
using Xunit;

namespace ShowStasher.Viewer.Tests
{
    public class ResolutionTests
    {
        [Theory]
        [InlineData("Movie.2160p.WEB-DL.mkv", "4K")]
        [InlineData("Movie (2020) 4K.mkv", "4K")]
        [InlineData("Movie.UHD.1080p.mkv", "4K")]
        [InlineData("Movie.1080p.BluRay.x265.mkv", "1080p")]
        [InlineData("Movie.720p.mkv", "720p")]
        [InlineData("Movie.480p.mkv", "480p")]
        [InlineData("Movie.mkv", "")]
        [InlineData("1917.2019.1080p.mkv", "1080p")]
        public void DetectResolution_FromFileNames(string fileName, string expected)
        {
            Assert.Equal(expected, LibraryScanner.DetectResolution(fileName));
        }

        [Fact]
        public void BestResolution_Prefers4K()
        {
            Assert.Equal("4K", LibraryScanner.BestResolution(new[]
            {
                "Movie.1080p.mkv", "Movie.2160p.mkv", "Movie.720p.mkv",
            }));
            Assert.Equal("1080p", LibraryScanner.BestResolution(new[]
            {
                "Movie.720p.mkv", "Movie.1080p.mkv",
            }));
        }
    }
}
