using Microsoft.Extensions.DependencyInjection;

namespace FinFold.Playlists;

/// <summary>
/// Registers the playlist part of FinFold. Call from the plugin's IPluginServiceRegistrator.
/// The <see cref="RepairPlaylistsTask"/> is picked up automatically by Jellyfin.
/// </summary>
public static class PlaylistServices
{
    /// <summary>Adds the playlist services.</summary>
    /// <param name="services">The service collection.</param>
    public static void Register(IServiceCollection services)
    {
        services.AddSingleton<PlaylistGuardOptions>();
        services.AddSingleton<PlaylistSnapshot>();
        services.AddSingleton<PlaylistGuard>();
        services.AddSingleton<IPlaylistRepointer, PlaylistRepointer>();
        services.AddHostedService<PlaylistGuardHost>();
    }
}
