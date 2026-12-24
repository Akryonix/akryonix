using System.Net;
using System.Text;
using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Webhooks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Akryonix.BotIa.Api.Tests.Webhooks;

/// <summary>Pruebas del endpoint de webhooks de Telegram con un registrador falso (sin base de datos).</summary>
public class TelegramWebhookApiTests(CustomWebApplicationFactory factory) : IClassFixture<CustomWebApplicationFactory>
{
    private const string SecretA = "secreto-cuenta-a_123";
    private const string SecretB = "secreto-cuenta-b_456";
    private const string Header = "X-Telegram-Bot-Api-Secret-Token";
    private const string ValidBody = """{"update_id":10,"message":{"text":"Hola"}}""";

    private readonly FakeTelegramWebhookIngestor _ingestor = new();

    private HttpClient CreateClient(
        bool? enabled = true,
        bool configureAccounts = true,
        IReadOnlyDictionary<string, string?>? accountConfiguration = null)
    {
        var host = factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, configuration) =>
            {
                var values = new Dictionary<string, string?>();
                if (enabled is not null)
                {
                    values["Telegram:Webhook:Enabled"] = enabled.Value.ToString();
                }

                if (configureAccounts)
                {
                    values["Telegram:Webhook:Accounts:0:ExternalAccountId"] = "cuentaA";
                    values["Telegram:Webhook:Accounts:0:Secret"] = SecretA;
                    values["Telegram:Webhook:Accounts:1:ExternalAccountId"] = "cuentaB";
                    values["Telegram:Webhook:Accounts:1:Secret"] = SecretB;
                }

                if (accountConfiguration is not null)
                {
                    foreach (var (key, value) in accountConfiguration)
                    {
                        values[key] = value;
                    }
                }

                configuration.AddInMemoryCollection(values);
            });
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<ITelegramWebhookIngestor>();
                services.AddSingleton<ITelegramWebhookIngestor>(_ingestor);
            });
        });
        return host.CreateClient();
    }

    private static HttpRequestMessage Request(
        string account, string body = ValidBody, params string[] secrets)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/webhooks/telegram/{account}")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        if (secrets.Length > 0)
        {
            request.Headers.Add(Header, secrets);
        }

        return request;
    }

    // ---------- Autenticación ----------

    [Fact]
    public async Task Post_NotConfigured_FailsClosedWithoutCallingIngestor()
    {
        using var client = CreateClient(enabled: null, configureAccounts: false);

        var response = await client.SendAsync(Request("cuentaA", ValidBody, SecretA));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Empty(_ingestor.Calls);
    }

    [Fact]
    public async Task Post_ExplicitlyDisabled_FailsClosedEvenWithValidSecret()
    {
        using var client = CreateClient(enabled: false);

        var response = await client.SendAsync(Request("cuentaA", ValidBody, SecretA));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Empty(_ingestor.Calls);
    }

    [Fact]
    public async Task Post_EnabledWithoutSecretForAccount_Returns401()
    {
        using var client = CreateClient(configureAccounts: false);

        var response = await client.SendAsync(Request("cuentaA", ValidBody, SecretA));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(_ingestor.Calls);
    }

    [Fact]
    public async Task Post_MissingSecretHeader_Returns401()
    {
        using var client = CreateClient();

        var response = await client.SendAsync(Request("cuentaA"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(_ingestor.Calls);
    }

    [Theory]
    [InlineData("incorrecto")]
    [InlineData("secreto-cuenta-a_12")]
    [InlineData("secreto-cuenta-a_1234")]
    [InlineData("SECRETO-CUENTA-A_123")]
    public async Task Post_InvalidSecret_Returns401(string secret)
    {
        using var client = CreateClient();

        var response = await client.SendAsync(Request("cuentaA", ValidBody, secret));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(_ingestor.Calls);
    }

    [Fact]
    public async Task Post_DuplicateSecretHeaders_Returns401EvenIfOneIsValid()
    {
        using var client = CreateClient();

        var response = await client.SendAsync(Request("cuentaA", ValidBody, SecretA, SecretA));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(_ingestor.Calls);
    }

    [Fact]
    public async Task Post_SecretOfAccountA_CannotAuthenticateAccountB()
    {
        using var client = CreateClient();

        var response = await client.SendAsync(Request("cuentaB", ValidBody, SecretA));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(_ingestor.Calls);
    }

    [Fact]
    public async Task Post_AccountsDifferingOnlyInCase_ResolveWithOrdinalEquality()
    {
        var configuration = AccountBindings(
            ("cuentaA", SecretA),
            ("CuentaA", SecretB));
        using var client = CreateClient(configureAccounts: false, accountConfiguration: configuration);

        var lowerCaseResponse = await client.SendAsync(Request("cuentaA", ValidBody, SecretA));
        var upperCaseResponse = await client.SendAsync(Request("CuentaA", ValidBody, SecretB));

        Assert.Equal(HttpStatusCode.OK, lowerCaseResponse.StatusCode);
        Assert.Equal(HttpStatusCode.OK, upperCaseResponse.StatusCode);
        Assert.Equal(2, _ingestor.Calls.Count);
    }

    [Fact]
    public async Task Post_TwoAccountsWithDifferentSecrets_AuthenticatesEachAccount()
    {
        using var client = CreateClient();

        var firstResponse = await client.SendAsync(Request("cuentaA", ValidBody, SecretA));
        var secondResponse = await client.SendAsync(Request("cuentaB", ValidBody, SecretB));

        Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);
        Assert.Equal(HttpStatusCode.OK, secondResponse.StatusCode);
        Assert.Equal(2, _ingestor.Calls.Count);
    }

    [Fact]
    public async Task Post_TwoAccountsWithSameSecret_FailsClosed()
    {
        var configuration = AccountBindings(
            ("cuentaA", SecretA),
            ("cuentaB", SecretA));
        using var client = CreateClient(configureAccounts: false, accountConfiguration: configuration);

        var response = await client.SendAsync(Request("cuentaA", ValidBody, SecretA));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(_ingestor.Calls);
    }

    [Fact]
    public async Task Post_DuplicateAccountBindings_FailClosed()
    {
        var configuration = AccountBindings(
            ("cuentaA", SecretA),
            ("cuentaA", SecretB));
        using var client = CreateClient(configureAccounts: false, accountConfiguration: configuration);

        var response = await client.SendAsync(Request("cuentaA", ValidBody, SecretA));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(_ingestor.Calls);
    }

    [Fact]
    public async Task Post_OneMalformedAccountBinding_FailsAllBindingsClosed()
    {
        var configuration = AccountBindings(("cuentaA", SecretA), ("cuentaB", null));
        using var client = CreateClient(configureAccounts: false, accountConfiguration: configuration);

        var response = await client.SendAsync(Request("cuentaA", ValidBody, SecretA));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(_ingestor.Calls);
    }

    [Theory]
    [InlineData("")]
    [InlineData("secreto.no-valido")]
    [InlineData("secretoñ")]
    public async Task Post_InvalidConfiguredSecretFormat_FailsClosed(string secret)
    {
        var configuration = AccountBindings(("cuentaA", secret));
        using var client = CreateClient(configureAccounts: false, accountConfiguration: configuration);

        var response = await client.SendAsync(Request("cuentaA", ValidBody, SecretA));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(_ingestor.Calls);
    }

    [Fact]
    public async Task Post_ConfiguredSecretOver256Characters_FailsClosed()
    {
        var configuration = AccountBindings(("cuentaA", new string('a', 257)));
        using var client = CreateClient(configureAccounts: false, accountConfiguration: configuration);

        var response = await client.SendAsync(Request("cuentaA", ValidBody, SecretA));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(_ingestor.Calls);
    }

    [Fact]
    public async Task Post_LegacyAccountKeyConfiguration_DoesNotAuthenticate()
    {
        var configuration = new Dictionary<string, string?>
        {
            ["Telegram:Webhook:Secrets:cuentaA"] = SecretA,
        };
        using var client = CreateClient(configureAccounts: false, accountConfiguration: configuration);

        var response = await client.SendAsync(Request("cuentaA", ValidBody, SecretA));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(_ingestor.Calls);
    }

    [Theory]
    [InlineData("cuenta%3AA")]
    [InlineData("cuenta.A")]
    public async Task Post_AccountWithUnsafeCharacters_IsNotAvailable(string account)
    {
        using var client = CreateClient();

        var response = await client.SendAsync(Request(account, ValidBody, SecretA));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Empty(_ingestor.Calls);
    }

    [Fact]
    public async Task Post_AuthenticatedAsGlobalApiKey_DoesNotReplaceTheAccountSecret()
    {
        using var client = CreateClient();
        var request = Request("cuentaA");
        request.Headers.Add("X-Api-Key", CustomWebApplicationFactory.ApiKey);

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // ---------- Recepción ----------

    [Fact]
    public async Task Post_ValidRequest_Returns200AndRegistersOnlyUsingTheRouteAccount()
    {
        using var client = CreateClient();
        const string body = """{"update_id":10,"tenant_id":"00000000-0000-0000-0000-000000000001"}""";

        var response = await client.SendAsync(Request("cuentaA", body, SecretA));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        Assert.Contains("accepted", text);
        Assert.DoesNotContain(SecretA, text);
        var call = Assert.Single(_ingestor.Calls);
        Assert.Equal("cuentaA", call.AccountId);
        Assert.Equal(10, call.Update.UpdateId);
        Assert.Equal(body, call.Update.PayloadJson);
    }

    [Fact]
    public async Task Post_PreviouslyAcceptedDuplicate_Returns200()
    {
        _ingestor.Outcome = WebhookIngestionOutcome.Duplicate;
        using var client = CreateClient();

        var response = await client.SendAsync(Request("cuentaA", ValidBody, SecretA));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("duplicate", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Post_UnknownChannel_Returns404()
    {
        _ingestor.Outcome = WebhookIngestionOutcome.ChannelNotFound;
        using var client = CreateClient();

        var response = await client.SendAsync(Request("cuentaA", ValidBody, SecretA));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Post_InactiveChannel_Returns403()
    {
        _ingestor.Outcome = WebhookIngestionOutcome.ChannelInactive;
        using var client = CreateClient();

        var response = await client.SendAsync(Request("cuentaA", ValidBody, SecretA));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [InlineData("{no es json")]
    [InlineData("[1,2]")]
    [InlineData("{}")]
    [InlineData("""{"update_id":"10"}""")]
    [InlineData("""{"update_id":-5}""")]
    [InlineData("")]
    public async Task Post_MalformedBodyOrInvalidUpdateId_Returns400WithoutCallingIngestor(string body)
    {
        using var client = CreateClient();

        var response = await client.SendAsync(Request("cuentaA", body, SecretA));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(_ingestor.Calls);
    }

    [Fact]
    public async Task Post_BodyOverOneMebibyte_Returns413WithoutCallingIngestor()
    {
        using var client = CreateClient();
        var body = $$"""{"update_id":1,"pad":"{{new string('a', TelegramWebhookUpdate.MaxBodyBytes)}}"}""";

        var response = await client.SendAsync(Request("cuentaA", body, SecretA));

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Empty(_ingestor.Calls);
    }

    [Fact]
    public async Task Post_OversizedBodyWithoutContentLength_Returns413()
    {
        using var client = CreateClient();
        var request = Request("cuentaA", string.Empty, SecretA);
        request.Content = new StreamContent(new NonSeekableStream(TelegramWebhookUpdate.MaxBodyBytes + 10));

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Empty(_ingestor.Calls);
    }

    [Fact]
    public async Task Post_PersistenceFailure_ReturnsSanitized500()
    {
        _ingestor.ExceptionToThrow = new InvalidOperationException("detalle-interno-secreto");
        using var client = CreateClient();

        var response = await client.SendAsync(Request("cuentaA", ValidBody, SecretA));

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("detalle-interno-secreto", text);
        Assert.DoesNotContain(SecretA, text);
    }

    // ---------- Autenticación existente de /api ----------

    [Fact]
    public async Task ApiRoutes_WithoutBearer_StillReturn401EvenWithWebhookSecret()
    {
        using var client = CreateClient();
        using var request = new HttpRequestMessage(
            HttpMethod.Get, "/api/tenants/00000000-0000-4000-a100-000000000001/bots");
        request.Headers.Add(Header, SecretA);

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    private static IReadOnlyDictionary<string, string?> AccountBindings(
        params (string AccountId, string? Secret)[] bindings)
    {
        var values = new Dictionary<string, string?>();
        for (var index = 0; index < bindings.Length; index++)
        {
            values[$"Telegram:Webhook:Accounts:{index}:ExternalAccountId"] = bindings[index].AccountId;
            if (bindings[index].Secret is not null)
            {
                values[$"Telegram:Webhook:Accounts:{index}:Secret"] = bindings[index].Secret;
            }
        }

        return values;
    }

    /// <summary>Flujo sin longitud conocida: fuerza la lectura con tope del cuerpo.</summary>
    private sealed class NonSeekableStream(int length) : Stream
    {
        private int _remaining = length;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = Math.Min(count, _remaining);
            Array.Fill(buffer, (byte)'a', offset, read);
            _remaining -= read;
            return read;
        }
    }
}
