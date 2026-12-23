using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Infrastructure.Telegram;

namespace Akryonix.BotIa.Infrastructure.Tests.Telegram;

public class ConfiguredTelegramBotTokenResolverTests
{
    private static readonly Guid TenantA = Guid.Parse("00000000-0000-4000-a000-0000000000a1");
    private static readonly Guid TenantB = Guid.Parse("00000000-0000-4000-a000-0000000000b2");
    private static readonly Guid ChannelA = Guid.Parse("00000000-0000-4000-b000-0000000000a1");
    private static readonly Guid ChannelB = Guid.Parse("00000000-0000-4000-b000-0000000000b2");
    private const string TokenA = "1111111:AAA_secreto-a";
    private const string TokenB = "2222222:BBB_secreto-b";

    private static ConfiguredTelegramBotTokenResolver Resolver() => new(
    [
        new TelegramBotBinding(TenantA, ChannelA, "cuentaA", TokenA),
        new TelegramBotBinding(TenantB, ChannelB, "cuentaB", TokenB),
    ]);

    [Fact]
    public async Task ResolveBotTokenAsync_ExactBinding_ReturnsItsToken()
    {
        var resolver = Resolver();

        Assert.Equal(TokenA, await resolver.ResolveBotTokenAsync(new TelegramChannelAccount(TenantA, ChannelA, "cuentaA"), default));
        Assert.Equal(TokenB, await resolver.ResolveBotTokenAsync(new TelegramChannelAccount(TenantB, ChannelB, "cuentaB"), default));
    }

    [Fact]
    public async Task ResolveBotTokenAsync_NonExactBinding_ReturnsNull()
    {
        var resolver = Resolver();
        var requests = new[]
        {
            new TelegramChannelAccount(TenantA, ChannelA, "otraCuenta"),
            new TelegramChannelAccount(TenantA, ChannelA, "CUENTAA"), // comparación ordinal
            new TelegramChannelAccount(TenantA, ChannelA, "cuentaA "),
            new TelegramChannelAccount(TenantA, ChannelB, "cuentaA"), // canal de otro vínculo
            new TelegramChannelAccount(TenantB, ChannelA, "cuentaA"), // tenant de otro vínculo
            new TelegramChannelAccount(TenantA, ChannelB, "cuentaB"),
            new TelegramChannelAccount(Guid.NewGuid(), Guid.NewGuid(), "cuentaA"),
        };

        foreach (var request in requests)
        {
            Assert.Null(await resolver.ResolveBotTokenAsync(request, default));
        }
    }

    [Fact]
    public void Constructor_NoBindings_Throws() =>
        Assert.Throws<ArgumentException>(() => new ConfiguredTelegramBotTokenResolver([]));

    [Theory]
    [InlineData("", "cuenta", "1:abc")]
    [InlineData("a", "", "1:abc")]
    [InlineData("a", "cuenta con espacio", "1:abc")]
    [InlineData("a", "cuenta", "sin-formato")]
    [InlineData("a", "cuenta", "12:")]
    [InlineData("a", "cuenta", ":abc")]
    [InlineData("a", "cuenta", "12:ab/cd")]
    [InlineData("a", "cuenta", "12:ab cd")]
    public void Constructor_InvalidBinding_ThrowsWithoutLeakingToken(string tenant, string account, string token)
    {
        var tenantId = tenant == "" ? Guid.Empty : TenantA;

        var exception = Assert.Throws<ArgumentException>(() => new ConfiguredTelegramBotTokenResolver(
            [new TelegramBotBinding(tenantId, ChannelA, account, token)]));

        Assert.DoesNotContain(token.Length > 3 ? token : "zzz", exception.Message);
    }

    [Fact]
    public void Constructor_DuplicateTenantAndChannel_Throws() =>
        Assert.Throws<ArgumentException>(() => new ConfiguredTelegramBotTokenResolver(
        [
            new TelegramBotBinding(TenantA, ChannelA, "cuentaA", TokenA),
            new TelegramBotBinding(TenantA, ChannelA, "cuentaOtra", TokenB),
        ]));

    [Fact]
    public void Constructor_TokenSharedByTwoAccounts_ThrowsWithoutLeakingToken()
    {
        var exception = Assert.Throws<ArgumentException>(() => new ConfiguredTelegramBotTokenResolver(
        [
            new TelegramBotBinding(TenantA, ChannelA, "cuentaA", TokenA),
            new TelegramBotBinding(TenantB, ChannelB, "cuentaB", TokenA),
        ]));

        Assert.DoesNotContain(TokenA, exception.Message);
    }

    [Fact]
    public void ToString_DoesNotExposeToken() =>
        Assert.DoesNotContain(TokenA, new TelegramBotBinding(TenantA, ChannelA, "cuentaA", TokenA).ToString());
}
