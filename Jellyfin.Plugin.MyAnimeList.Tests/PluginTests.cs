using Jellyfin.Plugin.MyAnimeList.Configuration;
using Jellyfin.Plugin.MyAnimeList.Models;
using Xunit;

namespace Jellyfin.Plugin.MyAnimeList.Tests;

public class PluginTests
{
    [Fact]
    public void PluginGuid_IsValidGuid()
    {
        Assert.True(Guid.TryParse(Plugin.PluginGuidString, out var parsed));
        Assert.NotEqual(Guid.Empty, parsed);
    }

    [Fact]
    public void DefaultConfiguration_HasSensibleDefaults()
    {
        var config = new PluginConfiguration();
        Assert.Equal(string.Empty, config.MalClientId);
        Assert.Equal(30, config.ListCacheMinutes);
        Assert.Equal(0.85, config.LibraryMatchConfidenceThreshold);
        Assert.True(config.EnableScoreSync);
        Assert.Equal(ScoreSyncDirection.Bidirectional, config.ScoreSyncDirection);
        Assert.Equal(ScoreConflictStrategy.PreferNewest, config.ScoreConflictStrategy);
    }

    [Fact]
    public void EmbeddedWebPages_ArePresentInPluginAssembly()
    {
        var assembly = typeof(Plugin).Assembly;
        var resources = assembly.GetManifestResourceNames();

        Assert.Contains("Jellyfin.Plugin.MyAnimeList.Configuration.configPage.html", resources);
        Assert.Contains("Jellyfin.Plugin.MyAnimeList.Web.malBrowser.html", resources);
    }
}
