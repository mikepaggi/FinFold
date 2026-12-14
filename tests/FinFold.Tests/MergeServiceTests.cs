using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FinFold.Configuration;
using FinFold.History;
using FinFold.Merging;
using FinFold.Triggers;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace FinFold.Tests;

public class MergeServiceTests
{
    private readonly FakeLibrary _lib = new();
    private readonly Mock<IFileSystem> _fs = new();
    private readonly PluginConfiguration _config = new();
    private readonly HistoryStore _history = new((string?)null);

    public MergeServiceTests()
    {
        _fs.Setup(f => f.ContainsSubPath(It.IsAny<string>(), It.IsAny<string>()))
            .Returns((string parent, string path) => path.StartsWith(parent.TrimEnd('/') + "/", StringComparison.Ordinal));
    }

    private MergeService Service() => new(_lib.Manager.Object, _fs.Object, NullLogger<MergeService>.Instance, () => _config, _history);

    private Task<MergeReport> Run() => Service().RunAsync(null, CancellationToken.None);

    [Fact]
    public async Task MergesDuplicateMovies()
    {
        var a = _lib.Movie("Alien", 1979, null, ("Tmdb", "348"));
        var b = _lib.Movie("Alien", 1979, null, ("Tmdb", "348"));
        var other = _lib.Movie("Aliens", 1986, null, ("Tmdb", "679"));

        var report = await Run();

        Assert.Equal(new MergeReport(3, 1, 1, 0, 0), report);
        Assert.Single(new[] { a, b }, m => m.PrimaryVersionId.HasValue);
        Assert.Null(other.PrimaryVersionId);
    }

    [Fact]
    public async Task MergesDuplicateEpisodesAcrossTwoCopiesOfTheSameShow()
    {
        var show1 = _lib.Series("The Show", ("Tvdb", "81189"));
        var show2 = _lib.Series("The Show (2008)", ("Tvdb", "81189"));
        var e1 = _lib.Episode(show1, 1, 1, "Pilot");
        var e1Copy = _lib.Episode(show2, 1, 1, "S01E01");
        var e2 = _lib.Episode(show1, 1, 2);

        var report = await Run();

        Assert.Equal(1, report.GroupsMerged);
        Assert.Single(new[] { e1, e1Copy }, e => e.PrimaryVersionId.HasValue);
        Assert.Null(e2.PrimaryVersionId);
    }

    [Fact]
    public async Task SecondPassFindsNothingNew()
    {
        _lib.Movie("Alien", 1979, null, ("Tmdb", "348"));
        _lib.Movie("Alien", 1979, null, ("Tmdb", "348"));

        await Run();
        var second = await Run();

        Assert.Equal(0, second.GroupsMerged);
        Assert.Equal(1, second.Scanned); // the hidden copy is no longer a candidate
    }

