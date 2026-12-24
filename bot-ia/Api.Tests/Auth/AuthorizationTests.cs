using System.Net;
using System.Net.Http.Json;
using Akryonix.BotIa.Api.Tests.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;

namespace Akryonix.BotIa.Api.Tests;

/// <summary>JWT, sesión persistida y autorización por negocio/rol sobre todas las rutas de tenant.</summary>
public class AuthorizationTests(CustomWebApplicationFactory factory) : IClassFixture<CustomWebApplicationFactory>
{
    private static readonly Guid Sandbox = CustomWebApplicationFactory.SandboxTenantId;

    private sealed record Session(TestAccount Account, string Access, string Refresh, Guid SessionId);

    private async Task<Session> NewSessionAsync(Guid tenantId, string role = "owner", HttpClient? client = null)
    {
        var account = await factory.CreateAccountAsync(tenantId, role);
        var tokens = await factory.LoginAsync(account, client);
        var sid = Guid.Parse(AuthApi.Read(tokens.AccessToken).GetPayloadValue<string>("sid"));
        return new Session(account, tokens.AccessToken, tokens.RefreshToken, sid);
    }

    private static string BotsUrl(Guid tenant) => $"/api/tenants/{tenant}/bots";

    // ---------- Validación del JWT ----------

    public static TheoryData<string> InvalidTokenKinds() =>
        ["tampered", "expired", "issuer", "audience", "wrong-key", "hs512", "unsigned", "no-sid", "no-sub", "bad-tid",
         "tid-without-mid", "no-version", "unknown-session", "garbage", "bad-sid"];

    [Theory]
    [MemberData(nameof(InvalidTokenKinds))]
    public async Task InvalidAccessTokens_AreRejectedWith401(string kind)
    {
        using var client = factory.CreateClient();
        var s = await NewSessionAsync(Sandbox, client: client);
        var a = s.Account;
        var token = kind switch
        {
            "tampered" => s.Access[..^3] + (s.Access[^3] == 'A' ? "BBB" : "AAA"),
            "expired" => AuthApi.Token(a.AccountId, s.SessionId, Sandbox, a.MembershipId, 0, expires: DateTime.UtcNow.AddMinutes(-5)),
            "issuer" => AuthApi.Token(a.AccountId, s.SessionId, Sandbox, a.MembershipId, 0, issuer: "otro-emisor"),
            "audience" => AuthApi.Token(a.AccountId, s.SessionId, Sandbox, a.MembershipId, 0, audience: "otra-audiencia"),
            "wrong-key" => AuthApi.Token(a.AccountId, s.SessionId, Sandbox, a.MembershipId, 0, key: "otra-clave-de-firma-distinta-0123456789ab"),
            "hs512" => AuthApi.Token(a.AccountId, s.SessionId, Sandbox, a.MembershipId, 0, algorithm: SecurityAlgorithms.HmacSha512),
            "unsigned" => AuthApi.Token(a.AccountId, s.SessionId, Sandbox, a.MembershipId, 0, sign: false),
            "no-sid" => AuthApi.Token(a.AccountId, null, Sandbox, a.MembershipId, 0),
            "no-sub" => AuthApi.Token(null, s.SessionId, Sandbox, a.MembershipId, 0),
            "bad-tid" => AuthApi.Token(a.AccountId, s.SessionId, null, a.MembershipId, 0, extra: new Dictionary<string, object> { ["tid"] = "no-es-guid" }),
            "tid-without-mid" => AuthApi.Token(a.AccountId, s.SessionId, Sandbox, null, 0),
            "no-version" => AuthApi.Token(a.AccountId, s.SessionId, Sandbox, a.MembershipId, null),
            "unknown-session" => AuthApi.Token(a.AccountId, Guid.NewGuid(), Sandbox, a.MembershipId, 0),
            "bad-sid" => AuthApi.Token(a.AccountId, null, Sandbox, a.MembershipId, 0, extra: new Dictionary<string, object> { ["sid"] = "xyz" }),
            _ => "esto.no.es-un-jwt",
        };

        var tenantRoute = await AuthApi.GetAsync(client, BotsUrl(Sandbox), token);
        var accountRoute = await AuthApi.GetAsync(client, "/api/auth/me", token);

        Assert.Equal(HttpStatusCode.Unauthorized, tenantRoute.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, accountRoute.StatusCode);
    }

