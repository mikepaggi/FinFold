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
