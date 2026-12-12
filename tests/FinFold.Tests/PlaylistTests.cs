using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FinFold.Api;
using FinFold.History;
using FinFold.Merging;
using FinFold.Playlists;
using Jellyfin.Data.Enums;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Collections;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace FinFold.Tests;

public class ItemFingerprintTests
{
    private static Movie Movie(string name, int? year, string? imdb = null)
    {
        var m = new Movie { Name = name, ProductionYear = year };
        if (imdb is not null)
        {
            m.SetProviderId("Imdb", imdb);
        }

        return m;
    }

    private static MatchStrength Compare(BaseItem a, BaseItem b, bool nameOnly = true)
        => ItemFingerprint.From(a).Compare(ItemFingerprint.From(b), nameOnly);

    [Fact]
    public void SameNameAndYearIsANameMatch() => Assert.Equal(MatchStrength.Name, Compare(Movie("Heat", 1995), Movie("Heat", 1995)));

    [Fact]
    public void DifferentYearIsNoMatch() => Assert.Equal(MatchStrength.None, Compare(Movie("Heat", 1995), Movie("Heat", 1986)));

    [Fact]
    public void NameMatchCanBeTurnedOff() => Assert.Equal(MatchStrength.None, Compare(Movie("Heat", 1995), Movie("Heat", 1995), nameOnly: false));

    [Fact]
    public void SharedProviderIdIsAStrongMatchIgnoringCase()
        => Assert.Equal(MatchStrength.Provider, Compare(Movie("Heat", 1995, "tt0113277"), Movie("Heat (4K)", 1995, "TT0113277"), nameOnly: false));

    [Fact]
    public void ConflictingProviderIdsBeatTheSameName()
        => Assert.Equal(MatchStrength.None, Compare(Movie("Heat", 1995, "tt0113277"), Movie("Heat", 1995, "tt9999999")));

    [Fact]
    public void OneSideWithoutIdsFallsBackToName()
        => Assert.Equal(MatchStrength.Name, Compare(Movie("Heat", 1995, "tt0113277"), Movie("Heat", 1995)));

    [Fact]
    public void EpisodesMatchOnSeasonAndNumberEvenIfTitleChanged()
    {
        var a = new Episode { Name = "Pilot", SeriesName = "The Show", ParentIndexNumber = 1, IndexNumber = 1 };
        var b = new Episode { Name = "S01E01 - Pilot (1080p)", SeriesName = "The Show", ParentIndexNumber = 1, IndexNumber = 1 };
        var c = new Episode { Name = "Pilot", SeriesName = "The Show", ParentIndexNumber = 1, IndexNumber = 2 };
        var otherShow = new Episode { Name = "Pilot", SeriesName = "Other Show", ParentIndexNumber = 1, IndexNumber = 1 };
        Assert.Equal(MatchStrength.Name, Compare(a, b));
        Assert.Equal(MatchStrength.None, Compare(a, c));
        Assert.Equal(MatchStrength.None, Compare(a, otherShow));
    }

    [Fact]
    public void DifferentKindsNeverMatch()
        => Assert.Equal(MatchStrength.None, Compare(new Episode { Name = "Heat", ProductionYear = 1995 }, Movie("Heat", 1995)));

    [Fact]
    public void AudioMatchIgnoresAccentsAndCaseButNeedsSameAlbum()
    {
        var a1 = new Audio { Name = "Café", Album = "Live", Artists = ["Band"] };
        var a2 = new Audio { Name = "cafe", Album = "Live", Artists = ["Band"] };
        var a3 = new Audio { Name = "Café", Album = "Studio", Artists = ["Band"] };
        Assert.Equal(MatchStrength.Name, Compare(a1, a2));
        Assert.Equal(MatchStrength.None, Compare(a1, a3));
    }

