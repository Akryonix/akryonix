using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Messages;
using Akryonix.BotIa.Infrastructure.Telegram;

namespace Akryonix.BotIa.Infrastructure.Tests.Telegram;

public class TelegramOutboundTransportTests
{
    private static readonly TelegramChannelAccount Account =
        new(Guid.NewGuid(), Guid.NewGuid(), "telegram-bot-account");

    private static TelegramSendRequest Request(string token = "secret-token", long chatId = 555, string text = "Hola") =>
        new(Account, token, chatId, text);

    [Fact]
    public async Task SendTextAsync_ValidTelegramSuccess_ReturnsConfirmedSentWithMessageId()
    {
        var handler = new StubHttpHandler((_, _) => Task.FromResult(JsonResponse(
            HttpStatusCode.OK,
            """{"ok":true,"result":{"message_id":98765,"chat":{"id":555,"type":"private"},"text":"Hola"}}""")));
        using var client = new HttpClient(handler);
        var transport = new TelegramOutboundTransport(client);

        var result = await transport.SendTextAsync(Request(), CancellationToken.None);

        Assert.Equal(OutboundDeliveryOutcome.Sent, result.Outcome);
        Assert.Equal(98765, result.ProviderMessageId);
        Assert.Null(result.ReasonCode);
        Assert.Equal("https://api.telegram.org/botsecret-token/sendMessage", handler.LastUri!.ToString());
        using var body = JsonDocument.Parse(handler.LastBody!);
        Assert.Equal(555, body.RootElement.GetProperty("chat_id").GetInt64());
        Assert.Equal("Hola", body.RootElement.GetProperty("text").GetString());
    }

    [Theory]
    [InlineData("""{"ok":true,"result":{}}""")]
    [InlineData("""{"ok":true,"result":{"message_id":-1}}""")]
    [InlineData("""{"ok":true,"result":{"message_id":"123"}}""")]
    [InlineData("""{"ok":true,"result":{"message_id":10}}""")]
    [InlineData("""{"ok":true,"result":{"message_id":10,"chat":{"id":"555"}}}""")]
    [InlineData("""{"ok":true,"result":{"message_id":10,"chat":{"id":999}}}""")]
    [InlineData("""{"result":{"message_id":10}}""")]
    [InlineData("""no-es-json""")]
    public async Task SendTextAsync_Http200WithMalformedOrAmbiguousBody_ReturnsUncertain(string body)
    {
        var handler = new StubHttpHandler((_, _) => Task.FromResult(JsonResponse(HttpStatusCode.OK, body)));
        using var client = new HttpClient(handler);
        var transport = new TelegramOutboundTransport(client);

        var result = await transport.SendTextAsync(Request(), CancellationToken.None);

        Assert.Equal(OutboundDeliveryOutcome.Uncertain, result.Outcome);
        Assert.Equal(OutboundDeliveryReason.AmbiguousResponse, result.ReasonCode);
        Assert.Null(result.ProviderMessageId);
    }

    [Fact]
    public async Task SendTextAsync_RateLimitedWithJsonRetryAfter_ReturnsRetryableWithDelay()
    {
        var handler = new StubHttpHandler((_, _) => Task.FromResult(JsonResponse(
            HttpStatusCode.TooManyRequests,
            """{"ok":false,"error_code":429,"description":"Too Many Requests: retry after 17","parameters":{"retry_after":17}}""")));
        using var client = new HttpClient(handler);
        var transport = new TelegramOutboundTransport(client);

        var result = await transport.SendTextAsync(Request(), CancellationToken.None);

        Assert.Equal(OutboundDeliveryOutcome.RetryableFailure, result.Outcome);
        Assert.Equal(OutboundDeliveryReason.RetryableRejection, result.ReasonCode);
        Assert.Equal(429, result.ProviderErrorCode);
        Assert.Equal(TimeSpan.FromSeconds(17), result.RetryAfter);
    }

