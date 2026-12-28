using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.DeleteMergeVersions;

public sealed class PluginConfiguration : BasePluginConfiguration
{
    // An empty ID disables grouped deletion.
    public Guid MoviesLibraryId { get; set; }
}

public sealed class Plugin : BasePlugin<PluginConfiguration>
{
    internal static Plugin? Instance { get; private set; }

    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer serializer) : base(applicationPaths, serializer)
    {
        Instance = this;
    }

    public override Guid Id => new("7a742254-3da7-40d2-8ec2-3526dd0e1020");
    public override string Name => "Delete Merge Versions";
    public override string Description => "Applies a movie delete to its linked file versions in one configured library.";
}

public sealed class PluginServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection services, IServerApplicationHost applicationHost)
    {
        services.AddSingleton<DeleteMergedMovieFilter>();
        services.Configure<MvcOptions>(options => options.Filters.AddService<DeleteMergedMovieFilter>());
    }
}
