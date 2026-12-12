using System;
using System.Collections.Generic;
using System.Globalization;
using FinFold.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace FinFold;

/// <summary>
/// FinFold: automatically folds duplicate movies and episodes into one item with multiple versions.
/// </summary>
public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    /// <summary>The plugin id. Never change it after release, Jellyfin keys settings on it.</summary>
    public static readonly Guid PluginId = new("f00105b8-1aa4-49fe-9ee6-0c1de78d4323");

    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
    }

    /// <summary>The name of the history page (its URL is configurationpage?name=FinFoldHistory).</summary>
    public const string HistoryPageName = "FinFoldHistory";

    public static Plugin? Instance { get; private set; }

    public override string Name => "FinFold";

    public override Guid Id => PluginId;

    public override string Description =>
        "Automatically merges duplicate movies and episodes into one item with multiple versions.";

    public IEnumerable<PluginPageInfo> GetPages()
    {
        return new[]
        {
            new PluginPageInfo
            {
                Name = Name,
                EmbeddedResourcePath = string.Format(CultureInfo.InvariantCulture, "{0}.Configuration.configPage.html", GetType().Namespace)
            },
            new PluginPageInfo
            {
                Name = HistoryPageName,
                DisplayName = "FinFold history",
                EnableInMainMenu = true,
                MenuIcon = "call_merge",
                EmbeddedResourcePath = string.Format(CultureInfo.InvariantCulture, "{0}.Configuration.historyPage.html", GetType().Namespace)
            }
        };
    }
}
