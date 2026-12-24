using System.Net;
using Akryonix.BotIa.Api.Tests.Auth;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;

namespace Akryonix.BotIa.Api.Tests;

/// <summary>Límites de tasa de los endpoints de autenticación (por dirección de origen).</summary>
public class AuthRateLimitTests(CustomWebApplicationFactory factory) : IClassFixture<CustomWebApplicationFactory>
{
    private HttpClient Limited(string key, int limit, out IAsyncDisposable host)
    {
        var web = factory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, configuration) =>
            configuration.AddInMemoryCollection(new Dictionary<string, string?> { [$"Auth:RateLimits:{key}"] = limit.ToString() })));
        host = web;
        return web.CreateClient();
    }

    [Theory]
    [InlineData("Login", "/api/auth/login")]
    [InlineData("Register", "/api/auth/register")]
    [InlineData("Verify", "/api/auth/verify-email")]
    [InlineData("Verify", "/api/auth/reset-password")]
    [InlineData("Recovery", "/api/auth/forgot-password")]
    [InlineData("Recovery", "/api/auth/resend-verification")]
    [InlineData("Refresh", "/api/auth/refresh")]
    public async Task ExceedingTheLimit_Returns429WithRetryAfter(string category, string path)
    {
        using var client = Limited(category, 2, out var host);
        await using var _ = host;

        var statuses = new List<HttpStatusCode>();
        HttpResponseMessage? last = null;
        for (var i = 0; i < 4; i++)
        {
            last = await AuthApi.PostAsync(client, path, new { identifier = "a@example.test", password = "x", email = "a@example.test", token = "x" });
            statuses.Add(last.StatusCode);
        }

        Assert.DoesNotContain(HttpStatusCode.TooManyRequests, statuses.Take(2));
        Assert.Equal(HttpStatusCode.TooManyRequests, statuses[2]);
        Assert.Equal(HttpStatusCode.TooManyRequests, statuses[3]);
        Assert.True(last!.Headers.Contains("Retry-After"));
        Assert.Contains("Demasiadas solicitudes", await last.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task LimitsAreIndependentPerCategory()
    {
        using var client = Limited("Login", 1, out var host);
        await using var _ = host;

        await AuthApi.PostAsync(client, "/api/auth/login", new { identifier = "a@example.test", password = "x" });
        var limited = await AuthApi.PostAsync(client, "/api/auth/login", new { identifier = "a@example.test", password = "x" });
        var other = await AuthApi.PostAsync(client, "/api/auth/refresh", new { refresh_token = "x" });

        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, other.StatusCode);
    }
}
