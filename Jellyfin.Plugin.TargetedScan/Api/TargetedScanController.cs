using System.Text.Json.Serialization;
using Jellyfin.Plugin.TargetedScan.Configuration;
using Jellyfin.Plugin.TargetedScan.Core;
using MediaBrowser.Controller.Configuration;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.TargetedScan.Api;

/// <summary>A change report in the shape Sonarr/Radarr/Lidarr send to Jellyfin's /Library/Media/Updated.</summary>
public sealed class MediaUpdateInfo
{
    [JsonPropertyName("Path")]
    public string? Path { get; set; }

    [JsonPropertyName("UpdateType")]
    public string? UpdateType { get; set; }
}

public sealed class MediaUpdates
{
    [JsonPropertyName("Updates")]
    public List<MediaUpdateInfo> Updates { get; set; } = [];
}

public sealed class PathsRequest
{
    [JsonPropertyName("paths")]
    public List<string> Paths { get; set; } = [];
}

public sealed class StatusResponse
{
    [JsonPropertyName("pending")]
    public int Pending { get; init; }

    [JsonPropertyName("recent")]
    public IReadOnlyList<ScanRecord> Recent { get; init; } = [];
}

/// <summary>Just enough of the server configuration for Sonarr/Radarr's connection test.</summary>
public sealed class ServerInfoDto
{
    [JsonPropertyName("ServerName")]
    public string ServerName { get; init; } = string.Empty;

    [JsonPropertyName("UICulture")]
    public string UICulture { get; init; } = string.Empty;
}

public sealed class ConfigDto
{
    [JsonPropertyName("delaySeconds")]
    public int DelaySeconds { get; set; } = 5;

    [JsonPropertyName("pathMappings")]
    public string PathMappings { get; set; } = string.Empty;

    [JsonPropertyName("fallbackToLibraryMonitor")]
    public bool FallbackToLibraryMonitor { get; set; } = true;

    [JsonPropertyName("removeMissingItems")]
    public bool RemoveMissingItems { get; set; } = true;
}

/// <summary>
/// Point a Sonarr/Radarr "Emby / Jellyfin" connection at this server with URL Base
/// <c>/TargetedScan</c> and its library updates arrive here instead of the core endpoint.
/// All routes need an administrator API key, like the core endpoints they stand in for.
/// </summary>
[ApiController]
[Route("TargetedScan")]
[Authorize(Policy = "RequiresElevation")]
[RequestSizeLimit(1_000_000)]
public sealed class TargetedScanController : ControllerBase
{
    private const int MaxPathsPerRequest = 500;

    private readonly ScanQueue _queue;
    private readonly IServerConfigurationManager _serverConfig;
    private readonly ILogger<TargetedScanController> _logger;

    public TargetedScanController(ScanQueue queue, IServerConfigurationManager serverConfig, ILogger<TargetedScanController> logger)
    {
        _queue = queue;
        _serverConfig = serverConfig;
        _logger = logger;
    }

    /// <summary>Drop-in for POST /Library/Media/Updated.</summary>
    [HttpPost("Library/Media/Updated")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public ActionResult MediaUpdated([FromBody] MediaUpdates request)
    {
        var paths = request.Updates.Select(u => u.Path).OfType<string>().ToList();
        return EnqueueAll(paths, "Library/Media/Updated");
    }

    /// <summary>Queue one or more paths directly (scripts, manual tests).</summary>
    [HttpPost("Paths")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public ActionResult QueuePaths([FromBody] PathsRequest request) => EnqueueAll(request.Paths, "Paths");

    /// <summary>Sonarr/Radarr "Test" calls this to check the server and key.</summary>
    [HttpGet("System/Configuration")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<ServerInfoDto> GetServerConfiguration() => new ServerInfoDto
    {
        ServerName = _serverConfig.Configuration.ServerName ?? string.Empty,
        UICulture = _serverConfig.Configuration.UICulture ?? string.Empty,
    };

    /// <summary>
    /// Sonarr/Radarr look up the item's path in Jellyfin before sending an update. An empty answer
    /// makes them send their own (mapped) path, which this plugin then rewrites with its mappings.
    /// </summary>
    [HttpGet("Items")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult GetItems() => Ok(new { Items = Array.Empty<object>(), TotalRecordCount = 0, StartIndex = 0 });

    /// <summary>Accepts the "Send notifications" message so it does not fail; nothing is shown.</summary>
    [HttpPost("Notifications/Admin")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public ActionResult AdminNotification() => NoContent();

    [HttpGet("Status")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<StatusResponse> GetStatus() =>
        new StatusResponse { Pending = _queue.PendingCount, Recent = _queue.Recent() };

    [HttpGet("Configuration")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<ConfigDto> GetConfiguration()
    {
        var c = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        return new ConfigDto
        {
            DelaySeconds = c.DelaySeconds,
            PathMappings = c.PathMappings,
            FallbackToLibraryMonitor = c.FallbackToLibraryMonitor,
            RemoveMissingItems = c.RemoveMissingItems,
        };
    }

    [HttpPost("Configuration")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public ActionResult SaveConfiguration([FromBody] ConfigDto dto)
    {
        var plugin = Plugin.Instance;
        if (plugin is null)
        {
            return Problem("plugin not initialised");
        }

        if ((dto.PathMappings?.Length ?? 0) > 20_000)
        {
            return BadRequest("path mappings too long");
        }

        plugin.Configuration.DelaySeconds = Math.Clamp(dto.DelaySeconds, 0, 300);
        plugin.Configuration.PathMappings = dto.PathMappings ?? string.Empty;
        plugin.Configuration.FallbackToLibraryMonitor = dto.FallbackToLibraryMonitor;
        plugin.Configuration.RemoveMissingItems = dto.RemoveMissingItems;
        plugin.SaveConfiguration();
        _logger.LogInformation(
            "Targeted Scan: settings changed (delay {Delay}s, {Mappings} path mapping(s), fallback {Fallback})",
            plugin.Configuration.DelaySeconds,
            PathTools.ParseMappings(plugin.Configuration.PathMappings).Count,
            plugin.Configuration.FallbackToLibraryMonitor);
        return NoContent();
    }

    private ActionResult EnqueueAll(IReadOnlyCollection<string> paths, string source)
    {
        if (paths.Count == 0 || paths.Count > MaxPathsPerRequest)
        {
            return BadRequest($"send between 1 and {MaxPathsPerRequest} paths");
        }

        var mappings = PathTools.ParseMappings(Plugin.Instance?.Configuration.PathMappings);
        int rejected = 0, full = 0;
        foreach (var path in paths)
        {
            // Check before and after mapping: both the reported and the rewritten path must be
            // absolute with no "." / ".." segments, so nothing can step outside a library folder.
            var result = PathTools.IsAcceptable(path)
                ? _queue.Enqueue(PathTools.ApplyMappings(path, mappings), source)
                : EnqueueResult.Rejected;
            if (result == EnqueueResult.Rejected)
            {
                rejected++;
            }
            else if (result == EnqueueResult.Full)
            {
                full++;
            }
        }

        if (rejected > 0)
        {
            _logger.LogWarning("Targeted Scan: ignored {Count} unacceptable path(s) from {Source}", rejected, source);
        }

        if (full > 0)
        {
            _logger.LogWarning("Targeted Scan: queue full, dropped {Count} path(s) from {Source}", full, source);
            return StatusCode(StatusCodes.Status429TooManyRequests, $"queue full; {full} path(s) not queued");
        }

        return rejected == paths.Count ? BadRequest("no acceptable paths") : NoContent();
    }
}
