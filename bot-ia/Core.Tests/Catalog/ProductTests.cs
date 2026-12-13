using Akryonix.BotIa.Core.Catalog;

namespace Akryonix.BotIa.Core.Tests.Catalog;

public class ProductTests
{
    [Fact]
    public void Create_ValidProduct_NormalizesValues()
    {
        var product = Product.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            " SKU-1 ",
            " Pan ",
            null,
            250,
            "usd",
            4,
            "{}",
            true);

        Assert.Equal("SKU-1", product.Sku);
        Assert.Equal("Pan", product.Name);
        Assert.Equal("USD", product.Currency);
    }

    [Theory]
    [InlineData(-1, 0, "{}")]
    [InlineData(0, -1, "{}")]
    [InlineData(0, 0, "[]")]
    [InlineData(0, 0, "no-json")]
    public void Create_InvalidAmountsOrAttributes_Throws(int priceCents, int stock, string attributes)
    {
        Assert.Throws<ProductValidationException>(() => Product.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            null,
            "Pan",
            null,
            priceCents,
            "USD",
            stock,
            attributes,
            true));
    }
}
