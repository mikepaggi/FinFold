using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Moq;
using Xunit;

// Jellyfin keeps services in static properties on BaseItem, so tests must not run in parallel.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace FinFold.Tests;

/// <summary>
/// A small in-memory library behind a mocked ILibraryManager, wired into Jellyfin's static
/// BaseItem.LibraryManager so entity methods (UpdateToRepositoryAsync, Episode.Series, ...) work.
/// </summary>
public sealed class FakeLibrary
{
    public FakeLibrary()
    {
        Manager = new Mock<ILibraryManager> { DefaultValue = DefaultValue.Empty };
        Manager.Setup(m => m.GetItemById(It.IsAny<Guid>()))
            .Returns((Guid id) => Cached.GetValueOrDefault(id) ?? Items.FirstOrDefault(i => i.Id.Equals(id)));
        Manager.Setup(m => m.RetrieveItem(It.IsAny<Guid>()))
            .Returns((Guid id) => Items.FirstOrDefault(i => i.Id.Equals(id))!);
        Manager.Setup(m => m.GetLocalAlternateVersionIds(It.IsAny<Video>()))
            .Returns((Video v) => Items.Where(i => v.LocalAlternateVersions.Contains(i.Path)).Select(i => i.Id).ToList());
        Manager.Setup(m => m.UpdateItemAsync(It.IsAny<BaseItem>(), It.IsAny<BaseItem>(), It.IsAny<ItemUpdateType>(), It.IsAny<System.Threading.CancellationToken>()))
            .Callback((BaseItem item, BaseItem _, ItemUpdateType _, System.Threading.CancellationToken _) => Saved.Add(item))
            .Returns(System.Threading.Tasks.Task.CompletedTask);
        Manager.Setup(m => m.GetItemList(It.IsAny<InternalItemsQuery>()))
            .Returns((InternalItemsQuery q) => Query(q));
        Manager.Setup(m => m.GetCollectionFolders(It.IsAny<BaseItem>()))
            .Returns((BaseItem item) => LibraryOf.TryGetValue(item.Id, out var lib) ? new List<Folder> { lib } : new List<Folder>());
        Manager.Setup(m => m.GetLinkedAlternateVersions(It.IsAny<Video>()))
            .Returns((Video v) => v.LinkedAlternateVersions
                .Select(l => Items.FirstOrDefault(i => l.ItemId.HasValue && i.Id.Equals(l.ItemId.Value)))
                .OfType<Video>());
        BaseItem.LibraryManager = Manager.Object;
    }

    public Mock<ILibraryManager> Manager { get; }

    public List<BaseItem> Items { get; } = new();

    /// <summary>Gets separate in-memory copies, like Jellyfin's item cache. Library queries return the ones in Items.</summary>
    public Dictionary<Guid, BaseItem> Cached { get; } = new();

    /// <summary>Gets every object that was saved, in order.</summary>
    public List<BaseItem> Saved { get; } = new();

    public Dictionary<Guid, Folder> LibraryOf { get; } = new();

    public Folder DefaultLibrary { get; } = new Folder { Id = Guid.NewGuid(), Name = "Movies" };

    public T Add<T>(T item, Folder? library = null)
        where T : BaseItem
    {
        Items.Add(item);
        LibraryOf[item.Id] = library ?? DefaultLibrary;
        return item;
    }

    public Movie Movie(string name, int? year = null, string? path = null, params (string Provider, string Id)[] ids)
    {
        var movie = new Movie
        {
            Id = Guid.NewGuid(),
            Name = name,
            ProductionYear = year,
            Path = path ?? $"/media/movies/{name} ({year})/{name} ({year}) - {Guid.NewGuid():N}.mkv",
            VideoType = VideoType.VideoFile,
        };
        foreach (var (provider, id) in ids)
        {
            movie.SetProviderId(provider, id);
        }

        return Add(movie);
    }

    public Series Series(string name, params (string Provider, string Id)[] ids)
    {
        var series = new Series { Id = Guid.NewGuid(), Name = name };
        foreach (var (provider, id) in ids)
        {
            series.SetProviderId(provider, id);
        }

        return Add(series);
    }

    public Episode Episode(Series series, int season, int number, string name = "Episode", params (string Provider, string Id)[] ids)
    {
        var episode = new Episode
        {
            Id = Guid.NewGuid(),
            Name = name,
            SeriesId = series.Id,
            SeriesName = series.Name,
            ParentIndexNumber = season,
            IndexNumber = number,
            Path = $"/media/tv/{series.Name}/S{season:00}E{number:00}-{Guid.NewGuid():N}.mkv",
            VideoType = VideoType.VideoFile,
        };
        foreach (var (provider, id) in ids)
        {
            episode.SetProviderId(provider, id);
        }

        return Add(episode);
    }

    private List<BaseItem> Query(InternalItemsQuery q)
    {
        IEnumerable<BaseItem> result = Items;
        if (q.IncludeItemTypes is { Length: > 0 } kinds)
        {
            result = result.Where(i => kinds.Contains(i.GetBaseItemKind()));
        }

        if (q.IsVirtualItem.HasValue)
        {
            result = result.Where(i => i.IsVirtualItem == q.IsVirtualItem.Value);
        }

        if (q.HasAnyProviderId is { Count: > 0 } providers)
        {
            result = result.Where(i => providers.Any(p =>
                i.ProviderIds.TryGetValue(p.Key, out var v) && string.Equals(v, p.Value, StringComparison.OrdinalIgnoreCase)));
        }

        if (!string.IsNullOrEmpty(q.Name))
        {
            result = result.Where(i => string.Equals(i.Name, q.Name, StringComparison.OrdinalIgnoreCase));
        }

        if (q.ParentIndexNumber.HasValue)
        {
            result = result.Where(i => i.ParentIndexNumber == q.ParentIndexNumber);
        }

        if (q.IndexNumber.HasValue)
        {
            result = result.Where(i => i.IndexNumber == q.IndexNumber);
        }

        return result.ToList();
    }
}