    [Fact]
    public void MusicBrainzRecordingIsAStrongMatch()
    {
        var a = new Audio { Name = "Song", Album = "A" };
        var b = new Audio { Name = "Song (Remastered)", Album = "B" };
        a.SetProviderId("MusicBrainzRecording", "8f3471b5-7e6a-48da-86a9-c1c07a0f47ae");
        b.SetProviderId("MusicBrainzRecording", "8f3471b5-7e6a-48da-86a9-c1c07a0f47ae");
        Assert.Equal(MatchStrength.Provider, Compare(a, b, nameOnly: false));
    }

    [Fact]
    public void SeriesIdsAreNotUsedToIdentifyEpisodes()
    {
        var a = new Episode { Name = "One", SeriesName = "S", ParentIndexNumber = 1, IndexNumber = 1 };
        var b = new Episode { Name = "Two", SeriesName = "S", ParentIndexNumber = 1, IndexNumber = 2 };
        a.SetProviderId("TvdbSeries", "1");
        b.SetProviderId("TvdbSeries", "1");
        Assert.Equal(MatchStrength.None, Compare(a, b));
    }

    [Fact]
    public void FingerprintSurvivesJson()
    {
        var json = JsonSerializer.Serialize(new OrphanedEntry { Fingerprint = ItemFingerprint.From(Movie("Heat", 1995, "tt0113277")) });
        var back = JsonSerializer.Deserialize<OrphanedEntry>(json)!;
        Assert.Equal(MatchStrength.Provider, back.Fingerprint.Compare(ItemFingerprint.From(Movie("Heat", 1995, "tt0113277")), true));
    }
}

/// <summary>Playlists kept in memory behind mocked IPlaylistManager and ILinkedChildrenService.</summary>
public sealed class FakePlaylists
{
    private readonly FakeLibrary _lib;

    public FakePlaylists(FakeLibrary lib)
    {
        _lib = lib;
        LinkedChildren.Setup(s => s.GetLinkedChildrenIds(It.IsAny<Guid>(), It.IsAny<int?>()))
            .Returns((Guid id, int? _) => Entries.TryGetValue(id, out var list) ? list.ToList() : new List<Guid>());
        lib.Manager.Setup(m => m.GetItemIds(It.IsAny<InternalItemsQuery>()))
            .Returns(() => Entries.Keys.ToList());
        Manager.Setup(m => m.AddItemToPlaylistAsync(It.IsAny<Guid>(), It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<int?>(), It.IsAny<Guid>()))
            .Returns((Guid playlist, IReadOnlyCollection<Guid> ids, int? pos, Guid _) =>
            {
                Entries[playlist].InsertRange(Math.Min(pos ?? int.MaxValue, Entries[playlist].Count), ids);
                return Task.CompletedTask;
            });
        Collections.Setup(m => m.AddToCollectionAsync(It.IsAny<Guid>(), It.IsAny<IEnumerable<Guid>>()))
            .Returns((Guid collection, IEnumerable<Guid> ids) =>
            {
                Entries[collection].AddRange(ids.Where(id => !Entries[collection].Contains(id)));
                return Task.CompletedTask;
            });
        lib.Manager.Setup(m => m.RerouteLinkedChildReferencesAsync(It.IsAny<Guid>(), It.IsAny<Guid>()))
            .Returns((Guid from, Guid to) =>
            {
                foreach (var list in Entries.Values)
                {
                    for (var i = 0; i < list.Count; i++)
                    {
                        if (list[i] == from)
                        {
                            list[i] = to;
                        }
                    }
                }

                return Task.CompletedTask;
            });
    }

    public Mock<IPlaylistManager> Manager { get; } = new() { DefaultValue = DefaultValue.Empty };

    public Mock<ILinkedChildrenService> LinkedChildren { get; } = new() { DefaultValue = DefaultValue.Empty };

    public Mock<ICollectionManager> Collections { get; } = new() { DefaultValue = DefaultValue.Empty };

    public Dictionary<Guid, List<Guid>> Entries { get; } = new();

    public Playlist Create(string name, params BaseItem[] items)
    {
        var playlist = _lib.Add(new Playlist { Id = Guid.NewGuid(), Name = name });
        Entries[playlist.Id] = items.Select(i => i.Id).ToList();
        return playlist;
    }

