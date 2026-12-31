using Akryonix.BotIa.Core.Commands;

namespace Akryonix.BotIa.Core.Tests.Commands;

public class TelegramCommandTests
{
    [Theory]
    [InlineData("/start", TelegramCommandKind.Start)]
    [InlineData("/START", TelegramCommandKind.Start)]
    [InlineData("/start ref123", TelegramCommandKind.Start)]
    [InlineData("/help", TelegramCommandKind.Help)]
    [InlineData("/ayuda", TelegramCommandKind.Help)]
    [InlineData("/catalogo", TelegramCommandKind.Catalog)]
    [InlineData("/catálogo", TelegramCommandKind.Catalog)]
    [InlineData("/stock", TelegramCommandKind.Stock)]
    [InlineData("/stock@MiBot", TelegramCommandKind.Stock)]
    [InlineData("/admin", TelegramCommandKind.Admin)]
    [InlineData("/pedidos", TelegramCommandKind.Orders)]
    [InlineData("  /pedidos  ", TelegramCommandKind.Orders)]
    [InlineData("/borrar", TelegramCommandKind.Unknown)]
    [InlineData("/", TelegramCommandKind.Unknown)]
    [InlineData("//admin", TelegramCommandKind.Unknown)]
    [InlineData("/admin;DROP TABLE orders", TelegramCommandKind.Unknown)]
    public void Parse_Command_ReturnsExpectedKind(string text, TelegramCommandKind expected)
    {
        Assert.Equal(expected, TelegramCommandParser.Parse(text)!.Kind);
    }

    [Theory]
    [InlineData("hola")]
    [InlineData("quiero /stock")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Parse_NotACommand_ReturnsNull(string? text)
    {
        Assert.Null(TelegramCommandParser.Parse(text));
    }

    [Fact]
    public void Parse_StockWithName_KeepsOnlyTheBoundedArgument()
    {
        var command = TelegramCommandParser.Parse("/stock   Pan integral ")!;
        var long_ = TelegramCommandParser.Parse("/stock " + new string('a', 500))!;

        Assert.Equal("Pan integral", command.Argument);
        Assert.Equal(TelegramCommandParser.MaxArgumentLength, long_.Argument!.Length);
    }

    [Fact]
    public void Parse_ArgumentOnOtherCommands_IsIgnored()
    {
        Assert.Null(TelegramCommandParser.Parse("/admin todo")!.Argument);
        Assert.Null(TelegramCommandParser.Parse("/pedidos 12")!.Argument);
    }

    [Fact]
    public void Allowlist_RequiresExactTenantChannelAndSender()
    {
        var tenant = Guid.NewGuid();
        var channel = Guid.NewGuid();
        var allowlist = new TelegramAdminAllowlist([new TelegramAdminEntry(tenant, channel, 42)]);

        Assert.True(allowlist.IsAuthorized(tenant, channel, 42));
        Assert.False(allowlist.IsAuthorized(Guid.NewGuid(), channel, 42));
        Assert.False(allowlist.IsAuthorized(tenant, Guid.NewGuid(), 42));
        Assert.False(allowlist.IsAuthorized(tenant, channel, 43));
    }

    [Fact]
    public void Allowlist_EmptyOrInvalidEntries_FailClosed()
    {
        var tenant = Guid.NewGuid();
        var channel = Guid.NewGuid();
        var invalid = new TelegramAdminAllowlist([
            new TelegramAdminEntry(Guid.Empty, channel, 1),
            new TelegramAdminEntry(tenant, Guid.Empty, 1),
            new TelegramAdminEntry(tenant, channel, 0),
            new TelegramAdminEntry(tenant, channel, -5),
        ]);

        Assert.False(TelegramAdminAllowlist.Empty.IsAuthorized(tenant, channel, 1));
        Assert.False(invalid.IsAuthorized(tenant, channel, 1));
        Assert.False(invalid.IsAuthorized(Guid.Empty, channel, 1));
    }

    [Fact]
    public void Messages_CatalogAndStock_ShowPersistedValuesAndMarkSoldOutAndServices()
    {
        var entries = new[]
        {
            new CatalogEntry("Pan", "USD", 305, "product", 28),
            new CatalogEntry("Leche", "USD", 150, "product", 0),
            new CatalogEntry("Corte", "USD", 1000, "service", 0),
        };

        var catalog = CommandMessages.Catalog(entries);
        var stock = CommandMessages.Stock(entries, null);

        Assert.Contains("Pan · USD 3.05 · 28 disponibles", catalog);
        Assert.Contains("Leche · USD 1.50 · Agotado", catalog);
        Assert.Contains("Corte · USD 10.00 · Servicio", catalog);
        Assert.Contains("Pan · 28 disponibles", stock);
    }

    [Fact]
    public void Messages_StockWithNoMatch_AndEmptyCatalog_AreSafe()
    {
        Assert.Contains("No encontré", CommandMessages.Stock([], "xyz"));
        Assert.Equal(CommandMessages.EmptyCatalog, CommandMessages.Catalog([]));
        Assert.Equal("Aún no tienes pedidos.", CommandMessages.Orders([]));
    }

    [Fact]
    public void Messages_LargeCatalog_NeverExceedsTheTelegramLimit()
    {
        var entries = Enumerable.Range(0, 400).Select(i => new CatalogEntry($"Artículo {i:D4} con nombre largo", "USD", 100, "product", 5)).ToList();

        Assert.True(CommandMessages.Catalog(entries).Length <= 4096);
    }
}
