using Akryonix.BotIa.Core.Conversations;

namespace Akryonix.BotIa.Core.Tests.Conversations;

public class CustomerServiceWindowTests
{
    private static readonly DateTimeOffset LastInbound = new(2026, 12, 7, 15, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Evaluate_NoInboundMessage_RequiresTemplate()
    {
        var status = CustomerServiceWindow.Evaluate(lastInboundAt: null, now: LastInbound);

        Assert.False(status.IsOpen);
        Assert.Null(status.ExpiresAt);
        Assert.Equal(OutboundMessageType.Template, status.AllowedMessageType);
    }

    [Theory]
    [InlineData(0)]          // el cliente acaba de escribir
    [InlineData(60)]         // 1 hora después
    [InlineData(1439)]       // 23 h 59 min después
    public void Evaluate_WithinTwentyFourHours_AllowsFreeForm(int minutesAfter)
    {
        var status = CustomerServiceWindow.Evaluate(LastInbound, LastInbound.AddMinutes(minutesAfter));

        Assert.True(status.IsOpen);
        Assert.Equal(OutboundMessageType.FreeForm, status.AllowedMessageType);
    }

    [Fact]
    public void Evaluate_ExactlyTwentyFourHours_IsClosed()
    {
        var status = CustomerServiceWindow.Evaluate(LastInbound, LastInbound.AddHours(24));

        Assert.False(status.IsOpen);
        Assert.Equal(OutboundMessageType.Template, status.AllowedMessageType);
    }

    [Fact]
    public void Evaluate_OneSecondBeforeExpiry_IsOpen()
    {
        var status = CustomerServiceWindow.Evaluate(LastInbound, LastInbound.AddHours(24).AddSeconds(-1));

        Assert.True(status.IsOpen);
    }

    [Fact]
    public void Evaluate_AfterTwentyFourHours_RequiresTemplate()
    {
        var status = CustomerServiceWindow.Evaluate(LastInbound, LastInbound.AddDays(3));

        Assert.False(status.IsOpen);
        Assert.Equal(OutboundMessageType.Template, status.AllowedMessageType);
    }

    [Fact]
    public void Evaluate_ReturnsExpiryTwentyFourHoursAfterLastInbound()
    {
        var status = CustomerServiceWindow.Evaluate(LastInbound, LastInbound.AddHours(2));

        Assert.Equal(LastInbound.AddHours(24), status.ExpiresAt);
    }

    [Fact]
    public void Evaluate_DifferentOffsets_ComparesTheSameInstant()
    {
        // Mismo instante expresado en hora de Quito (UTC-5) y en UTC.
        var lastInboundQuito = new DateTimeOffset(2026, 12, 7, 10, 0, 0, TimeSpan.FromHours(-5));
        var nowUtc = new DateTimeOffset(2026, 12, 8, 14, 59, 0, TimeSpan.Zero); // 23 h 59 min después

        var status = CustomerServiceWindow.Evaluate(lastInboundQuito, nowUtc);

        Assert.True(status.IsOpen);
        Assert.Equal(TimeSpan.Zero, status.ExpiresAt!.Value.Offset);
    }
}