    public BoxSet CreateCollection(string name, params BaseItem[] items)
    {
        var collection = _lib.Add(new BoxSet { Id = Guid.NewGuid(), Name = name });
        Entries[collection.Id] = items.Select(i => i.Id).ToList();
        return collection;
    }

    /// <summary>What Jellyfin does when an item is deleted: drop it from the library and every playlist.</summary>
    public void DeleteItem(BaseItem item)
    {
        _lib.Items.Remove(item);
        foreach (var list in Entries.Values)
        {
            list.RemoveAll(id => id == item.Id);
        }
    }
}

public class PlaylistSnapshotTests
{
    private readonly FakeLibrary _lib = new();
    private readonly FakePlaylists _playlists;
    private readonly PlaylistSnapshot _snapshot;

    public PlaylistSnapshotTests()
    {
        _playlists = new FakePlaylists(_lib);
        _snapshot = new PlaylistSnapshot(_lib.Manager.Object, _playlists.LinkedChildren.Object);
    }

    [Fact]
    public void RemembersPositionsAfterTheDatabaseForgets()
    {
        var a = _lib.Movie("A", 2000);
        var b = _lib.Movie("B", 2000);
        var p1 = _playlists.Create("One", a, b);
        var p2 = _playlists.Create("Two", b);

        Assert.Equal(2, _snapshot.RebuildAll());
        _playlists.DeleteItem(b);

        var entries = _snapshot.FindEntries(b.Id).OrderBy(e => e.Position).ToList();
        Assert.Equal(2, entries.Count);
        Assert.Contains((p1.Id, 1), entries);
        Assert.Contains((p2.Id, 0), entries);
    }

    [Fact]
    public void FindsAnItemListedTwice()
    {
        var a = _lib.Movie("A", 2000);
        var p = _playlists.Create("Twice", a, _lib.Movie("B", 2000), a);
        _snapshot.RebuildAll();
        Assert.Equal(new[] { (p.Id, 0), (p.Id, 2) }, _snapshot.FindEntries(a.Id));
    }

    [Fact]
    public void RefreshAndForget()
    {
        var a = _lib.Movie("A", 2000);
        var p = _playlists.Create("P");
        _snapshot.RebuildAll();
        Assert.Empty(_snapshot.FindEntries(a.Id));

        _playlists.Entries[p.Id].Add(a.Id);
        _snapshot.Refresh(p.Id);
        Assert.Single(_snapshot.FindEntries(a.Id));

        _snapshot.Forget(p.Id);
        Assert.Empty(_snapshot.FindEntries(a.Id));
    }
}

public class PlaylistRepointerTests
{
    [Fact]
    public async Task MovesEntriesAndRefreshesTheSnapshot()
    {
        var lib = new FakeLibrary();
        var playlists = new FakePlaylists(lib);
        var snapshot = new PlaylistSnapshot(lib.Manager.Object, playlists.LinkedChildren.Object);
        var old = lib.Movie("Heat", 1995);
        var keep = lib.Movie("Heat", 1995);
        var p = playlists.Create("P", old);
        snapshot.RebuildAll();

        await new PlaylistRepointer(lib.Manager.Object, snapshot).RepointAsync(old.Id, keep.Id);

        Assert.Equal(new[] { keep.Id }, playlists.Entries[p.Id]);
        Assert.Empty(snapshot.FindEntries(old.Id));
        Assert.Single(snapshot.FindEntries(keep.Id));
    }

    [Fact]
    public async Task SameIdDoesNothing()
    {
        var lib = new FakeLibrary();
        var playlists = new FakePlaylists(lib);
        var snapshot = new PlaylistSnapshot(lib.Manager.Object, playlists.LinkedChildren.Object);
        var id = Guid.NewGuid();

        await new PlaylistRepointer(lib.Manager.Object, snapshot).RepointAsync(id, id);

        lib.Manager.Verify(m => m.RerouteLinkedChildReferencesAsync(It.IsAny<Guid>(), It.IsAny<Guid>()), Times.Never);
    }
}

