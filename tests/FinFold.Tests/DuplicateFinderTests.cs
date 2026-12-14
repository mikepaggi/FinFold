using System;
using System.Collections.Generic;
using System.Linq;
using FinFold.Merging;
using Xunit;

namespace FinFold.Tests;

public class DuplicateFinderTests
{
    private static readonly Guid LibA = Guid.NewGuid();
    private static readonly Guid LibB = Guid.NewGuid();
    private static readonly MatchOptions Default = new();

    private static MediaCandidate Movie(string name, int? year, Guid? lib = null, params (string, string)[] ids) => new()
    {
        Id = Guid.NewGuid(),
        Kind = CandidateKind.Movie,
        Name = name,
        Year = year,
        LibraryId = lib ?? LibA,
        ProviderIds = ids.ToDictionary(i => i.Item1, i => i.Item2),
    };

    private static MediaCandidate Ep(string[] series, int? s, int? e, params (string, string)[] ids) => new()
    {
        Id = Guid.NewGuid(),
        Kind = CandidateKind.Episode,
        Name = "Pilot",
        LibraryId = LibA,
        SeriesKeys = series,
        SeasonNumber = s,
        EpisodeNumber = e,
        ProviderIds = ids.ToDictionary(i => i.Item1, i => i.Item2),
    };

    [Fact]
    public void SameTmdbIdIsMerged()
    {
        var a = Movie("Alien", 1979, null, ("Tmdb", "348"));
        var b = Movie("Alien (Director's Cut)", 1979, null, ("Tmdb", "348"));
        var c = Movie("Aliens", 1986, null, ("Tmdb", "679"));
        var r = DuplicateFinder.Find(new[] { a, b, c }, Default);
        var g = Assert.Single(r.Groups);
        Assert.Equal(new[] { a.Id, b.Id }.OrderBy(x => x), g.Items.Select(i => i.Id).OrderBy(x => x));
    }

    [Fact]
    public void SharedImdbLinksItemsWithDifferentProviderSets()
    {
        var a = Movie("Heat", 1995, null, ("Tmdb", "949"), ("Imdb", "tt0113277"));
        var b = Movie("Heat", 1995, null, ("Imdb", "tt0113277"));
        Assert.Single(DuplicateFinder.Find(new[] { a, b }, Default).Groups);
    }

    [Fact]
    public void ConflictingIdsAreHeldBack()
    {
        // b shares the imdb id with a but has another tmdb id: something is mis-identified.
        var a = Movie("Heat", 1995, null, ("Tmdb", "949"), ("Imdb", "tt0113277"));
        var b = Movie("Heat", 1986, null, ("Tmdb", "11111"), ("Imdb", "tt0113277"));
        var r = DuplicateFinder.Find(new[] { a, b }, Default);
        Assert.Empty(r.Groups);
        Assert.Single(r.Conflicts);
    }

    [Fact]
    public void DifferentLibrariesAreNotMergedByDefault()
    {
        var a = Movie("Alien", 1979, LibA, ("Tmdb", "348"));
        var b = Movie("Alien", 1979, LibB, ("Tmdb", "348"));
        Assert.Empty(DuplicateFinder.Find(new[] { a, b }, Default).Groups);
        Assert.Single(DuplicateFinder.Find(new[] { a, b }, Default with { OnlyWithinSameLibrary = false }).Groups);
    }

    [Fact]
    public void TitleMatchingIsOffByDefaultAndNeedsSameYear()
    {
        var a = Movie("Amélie!", 2001);
        var b = Movie("amelie", 2001);
        var remake = Movie("Amelie", 2030);
        Assert.Empty(DuplicateFinder.Find(new[] { a, b }, Default).Groups);

        var r = DuplicateFinder.Find(new[] { a, b, remake }, Default with { MatchOnTitleWhenNoProviderIds = true });
        Assert.Equal(2, Assert.Single(r.Groups).Items.Count);
    }

    [Fact]
    public void EpisodesMatchOnSeriesSeasonAndNumber()
    {
        var a = Ep(new[] { "tvdb:81189", "series:x" }, 1, 1);
        var b = Ep(new[] { "tvdb:81189", "series:y" }, 1, 1);
        var other = Ep(new[] { "tvdb:81189" }, 1, 2);
        var otherShow = Ep(new[] { "tvdb:999" }, 1, 1);
        var r = DuplicateFinder.Find(new[] { a, b, other, otherShow }, Default);
        Assert.Equal(2, Assert.Single(r.Groups).Items.Count);
    }

