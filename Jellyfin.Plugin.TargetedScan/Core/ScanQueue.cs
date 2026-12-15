using System.Collections.Concurrent;
using System.Text.Json.Serialization;
using System.Threading.Channels;

namespace Jellyfin.Plugin.TargetedScan.Core;

/// <summary>One processed path, shown on the plugin page.</summary>
public sealed class ScanRecord
{
    [JsonPropertyName("time")]
    public DateTime Time { get; init; }

    [JsonPropertyName("source")]
    public string Source { get; init; } = string.Empty;

    [JsonPropertyName("path")]
    public string Path { get; init; } = string.Empty;

    [JsonPropertyName("action")]
    public string Action { get; init; } = string.Empty;

    [JsonPropertyName("item")]
    public string? Item { get; init; }

    [JsonPropertyName("detail")]
    public string Detail { get; init; } = string.Empty;

    [JsonPropertyName("durationMs")]
    public long DurationMs { get; init; }
}

public enum EnqueueResult
{
    Queued,
    Duplicate,
    Full,
    Rejected,
}

/// <summary>A reported change waiting to be processed.</summary>
public sealed record PendingPath(string Path, string Source, DateTime ReceivedUtc);

/// <summary>
/// De-duplicating queue of changed paths plus a short history of results.
/// A path already waiting is not queued twice (a season pack reports many files at once).
/// </summary>
public sealed class ScanQueue
{
    public const int MaxRecent = 50;
    public const int MaxPending = 1000;

    private readonly Channel<PendingPath> _channel = Channel.CreateUnbounded<PendingPath>(
        new UnboundedChannelOptions { SingleReader = true });

    private readonly ConcurrentDictionary<string, byte> _pending = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<ScanRecord> _recent = new();

    private readonly object _gate = new();

    public int PendingCount => _pending.Count;

    internal ChannelReader<PendingPath> Reader => _channel.Reader;

    /// <summary>Queues a (mapped) path.</summary>
    public EnqueueResult Enqueue(string path, string source)
    {
        var p = PathTools.Normalize(path);
        if (!PathTools.IsAcceptable(p))
        {
            return EnqueueResult.Rejected;
        }

        lock (_gate)
        {
            if (_pending.ContainsKey(p))
            {
                return EnqueueResult.Duplicate;
            }

            if (_pending.Count >= MaxPending)
            {
                return EnqueueResult.Full;
            }

            _pending[p] = 0;
            if (!_channel.Writer.TryWrite(new PendingPath(p, source, DateTime.UtcNow)))
            {
                _pending.TryRemove(p, out _);
                return EnqueueResult.Full;
            }
        }

        return EnqueueResult.Queued;
    }

    internal void MarkStarted(string path)
    {
        lock (_gate)
        {
            _pending.TryRemove(path, out _);
        }
    }

    public void Record(ScanRecord record)
    {
        _recent.Enqueue(record);
        while (_recent.Count > MaxRecent && _recent.TryDequeue(out _))
        {
        }
    }

    public IReadOnlyList<ScanRecord> Recent() => _recent.Reverse().ToList();
}
