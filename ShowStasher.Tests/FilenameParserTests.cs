using ShowStasher.Helpers;
using System;
using System.Collections.Generic;
using Xunit;

namespace ShowStasher.Tests
{
    public class FilenameParserTests
    {
        [Theory]
        // Movies
        [InlineData(@"The.Matrix.1999.1080p.BluRay.x264.mkv", "The Matrix", "Movie", 1999, null, null)]
        [InlineData(@"Inception (2010) [1080p].mkv", "Inception", "Movie", 2010, null, null)]
        [InlineData(@"Parasite.2019.KOREAN.1080p.BluRay.x264.mkv", "Parasite", "Movie", 2019, null, null)]
        [InlineData(@"The.Godfather.mkv", "The Godfather", "Movie", null, null, null)]
        [InlineData(@"Schindler's.List.1993.1080p.mkv", "Schindler's List", "Movie", 1993, null, null)]
        [InlineData(@"Spider-Man.2002.1080p.mkv", "Spider-Man", "Movie", 2002, null, null)]
        [InlineData(@"Movie.2020.v2.mkv", "Movie", "Movie", 2020, null, null)]
        [InlineData(@"C:\Media\Movies\Inception.2010.1080p.mkv", "Inception", "Movie", 2010, null, null)]

        // Series
        [InlineData(@"Breaking.Bad.S01E02.720p.WEB-DL.mkv", "Breaking Bad", "Series", null, 1, 2)]
        [InlineData(@"Friends.1x05.720p.mkv", "Friends", "Series", null, 1, 5)]
        [InlineData(@"show.name.s10e24.hdtv.mkv", "show name", "Series", null, 10, 24)]
        [InlineData(@"The_Office_US_S02E03_720p.mkv", "The Office US", "Series", null, 2, 3)]
        [InlineData(@"The.100.S01E03.1080p.mkv", "The 100", "Series", null, 1, 3)]
        [InlineData(@"86.Eighty.Six.S01E02.1080p.mkv", "86 Eighty Six", "Series", null, 1, 2)]
        [InlineData(@"Show.S01E01E02.mkv", "Show", "Series", null, 1, 1)]
        [InlineData(@"Show.S01E01-E02.mkv", "Show", "Series", null, 1, 1)]

        // Anime: bracketed releases, dash numbering and absolute numbering
        [InlineData(@"[SubsPlease] Frieren - 05 (1080p).mkv", "Frieren", "Series", null, 1, 5)]
        [InlineData(@"[Erai-raws] Sousou no Frieren - 12 [1080p][Multiple Subtitle].mkv", "Sousou no Frieren", "Series", null, 1, 12)]
        [InlineData(@"One.Piece.E1080.1080p.mkv", "One Piece", "Series", null, 1, 1080)]
        [InlineData(@"[Lilith-Raws] Bleach - S17E02 [Baha][WEB-DL][1080p][AVC AAC][CHT][MP4].mkv", "Bleach", "Series", null, 17, 2)]

        // Titles that look like years or contain years
        [InlineData(@"1917.2019.1080p.BluRay.x264.mkv", "1917", "Movie", 2019, null, null)]
        [InlineData(@"2012.2009.1080p.mkv", "2012", "Movie", 2009, null, null)]
        [InlineData(@"1917.mkv", "1917", "Movie", null, null, null)]
        [InlineData(@"2012.mkv", "2012", "Movie", null, null, null)]
        [InlineData(@"Blade.Runner.2049.2017.2160p.mkv", "Blade Runner 2049", "Movie", 2017, null, null)]
        [InlineData(@"Blade.Runner.2049.(2017).mkv", "Blade Runner 2049", "Movie", 2017, null, null)]
        [InlineData(@"Assault.on.Precinct.13.2005.1080p.mkv", "Assault on Precinct 13", "Movie", 2005, null, null)]
        [InlineData(@"Wonder.Woman.1984.2020.1080p.mkv", "Wonder Woman 1984", "Movie", 2020, null, null)]

        // Codec/audio tags must not leak fragments such as "264" into titles
        [InlineData(@"The.Boys.S03E04.DDP5.1.H.264.1080p.mkv", "The Boys", "Series", null, 3, 4)]
        [InlineData(@"Movie.2020.5.1.H.265.mkv", "Movie", "Movie", 2020, null, null)]

        // Short titles that collide with release-tag abbreviations must survive
        [InlineData(@"It.2017.1080p.mkv", "It", "Movie", 2017, null, null)]
        [InlineData(@"Joy.2015.1080p.mkv", "Joy", "Movie", 2015, null, null)]
        [InlineData(@"Ma.2019.1080p.mkv", "Ma", "Movie", 2019, null, null)]
        public void Parse_extracts_title_type_year_and_episode(
            string fileName,
            string expectedTitle,
            string expectedType,
            int? expectedYear,
            int? expectedSeason,
            int? expectedEpisode)
        {
            var parsed = FilenameParser.Parse(fileName);

            Assert.Equal(expectedTitle, parsed.Title);
            Assert.Equal(expectedType, parsed.Type);
            Assert.Equal(expectedYear, parsed.Year);
            Assert.Equal(expectedSeason, parsed.Season);
            Assert.Equal(expectedEpisode, parsed.Episode);
        }

        [Fact]
        public void Parse_returns_empty_result_for_blank_input()
        {
            var parsed = FilenameParser.Parse("");

            Assert.Equal(string.Empty, parsed.Title);
            Assert.Equal("Movie", parsed.Type);
            Assert.Null(parsed.Year);
            Assert.Null(parsed.Season);
            Assert.Null(parsed.Episode);
        }

        [Theory]
        [InlineData("Movie.2020.KOREAN.1080p.mkv", "Movie")]
        [InlineData("Movie.2020.korean.1080p.mkv", "Movie")]
        [InlineData("Movie.2020.It.1080p.mkv", "Movie It")]
        public void CleanFilenamePreservingTokens_is_case_aware_for_long_tags(
            string fileName,
            string expectedTitle)
        {
            var parsed = FilenameParser.Parse(fileName);

            Assert.Equal(expectedTitle, parsed.Title);
        }

        [Fact]
        public void Parse_does_not_treat_short_title_as_release_tag()
        {
            // "It" is on the tag list only in its unusual "iT" casing.
            var parsed = FilenameParser.Parse("It.2017.mkv");

            Assert.Equal("It", parsed.Title);
            Assert.Equal(2017, parsed.Year);
        }
    }
}