    [Fact]
    public void EpisodeProviderIdsDoNotCrossSeries()
    {
        var a = Ep(new[] { "tvdb:1" }, null, null, ("Tvdb", "555"));
        var b = Ep(new[] { "tvdb:2" }, null, null, ("Tvdb", "555"));
        Assert.Empty(DuplicateFinder.Find(new[] { a, b }, Default).Groups);
    }

    [Fact]
    public void EpisodeWithoutSeriesIsIgnored()
    {
        var a = Ep(Array.Empty<string>(), 1, 1);
        var b = Ep(Array.Empty<string>(), 1, 1);
        Assert.Empty(DuplicateFinder.Find(new[] { a, b }, Default).Groups);
    }

    [Theory]
    [InlineData("  The  Matrix: Reloaded ", "the matrix reloaded")]
    [InlineData("Amélie", "amelie")]
    [InlineData(null, "")]
    public void NormalizesTitles(string? input, string expected)
        => Assert.Equal(expected, DuplicateFinder.NormalizeTitle(input));
}

public class DuplicateFinderMoreTests
{
    private static readonly Guid Lib = Guid.NewGuid();

    private static MediaCandidate Movie(string? name, int? year, params (string, string)[] ids) => new()
    {
        Id = Guid.NewGuid(),
        Kind = CandidateKind.Movie,
        Name = name,
        Year = year,
        LibraryId = Lib,
        ProviderIds = ids.ToDictionary(i => i.Item1, i => i.Item2),
    };

    private static MediaCandidate Ep(string series, int? s, int? e, int? end = null, params (string, string)[] ids) => new()
    {
        Id = Guid.NewGuid(),
        Kind = CandidateKind.Episode,
        LibraryId = Lib,
        SeriesKeys = new[] { series },
        SeasonNumber = s,
        EpisodeNumber = e,
        EpisodeNumberEnd = end,
        ProviderIds = ids.ToDictionary(i => i.Item1, i => i.Item2),
    };

    [Fact]
    public void ThreeCopiesBecomeOneGroup()
    {
        var items = Enumerable.Range(0, 3).Select(_ => Movie("Up", 2009, ("Tmdb", "14160"))).ToList();
        Assert.Equal(3, Assert.Single(DuplicateFinder.Find(items, new MatchOptions()).Groups).Items.Count);
    }

    [Fact]
    public void ChainedIdsJoinIntoOneGroup()
    {
        // a~b by tmdb, b~c by imdb: all three are the same film.
        var a = Movie("Up", 2009, ("Tmdb", "14160"));
        var b = Movie("Up", 2009, ("Tmdb", "14160"), ("Imdb", "tt1049413"));
        var c = Movie("Up", 2009, ("Imdb", "tt1049413"));
        Assert.Equal(3, Assert.Single(DuplicateFinder.Find(new[] { a, b, c }, new MatchOptions()).Groups).Items.Count);
    }

    [Fact]
    public void ProviderNamesAndValuesAreCaseInsensitive()
    {
        var a = Movie("Heat", 1995, ("imdb", "TT0113277"));
        var b = Movie("Heat", 1995, ("Imdb", "tt0113277"));
        Assert.Single(DuplicateFinder.Find(new[] { a, b }, new MatchOptions()).Groups);
    }

    [Fact]
    public void BlankProviderIdsAreIgnored()
    {
        var a = Movie("Heat", 1995, ("Tmdb", " "));
        var b = Movie("Heat", 1995, ("Tmdb", ""));
        Assert.Empty(DuplicateFinder.Find(new[] { a, b }, new MatchOptions()).Groups);
    }

    [Fact]
    public void MovieAndEpisodeWithSameIdAreNotMerged()
    {
        var movie = Movie("Pilot", 2020, ("Imdb", "tt1"));
        var ep = Ep("tvdb:1", 1, 1, null, ("Imdb", "tt1"));
        Assert.Empty(DuplicateFinder.Find(new[] { movie, ep }, new MatchOptions()).Groups);
    }

