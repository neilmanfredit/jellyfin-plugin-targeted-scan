using Jellyfin.Plugin.TargetedScan.Core;
using Xunit;

namespace Jellyfin.Plugin.TargetedScan.Tests;

public class ScanQueueTests
{
    [Fact]
    public void Enqueue_DeduplicatesWaitingPaths()
    {
        var q = new ScanQueue();
        Assert.Equal(EnqueueResult.Queued, q.Enqueue("/tv/Show/", "test"));
        Assert.Equal(EnqueueResult.Duplicate, q.Enqueue("/tv/Show", "test"));
        Assert.Equal(1, q.PendingCount);

        q.MarkStarted("/tv/Show");
        Assert.Equal(EnqueueResult.Queued, q.Enqueue("/tv/Show", "test"));
    }

    [Theory]
    [InlineData("   ")]
    [InlineData("relative/path")]
    [InlineData("/movies/../etc/x")]
    public void Enqueue_RejectsUnacceptable(string path)
    {
        var q = new ScanQueue();
        Assert.Equal(EnqueueResult.Rejected, q.Enqueue(path, "test"));
        Assert.Equal(0, q.PendingCount);
    }

    [Fact]
    public void Enqueue_ReportsFullAtMaxPending()
    {
        var q = new ScanQueue();
        for (var i = 0; i < ScanQueue.MaxPending; i++)
        {
            Assert.Equal(EnqueueResult.Queued, q.Enqueue("/p/" + i, "test"));
        }

        Assert.Equal(EnqueueResult.Full, q.Enqueue("/p/overflow", "test"));
        Assert.Equal(ScanQueue.MaxPending, q.PendingCount);
    }

    [Fact]
    public void Enqueue_ConcurrentReportsNeverExceedLimitOrDuplicate()
    {
        var q = new ScanQueue();
        var queued = 0;
        Parallel.For(0, ScanQueue.MaxPending * 2, i =>
        {
            // every path reported twice, from different threads
            if (q.Enqueue("/p/" + (i % (ScanQueue.MaxPending + 200)), "test") == EnqueueResult.Queued)
            {
                Interlocked.Increment(ref queued);
            }
        });

        Assert.Equal(ScanQueue.MaxPending, queued);
        Assert.Equal(ScanQueue.MaxPending, q.PendingCount);
    }

    [Fact]
    public void Recent_KeepsNewestFirstAndCapped()
    {
        var q = new ScanQueue();
        for (var i = 0; i < ScanQueue.MaxRecent + 10; i++)
        {
            q.Record(new ScanRecord { Path = "/p/" + i });
        }

        var recent = q.Recent();
        Assert.Equal(ScanQueue.MaxRecent, recent.Count);
        Assert.Equal("/p/" + (ScanQueue.MaxRecent + 9), recent[0].Path);
    }
}