public sealed class PlaylistGuardTests : IDisposable
{
    private readonly FakeLibrary _lib = new();
    private readonly FakePlaylists _playlists;
    private readonly PlaylistSnapshot _snapshot;
    private readonly Mock<PlaylistGuardOptions> _options = new() { CallBase = true };
    private readonly string _dataPath = Path.Combine(Path.GetTempPath(), "finfold-tests-" + Guid.NewGuid().ToString("N"));
    private readonly HistoryStore _history = new((string?)null);
    private readonly PlaylistGuard _guard;

    public PlaylistGuardTests()
    {
        _playlists = new FakePlaylists(_lib);
        _snapshot = new PlaylistSnapshot(_lib.Manager.Object, _playlists.LinkedChildren.Object);
        _guard = NewGuard();
    }

    private string OrphanFile => Path.Combine(_dataPath, "finfold", "playlist-orphans.json");

    public void Dispose()
    {
        _guard.Dispose();
        if (Directory.Exists(_dataPath))
        {
            Directory.Delete(_dataPath, true);
        }
    }

    private PlaylistGuard NewGuard()
    {
        var paths = new Mock<IApplicationPaths>();
        paths.Setup(p => p.DataPath).Returns(_dataPath);
        return new PlaylistGuard(_lib.Manager.Object, _playlists.Manager.Object, _snapshot, _options.Object, paths.Object, NullLogger<PlaylistGuard>.Instance, _history, _playlists.Collections.Object);
    }

    /// <summary>Jellyfin deletes the item (and its playlist rows) and then raises ItemRemoved.</summary>
    private Task Remove(BaseItem item)
    {
        _playlists.DeleteItem(item);
        return _guard.OnItemRemovedAsync(item);
    }

    [Fact]
    public async Task UpgradeAlreadyInLibraryIsPutBackAtTheSamePosition()
    {
        var before = _lib.Movie("Before", 2000);
        var old = _lib.Movie("Heat", 1995, null, ("Imdb", "tt0113277"));
        var after = _lib.Movie("After", 2000);
        var p = _playlists.Create("Mix", before, old, after);
        _guard.Start();
        var upgrade = _lib.Movie("Heat", 1995, null, ("Imdb", "tt0113277"));

        await Remove(old);

        Assert.Equal(new[] { before.Id, upgrade.Id, after.Id }, _playlists.Entries[p.Id]);
        Assert.Equal(0, _guard.PendingCount);
    }

    [Fact]
    public async Task UpgradeArrivingLaterIsPutBackWhenItShowsUp()
    {
        var old = _lib.Movie("Heat", 1995, null, ("Imdb", "tt0113277"));
        var other = _lib.Movie("Other", 2000);
        var p = _playlists.Create("Mix", old, other);
        _guard.Start();

        await Remove(old);
        Assert.Equal(1, _guard.PendingCount);
        Assert.Equal(new[] { other.Id }, _playlists.Entries[p.Id]);

        var upgrade = _lib.Movie("Heat", 1995, null, ("Imdb", "tt0113277"));
        await _guard.OnItemChangedAsync(upgrade);

        Assert.Equal(new[] { upgrade.Id, other.Id }, _playlists.Entries[p.Id]);
        Assert.Equal(0, _guard.PendingCount);
    }

    [Fact]
    public async Task EveryPlaylistAndPositionIsRestored()
    {
        var old = _lib.Movie("Heat", 1995, null, ("Imdb", "tt0113277"));
        var x = _lib.Movie("X", 2000);
        var p1 = _playlists.Create("One", old);
        var p2 = _playlists.Create("Two", x, old);
        _guard.Start();
        var upgrade = _lib.Movie("Heat", 1995, null, ("Imdb", "tt0113277"));

        await Remove(old);

        Assert.Equal(new[] { upgrade.Id }, _playlists.Entries[p1.Id]);
        Assert.Equal(new[] { x.Id, upgrade.Id }, _playlists.Entries[p2.Id]);
    }

