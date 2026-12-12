using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FinFold.History;
using FinFold.Playlists;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Entities;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace FinFold.Tests;

/// <summary>Collections (box sets) get the same protection as playlists.</summary>
public sealed class CollectionGuardTests : IDisposable
{
    private readonly FakeLibrary _lib = new();
    private readonly FakePlaylists _lists;
    private readonly PlaylistSnapshot _snapshot;
    private readonly Mock<PlaylistGuardOptions> _options = new() { CallBase = true };
    private readonly string _dataPath = Path.Combine(Path.GetTempPath(), "finfold-tests-" + Guid.NewGuid().ToString("N"));
    private readonly HistoryStore _history = new((string?)null);
    private readonly PlaylistGuard _guard;

    public CollectionGuardTests()
    {
        _lists = new FakePlaylists(_lib);
        _snapshot = new PlaylistSnapshot(_lib.Manager.Object, _lists.LinkedChildren.Object);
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
        return new PlaylistGuard(_lib.Manager.Object, _lists.Manager.Object, _snapshot, _options.Object, paths.Object, NullLogger<PlaylistGuard>.Instance, _history, _lists.Collections.Object);
    }

    private Task Remove(BaseItem item)
    {
        _lists.DeleteItem(item);
        return _guard.OnItemRemovedAsync(item);
    }

    [Fact]
    public async Task UpgradeAlreadyInLibraryIsPutBackInTheCollection()
    {
        var other = _lib.Movie("Heat 2", 2026, null, ("Imdb", "tt0000002"));
        var old = _lib.Movie("Heat", 1995, null, ("Imdb", "tt0113277"));
        var c = _lists.CreateCollection("Heat Collection", old, other);
        _guard.Start();
        var upgrade = _lib.Movie("Heat", 1995, null, ("Imdb", "tt0113277"));

        await Remove(old);

        Assert.Equal(new[] { other.Id, upgrade.Id }.OrderBy(i => i), _lists.Entries[c.Id].OrderBy(i => i));
        Assert.Equal(0, _guard.PendingCount);
        _lists.Manager.Verify(m => m.AddItemToPlaylistAsync(It.IsAny<Guid>(), It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<int?>(), It.IsAny<Guid>()), Times.Never);
    }

    [Fact]
    public async Task UpgradeArrivingLaterIsPutBackWhenItShowsUp()
    {
        var old = _lib.Movie("Alien", 1979, null, ("Imdb", "tt0078748"));
        var c = _lists.CreateCollection("Alien Collection", old);
        _guard.Start();

        await Remove(old);
        Assert.Empty(_lists.Entries[c.Id]);
        var pending = Assert.Single(await _guard.GetPendingAsync());
        Assert.Equal(RepairContainer.Collection, pending.Container);

        var upgrade = _lib.Movie("Alien", 1979, null, ("Imdb", "tt0078748"));
        await _guard.OnItemChangedAsync(upgrade);

        Assert.Equal(new[] { upgrade.Id }, _lists.Entries[c.Id]);
        Assert.Equal(0, _guard.PendingCount);
    }

    [Fact]
    public async Task ItemInBothAPlaylistAndACollectionIsPutBackInBoth()
    {
        var old = _lib.Movie("Heat", 1995, null, ("Imdb", "tt0113277"));
        var x = _lib.Movie("X", 2000);
        var p = _lists.Create("Mix", x, old);
        var c = _lists.CreateCollection("Crime", old);
        _guard.Start();
        var upgrade = _lib.Movie("Heat", 1995, null, ("Imdb", "tt0113277"));

        await Remove(old);

        Assert.Equal(new[] { x.Id, upgrade.Id }, _lists.Entries[p.Id]);
        Assert.Equal(new[] { upgrade.Id }, _lists.Entries[c.Id]);
    }

    [Fact]
    public async Task CollectionsCanBeTurnedOffSeparately()
    {
        _options.Setup(o => o.CollectionsEnabled).Returns(false);
        var old = _lib.Movie("Heat", 1995, null, ("Imdb", "tt0113277"));
        var p = _lists.Create("Mix", old);
        var c = _lists.CreateCollection("Crime", old);
        _guard.Start();
        var upgrade = _lib.Movie("Heat", 1995, null, ("Imdb", "tt0113277"));

        await Remove(old);

        Assert.Equal(new[] { upgrade.Id }, _lists.Entries[p.Id]);
        Assert.Empty(_lists.Entries[c.Id]);
        Assert.Equal(0, _guard.PendingCount);
    }

    [Fact]
    public async Task PlaylistsOffStillProtectsCollections()
    {
        _options.Setup(o => o.Enabled).Returns(false);
        var old = _lib.Movie("Heat", 1995, null, ("Imdb", "tt0113277"));
        var p = _lists.Create("Mix", old);
        var c = _lists.CreateCollection("Crime", old);
        _guard.Start();
        var upgrade = _lib.Movie("Heat", 1995, null, ("Imdb", "tt0113277"));

        await Remove(old);

        Assert.Empty(_lists.Entries[p.Id]);
        Assert.Equal(new[] { upgrade.Id }, _lists.Entries[c.Id]);
    }

