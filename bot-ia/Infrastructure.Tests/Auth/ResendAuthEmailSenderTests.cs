using System.Net;
using System.Text.Json;
using Akryonix.BotIa.Core.Auth;
using Akryonix.BotIa.Infrastructure.Auth;
using Microsoft.Extensions.Logging;

namespace Akryonix.BotIa.Infrastructure.Tests.Auth;

public sealed class ResendAuthEmailSenderTests
{
    private const string From = "remitente@example.test";
    private const string Recipient = "destino@example.test";
    private const string ApiKey = "re_fixture_only";
    private const string Token = "token-de-prueba+&";
    private const string Verify = "https://panel.example.test/verificar";
    private const string Reset = "https://panel.example.test/recuperar";

    [Theory]
    [InlineData(AccountTokenPurpose.VerifyEmail, Verify, "Verifica")]
    [InlineData(AccountTokenPurpose.ResetPassword, Reset, "Restablece")]
    public async Task SendAsync_ValidMessage_SendsOneSpanishEmail(AccountTokenPurpose purpose, string expectedUrl, string subject)
    {
        var transport = new Transport(async (request, cancellation) =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("https://api.resend.com/emails", request.RequestUri!.AbsoluteUri);
            Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
            Assert.Equal(ApiKey, request.Headers.Authorization.Parameter);
            Assert.Equal("application/json", request.Content!.Headers.ContentType!.MediaType);
            using var json = JsonDocument.Parse(await request.Content.ReadAsStringAsync(cancellation));
            var payload = json.RootElement;
            Assert.Equal(4, payload.EnumerateObject().Count());
            Assert.Equal(From, payload.GetProperty("from").GetString());
            Assert.Equal(Recipient, Assert.Single(payload.GetProperty("to").EnumerateArray()).GetString());
            Assert.StartsWith(subject, payload.GetProperty("subject").GetString());
            var body = payload.GetProperty("text").GetString()!;
            Assert.Contains("vence el 2027-01-02 03:00:00 UTC", body);
            var link = new Uri(Assert.Single(body.Split('\n'), line => line.StartsWith("https://", StringComparison.Ordinal)));
            Assert.Equal(expectedUrl, link.GetLeftPart(UriPartial.Path));
            Assert.Empty(link.Query);
            Assert.Equal("#token=" + Uri.EscapeDataString(Token), link.Fragment);
            Assert.Equal(1, body.Split(Uri.EscapeDataString(Token), StringSplitOptions.None).Length - 1);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("respuesta-no-utilizada") };
        });
        using var client = new HttpClient(transport);
        var logger = new TestLogger();
        await new ResendAuthEmailSender(client, Options(), logger).SendAsync(Message(purpose), CancellationToken.None);
        Assert.Equal(1, transport.Calls);
        Assert.Empty(logger.Messages);
    }

    [Theory]
    [InlineData(302)]
    [InlineData(400)]
    [InlineData(401)]
    [InlineData(429)]
    [InlineData(500)]
    [InlineData(503)]
    public async Task SendAsync_ProviderRejects_ReportsSanitizedFailureWithoutRetry(int status)
    {
        var transport = new Transport((_, _) => Task.FromResult(new HttpResponseMessage((HttpStatusCode)status)
        {
            Content = new StringContent(Sensitive)
        }));
        using var client = new HttpClient(transport);
        var logger = new TestLogger();
        var sender = new ResendAuthEmailSender(client, Options(), logger);
        var error = await Assert.ThrowsAsync<AuthEmailUnavailableException>(() =>
            sender.SendAsync(Message(), CancellationToken.None));
        Assert.Null(error.InnerException);
        Assert.Contains(status.ToString(), Assert.Single(logger.Messages));
        AssertSanitized(error.Message + string.Join("", logger.Messages));
        Assert.Equal(1, transport.Calls);
    }

    [Fact]
    public async Task SendAsync_NetworkError_SanitizesWithoutRetry()
    {
        var transport = new Transport((_, _) => throw new HttpRequestException(Sensitive));
        using var client = new HttpClient(transport);
        var logger = new TestLogger();
        var sender = new ResendAuthEmailSender(client, Options(), logger);
        var error = await Assert.ThrowsAsync<AuthEmailUnavailableException>(() =>
            sender.SendAsync(Message(), CancellationToken.None));
        Assert.Null(error.InnerException);
        AssertSanitized(error.Message + Assert.Single(logger.Messages));
        Assert.Equal(1, transport.Calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SendAsync_CancellationOrTimeout_ClassifiesTheSource(bool cancelCaller)
    {
        using var caller = new CancellationTokenSource();
        var transport = new Transport(async (_, token) =>
        {
            if (cancelCaller)
            {
                caller.Cancel();
            }

            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            throw new InvalidOperationException();
        });
        using var client = new HttpClient(transport);
        var logger = new TestLogger();
        var sender = new ResendAuthEmailSender(client, Options("1"), logger);
        if (cancelCaller)
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sender.SendAsync(Message(), caller.Token));
            Assert.Empty(logger.Messages);
        }
        else
        {
            await Assert.ThrowsAsync<AuthEmailUnavailableException>(() => sender.SendAsync(Message(), caller.Token));
            Assert.Contains("tiempo de espera", Assert.Single(logger.Messages));
        }

        Assert.Equal(1, transport.Calls);
    }

    [Theory]
    [InlineData(null, "resend", From, Verify, Reset, "10", ApiKey)]
    [InlineData("false", "resend", From, Verify, Reset, "10", ApiKey)]
    [InlineData("sí", "resend", From, Verify, Reset, "10", ApiKey)]
    [InlineData("true", "otro", From, Verify, Reset, "10", ApiKey)]
    [InlineData("true", "resend", null, Verify, Reset, "10", ApiKey)]
    [InlineData("true", "resend", "incorrecto", Verify, Reset, "10", ApiKey)]
    [InlineData("true", "resend", From, "http://panel.example.test/verificar", Reset, "10", ApiKey)]
    [InlineData("true", "resend", From, Verify, null, "10", ApiKey)]
    [InlineData("true", "resend", From, "https://trusted.example.test@untrusted.example.test/", Reset, "10", ApiKey)]
    [InlineData("true", "resend", From, Verify + "?next=/", Reset, "10", ApiKey)]
    [InlineData("true", "resend", From, Verify, Reset + "#previo", "10", ApiKey)]
    [InlineData("true", "resend", From, Verify, Reset, "0", ApiKey)]
    [InlineData("true", "resend", From, Verify, Reset, "31", ApiKey)]
    [InlineData("true", "resend", From, Verify, Reset, "abc", ApiKey)]
    [InlineData("true", "resend", From, Verify, Reset, "10", null)]
    [InlineData("true", "resend", From, Verify, Reset, "10", "re_token\r\nmalformado")]
    public void Create_InvalidOrDisabledConfiguration_FailsClosed(
        string? enabled, string provider, string? from, string verify, string? reset, string timeout, string? key) =>
        Assert.Null(ResendAuthEmailOptions.Create(enabled, provider, from, verify, reset, timeout, key));

    private static ResendAuthEmailOptions Options(string? timeout = null) =>
        ResendAuthEmailOptions.Create("true", null, From, Verify, Reset, timeout, ApiKey)!;

    private static AuthEmailMessage Message(AccountTokenPurpose purpose = AccountTokenPurpose.VerifyEmail) =>
        new(EmailAddress.Parse(Recipient), purpose, Token, new DateTimeOffset(2027, 1, 1, 22, 0, 0, TimeSpan.FromHours(-5)));

    private const string Sensitive = ApiKey + " Bearer " + Recipient + " " + Token + " contenido-password";

    private static void AssertSanitized(string text)
    {
        foreach (var value in new[] { ApiKey, "Bearer", Recipient, Token, "contenido-password" })
        {
            Assert.DoesNotContain(value, text);
        }
    }

    private sealed class Transport(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return send(request, cancellationToken);
        }
    }

    private sealed class TestLogger : ILogger<ResendAuthEmailSender>
    {
        public List<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, exception) + exception);
    }
}