    [Fact]
    public async Task PointsAtThePrimaryVersionNotAHiddenCopy()
    {
        var old = _lib.Movie("Heat", 1995, null, ("Imdb", "tt0113277"));
        var p = _playlists.Create("P", old);
        _guard.Start();
        var primary = _lib.Movie("Heat", 1995, null, ("Imdb", "tt0113277"));
        var hidden = _lib.Movie("Heat", 1995, null, ("Imdb", "tt0113277"));
        hidden.SetPrimaryVersionId(primary.Id);

        await Remove(old);

        Assert.Equal(new[] { primary.Id }, _playlists.Entries[p.Id]);
    }

    [Fact]
    public async Task AlreadyThereIsNotAddedTwice()
    {
        var old = _lib.Movie("Heat", 1995, null, ("Imdb", "tt0113277"));
        var upgrade = _lib.Movie("Heat", 1995, null, ("Imdb", "tt0113277"));
        var p = _playlists.Create("P", old, upgrade);
        _guard.Start();

        await Remove(old);

        Assert.Equal(new[] { upgrade.Id }, _playlists.Entries[p.Id]);
        Assert.Equal(0, _guard.PendingCount);
    }

    [Fact]
    public async Task AmbiguousNameOnlyMatchIsLeftAlone()
    {
        var old = _lib.Movie("Heat", 1995);
        var p = _playlists.Create("P", old);
        _guard.Start();
        _lib.Movie("Heat", 1995);
        _lib.Movie("Heat", 1995);

        await Remove(old);

        Assert.Empty(_playlists.Entries[p.Id]);
        Assert.Equal(1, _guard.PendingCount);
    }

    [Fact]
    public async Task SingleNameOnlyMatchIsUsedUnlessTurnedOff()
    {
        var old = _lib.Movie("Home Movie", 2001);
        var p = _playlists.Create("P", old);
        _guard.Start();
        _options.Setup(o => o.AllowNameOnlyMatch).Returns(false);
        var copy = _lib.Movie("Home Movie", 2001);

        await Remove(old);
        Assert.Empty(_playlists.Entries[p.Id]);

        _options.Setup(o => o.AllowNameOnlyMatch).Returns(true);
        await _guard.OnItemChangedAsync(copy);
        Assert.Equal(new[] { copy.Id }, _playlists.Entries[p.Id]);
    }

    [Fact]
    public async Task EpisodeReplacedUnderANewTitleIsFound()
    {
        var show = _lib.Series("The Show");
        var old = _lib.Episode(show, 1, 1, "Pilot");
        var p = _playlists.Create("P", old);
        _guard.Start();
        var upgrade = _lib.Episode(show, 1, 1, "S01E01 Pilot 1080p");
        _lib.Episode(show, 1, 2, "Pilot");

        await Remove(old);

        Assert.Equal(new[] { upgrade.Id }, _playlists.Entries[p.Id]);
    }

    [Fact]
    public async Task DisabledGuardDoesNothing()
    {
        _options.Setup(o => o.Enabled).Returns(false);
        var old = _lib.Movie("Heat", 1995, null, ("Imdb", "tt0113277"));
        var p = _playlists.Create("P", old);
        _guard.Start();
        _lib.Movie("Heat", 1995, null, ("Imdb", "tt0113277"));

        await Remove(old);

        Assert.Empty(_playlists.Entries[p.Id]);
        Assert.Equal(0, _guard.PendingCount);
    }

    [Fact]
    public async Task ItemsNotInAnyPlaylistAreIgnored()
    {
        var loose = _lib.Movie("Loose", 2000);
        _guard.Start();
        await Remove(loose);
        Assert.Equal(0, _guard.PendingCount);
        Assert.False(File.Exists(OrphanFile));
    }