    [Fact]
    public async Task ValidSignedTokenForAnotherAccountsSession_IsRejected()
    {
        using var client = factory.CreateClient();
        var victim = await NewSessionAsync(Sandbox, client: client);
        var attacker = await factory.CreateAccountAsync(Sandbox);

        // Firma válida, pero la sesión pertenece a otra cuenta.
        var forged = AuthApi.Token(attacker.AccountId, victim.SessionId, Sandbox, attacker.MembershipId, 0);

        Assert.Equal(HttpStatusCode.Unauthorized, (await AuthApi.GetAsync(client, BotsUrl(Sandbox), forged)).StatusCode);
    }

    [Fact]
    public async Task TenantAndRoleClaimsFromTheClient_AreNeverTrusted()
    {
        using var client = factory.CreateClient();
        var user = await NewSessionAsync(Sandbox, "user", client);
        var other = await factory.CreateTenantAsync();
        var a = user.Account;

        // Token bien firmado con rol "owner" inyectado: el rol real (user) sale de la base.
        var withRole = AuthApi.Token(a.AccountId, user.SessionId, Sandbox, a.MembershipId, 0,
            extra: new Dictionary<string, object> { ["role"] = "owner", ["roles"] = "owner" });
        Assert.Equal(HttpStatusCode.Forbidden, (await AuthApi.GetAsync(client, BotsUrl(Sandbox), withRole)).StatusCode);

        // Token con otro negocio: no coincide con la selección persistida de la sesión.
        var otherTenant = AuthApi.Token(a.AccountId, user.SessionId, other, a.MembershipId, 0);
        Assert.Equal(HttpStatusCode.Unauthorized, (await AuthApi.GetAsync(client, BotsUrl(other), otherTenant)).StatusCode);
    }

