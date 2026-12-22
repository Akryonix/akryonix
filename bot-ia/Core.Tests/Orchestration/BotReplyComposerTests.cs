using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.BotConfigs;
using Akryonix.BotIa.Core.Messages;
using Akryonix.BotIa.Core.Orchestration;
using Akryonix.BotIa.Core.Tests.Orchestration.Fakes;

namespace Akryonix.BotIa.Core.Tests.Orchestration;

public class BotReplyComposerTests
{
    private const string FallbackModel = "modelo-alternativo";

    private readonly FakeLlmProvider llm = new();
    private readonly FakeLlmGenerationObserver observer = new();

    private static BotConfig Bot() => new()
    {
        Id = Guid.NewGuid(),
        TenantId = Guid.NewGuid(),
        SystemPrompt = "Eres el asistente.",
        EnabledTools = new EnabledTools(Catalog: false, Leads: true, Faq: true, Handoff: true),
    };

    private BotReplyComposer Composer(string? fallbackModel = null) =>
        new(new BotReplyGenerator(new FakeProductCatalogReader(), llm, fallbackModel), observer);

    private static LlmProviderException Transient() => new("No disponible.") { IsTransient = true };

    [Fact]
    public async Task ComposeAsync_Success_ReturnsBotReplyWithTokens()
    {
        var reply = await Composer().ComposeAsync(Bot(), "Hola", [], CancellationToken.None);

        Assert.Equal(FakeLlmProvider.ReplyText, reply.Text);
        Assert.Equal(MessageSenderType.Bot, reply.SenderType);
        Assert.Equal(120, reply.LlmResponse!.InputTokens);
        Assert.Equal(30, reply.LlmResponse.OutputTokens);
    }

    [Fact]
    public async Task ComposeAsync_PrimaryTransientFailure_UsesAlternativeModel()
    {
        llm.FailuresInOrder.Enqueue(Transient());
        var bot = Bot();

        var reply = await Composer(FallbackModel).ComposeAsync(bot, "Hola", [], CancellationToken.None);

        Assert.Equal(MessageSenderType.Bot, reply.SenderType);
        Assert.Equal([bot.LlmModel, FallbackModel], llm.Requests.Select(request => request.Model));
    }

    [Fact]
    public async Task ComposeAsync_AllModelsFail_ReturnsPredefinedSystemReplyWithoutTokens()
    {
        llm.ExceptionToThrow = Transient();

        var reply = await Composer(FallbackModel).ComposeAsync(Bot(), "Hola", [], CancellationToken.None);

        Assert.Equal(PredefinedReplies.LlmFailure, reply.Text);
        Assert.Equal(MessageSenderType.System, reply.SenderType);
        Assert.Null(reply.LlmResponse);
        Assert.Equal(2, llm.Requests.Count);
        Assert.Contains(observer.Events, generationEvent => generationEvent.EventType == "predefined_response_activated");
    }

    [Fact]
    public async Task ComposeAsync_NonTransientFailure_DoesNotTryAlternativeAndReturnsPredefined()
    {
        llm.ExceptionToThrow = new LlmProviderException("Rechazado.");

        var reply = await Composer(FallbackModel).ComposeAsync(Bot(), "Hola", [], CancellationToken.None);

        Assert.Equal(MessageSenderType.System, reply.SenderType);
        Assert.Single(llm.Requests);
    }

    [Fact]
    public async Task ComposeAsync_Cancellation_Propagates()
    {
        using var cancellation = new CancellationTokenSource();
        llm.GenerateAsyncHandler = (_, token) =>
        {
            cancellation.Cancel();
            token.ThrowIfCancellationRequested();
            return Task.FromResult(new LlmResponse("no", 1, 1));
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Composer().ComposeAsync(Bot(), "Hola", [], cancellation.Token));
    }

    [Fact]
    public async Task ComposeAsync_UnexpectedFailure_PropagatesInsteadOfBecomingAReply()
    {
        llm.ExceptionToThrow = new InvalidOperationException("error interno");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Composer().ComposeAsync(Bot(), "Hola", [], CancellationToken.None));
    }

    [Fact]
    public async Task ComposeAsync_ObserverFailure_DoesNotAlterTheReply()
    {
        llm.ExceptionToThrow = Transient();
        observer.ExceptionToThrow = new InvalidOperationException("observador roto");

        var reply = await Composer().ComposeAsync(Bot(), "Hola", [], CancellationToken.None);

        Assert.Equal(PredefinedReplies.LlmFailure, reply.Text);
    }
}
