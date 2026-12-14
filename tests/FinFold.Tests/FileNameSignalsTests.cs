using System;
using System.Linq;
using FinFold.Merging;
using Xunit;

namespace FinFold.Tests;

public class FileNameSignalsTests
{
    private static readonly Guid Lib = Guid.NewGuid();

    private static MediaCandidate Movie(string name, string path, params (string, string)[] ids) => new()
    {
        Id = Guid.NewGuid(),
        Kind = CandidateKind.Movie,
        Name = name,
        Path = path,
        LibraryId = Lib,
        ProviderIds = ids.ToDictionary(i => i.Item1, i => i.Item2),
    };

    private static MediaCandidate Ep(string name, int s, int e, int? end, string path, params (string, string)[] ids) => new()
    {
        Id = Guid.NewGuid(),
        Kind = CandidateKind.Episode,
        Name = name,
        Path = path,
        LibraryId = Lib,
        SeriesKeys = new[] { "tvdb:1" },
        SeasonNumber = s,
        EpisodeNumber = e,
        EpisodeNumberEnd = end,
        ProviderIds = ids.ToDictionary(i => i.Item1, i => i.Item2),
    };

    [Theory]
    [InlineData("/tv/Star Wars Rebels/Season 1/Star.Wars.Rebels.S01E13.1080p.BluRay.x264-YELLOWBiRD.mkv", 1, 13, 13)]
    [InlineData("/tv/Star Wars Rebels/Season 2/Star.Wars.Rebels.S02E20.Part1.1080p.BluRay.x264-CiNEFiLE.mkv", 2, 20, 20)]
    [InlineData("/tv/Star Wars Rebels/Season 3/star.wars.rebels.s03e21.1080p.bluray.x264-sprinter.mkv", 3, 21, 21)]
    [InlineData("/tv/Aqua Teen Hunger Force/Season 4/ATHF S04E07 Global Grilling.mp4", 4, 7, 7)]
    [InlineData("/tv/Parks and Recreation/Season 6/Parks.and.Recreation.S06E21E22.1080p.BluRay.x264-BORDURE.mkv", 6, 21, 22)]
    [InlineData("/tv/Show/S06E21-E22.mkv", 6, 21, 22)]
    [InlineData("/tv/Show/S06E21-22.mkv", 6, 21, 22)]
    [InlineData("/tv/Friends/Friends Season 6/Friends - [6x23] - The One With The Ring.mkv", 6, 23, 23)]
    [InlineData("/tv/Friends/Friends Season 6/Friends - [6x24-25] - The One With The Proposal + Audio Commentary.mkv", 6, 24, 25)]
    [InlineData(@"D:\TV\Show\Season 01\Show - S01E05.mkv", 1, 5, 5)]
    [InlineData("/tv/Show/Show.S01E05-720p.mkv", 1, 5, 5)]
    [InlineData("/tv/Show/Show.S01E05-3f2a9c.mkv", 1, 5, 5)]
    public void ReadsEpisodeNumbers(string path, int season, int start, int end)
        => Assert.Equal(new EpisodeNumbers(season, start, end), FileNameSignals.ParseEpisode(path));

    [Theory]
    [InlineData("/tv/Show/Season 1/Pilot.mkv")]
    [InlineData("/tv/Show/Show.1920x1080.mkv")]
    [InlineData("")]
    [InlineData(null)]
    public void NoEpisodeNumbersWhenTheNameHasNone(string? path) => Assert.Null(FileNameSignals.ParseEpisode(path));

    [Theory]
    [InlineData("/m/The Godfather Part II (1974)/The Godfather Part II (1974).mp4", "godfather part ii", 1974)]
    [InlineData("/m/The Godfather Part II/The Godfather Part II.mkv", "godfather part ii", null)]
    [InlineData("/m/X-Men Apocalypse/X-Men Apocalypse.mkv", "x men apocalypse", null)]
    [InlineData("/m/X-Men/X-Men.mkv", "x men", null)]
    [InlineData("/m/Heat.1995.1080p.BluRay.x264-GRP.mkv", "heat", 1995)]
    [InlineData("/m/Heat (1995) - Director's Cut.mkv", "heat", 1995)]
    [InlineData("/m/Heat 2160p.mkv", "heat", null)]
    [InlineData("/m/2001 A Space Odyssey (1968).mkv", "2001 a space odyssey", 1968)]
    public void ReadsMovieTitles(string path, string title, int? year)
        => Assert.Equal(new MovieFileTitle(title, year), FileNameSignals.ParseMovie(path));

