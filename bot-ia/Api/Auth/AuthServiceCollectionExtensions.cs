using Akryonix.BotIa.Api.Auth.Google;
using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Auth;
using Akryonix.BotIa.Infrastructure.Auth;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Akryonix.BotIa.Api.Auth;

/// <summary>Registro de servicios de autenticación y autorización multiempresa.</summary>
public static class AuthServiceCollectionExtensions
{
    /// <summary>
    /// Registra JWT Bearer (handler oficial), políticas de autorización por negocio, límites de tasa y los
    /// servicios de autenticación. No hay proveedor de correo por defecto: las funciones que lo requieren fallan cerradas.
    /// </summary>
    public static IServiceCollection AddAkryonixAuthentication(this IServiceCollection services)
    {
        services.AddHttpContextAccessor();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<AuthSettings>();
        services.AddSingleton<JwtTokenService>();
        services.AddSingleton<IAccountPasswordHasher, IdentityAccountPasswordHasher>();
        services.AddSingleton<IAuthEmailSender, UnconfiguredAuthEmailSender>();

        services.AddSingleton<IAuthAccountRepository>(provider =>
            new PostgresAuthAccountRepository(provider.GetRequiredService<NpgsqlDataSource>()));
        services.AddSingleton<IBusinessProvisioner>(provider =>
            new PostgresBusinessProvisioner(provider.GetRequiredService<NpgsqlDataSource>()));
        services.AddSingleton<IAuthSessionStore>(provider =>
            new PostgresAuthSessionStore(provider.GetRequiredService<NpgsqlDataSource>()));
        services.AddSingleton<IAccountTokenStore>(provider =>
            new PostgresAccountTokenStore(provider.GetRequiredService<NpgsqlDataSource>()));
        services.AddSingleton(new AuthenticationOptions());
        services.AddSingleton<AuthenticationService>();

        // Google Identity Services: verificación exclusiva en el backend; claves con caché y tiempos de espera acotados.
        services.AddSingleton<IGoogleIdentityStore>(provider =>
            new PostgresGoogleIdentityStore(provider.GetRequiredService<NpgsqlDataSource>()));
        services.AddHttpClient<IGoogleSigningKeyProvider, GoogleSigningKeyProvider>(client =>
            client.Timeout = TimeSpan.FromSeconds(5));
        services.AddSingleton<IGoogleIdTokenValidator, GoogleIdTokenValidator>();
        services.AddSingleton<GoogleAuthService>();

        services.AddSingleton<IConfigureOptions<JwtBearerOptions>, JwtBearerConfigurator>();
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();

        services.AddSingleton<IAuthorizationHandler, TenantOwnerHandler>();
        services.AddAuthorizationBuilder()
            .AddPolicy(TenantOwnerRequirement.AccountPolicyName, policy => policy
                .AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme)
                .RequireAuthenticatedUser())
            .AddPolicy(TenantOwnerRequirement.PolicyName, policy => policy
                .AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme)
                .RequireAuthenticatedUser()
                .AddRequirements(new TenantOwnerRequirement()));

        services.AddRateLimiter(AuthRateLimiting.Configure);
        return services;
    }
}
