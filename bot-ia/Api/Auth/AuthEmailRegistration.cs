using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Infrastructure.Auth;

namespace Akryonix.BotIa.Api.Auth;

internal static class AuthEmailRegistration
{
    internal const string ClientName = "AuthEmailResend";

    internal static void AddAuthEmail(this IServiceCollection services)
    {
        services.AddHttpClient(ClientName, client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                PooledConnectionLifetime = TimeSpan.FromMinutes(5)
            })
            .RemoveAllLoggers();

        services.AddSingleton<IAuthEmailSender>(provider =>
        {
            var config = provider.GetRequiredService<IConfiguration>().GetSection("Auth:Email");
            var options = ResendAuthEmailOptions.Create(config["Enabled"], config["Provider"], config["From"],
                config["VerificationUrl"], config["ResetPasswordUrl"], config["TimeoutSeconds"], config["Resend:ApiKey"]);
            return options is null
                ? new UnconfiguredAuthEmailSender()
                : new ResendAuthEmailSender(provider.GetRequiredService<IHttpClientFactory>().CreateClient(ClientName),
                    options, provider.GetRequiredService<ILogger<ResendAuthEmailSender>>());
        });
    }
}
