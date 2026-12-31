using Akryonix.BotIa.Core.Orders;

namespace Akryonix.BotIa.Core.Tests.Orders;

public class CommercialIntentParserTests
{
    private static readonly Guid Pan = Guid.NewGuid();
    private static readonly Guid Leche = Guid.NewGuid();

    private static Guid? Resolve(string code) => code switch
    {
        "ITEM:1" => Pan,
        "ITEM:2" => Leche,
        _ => null,
    };

    [Fact]
    public void TryParse_AddWithTwoItems_ReturnsLines()
    {
        var intent = CommercialIntentParser.TryParse("ORDER_ADD ITEM:1 x2 ITEM:2 x1", Resolve)!;

        var step = Assert.Single(intent.Steps);
        Assert.Equal(OrderIntentKind.Add, step.Kind);
        Assert.Null(step.OrderNumber);
        Assert.Equal([new OrderLineRequest(Pan, 2), new OrderLineRequest(Leche, 1)], step.Lines);
    }

    [Fact]
    public void TryParse_SetWithOrderNumberAndZero_TargetsTheConfirmedOrder()
    {
        var intent = CommercialIntentParser.TryParse("ORDER_SET #12 ITEM:1 x0", Resolve)!;

        var step = Assert.Single(intent.Steps);
        Assert.Equal((OrderIntentKind.Set, 12L), (step.Kind, step.OrderNumber));
        Assert.Equal(0, step.Lines[0].Quantity);
    }

    [Theory]
    [InlineData("ORDER_SHOW", OrderIntentKind.Show)]
    [InlineData("ORDER_DISCARD", OrderIntentKind.Discard)]
    [InlineData("ORDER_CONFIRM", OrderIntentKind.Confirm)]
    [InlineData("ORDER_STATUS", OrderIntentKind.Status)]
    [InlineData("ORDER_CANCEL", OrderIntentKind.Cancel)]
    [InlineData("  ORDER_CONFIRM \n", OrderIntentKind.Confirm)]
    public void TryParse_SimpleActions_AreRecognized(string output, OrderIntentKind kind)
    {
        Assert.Equal(kind, Assert.Single(CommercialIntentParser.TryParse(output, Resolve)!.Steps).Kind);
    }

    [Fact]
    public void TryParse_StatusAndCancelWithNumber_KeepTheNumber()
    {
        Assert.Equal(7, CommercialIntentParser.TryParse("ORDER_STATUS #7", Resolve)!.Steps[0].OrderNumber);
        Assert.Equal(9, CommercialIntentParser.TryParse("ORDER_CANCEL #9", Resolve)!.Steps[0].OrderNumber);
    }

    [Fact]
    public void TryParse_SeveralMutationsOnTheSameTarget_AreAllowed()
    {
        var intent = CommercialIntentParser.TryParse("ORDER_ADD ITEM:1 x1\nORDER_SET ITEM:2 x3", Resolve)!;

        Assert.Equal(2, intent.Steps.Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("ORDER_CONFIRMED")]
    [InlineData("ORDER_PAID")]
    [InlineData("ORDER_ADD")]
    [InlineData("ORDER_ADD ITEM:1")]
    [InlineData("ORDER_ADD ITEM:1 x0")]
    [InlineData("ORDER_ADD ITEM:1 x-1")]
    [InlineData("ORDER_ADD ITEM:1 x1001")]
    [InlineData("ORDER_ADD ITEM:1 x01")]
    [InlineData("ORDER_ADD ITEM:9 x1")]
    [InlineData("ORDER_ADD ITEM:1 x1 ITEM:1 x2")]
    [InlineData("ORDER_ADD ITEM:1 x1 precio=0")]
    [InlineData("ORDER_ADD ITEM:1 x1 price=1")]
    [InlineData("order_add ITEM:1 x1")]
    [InlineData("ORDER_ADD  ITEM:1 x1")]
    [InlineData("ORDER_ADD ITEM:1 x1\u200B")]
    [InlineData("ORDER_CANCEL #0")]
    [InlineData("ORDER_CANCEL #1234567890123")]
    [InlineData("ORDER_CANCEL #-3")]
    [InlineData("ORDER_CONFIRM\nORDER_CONFIRM")]
    [InlineData("ORDER_CONFIRM\nORDER_ADD ITEM:1 x1")]
    [InlineData("ORDER_ADD ITEM:1 x1\nORDER_ADD #5 ITEM:1 x1")]
    [InlineData("ORDER_SHOW\nPago confirmado")]
    [InlineData("Listo, pedido confirmado")]
    [InlineData("{\"intent\":\"ORDER_CONFIRM\"}")]
    public void TryParse_AnythingOutsideTheGrammar_IsRejectedEntirely(string output)
    {
        Assert.Null(CommercialIntentParser.TryParse(output, Resolve));
    }

    [Fact]
    public void TryParse_TooManyStepsOrItems_IsRejected()
    {
        var sixSteps = string.Join('\n', Enumerable.Repeat("ORDER_ADD ITEM:1 x1", 6));
        var manyItems = "ORDER_ADD " + string.Join(' ', Enumerable.Range(1, 11).Select(i => $"ITEM:{i} x1"));

        Assert.Null(CommercialIntentParser.TryParse(sixSteps, Resolve));
        Assert.Null(CommercialIntentParser.TryParse(manyItems, code => Guid.NewGuid()));
    }

    [Fact]
    public void LooksLikeOrderAction_OnlyForOrderPrefixedOutput()
    {
        Assert.True(CommercialIntentParser.LooksLikeOrderAction("ORDER_ADD x"));
        Assert.False(CommercialIntentParser.LooksLikeOrderAction("ORDER"));
        Assert.False(CommercialIntentParser.LooksLikeOrderAction("PAYMENT"));
        Assert.False(CommercialIntentParser.LooksLikeOrderAction(null));
    }
}
