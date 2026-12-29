using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;

namespace FinFold.Merging;

/// <summary>
/// Groups videos as versions of one item. Mirrors Jellyfin 12.4's POST /Videos/MergeVersions
/// (Jellyfin.Api VideosController.MergeVersions), including its playlist and collection re-routing,
/// and also re-points versions that move over from another group,
/// but can run from a background task without an HTTP request or an admin user.
/// </summary>
public class VersionMerger
{
    private readonly ILibraryManager _libraryManager;

    public VersionMerger(ILibraryManager libraryManager)
    {
        _libraryManager = libraryManager;
    }

    /// <summary>Picks the item the others become versions of. Same rule as the server.</summary>
    public static Video ChoosePrimary(IReadOnlyList<Video> items)
    {
        var existing = items
            .OrderBy(i => i.Id)
            .FirstOrDefault(i => i.MediaSourceCount > 1 && !i.PrimaryVersionId.HasValue);
        if (existing is not null)
        {
            return existing;
        }

        return items
            .OrderBy(i => i.Id)
            .OrderBy(i => i.Video3DFormat.HasValue || i.VideoType != VideoType.VideoFile ? 1 : 0)
            .ThenByDescending(i => i.GetDefaultVideoStream()?.Width ?? 0)
            .First();
    }

    /// <summary>Merges the videos into one item and returns the primary.</summary>
    public async Task<Video> MergeAsync(IReadOnlyList<Video> items, CancellationToken cancellationToken)
    {
        if (items.Count < 2)
        {
            throw new ArgumentException("Need at least two videos to merge.", nameof(items));
        }

        var primary = ChoosePrimary(items);
        var alternates = primary.LinkedAlternateVersions.ToList();

        foreach (var item in items.Where(i => !i.Id.Equals(primary.Id)))
        {
            cancellationToken.ThrowIfCancellationRequested();

            item.SetPrimaryVersionId(primary.Id);
            await SaveAsync(item, cancellationToken).ConfigureAwait(false);

            // Keep playlists and collections pointing at something visible.
            await _libraryManager.RerouteLinkedChildReferencesAsync(item.Id, primary.Id).ConfigureAwait(false);

            if (!alternates.Any(l => l.ItemId.HasValue && l.ItemId.Value.Equals(item.Id)))
            {
                alternates.Add(new LinkedChild { ItemId = item.Id, Type = LinkedChildType.LinkedAlternateVersion });
            }

            foreach (var linked in item.LinkedAlternateVersions)
            {
                if (linked.ItemId.HasValue && !alternates.Any(l => l.ItemId.HasValue && l.ItemId.Value.Equals(linked.ItemId.Value)))
                {
                    alternates.Add(linked);
                }

                // Unlike the server's action, also point the moved version at its new primary, so it
                // doesn't keep pointing at an item that is now an alternate itself.
                if (linked.ItemId.HasValue && _libraryManager.RetrieveItem(linked.ItemId.Value) is Video movedVersion
                    && !Equals(movedVersion.PrimaryVersionId, primary.Id))
                {
                    movedVersion.SetPrimaryVersionId(primary.Id);
                    await SaveAsync(movedVersion, cancellationToken).ConfigureAwait(false);
                }
            }

            if (item.LinkedAlternateVersions.Length > 0)
            {
                item.LinkedAlternateVersions = Array.Empty<LinkedChild>();
                await SaveAsync(item, cancellationToken).ConfigureAwait(false);
            }
        }

        primary.LinkedAlternateVersions = alternates.ToArray();
        await SaveAsync(primary, cancellationToken).ConfigureAwait(false);
        return primary;
    }

    /// <summary>
    /// Gives a merged item and all of its versions the earliest "date added" among them, so a copy that
    /// was just added doesn't push the movie or episode back to the top of "Recently added" / "Latest".
    /// Jellyfin sorts those lists by DateCreated, and when versions sit in different library folders
    /// it shows the group at the newest version's date. Covers merged versions and the versions Jellyfin
    /// groups by itself because they share a folder.
    /// </summary>
    /// <param name="primary">The visible item.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <param name="loaded">Items this pass already loaded, so they are not loaded (and saved) as a second, older copy.</param>
    /// <returns>The items that had their date added moved back.</returns>
    public async Task<IReadOnlyList<Video>> KeepEarliestDateAddedAsync(Video primary, CancellationToken cancellationToken, IReadOnlyDictionary<Guid, Video>? loaded = null)
    {
        var group = new List<Video> { primary };
        for (var i = 0; i < group.Count; i++)
        {
            // A merged version can have versions of its own next to it in its folder.
            var versionIds = group[i].LinkedAlternateVersions.Where(l => l.ItemId.HasValue).Select(l => l.ItemId!.Value);
            if (group[i].LocalAlternateVersions.Length > 0)
            {
                versionIds = versionIds.Concat(_libraryManager.GetLocalAlternateVersionIds(group[i]));
            }

            foreach (var id in versionIds.ToList())
            {
                if (!group.Any(v => v.Id.Equals(id))
                    && (loaded?.GetValueOrDefault(id) ?? _libraryManager.RetrieveItem(id) as Video) is { } version)
                {
                    // It may have been loaded before a merge moved it here.
                    if (!Equals(version.PrimaryVersionId, group[i].Id))
                    {
                        version.SetPrimaryVersionId(group[i].Id);
                    }

                    group.Add(version);
                }
            }
        }

        var known = group.Where(v => v.DateCreated > DateTime.MinValue).ToList();
        if (group.Count < 2 || known.Count == 0)
        {
            return [];
        }

        var earliest = known.Min(v => v.DateCreated);
        var changed = group.Where(v => v.DateCreated > earliest).ToList();
        foreach (var video in changed)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await SetDateAddedAsync(video, earliest, cancellationToken).ConfigureAwait(false);
        }

        return changed;
    }

    /// <summary>Changes an item's "date added".</summary>
    /// <param name="video">The item.</param>
    /// <param name="date">The date.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task.</returns>
    public Task SetDateAddedAsync(Video video, DateTime date, CancellationToken cancellationToken)
    {
        video.DateCreated = date;
        return SaveAsync(video, cancellationToken);
    }

    /// <summary>
    /// Saves an item, and updates the copy Jellyfin keeps in memory. A library query returns new objects, so the
    /// one in memory would otherwise keep the old values and write them back the next time Jellyfin saves it.
    /// </summary>
    private async Task SaveAsync(Video video, CancellationToken cancellationToken)
    {
        await video.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, cancellationToken).ConfigureAwait(false);
        if (_libraryManager.GetItemById(video.Id) is Video cached && !ReferenceEquals(cached, video))
        {
            cached.DateCreated = video.DateCreated;
            cached.LinkedAlternateVersions = video.LinkedAlternateVersions;
            cached.SetPrimaryVersionId(video.PrimaryVersionId);
        }
    }
}
