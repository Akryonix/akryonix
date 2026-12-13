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

    [Fact]
    public void Create_FieldsAtMaximumLength_ReturnsProduct()
    {
        var product = Product.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            new string('s', Product.MaxSkuLength),
            new string('n', Product.MaxNameLength),
            null,
            0,
            new string('c', Product.MaxCurrencyLength),
            0,
            "{}",
            true);

        Assert.Equal(Product.MaxSkuLength, product.Sku!.Length);
        Assert.Equal(Product.MaxNameLength, product.Name.Length);
        Assert.Equal(Product.MaxCurrencyLength, product.Currency.Length);
    }

    [Theory]
    [InlineData("sku")]
    [InlineData("name")]
    [InlineData("currency")]
    public void Create_FieldExceedsMaximumLength_ThrowsSpanishValidation(string field)
    {
        var sku = field == "sku" ? new string('s', Product.MaxSkuLength + 1) : "SKU";
        var name = field == "name" ? new string('n', Product.MaxNameLength + 1) : "Pan";
        var currency = field == "currency" ? new string('c', Product.MaxCurrencyLength + 1) : "USD";

        var exception = Assert.Throws<ProductValidationException>(() => Product.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            sku,
            name,
            null,
            0,
            currency,
            0,
            "{}",
            true));

        Assert.Contains("no puede superar", exception.Message);
    }
}
