using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FinFold.Configuration;
using FinFold.Merging;
using FinFold.Triggers;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace FinFold.Tests;

/// <summary>A duplicate that gets merged must not show up again under "Recently added" / "Latest".</summary>
public class DateAddedTests
{
    private static readonly DateTime Original = new(2024, 3, 1, 20, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Today = new(2026, 12, 13, 9, 0, 0, DateTimeKind.Utc);

    private readonly FakeLibrary _lib = new();
    private readonly Mock<IMediaSourceManager> _media = new() { DefaultValue = DefaultValue.Empty };
    private readonly PluginConfiguration _config = new();

    public DateAddedTests()
    {
        BaseItem.MediaSourceManager = _media.Object;
    }

    private Movie Heat(int width, DateTime added)
    {
        var m = _lib.Movie("Heat", 1995, null, ("Tmdb", "949"));
        m.DateCreated = added;
        m.DefaultVideoStreamIndex = 0;
        _media.Setup(s => s.GetMediaStreams(It.Is<MediaStreamQuery>(q => q.ItemId == m.Id)))
            .Returns(new List<MediaStream> { new() { Type = MediaStreamType.Video, Width = width } });
        return m;
    }

    private Task<MergeReport> Run()
        => new MergeService(_lib.Manager.Object, new Mock<IFileSystem>().Object, NullLogger<MergeService>.Instance, () => _config)
            .RunAsync(null, CancellationToken.None);

    [Fact]
    public async Task NewBetterCopyBecomesPrimaryButKeepsTheOriginalDate()
    {
        var old = Heat(1920, Original);
        var added = Heat(3840, Today);

        await Run();

        Assert.Equal(added.Id, old.PrimaryVersionId); // the 4K copy is the primary
        Assert.Null(added.PrimaryVersionId);
        Assert.Equal(Original, added.DateCreated);
        Assert.Equal(Original, old.DateCreated);
    }

    [Fact]
    public async Task NewWorseCopyAddedAsVersionKeepsTheOriginalDate()
    {
        var old = Heat(3840, Original);
        var added = Heat(720, Today);

        await Run();

        Assert.Equal(old.Id, added.PrimaryVersionId);
        Assert.Equal(Original, old.DateCreated);

        // Versions in another folder of the same library are still listed by Jellyfin, so they need the old date too.
        Assert.Equal(Original, added.DateCreated);
    }

    [Fact]
    public async Task CopyAddedToAnAlreadyMergedMovieKeepsTheOriginalDate()
    {
        var primary = Heat(1920, Original);
        var version = Heat(720, Original.AddDays(10));
        version.SetPrimaryVersionId(primary.Id);
        primary.LinkedAlternateVersions = new[] { new LinkedChild { ItemId = version.Id, Type = LinkedChildType.LinkedAlternateVersion } };
        var added = Heat(3840, Today);

        await Run();

        Assert.Equal(primary.Id, added.PrimaryVersionId);
        Assert.All(new[] { primary, version, added }, m => Assert.Equal(Original, m.DateCreated));
    }

    [Fact]
    public async Task GroupsMergedEarlierAreFixedOnTheNextRun()
    {
        // Merged before this setting existed (or by hand with "Merge versions"): the new 4K copy is the primary.
        var primary = Heat(3840, Today);
        var older = Heat(1920, Original);
        older.SetPrimaryVersionId(primary.Id);
        primary.LinkedAlternateVersions = new[] { new LinkedChild { ItemId = older.Id, Type = LinkedChildType.LinkedAlternateVersion } };

        var report = await Run();

        Assert.Equal(0, report.GroupsMerged);
        Assert.Equal(Original, primary.DateCreated);
        Assert.Equal(Original, older.DateCreated);
    }

    [Fact]
    public async Task EpisodesKeepTheOriginalDateToo()
    {
        var show = _lib.Series("Severance", ("Tvdb", "371980"));
        var first = _lib.Episode(show, 1, 1);
        first.DateCreated = Original;
        var copy = _lib.Episode(show, 1, 1);
        copy.DateCreated = Today;

        await Run();

        Assert.Single(new[] { first, copy }, e => e.PrimaryVersionId.HasValue);
        Assert.Equal(Original, first.DateCreated);
        Assert.Equal(Original, copy.DateCreated);
    }

    [Fact]
    public async Task DryRunLeavesDatesAlone()
    {
        _config.DryRun = true;
        var old = Heat(1920, Original);
        var added = Heat(3840, Today);

        await Run();

        Assert.Equal(Today, added.DateCreated);
        Assert.Equal(Original, old.DateCreated);
    }

    [Fact]
    public async Task SettingOffLeavesDatesAlone()
    {
        _config.KeepOriginalDateAdded = false;
        var old = Heat(1920, Original);
        var added = Heat(3840, Today);

        await Run();

        Assert.Equal(added.Id, old.PrimaryVersionId);
        Assert.Equal(Today, added.DateCreated);
    }

    [Fact]
    public async Task UnknownDatesAreIgnored()
    {
        var primary = Heat(3840, DateTime.MinValue);
        var added = Heat(720, Today);
        primary.LinkedAlternateVersions = new[] { new LinkedChild { ItemId = added.Id, Type = LinkedChildType.LinkedAlternateVersion } };
        added.SetPrimaryVersionId(primary.Id);

        var changed = await new VersionMerger(_lib.Manager.Object).KeepEarliestDateAddedAsync(primary, CancellationToken.None);

        // A missing date is not "earlier": the copy must not be pushed back to year 1.
        Assert.Equal(0, changed);
        Assert.Equal(Today, added.DateCreated);
    }

    [Fact]
    public async Task NothingToChangeWritesNothing()
    {
        var primary = Heat(3840, Original);
        var version = Heat(720, Original);
        primary.LinkedAlternateVersions = new[] { new LinkedChild { ItemId = version.Id, Type = LinkedChildType.LinkedAlternateVersion } };

        Assert.Equal(0, await new VersionMerger(_lib.Manager.Object).KeepEarliestDateAddedAsync(primary, CancellationToken.None));
    }

    [Fact]
    public void SettingIsOnByDefault() => Assert.True(new PluginConfiguration().KeepOriginalDateAdded);
}

public class ItemAddedWatcherTests
{
    private readonly FakeLibrary _lib = new();
    private readonly PluginConfiguration _config = new();