    [Fact]
    public async Task AlreadyInTheCollectionIsNotAddedAgain()
    {
        var old = _lib.Movie("Heat", 1995, null, ("Imdb", "tt0113277"));
        var upgrade = _lib.Movie("Heat", 1995, null, ("Imdb", "tt0113277"));
        var c = _lists.CreateCollection("Crime", old, upgrade);
        _guard.Start();

        await Remove(old);

        Assert.Equal(new[] { upgrade.Id }, _lists.Entries[c.Id]);
        _lists.Collections.Verify(m => m.AddToCollectionAsync(It.IsAny<Guid>(), It.IsAny<IEnumerable<Guid>>()), Times.Never);
        Assert.Empty(_history.Read().PlaylistRepairs);
    }

    [Fact]
    public async Task StaleCachedCollectionIsSyncedBeforeAdding()
    {
        var keep = _lib.Movie("Keep", 2000);
        var old = _lib.Movie("Heat", 1995, null, ("Imdb", "tt0113277"));
        var c = _lists.CreateCollection("Crime", keep, old);
        c.LinkedChildren = [LinkedChild.Create(keep), LinkedChild.Create(old)];
        _guard.Start();
        var upgrade = _lib.Movie("Heat", 1995, null, ("Imdb", "tt0113277"));

        await Remove(old);

        Assert.DoesNotContain(c.LinkedChildren, lc => lc.ItemId == old.Id);
        Assert.Contains(c.LinkedChildren, lc => lc.ItemId == keep.Id);
        Assert.Contains(upgrade.Id, _lists.Entries[c.Id]);
    }

    [Fact]
    public async Task DeletedCollectionDropsItsWaitingEntries()
    {
        var old = _lib.Movie("Heat", 1995, null, ("Imdb", "tt0113277"));
        var c = _lists.CreateCollection("Crime", old);
        _guard.Start();
        await Remove(old);
        Assert.Equal(1, _guard.PendingCount);

        _lib.Items.Remove(c);
        await _guard.OnItemRemovedAsync(c);
        await _guard.RepairAllAsync(CancellationToken.None);

        Assert.Equal(0, _guard.PendingCount);
    }

    [Fact]
    public async Task RestoreIsRecordedAsACollectionInTheHistory()
    {
        var old = _lib.Movie("Heat", 1995, null, ("Imdb", "tt0113277"));
        var c = _lists.CreateCollection("Crime", old);
        _guard.Start();
        var upgrade = _lib.Movie("Heat", 1995, "/media/movies/Heat (1995)/Heat 4K.mkv", ("Imdb", "tt0113277"));

        await Remove(old);

        var repair = Assert.Single(_history.Read().PlaylistRepairs);
        Assert.Equal(RepairContainer.Collection, repair.Container);
        Assert.Equal(PlaylistRepairOutcome.Restored, repair.Outcome);
        Assert.Equal(c.Id, repair.PlaylistId);
        Assert.Equal("Crime", repair.PlaylistName);
        Assert.Equal(upgrade.Id, repair.NewItemId);
        Assert.Equal(upgrade.Path, repair.NewItemPath);
    }

    [Fact]
    public async Task GivingUpOnACollectionEntryIsRecordedAsACollection()
    {
        var old = _lib.Movie("Heat", 1995, null, ("Imdb", "tt0113277"));
        _lists.CreateCollection("Crime", old);
        _guard.Start();
        await Remove(old);

        var saved = JsonSerializer.Deserialize<List<OrphanedEntry>>(File.ReadAllText(OrphanFile))!;
        saved.Single().RemovedUtc = DateTime.UtcNow.AddDays(-31);
        File.WriteAllText(OrphanFile, JsonSerializer.Serialize(saved));
        using var guard = NewGuard();
        guard.Start();

        await guard.RepairAllAsync(CancellationToken.None);

        var repair = Assert.Single(_history.Read().PlaylistRepairs);
        Assert.Equal(PlaylistRepairOutcome.GaveUp, repair.Outcome);
        Assert.Equal(RepairContainer.Collection, repair.Container);
    }

    [Fact]
    public void OrphansSavedBeforeCollectionsExistedLoadAsPlaylists()
    {
        var json = "[{\"PlaylistId\":\"" + Guid.NewGuid() + "\",\"Position\":0,\"OldItemId\":\"" + Guid.NewGuid() + "\",\"Fingerprint\":{\"Kind\":5,\"Name\":\"Heat\"}}]";
        var entry = Assert.Single(JsonSerializer.Deserialize<List<OrphanedEntry>>(json)!);
        Assert.Equal(RepairContainer.Playlist, entry.Container);
    }
}
