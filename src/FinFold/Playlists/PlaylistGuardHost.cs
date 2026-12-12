using System;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FinFold.Playlists;

/// <summary>
/// Wires <see cref="PlaylistGuard"/> to library events. Work runs off the scan thread so a
/// library scan is never slowed down by playlist bookkeeping.
/// </summary>
public sealed class PlaylistGuardHost : IHostedService
{
    private readonly ILibraryManager _libraryManager;
    private readonly PlaylistGuard _guard;
    private readonly ILogger<PlaylistGuardHost> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="PlaylistGuardHost"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="guard">The guard.</param>
    /// <param name="logger">The logger.</param>
    public PlaylistGuardHost(ILibraryManager libraryManager, PlaylistGuard guard, ILogger<PlaylistGuardHost> logger)
    {
        _libraryManager = libraryManager;
        _guard = guard;
        _logger = logger;
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        // Snapshot before subscribing to removals, so the first scan after startup is covered.
        _guard.Start();
        _libraryManager.ItemRemoved += OnItemRemoved;
        _libraryManager.ItemAdded += OnItemChanged;
        _libraryManager.ItemUpdated += OnItemChanged;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        _libraryManager.ItemRemoved -= OnItemRemoved;
        _libraryManager.ItemAdded -= OnItemChanged;
        _libraryManager.ItemUpdated -= OnItemChanged;
        return Task.CompletedTask;
    }

    private void OnItemRemoved(object? sender, ItemChangeEventArgs e)
        => Run(() => _guard.OnItemRemovedAsync(e.Item));

    private void OnItemChanged(object? sender, ItemChangeEventArgs e)
        => Run(() => _guard.OnItemChangedAsync(e.Item));

    private void Run(Func<Task> work)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await work().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "FinFold playlist guard failed");
            }
        });
    }
}
