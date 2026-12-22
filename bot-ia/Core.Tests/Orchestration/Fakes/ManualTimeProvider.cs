namespace Akryonix.BotIa.Core.Tests.Orchestration.Fakes;

/// <summary>Fuente de tiempo manual con temporizadores controlados para pruebas deterministas.</summary>
public sealed class ManualTimeProvider : TimeProvider
{
    private readonly object sync = new();
    private readonly List<ManualTimer> timers = [];
    private readonly List<TimeSpan> createdDueTimes = [];
    private long timestamp;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    /// <summary>Vencimientos solicitados al crear temporizadores, en orden.</summary>
    public IReadOnlyList<TimeSpan> CreatedDueTimes => createdDueTimes;

    public override long GetTimestamp() => Interlocked.Read(ref timestamp);

    public override ITimer CreateTimer(
        TimerCallback callback,
        object? state,
        TimeSpan dueTime,
        TimeSpan period)
    {
        ArgumentNullException.ThrowIfNull(callback);
        ValidateTimeout(dueTime, nameof(dueTime));
        ValidateTimeout(period, nameof(period));

        lock (sync)
        {
            var timer = new ManualTimer(this, callback, state, dueTime, period, timestamp);
            timers.Add(timer);
            createdDueTimes.Add(dueTime);
            return timer;
        }
    }

    /// <summary>Avanza el reloj y ejecuta de forma sincrónica los temporizadores vencidos.</summary>
    public void Advance(TimeSpan elapsed)
    {
        if (elapsed < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(elapsed));
        }

        List<(TimerCallback Callback, object? State)> callbacks = [];
        lock (sync)
        {
            timestamp += elapsed.Ticks;
            foreach (var timer in timers)
            {
                if (timer.TryTakeCallback(timestamp, out var callback))
                {
                    callbacks.Add(callback);
                }
            }
        }

        foreach (var (callback, state) in callbacks)
        {
            callback(state);
        }
    }

    private static void ValidateTimeout(TimeSpan timeout, string parameterName)
    {
        if (timeout < Timeout.InfiniteTimeSpan)
        {
            throw new ArgumentOutOfRangeException(parameterName);
        }
    }

    private sealed class ManualTimer(
        ManualTimeProvider owner,
        TimerCallback callback,
        object? state,
        TimeSpan dueTime,
        TimeSpan period,
        long createdAt) : ITimer
    {
        private long dueAt = ToDueTimestamp(createdAt, dueTime);
        private long periodTicks = ToPeriodTicks(period);
        private bool disposed;

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            ValidateTimeout(dueTime, nameof(dueTime));
            ValidateTimeout(period, nameof(period));

            lock (owner.sync)
            {
                if (disposed)
                {
                    return false;
                }

                dueAt = ToDueTimestamp(owner.timestamp, dueTime);
                periodTicks = ToPeriodTicks(period);
                return true;
            }
        }

        public void Dispose()
        {
            lock (owner.sync)
            {
                disposed = true;
            }
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }

        public bool TryTakeCallback(
            long currentTimestamp,
            out (TimerCallback Callback, object? State) invocation)
        {
            if (disposed || currentTimestamp < dueAt)
            {
                invocation = default;
                return false;
            }

            invocation = (callback, state);
            dueAt = periodTicks > 0 ? currentTimestamp + periodTicks : long.MaxValue;
            return true;
        }

        private static long ToDueTimestamp(long currentTimestamp, TimeSpan dueTime) =>
            dueTime == Timeout.InfiniteTimeSpan ? long.MaxValue : currentTimestamp + dueTime.Ticks;

        private static long ToPeriodTicks(TimeSpan period) =>
            period == Timeout.InfiniteTimeSpan ? 0 : period.Ticks;
    }
}
