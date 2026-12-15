using Jellyfin.Plugin.TargetedScan.Core;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.TargetedScan;

public sealed class ServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<ScanQueue>();
        serviceCollection.AddSingleton<TargetedScanner>();
        serviceCollection.AddHostedService<ScanWorker>();
    }
}
