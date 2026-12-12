using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Mime;
using System.Threading.Tasks;
using FinFold.History;
using FinFold.Merging;
using FinFold.Playlists;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace FinFold.Api;

/// <summary>A playlist or collection entry still waiting for its replacement file.</summary>
public sealed class PendingPlaylistEntry
{
    /// <summary>Gets or sets the playlist or collection id.</summary>
    public Guid PlaylistId { get; set; }

    /// <summary>Gets or sets whether this is a playlist or a collection.</summary>
    public RepairContainer Container { get; set; }

    /// <summary>Gets or sets the playlist name.</summary>
    public string? PlaylistName { get; set; }

    /// <summary>Gets or sets the one-based position.</summary>
    public int Position { get; set; }

    /// <summary>Gets or sets the name of the removed item.</summary>
    public string? ItemName { get; set; }

    /// <summary>Gets or sets when it was removed.</summary>
    public DateTime RemovedUtc { get; set; }

    /// <summary>Gets or sets when FinFold gives up on it.</summary>
    public DateTime GivesUpUtc { get; set; }
}

/// <summary>Everything the history page shows.</summary>
public sealed class HistoryResponse
{
    /// <summary>Gets or sets a value indicating whether a merge pass is running right now.</summary>
    public bool MergeRunning { get; set; }

    /// <summary>Gets or sets the merge passes, newest first.</summary>
    public List<MergeRunRecord> Runs { get; set; } = [];

    /// <summary>Gets or sets the merges, newest first.</summary>
    public List<MergeRecord> Merges { get; set; } = [];

    /// <summary>Gets or sets the playlist repairs, newest first.</summary>
    public List<PlaylistRepairRecord> PlaylistRepairs { get; set; } = [];

    /// <summary>Gets or sets the playlist entries waiting for a replacement, oldest first.</summary>
    public List<PendingPlaylistEntry> PendingPlaylistEntries { get; set; } = [];
}

/// <summary>FinFold's API for the history page. Admins only.</summary>
[ApiController]
[Route("FinFold")]
[Authorize(Policy = Policies.RequiresElevation)]
[Produces(MediaTypeNames.Application.Json)]
public class FinFoldController : ControllerBase
{
    private readonly HistoryStore _history;
    private readonly MergeService _mergeService;
    private readonly PlaylistGuard _guard;
    private readonly PlaylistGuardOptions _guardOptions;
    private readonly ILibraryManager _libraryManager;

    /// <summary>Initializes a new instance of the <see cref="FinFoldController"/> class.</summary>
    /// <param name="history">The history.</param>
    /// <param name="mergeService">The merge service.</param>
    /// <param name="guard">The playlist guard.</param>
    /// <param name="guardOptions">The playlist guard options.</param>
    /// <param name="libraryManager">The library manager.</param>
    public FinFoldController(HistoryStore history, MergeService mergeService, PlaylistGuard guard, PlaylistGuardOptions guardOptions, ILibraryManager libraryManager)
    {
        _history = history;
        _mergeService = mergeService;
        _guard = guard;
        _guardOptions = guardOptions;
        _libraryManager = libraryManager;
    }

    /// <summary>Gets recent merges, playlist repairs and the playlist entries still waiting.</summary>
    /// <returns>The history.</returns>
    [HttpGet("History")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<HistoryResponse>> GetHistory()
    {
        var data = _history.Read();
        var pending = await _guard.GetPendingAsync().ConfigureAwait(false);
        var days = _guardOptions.OrphanRetentionDays;
        return new HistoryResponse
        {
            MergeRunning = _mergeService.IsRunning,
            Runs = data.Runs,
            Merges = data.Merges,
            PlaylistRepairs = data.PlaylistRepairs,
            PendingPlaylistEntries = pending
                .OrderBy(o => o.RemovedUtc)
                .Select(o => new PendingPlaylistEntry
                {
                    PlaylistId = o.PlaylistId,
                    Container = o.Container,
                    PlaylistName = _libraryManager.GetItemById(o.PlaylistId)?.Name,
                    Position = o.Position + 1,
                    ItemName = o.Fingerprint.Name,
                    RemovedUtc = o.RemovedUtc,
                    GivesUpUtc = o.RemovedUtc.AddDays(days),
                })
                .ToList(),
        };
    }

    /// <summary>Shows what the next merge pass would do with the current settings. Changes nothing.</summary>
    /// <returns>The preview.</returns>
    [HttpGet("Preview")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<MergePreview> GetPreview() => _mergeService.Preview();

    /// <summary>Clears the history. Pending playlist entries are kept.</summary>
    /// <returns>No content.</returns>
    [HttpDelete("History")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public ActionResult ClearHistory()
    {
        _history.Clear();
        return NoContent();
    }
}
