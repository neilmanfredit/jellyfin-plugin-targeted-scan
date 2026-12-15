using Jellyfin.Plugin.TargetedScan.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.TargetedScan;

/// <summary>
/// Targeted Scan: adds or refreshes only the folder that changed when Sonarr, Radarr
/// or any other client reports a new file, instead of re-validating the whole library.
/// </summary>
public sealed class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    public const string PluginGuid = "541a1b7a-9b88-4ddd-b282-1bdc24868ea8";

    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
    }

    public static Plugin? Instance { get; private set; }

    public override string Name => "Targeted Scan";

    public override Guid Id => Guid.Parse(PluginGuid);

    public override string Description =>
        "Adds new films and episodes in seconds by scanning only the folder that changed, not the whole library.";

    public IEnumerable<PluginPageInfo> GetPages() =>
    [
        new PluginPageInfo
        {
            Name = "targetedscanconfig",
            DisplayName = "Targeted Scan",
            EmbeddedResourcePath = $"{GetType().Namespace}.Web.configpage.html",
        },
        new PluginPageInfo
        {
            Name = "targetedscanconfigjs",
            EmbeddedResourcePath = $"{GetType().Namespace}.Web.configpage.js",
        },
    ];
}
