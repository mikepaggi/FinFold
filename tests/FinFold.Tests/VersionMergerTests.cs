using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FinFold.Merging;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Model.Entities;
using Moq;
using Xunit;

namespace FinFold.Tests;

public class VersionMergerTests
{
    private readonly FakeLibrary _lib = new();
    private readonly Mock<IMediaSourceManager> _media = new() { DefaultValue = DefaultValue.Empty };

    public VersionMergerTests()
    {
        BaseItem.MediaSourceManager = _media.Object;
    }

    private Movie MovieWithWidth(int width)
    {
        var m = _lib.Movie("Heat", 1995, null, ("Tmdb", "949"));
        m.DefaultVideoStreamIndex = 0;
        _media.Setup(s => s.GetMediaStreams(It.Is<MediaStreamQuery>(q => q.ItemId == m.Id)))
            .Returns(new List<MediaStream> { new() { Type = MediaStreamType.Video, Width = width } });
        return m;
    }

    [Fact]
    public void PrefersHighestResolution()
    {
        var sd = MovieWithWidth(720);
        var uhd = MovieWithWidth(3840);
        var hd = MovieWithWidth(1920);
        Assert.Same(uhd, VersionMerger.ChoosePrimary(new Video[] { sd, uhd, hd }));
    }

    [Fact]
    public void AvoidsThreeDAndDiscFolders()
    {
        var threeD = MovieWithWidth(3840);
        threeD.Video3DFormat = Video3DFormat.HalfSideBySide;
        var dvd = MovieWithWidth(3840);
        dvd.VideoType = VideoType.Dvd;
        var plain = MovieWithWidth(720);
        Assert.Same(plain, VersionMerger.ChoosePrimary(new Video[] { threeD, dvd, plain }));
    }

    [Fact]
    public void KeepsAnExistingPrimary()
    {
        var existing = MovieWithWidth(720);
        var oldAlt = _lib.Movie("Heat", 1995);
        oldAlt.SetPrimaryVersionId(existing.Id);
        existing.LinkedAlternateVersions = new[] { new LinkedChild { ItemId = oldAlt.Id, Type = LinkedChildType.LinkedAlternateVersion } };
        var bigger = MovieWithWidth(3840);

        Assert.Same(existing, VersionMerger.ChoosePrimary(new Video[] { bigger, existing }));
    }

    [Fact]
    public async Task MergeLinksEveryCopyToThePrimary()
    {
        var a = MovieWithWidth(1920);
        var b = MovieWithWidth(3840);
        var c = MovieWithWidth(720);

        var primary = await new VersionMerger(_lib.Manager.Object).MergeAsync(new Video[] { a, b, c }, CancellationToken.None);

        Assert.Same(b, primary);
        Assert.Null(b.PrimaryVersionId);
        Assert.Equal(b.Id, a.PrimaryVersionId);
        Assert.Equal(b.Id, c.PrimaryVersionId);
        Assert.Equal(
            new[] { a.Id, c.Id }.OrderBy(x => x),
            b.LinkedAlternateVersions.Select(l => l.ItemId!.Value).OrderBy(x => x));
        Assert.All(b.LinkedAlternateVersions, l => Assert.Equal(LinkedChildType.LinkedAlternateVersion, l.Type));
        // Hidden copies are grouped under the primary in the UI.
        Assert.Equal(b.Id.ToString("N"), a.PresentationUniqueKey);
    }

    [Fact]
    public async Task MergeMovesPlaylistEntriesToThePrimary()
    {
        var a = MovieWithWidth(720);
        var b = MovieWithWidth(1920);

        await new VersionMerger(_lib.Manager.Object).MergeAsync(new Video[] { a, b }, CancellationToken.None);

        _lib.Manager.Verify(m => m.RerouteLinkedChildReferencesAsync(a.Id, b.Id), Times.Once);
        _lib.Manager.Verify(m => m.RerouteLinkedChildReferencesAsync(b.Id, It.IsAny<Guid>()), Times.Never);
    }

    [Fact]
    public async Task MergeSavesEveryItem()
    {
        var a = MovieWithWidth(720);
        var b = MovieWithWidth(1920);

        await new VersionMerger(_lib.Manager.Object).MergeAsync(new Video[] { a, b }, CancellationToken.None);

        _lib.Manager.Verify(m => m.UpdateItemAsync(a, It.IsAny<BaseItem>(), ItemUpdateType.MetadataEdit, It.IsAny<CancellationToken>()), Times.Once);
        _lib.Manager.Verify(m => m.UpdateItemAsync(b, It.IsAny<BaseItem>(), ItemUpdateType.MetadataEdit, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task MergingIntoAGroupFlattensTheOtherGroupsVersions()
    {
        // Two groups that are the same film: {p1 + alt1} and {p2 + alt2}.
        var p1 = MovieWithWidth(3840);
        var alt1 = _lib.Movie("Heat", 1995);
        alt1.SetPrimaryVersionId(p1.Id);
        p1.LinkedAlternateVersions = new[] { new LinkedChild { ItemId = alt1.Id, Type = LinkedChildType.LinkedAlternateVersion } };
        var p2 = MovieWithWidth(1920);
        var alt2 = _lib.Movie("Heat", 1995);
        alt2.SetPrimaryVersionId(p2.Id);
        p2.LinkedAlternateVersions = new[] { new LinkedChild { ItemId = alt2.Id, Type = LinkedChildType.LinkedAlternateVersion } };

        var primary = await new VersionMerger(_lib.Manager.Object).MergeAsync(new Video[] { p1, p2 }, CancellationToken.None);

        // Both already have versions, so (like the server) the one with the lowest id wins.
        var other = primary == p1 ? p2 : p1;
        Assert.Equal(new[] { p1.Id, p2.Id }.Min(), primary.Id);
        Assert.Empty(other.LinkedAlternateVersions);
        Assert.Equal(primary.Id, other.PrimaryVersionId);
        Assert.Equal(primary.Id, alt1.PrimaryVersionId);
        Assert.Equal(primary.Id, alt2.PrimaryVersionId);
        Assert.Equal(
            new[] { alt1.Id, other.Id, alt2.Id }.OrderBy(x => x),
            primary.LinkedAlternateVersions.Select(l => l.ItemId!.Value).OrderBy(x => x));
    }

    [Fact]
    public async Task MergeIsSafeToRepeat()
    {
        var a = MovieWithWidth(720);
        var b = MovieWithWidth(1920);
        var merger = new VersionMerger(_lib.Manager.Object);

        await merger.MergeAsync(new Video[] { a, b }, CancellationToken.None);
        await merger.MergeAsync(new Video[] { a, b }, CancellationToken.None);

        Assert.Single(b.LinkedAlternateVersions);
    }

    [Fact]
    public async Task NeedsAtLeastTwoItems()
    {
        var a = MovieWithWidth(720);
        await Assert.ThrowsAsync<ArgumentException>(() => new VersionMerger(_lib.Manager.Object).MergeAsync(new Video[] { a }, CancellationToken.None));
    }

    [Fact]
    public async Task StopsWhenCancelled()
    {
        var a = MovieWithWidth(720);
        var b = MovieWithWidth(1920);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new VersionMerger(_lib.Manager.Object).MergeAsync(new Video[] { a, b }, cts.Token));
        Assert.Null(a.PrimaryVersionId);
    }
}