    [Fact]
    public async Task DryRunChangesNothing()
    {
        _config.DryRun = true;
        var a = _lib.Movie("Alien", 1979, null, ("Tmdb", "348"));
        var b = _lib.Movie("Alien", 1979, null, ("Tmdb", "348"));

        var report = await Run();

        Assert.Equal(0, report.GroupsMerged);
        Assert.Null(a.PrimaryVersionId);
        Assert.Null(b.PrimaryVersionId);
        _lib.Manager.Verify(m => m.UpdateItemAsync(It.IsAny<BaseItem>(), It.IsAny<BaseItem>(), It.IsAny<MediaBrowser.Controller.Library.ItemUpdateType>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task MergeIsRecordedInTheHistory()
    {
        var a = _lib.Movie("Alien", 1979, "/media/movies/Alien/Alien - a.mkv", ("Tmdb", "348"));
        var b = _lib.Movie("Alien", 1979, "/media/movies/Alien/Alien - b.mkv", ("Tmdb", "348"));

        await Service().RunAsync(null, CancellationToken.None, MergeTrigger.NewItems);

        var h = _history.Read();
        var merge = Assert.Single(h.Merges);
        var primary = a.PrimaryVersionId.HasValue ? b : a;
        var other = a.PrimaryVersionId.HasValue ? a : b;
        Assert.Equal(primary.Id, merge.Primary.Id);
        Assert.Equal(primary.Path, merge.Primary.Path);
        Assert.Equal(other.Id, Assert.Single(merge.Merged).Id);
        Assert.Equal("Movie", merge.Kind);
        Assert.Equal(MergeTrigger.NewItems, merge.Trigger);
        Assert.False(merge.DryRun);
        Assert.False(merge.Failed);

        var run = Assert.Single(h.Runs);
        Assert.Equal(MergeTrigger.NewItems, run.Trigger);
        Assert.Equal(2, run.Scanned);
        Assert.Equal(1, run.GroupsMerged);
        Assert.Equal(1, run.ItemsFolded);
    }

    [Fact]
    public async Task DryRunIsRecordedAsWouldMerge()
    {
        _config.DryRun = true;
        _lib.Movie("Alien", 1979, null, ("Tmdb", "348"));
        _lib.Movie("Alien", 1979, null, ("Tmdb", "348"));
        _lib.Movie("Alien", 1979, null, ("Tmdb", "348"));

        await Run();
        await Run();

        var h = _history.Read();
        var merge = Assert.Single(h.Merges); // the second dry run replaced the first
        Assert.True(merge.DryRun);
        Assert.Equal(2, merge.Merged.Count);
        Assert.Equal(2, h.Runs.Count);
        Assert.All(h.Runs, r => Assert.True(r.DryRun));
        Assert.Equal(1, h.Runs[0].GroupsMerged);
        Assert.Equal(2, h.Runs[0].ItemsFolded);
    }

    [Fact]
    public async Task RunWithNothingToMergeIsStillListed()
    {
        _lib.Movie("Alien", 1979, null, ("Tmdb", "348"));

        await Service().RunAsync(null, CancellationToken.None, MergeTrigger.LibraryScan);

        var h = _history.Read();
        Assert.Empty(h.Merges);
        Assert.Equal(MergeTrigger.LibraryScan, Assert.Single(h.Runs).Trigger);
    }

    [Fact]
    public async Task FailedMergeIsRecordedAsFailed()
    {
        var a = _lib.Movie("Alien", 1979, null, ("Tmdb", "348"));
        _lib.Movie("Alien", 1979, null, ("Tmdb", "348"));
        _lib.Manager.Setup(m => m.RerouteLinkedChildReferencesAsync(It.IsAny<Guid>(), It.IsAny<Guid>()))
            .ThrowsAsync(new InvalidOperationException("database is locked"));

        var report = await Run();

        Assert.Equal(1, report.Failed);
        var merge = Assert.Single(_history.Read().Merges);
        Assert.True(merge.Failed);
        Assert.Equal("database is locked", merge.Error);
        Assert.Equal(1, _history.Read().Runs[0].Failed);
    }

    [Fact]
    public void PreviewListsWhatWouldBeMergedAndChangesNothing()
    {
        var a = _lib.Movie("Alien", 1979, null, ("Tmdb", "348"));
        var b = _lib.Movie("Alien", 1979, null, ("Tmdb", "348"));
        var heat1 = _lib.Movie("Heat", 1995, null, ("Tmdb", "949"), ("Imdb", "tt0113277"));
        var heat2 = _lib.Movie("Heat", 1986, null, ("Tmdb", "111"), ("Imdb", "tt0113277"));

        var preview = Service().Preview();

        Assert.Equal(4, preview.Scanned);
        Assert.False(preview.DryRun);
        var group = Assert.Single(preview.Groups);
        Assert.Equal("Movie", group.Kind);
        Assert.Equal(new[] { a.Id, b.Id }.OrderBy(x => x), new[] { group.Primary!.Id, Assert.Single(group.Items).Id }.OrderBy(x => x));
        var conflict = Assert.Single(preview.Conflicts);
        Assert.Null(conflict.Primary);
        Assert.Equal(2, conflict.Items.Count);

        Assert.Null(a.PrimaryVersionId);
        Assert.Null(b.PrimaryVersionId);
        Assert.Empty(_history.Read().Runs);
        _lib.Manager.Verify(m => m.UpdateItemAsync(It.IsAny<BaseItem>(), It.IsAny<BaseItem>(), It.IsAny<MediaBrowser.Controller.Library.ItemUpdateType>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task PreviewPicksTheSamePrimaryAsTheRealMerge()
    {
        var a = _lib.Movie("Alien", 1979, null, ("Tmdb", "348"));
        var b = _lib.Movie("Alien", 1979, null, ("Tmdb", "348"));

        var planned = Service().Preview().Groups.Single().Primary!.Id;
        await Run();

        var actual = a.PrimaryVersionId.HasValue ? b.Id : a.Id;
        Assert.Equal(planned, actual);
    }

    [Fact]
    public void PreviewReportsDryRunAndFollowsSettings()
    {
        _config.DryRun = true;
        _config.MergeMovies = false;
        _lib.Movie("Alien", 1979, null, ("Tmdb", "348"));
        _lib.Movie("Alien", 1979, null, ("Tmdb", "348"));

        var preview = Service().Preview();

        Assert.True(preview.DryRun);
        Assert.Empty(preview.Groups);
        Assert.Equal(0, preview.Scanned);
    }

    [Fact]
    public async Task PreviewSaysWhyAMisidentifiedFileIsSkipped()
    {
        var real = _lib.Movie("X-Men: Apocalypse", null, "/mnt/ALPHA/Movies/X-Men Apocalypse/X-Men Apocalypse.mkv", ("Tmdb", "246655"));
        var wrong = _lib.Movie("X-Men: Apocalypse", null, "/mnt/ALPHA/Movies/X-Men/X-Men.mkv", ("Tmdb", "246655"));

        var preview = Service().Preview();

        Assert.Empty(preview.Groups);
        var conflict = Assert.Single(preview.Conflicts);
        Assert.Contains("different movies", conflict.Reason, StringComparison.Ordinal);
        Assert.Equal(1, (await Run()).Conflicts);
        Assert.Null(real.PrimaryVersionId);
        Assert.Null(wrong.PrimaryVersionId);
    }

    [Fact]
    public async Task ConflictsAreCountedNotMerged()
    {
        var a = _lib.Movie("Heat", 1995, null, ("Tmdb", "949"), ("Imdb", "tt0113277"));
        var b = _lib.Movie("Heat", 1986, null, ("Tmdb", "111"), ("Imdb", "tt0113277"));

        var report = await Run();

        Assert.Equal(1, report.Conflicts);
        Assert.Null(a.PrimaryVersionId);
        Assert.Null(b.PrimaryVersionId);
    }

    [Fact]
    public async Task ExcludedFoldersAreLeftAlone()
    {
        _config.ExcludedPaths = new[] { "/media/keep-separate" };
        var a = _lib.Movie("Alien", 1979, "/media/movies/Alien.mkv", ("Tmdb", "348"));
        var b = _lib.Movie("Alien", 1979, "/media/keep-separate/Alien.mkv", ("Tmdb", "348"));

        var report = await Run();

        Assert.Equal(0, report.GroupsMerged);
        Assert.Null(a.PrimaryVersionId);
    }

    [Fact]
    public async Task ExtrasVirtualItemsAndPathlessItemsAreSkipped()
    {
        var real = _lib.Movie("Alien", 1979, null, ("Tmdb", "348"));
        var trailer = _lib.Movie("Alien", 1979, null, ("Tmdb", "348"));
        trailer.ExtraType = ExtraType.Trailer;
        var owned = _lib.Movie("Alien", 1979, null, ("Tmdb", "348"));
        owned.OwnerId = real.Id;
        var missing = _lib.Movie("Alien", 1979, null, ("Tmdb", "348"));
        missing.IsVirtualItem = true;
        var noPath = _lib.Movie("Alien", 1979, null, ("Tmdb", "348"));
        noPath.Path = null!;

        var report = await Run();

        Assert.Equal(1, report.Scanned);
        Assert.Equal(0, report.GroupsMerged);
    }

    [Fact]
    public async Task OnlyMergesWithinOneLibraryByDefault()
    {
        var kids = new Folder { Id = Guid.NewGuid(), Name = "Kids" };
        _lib.Movie("Up", 2009, null, ("Tmdb", "14160"));
        var b = _lib.Movie("Up", 2009, null, ("Tmdb", "14160"));
        _lib.LibraryOf[b.Id] = kids;

        Assert.Equal(0, (await Run()).GroupsMerged);

        _config.OnlyMergeWithinSameLibrary = false;
        Assert.Equal(1, (await Run()).GroupsMerged);
    }

    [Fact]
    public async Task MovieAndEpisodeSwitchesAreRespected()
    {
        _lib.Movie("Alien", 1979, null, ("Tmdb", "348"));
        _lib.Movie("Alien", 1979, null, ("Tmdb", "348"));
        var show = _lib.Series("Show", ("Tvdb", "1"));
        _lib.Episode(show, 1, 1);
        _lib.Episode(show, 1, 1);

        _config.MergeMovies = false;
        _config.MergeEpisodes = false;
        Assert.Equal(new MergeReport(0, 0, 0, 0, 0), await Run());

        _config.MergeEpisodes = true;
        var report = await Run();
        Assert.Equal(2, report.Scanned);
        Assert.Equal(1, report.GroupsMerged);
    }

    [Fact]
    public async Task TitleFallbackOnlyWhenTurnedOn()
    {
        _lib.Movie("Home Movie", 2001);
        _lib.Movie("home movie!", 2001);

        Assert.Equal(0, (await Run()).GroupsMerged);

        _config.MatchOnTitleWhenNoProviderIds = true;
        Assert.Equal(1, (await Run()).GroupsMerged);
    }

    [Fact]
    public async Task OneFailedGroupDoesNotStopTheRest()
    {
        var bad1 = _lib.Movie("Bad", 2000, null, ("Tmdb", "1"));
        _lib.Movie("Bad", 2000, null, ("Tmdb", "1"));
        _lib.Movie("Good", 2000, null, ("Tmdb", "2"));
        _lib.Movie("Good", 2000, null, ("Tmdb", "2"));
        _lib.Manager.Setup(m => m.RerouteLinkedChildReferencesAsync(It.IsAny<Guid>(), It.IsAny<Guid>()))
            .Returns((Guid from, Guid to) => _lib.Items.First(i => i.Id == from || i.Id == to).Name == "Bad"
                ? Task.FromException(new InvalidOperationException("db locked"))
                : Task.CompletedTask);

        var report = await Run();

        Assert.Equal(1, report.Failed);
        Assert.Equal(1, report.GroupsMerged);
    }

    [Fact]
    public async Task ReportsProgressToOneHundred()
    {
        _lib.Movie("Alien", 1979, null, ("Tmdb", "348"));
        _lib.Movie("Alien", 1979, null, ("Tmdb", "348"));
        var reported = new List<double>();

        await Service().RunAsync(new SyncProgress(reported.Add), CancellationToken.None);

        Assert.Equal(100, reported.Last());
        Assert.Equal(reported.OrderBy(x => x), reported);
    }

    [Fact]
    public async Task PassesDoNotOverlap()
    {
        var gate = new TaskCompletionSource();
        var calls = 0;
        _lib.Manager.Setup(m => m.GetItemList(It.IsAny<MediaBrowser.Controller.Entities.InternalItemsQuery>()))
            .Returns(() =>
            {
                Interlocked.Increment(ref calls);
                gate.Task.Wait();
                return new List<BaseItem>();
            });
        var service = Service();

        var first = Task.Run(() => service.RunAsync(null, CancellationToken.None));
        SpinWait.SpinUntil(() => service.IsRunning, 2000);
        var second = Task.Run(() => service.RunAsync(null, CancellationToken.None));
        await Task.Delay(100);
        var callsWhileBlocked = Volatile.Read(ref calls);
        gate.SetResult();
        await Task.WhenAll(first, second);

        Assert.Equal(1, callsWhileBlocked); // the first pass's movie query only; the second waited
        Assert.False(service.IsRunning);
    }

    [Fact]
    public async Task CancelledPassThrows()
    {
        _lib.Movie("Alien", 1979, null, ("Tmdb", "348"));
        _lib.Movie("Alien", 1979, null, ("Tmdb", "348"));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Service().RunAsync(null, cts.Token));
    }

    [Fact]
    public async Task PostScanTaskRunsAPass()
    {
        var a = _lib.Movie("Alien", 1979, null, ("Tmdb", "348"));
        var b = _lib.Movie("Alien", 1979, null, ("Tmdb", "348"));
        var reported = new List<double>();

        await new MergeAfterScanTask(Service()).Run(new SyncProgress(reported.Add), CancellationToken.None);

        Assert.Single(new[] { a, b }, m => m.PrimaryVersionId.HasValue);
        Assert.Equal(100, reported.Last());
    }

    [Fact]
    public void ScheduledTaskHasNoDefaultSchedule()
    {
        var task = new MergeDuplicatesScheduledTask(Service());
        Assert.Empty(task.GetDefaultTriggers());
        Assert.Equal("FinFoldMergeDuplicates", task.Key);
    }

    private sealed class SyncProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
