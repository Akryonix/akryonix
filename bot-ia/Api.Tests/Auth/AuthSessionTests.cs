using System.Net;
using Akryonix.BotIa.Api.Tests.Auth;

namespace Akryonix.BotIa.Api.Tests;

/// <summary>Refresh rotativo, reutilización, concurrencia, logout y vencimiento de sesiones.</summary>
public class AuthSessionTests(CustomWebApplicationFactory factory) : IClassFixture<CustomWebApplicationFactory>
{
    private static readonly Guid Sandbox = CustomWebApplicationFactory.SandboxTenantId;

    private static async Task<(string Access, string Refresh)> ReadTokensAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString());
        using var body = await AuthApi.ReadAsync(response);
        return (body.RootElement.GetProperty("access_token").GetString()!, body.RootElement.GetProperty("refresh_token").GetString()!);
    }

    [Fact]
    public async Task Refresh_RotatesTheTokenAndKeepsTheSession()
    {
        using var client = factory.CreateClient();
        var account = await factory.CreateAccountAsync(Sandbox);
        var first = await factory.LoginAsync(account, client);

        var (access, refresh) = await ReadTokensAsync(
            await AuthApi.PostAsync(client, "/api/auth/refresh", new { refresh_token = first.RefreshToken }));

        Assert.NotEqual(first.RefreshToken, refresh);
        Assert.NotEqual(first.AccessToken, access);
        Assert.Equal(HttpStatusCode.OK, (await AuthApi.GetAsync(client, $"/api/tenants/{Sandbox}/bots", access)).StatusCode);
        // La expiración absoluta no se extiende al rotar.
        var sessionExpiry = await ApiAdminDatabase.ScalarAsync<DateTime>(
            "SELECT expires_at FROM auth_sessions WHERE account_id = @id", ("id", account.AccountId));
        Assert.InRange((sessionExpiry.ToUniversalTime() - DateTime.UtcNow).TotalDays, 6.99, 7.0);
        // Solo se almacenan hashes, nunca el token.
        Assert.Equal(0, await ApiAdminDatabase.ScalarAsync<long>(
            "SELECT count(*) FROM auth_refresh_tokens WHERE token_hash IN (@a, @b)", ("a", first.RefreshToken), ("b", refresh)));
    }

    [Fact]
    public async Task Refresh_ReplayOfAConsumedToken_RevokesTheWholeFamily()
    {
        using var client = factory.CreateClient();
        var account = await factory.CreateAccountAsync(Sandbox);
        var first = await factory.LoginAsync(account, client);
        var (access, refresh) = await ReadTokensAsync(
            await AuthApi.PostAsync(client, "/api/auth/refresh", new { refresh_token = first.RefreshToken }));

        var replay = await AuthApi.PostAsync(client, "/api/auth/refresh", new { refresh_token = first.RefreshToken });

        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
        // Toda la familia queda revocada: el reemplazo legítimo y su access token dejan de servir.
        Assert.Equal(HttpStatusCode.Unauthorized, (await AuthApi.PostAsync(client, "/api/auth/refresh", new { refresh_token = refresh })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await AuthApi.GetAsync(client, "/api/auth/me", access)).StatusCode);
        Assert.Equal("replay", await ApiAdminDatabase.ScalarAsync<string>(
            "SELECT revoked_reason FROM auth_sessions WHERE account_id = @id", ("id", account.AccountId)));
    }

    [Fact]
    public async Task Refresh_ConcurrentRequestsWithTheSameToken_YieldAtMostOneReplacement()
    {
        using var client = factory.CreateClient();
        var account = await factory.CreateAccountAsync(Sandbox);
        var first = await factory.LoginAsync(account, client);

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
            AuthApi.PostAsync(client, "/api/auth/refresh", new { refresh_token = first.RefreshToken })));

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.Equal(7, responses.Count(r => r.StatusCode == HttpStatusCode.Unauthorized));
        Assert.True(await ApiAdminDatabase.ScalarAsync<long>(
            "SELECT count(*) FROM auth_refresh_tokens t JOIN auth_sessions s ON s.id = t.session_id WHERE s.account_id = @id AND t.consumed_at IS NULL",
            ("id", account.AccountId)) <= 1);
    }

    [Fact]
    public async Task Refresh_InvalidOrMissingTokens_Return401()
    {
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await AuthApi.PostAsync(client, "/api/auth/refresh", new { refresh_token = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await AuthApi.PostAsync(client, "/api/auth/refresh", new { refresh_token = new string('a', 43) })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await AuthApi.PostAsync(client, "/api/auth/refresh", new { })).StatusCode);
    }

    [Fact]
    public async Task Refresh_AfterSessionExpiry_IsRejected()
    {
        using var client = factory.CreateClient();
        var account = await factory.CreateAccountAsync(Sandbox);
        var tokens = await factory.LoginAsync(account, client);
        // Simula el paso de 8 días: la sesión y su token vencieron.
        await ApiAdminDatabase.ExecuteAsync(
            """
            UPDATE auth_refresh_tokens SET created_at = created_at - INTERVAL '8 days', expires_at = expires_at - INTERVAL '8 days'
            WHERE session_id IN (SELECT id FROM auth_sessions WHERE account_id = @id)
            """, ("id", account.AccountId));
        await ApiAdminDatabase.ExecuteAsync(
            "ALTER TABLE auth_sessions DISABLE TRIGGER trg_auth_sessions_forbid_unrevoke");
        try
        {
            await ApiAdminDatabase.ExecuteAsync(
                "UPDATE auth_sessions SET created_at = created_at - INTERVAL '8 days', expires_at = expires_at - INTERVAL '8 days' WHERE account_id = @id",
                ("id", account.AccountId));
        }
        finally
        {
            await ApiAdminDatabase.ExecuteAsync("ALTER TABLE auth_sessions ENABLE TRIGGER trg_auth_sessions_forbid_unrevoke");
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await AuthApi.PostAsync(client, "/api/auth/refresh", new { refresh_token = tokens.RefreshToken })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await AuthApi.GetAsync(client, "/api/auth/me", tokens.AccessToken)).StatusCode);
    }

    [Fact]
    public async Task Refresh_DisabledAccount_CannotRefresh()
    {
        using var client = factory.CreateClient();
        var account = await factory.CreateAccountAsync(Sandbox);
        var tokens = await factory.LoginAsync(account, client);
        await ApiAdminDatabase.ExecuteAsync("UPDATE auth_accounts SET status = 'disabled' WHERE id = @id", ("id", account.AccountId));

        Assert.Equal(HttpStatusCode.Unauthorized, (await AuthApi.PostAsync(client, "/api/auth/refresh", new { refresh_token = tokens.RefreshToken })).StatusCode);
    }

    [Fact]
    public async Task Refresh_RereadsMembershipFromTheDatabase()
    {
        using var client = factory.CreateClient();
        var tenant = await factory.CreateTenantAsync();
        var account = await factory.CreateAccountAsync(tenant);
        var tokens = await factory.LoginAsync(account, client);
        await ApiAdminDatabase.ExecuteAsync("UPDATE users SET is_active = FALSE WHERE id = @id", ("id", account.MembershipId));

        var response = await AuthApi.PostAsync(client, "/api/auth/refresh", new { refresh_token = tokens.RefreshToken });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = await AuthApi.ReadAsync(response);
        Assert.Empty(body.RootElement.GetProperty("tenants").EnumerateArray());
        var access = body.RootElement.GetProperty("access_token").GetString()!;
        Assert.Equal(HttpStatusCode.Forbidden, (await AuthApi.GetAsync(client, $"/api/tenants/{tenant}/bots", access)).StatusCode);
    }

    [Fact]
    public async Task Logout_RevokesTheSessionSoAccessAndRefreshStopWorking()
    {
        using var client = factory.CreateClient();
        var account = await factory.CreateAccountAsync(Sandbox);
        var tokens = await factory.LoginAsync(account, client);
        Assert.Equal(HttpStatusCode.OK, (await AuthApi.GetAsync(client, $"/api/tenants/{Sandbox}/bots", tokens.AccessToken)).StatusCode);

        var logout = await AuthApi.PostAsync(client, "/api/auth/logout", bearer: tokens.AccessToken);

        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await AuthApi.GetAsync(client, $"/api/tenants/{Sandbox}/bots", tokens.AccessToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await AuthApi.PostAsync(client, "/api/auth/refresh", new { refresh_token = tokens.RefreshToken })).StatusCode);
        // Idempotente: repetir el logout con el token ya revocado es un 401, no un error.
        Assert.Equal(HttpStatusCode.Unauthorized, (await AuthApi.PostAsync(client, "/api/auth/logout", bearer: tokens.AccessToken)).StatusCode);
    }

    [Fact]
    public async Task Logout_OnlyEndsTheCurrentSession()
    {
        using var client = factory.CreateClient();
        var account = await factory.CreateAccountAsync(Sandbox);
        var one = await factory.LoginAsync(account, client);
        var two = await factory.LoginAsync(account, client);

        await AuthApi.PostAsync(client, "/api/auth/logout", bearer: one.AccessToken);

        Assert.Equal(HttpStatusCode.OK, (await AuthApi.GetAsync(client, "/api/auth/me", two.AccessToken)).StatusCode);
    }
}
