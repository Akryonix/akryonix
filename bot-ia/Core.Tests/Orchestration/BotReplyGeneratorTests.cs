using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.BotConfigs;
using Akryonix.BotIa.Core.Catalog;
using Akryonix.BotIa.Core.Orchestration;
using Akryonix.BotIa.Core.Tests.Orchestration.Fakes;

namespace Akryonix.BotIa.Core.Tests.Orchestration;

public class BotReplyGeneratorTests
{
    private static readonly Guid TenantId = Guid.NewGuid();

    [Fact]
    public async Task GenerateAsync_CatalogEnabled_IncludesActiveProductsWithExactMoneyAndStock()
    {
        var catalog = new FakeProductCatalogReader();
        catalog.Products.Add(Product.Create(
            Guid.NewGuid(), TenantId, "PAN", "Pan de campo", null, 350, "USD", 7, "{}", true));
        var llm = new FakeLlmProvider();
        var generator = new BotReplyGenerator(catalog, llm);
        var bot = Bot(catalogEnabled: true);

        await generator.GenerateAsync(bot, "Quiero pan", CancellationToken.None);

        var request = Assert.Single(llm.Requests);
        Assert.Contains("Pan de campo", request.SystemPrompt);
        Assert.Contains("precio: USD 3.50", request.SystemPrompt);
        Assert.Contains("stock: 7", request.SystemPrompt);
        Assert.Equal(1, catalog.CallCount);
    }

    [Fact]
    public async Task GenerateAsync_CatalogDisabled_DoesNotReadCatalogOrChangePrompt()
    {
        var catalog = new FakeProductCatalogReader();
        var llm = new FakeLlmProvider();
        var generator = new BotReplyGenerator(catalog, llm);
        var bot = Bot(catalogEnabled: false);

        await generator.GenerateAsync(bot, "Hola", CancellationToken.None);

        Assert.Equal(0, catalog.CallCount);
        Assert.Equal(bot.SystemPrompt, Assert.Single(llm.Requests).SystemPrompt);
    }

    [Fact]
    public async Task GenerateAsync_WithHistory_PassesItToTheLlm()
    {
        var llm = new FakeLlmProvider();
        var generator = new BotReplyGenerator(new FakeProductCatalogReader(), llm);
        IReadOnlyList<LlmChatTurn> history =
        [
            new(LlmChatRole.User, "¿Tienen pan integral?"),
            new(LlmChatRole.Assistant, "Sí, a 1.50 USD."),
        ];

        await generator.GenerateAsync(Bot(catalogEnabled: false), "¿Y cuántos hay?", history, CancellationToken.None);

        var request = Assert.Single(llm.Requests);
        Assert.Equal("¿Y cuántos hay?", request.UserMessage);
        Assert.Equal(history, request.History);
    }

    [Fact]
    public async Task GenerateAsync_WithoutHistory_SendsEmptyHistory()
    {
        var llm = new FakeLlmProvider();
        var generator = new BotReplyGenerator(new FakeProductCatalogReader(), llm);

        await generator.GenerateAsync(Bot(catalogEnabled: false), "Hola", CancellationToken.None);

        Assert.Empty(Assert.Single(llm.Requests).History);
    }

    // ---------- Modelo alternativo ----------

    private const string FallbackModel = "modelo-alternativo";

    private static LlmProviderException TransientFailure() => new("No disponible.") { IsTransient = true };

    [Fact]
    public async Task GenerateAsync_PrimarySucceeds_DoesNotCallFallbackModel()
    {
        var llm = new FakeLlmProvider();
        var generator = new BotReplyGenerator(new FakeProductCatalogReader(), llm, FallbackModel);
        var bot = Bot(catalogEnabled: false);

        var response = await generator.GenerateAsync(bot, "Hola", CancellationToken.None);

        Assert.Equal(FakeLlmProvider.ReplyText, response.Text);
        Assert.Equal(bot.LlmModel, Assert.Single(llm.Requests).Model);
    }

    [Fact]
    public async Task GenerateAsync_TransientFailure_CallsFallbackOnceWithSameContext()
    {
        var catalog = new FakeProductCatalogReader();
        var llm = new FakeLlmProvider();
        llm.FailuresInOrder.Enqueue(TransientFailure());
        var generator = new BotReplyGenerator(catalog, llm, FallbackModel);
        var bot = Bot(catalogEnabled: true);
        IReadOnlyList<LlmChatTurn> history = [new(LlmChatRole.User, "¿Tienen pan?")];

        var response = await generator.GenerateAsync(bot, "¿Y leche?", history, CancellationToken.None);

        Assert.Equal(FakeLlmProvider.ReplyText, response.Text);
        Assert.Equal(2, llm.Requests.Count);
        Assert.Equal(bot.LlmModel, llm.Requests[0].Model);
        Assert.Equal(llm.Requests[0] with { Model = FallbackModel }, llm.Requests[1]);
        Assert.Equal(1, catalog.CallCount);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task GenerateAsync_WithoutFallbackModel_PropagatesFailureAfterOneCall(string? fallbackModel)
    {
        var llm = new FakeLlmProvider { ExceptionToThrow = TransientFailure() };
        var generator = new BotReplyGenerator(new FakeProductCatalogReader(), llm, fallbackModel);

        await Assert.ThrowsAsync<LlmProviderException>(() =>
            generator.GenerateAsync(Bot(catalogEnabled: false), "Hola", CancellationToken.None));

        Assert.Single(llm.Requests);
    }

    [Fact]
    public async Task GenerateAsync_FallbackEqualsPrimaryModel_DoesNotCallTwice()
    {
        var bot = Bot(catalogEnabled: false);
        var llm = new FakeLlmProvider { ExceptionToThrow = TransientFailure() };
        var generator = new BotReplyGenerator(
            new FakeProductCatalogReader(), llm, $" {bot.LlmModel.ToUpperInvariant()} ");

        await Assert.ThrowsAsync<LlmProviderException>(() =>
            generator.GenerateAsync(bot, "Hola", CancellationToken.None));

        Assert.Single(llm.Requests);
    }

    [Fact]
    public async Task GenerateAsync_CallerCancelsBeforeFallback_PropagatesCancellationWithoutSecondCall()
    {
        using var cancellation = new CancellationTokenSource();
        var llm = new FakeLlmProvider
        {
            ExceptionToThrow = TransientFailure(),
            OnRequest = _ => cancellation.Cancel(),
        };
        var generator = new BotReplyGenerator(new FakeProductCatalogReader(), llm, FallbackModel);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            generator.GenerateAsync(Bot(catalogEnabled: false), "Hola", cancellation.Token));

        Assert.Single(llm.Requests);
    }

    private static BotConfig Bot(bool catalogEnabled) => new()
    {
        Id = Guid.NewGuid(),
        TenantId = TenantId,
        SystemPrompt = "Eres un vendedor.",
        EnabledTools = new EnabledTools(catalogEnabled, Leads: false, Faq: false, Handoff: false),
    };
}