    [Fact]
    public async Task PendingEntriesSurviveARestart()
    {
        var old = _lib.Movie("Heat", 1995, null, ("Imdb", "tt0113277"));
        var p = _playlists.Create("P", old);
        _guard.Start();
        await Remove(old);
        Assert.True(File.Exists(OrphanFile));

        using var restarted = NewGuard();
        restarted.Start();
        Assert.Equal(1, restarted.PendingCount);

        var upgrade = _lib.Movie("Heat", 1995, null, ("Imdb", "tt0113277"));
        await restarted.OnItemChangedAsync(upgrade);
        Assert.Equal(new[] { upgrade.Id }, _playlists.Entries[p.Id]);
    }

    [Fact]
    public async Task RepairGivesUpOnOldEntriesAndRestoresTheRest()
    {
        var oldEntry = _lib.Movie("Heat", 1995, null, ("Imdb", "tt0113277"));
        var freshEntry = _lib.Movie("Alien", 1979, null, ("Imdb", "tt0078748"));
        var p = _playlists.Create("P", oldEntry, freshEntry);
        _guard.Start();
        await Remove(oldEntry);
        await Remove(freshEntry);

        // Age the first entry past the 30-day default.
        var saved = JsonSerializer.Deserialize<List<OrphanedEntry>>(File.ReadAllText(OrphanFile))!;
        saved.Single(o => o.OldItemId == oldEntry.Id).RemovedUtc = DateTime.UtcNow.AddDays(-31);
        File.WriteAllText(OrphanFile, JsonSerializer.Serialize(saved));
        using var guard = NewGuard();
        guard.Start();
        _lib.Movie("Heat", 1995, null, ("Imdb", "tt0113277"));
        var alien = _lib.Movie("Alien", 1979, null, ("Imdb", "tt0078748"));

        var restored = await guard.RepairAllAsync(CancellationToken.None);

        Assert.Equal(1, restored);
        Assert.Equal(new[] { alien.Id }, _playlists.Entries[p.Id]);
        Assert.Equal(0, guard.PendingCount);
    }

    [Fact]
    public async Task RestoredEntryIsRecordedInTheHistory()
    {
        var before = _lib.Movie("Before", 2000);
        var old = _lib.Movie("Heat", 1995, null, ("Imdb", "tt0113277"));
        var p = _playlists.Create("Mix", before, old);
        _guard.Start();
        var upgrade = _lib.Movie("Heat", 1995, "/media/movies/Heat (1995)/Heat 4K.mkv", ("Imdb", "tt0113277"));

        await Remove(old);

        var repair = Assert.Single(_history.Read().PlaylistRepairs);
        Assert.Equal(PlaylistRepairOutcome.Restored, repair.Outcome);
        Assert.Equal(p.Id, repair.PlaylistId);
        Assert.Equal("Mix", repair.PlaylistName);
        Assert.Equal(2, repair.Position);
        Assert.Equal(old.Id, repair.OldItemId);
        Assert.Equal(upgrade.Id, repair.NewItemId);
        Assert.Equal(upgrade.Path, repair.NewItemPath);
    }

    [Fact]
    public async Task EntryWaitingForAReplacementIsNotHistoryYet()
    {
        var old = _lib.Movie("Heat", 1995, null, ("Imdb", "tt0113277"));
        var p = _playlists.Create("P", old);
        _guard.Start();

        await Remove(old);

        Assert.Empty(_history.Read().PlaylistRepairs);
        var pending = Assert.Single(await _guard.GetPendingAsync());
        Assert.Equal(p.Id, pending.PlaylistId);
        Assert.Equal(old.Id, pending.OldItemId);
    }

    [Fact]
    public async Task EntryAlreadyBackIsNotRecorded()
    {
        var old = _lib.Movie("Heat", 1995, null, ("Imdb", "tt0113277"));
        var upgrade = _lib.Movie("Heat", 1995, null, ("Imdb", "tt0113277"));
        var p = _playlists.Create("P", old, upgrade);
        _guard.Start();

        await Remove(old);

        Assert.Equal(new[] { upgrade.Id }, _playlists.Entries[p.Id]);
        Assert.Empty(_history.Read().PlaylistRepairs);
    }

