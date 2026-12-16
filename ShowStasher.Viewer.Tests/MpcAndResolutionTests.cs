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
        public void ParseHtml_MpcHc28ParagraphFormat()
        {
            // Real MPC-HC 2.8.6 /variables.html: <p id="key">value</p>, no JS vars.
            string html =
                "<html><body class=\"page-variables\">" +
                "<p id=\"file\">Wildwood.mkv</p>" +
                "<p id=\"filepath\">E:\\Movies\\W\\Wildwood (2026)\\Wildwood.mkv</p>" +
                "<p id=\"state\">1</p>" +
                "<p id=\"statestring\">Paused</p>" +
                "<p id=\"position\">7764608</p>" +
                "<p id=\"positionstring\">02:09:25</p>" +
                "<p id=\"duration\">7825400</p>" +
                "<p id=\"durationstring\">02:10:25</p>" +
                "<p id=\"version\">2.8.6.0</p>" +
                "</body></html>";
            var status = MpcStatusParser.ParseHtml(html);
            Assert.NotNull(status);
            Assert.Equal(1, status.State); // paused
            Assert.Equal(@"E:\Movies\W\Wildwood (2026)\Wildwood.mkv", status.FilePath);
            Assert.Equal(7764.608, status.PositionSeconds.Value, precision: 3);
            Assert.Equal(7825.4, status.DurationSeconds.Value, precision: 3);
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
        [InlineData("Avengers.Age.of.Ultron.2015.2160p.mkv - MPC-HC", "Avengers.Age.of.Ultron.2015.2160p.mkv")]
        [InlineData("01 - Pilot.mkv - MPC-BE", "01 - Pilot.mkv")]
        [InlineData("[Paused] Movie.mp4 - MPC-HC", "Movie.mp4")]
        [InlineData("MPC-HC", null)]
        [InlineData("", null)]
        [InlineData(null, null)]
        [InlineData("Some Document.pdf - MPC-HC", null)]
        public void ParseWindowTitle_ExtractsMediaFileName(string? title, string? expected)
        {
            Assert.Equal(expected, PlaybackTrackerService.ParseWindowTitle(title));
        }

        [Theory]
        [InlineData(6600.0, 7200.0, true)]    // 91%
        [InlineData(6120.0, 7200.0, true)]    // exactly 85%
        [InlineData(6000.0, 7200.0, false)]   // 83%
        [InlineData(7100.0, 7200.0, true)]    // within 3 minutes of the end
        [InlineData(100.0, null, false)]      // unknown duration never finishes
        public void IsFinished_Thresholds(double watched, double? duration, bool expected)
        {
            Assert.Equal(expected, PlaybackTrackerService.IsFinished(watched, duration));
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
