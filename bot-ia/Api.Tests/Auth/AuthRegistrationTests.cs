using System.Net;
using Akryonix.BotIa.Api.Auth;
using Akryonix.BotIa.Api.Tests.Auth;
using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Auth;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Akryonix.BotIa.Api.Tests;

/// <summary>Registro (deshabilitado por defecto), verificación de correo y recuperación de contraseña.</summary>
public class AuthRegistrationTests(CustomWebApplicationFactory factory) : IClassFixture<CustomWebApplicationFactory>
{
    private static string NewEmail() => $"registro-{Guid.NewGuid():N}@example.test";

    private static object Registration(string email, string? password = null, string business = "Prueba registro Tienda") => new
    {
        first_name = "Ana",
        last_name = "Pérez",
        business_name = business,
        email,
        phone = "+593999111222",
        country = "EC",
        password = password ?? CustomWebApplicationFactory.TestPassword,
    };

    private async Task<WebApplicationFactory<Program>> EnabledHostAsync(Action<Dictionary<string, string?>>? adjust = null)
    {
        var planId = await CustomWebApplicationFactory.AnyPlanIdAsync();
        var values = new Dictionary<string, string?>
        {
            ["Auth:Registration:Enabled"] = "true",
            ["Auth:Registration:PlanId"] = planId.ToString(),
            ["Auth:Registration:SubscriptionStatus"] = "active",
            ["Auth:Registration:PeriodDays"] = "30",
        };
        adjust?.Invoke(values);
        return factory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, configuration) =>
            configuration.AddInMemoryCollection(values)));
    }

    private static Task<long> CountAccountsAsync(string email) =>
        ApiAdminDatabase.ScalarAsync<long>("SELECT count(*) FROM auth_accounts WHERE email_normalized = @e", ("e", email))!;

    [Fact]
    public async Task Register_ByDefault_IsDisabledAndCreatesNothing()
    {
        using var client = factory.CreateClient();
        var email = NewEmail();
        factory.TrackRegistration(email);

        var response = await AuthApi.PostAsync(client, "/api/auth/register", Registration(email));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0, await CountAccountsAsync(email));
        Assert.Equal(0, factory.Emails.Count(email));
    }

    [Fact]
    public async Task Register_WhenEnabled_ProvisionsAtomicallyAndRequiresVerificationBeforeLogin()
    {
        await using var host = await EnabledHostAsync();
        using var client = host.CreateClient();
        var email = NewEmail();
        factory.TrackRegistration(email);

        var response = await AuthApi.PostAsync(client, "/api/auth/register", Registration(email));

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var raw = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("access_token", raw);
        Assert.DoesNotContain("refresh_token", raw);
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString());

        Assert.Equal(1, await CountAccountsAsync(email));
        Assert.Equal("owner", await ApiAdminDatabase.ScalarAsync<string>(
            "SELECT u.role FROM users u JOIN auth_accounts a ON a.id = u.account_id WHERE a.email_normalized = @e", ("e", email)));
        Assert.Equal("active", await ApiAdminDatabase.ScalarAsync<string>(
            "SELECT s.status FROM subscriptions s JOIN users u ON u.tenant_id = s.tenant_id JOIN auth_accounts a ON a.id = u.account_id WHERE a.email_normalized = @e", ("e", email)));
        Assert.Equal(0, await ApiAdminDatabase.ScalarAsync<long>(
            "SELECT count(*) FROM auth_sessions s JOIN auth_accounts a ON a.id = s.account_id WHERE a.email_normalized = @e", ("e", email)));

        // Sin verificar no hay sesión del panel.
        var early = await AuthApi.PostAsync(client, "/api/auth/login", new { identifier = email, password = CustomWebApplicationFactory.TestPassword });
        Assert.Equal(HttpStatusCode.Forbidden, early.StatusCode);

        var message = factory.Emails.Last(email, AccountTokenPurpose.VerifyEmail)!;
        Assert.InRange((message.ExpiresAt - DateTimeOffset.UtcNow).TotalHours, 23.9, 24.01);
        var verify = await AuthApi.PostAsync(client, "/api/auth/verify-email", new { token = message.Token });
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);
        Assert.DoesNotContain("access_token", await verify.Content.ReadAsStringAsync());

        var login = await AuthApi.PostAsync(client, "/api/auth/login", new { identifier = email, password = CustomWebApplicationFactory.TestPassword });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        using var body = await AuthApi.ReadAsync(login);
        Assert.Equal("owner", body.RootElement.GetProperty("tenant").GetProperty("role").GetString());
    }

    [Fact]
    public async Task Register_IgnoresRoleVerificationAndPlanSuppliedByTheCaller()
    {
        await using var host = await EnabledHostAsync();
        using var client = host.CreateClient();
        var email = NewEmail();
        factory.TrackRegistration(email);

        var response = await AuthApi.PostAsync(client, "/api/auth/register", new
        {
            first_name = "Eva", last_name = "Ruiz", business_name = "Prueba registro Inyección", email,
            password = CustomWebApplicationFactory.TestPassword,
            role = "admin", email_verified = true, email_verified_at = DateTimeOffset.UtcNow, status = "disabled",
            plan_id = Guid.NewGuid(), permissions = new[] { "all" }, tenant_id = CustomWebApplicationFactory.SandboxTenantId,
        });

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal("owner", await ApiAdminDatabase.ScalarAsync<string>(
            "SELECT u.role FROM users u JOIN auth_accounts a ON a.id = u.account_id WHERE a.email_normalized = @e", ("e", email)));
        Assert.Null(await ApiAdminDatabase.ScalarAsync<DateTime?>(
            "SELECT email_verified_at FROM auth_accounts WHERE email_normalized = @e", ("e", email)));
        Assert.Equal("active", await ApiAdminDatabase.ScalarAsync<string>(
            "SELECT status FROM auth_accounts WHERE email_normalized = @e", ("e", email)));
        Assert.NotEqual(CustomWebApplicationFactory.SandboxTenantId, await ApiAdminDatabase.ScalarAsync<Guid>(
            "SELECT u.tenant_id FROM users u JOIN auth_accounts a ON a.id = u.account_id WHERE a.email_normalized = @e", ("e", email)));
    }

    [Fact]
    public async Task Register_DuplicateEmail_IsIndistinguishableAndCreatesNoSecondAccount()
    {
        await using var host = await EnabledHostAsync();
        using var client = host.CreateClient();
        var email = NewEmail();
        factory.TrackRegistration(email);

        var first = await AuthApi.PostAsync(client, "/api/auth/register", Registration(email));
        var second = await AuthApi.PostAsync(client, "/api/auth/register", Registration(email.ToUpperInvariant(), business: "Prueba registro Otra"));

        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        Assert.Equal(first.StatusCode, second.StatusCode);
        Assert.Equal(await first.Content.ReadAsStringAsync(), await second.Content.ReadAsStringAsync());
        Assert.Equal(1, await CountAccountsAsync(email));
        Assert.Equal(1, factory.Emails.Count(email));
        Assert.Equal(1, await ApiAdminDatabase.ScalarAsync<long>(
            "SELECT count(*) FROM users u JOIN auth_accounts a ON a.id = u.account_id WHERE a.email_normalized = @e", ("e", email)));
    }

    [Fact]
    public async Task Register_ConcurrentDuplicateEmails_CreateExactlyOneAccountAndBusiness()
    {
        await using var host = await EnabledHostAsync();
        using var client = host.CreateClient();
        var email = NewEmail();
        factory.TrackRegistration(email);

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(index =>
            AuthApi.PostAsync(client, "/api/auth/register", Registration(email, business: $"Prueba registro Concurrente {index}"))));

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.Accepted, response.StatusCode));
        Assert.Equal(1, await CountAccountsAsync(email));
        Assert.Equal(1, await ApiAdminDatabase.ScalarAsync<long>(
            "SELECT count(*) FROM tenants WHERE name LIKE 'Prueba registro Concurrente %' AND id IN (SELECT u.tenant_id FROM users u JOIN auth_accounts a ON a.id = u.account_id WHERE a.email_normalized = @e)", ("e", email)));
        Assert.Equal(1, factory.Emails.Count(email));
    }

    [Theory]
    [InlineData("corta-14-chars")]
    [InlineData("")]
    public async Task Register_ShortPassword_Returns400AndCreatesNothing(string password)
    {
        await using var host = await EnabledHostAsync();
        using var client = host.CreateClient();
        var email = NewEmail();
        factory.TrackRegistration(email);

        var response = await AuthApi.PostAsync(client, "/api/auth/register", Registration(email, password));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        if (password.Length > 0)
        {
            Assert.DoesNotContain(password, await response.Content.ReadAsStringAsync());
        }

        Assert.Equal(0, await CountAccountsAsync(email));
    }

    [Fact]
    public async Task Register_InvalidEmailOrMissingBusiness_Returns400()
    {
        await using var host = await EnabledHostAsync();
        using var client = host.CreateClient();

        Assert.Equal(HttpStatusCode.BadRequest, (await AuthApi.PostAsync(client, "/api/auth/register", Registration("no-es-correo"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await AuthApi.PostAsync(client, "/api/auth/register", Registration("+593999111222"))).StatusCode);
        var email = NewEmail();
        factory.TrackRegistration(email);
        Assert.Equal(HttpStatusCode.BadRequest, (await AuthApi.PostAsync(client, "/api/auth/register", Registration(email, business: " "))).StatusCode);
        Assert.Equal(0, await CountAccountsAsync(email));
    }

    [Fact]
    public async Task Register_LongPasswordsWithoutCompositionRules_AreAccepted()
    {
        await using var host = await EnabledHostAsync();
        using var client = host.CreateClient();
        var email = NewEmail();
        factory.TrackRegistration(email);
        var password = new string('a', 15);

        Assert.Equal(HttpStatusCode.Accepted, (await AuthApi.PostAsync(client, "/api/auth/register", Registration(email, password))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await AuthApi.PostAsync(client, "/api/auth/register", Registration(NewEmail(), new string('a', 257)))).StatusCode);
    }

    [Fact]
    public async Task Register_WithoutPlanConfiguration_FailsClosedWith503()
    {
        await using var host = await EnabledHostAsync(values => values.Remove("Auth:Registration:PlanId"));
        using var client = host.CreateClient();
        var email = NewEmail();
        factory.TrackRegistration(email);

        var response = await AuthApi.PostAsync(client, "/api/auth/register", Registration(email));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(0, await CountAccountsAsync(email));
    }

    [Fact]
    public async Task Register_TrialWithoutTrialDays_FailsClosedWith503()
    {
        await using var host = await EnabledHostAsync(values => values["Auth:Registration:SubscriptionStatus"] = "trialing");
        using var client = host.CreateClient();
        var email = NewEmail();
        factory.TrackRegistration(email);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await AuthApi.PostAsync(client, "/api/auth/register", Registration(email))).StatusCode);
        Assert.Equal(0, await CountAccountsAsync(email));
    }

    [Fact]
    public async Task Register_UnknownPlan_RollsBackEverything()
    {
        await using var host = await EnabledHostAsync(values => values["Auth:Registration:PlanId"] = Guid.NewGuid().ToString());
        using var client = host.CreateClient();
        var email = NewEmail();
        factory.TrackRegistration(email);

        var response = await AuthApi.PostAsync(client, "/api/auth/register", Registration(email, business: "Prueba registro Huérfano"));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(0, await CountAccountsAsync(email));
        Assert.Equal(0, await ApiAdminDatabase.ScalarAsync<long>("SELECT count(*) FROM tenants WHERE name = 'Prueba registro Huérfano'"));
    }

    [Fact]
    public async Task EmailDependentFlows_WithoutAProvider_FailClosedWith503AndCreateNothing()
    {
        var planId = await CustomWebApplicationFactory.AnyPlanIdAsync();
        await using var host = factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Auth:Registration:Enabled"] = "true",
                ["Auth:Registration:PlanId"] = planId.ToString(),
                ["Auth:Registration:SubscriptionStatus"] = "active",
                ["Auth:Registration:PeriodDays"] = "30",
            }));
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IAuthEmailSender>();
                services.AddSingleton<IAuthEmailSender, UnconfiguredAuthEmailSender>();
            });
        });
        using var client = host.CreateClient();
        var email = NewEmail();
        factory.TrackRegistration(email);
        var existing = await factory.CreateAccountAsync(CustomWebApplicationFactory.SandboxTenantId, verified: false);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await AuthApi.PostAsync(client, "/api/auth/register", Registration(email))).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await AuthApi.PostAsync(client, "/api/auth/resend-verification", new { email = existing.Email })).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await AuthApi.PostAsync(client, "/api/auth/forgot-password", new { email = existing.Email })).StatusCode);
        Assert.Equal(0, await CountAccountsAsync(email));
        Assert.Equal(0, await ApiAdminDatabase.ScalarAsync<long>(
            "SELECT count(*) FROM auth_account_tokens WHERE account_id = @id", ("id", existing.AccountId)));
    }

    // ---------- Verificación de correo ----------

    [Fact]
    public async Task VerifyEmail_TokenIsSingleUseAndExpires()
    {
        var account = await factory.CreateAccountAsync(CustomWebApplicationFactory.SandboxTenantId, verified: false);
        using var client = factory.CreateClient();

        await AuthApi.PostAsync(client, "/api/auth/resend-verification", new { email = account.Email });
        var token = factory.Emails.Last(account.Email, AccountTokenPurpose.VerifyEmail)!.Token;

        // Solo el hash se almacena.
        Assert.Equal(0, await ApiAdminDatabase.ScalarAsync<long>("SELECT count(*) FROM auth_account_tokens WHERE token_hash = @t", ("t", token)));

        // Vencimiento: se retrocede la emisión 25 horas.
        await ApiAdminDatabase.ExecuteAsync(
            "UPDATE auth_account_tokens SET created_at = created_at - INTERVAL '25 hours', expires_at = expires_at - INTERVAL '25 hours' WHERE account_id = @id",
            ("id", account.AccountId));
        Assert.Equal(HttpStatusCode.BadRequest, (await AuthApi.PostAsync(client, "/api/auth/verify-email", new { token })).StatusCode);

        // Un reenvío posterior emite un token nuevo y sustituye al vencido.
        await AuthApi.PostAsync(client, "/api/auth/resend-verification", new { email = account.Email });
        var fresh = factory.Emails.Last(account.Email, AccountTokenPurpose.VerifyEmail)!.Token;
        Assert.NotEqual(token, fresh);
        Assert.Equal(HttpStatusCode.OK, (await AuthApi.PostAsync(client, "/api/auth/verify-email", new { token = fresh })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await AuthApi.PostAsync(client, "/api/auth/verify-email", new { token = fresh })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await AuthApi.PostAsync(client, "/api/auth/verify-email", new { token = "no-existe" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await AuthApi.PostAsync(client, "/api/auth/verify-email", new { })).StatusCode);
    }

    [Fact]
    public async Task VerifyEmail_ConcurrentConsumers_OnlyOneSucceeds()
    {
        var account = await factory.CreateAccountAsync(CustomWebApplicationFactory.SandboxTenantId, verified: false);
        using var client = factory.CreateClient();
        await AuthApi.PostAsync(client, "/api/auth/resend-verification", new { email = account.Email });
        var token = factory.Emails.Last(account.Email, AccountTokenPurpose.VerifyEmail)!.Token;

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => AuthApi.PostAsync(client, "/api/auth/verify-email", new { token })));

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
    }

    [Fact]
    public async Task ResendVerification_DoesNotRevealAccountsAndIsThrottled()
    {
        var unverified = await factory.CreateAccountAsync(CustomWebApplicationFactory.SandboxTenantId, verified: false);
        var verified = await factory.CreateAccountAsync(CustomWebApplicationFactory.SandboxTenantId);
        using var client = factory.CreateClient();

        var known = await AuthApi.PostAsync(client, "/api/auth/resend-verification", new { email = unverified.Email });
        var unknown = await AuthApi.PostAsync(client, "/api/auth/resend-verification", new { email = "nadie@example.test" });
        var already = await AuthApi.PostAsync(client, "/api/auth/resend-verification", new { email = verified.Email });

        Assert.Equal(HttpStatusCode.Accepted, known.StatusCode);
        Assert.Equal(await known.Content.ReadAsStringAsync(), await unknown.Content.ReadAsStringAsync());
        Assert.Equal(await known.Content.ReadAsStringAsync(), await already.Content.ReadAsStringAsync());
        Assert.Equal(1, factory.Emails.Count(unverified.Email));
        Assert.Equal(0, factory.Emails.Count("nadie@example.test"));
        Assert.Equal(0, factory.Emails.Count(verified.Email));

        // Dentro del intervalo mínimo no se emiten más correos (limita abuso y bombardeo).
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(HttpStatusCode.Accepted, (await AuthApi.PostAsync(client, "/api/auth/resend-verification", new { email = unverified.Email })).StatusCode);
        }

        Assert.Equal(1, factory.Emails.Count(unverified.Email));
        Assert.Equal(HttpStatusCode.BadRequest, (await AuthApi.PostAsync(client, "/api/auth/resend-verification", new { email = "no-es-correo" })).StatusCode);
    }

    // ---------- Recuperación de contraseña ----------

    [Fact]
    public async Task ForgotPassword_UnknownAndKnownAccounts_GetIdenticalResponses()
    {
        var account = await factory.CreateAccountAsync(CustomWebApplicationFactory.SandboxTenantId);
        using var client = factory.CreateClient();

        var known = await AuthApi.PostAsync(client, "/api/auth/forgot-password", new { email = account.Email });
        var unknown = await AuthApi.PostAsync(client, "/api/auth/forgot-password", new { email = "fantasma@example.test" });

        Assert.Equal(HttpStatusCode.Accepted, known.StatusCode);
        Assert.Equal(known.StatusCode, unknown.StatusCode);
        Assert.Equal(await known.Content.ReadAsStringAsync(), await unknown.Content.ReadAsStringAsync());
        var message = factory.Emails.Last(account.Email, AccountTokenPurpose.ResetPassword)!;
        Assert.InRange((message.ExpiresAt - DateTimeOffset.UtcNow).TotalMinutes, 29, 30.01);
        Assert.Equal(0, factory.Emails.Count("fantasma@example.test"));
        // El token nunca viaja en la respuesta.
        Assert.DoesNotContain(message.Token, await known.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ResetPassword_ChangesThePasswordRevokesAllSessionsAndDoesNotLogIn()
    {
        var tenant = await factory.CreateTenantAsync();
        var account = await factory.CreateAccountAsync(tenant);
        using var client = factory.CreateClient();
        var one = await factory.LoginAsync(account, client);
        var two = await factory.LoginAsync(account, client);
        await AuthApi.PostAsync(client, "/api/auth/forgot-password", new { email = account.Email });
        var token = factory.Emails.Last(account.Email, AccountTokenPurpose.ResetPassword)!.Token;
        const string newPassword = "una-contraseña-nueva-bien-larga";

        // Contraseña nueva demasiado corta: 400 y el token NO se consume.
        Assert.Equal(HttpStatusCode.BadRequest, (await AuthApi.PostAsync(client, "/api/auth/reset-password", new { token, password = "corta" })).StatusCode);

        var reset = await AuthApi.PostAsync(client, "/api/auth/reset-password", new { token, password = newPassword });

        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        var raw = await reset.Content.ReadAsStringAsync();
        Assert.DoesNotContain("access_token", raw);
        Assert.DoesNotContain("refresh_token", raw);
        Assert.Equal(HttpStatusCode.Unauthorized, (await AuthApi.GetAsync(client, "/api/auth/me", one.AccessToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await AuthApi.GetAsync(client, "/api/auth/me", two.AccessToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await AuthApi.PostAsync(client, "/api/auth/refresh", new { refresh_token = one.RefreshToken })).StatusCode);
        Assert.Equal(0, await ApiAdminDatabase.ScalarAsync<long>(
            "SELECT count(*) FROM auth_sessions WHERE account_id = @id AND revoked_at IS NULL", ("id", account.AccountId)));

        Assert.Equal(HttpStatusCode.Unauthorized, (await AuthApi.PostAsync(client, "/api/auth/login", new { identifier = account.Email, password = account.Password })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await AuthApi.PostAsync(client, "/api/auth/login", new { identifier = account.Email, password = newPassword })).StatusCode);
        // Un solo uso.
        Assert.Equal(HttpStatusCode.BadRequest, (await AuthApi.PostAsync(client, "/api/auth/reset-password", new { token, password = "otra-contraseña-nueva-larga" })).StatusCode);
    }

    [Fact]
    public async Task ResetPassword_ExpiredOrSupersededTokens_AreRejected()
    {
        var account = await factory.CreateAccountAsync(CustomWebApplicationFactory.SandboxTenantId);
        using var client = factory.CreateClient();
        await AuthApi.PostAsync(client, "/api/auth/forgot-password", new { email = account.Email });
        var first = factory.Emails.Last(account.Email, AccountTokenPurpose.ResetPassword)!.Token;

        // Un segundo pedido (pasado el intervalo mínimo) sustituye al primero.
        await ApiAdminDatabase.ExecuteAsync(
            "UPDATE auth_account_tokens SET created_at = created_at - INTERVAL '2 minutes' WHERE account_id = @id", ("id", account.AccountId));
        await AuthApi.PostAsync(client, "/api/auth/forgot-password", new { email = account.Email });
        var second = factory.Emails.Last(account.Email, AccountTokenPurpose.ResetPassword)!.Token;
        Assert.NotEqual(first, second);
        const string newPassword = "contraseña-que-no-debe-aplicarse-1";
        Assert.Equal(HttpStatusCode.BadRequest, (await AuthApi.PostAsync(client, "/api/auth/reset-password", new { token = first, password = newPassword })).StatusCode);

        // Vencido a los 31 minutos.
        await ApiAdminDatabase.ExecuteAsync(
            "UPDATE auth_account_tokens SET created_at = created_at - INTERVAL '31 minutes', expires_at = expires_at - INTERVAL '31 minutes' WHERE account_id = @id AND superseded_at IS NULL",
            ("id", account.AccountId));
        Assert.Equal(HttpStatusCode.BadRequest, (await AuthApi.PostAsync(client, "/api/auth/reset-password", new { token = second, password = newPassword })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await AuthApi.PostAsync(client, "/api/auth/login", new { identifier = account.Email, password = account.Password })).StatusCode);
    }

    [Fact]
    public async Task ForgotPassword_IsThrottledPerAccount_AndRejectsMalformedEmails()
    {
        var account = await factory.CreateAccountAsync(CustomWebApplicationFactory.SandboxTenantId);
        using var client = factory.CreateClient();

        for (var i = 0; i < 4; i++)
        {
            Assert.Equal(HttpStatusCode.Accepted, (await AuthApi.PostAsync(client, "/api/auth/forgot-password", new { email = account.Email })).StatusCode);
        }

        Assert.Equal(1, factory.Emails.Count(account.Email));
        Assert.Equal(HttpStatusCode.BadRequest, (await AuthApi.PostAsync(client, "/api/auth/forgot-password", new { email = "tel:+593" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await AuthApi.PostAsync(client, "/api/auth/forgot-password", new { })).StatusCode);
    }

    [Fact]
    public async Task ForgotPassword_DisabledAccount_ReceivesNothingButSameResponse()
    {
        var account = await factory.CreateAccountAsync(CustomWebApplicationFactory.SandboxTenantId, accountActive: false);
        using var client = factory.CreateClient();

        var response = await AuthApi.PostAsync(client, "/api/auth/forgot-password", new { email = account.Email });

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal(0, factory.Emails.Count(account.Email));
    }
}
