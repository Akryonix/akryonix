using Akryonix.BotIa.Core.Orders;

namespace Akryonix.BotIa.Core.Tests.Orders;

public class OrderMessagesTests
{
    private static OrderSnapshot Order(OrderStatus status = OrderStatus.PendingPayment) => new(
        Guid.NewGuid(), 12, status, "USD",
        [new OrderLineSnapshot(Guid.NewGuid(), "Pan", "product", 305, 2), new OrderLineSnapshot(Guid.NewGuid(), "Corte", "service", 1000, 1)],
        DateTimeOffset.UnixEpoch);

    [Fact]
    public void Snapshot_Total_IsTheSumOfLinesInIntegerCents()
    {
        Assert.Equal(1610, Order().TotalCents);
        Assert.Equal("USD 16.10", MoneyFormat.Format("USD", Order().TotalCents));
        Assert.Equal("USD 0.05", MoneyFormat.Format("USD", 5));
    }

    [Fact]
    public void Snapshot_LineTotal_DoesNotOverflowInt()
    {
        var line = new OrderLineSnapshot(Guid.NewGuid(), "Caro", "product", int.MaxValue, 1000);

        Assert.Equal((long)int.MaxValue * 1000, line.LineTotalCents);
    }

    [Fact]
    public void DraftSummary_AsksForMoreItemsAndExplicitConfirmation_WithoutClaimingAReservation()
    {
        var text = OrderMessages.DraftSummary(Order(OrderStatus.Draft));

        Assert.Contains("2 × Pan — USD 6.10", text);
        Assert.Contains("Total: USD 16.10", text);
        Assert.Contains("¿Quieres agregar algo más?", text);
        Assert.Contains("confirmo", text);
        Assert.Contains("Todavía no está confirmado ni reservado", text);
    }

    [Fact]
    public void Confirmed_NeverClaimsThePaymentIsVerified()
    {
        var text = OrderMessages.Confirmed(Order());

        Assert.Contains("Pedido #12 confirmado", text);
        Assert.Contains("pendiente de verificación de pago", text);
        Assert.Contains("NO está verificado", text);
        Assert.DoesNotContain("pagado", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void StockProblems_ListShortagesAndAlternatives()
    {
        var text = OrderMessages.StockProblems(
            [new StockProblem("Pan", 5, 2, false), new StockProblem("Leche", 1, 0, false), new StockProblem("Viejo", 1, 3, true)],
            [new StockAlternative("Galletas", "USD", 250, 9, false), new StockAlternative("Corte", "USD", 1000, 0, true)],
            OrderMessages.ReservationFailedHeader);

        Assert.Contains("No se reservó nada", text);
        Assert.Contains("Pan: pediste 5 y hay 2 disponibles", text);
        Assert.Contains("Leche: no está disponible", text);
        Assert.Contains("Viejo: no está disponible", text);
        Assert.Contains("Galletas · USD 2.50 · 9 disponibles", text);
        Assert.Contains("Corte · USD 10.00 · Servicio", text);
    }

    [Fact]
    public void Messages_AreBoundedForTelegram()
    {
        var lines = Enumerable.Range(0, 400).Select(i => new OrderLineSnapshot(Guid.NewGuid(), new string('x', 190), "product", 100, 1)).ToList();
        var big = new OrderSnapshot(Guid.NewGuid(), 1, OrderStatus.Draft, "USD", lines, DateTimeOffset.UnixEpoch);

        Assert.True(OrderMessages.DraftSummary(big).Length <= 4096);
        Assert.True(OrderMessages.Detail(big).Length <= 4096);
    }

    [Fact]
    public void NotModifiable_NamesTheStateWithoutRevealingAnythingElse()
    {
        var text = OrderMessages.NotModifiable(7, OrderStatus.Cancelled);

        Assert.Contains("#7", text);
        Assert.Contains("Cancelado", text);
    }
}