    [Fact]
    public async Task GivingUpIsRecordedInTheHistory()
    {
        var old = _lib.Movie("Heat", 1995, null, ("Imdb", "tt0113277"));
        _playlists.Create("P", old);
        _guard.Start();
        await Remove(old);

        var saved = JsonSerializer.Deserialize<List<OrphanedEntry>>(File.ReadAllText(OrphanFile))!;
        saved[0].RemovedUtc = DateTime.UtcNow.AddDays(-31);
        File.WriteAllText(OrphanFile, JsonSerializer.Serialize(saved));
        using var guard = NewGuard();
        guard.Start();

        await guard.RepairAllAsync(CancellationToken.None);

        var repair = Assert.Single(_history.Read().PlaylistRepairs);
        Assert.Equal(PlaylistRepairOutcome.GaveUp, repair.Outcome);
        Assert.Equal("Heat", repair.ItemName);
        Assert.Equal("P", repair.PlaylistName);
        Assert.Null(repair.NewItemId);
    }

    [Fact]
    public async Task HistoryApiShowsRepairsAndWaitingEntries()
    {
        var restored = _lib.Movie("Heat", 1995, null, ("Imdb", "tt0113277"));
        var waiting = _lib.Movie("Alien", 1979, null, ("Imdb", "tt0078748"));
        var p = _playlists.Create("Mix", restored, waiting);
        _guard.Start();
        _lib.Movie("Heat", 1995, null, ("Imdb", "tt0113277"));
        await Remove(restored);
        await Remove(waiting);

        var merge = new MergeService(_lib.Manager.Object, Mock.Of<MediaBrowser.Model.IO.IFileSystem>(), NullLogger<MergeService>.Instance, () => new FinFold.Configuration.PluginConfiguration(), _history);
        var controller = new FinFoldController(_history, merge, _guard, _options.Object, _lib.Manager.Object);
        var response = (await controller.GetHistory()).Value!;

        Assert.False(response.MergeRunning);
        Assert.Equal("Heat", Assert.Single(response.PlaylistRepairs).ItemName);
        var pending = Assert.Single(response.PendingPlaylistEntries);
        Assert.Equal("Mix", pending.PlaylistName);
        Assert.Equal(p.Id, pending.PlaylistId);
        Assert.Equal(2, pending.Position);
        Assert.Equal("Alien", pending.ItemName);
        Assert.Equal(pending.RemovedUtc.AddDays(30), pending.GivesUpUtc);

        controller.ClearHistory();
        response = (await controller.GetHistory()).Value!;
        Assert.Empty(response.PlaylistRepairs);
        Assert.Single(response.PendingPlaylistEntries); // clearing history keeps entries still waiting
    }

    [Fact]
    public async Task DeletedPlaylistDropsItsPendingEntries()
    {
        var old = _lib.Movie("Heat", 1995, null, ("Imdb", "tt0113277"));
        var p = _playlists.Create("P", old);
        _guard.Start();
        await Remove(old);
        Assert.Equal(1, _guard.PendingCount);

        _lib.Items.Remove(p);
        await _guard.OnItemRemovedAsync(p);
        await _guard.RepairAllAsync(CancellationToken.None);

        Assert.Equal(0, _guard.PendingCount);
    }

    [Fact]
    public async Task CorruptSaveFileStartsEmpty()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(OrphanFile)!);
        await File.WriteAllTextAsync(OrphanFile, "{ not json");
        _guard.Start();
        Assert.Equal(0, _guard.PendingCount);
    }

    [Fact]
    public async Task RepairTaskRunsTheGuardAndHasADefaultSchedule()
    {
        var task = new RepairPlaylistsTask(_guard);
        _guard.Start();
        var reported = new List<double>();
        await task.ExecuteAsync(new Progress(reported.Add), CancellationToken.None);
        Assert.Equal(100, reported.Last());
        Assert.Single(task.GetDefaultTriggers());
    }

    private sealed class Progress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