    [Fact]
    public void SingleItemsAreNotGroups()
    {
        var r = DuplicateFinder.Find(new[] { Movie("A", 2000, ("Tmdb", "1")), Movie("B", 2000, ("Tmdb", "2")) }, new MatchOptions());
        Assert.Empty(r.Groups);
        Assert.Empty(r.Conflicts);
    }

    [Fact]
    public void EmptyInputIsFine()
        => Assert.Empty(DuplicateFinder.Find(Array.Empty<MediaCandidate>(), new MatchOptions()).Groups);

    [Fact]
    public void DoubleEpisodeDoesNotMatchSingleEpisode()
    {
        var single = Ep("tvdb:1", 1, 1);
        var dbl = Ep("tvdb:1", 1, 1, 2);
        var dbl2 = Ep("tvdb:1", 1, 1, 2);
        var g = Assert.Single(DuplicateFinder.Find(new[] { single, dbl, dbl2 }, new MatchOptions()).Groups);
        Assert.DoesNotContain(g.Items, i => i.Id == single.Id);
    }

    [Fact]
    public void SameNumberDifferentSeasonIsNotMerged()
        => Assert.Empty(DuplicateFinder.Find(new[] { Ep("tvdb:1", 1, 1), Ep("tvdb:1", 2, 1) }, new MatchOptions()).Groups);

    [Fact]
    public void EpisodesWithSameNumberButDifferentIdsAreAConflict()
    {
        var a = Ep("tvdb:1", 1, 1, null, ("Tvdb", "100"));
        var b = Ep("tvdb:1", 1, 1, null, ("Tvdb", "200"));
        var r = DuplicateFinder.Find(new[] { a, b }, new MatchOptions());
        Assert.Empty(r.Groups);
        Assert.Single(r.Conflicts);
    }

    [Fact]
    public void EpisodeWithoutNumbersMatchesByEpisodeIdInSameSeries()
    {
        var a = Ep("tvdb:1", null, null, null, ("Tvdb", "555"));
        var b = Ep("tvdb:1", null, null, null, ("Tvdb", "555"));
        Assert.Single(DuplicateFinder.Find(new[] { a, b }, new MatchOptions()).Groups);
    }

    [Fact]
    public void NumberedEpisodeIsNotLinkedByEpisodeIdAlone()
    {
        // A numbered episode only matches on its numbers, so a stray unnumbered item can't chain two episodes together.
        var a = Ep("tvdb:1", null, null, null, ("Tvdb", "555"));
        var b = Ep("tvdb:1", 1, 3, null, ("Tvdb", "555"));
        Assert.Empty(DuplicateFinder.Find(new[] { a, b }, new MatchOptions()).Groups);
    }

    [Fact]
    public void TitleMatchingIgnoresItemsThatHaveProviderIds()
    {
        var a = Movie("Heat", 1995, ("Tmdb", "949"));
        var b = Movie("Heat", 1995);
        var opts = new MatchOptions { MatchOnTitleWhenNoProviderIds = true };
        Assert.Empty(DuplicateFinder.Find(new[] { a, b }, opts).Groups);
    }

    [Fact]
    public void TitleMatchingNeedsATitle()
    {
        var opts = new MatchOptions { MatchOnTitleWhenNoProviderIds = true };
        Assert.Empty(DuplicateFinder.Find(new[] { Movie(null, 2000), Movie("  ", 2000) }, opts).Groups);
    }

    [Fact]
    public void TitleMatchingWithBothYearsMissingStillMatches()
    {
        var opts = new MatchOptions { MatchOnTitleWhenNoProviderIds = true };
        Assert.Single(DuplicateFinder.Find(new[] { Movie("Home Video", null), Movie("home video", null) }, opts).Groups);
        Assert.Empty(DuplicateFinder.Find(new[] { Movie("Home Video", null), Movie("home video", 2001) }, opts).Groups);
    }

    [Fact]
    public void ItemsWithUnknownLibraryStillMergeWithEachOther()
    {
        var a = Movie("Up", 2009, ("Tmdb", "1")) with { LibraryId = null };
        var b = Movie("Up", 2009, ("Tmdb", "1")) with { LibraryId = null };
        Assert.Single(DuplicateFinder.Find(new[] { a, b }, new MatchOptions()).Groups);
    }
}