    [Fact]
    public async Task SendTextAsync_RateLimitedWithHeaderRetryAfter_ReturnsRetryableWithDelay()
    {
        var handler = new StubHttpHandler((_, _) =>
        {
            var response = JsonResponse(
                HttpStatusCode.TooManyRequests,
                """{"ok":false,"error_code":429,"description":"Too Many Requests"}""");
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(25));
            return Task.FromResult(response);
        });
        using var client = new HttpClient(handler);
        var transport = new TelegramOutboundTransport(client);

        var result = await transport.SendTextAsync(Request(), CancellationToken.None);

        Assert.Equal(OutboundDeliveryOutcome.RetryableFailure, result.Outcome);
        Assert.Equal(TimeSpan.FromSeconds(25), result.RetryAfter);
    }

    [Fact]
    public async Task SendTextAsync_RateLimitedWithLongAndMultipleRetryDelays_UsesLongestDelay()
    {
        var handler = new StubHttpHandler((_, _) =>
        {
            var response = JsonResponse(
                HttpStatusCode.TooManyRequests,
                """{"ok":false,"error_code":429,"parameters":{"retry_after":7200}}""");
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromHours(3));
            return Task.FromResult(response);
        });
        using var client = new HttpClient(handler);
        var transport = new TelegramOutboundTransport(client);

        var result = await transport.SendTextAsync(Request(), CancellationToken.None);

        Assert.Equal(OutboundDeliveryOutcome.RetryableFailure, result.Outcome);
        Assert.Equal(TimeSpan.FromHours(3), result.RetryAfter);
    }

    [Theory]
    [InlineData("""{"ok":false,"error_code":429,"parameters":{"retry_after":9223372036854775807}}""")]
    [InlineData("""{"ok":false,"error_code":429,"parameters":{"retry_after":"60"}}""")]
    public async Task SendTextAsync_RateLimitedWithInvalidRetryTiming_ReturnsUncertain(string body)
    {
        var handler = new StubHttpHandler((_, _) => Task.FromResult(JsonResponse(HttpStatusCode.TooManyRequests, body)));
        using var client = new HttpClient(handler);
        var transport = new TelegramOutboundTransport(client);

        var result = await transport.SendTextAsync(Request(), CancellationToken.None);

        Assert.Equal(OutboundDeliveryOutcome.Uncertain, result.Outcome);
        Assert.Equal(OutboundDeliveryReason.AmbiguousResponse, result.ReasonCode);
    }

    [Fact]
    public async Task SendTextAsync_ContradictoryHttpAndJsonRejection_ReturnsUncertain()
    {
        var handler = new StubHttpHandler((_, _) => Task.FromResult(JsonResponse(
            HttpStatusCode.ServiceUnavailable,
            """{"ok":false,"error_code":429,"parameters":{"retry_after":60}}""")));
        using var client = new HttpClient(handler);
        var transport = new TelegramOutboundTransport(client);

        var result = await transport.SendTextAsync(Request(), CancellationToken.None);

        Assert.Equal(OutboundDeliveryOutcome.Uncertain, result.Outcome);
        Assert.Equal(OutboundDeliveryReason.AmbiguousResponse, result.ReasonCode);
    }

    [Fact]
    public async Task SendTextAsync_Unauthorized_ReturnsPermanentInvalidCredentials()
    {
        var handler = new StubHttpHandler((_, _) => Task.FromResult(JsonResponse(
            HttpStatusCode.Unauthorized,
            """{"ok":false,"error_code":401,"description":"Unauthorized raw secret"}""")));
        using var client = new HttpClient(handler);
        var transport = new TelegramOutboundTransport(client);

        var result = await transport.SendTextAsync(Request(), CancellationToken.None);

        Assert.Equal(OutboundDeliveryOutcome.PermanentFailure, result.Outcome);
        Assert.Equal(OutboundDeliveryReason.InvalidCredentials, result.ReasonCode);
        Assert.Equal(401, result.ProviderErrorCode);
        Assert.DoesNotContain("raw secret", result.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, 400)]
    [InlineData(HttpStatusCode.Forbidden, 403)]
    [InlineData(HttpStatusCode.NotFound, 404)]
    public async Task SendTextAsync_PermanentRejection_ReturnsPermanentFailure(HttpStatusCode status, int errorCode)
    {
        var handler = new StubHttpHandler((_, _) => Task.FromResult(JsonResponse(
            status,
            $$"""{"ok":false,"error_code":{{errorCode}},"description":"provider detail"}""")));
        using var client = new HttpClient(handler);
        var transport = new TelegramOutboundTransport(client);

        var result = await transport.SendTextAsync(Request(), CancellationToken.None);

        Assert.Equal(OutboundDeliveryOutcome.PermanentFailure, result.Outcome);
        Assert.Equal(OutboundDeliveryReason.PermanentRejection, result.ReasonCode);
        Assert.Equal(errorCode, result.ProviderErrorCode);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadGateway, "<html>502 Bad Gateway</html>")]
    [InlineData(HttpStatusCode.ServiceUnavailable, """{"ok":false,"error_code":503,"description":"unavailable"}""")]
    [InlineData(HttpStatusCode.RequestTimeout, """{"ok":false,"error_code":408,"description":"timeout"}""")]
    public async Task SendTextAsync_AmbiguousServerFailure_ReturnsUncertain(HttpStatusCode status, string body)
    {
        var handler = new StubHttpHandler((_, _) => Task.FromResult(JsonResponse(status, body)));
        using var client = new HttpClient(handler);
        var transport = new TelegramOutboundTransport(client);

        var result = await transport.SendTextAsync(Request(), CancellationToken.None);

        Assert.Equal(OutboundDeliveryOutcome.Uncertain, result.Outcome);
    }

    [Fact]
    public async Task SendTextAsync_HttpClientTimeout_ReturnsUncertainTimeout()
    {
        var handler = new StubHttpHandler((_, _) => throw new TaskCanceledException("timeout simulado"));
        using var client = new HttpClient(handler);
        var transport = new TelegramOutboundTransport(client);

        var result = await transport.SendTextAsync(Request(), CancellationToken.None);

        Assert.Equal(OutboundDeliveryOutcome.Uncertain, result.Outcome);
        Assert.Equal(OutboundDeliveryReason.TransportTimeout, result.ReasonCode);
    }

    [Fact]
    public async Task SendTextAsync_NetworkDrop_ReturnsUncertainTransportError()
    {
        var handler = new StubHttpHandler((_, _) => throw new HttpRequestException("conexión cortada"));
        using var client = new HttpClient(handler);
        var transport = new TelegramOutboundTransport(client);

        var result = await transport.SendTextAsync(Request(), CancellationToken.None);

        Assert.Equal(OutboundDeliveryOutcome.Uncertain, result.Outcome);
        Assert.Equal(OutboundDeliveryReason.TransportError, result.ReasonCode);
    }

    [Fact]
    public async Task SendTextAsync_CallerCancelled_PropagatesOperationCanceledException()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var called = false;
        var handler = new StubHttpHandler((_, _) =>
        {
            called = true;
            return Task.FromResult(JsonResponse(HttpStatusCode.OK, """{"ok":true,"result":{"message_id":1}}"""));
        });
        using var client = new HttpClient(handler);
        var transport = new TelegramOutboundTransport(client);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => transport.SendTextAsync(Request(), cts.Token));
        Assert.False(called);
    }

    private static HttpResponseMessage JsonResponse(HttpStatusCode status, string body) =>
        new(status)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };

    private sealed class StubHttpHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public Uri? LastUri { get; private set; }

        public string? LastBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            LastUri = request.RequestUri;
            LastBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return await respond(request, cancellationToken);
        }
    }
}
