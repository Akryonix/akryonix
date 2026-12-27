using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Akryonix.BotIa.Api.Tests.Auth;
using Akryonix.BotIa.Api.Tests.Fakes;
using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Akryonix.BotIa.Api.Tests;

/// <summary>
/// Hospeda la API con la base local de pruebas, una clave de firma JWT de pruebas, límites de tasa holgados y un
/// remitente de correo falso. Crea cuentas de prueba (con acceso administrativo solo local) y las elimina al terminar.
/// </summary>
public class CustomWebApplicationFactory : WebApplicationFactory<Program>
{
    /// <summary>Clave global provisional (ya no autoriza nada): se usa para probar que no puentea la autorización.</summary>
    public const string ApiKey = "integration-test-api-key";

    public const string TestPassword = "contraseña-de-prueba-larga-123";

    public const string SigningKey = "clave-de-firma-solo-para-pruebas-0123456789abcdef-0123456789abcdef-xyz";

    private const string DefaultConnectionString =
        "Host=localhost;Port=5433;Database=akryonix;Username=akryonix_api;Password=akryonix_api_dev";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    private readonly ConcurrentBag<Guid> memberships = [];
    private readonly ConcurrentBag<Guid> accounts = [];
    private readonly ConcurrentBag<Guid> tenants = [];
    private readonly ConcurrentBag<string> registeredEmails = [];
    private readonly ConcurrentBag<string> googleChallengeHashes = [];
    private readonly ConcurrentDictionary<Guid, Lazy<Task<AuthenticationHeaderValue>>> owners = new();

    /// <summary>Remitente falso compartido por todos los hosts derivados de esta fábrica.</summary>
    public FakeAuthEmailSender Emails { get; } = new();

