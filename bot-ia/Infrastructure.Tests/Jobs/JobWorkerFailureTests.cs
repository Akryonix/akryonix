using Akryonix.BotIa.Core.Jobs;
using Akryonix.BotIa.Infrastructure.Jobs;

namespace Akryonix.BotIa.Infrastructure.Tests.Jobs;

public class JobWorkerFailureTests
{
    private static readonly TimeSpan Polling = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan Failure = TimeSpan.FromSeconds(7);

    [Fact]
    public async Task RunAsync_CycleFails_WaitsBoundedFailureDelayAndKeepsRunning()
    {
        using var cancellation = new CancellationTokenSource();
        var calls = 0;
        var waits = new List<TimeSpan>();
        var notified = new List<Exception>();
        var worker = new JobWorker(
            _ => ++calls < 3
                ? Task.FromException<JobProcessingOutcome>(new TimeoutException())
                : Task.FromResult(JobProcessingOutcome.Idle),
            Polling,
            Failure,
            (delay, _) =>
            {
                waits.Add(delay);
                if (waits.Count == 3)
                {
                    cancellation.Cancel();
                }

                return Task.CompletedTask;
            },
            notified.Add);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => worker.RunAsync(cancellation.Token));

        Assert.Equal(3, calls);
        Assert.Equal(2, notified.Count);
        Assert.Equal([Failure, Failure, Polling], waits);
    }

    [Fact]
    public async Task RunAsync_FailingCycle_NeverSpinsWithoutWaiting()
    {
        using var cancellation = new CancellationTokenSource();
        var cycles = 0;
        var waits = 0;
        var worker = new JobWorker(
            _ =>
            {
                cycles++;
                return Task.FromException<JobProcessingOutcome>(new InvalidOperationException());
            },
            Polling,
            Failure,
            (_, _) =>
            {
                waits++;
                if (waits == 5)
                {
                    cancellation.Cancel();
                }

                return Task.CompletedTask;
            });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => worker.RunAsync(cancellation.Token));

        Assert.Equal(cycles, waits);
    }

    [Fact]
    public async Task RunAsync_CancellationInsideCycle_PropagatesWithoutFailureDelay()
    {
        using var cancellation = new CancellationTokenSource();
        var waits = 0;
        var worker = new JobWorker(
            token =>
            {
                cancellation.Cancel();
                token.ThrowIfCancellationRequested();
                return Task.FromResult(JobProcessingOutcome.Idle);
            },
            Polling,
            Failure,
            (_, _) =>
            {
                waits++;
                return Task.CompletedTask;
            });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => worker.RunAsync(cancellation.Token));

        Assert.Equal(0, waits);
    }

    [Fact]
    public async Task RunAsync_ObserverThrows_DoesNotBreakTheLoop()
    {
        using var cancellation = new CancellationTokenSource();
        var worker = new JobWorker(
            _ => Task.FromException<JobProcessingOutcome>(new InvalidOperationException()),
            Polling,
            Failure,
            (_, _) =>
            {
                cancellation.Cancel();
                return Task.CompletedTask;
            },
            _ => throw new InvalidOperationException("observador"));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => worker.RunAsync(cancellation.Token));
    }

    [Fact]
    public async Task RunAsync_WithoutFailureDelay_PropagatesCycleFailure()
    {
        var worker = new JobWorker(
            _ => Task.FromException<JobProcessingOutcome>(new InvalidOperationException("fallo")),
            Polling,
            failureDelay: null);

        await Assert.ThrowsAsync<InvalidOperationException>(() => worker.RunAsync(CancellationToken.None));
    }

    [Fact]
    public void Constructor_NonPositiveDelays_Throw()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new JobWorker(_ => Task.FromResult(JobProcessingOutcome.Idle), TimeSpan.Zero, Failure));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new JobWorker(_ => Task.FromResult(JobProcessingOutcome.Idle), Polling, TimeSpan.Zero));
    }
}
