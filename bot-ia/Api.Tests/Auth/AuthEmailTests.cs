using System.Net;
using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Infrastructure.Auth;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Akryonix.BotIa.Api.Tests.Auth;

public sealed class AuthEmailTests(CustomWebApplicationFactory accounts) : IClassFixture<CustomWebApplicationFactory>
{
    [Theory]
    [InlineData("/api/auth/resend-verification", HttpStatusCode.OK)]
    [InlineData("/api/auth/resend-verification", HttpStatusCode.ServiceUnavailable)]
    [InlineData("/api/auth/forgot-password", HttpStatusCode.OK)]
    [InlineData("/api/auth/forgot-password", HttpStatusCode.ServiceUnavailable)]
    public async Task Request_ConfiguredProvider_HidesAccountExistence(string endpoint, HttpStatusCode status)
    {
        var account = await accounts.CreateAccountAsync(CustomWebApplicationFactory.SandboxTenantId,
            verified: endpoint.EndsWith("forgot-password", StringComparison.Ordinal));
        var transport = new TestTransport(status);
        using var host = Host(transport, "true", "https://panel.example.test/verificar");
        using var client = host.CreateClient();
        Assert.IsType<ResendAuthEmailSender>(host.Services.GetRequiredService<IAuthEmailSender>());
        using var known = await AuthApi.PostAsync(client, endpoint, new { email = account.Email });
        using var unknown = await AuthApi.PostAsync(client, endpoint, new { email = $"{Guid.NewGuid():N}@example.test" });
        using var immediateRetry = await AuthApi.PostAsync(client, endpoint, new { email = account.Email });

        Assert.Equal(HttpStatusCode.Accepted, known.StatusCode);
        Assert.Equal(known.StatusCode, unknown.StatusCode);
        Assert.Equal(known.StatusCode, immediateRetry.StatusCode);
        var body = await known.Content.ReadAsStringAsync();
        Assert.Equal(body, await unknown.Content.ReadAsStringAsync());
        Assert.Equal(body, await immediateRetry.Content.ReadAsStringAsync());
        Assert.Equal(1, transport.Calls);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("true", "http://panel.example.test/verificar")]
    public async Task Request_DefaultOrInvalidConfiguration_FailsClosed(string? enabled, string? verification)
    {
        var transport = new TestTransport(HttpStatusCode.OK);
        using var host = Host(transport, enabled, verification);
        using var client = host.CreateClient();
        Assert.False(host.Services.GetRequiredService<IAuthEmailSender>().IsConfigured);
        using var verify = await AuthApi.PostAsync(client, "/api/auth/resend-verification", new { email = "nadie@example.test" });
        using var reset = await AuthApi.PostAsync(client, "/api/auth/forgot-password", new { email = "nadie@example.test" });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, verify.StatusCode);
        Assert.Equal(verify.StatusCode, reset.StatusCode);
        Assert.Equal(await verify.Content.ReadAsStringAsync(), await reset.Content.ReadAsStringAsync());
        Assert.Equal(0, transport.Calls);
    }

    [Fact]
    public async Task Register_EmailConfigured_StaysDisabledByDefault()
    {
        var transport = new TestTransport(HttpStatusCode.OK);
        using var host = Host(transport, "true", "https://panel.example.test/verificar");
        using var client = host.CreateClient();
        using var response = await AuthApi.PostAsync(client, "/api/auth/register", new { email = "nadie@example.test" });
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0, transport.Calls);
    }

    private static WebApplicationFactory<Program> Host(TestTransport transport, string? enabled, string? verification) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            var config = new Dictionary<string, string?>
            {
                ["ConnectionStrings:Akryonix"] = Environment.GetEnvironmentVariable("AKRYONIX_TEST_DB"),
                ["Auth:Jwt:SigningKey"] = CustomWebApplicationFactory.SigningKey,
                ["Auth:RateLimits:Recovery"] = "100",
                ["Auth:RateLimits:Verify"] = "100",
            };
            if (enabled is not null)
            {
                config["Auth:Email:Enabled"] = enabled;
                config["Auth:Email:From"] = "remitente@example.test";
                config["Auth:Email:VerificationUrl"] = verification;
                config["Auth:Email:ResetPasswordUrl"] = "https://panel.example.test/recuperar";
                config["Auth:Email:Resend:ApiKey"] = "re_fixture_only";
            }

            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(config));
            builder.ConfigureTestServices(services =>
                services.AddHttpClient("AuthEmailResend").ConfigurePrimaryHttpMessageHandler(() => transport));
        });

    private sealed class TestTransport(HttpStatusCode status) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Assert.Equal("https://api.resend.com/emails", request.RequestUri!.AbsoluteUri);
            return Task.FromResult(new HttpResponseMessage(status));
        }
    }
}