    // The rows from the history page preview on Mike's server.
    [Fact]
    public void RealGodfatherCopiesStillMerge()
    {
        var a = Movie("The Godfather Part II", "/mnt/DELTA/Movies/The Godfather Part II (1974)/The Godfather Part II (1974).mp4", ("Tmdb", "240"));
        var b = Movie("The Godfather Part II", "/mnt/ALPHA/Movies/The Godfather Part II/The Godfather Part II.mkv", ("Tmdb", "240"));
        var r = DuplicateFinder.Find(new[] { a, b }, new MatchOptions { OnlyWithinSameLibrary = false });
        Assert.Single(r.Groups);
        Assert.Empty(r.Conflicts);
    }

    [Fact]
    public void MisidentifiedXMenIsHeldBack()
    {
        // X-Men.mkv was identified as X-Men: Apocalypse, so both carry the same Tmdb id.
        var a = Movie("X-Men: Apocalypse", "/mnt/ALPHA/Movies/X-Men Apocalypse/X-Men Apocalypse.mkv", ("Tmdb", "246655"));
        var b = Movie("X-Men: Apocalypse", "/mnt/ALPHA/Movies/X-Men/X-Men.mkv", ("Tmdb", "246655"));
        var r = DuplicateFinder.Find(new[] { a, b }, new MatchOptions());
        Assert.Empty(r.Groups);
        var conflict = Assert.Single(r.Conflicts);
        Assert.Contains("different movies", conflict.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void JellyfinVersionNamesInOneFolderStillMerge()
    {
        var a = Movie("Heat", "/m/Heat/Heat - Director's Cut.mkv", ("Tmdb", "949"));
        var b = Movie("Heat", "/m/Heat/Heat - Theatrical.mkv", ("Tmdb", "949"));
        Assert.Single(DuplicateFinder.Find(new[] { a, b }, new MatchOptions()).Groups);
    }

    [Fact]
    public void OddFileNamesInMatchingMovieFoldersStillMerge()
    {
        var a = Movie("Heat", "/a/Heat (1995)/movie.mkv", ("Tmdb", "949"));
        var b = Movie("Heat", "/b/Heat (1995)/heat-remux.mkv", ("Tmdb", "949"));
        Assert.Single(DuplicateFinder.Find(new[] { a, b }, new MatchOptions()).Groups);
    }

    [Fact]
    public void LooseFilesWithDifferentNamesInOneFolderAreHeldBack()
    {
        var a = Movie("X-Men: Apocalypse", "/m/Movies/X-Men Apocalypse.mkv", ("Tmdb", "246655"));
        var b = Movie("X-Men: Apocalypse", "/m/Movies/X-Men.mkv", ("Tmdb", "246655"));
        Assert.Single(DuplicateFinder.Find(new[] { a, b }, new MatchOptions()).Conflicts);
    }

    [Fact]
    public void DifferentYearsInFileNamesAreHeldBack()
    {
        var a = Movie("Dune", "/m/Dune (1984).mkv", ("Tmdb", "438631"));
        var b = Movie("Dune", "/m/Dune (2021).mkv", ("Tmdb", "438631"));
        var conflict = Assert.Single(DuplicateFinder.Find(new[] { a, b }, new MatchOptions()).Conflicts);
        Assert.Contains("different years", conflict.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void ReleaseNamesAndPlainNamesOfOneMovieStillMerge()
    {
        var a = Movie("Heat", "/m/Heat.1995.1080p.BluRay.x264-GRP.mkv", ("Imdb", "tt0113277"));
        var b = Movie("Heat", "/m/Heat (1995)/Heat (1995) - 2160p.mkv", ("Imdb", "tt0113277"));
        Assert.Single(DuplicateFinder.Find(new[] { a, b }, new MatchOptions()).Groups);
    }

    [Theory]
    [InlineData(1, 13, null, "Star.Wars.Rebels.S01E13.1080p.mkv", 1, 14, null, "Star.Wars.Rebels.S01E14.1080p.mkv")]
    [InlineData(2, 20, null, "Star.Wars.Rebels.S02E20.Part1.1080p.mkv", 2, 18, null, "Star.Wars.Rebels.S02E18.1080p.mkv")]
    [InlineData(3, 21, null, "star.wars.rebels.s03e21.1080p.mkv", 3, 22, null, "star.wars.rebels.s03e22.1080p.mkv")]
    [InlineData(4, 7, null, "ATHF S04E07 Global Grilling.mp4", 4, 8, null, "ATHF S04E08 Grim Reaper Gutters.mp4")]
    [InlineData(4, 11, null, "ATHF S04E11 Antenna.mp4", 4, 10, null, "ATHF S04E10 Bart Oates.mp4")]
    [InlineData(6, 21, 22, "Parks.and.Recreation.S06E21E22.1080p.mkv", 6, 20, null, "Parks.and.Recreation.S06E20.1080p.mkv")]
    [InlineData(6, 23, null, "Friends - [6x23] - The One With The Ring.mkv", 6, 24, 25, "Friends - [6x24-25] - The One With The Proposal.mkv")]
    public void DifferentEpisodesSharingAnEpisodeRecordAreNotMerged(int s1, int e1, int? end1, string f1, int s2, int e2, int? end2, string f2)
    {
        // Jellyfin gave both files the same episode record (same ids, same title), but they are different episodes.
        var a = Ep("Same title", s1, e1, end1, "/tv/Show/" + f1, ("Tvdb", "777"), ("Tmdb", "888"));
        var b = Ep("Same title", s2, e2, end2, "/tv/Show/" + f2, ("Tvdb", "777"), ("Tmdb", "888"));
        var r = DuplicateFinder.Find(new[] { a, b }, new MatchOptions());
        Assert.Empty(r.Groups);
        Assert.Empty(r.Conflicts);
    }

    [Fact]
    public void EpisodesNumberedAlikeButNamedApartAreHeldBack()
    {
        // Even if Jellyfin's numbers were wrong, file names that disagree stop the merge.
        var a = Ep("Fire Across the Galaxy", 1, 13, null, "/tv/Show/Star.Wars.Rebels.S01E13.mkv");
        var b = Ep("Fire Across the Galaxy", 1, 13, null, "/tv/Show/Star.Wars.Rebels.S01E14.mkv");
        var r = DuplicateFinder.Find(new[] { a, b }, new MatchOptions());
        Assert.Empty(r.Groups);
        var conflict = Assert.Single(r.Conflicts);
        Assert.Contains("S01E13 vs S01E14", conflict.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void SameEpisodeInDifferentNamingStylesStillMerges()
    {
        var a = Ep("Pilot", 1, 1, null, "/tv/Show/Season 1/Show.S01E01.1080p.BluRay.x264-GRP.mkv");
        var b = Ep("Pilot", 1, 1, null, "/tv/Show/Season 1/Show - [1x01] - Pilot.mkv");
        var c = Ep("Pilot", 1, 1, null, "/tv/Show/Season 1/Pilot.mkv");
        var g = Assert.Single(DuplicateFinder.Find(new[] { a, b, c }, new MatchOptions()).Groups);
        Assert.Equal(3, g.Items.Count);
    }

    [Fact]
    public void SameTwoPartFileInDifferentStylesStillMerges()
    {
        var a = Ep("Moving Up", 6, 21, 22, "/tv/Parks/Parks.and.Recreation.S06E21E22.1080p.mkv");
        var b = Ep("Moving Up", 6, 21, 22, "/tv/Parks/Parks and Recreation - S06E21-E22 - Moving Up.mkv");
        Assert.Single(DuplicateFinder.Find(new[] { a, b }, new MatchOptions()).Groups);
    }
}
