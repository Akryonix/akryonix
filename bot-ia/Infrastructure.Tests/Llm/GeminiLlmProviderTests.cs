using System.Net;
using System.Text.Json;
using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Infrastructure.Llm;
using Akryonix.BotIa.Infrastructure.Tests.Fakes;

namespace Akryonix.BotIa.Infrastructure.Tests.Llm;

public class GeminiLlmProviderTests
{
    private const string ResponseJson = """
        {
          "candidates": [
            { "content": { "parts": [{ "text": "Claro, tenemos pan." }] } }
          ],
          "usageMetadata": {
            "promptTokenCount": 42,
            "candidatesTokenCount": 9,
            "totalTokenCount": 51
          }
        }
        """;

    [Fact]
    public async Task GenerateAsync_ValidRequest_UsesOfficialFieldsAndReturnsRealTokens()
    {
        var handler = new RecordingHttpMessageHandler(ResponseJson);
        using var client = new HttpClient(handler)
        {
            BaseAddress = new Uri(GeminiLlmProvider.BaseAddress),
        };
        var provider = new GeminiLlmProvider(client, new GeminiOptions { ApiKey = "test-key" });

        var response = await provider.GenerateAsync(
            new LlmRequest(
                "gemini",
                "gemini-2.5-flash",
                "Eres un vendedor.",
                "friendly",
                "Quiero pan"),
            CancellationToken.None);

        Assert.Equal("Claro, tenemos pan.", response.Text);
        Assert.Equal(42, response.InputTokens);
        Assert.Equal(9, response.OutputTokens);
        Assert.Equal("test-key", handler.ApiKey);
        Assert.Equal(
            "https://generativelanguage.googleapis.com/v1beta/models/gemini-2.5-flash:generateContent",
            handler.RequestUri!.ToString());

        using var body = JsonDocument.Parse(handler.RequestBody!);
        Assert.Equal(
            "Eres un vendedor.\n\nTono solicitado: friendly.",
            body.RootElement.GetProperty("systemInstruction").GetProperty("parts")[0]
                .GetProperty("text").GetString());
        Assert.Equal(
            "Quiero pan",
            body.RootElement.GetProperty("contents")[0].GetProperty("parts")[0]
                .GetProperty("text").GetString());
        Assert.Equal(
            "user",
            body.RootElement.GetProperty("contents")[0].GetProperty("role").GetString());
    }

    [Fact]
    public async Task GenerateAsync_WithoutApiKey_ThrowsClearException()
    {
        var handler = new RecordingHttpMessageHandler(ResponseJson);
        using var client = new HttpClient(handler)
        {
            BaseAddress = new Uri(GeminiLlmProvider.BaseAddress),
        };
        var provider = new GeminiLlmProvider(client, new GeminiOptions());

        var exception = await Assert.ThrowsAsync<LlmProviderException>(() => provider.GenerateAsync(
            new LlmRequest("gemini", "gemini-2.5-flash", "Prompt", "friendly", "Hola"),
            CancellationToken.None));

        Assert.Contains("Gemini:ApiKey", exception.Message);
        Assert.False(exception.IsTransient);
    }

    [Fact]
    public async Task GenerateAsync_CandidateWithoutContent_ThrowsBlockedResponseException()
    {
        const string blockedResponse = """
            { "candidates": [{ "finishReason": "SAFETY" }] }
            """;
        var provider = CreateProvider(new RecordingHttpMessageHandler(blockedResponse));

        var exception = await Assert.ThrowsAsync<LlmProviderException>(() =>
            provider.GenerateAsync(Request(), CancellationToken.None));

        Assert.Contains("content.parts", exception.Message);
        Assert.Contains("bloqueada", exception.Message);
        Assert.Contains("SAFETY", exception.Message);
        Assert.False(exception.IsTransient);
    }

    [Fact]
    public async Task GenerateAsync_ContentWithoutParts_ThrowsClearException()
    {
        const string responseWithoutParts = """
            { "candidates": [{ "content": {}, "finishReason": "STOP" }] }
            """;
        var provider = CreateProvider(new RecordingHttpMessageHandler(responseWithoutParts));

        var exception = await Assert.ThrowsAsync<LlmProviderException>(() =>
            provider.GenerateAsync(Request(), CancellationToken.None));

        Assert.Contains("content.parts", exception.Message);
        Assert.Contains("STOP", exception.Message);
    }

    [Fact]
    public async Task GenerateAsync_HttpIsNotSuccessful_ThrowsStatusException()
    {
        var provider = CreateProvider(new RecordingHttpMessageHandler(
            """{"error":{"message":"Solicitud inválida"}}""",
            HttpStatusCode.BadRequest));

        var exception = await Assert.ThrowsAsync<LlmProviderException>(() =>
            provider.GenerateAsync(Request(), CancellationToken.None));

        Assert.Contains("HTTP 400", exception.Message);
    }

    [Theory]
    [InlineData(HttpStatusCode.RequestTimeout, true)]
    [InlineData(HttpStatusCode.TooManyRequests, true)]
    [InlineData(HttpStatusCode.InternalServerError, true)]
    [InlineData(HttpStatusCode.BadGateway, true)]
    [InlineData(HttpStatusCode.ServiceUnavailable, true)]
    [InlineData(HttpStatusCode.GatewayTimeout, true)]
    [InlineData(HttpStatusCode.BadRequest, false)]
    [InlineData(HttpStatusCode.Unauthorized, false)]
    [InlineData(HttpStatusCode.Forbidden, false)]
    [InlineData(HttpStatusCode.NotFound, false)]
    public async Task GenerateAsync_HttpError_ClassifiesTransience(HttpStatusCode status, bool isTransient)
    {
        var provider = CreateProvider(new RecordingHttpMessageHandler("{}", status));

        var exception = await Assert.ThrowsAsync<LlmProviderException>(() =>
            provider.GenerateAsync(Request(), CancellationToken.None));

        Assert.Equal(isTransient, exception.IsTransient);
    }

