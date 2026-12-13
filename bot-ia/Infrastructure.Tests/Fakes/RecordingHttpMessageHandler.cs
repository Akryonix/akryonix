using System.Net;
using System.Text;

namespace Akryonix.BotIa.Infrastructure.Tests.Fakes;

/// <summary>Intercepta una llamada HTTP y devuelve una respuesta JSON configurada.</summary>
public sealed class RecordingHttpMessageHandler(
    string responseJson,
    HttpStatusCode statusCode = HttpStatusCode.OK) : HttpMessageHandler
{
    public Uri? RequestUri { get; private set; }

    public string? ApiKey { get; private set; }

    public string? RequestBody { get; private set; }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        RequestUri = request.RequestUri;
        if (request.Headers.TryGetValues("x-goog-api-key", out var apiKeys))
        {
            ApiKey = apiKeys.Single();
        }
        RequestBody = await request.Content!.ReadAsStringAsync(cancellationToken);

        return new HttpResponseMessage(statusCode)
        {
            Content = new StringContent(responseJson, Encoding.UTF8, "application/json"),
        };
    }
}
