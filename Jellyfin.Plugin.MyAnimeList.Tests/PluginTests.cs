using Jellyfin.Plugin.MyAnimeList.Configuration;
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
    }
}