    /// <summary>Validador de Google falso compartido por los hosts derivados.</summary>
    public FakeGoogleIdTokenValidator Google { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Api:ApiKey"] = ApiKey,
                ["Auth:Jwt:SigningKey"] = SigningKey,
                ["Auth:RateLimits:Login"] = "10000",
                ["Auth:RateLimits:Register"] = "10000",
                ["Auth:RateLimits:Verify"] = "10000",
                ["Auth:RateLimits:Recovery"] = "10000",
                ["Auth:RateLimits:Refresh"] = "10000",
                ["ConnectionStrings:Akryonix"] =
                    Environment.GetEnvironmentVariable("AKRYONIX_TEST_DB") ?? DefaultConnectionString,
            });
        });

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IAuthEmailSender>();
            services.AddSingleton<IAuthEmailSender>(Emails);
            services.RemoveAll<IGoogleIdTokenValidator>();
            services.AddSingleton<IGoogleIdTokenValidator>(Google);
        });
    }

    /// <summary>Cliente autenticado como owner del negocio sandbox (cuenta de prueba, JWT real).</summary>
    public HttpClient CreateAuthenticatedClient() => CreateOwnerClient(SandboxTenantId);

    public static readonly Guid SandboxTenantId = Guid.Parse("00000000-0000-4000-a100-000000000001");

    public HttpClient CreateOwnerClient(Guid tenantId)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = OwnerAuthorization(tenantId);
        return client;
    }

    /// <summary>Encabezado Bearer de un owner de prueba del negocio (se crea e inicia sesión una vez por negocio).</summary>
    public AuthenticationHeaderValue OwnerAuthorization(Guid tenantId) =>
        owners.GetOrAdd(tenantId, id => new Lazy<Task<AuthenticationHeaderValue>>(async () =>
        {
            var account = await CreateAccountAsync(id, "owner");
            var login = await LoginAsync(account);
            return new AuthenticationHeaderValue("Bearer", login.AccessToken);
        })).Value.GetAwaiter().GetResult();

    /// <summary>Crea una cuenta global y su membresía en el negocio (SQL administrativo; solo para pruebas).</summary>
    public async Task<TestAccount> CreateAccountAsync(
        Guid tenantId,
        string role = "owner",
        bool verified = true,
        bool accountActive = true,
        bool membershipActive = true,
        string? email = null,
        string? password = null,
        Guid? existingAccountId = null)
    {
        email = (email ?? $"prueba-{Guid.NewGuid():N}@example.test").ToLowerInvariant();
        password ??= TestPassword;

        Guid accountId;
        if (existingAccountId is { } existing)
        {
            accountId = existing;
        }
        else
        {
            var hasher = Services.GetRequiredService<IAccountPasswordHasher>();
            var hash = (await hasher.HashAsync(password, CancellationToken.None)).Reveal();
            accountId = (await ApiAdminDatabase.ScalarAsync<Guid>(
                """
                INSERT INTO auth_accounts (email, password_hash, email_verified_at, status)
                VALUES (@email, @hash, CASE WHEN @verified THEN NOW() END, @status)
                RETURNING id
                """,
                ("email", email), ("hash", hash), ("verified", verified),
                ("status", accountActive ? "active" : "disabled")))!;
            accounts.Add(accountId);
        }

        var membershipId = (await ApiAdminDatabase.ScalarAsync<Guid>(
            """
            INSERT INTO users (tenant_id, account_id, email, full_name, role, is_active, email_verified)
            VALUES (@tenant, @account, @email, 'Persona de prueba', @role, @active, @verified)
            RETURNING id
            """,
            ("tenant", tenantId), ("account", accountId), ("email", email), ("role", role),
            ("active", membershipActive), ("verified", verified)))!;
        memberships.Add(membershipId);
        return new TestAccount(accountId, membershipId, tenantId, email, password);
    }

    /// <summary>Inicia sesión por el endpoint real y devuelve los tokens recibidos.</summary>
    public async Task<LoginTokens> LoginAsync(TestAccount account, HttpClient? client = null)
    {
        using var owned = client is null ? CreateClient() : null;
        var response = await (client ?? owned!).PostAsJsonAsync(
            "/api/auth/login", new { identifier = account.Email, password = account.Password }, Json);
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = document.RootElement;
        return new LoginTokens(
            root.GetProperty("access_token").GetString()!,
            root.GetProperty("refresh_token").GetString()!);
    }

    /// <summary>Crea un negocio desechable (solo pruebas), eliminado al terminar junto con sus datos.</summary>
    public async Task<Guid> CreateTenantAsync(string status = "active")
    {
        var id = Guid.NewGuid();
        await ApiAdminDatabase.ExecuteAsync(
            "INSERT INTO tenants (id, name, slug, status) VALUES (@id, @name, @slug, @status)",
            ("id", id), ("name", $"Prueba tenant {id:N}"), ("slug", $"prueba-{id:N}"), ("status", status));
        tenants.Add(id);
        return id;
    }

    /// <summary>Registra un correo creado por el endpoint de registro para limpiarlo al terminar.</summary>
    /// <summary>Registra el desafío de Google emitido a esta fábrica; solo su hash exacto se borrará al liberarla.</summary>
    public void TrackGoogleChallenge(string challengeId) =>
        googleChallengeHashes.Add(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(challengeId))).ToLowerInvariant());

    public void TrackRegistration(string email) => registeredEmails.Add(email.ToLowerInvariant());

    /// <summary>Identificador de un plan existente para pruebas de registro.</summary>
    public static Task<Guid> AnyPlanIdAsync() =>
        ApiAdminDatabase.ScalarAsync<Guid>("SELECT id FROM saas_plans ORDER BY created_at LIMIT 1");

    /// <summary>Borra un bot creado por una prueba dentro del tenant indicado.</summary>
    public Task DeleteBotAsync(Guid tenantId, Guid botId) =>
        DeleteAsync("DELETE FROM bot_configs WHERE tenant_id = @tenant_id AND id = @id", tenantId, botId);

    /// <summary>Borra un producto creado por una prueba dentro del tenant indicado.</summary>
    public Task DeleteProductAsync(Guid tenantId, Guid productId) =>
        DeleteAsync("DELETE FROM products WHERE tenant_id = @tenant_id AND id = @id", tenantId, productId);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            CleanupAsync().GetAwaiter().GetResult();
        }

        base.Dispose(disposing);
    }

    /// <summary>Elimina únicamente lo creado por esta fábrica: membresías, cuentas y negocios de registro de prueba.</summary>
    private async Task CleanupAsync()
    {
        // Solo los desafíos de Google que esta fábrica registró (hash exacto); nunca por filtros de tiempo o estado.
        var hashes = googleChallengeHashes.Distinct().ToArray();
        if (hashes.Length > 0)
        {
            await ApiAdminDatabase.ExecuteAsync(
                "DELETE FROM auth_google_challenges WHERE challenge_hash = ANY(@hashes)", ("hashes", hashes));
        }


        foreach (var email in registeredEmails)
        {
            // Negocios creados por el registro de prueba: solo los de cuentas con correo registrado por la prueba.
            await ApiAdminDatabase.ExecuteAsync(
                """
                DELETE FROM tenants WHERE id IN (
                    SELECT u.tenant_id FROM users u JOIN auth_accounts a ON a.id = u.account_id
                    WHERE a.email_normalized = @email AND u.role = 'owner' AND tenants.name LIKE 'Prueba registro %')
                """,
                ("email", email));
            await ApiAdminDatabase.ExecuteAsync("DELETE FROM auth_accounts WHERE email_normalized = @email", ("email", email));
        }

        foreach (var membership in memberships)
        {
            await ApiAdminDatabase.ExecuteAsync("DELETE FROM users WHERE id = @id", ("id", membership));
        }

        foreach (var tenant in tenants)
        {
            await ApiAdminDatabase.ExecuteAsync("DELETE FROM tenants WHERE id = @id", ("id", tenant));
        }

        foreach (var account in accounts)
        {
            await ApiAdminDatabase.ExecuteAsync("DELETE FROM auth_accounts WHERE id = @id", ("id", account));
        }
    }

    private static async Task DeleteAsync(string sql, Guid tenantId, Guid id)
    {
        var connectionString = Environment.GetEnvironmentVariable("AKRYONIX_TEST_DB") ?? DefaultConnectionString;
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        await using var scope = await TenantTransaction.BeginAsync(dataSource, tenantId, CancellationToken.None);
        await using var command = scope.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("id", id);
        await command.ExecuteNonQueryAsync();
        await scope.CommitAsync(CancellationToken.None);
    }
}

/// <summary>Tokens obtenidos al iniciar sesión.</summary>
public sealed record LoginTokens(string AccessToken, string RefreshToken);
