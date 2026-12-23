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
    public async Task GenerateAsync_ServiceInCatalog_ShowsPriceWithoutFictitiousStock()
    {
        var catalog = new FakeProductCatalogReader();
        catalog.Products.Add(Product.Create(
            Guid.NewGuid(), TenantId, null, "Consulta nutricional", null, 3500, "USD", 999,
            """{"item_type":"service"}""", true));
        var llm = new FakeLlmProvider();
        var generator = new BotReplyGenerator(catalog, llm);

        await generator.GenerateAsync(Bot(catalogEnabled: true), "Quiero una consulta", CancellationToken.None);

        var prompt = Assert.Single(llm.Requests).SystemPrompt;
        Assert.Contains("Consulta nutricional | precio: USD 35.00 | tipo: servicio", prompt);
        Assert.DoesNotContain("Consulta nutricional | precio: USD 35.00 | stock:", prompt);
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

    // ---------- Control de latencia y observabilidad ----------

    [Fact]
    public async Task GenerateAsync_PrimarySucceedsWithinTimeout_RecordsSanitizedSuccess()
    {
        const string sensitiveMessage = "MENSAJE-SECRETO-DEL-CLIENTE";
        var llm = new FakeLlmProvider();
        var observer = new FakeLlmGenerationObserver();
        var generator = Generator(
            llm,
            fallbackModel: FallbackModel,
            LlmGenerationOptions.Create(TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(200)),
            observer);

        var response = await generator.GenerateAsync(
            Bot(catalogEnabled: false), sensitiveMessage, CancellationToken.None);

        Assert.Equal(FakeLlmProvider.ReplyText, response.Text);
        Assert.Collection(
            observer.Events,
            started =>
            {
                Assert.Equal("attempt_started", started.EventType);
                Assert.Equal("primary", started.Attempt);
            },
            succeeded =>
            {
                Assert.Equal("attempt_succeeded", succeeded.EventType);
                Assert.Equal("primary", succeeded.Attempt);
                Assert.NotNull(succeeded.Model);
            });
        Assert.Single(observer.Events.Select(item => item.CorrelationId).Distinct());
        Assert.DoesNotContain(
            sensitiveMessage,
            string.Join('|', observer.Events.Select(item => item.ToString())),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task GenerateAsync_PrimaryTimesOut_AttemptsAlternativeOnce()
    {
        var llm = new FakeLlmProvider
        {
            GenerateAsyncHandler = async (request, cancellationToken) =>
            {
                if (request.Model != FallbackModel)
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                }

                return new LlmResponse(FakeLlmProvider.ReplyText, 10, 5);
            },
        };
        var observer = new FakeLlmGenerationObserver();
        var generator = Generator(
            llm,
            FallbackModel,
            LlmGenerationOptions.Create(TimeSpan.FromMilliseconds(30), TimeSpan.FromMilliseconds(200)),
            observer);

        var response = await generator.GenerateAsync(
            Bot(catalogEnabled: false), "Hola", CancellationToken.None);

        Assert.Equal(FakeLlmProvider.ReplyText, response.Text);
        Assert.Equal(2, llm.Requests.Count);
        Assert.Equal(FallbackModel, llm.Requests[1].Model);
        Assert.Contains(observer.Events, item =>
            item is { EventType: "attempt_failed", Attempt: "primary", FailureCategory: "timeout" });
        Assert.Contains(observer.Events, item =>
            item is { EventType: "attempt_succeeded", Attempt: "alternative", Model: FallbackModel });
    }

    [Fact]
    public async Task GenerateAsync_AlternativeAttempt_IsLimitedByRemainingGenerationBudget()
    {
        var timeProvider = new ManualTimeProvider();
        var attempt = 0;
        var llm = new FakeLlmProvider
        {
            GenerateAsyncHandler = async (_, cancellationToken) =>
            {
                attempt++;
                timeProvider.Advance(TimeSpan.FromMilliseconds(attempt == 1 ? 60 : 30));
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return new LlmResponse("No se alcanza", 0, 0);
            },
        };
        var observer = new FakeLlmGenerationObserver();
        var generator = Generator(
            llm,
            FallbackModel,
            LlmGenerationOptions.Create(TimeSpan.FromMilliseconds(60), TimeSpan.FromMilliseconds(90)),
            observer,
            timeProvider);

        var exception = await Assert.ThrowsAsync<LlmProviderException>(() =>
            generator.GenerateAsync(Bot(catalogEnabled: false), "Hola", CancellationToken.None));

        Assert.Equal(2, llm.Requests.Count);
        Assert.Equal("budget_exhausted", exception.FailureCategory);
        Assert.Single(observer.Events, item => item.EventType == "generation_budget_exhausted");
        Assert.Equal(
            [TimeSpan.FromMilliseconds(60), TimeSpan.FromMilliseconds(30)],
            timeProvider.CreatedDueTimes);
    }

    [Fact]
    public async Task GenerateAsync_CallerCancelsWithBudget_PropagatesWithoutAlternative()
    {
        using var cancellation = new CancellationTokenSource();
        var llm = new FakeLlmProvider
        {
            GenerateAsyncHandler = async (_, cancellationToken) =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return new LlmResponse("No se alcanza", 0, 0);
            },
        };
        var observer = new FakeLlmGenerationObserver();
        var generator = Generator(
            llm,
            FallbackModel,
            LlmGenerationOptions.Create(TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(400)),
            observer);
        cancellation.CancelAfter(TimeSpan.FromMilliseconds(20));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            generator.GenerateAsync(Bot(catalogEnabled: false), "Hola", cancellation.Token));

        Assert.Single(llm.Requests);
        Assert.Contains(observer.Events, item => item.FailureCategory == "caller_cancellation");
    }

    [Fact]
    public async Task GenerateAsync_WithoutAlternativeModel_TimeoutStopsAfterOneInvocation()
    {
        var llm = new FakeLlmProvider
        {
            GenerateAsyncHandler = async (_, cancellationToken) =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return new LlmResponse("No se alcanza", 0, 0);
            },
        };
        var generator = Generator(
            llm,
            fallbackModel: null,
            LlmGenerationOptions.Create(TimeSpan.FromMilliseconds(25), TimeSpan.FromMilliseconds(50)),
            new FakeLlmGenerationObserver());

        await Assert.ThrowsAsync<LlmProviderException>(() =>
            generator.GenerateAsync(Bot(catalogEnabled: false), "Hola", CancellationToken.None));

        Assert.Single(llm.Requests);
    }

    [Fact]
    public async Task GenerateAsync_NonTransientFailureWithBudget_DoesNotInvokeAlternative()
    {
        var llm = new FakeLlmProvider { ExceptionToThrow = new LlmProviderException("Solicitud inválida.") };
        var generator = Generator(
            llm,
            FallbackModel,
            LlmGenerationOptions.Create(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(100)),
            new FakeLlmGenerationObserver());

        await Assert.ThrowsAsync<LlmProviderException>(() =>
            generator.GenerateAsync(Bot(catalogEnabled: false), "Hola", CancellationToken.None));

        Assert.Single(llm.Requests);
    }

    [Fact]
    public async Task GenerateAsync_ObserverFails_DoesNotChangeSuccessfulResult()
    {
        var llm = new FakeLlmProvider();
        var observer = new FakeLlmGenerationObserver
        {
            ExceptionToThrow = new InvalidOperationException("Fallo del registro."),
        };
        var generator = Generator(
            llm,
            FallbackModel,
            LlmGenerationOptions.Create(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(100)),
            observer);

        var response = await generator.GenerateAsync(
            Bot(catalogEnabled: false), "Hola", CancellationToken.None);

        Assert.Equal(FakeLlmProvider.ReplyText, response.Text);
    }

    [Theory]
    [InlineData(0, 25)]
    [InlineData(-1, 25)]
    [InlineData(301, 301)]
    [InlineData(15, 0)]
    [InlineData(15, -1)]
    [InlineData(15, 601)]
    [InlineData(26, 25)]
    public void Create_InvalidTimeoutConfiguration_Throws(int attemptTimeoutSeconds, int generationBudgetSeconds)
    {
        Assert.ThrowsAny<ArgumentException>(() =>
            LlmGenerationOptions.Create(attemptTimeoutSeconds, generationBudgetSeconds));
    }

    [Fact]
    public void Create_WithoutExplicitTimeouts_UsesSandboxDefaults()
    {
        var options = LlmGenerationOptions.Create();

        Assert.Equal(TimeSpan.FromSeconds(15), options.AttemptTimeout);
        Assert.Equal(TimeSpan.FromSeconds(25), options.GenerationBudget);
    }

    private static BotReplyGenerator Generator(
        FakeLlmProvider llm,
        string? fallbackModel,
        LlmGenerationOptions options,
        ILlmGenerationObserver observer,
        TimeProvider? timeProvider = null) =>
        new(
            new FakeProductCatalogReader(),
            llm,
            fallbackModel,
            options,
            observer,
            timeProvider ?? TimeProvider.System);

    private static BotConfig Bot(bool catalogEnabled) => new()
    {
        Id = Guid.NewGuid(),
        TenantId = TenantId,
        SystemPrompt = "Eres un vendedor.",
        EnabledTools = new EnabledTools(catalogEnabled, Leads: false, Faq: false, Handoff: false),
    };
}
