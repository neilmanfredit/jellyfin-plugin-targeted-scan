using System.Diagnostics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.TargetedScan.Core;

/// <summary>Processes queued paths one at a time, after the configured settle delay.</summary>
public sealed class ScanWorker : BackgroundService
{
    private readonly ScanQueue _queue;
    private readonly TargetedScanner _scanner;
    private readonly ILogger<ScanWorker> _logger;

    public ScanWorker(ScanQueue queue, TargetedScanner scanner, ILogger<ScanWorker> logger)
    {
        _queue = queue;
        _scanner = scanner;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var pending in _queue.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
        {
            var config = Plugin.Instance?.Configuration;
            var delay = TimeSpan.FromSeconds(Math.Clamp(config?.DelaySeconds ?? 5, 0, 300));
            var wait = pending.ReceivedUtc + delay - DateTime.UtcNow;
            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, stoppingToken).ConfigureAwait(false);
            }

            // Reports for this path that arrive from now on start a new scan.
            _queue.MarkStarted(pending.Path);
            var sw = Stopwatch.StartNew();
            ScanResult result;
            try
            {
                result = await _scanner.ProcessAsync(pending.Path, config?.FallbackToLibraryMonitor ?? true, config?.RemoveMissingItems ?? true, stoppingToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Targeted Scan: unexpected error for {Path}", pending.Path);
                result = new ScanResult(ScanAction.Failed, ex.Message);
            }

            _queue.Record(new ScanRecord
            {
                Time = DateTime.UtcNow,
                Source = pending.Source,
                Path = pending.Path,
                Action = result.Action.ToString(),
                Item = result.ItemName,
                Detail = result.Detail,
                DurationMs = sw.ElapsedMilliseconds,
            });
        }
    }
}
