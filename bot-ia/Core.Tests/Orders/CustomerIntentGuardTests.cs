using Akryonix.BotIa.Core.Orders;

namespace Akryonix.BotIa.Core.Tests.Orders;

public class CustomerIntentGuardTests
{
    [Theory]
    [InlineData("confirmo")]
    [InlineData("Confirmo.")]
    [InlineData("  CONFIRMO  ")]
    [InlineData("sí, confirmo")]
    [InlineData("Si confirmo el pedido")]
    [InlineData("confirmo mi pedido por favor")]
    [InlineData("ok confirmo gracias")]
    [InlineData("¡Confirmo!")]
    public void IsExplicitConfirmation_ExplicitForms_ReturnsTrue(string text) =>
        Assert.True(CustomerIntentGuard.IsExplicitConfirmation(text));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("no confirmo")]
    [InlineData("nunca confirmo")]
    [InlineData("¿confirmo?")]
    [InlineData("sí")]
    [InlineData("ok")]
    [InlineData("dale")]
    [InlineData("confirmo pero cámbialo a 5")]
    [InlineData("confirmo y cancelo el otro")]
    [InlineData("no sé si confirmo")]
    [InlineData("confirmar")]
    [InlineData("gracias")]
    public void IsExplicitConfirmation_AmbiguousNegatedOrUnrelated_ReturnsFalse(string? text) =>
        Assert.False(CustomerIntentGuard.IsExplicitConfirmation(text));

    [Fact]
    public void IsExplicitConfirmation_VeryLongText_ReturnsFalse() =>
        Assert.False(CustomerIntentGuard.IsExplicitConfirmation("confirmo" + new string(' ', 600) + "confirmo"));

    [Theory]
    [InlineData("cancela el pedido #12")]
    [InlineData("quiero cancelar mi pedido")]
    [InlineData("Anula el pedido 4, por favor")]
    [InlineData("sí, cancélalo")]
    public void ExpressesCancellation_AffirmativeRequests_ReturnsTrue(string text) =>
        Assert.True(CustomerIntentGuard.ExpressesCancellation(text));

    [Theory]
    [InlineData("no quiero cancelar")]
    [InlineData("no canceles el pedido")]
    [InlineData("¿puedo cancelar el pedido?")]
    [InlineData("cómo cancelo un pedido")]
    [InlineData("gracias")]
    [InlineData("")]
    [InlineData(null)]
    public void ExpressesCancellation_NegatedQuestionsOrUnrelated_ReturnsFalse(string? text) =>
        Assert.False(CustomerIntentGuard.ExpressesCancellation(text));

    [Theory]
    [InlineData("pedido #12: agrega 2", 12, true)]
    [InlineData("cambia el pedido 12 a cinco", 12, true)]
    [InlineData("pedido #123", 12, false)]
    [InlineData("quiero 12 panes", 5, false)]
    [InlineData("¿puedo cambiar el pedido #12?", 12, false)]
    [InlineData("pedido #12", 0, false)]
    [InlineData(null, 12, false)]
    public void MentionsOrderNumber_RequiresTheStandaloneNumber(string? text, long number, bool expected) =>
        Assert.Equal(expected, CustomerIntentGuard.MentionsOrderNumber(text, number));
}
