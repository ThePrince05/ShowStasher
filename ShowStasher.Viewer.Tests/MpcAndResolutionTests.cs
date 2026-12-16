using ShowStasher.Viewer.Services;
using Xunit;

namespace ShowStasher.Viewer.Tests
{
    public class MpcAndResolutionTests
    {
        [Fact]
        public void ParseJson_PlayingWithMillisecondPositions()
        {
            var status = MpcStatusParser.ParseJson(
                "{\"state\":2,\"filepath\":\"E:\\\\Movies\\\\X\\\\X (2020).mkv\",\"position\":5400000,\"duration\":6000000}");
            Assert.NotNull(status);
            Assert.Equal(2, status.State);
            Assert.Equal(@"E:\Movies\X\X (2020).mkv", status.FilePath);
            Assert.Equal(5400, status.PositionSeconds);
            Assert.Equal(6000, status.DurationSeconds);
        }

        [Fact]
        public void ParseJson_StringStateAndClockStrings()
        {
            var status = MpcStatusParser.ParseJson(
                "{\"state\":\"Paused\",\"file\":\"E:\\\\TV Series\\\\B\\\\Show\\\\Season 1\\\\01 - Pilot.mkv\",\"positionstring\":\"00:45:00\",\"durationstring\":\"1:00:00\"}");
            Assert.NotNull(status);
            Assert.Equal(1, status.State);
            Assert.Equal(2700, status.PositionSeconds);
            Assert.Equal(3600, status.DurationSeconds);
        }

        [Fact]
        public void ParseHtml_ClassicVariables()
        {
            string html =
                "var state = 2;\n" +
                "var positionstring = \"00:45:00\";\n" +
                "var durationstring = \"1:00:00\";\n" +
                "var percent = 75;\n" +
                "var filename = \"E:\\\\TV Series\\\\B\\\\Show\\\\Season 1\\\\01 - Pilot.mkv\";\n" +
                "var videowidth = 1920;\n";
            var status = MpcStatusParser.ParseHtml(html);
            Assert.NotNull(status);
            Assert.Equal(2, status.State);
            Assert.Equal(2700, status.PositionSeconds);
            Assert.Equal(3600, status.DurationSeconds);
            Assert.Equal(@"E:\TV Series\B\Show\Season 1\01 - Pilot.mkv", status.FilePath);
        }

        [Fact]
        public void ParseJson_NestedDataObject()
        {
            var status = MpcStatusParser.ParseJson(
                "{\"data\":{\"state\":\"playing\",\"filepath\":\"E:\\\\Movies\\\\X\\\\X.mkv\",\"position\":120,\"duration\":600}}");
            Assert.NotNull(status);
            Assert.Equal(2, status.State);
            Assert.Equal(120, status.PositionSeconds);
        }

        [Fact]
        public void ParseHtml_FilePathOnlyInMarkup()
        {
            string html = "<html><body><span>E:\\Movies\\A\\Alpha (2018)\\Alpha.2018.2160p.mkv</span>" +
                          "<script>var state = 2; var percent = 42;</script></body></html>";
            var status = MpcStatusParser.ParseHtml(html);
            Assert.NotNull(status);
            Assert.Equal(2, status.State);
            Assert.Equal(@"E:\Movies\A\Alpha (2018)\Alpha.2018.2160p.mkv", status.FilePath);
        }

        [Theory]
        [InlineData("1:02:03", 3723)]
        [InlineData("5400000", 5400)]   // milliseconds
        [InlineData("120", 120)]        // seconds stay seconds
        public void ParseSecondsValue_ClocksAndUnits(string raw, double expected)
        {
            Assert.Equal(expected, MpcStatusParser.ParseSecondsValue(raw));
        }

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
