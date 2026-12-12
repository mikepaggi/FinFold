using System;
using System.IO;
using System.Linq;
using System.Reflection;
using FinFold.Configuration;
using FinFold.Merging;
using FinFold.Playlists;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace FinFold.Tests;

public class PluginWiringTests
{
    [Fact]
    public void EveryServiceCanBeBuiltFromTheServersServices()
    {
        var services = new ServiceCollection();
        services.AddSingleton(new Mock<ILibraryManager>().Object);
        services.AddSingleton(new Mock<IFileSystem>().Object);
        services.AddSingleton(new Mock<IPlaylistManager>().Object);
        services.AddSingleton(new Mock<ILinkedChildrenService>().Object);
        services.AddSingleton(Mock.Of<IApplicationPaths>(p => p.DataPath == Path.GetTempPath()));
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));

        new PluginServiceRegistrator().RegisterServices(services, new Mock<IServerApplicationHost>().Object);
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true });

        Assert.NotNull(provider.GetRequiredService<MergeService>());
        Assert.NotNull(provider.GetRequiredService<IPlaylistRepointer>());
        var hosted = provider.GetServices<IHostedService>().Select(s => s.GetType().Name).ToList();
        Assert.Contains("ItemAddedWatcher", hosted);
        Assert.Contains("PlaylistGuardHost", hosted);
    }

    [Fact]
    public void PluginIdNeverChanges()
        => Assert.Equal(Guid.Parse("f00105b8-1aa4-49fe-9ee6-0c1de78d4323"), Plugin.PluginId);

    [Fact]
    public void MetaJsonMatchesThePlugin()
    {
        var meta = File.ReadAllText(Path.Combine(RepoRoot(), "meta.json"));
        Assert.Contains(Plugin.PluginId.ToString(), meta, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(typeof(Plugin).Assembly.GetName().Version!.ToString(), meta, StringComparison.Ordinal);
    }

    [Fact]
    public void SettingsPageHasAFieldForEverySetting()
    {
        using var stream = typeof(Plugin).Assembly.GetManifestResourceStream("FinFold.Configuration.configPage.html");
        Assert.NotNull(stream);
        var html = new StreamReader(stream!).ReadToEnd();

        var settings = typeof(PluginConfiguration)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Select(p => p.Name);
        foreach (var name in settings)
        {
            Assert.Contains($"id=\"{name}\"", html, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void DefaultsAreTheSafeOnes()
    {
        var c = new PluginConfiguration();
        Assert.True(c.MergeAfterLibraryScan);
        Assert.True(c.MergeWhenItemsAdded);
        Assert.True(c.OnlyMergeWithinSameLibrary);
        Assert.False(c.MatchOnTitleWhenNoProviderIds);
        Assert.False(c.DryRun);
        Assert.Empty(c.ExcludedPaths);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "meta.json")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("meta.json not found");
    }
}
