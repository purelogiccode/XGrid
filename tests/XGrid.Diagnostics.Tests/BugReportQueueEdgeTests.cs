using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace XGrid.Diagnostics.Tests;

/// <summary>Pins shutdown, ordering and failure-isolation edges of the report queue.</summary>
public sealed class BugReportQueueEdgeTests
{
    [Fact]
    public void Enqueue_AfterDispose_DoesNotThrow()
    {
        var queue = new BugReportQueue(
            static (_, _) => Task.CompletedTask,
            TimeSpan.Zero);
        queue.Dispose();

        queue.Enqueue(new BugReportRequest { Message = "late" });
    }

    [Fact]
    public async Task Worker_ContinuesAfterACancelledSenderAsync()
    {
        int calls = 0;
        var delivered = new List<string>();
        var gate = new SemaphoreSlim(0);
        using var queue = new BugReportQueue(
            (request, _) =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    throw new OperationCanceledException("sender cancelled");
                }

                lock (delivered)
                {
                    delivered.Add(request.Message);
                }

                gate.Release();
                return Task.CompletedTask;
            },
            TimeSpan.Zero);

        queue.Enqueue(new BugReportRequest { Message = "first" });
        queue.Enqueue(new BugReportRequest { Message = "second" });

        Assert.True(await gate.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(["second"], delivered);
    }

    [Fact]
    public async Task Enqueue_KeepsTheNewestReportsWhenTheQueueIsFullAsync()
    {
        var started = new SemaphoreSlim(0);
        var release = new SemaphoreSlim(0);
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var delivered = new List<string>();
        using var queue = new BugReportQueue(
            async (request, cancellationToken) =>
            {
                if (string.Equals(request.Message, "block", StringComparison.Ordinal))
                {
                    started.Release();
                    await release.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false);
                    return;
                }

                lock (delivered)
                {
                    delivered.Add(request.Message);
                    if (delivered.Count == 64)
                    {
                        completed.TrySetResult();
                    }
                }
            },
            TimeSpan.Zero);

        queue.Enqueue(new BugReportRequest { Message = "block" });
        Assert.True(await started.WaitAsync(TimeSpan.FromSeconds(5)));
        for (int index = 0; index < 80; index++)
        {
            queue.Enqueue(new BugReportRequest { Message = index.ToString(System.Globalization.CultureInfo.InvariantCulture) });
        }

        release.Release();
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(5));

        lock (delivered)
        {
            Assert.Equal(64, delivered.Count);
            Assert.Equal("16", delivered[0]);
            Assert.Equal("79", delivered[^1]);
        }
    }

    [Fact]
    public void Dispose_IsSafeFromMultipleThreads()
    {
        var queue = new BugReportQueue(
            static (_, _) => Task.CompletedTask,
            TimeSpan.Zero);

        Parallel.Invoke(queue.Dispose, queue.Dispose, queue.Dispose);
    }
}
