using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Messages;

namespace Akryonix.BotIa.Core.Tests.Messages;

public class OutboundDeliveryTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 22, 15, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ConfirmedSent_ValidMessageId_SetsSentWithoutReason()
    {
        var result = OutboundDeliveryResult.ConfirmedSent(42);

        Assert.Equal(OutboundDeliveryOutcome.Sent, result.Outcome);
        Assert.Equal(42, result.ProviderMessageId);
        Assert.Null(result.ReasonCode);
        Assert.Null(result.ProviderErrorCode);
        Assert.Null(result.RetryAfter);
    }

    [Fact]
    public void ConfirmedSent_NegativeMessageId_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => OutboundDeliveryResult.ConfirmedSent(-1));
    }

    [Fact]
    public void Retryable_NegativeRetryAfter_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            OutboundDeliveryResult.Retryable(OutboundDeliveryReason.RetryableRejection, 429, TimeSpan.FromSeconds(-1)));
    }

    [Theory]
    [InlineData(1, 3, true)]
    [InlineData(2, 3, true)]
    [InlineData(3, 3, false)]
    [InlineData(4, 3, false)]
    public void ShouldRetry_RetryableFailure_DependsOnRemainingAttempts(int attempt, int maxAttempts, bool expected)
    {
        var result = OutboundDeliveryResult.Retryable(OutboundDeliveryReason.RetryableRejection, 429);

        Assert.Equal(expected, OutboundDeliveryRetryPolicy.ShouldRetry(result, attempt, maxAttempts));
    }

    [Fact]
    public void ShouldRetry_PermanentOrUncertainOrSent_ReturnsFalse()
    {
        Assert.False(OutboundDeliveryRetryPolicy.ShouldRetry(
            OutboundDeliveryResult.Permanent(OutboundDeliveryReason.PermanentRejection, 403), 1, 5));
        Assert.False(OutboundDeliveryRetryPolicy.ShouldRetry(
            OutboundDeliveryResult.Ambiguous(OutboundDeliveryReason.TransportTimeout), 1, 5));
        Assert.False(OutboundDeliveryRetryPolicy.ShouldRetry(
            OutboundDeliveryResult.ConfirmedSent(10), 1, 5));
    }

    [Fact]
    public void ComputeRetryAt_ProviderRetryAfter_IsRespectedWithoutTruncation()
    {
        Assert.Equal(
            T0.AddSeconds(45),
            OutboundDeliveryRetryPolicy.ComputeRetryAt(T0, attempt: 1, TimeSpan.FromSeconds(45)));
        Assert.Equal(
            T0.AddHours(5),
            OutboundDeliveryRetryPolicy.ComputeRetryAt(T0, attempt: 1, TimeSpan.FromHours(5)));
    }

    [Fact]
    public void ComputeRetryAt_UnrepresentableProviderTimestamp_ReturnsNull()
    {
        Assert.Null(OutboundDeliveryRetryPolicy.ComputeRetryAt(
            DateTimeOffset.MaxValue.AddMinutes(-1),
            attempt: 1,
            TimeSpan.FromHours(2)));
    }

    [Fact]
    public void ComputeRetryAt_WithoutProviderHint_UsesBoundedExponentialBackoff()
    {
        Assert.Equal(T0.AddSeconds(15), OutboundDeliveryRetryPolicy.ComputeRetryAt(T0, attempt: 1, null));
        Assert.Equal(T0.AddSeconds(30), OutboundDeliveryRetryPolicy.ComputeRetryAt(T0, attempt: 2, null));
        Assert.Equal(T0.AddSeconds(60), OutboundDeliveryRetryPolicy.ComputeRetryAt(T0, attempt: 3, null));
        Assert.Equal(
            T0 + OutboundDeliveryRetryPolicy.MaxBackoffDelay,
            OutboundDeliveryRetryPolicy.ComputeRetryAt(T0, attempt: 20, null));
    }

    [Fact]
    public void TelegramChannelAccount_EmptyOrBlankIdentity_Throws()
    {
        Assert.Throws<ArgumentException>(() => new TelegramChannelAccount(Guid.Empty, Guid.NewGuid(), "bot-1"));
        Assert.Throws<ArgumentException>(() => new TelegramChannelAccount(Guid.NewGuid(), Guid.Empty, "bot-1"));
        Assert.Throws<ArgumentException>(() => new TelegramChannelAccount(Guid.NewGuid(), Guid.NewGuid(), " "));
    }

    [Fact]
    public void TelegramSendRequest_ToString_RedactsTokenAndText()
    {
        var account = new TelegramChannelAccount(Guid.NewGuid(), Guid.NewGuid(), "bot-1");
        var request = new TelegramSendRequest(account, "super-secret-token", 12345, "mensaje privado");

        var formatted = request.ToString();

        Assert.DoesNotContain("super-secret-token", formatted, StringComparison.Ordinal);
        Assert.DoesNotContain("mensaje privado", formatted, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", formatted, StringComparison.Ordinal);
    }
}
