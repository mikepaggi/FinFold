using System;
using System.IO;
using System.Linq;
using FinFold.History;
using Xunit;

namespace FinFold.Tests;

public sealed class HistoryStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "finfold-history-" + Guid.NewGuid().ToString("N"));
    private DateTime _now = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    private string File_ => Path.Combine(_dir, "finfold", "history.json");

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }
    }

    private HistoryStore Store() => new(File_, null, () => _now);

    private MergeRunRecord Run(bool dryRun = false) => new() { FinishedUtc = _now, DryRun = dryRun, Trigger = MergeTrigger.LibraryScan, Scanned = 10, GroupsMerged = 1, ItemsFolded = 1 };

    private MergeRecord Merge(string name, bool dryRun = false) => new()
    {
        TimeUtc = _now,
        DryRun = dryRun,
        Kind = "Movie",
        Trigger = MergeTrigger.LibraryScan,
        Primary = new ItemRef { Id = Guid.NewGuid(), Name = name, Path = $"/m/{name}.mkv" },
        Merged = [new ItemRef { Id = Guid.NewGuid(), Name = name, Path = $"/m/{name} 4K.mkv" }],
    };

    private PlaylistRepairRecord Repair(string item) => new() { TimeUtc = _now, Outcome = PlaylistRepairOutcome.Restored, PlaylistId = Guid.NewGuid(), PlaylistName = "Mix", Position = 1, ItemName = item };

    [Fact]
    public void StartsEmptyWithoutAFile()
    {
        var h = Store().Read();
        Assert.Empty(h.Runs);
        Assert.Empty(h.Merges);
        Assert.Empty(h.PlaylistRepairs);
    }

    [Fact]
    public void NewestComesFirst()
    {
        var store = Store();
        store.RecordRun(Run(), [Merge("Alien")]);
        _now = _now.AddMinutes(5);
        store.RecordRun(Run(), [Merge("Heat")]);
        store.RecordPlaylistRepair(Repair("One"));
        store.RecordPlaylistRepair(Repair("Two"));

        var h = store.Read();
        Assert.Equal(new[] { "Heat", "Alien" }, h.Merges.Select(m => m.Primary.Name));
        Assert.Equal(new[] { "Two", "One" }, h.PlaylistRepairs.Select(p => p.ItemName));
        Assert.Equal(2, h.Runs.Count);
    }

    [Fact]
    public void SurvivesARestart()
    {
        var merge = Merge("Alien");
        var store = Store();
        store.RecordRun(Run(), [merge]);
        store.RecordPlaylistRepair(Repair("Heat"));

        var h = Store().Read();
        var saved = Assert.Single(h.Merges);
        Assert.Equal(merge.Primary.Id, saved.Primary.Id);
        Assert.Equal(merge.Merged[0].Path, saved.Merged[0].Path);
        Assert.Equal(MergeTrigger.LibraryScan, saved.Trigger);
        Assert.Equal("Heat", Assert.Single(h.PlaylistRepairs).ItemName);
        Assert.Single(h.Runs);
        Assert.Contains("\"LibraryScan\"", File.ReadAllText(File_), StringComparison.Ordinal); // enums saved by name
    }

    [Fact]
    public void KeepsAtMostTheCap()
    {
        var store = Store();
        for (var i = 0; i < HistoryStore.MaxEntries + 20; i++)
        {
            _now = _now.AddSeconds(1);
            store.RecordPlaylistRepair(Repair("Item " + i));
            store.RecordRun(Run(), [Merge("Movie " + i)]);
        }

        var h = store.Read();
        Assert.Equal(HistoryStore.MaxEntries, h.Merges.Count);
        Assert.Equal(HistoryStore.MaxEntries, h.PlaylistRepairs.Count);
        Assert.Equal(HistoryStore.MaxRuns, h.Runs.Count);
        Assert.Equal("Movie " + (HistoryStore.MaxEntries + 19), h.Merges[0].Primary.Name); // the newest survive
    }

    [Fact]
    public void DropsEntriesOlderThanTheAgeLimit()
    {
        var store = Store();
        store.RecordRun(Run(), [Merge("Old")]);
        store.RecordPlaylistRepair(Repair("Old"));

        _now = _now.AddDays(HistoryStore.MaxAgeDays + 1);
        store.RecordRun(Run(), [Merge("New")]);

        var h = store.Read();
        Assert.Equal("New", Assert.Single(h.Merges).Primary.Name);
        Assert.Single(h.Runs);
        Assert.Empty(h.PlaylistRepairs);
    }

    [Fact]
    public void DryRunReplacesTheLastDryRunButKeepsRealMerges()
    {
        var store = Store();
        store.RecordRun(Run(), [Merge("Real")]);
        store.RecordRun(Run(dryRun: true), [Merge("Alien", true), Merge("Heat", true)]);
        store.RecordRun(Run(dryRun: true), [Merge("Alien", true)]);

        var h = store.Read();
        Assert.Equal(new[] { "Alien", "Real" }, h.Merges.Select(m => m.Primary.Name));
        Assert.Equal(3, h.Runs.Count); // every pass is still listed
    }

    [Fact]
    public void ClearForgetsEverythingOnDiskToo()
    {
        var store = Store();
        store.RecordRun(Run(), [Merge("Alien")]);
        store.RecordPlaylistRepair(Repair("Heat"));

        store.Clear();

        Assert.Empty(store.Read().Merges);
        var reloaded = Store().Read();
        Assert.Empty(reloaded.Merges);
        Assert.Empty(reloaded.PlaylistRepairs);
        Assert.Empty(reloaded.Runs);
    }

    [Fact]
    public void ReadReturnsACopy()
    {
        var store = Store();
        store.RecordRun(Run(), [Merge("Alien")]);

        store.Read().Merges.Clear();

        Assert.Single(store.Read().Merges);
    }

    [Fact]
    public void CorruptFileStartsEmpty()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(File_)!);
        File.WriteAllText(File_, "{ not json");

        var store = Store();
        Assert.Empty(store.Read().Merges);

        store.RecordRun(Run(), [Merge("Alien")]); // and can be written again
        Assert.Single(Store().Read().Merges);
    }

    [Fact]
    public void InMemoryStoreWritesNoFile()
    {
        var store = new HistoryStore((string?)null);
        store.RecordRun(Run(), [Merge("Alien")]);
        Assert.Single(store.Read().Merges);
        Assert.False(Directory.Exists(_dir));
    }
}
