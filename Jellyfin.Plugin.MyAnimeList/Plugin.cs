using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;
using Jellyfin.Plugin.MyAnimeList.Configuration;

namespace Jellyfin.Plugin.MyAnimeList;

/// <summary>
/// Main entry point for the Jellyfin MyAnimeList plugin.
/// </summary>
public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    public const string PluginGuidString = "c8e4f9a2-7b31-4d6e-9a5c-1f8e2d3b4c5a";

    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
    }

    public static Plugin? Instance { get; private set; }

    public override string Name => "MyAnimeList";

    public override Guid Id => Guid.Parse(PluginGuidString);

    public override string Description =>
        "Pull your MyAnimeList anime list via the official MAL API v2, hide anime already in your library, request missing titles, and sync scores with jellyfin-plugin-ratings.";

    public IEnumerable<PluginPageInfo> GetPages()
    {
        return
        [
            new PluginPageInfo
            {
                Name = Name,
                DisplayName = "MyAnimeList",
                EnableInMainMenu = true,
                MenuSection = "server",
                MenuIcon = "list",
                EmbeddedResourcePath = $"{GetType().Namespace}.Configuration.configPage.html",
            },
            new PluginPageInfo
            {
                Name = "MyAnimeListBrowser",
                DisplayName = "MyAnimeList Browser",
                EnableInMainMenu = false,
                EmbeddedResourcePath = $"{GetType().Namespace}.Web.malBrowser.html",
            }
        ];
    }
}