    [Fact]
    public async Task UnavailablePersistence_FailsClosedWith503()
    {
        using var normal = factory.CreateClient();
        var s = await NewSessionAsync(Sandbox, client: normal);
        await using var host = factory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, configuration) =>
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Akryonix"] =
                    "Host=localhost;Port=1;Database=akryonix;Username=akryonix_api;Password=x;Timeout=2;Command Timeout=2",
            })));
        using var client = host.CreateClient();

        // Un JWT correctamente firmado no autoriza nada si no se puede comprobar la sesión persistida.
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await AuthApi.GetAsync(client, BotsUrl(Sandbox), s.Access)).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await AuthApi.GetAsync(client, "/api/auth/me", s.Access)).StatusCode);
        var login = await AuthApi.PostAsync(client, "/api/auth/login", new { identifier = s.Account.Email, password = s.Account.Password });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, login.StatusCode);
        Assert.DoesNotContain("access_token", await login.Content.ReadAsStringAsync());
    }

    // ---------- Todas las rutas de negocio ----------

    private IEnumerable<(string Method, string Pattern)> TenantRoutes() =>
        factory.Services.GetServices<EndpointDataSource>()
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.RoutePattern.RawText!.StartsWith("/api/tenants/{tenantId", StringComparison.Ordinal))
            .SelectMany(endpoint => endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods
                .Select(method => (method, endpoint.RoutePattern.RawText!)));

    private static string Fill(string pattern, Guid tenant)
    {
        var path = pattern.Replace("{tenantId:guid}", tenant.ToString());
        while (path.Contains('{', StringComparison.Ordinal))
        {
            var start = path.IndexOf('{', StringComparison.Ordinal);
            var end = path.IndexOf('}', start);
            path = path[..start] + Guid.NewGuid() + path[(end + 1)..];
        }

        return path;
    }

    private static Task<HttpResponseMessage> Send(HttpClient client, string method, string path, string? bearer, string? apiKey = null)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (method is "POST" or "PUT")
        {
            request.Content = JsonContent.Create(new { text = "x" });
        }

        if (bearer is not null)
        {
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", bearer);
        }

        if (apiKey is not null)
        {
            request.Headers.Add("X-Api-Key", apiKey);
        }

        return client.SendAsync(request);
    }

    [Fact]
    public void EveryTenantRoute_DeclaresTheOwnerPolicy()
    {
        var routes = factory.Services.GetServices<EndpointDataSource>()
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.RoutePattern.RawText!.StartsWith("/api/tenants/", StringComparison.Ordinal))
            .ToList();

        Assert.True(routes.Count >= 8);
        Assert.All(routes, endpoint =>
            Assert.Contains(endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>(), data => data.Policy == "TenantOwner"));
    }

    [Fact]
    public async Task EveryTenantRoute_DeniesCrossTenantRolesAccountTokensAndApiKeys()
    {
        using var client = factory.CreateClient();
        var routes = TenantRoutes().ToList();
        Assert.True(routes.Count >= 8);

        var admin = await NewSessionAsync(Sandbox, "admin", client);
        var user = await NewSessionAsync(Sandbox, "user", client);
        var otherTenant = await factory.CreateTenantAsync();
        var foreignOwner = await NewSessionAsync(otherTenant, "owner", client);
        var multi = await factory.CreateAccountAsync(Sandbox);
        await factory.CreateAccountAsync(otherTenant, existingAccountId: multi.AccountId, email: multi.Email);
        var accountOnly = (await factory.LoginAsync(multi, client)).AccessToken;

        foreach (var (method, pattern) in routes)
        {
            var path = Fill(pattern, Sandbox);

            Assert.Equal(HttpStatusCode.Unauthorized, (await Send(client, method, path, null)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await Send(client, method, path, null, CustomWebApplicationFactory.ApiKey)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await Send(client, method, path, "basura", CustomWebApplicationFactory.ApiKey)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await Send(client, method, path, admin.Access)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await Send(client, method, path, user.Access)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await Send(client, method, path, foreignOwner.Access)).StatusCode);
            // La API key global no sustituye ni complementa un token sin alcance de negocio.
            Assert.Equal(HttpStatusCode.Forbidden, (await Send(client, method, path, accountOnly, CustomWebApplicationFactory.ApiKey)).StatusCode);
        }

        // El owner sí llega a la lógica (no recibe 401/403 en rutas de su propio negocio).
        var owner = await NewSessionAsync(Sandbox, "owner", client);
        foreach (var (method, pattern) in routes.Where(route => route.Method == "GET"))
        {
            var status = (await Send(client, method, Fill(pattern, Sandbox), owner.Access)).StatusCode;
            Assert.NotEqual(HttpStatusCode.Unauthorized, status);
            Assert.NotEqual(HttpStatusCode.Forbidden, status);
        }
    }

    [Fact]
    public async Task ApiKeyOnly_NeverReachesAuthRoutesThatNeedASession()
    {
        using var client = factory.CreateClient();

        foreach (var (method, path) in new[] { ("GET", "/api/auth/me"), ("GET", "/api/auth/tenants"), ("POST", "/api/auth/logout"), ("POST", "/api/auth/select-tenant") })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await Send(client, method, path, null, CustomWebApplicationFactory.ApiKey)).StatusCode);
        }
    }

    // ---------- Estado persistido relevado en cada petición ----------

    [Fact]
    public async Task DisablingTheAccountInvalidatesIssuedAccessTokensImmediately()
    {
        using var client = factory.CreateClient();
        var s = await NewSessionAsync(Sandbox, client: client);
        Assert.Equal(HttpStatusCode.OK, (await AuthApi.GetAsync(client, BotsUrl(Sandbox), s.Access)).StatusCode);

        await ApiAdminDatabase.ExecuteAsync("UPDATE auth_accounts SET status = 'disabled' WHERE id = @id", ("id", s.Account.AccountId));

        Assert.Equal(HttpStatusCode.Unauthorized, (await AuthApi.GetAsync(client, BotsUrl(Sandbox), s.Access)).StatusCode);
    }

    [Fact]
    public async Task DeactivatingTheMembershipOrSuspendingTheTenant_DeniesTenantRoutesImmediately()
    {
        using var client = factory.CreateClient();
        var tenant = await factory.CreateTenantAsync();
        var s = await NewSessionAsync(tenant, client: client);
        Assert.Equal(HttpStatusCode.OK, (await AuthApi.GetAsync(client, BotsUrl(tenant), s.Access)).StatusCode);

        await ApiAdminDatabase.ExecuteAsync("UPDATE users SET is_active = FALSE WHERE id = @id", ("id", s.Account.MembershipId));
        Assert.Equal(HttpStatusCode.Forbidden, (await AuthApi.GetAsync(client, BotsUrl(tenant), s.Access)).StatusCode);

        await ApiAdminDatabase.ExecuteAsync("UPDATE users SET is_active = TRUE WHERE id = @id", ("id", s.Account.MembershipId));
        Assert.Equal(HttpStatusCode.OK, (await AuthApi.GetAsync(client, BotsUrl(tenant), s.Access)).StatusCode);

        await ApiAdminDatabase.ExecuteAsync("UPDATE tenants SET status = 'suspended' WHERE id = @id", ("id", tenant));
        Assert.Equal(HttpStatusCode.Forbidden, (await AuthApi.GetAsync(client, BotsUrl(tenant), s.Access)).StatusCode);
    }

    [Fact]
    public async Task DowngradingTheRoleInTheDatabase_RemovesOwnerPrivilegesWithTheSameToken()
    {
        using var client = factory.CreateClient();
        var tenant = await factory.CreateTenantAsync();
        var s = await NewSessionAsync(tenant, client: client);
        Assert.Equal(HttpStatusCode.OK, (await AuthApi.GetAsync(client, BotsUrl(tenant), s.Access)).StatusCode);

        await ApiAdminDatabase.ExecuteAsync("UPDATE users SET role = 'admin' WHERE id = @id", ("id", s.Account.MembershipId));

        Assert.Equal(HttpStatusCode.Forbidden, (await AuthApi.GetAsync(client, BotsUrl(tenant), s.Access)).StatusCode);
    }

    [Fact]
    public async Task AdminAndUserCanAuthenticateAndSelectTheirTenantButNotConfigure()
    {
        using var client = factory.CreateClient();
        foreach (var role in new[] { "admin", "user" })
        {
            var tenant = await factory.CreateTenantAsync();
            var s = await NewSessionAsync(tenant, role, client);
            using var me = await AuthApi.ReadAsync(await AuthApi.GetAsync(client, "/api/auth/me", s.Access));
            Assert.Equal(role, me.RootElement.GetProperty("tenant").GetProperty("role").GetString());
            var select = await AuthApi.PostAsync(client, "/api/auth/select-tenant", new { tenant_id = tenant }, s.Access);
            Assert.Equal(HttpStatusCode.OK, select.StatusCode);
            using var selected = await AuthApi.ReadAsync(select);
            var fresh = selected.RootElement.GetProperty("access_token").GetString()!;
            Assert.Equal(HttpStatusCode.Forbidden, (await AuthApi.GetAsync(client, BotsUrl(tenant), fresh)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await AuthApi.GetAsync(client, $"/api/tenants/{tenant}/products", fresh)).StatusCode);
        }
    }
}
