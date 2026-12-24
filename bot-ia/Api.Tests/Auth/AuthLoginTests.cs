using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using System.Net;
using Akryonix.BotIa.Api.Tests.Auth;
using Akryonix.BotIa.Api.Auth;
using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Auth;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Akryonix.BotIa.Api.Tests;

public class AuthLoginTests(CustomWebApplicationFactory factory) : IClassFixture<CustomWebApplicationFactory>
{
    private static readonly Guid Sandbox = CustomWebApplicationFactory.SandboxTenantId;

    private sealed class PausedPasswordHasher(IdentityAccountPasswordHasher inner) : IAccountPasswordHasher
    {
        public TaskCompletionSource Verified { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<PasswordHash> HashAsync(string password, CancellationToken cancellationToken) =>
            inner.HashAsync(password, cancellationToken);

        public async Task<bool> VerifyAsync(PasswordHash? stored, string password, CancellationToken cancellationToken)
        {
            var valid = await inner.VerifyAsync(stored, password, cancellationToken);
            if (valid)
            {
                Verified.TrySetResult();
                await Resume.Task.WaitAsync(cancellationToken);
            }

            return valid;
        }
    }

    [Fact]
    public async Task Login_PasswordResetAfterVerification_RejectsOldCredentialWithGenericUnauthorized()
    {
        var account = await factory.CreateAccountAsync(Sandbox);
        await using var host = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IAccountPasswordHasher>();
            services.AddSingleton<IdentityAccountPasswordHasher>();
            services.AddSingleton<PausedPasswordHasher>();
            services.AddSingleton<IAccountPasswordHasher>(provider => provider.GetRequiredService<PausedPasswordHasher>());
        }));
        using var pausedClient = host.CreateClient();
        using var client = factory.CreateClient();
        var hasher = host.Services.GetRequiredService<PausedPasswordHasher>();

        var pendingLogin = AuthApi.PostAsync(pausedClient, "/api/auth/login",
            new { identifier = account.Email, password = account.Password });
        const string newPassword = "contraseña-nueva-para-la-carrera";
        try
        {
            await hasher.Verified.Task.WaitAsync(TimeSpan.FromSeconds(20));
            using var forgot = await AuthApi.PostAsync(client, "/api/auth/forgot-password", new { email = account.Email });
            Assert.True(forgot.IsSuccessStatusCode);
            var token = factory.Emails.Last(account.Email, AccountTokenPurpose.ResetPassword)!.Token;
            using var reset = await AuthApi.PostAsync(client, "/api/auth/reset-password", new { token, password = newPassword });
            Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        }
        finally
        {
            hasher.Resume.TrySetResult();
        }

        using var rejected = await pendingLogin;
        using var wrong = await AuthApi.PostAsync(client, "/api/auth/login",
            new { identifier = account.Email, password = account.Password });
        Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.Equal(await wrong.Content.ReadAsStringAsync(), await rejected.Content.ReadAsStringAsync());
        Assert.Equal(0, await ApiAdminDatabase.ScalarAsync<long>(
            "SELECT count(*) FROM auth_sessions WHERE account_id = @id", ("id", account.AccountId)));

        using var current = await AuthApi.PostAsync(client, "/api/auth/login",
            new { identifier = account.Email, password = newPassword });
        Assert.Equal(HttpStatusCode.OK, current.StatusCode);
    }

    [Fact]
    public async Task Login_CorrectPassword_AutoSelectsTheOnlyTenantAndReturnsNoStoreTokens()
    {
        var account = await factory.CreateAccountAsync(Sandbox);
        using var client = factory.CreateClient();

        var response = await AuthApi.PostAsync(client, "/api/auth/login", new { identifier = account.Email, password = account.Password });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString());
        using var body = await AuthApi.ReadAsync(response);
        var root = body.RootElement;
        Assert.Equal("Bearer", root.GetProperty("token_type").GetString());
        Assert.Equal(900, root.GetProperty("expires_in").GetInt32());
        Assert.False(root.GetProperty("tenant_selection_required").GetBoolean());
        Assert.Equal(Sandbox, root.GetProperty("tenant").GetProperty("tenant_id").GetGuid());
        Assert.Equal("owner", root.GetProperty("tenant").GetProperty("role").GetString());
        Assert.Equal(account.Email, root.GetProperty("account").GetProperty("email").GetString());

        var jwt = AuthApi.Read(root.GetProperty("access_token").GetString()!);
        Assert.Equal(account.AccountId.ToString(), jwt.Subject);
        Assert.Equal(Sandbox.ToString(), jwt.GetPayloadValue<string>("tid"));
        Assert.Equal(account.MembershipId.ToString(), jwt.GetPayloadValue<string>("mid"));
        Assert.False(jwt.TryGetPayloadValue<string>("role", out _));
        Assert.InRange((jwt.ValidTo - jwt.ValidFrom).TotalMinutes, 14.9, 15.1);
        Assert.InRange(
            (root.GetProperty("refresh_expires_at").GetDateTimeOffset() - DateTimeOffset.UtcNow).TotalDays, 6.99, 7.01);
        var raw = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("password", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("hash", raw, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Login_EmailAlias_IsAcceptedAndEmailIsCaseInsensitive()
    {
        var account = await factory.CreateAccountAsync(Sandbox);
        using var client = factory.CreateClient();

        var response = await AuthApi.PostAsync(
            client, "/api/auth/login", new { email = account.Email.ToUpperInvariant(), password = account.Password });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Login_WrongPasswordAndUnknownEmail_ReturnTheSameGenericError()
    {
        var account = await factory.CreateAccountAsync(Sandbox);
        using var client = factory.CreateClient();

        var wrong = await AuthApi.PostAsync(client, "/api/auth/login", new { identifier = account.Email, password = "otra-contraseña-larga-1" });
        var unknown = await AuthApi.PostAsync(client, "/api/auth/login", new { identifier = "nadie@example.test", password = "otra-contraseña-larga-1" });
        var malformed = await AuthApi.PostAsync(client, "/api/auth/login", new { identifier = "no-es-correo", password = "x" });

        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, malformed.StatusCode);
        Assert.Equal(await wrong.Content.ReadAsStringAsync(), await unknown.Content.ReadAsStringAsync());
        Assert.DoesNotContain("access_token", await wrong.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Login_PhoneNumberAsIdentifier_IsRejected()
    {
        using var client = factory.CreateClient();

        var response = await AuthApi.PostAsync(client, "/api/auth/login", new { identifier = "+593999123456", password = CustomWebApplicationFactory.TestPassword });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Login_UnverifiedAccount_ReturnsForbiddenWithoutTokens()
    {
        var account = await factory.CreateAccountAsync(Sandbox, verified: false);
        using var client = factory.CreateClient();

        var response = await AuthApi.PostAsync(client, "/api/auth/login", new { identifier = account.Email, password = account.Password });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.DoesNotContain("access_token", await response.Content.ReadAsStringAsync());
        Assert.Equal(0, await ApiAdminDatabase.ScalarAsync<long>(
            "SELECT count(*) FROM auth_sessions WHERE account_id = @id", ("id", account.AccountId)));
    }

    [Fact]
    public async Task Login_DisabledAccount_IsIndistinguishableFromInvalidCredentials()
    {
        var account = await factory.CreateAccountAsync(Sandbox, accountActive: false);
        using var client = factory.CreateClient();

        var response = await AuthApi.PostAsync(client, "/api/auth/login", new { identifier = account.Email, password = account.Password });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Login_SuspendedTenantOrInactiveMembership_GivesNoTenantAccess()
    {
        var suspended = await factory.CreateTenantAsync("suspended");
        var active = await factory.CreateTenantAsync();
        var onlySuspended = await factory.CreateAccountAsync(suspended);
        var onlyInactive = await factory.CreateAccountAsync(active, membershipActive: false);
        using var client = factory.CreateClient();

        foreach (var account in new[] { onlySuspended, onlyInactive })
        {
            var response = await AuthApi.PostAsync(client, "/api/auth/login", new { identifier = account.Email, password = account.Password });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var body = await AuthApi.ReadAsync(response);
            Assert.Empty(body.RootElement.GetProperty("tenants").EnumerateArray());
            Assert.Equal(System.Text.Json.JsonValueKind.Null, body.RootElement.GetProperty("tenant").ValueKind);
            var token = body.RootElement.GetProperty("access_token").GetString()!;

            var denied = await AuthApi.GetAsync(client, $"/api/tenants/{account.TenantId}/bots", token);
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        }
    }

    [Fact]
    public async Task Login_MultipleMemberships_RequireExplicitSelectionAndStaleTokensDie()
    {
        var tenantA = await factory.CreateTenantAsync();
        var tenantB = await factory.CreateTenantAsync();
        var other = await factory.CreateTenantAsync();
        var account = await factory.CreateAccountAsync(tenantA);
        await factory.CreateAccountAsync(tenantB, existingAccountId: account.AccountId, email: account.Email);
        await factory.CreateAccountAsync(other); // negocio ajeno con otra cuenta: nunca debe aparecer
        using var client = factory.CreateClient();

        var login = await AuthApi.PostAsync(client, "/api/auth/login", new { identifier = account.Email, password = account.Password });
        using var body = await AuthApi.ReadAsync(login);
        Assert.True(body.RootElement.GetProperty("tenant_selection_required").GetBoolean());
        Assert.Equal(2, body.RootElement.GetProperty("tenants").GetArrayLength());
        Assert.DoesNotContain(other.ToString(), body.RootElement.GetRawText());
        var accountOnly = body.RootElement.GetProperty("access_token").GetString()!;

        // El token de cuenta sirve para rutas de cuenta, nunca para rutas de negocio.
        Assert.Equal(HttpStatusCode.OK, (await AuthApi.GetAsync(client, "/api/auth/me", accountOnly)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await AuthApi.GetAsync(client, $"/api/tenants/{tenantA}/bots", accountOnly)).StatusCode);

        var selectA = await AuthApi.PostAsync(client, "/api/auth/select-tenant", new { tenant_id = tenantA }, accountOnly);
        Assert.Equal(HttpStatusCode.OK, selectA.StatusCode);
        using var selectedA = await AuthApi.ReadAsync(selectA);
        var tokenA = selectedA.RootElement.GetProperty("access_token").GetString()!;
        Assert.Equal(HttpStatusCode.OK, (await AuthApi.GetAsync(client, $"/api/tenants/{tenantA}/bots", tokenA)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await AuthApi.GetAsync(client, $"/api/tenants/{tenantB}/bots", tokenA)).StatusCode);
        // El token previo a la selección quedó obsoleto.
        Assert.Equal(HttpStatusCode.Unauthorized, (await AuthApi.GetAsync(client, "/api/auth/me", accountOnly)).StatusCode);

        var selectB = await AuthApi.PostAsync(client, "/api/auth/select-tenant", new { tenant_id = tenantB }, tokenA);
        using var selectedB = await AuthApi.ReadAsync(selectB);
        var tokenB = selectedB.RootElement.GetProperty("access_token").GetString()!;
        Assert.Equal(HttpStatusCode.OK, (await AuthApi.GetAsync(client, $"/api/tenants/{tenantB}/bots", tokenB)).StatusCode);
        // Tras cambiar de negocio, la autorización anterior ya no sirve (ni siquiera para su propio negocio).
        Assert.Equal(HttpStatusCode.Unauthorized, (await AuthApi.GetAsync(client, $"/api/tenants/{tenantA}/bots", tokenA)).StatusCode);

        // Volver a A emite otro token; el antiguo de A sigue inválido (versión de selección distinta).
        var again = await AuthApi.PostAsync(client, "/api/auth/select-tenant", new { tenant_id = tenantA }, tokenB);
        using var againBody = await AuthApi.ReadAsync(again);
        Assert.NotEqual(tokenA, againBody.RootElement.GetProperty("access_token").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await AuthApi.GetAsync(client, $"/api/tenants/{tenantA}/bots", tokenA)).StatusCode);
    }

    [Fact]
    public async Task SelectTenant_ForeignOrInactiveTenant_IsForbidden()
    {
        var mine = await factory.CreateTenantAsync();
        var foreign = await factory.CreateTenantAsync();
        var account = await factory.CreateAccountAsync(mine);
        await factory.CreateAccountAsync(foreign); // otra cuenta
        var inactiveTenant = await factory.CreateTenantAsync();
        await factory.CreateAccountAsync(inactiveTenant, existingAccountId: account.AccountId, email: account.Email, membershipActive: false);
        using var client = factory.CreateClient();
        var token = (await factory.LoginAsync(account, client)).AccessToken;

        foreach (var tenant in new[] { foreign, inactiveTenant, Guid.NewGuid() })
        {
            var response = await AuthApi.PostAsync(client, "/api/auth/select-tenant", new { tenant_id = tenant }, token);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }

        Assert.Equal(HttpStatusCode.BadRequest, (await AuthApi.PostAsync(client, "/api/auth/select-tenant", new { }, token)).StatusCode);
    }

    [Fact]
    public async Task MeAndTenants_ListOnlyTheAuthenticatedAccountsEligibleMemberships()
    {
        var tenant = await factory.CreateTenantAsync();
        var suspended = await factory.CreateTenantAsync("suspended");
        var account = await factory.CreateAccountAsync(tenant, "admin");
        await factory.CreateAccountAsync(suspended, existingAccountId: account.AccountId, email: account.Email);
        using var client = factory.CreateClient();
        var token = (await factory.LoginAsync(account, client)).AccessToken;

        using var me = await AuthApi.ReadAsync(await AuthApi.GetAsync(client, "/api/auth/me", token));
        Assert.Equal(account.Email, me.RootElement.GetProperty("account").GetProperty("email").GetString());
        Assert.Equal("admin", me.RootElement.GetProperty("tenant").GetProperty("role").GetString());

        using var tenants = await AuthApi.ReadAsync(await AuthApi.GetAsync(client, "/api/auth/tenants", token));
        var list = tenants.RootElement.EnumerateArray().ToList();
        Assert.Single(list);
        Assert.Equal(tenant, list[0].GetProperty("tenant_id").GetGuid());
    }

    [Fact]
    public async Task Login_WithMissingOrShortSigningKey_FailsClosedWith503()
    {
        var account = await factory.CreateAccountAsync(Sandbox);
        foreach (var key in new[] { "", "demasiado-corta" })
        {
            await using var host = factory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Auth:Jwt:SigningKey"] = key })));
            using var client = host.CreateClient();

            var response = await AuthApi.PostAsync(client, "/api/auth/login", new { identifier = account.Email, password = account.Password });

            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.DoesNotContain("access_token", await response.Content.ReadAsStringAsync());
            // Un token firmado con la clave de pruebas no se acepta sin clave de servidor válida.
            var token = AuthApi.Token(account.AccountId, Guid.NewGuid());
            Assert.NotEqual(HttpStatusCode.OK, (await AuthApi.GetAsync(client, "/api/auth/me", token)).StatusCode);
        }
    }

    [Fact]
    public async Task AuthRoutes_RejectOversizedBodies()
    {
        using var client = factory.CreateClient();
        var huge = new string('a', 40_000);

        var response = await AuthApi.PostAsync(client, "/api/auth/login", new { identifier = "a@example.test", password = huge });

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact]
    public async Task Login_DoesNotLogCredentials()
    {
        var account = await factory.CreateAccountAsync(Sandbox);
        var logs = new CapturingLoggerProvider();
        await using var host = factory.WithWebHostBuilder(builder => builder.ConfigureLogging(logging =>
        {
            logging.SetMinimumLevel(LogLevel.Trace);
            logging.AddProvider(logs);
        }));
        using var client = host.CreateClient();

        var response = await AuthApi.PostAsync(client, "/api/auth/login", new { identifier = account.Email, password = account.Password });
        var tokens = await AuthApi.ReadAsync(response);
        await AuthApi.PostAsync(client, "/api/auth/login", new { identifier = account.Email, password = "equivocada-larga-1234" });

        var text = string.Join('\n', logs.Messages);
        Assert.DoesNotContain(account.Password, text);
        Assert.DoesNotContain(tokens.RootElement.GetProperty("access_token").GetString()!, text);
        Assert.DoesNotContain(tokens.RootElement.GetProperty("refresh_token").GetString()!, text);
        Assert.DoesNotContain(CustomWebApplicationFactory.SigningKey, text);
    }
}
