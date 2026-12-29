using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FinFold.Configuration;
using FinFold.Dates;
using FinFold.Merging;
using FinFold.Triggers;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace FinFold.Tests;

/// <summary>A better copy that replaces the old file (instead of sitting next to it) keeps the original date added.</summary>
public sealed class ReplacedFileDateTests : IDisposable
{
    private static readonly DateTime Original = new(2024, 3, 1, 20, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Today = new(2026, 12, 29, 9, 0, 0, DateTimeKind.Utc);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "finfold-dates-" + Guid.NewGuid().ToString("N"));
    private readonly FakeLibrary _lib = new();
    private readonly PluginConfiguration _config = new();
    private DateTime _now = Today;
    private DateKeeper _dates;
    private MergeService _service;

    public ReplacedFileDateTests()
    {
        BaseItem.MediaSourceManager = new Mock<IMediaSourceManager> { DefaultValue = DefaultValue.Empty }.Object;
        _dates = null!;
        _service = null!;
        Restart();
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }
    }

    // A new service that only knows what was saved to disk, like after a server restart.
    private void Restart()
    {
        _dates = new DateKeeper(Path.Combine(_dir, "dates.json"), null, () => _now);
        _service = new MergeService(_lib.Manager.Object, new Mock<IFileSystem>().Object, NullLogger<MergeService>.Instance, () => _config, null, _dates);
    }

    private Task Run() => _service.RunAsync(null, CancellationToken.None);

    private Movie Heat(DateTime added, string file = "Heat (1995).mp4", string tmdb = "949")
    {
        var m = _lib.Movie("Heat", 1995, "/media/movies/Heat (1995)/" + file, ("Tmdb", tmdb));
        m.DateCreated = added;
        m.DateModified = added;
        return m;
    }

    private Episode Episode(Series show, int number, DateTime added)
    {
        var e = _lib.Episode(show, 1, number);
        e.DateCreated = added;
        e.DateModified = added;
        return e;
    }

    [Fact]
    public async Task ReplacedUnderANewNameInOneScan()
    {
        var old = Heat(Original);
        await Run();

        _lib.Items.Remove(old);
        var better = Heat(Today, "Heat (1995).mkv");
        await Run();

        Assert.Equal(Original, better.DateCreated);
        Assert.Contains(better, _lib.Saved);
        Assert.Empty(_dates.Remembered);
    }

    [Fact]
    public async Task ReplacementCanArriveDaysLaterAndAfterARestart()
    {
        var old = Heat(Original);
        await Run();

        Restart();
        _lib.Items.Remove(old);
        await Run();
        Assert.Single(_dates.Remembered);

        Restart();
        _now = Today.AddDays(10);
        var better = Heat(_now, "Heat (1995).mkv");
        await Run();

        Assert.Equal(Original, better.DateCreated);
        Assert.Equal(DateTimeKind.Utc, better.DateCreated.Kind);
    }

    [Fact]
    public async Task ReplacementWaitsForItsMetadata()
    {
        var old = Heat(Original);
        await Run();

        _lib.Items.Remove(old);
        var better = Heat(Today, "Heat (1995).mkv");
        better.ProviderIds.Clear();
        await Run();
        Assert.Equal(Today, better.DateCreated);

        better.ProviderIds["Tmdb"] = "949";
        await Run();
        Assert.Equal(Original, better.DateCreated);
    }

    [Fact]
    public async Task GivesUpAfterTheRetentionTime()
    {
        var old = Heat(Original);
        await Run();
        _lib.Items.Remove(old);
        await Run();

        _now = Today.AddDays(_config.PlaylistOrphanRetentionDays + 1);
        var added = Heat(_now, "Heat (1995).mkv");
        await Run();

        Assert.Equal(_now, added.DateCreated);
        Assert.Empty(_dates.Remembered);
    }

    [Fact]
    public async Task ADifferentMovieIsStillNew()
    {
        var old = Heat(Original);
        await Run();

        _lib.Items.Remove(old);
        var other = _lib.Movie("Alien", 1979, null, ("Tmdb", "348"));
        other.DateCreated = Today;
        await Run();

        Assert.Equal(Today, other.DateCreated);
        Assert.Single(_dates.Remembered);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ACopyInAnotherLibraryFollowsTheSameLibrarySetting(bool sameLibraryOnly)
    {
        _config.OnlyMergeWithinSameLibrary = sameLibraryOnly;
        var old = Heat(Original);
        await Run();

        _lib.Items.Remove(old);
        var copy = Heat(Today, "Heat (1995).mkv");
        _lib.LibraryOf[copy.Id] = new Folder { Id = Guid.NewGuid(), Name = "Kids" };
        await Run();

        Assert.Equal(sameLibraryOnly ? Today : Original, copy.DateCreated);
    }

    [Fact]
    public async Task OverwrittenFileGetsItsDateBack()
    {
        // No provider ids needed: it is the same item.
        var movie = Heat(Original);
        movie.ProviderIds.Clear();
        await Run();

        movie.DateCreated = Today;
        movie.DateModified = Today;
        Assert.True(_service.HasLostItsDate(movie));
        await Run();

        Assert.Equal(Original, movie.DateCreated);
        Assert.False(_service.HasLostItsDate(movie));
    }

    [Fact]
    public async Task ADateChangedByHandIsRespected()
    {
        var movie = Heat(Original);
        await Run();

        movie.DateCreated = Today; // the file did not change
        Assert.False(_service.HasLostItsDate(movie));
        await Run();

        Assert.Equal(Today, movie.DateCreated);
    }

    [Fact]
    public async Task AMovieThatBecameAVersionOfAnotherIsNotMissing()
    {
        var old = Heat(Original);
        await Run();
        Heat(Today, "Heat (1995).mkv");
        await Run();
        await Run();

        Assert.Contains(old, _lib.Items);
        Assert.Empty(_dates.Remembered);
    }

    [Fact]
    public async Task DryRunChangesNothingButKeepsTheDateForLater()
    {
        var old = Heat(Original);
        await Run();

        _config.DryRun = true;
        _lib.Items.Remove(old);
        var better = Heat(Today, "Heat (1995).mkv");
        await Run();
        Assert.Equal(Today, better.DateCreated);
        Assert.Empty(_lib.Saved);

        _config.DryRun = false;
        await Run();
        Assert.Equal(Original, better.DateCreated);
    }

    [Fact]
    public async Task SettingOffRemembersNothing()
    {
        var old = Heat(Original);
        await Run();

        _config.KeepOriginalDateAdded = false;
        _lib.Items.Remove(old);
        var better = Heat(Today, "Heat (1995).mkv");
        await Run();
        _config.KeepOriginalDateAdded = true;
        await Run();

        Assert.Equal(Today, better.DateCreated);
    }

    [Fact]
    public async Task ABrokenFileOnlyLosesTheMemory()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "dates.json"), "{ not json");
        Restart();
        var movie = Heat(Original);
        await Run();

        movie.DateCreated = Today;
        movie.DateModified = Today;
        await Run();
        Assert.Equal(Original, movie.DateCreated);
    }

    [Fact]
    public async Task VersionsInTheSameFolderShareTheEarliestDate()
    {
        // Jellyfin groups these itself: no LinkedAlternateVersions, and the older file is owned by the new one.
        var better = Heat(Today, "Heat (1995) - 2160p.mkv");
        var old = Heat(Original, "Heat (1995) - 1080p.mkv");
        better.LocalAlternateVersions = new[] { old.Path };
        old.SetPrimaryVersionId(better.Id);
        old.OwnerId = better.Id;

        await Run();

        Assert.Equal(Original, better.DateCreated);
        Assert.Equal(Original, old.DateCreated);
    }

    [Fact]
    public async Task ShowIsNoLongerNewAfterABetterEpisodeIsMerged()
    {
        var show = _lib.Series("Severance", ("Tvdb", "371980"));
        show.DateCreated = Original.AddDays(-5);
        show.DateLastMediaAdded = Today; // what the scan worked out before FinFold ran
        Episode(show, 1, Original);
        Episode(show, 2, Original.AddDays(7));
        Episode(show, 1, Today);

        await Run();

        Assert.Equal(Original.AddDays(7), show.DateLastMediaAdded);
        Assert.Equal(Original.AddDays(-5), show.DateCreated);
    }

    [Fact]
    public async Task ShowWithAReallyNewEpisodeStaysNew()
    {
        var show = _lib.Series("Severance", ("Tvdb", "371980"));
        show.DateLastMediaAdded = Today;
        Episode(show, 1, Original);
        Episode(show, 1, Today);
        Episode(show, 2, Today);

        await Run();

        Assert.Equal(Today, show.DateLastMediaAdded);
    }

    [Fact]
    public async Task ReplacingAWholeShowFolderKeepsEveryDate()
    {
        var oldShow = _lib.Series("Severance", ("Tvdb", "371980"));
        oldShow.DateCreated = Original;
        Episode(oldShow, 1, Original);
        Episode(oldShow, 2, Original.AddDays(7));
        await Run();

        _lib.Items.Clear();
        var show = _lib.Series("Severance", ("Tvdb", "371980"));
        show.DateCreated = Today;
        show.DateLastMediaAdded = Today;
        var e1 = Episode(show, 1, Today);
        var e2 = Episode(show, 2, Today);
        await Run();

        Assert.Equal(Original, e1.DateCreated);
        Assert.Equal(Original.AddDays(7), e2.DateCreated);
        Assert.Equal(Original, show.DateCreated);
        Assert.Equal(Original.AddDays(7), show.DateLastMediaAdded);
    }

    [Fact]
    public async Task JellyfinsInMemoryCopyIsUpdatedAndNeverSaved()
    {
        var old = Heat(Original);
        var better = Heat(Today, "Heat (1995).mkv");

        // The scan that added the file leaves its own object in the cache: not merged, dated today.
        foreach (var item in new[] { old, better })
        {
            _lib.Cached[item.Id] = new Movie { Id = item.Id, Name = item.Name, Path = item.Path, DateCreated = item.DateCreated };
        }

        await Run();

        Assert.DoesNotContain(_lib.Saved, s => _lib.Cached.Values.Any(c => ReferenceEquals(c, s)));
        foreach (var item in new[] { old, better })
        {
            var cached = (Movie)_lib.Cached[item.Id];
            Assert.Equal(Original, cached.DateCreated);
            Assert.Equal(item.PrimaryVersionId, cached.PrimaryVersionId);
        }

        Assert.Single(new[] { old, better }, m => m.PrimaryVersionId.HasValue);
    }

    [Fact]
    public async Task OverwrittenFileStartsAPass()
    {
        var movie = Heat(Original);
        await Run();
        using var watcher = new ItemAddedWatcher(_lib.Manager.Object, _service, NullLogger<ItemAddedWatcher>.Instance, () => _config);
        var change = new ItemChangeEventArgs { Item = movie, UpdateReason = ItemUpdateType.MetadataImport };

        watcher.OnItemUpdated(null, change);
        Assert.Equal(0, watcher.CountdownStarts);

        movie.DateCreated = Today;
        movie.DateModified = Today;
        watcher.OnItemUpdated(null, change);
        Assert.Equal(1, watcher.CountdownStarts);
    }
}
