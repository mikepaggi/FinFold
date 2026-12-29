using FinFold.Dates;
using FinFold.History;
using FinFold.Merging;
using FinFold.Triggers;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;

namespace FinFold;

/// <summary>Registers FinFold's services with the server.</summary>
public class PluginServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<HistoryStore>();
        serviceCollection.AddSingleton<DateKeeper>();
        serviceCollection.AddSingleton<MergeService>();
        serviceCollection.AddHostedService<ItemAddedWatcher>();
        FinFold.Playlists.PlaylistServices.Register(serviceCollection);
    }
}