    private ItemAddedWatcher Watcher()
        => new(
            _lib.Manager.Object,
            new MergeService(_lib.Manager.Object, new Mock<IFileSystem>().Object, NullLogger<MergeService>.Instance, () => _config),
            NullLogger<ItemAddedWatcher>.Instance,
            () => _config);

    private static ItemChangeEventArgs Change(BaseItem item, ItemUpdateType reason = ItemUpdateType.None)
        => new() { Item = item, UpdateReason = reason };

    [Fact]
    public void MetadataArrivingForANewItemRestartsTheCountdown()
    {
        using var watcher = Watcher();
        var movie = _lib.Movie("Heat", 1995);

        watcher.OnItemAdded(null, Change(movie));
        watcher.OnItemUpdated(null, Change(movie, ItemUpdateType.MetadataDownload));

        Assert.Equal(2, watcher.CountdownStarts);
        Assert.Equal(0, watcher.WaitingForMetadata);
    }

    [Fact]
    public void OtherUpdatesDoNotRestartTheCountdown()
    {
        using var watcher = Watcher();
        var added = _lib.Movie("Heat", 1995);
        var oldMovie = _lib.Movie("Alien", 1979);

        watcher.OnItemAdded(null, Change(added));
        watcher.OnItemUpdated(null, Change(added, ItemUpdateType.MetadataEdit)); // FinFold's own merge writes
        watcher.OnItemUpdated(null, Change(oldMovie, ItemUpdateType.MetadataDownload)); // not new
        watcher.OnItemUpdated(null, Change(added, ItemUpdateType.ImageUpdate));

        Assert.Equal(1, watcher.CountdownStarts);
        Assert.Equal(1, watcher.WaitingForMetadata);
    }

    [Fact]
    public void OnlyTheFirstMetadataUpdateCounts()
    {
        using var watcher = Watcher();
        var movie = _lib.Movie("Heat", 1995);

        watcher.OnItemAdded(null, Change(movie));
        watcher.OnItemUpdated(null, Change(movie, ItemUpdateType.MetadataImport));
        watcher.OnItemUpdated(null, Change(movie, ItemUpdateType.MetadataDownload));

        Assert.Equal(2, watcher.CountdownStarts);
    }

    [Fact]
    public void NothingHappensWhenTurnedOff()
    {
        _config.MergeWhenItemsAdded = false;
        using var watcher = Watcher();
        var movie = _lib.Movie("Heat", 1995);

        watcher.OnItemAdded(null, Change(movie));
        watcher.OnItemUpdated(null, Change(movie, ItemUpdateType.MetadataDownload));

        Assert.Equal(0, watcher.CountdownStarts);
    }
}
