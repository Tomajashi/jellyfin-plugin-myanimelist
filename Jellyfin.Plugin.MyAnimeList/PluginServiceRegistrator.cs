using Jellyfin.Plugin.MyAnimeList.Data;
using Jellyfin.Plugin.MyAnimeList.Services;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.MyAnimeList;

/// <summary>
/// Registers plugin services with Jellyfin's dependency injection container.
/// </summary>
public class PluginServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddMemoryCache();

        serviceCollection.AddHttpClient(MalApiClient.HttpClientName, client =>
        {
            client.Timeout = TimeSpan.FromSeconds(30);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Jellyfin.Plugin.MyAnimeList/1.0");
        });

        serviceCollection.AddHttpClient(JellyseerrClient.HttpClientName, client =>
        {
            client.Timeout = TimeSpan.FromSeconds(20);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Jellyfin.Plugin.MyAnimeList/1.0");
        });

        serviceCollection.AddSingleton<UserAccountRepository>();
        serviceCollection.AddSingleton<AnimeRequestRepository>();
        serviceCollection.AddSingleton<ManualMatchRepository>();
        serviceCollection.AddSingleton<MalPkceHelper>();
        serviceCollection.AddSingleton<IMalApiClient, MalApiClient>();
        serviceCollection.AddSingleton<MalListService>();
        serviceCollection.AddSingleton<LibraryMatcherService>();
        serviceCollection.AddSingleton<IJellyseerrClient, JellyseerrClient>();
        serviceCollection.AddSingleton<AnimeRequestService>();
        serviceCollection.AddSingleton<IRatingsPluginBridge, RatingsPluginBridge>();
        serviceCollection.AddSingleton<ScoreSyncService>();
    }
}
