using Akryonix.BotIa.Core.Auth;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace Akryonix.BotIa.Api.Auth.Google;

/// <summary>
/// Obtiene las claves de firma de Google desde su documento OpenID Connect de descubrimiento (solo HTTPS) mediante
/// <see cref="ConfigurationManager{T}"/>: caché con renovación automática y refresco bajo demanda con intervalo
/// mínimo. El <see cref="HttpClient"/> tiene un tiempo de espera acotado. No se usa el endpoint <c>tokeninfo</c>.
/// </summary>
public sealed class GoogleSigningKeyProvider : IGoogleSigningKeyProvider
{
    public const string DiscoveryAddress = "https://accounts.google.com/.well-known/openid-configuration";

    private readonly ConfigurationManager<OpenIdConnectConfiguration> manager;

    public GoogleSigningKeyProvider(HttpClient httpClient, string discoveryAddress = DiscoveryAddress)
    {
        manager = new ConfigurationManager<OpenIdConnectConfiguration>(
            discoveryAddress,
            new OpenIdConnectConfigurationRetriever(),
            new HttpDocumentRetriever(httpClient) { RequireHttps = true })
        {
            AutomaticRefreshInterval = TimeSpan.FromHours(6),
            RefreshInterval = TimeSpan.FromMinutes(5),
        };
    }

    public async Task<IReadOnlyCollection<SecurityKey>> GetKeysAsync(CancellationToken cancellationToken)
    {
        try
        {
            var configuration = await manager.GetConfigurationAsync(cancellationToken);
            return configuration.SigningKeys.ToList();
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            throw new GoogleAuthUnavailableException("No se pudieron obtener las claves de firma de Google.", exception);
        }
    }

    public void RequestRefresh() => manager.RequestRefresh();
}
