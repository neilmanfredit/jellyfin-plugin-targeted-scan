using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.TargetedScan.Configuration;

public sealed class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>
    /// Seconds to wait after a change is reported before scanning, so files that are
    /// still being moved into place are complete. Repeated reports for the same path
    /// inside this window are merged.
    /// </summary>
    public int DelaySeconds { get; set; } = 5;

    /// <summary>
    /// Optional path rewrites, one per line: <c>/tv/ =&gt; /mnt/media/tv/</c>.
    /// Applied to every reported path before it is matched to a library, so one
    /// Sonarr connection can serve several root folders.
    /// </summary>
    public string PathMappings { get; set; } = string.Empty;

    /// <summary>
    /// When a path cannot be handled (not in any library, or an error), hand it to
    /// Jellyfin's own library monitor so behaviour is never worse than without the plugin.
    /// </summary>
    public bool FallbackToLibraryMonitor { get; set; } = true;

    /// <summary>
    /// Remove library entries whose file is gone (deleted, or replaced by an upgrade with a new
    /// file name). Like Jellyfin's own scan, a replaced entry loses its watched state and resume
    /// position. Turn off to leave such entries for the scheduled library scan instead.
    /// </summary>
    public bool RemoveMissingItems { get; set; } = true;
}