    [Fact]
    public async Task GenerateAsync_TransportFails_ThrowsProviderException()
    {
        var provider = CreateProvider(new ThrowingHttpMessageHandler(
            new HttpRequestException("No se pudo establecer la conexión.")));

        var exception = await Assert.ThrowsAsync<LlmProviderException>(() =>
            provider.GenerateAsync(Request(), CancellationToken.None));

        Assert.Contains("comunicarse con Gemini", exception.Message);
        Assert.IsType<HttpRequestException>(exception.InnerException);
        Assert.True(exception.IsTransient);
    }

    [Fact]
    public async Task GenerateAsync_CallerCancels_PropagatesCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var provider = CreateProvider(new ThrowingHttpMessageHandler(
            new OperationCanceledException(cancellation.Token)));

        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            provider.GenerateAsync(Request(), cancellation.Token));

        Assert.Equal(cancellation.Token, exception.CancellationToken);
    }

    [Fact]
    public async Task GenerateAsync_HttpTimesOut_ThrowsProviderException()
    {
        var provider = CreateProvider(new ThrowingHttpMessageHandler(new TaskCanceledException()));

        var exception = await Assert.ThrowsAsync<LlmProviderException>(() =>
            provider.GenerateAsync(Request(), CancellationToken.None));

        Assert.Contains("tiempo", exception.Message);
        Assert.IsType<TaskCanceledException>(exception.InnerException);
        Assert.True(exception.IsTransient);
    }

    [Fact]
    public async Task GenerateAsync_WithHistory_SendsTurnsInOrderWithModelRoleAndCurrentMessageLast()
    {
        var handler = new RecordingHttpMessageHandler(ResponseJson);
        var provider = CreateProvider(handler);

        await provider.GenerateAsync(
            Request() with
            {
                UserMessage = "¿Y cuánto cuesta?",
                History =
                [
                    new LlmChatTurn(LlmChatRole.User, "¿Tienen pan integral?"),
                    new LlmChatTurn(LlmChatRole.Assistant, "Sí, tenemos pan integral."),
                ],
            },
            CancellationToken.None);

        Assert.Equal(
            new[]
            {
                ("user", "¿Tienen pan integral?"),
                ("model", "Sí, tenemos pan integral."),
                ("user", "¿Y cuánto cuesta?"),
            },
            SentContents(handler));
    }

    [Fact]
    public async Task GenerateAsync_ConsecutiveTurnsOfSameRole_AreMergedSoRolesAlternate()
    {
        var handler = new RecordingHttpMessageHandler(ResponseJson);
        var provider = CreateProvider(handler);

        await provider.GenerateAsync(
            Request() with
            {
                UserMessage = "¿Siguen ahí?",
                History =
                [
                    new LlmChatTurn(LlmChatRole.User, "Hola"),
                    new LlmChatTurn(LlmChatRole.Assistant, "Hola, ¿en qué te ayudo?"),
                    new LlmChatTurn(LlmChatRole.Assistant, "Atendemos de 8:00 a 18:00."),
                    new LlmChatTurn(LlmChatRole.User, "Quiero pan"),
                ],
            },
            CancellationToken.None);

        Assert.Equal(
            new[]
            {
                ("user", "Hola"),
                ("model", "Hola, ¿en qué te ayudo?\n\nAtendemos de 8:00 a 18:00."),
                ("user", "Quiero pan\n\n¿Siguen ahí?"),
            },
            SentContents(handler));
    }

    [Fact]
    public async Task GenerateAsync_HistoryStartingWithModel_DropsLeadingModelTurns()
    {
        var handler = new RecordingHttpMessageHandler(ResponseJson);
        var provider = CreateProvider(handler);

        await provider.GenerateAsync(
            Request() with
            {
                UserMessage = "Gracias",
                History =
                [
                    new LlmChatTurn(LlmChatRole.Assistant, "Respuesta antigua sin su pregunta."),
                    new LlmChatTurn(LlmChatRole.User, "¿Abren hoy?"),
                    new LlmChatTurn(LlmChatRole.Assistant, "Sí, hasta las 18:00."),
                ],
            },
            CancellationToken.None);

        Assert.Equal(
            new[]
            {
                ("user", "¿Abren hoy?"),
                ("model", "Sí, hasta las 18:00."),
                ("user", "Gracias"),
            },
            SentContents(handler));
    }

    /// <summary>Lee los turnos (<c>role</c>, texto) que se enviaron a Gemini en <c>contents</c>.</summary>
    private static (string Role, string Text)[] SentContents(RecordingHttpMessageHandler handler)
    {
        using var body = JsonDocument.Parse(handler.RequestBody!);
        return body.RootElement.GetProperty("contents")
            .EnumerateArray()
            .Select(content => (
                content.GetProperty("role").GetString()!,
                content.GetProperty("parts")[0].GetProperty("text").GetString()!))
            .ToArray();
    }

    private static GeminiLlmProvider CreateProvider(HttpMessageHandler handler)
    {
        var client = new HttpClient(handler)
        {
            BaseAddress = new Uri(GeminiLlmProvider.BaseAddress),
        };
        return new GeminiLlmProvider(client, new GeminiOptions { ApiKey = "test-key" });
    }

    private static LlmRequest Request() =>
        new("gemini", "gemini-2.5-flash", "Prompt", "friendly", "Hola");

    private sealed class ThrowingHttpMessageHandler(Exception exception) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromException<HttpResponseMessage>(exception);
    }
}
