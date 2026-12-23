namespace Akryonix.BotIa.Core.Messages;

/// <summary>Política pura de decisión de reintento y cálculo de próxima ejecución para envíos salientes.</summary>
public static class OutboundDeliveryRetryPolicy
{
    public static readonly TimeSpan DefaultBaseDelay = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan MaxBackoffDelay = TimeSpan.FromMinutes(15);

    /// <summary>
    /// Solo autoriza reintento automático cuando la no entrega fue explícitamente establecida,
    /// el error es reintentable y quedan intentos disponibles.
    /// </summary>
    public static bool ShouldRetry(OutboundDeliveryResult result, int attempt, int maxAttempts)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(attempt);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxAttempts);

        return result.Outcome == OutboundDeliveryOutcome.RetryableFailure && attempt < maxAttempts;
    }

    /// <summary>
    /// Calcula el instante del próximo intento respetando <paramref name="providerRetryAfter"/> válido
    /// o aplicando espera exponencial acotada.
    /// </summary>
    public static DateTimeOffset? ComputeRetryAt(
        DateTimeOffset now,
        int attempt,
        TimeSpan? providerRetryAfter)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(attempt);

        if (providerRetryAfter is { } suggested && suggested > TimeSpan.Zero)
        {
            return TryAdd(now, suggested);
        }

        var exponent = Math.Min(attempt - 1, 10);
        var delay = TimeSpan.FromTicks(DefaultBaseDelay.Ticks * (1L << exponent));
        if (delay > MaxBackoffDelay)
        {
            delay = MaxBackoffDelay;
        }

        return TryAdd(now, delay);
    }

    private static DateTimeOffset? TryAdd(DateTimeOffset now, TimeSpan delay)
    {
        try
        {
            return now + delay;
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }
}
