using System.Security.Cryptography;
using System.Text;
using Akryonix.BotIa.Api.Contracts;

namespace Akryonix.BotIa.Api.Auth;

/// <summary>
/// OBSOLETO desde <c>ACR-INT-B2.2</c>: ya no se registra en la canalización y no autoriza ninguna ruta. Se conserva
/// únicamente porque eliminar archivos requiere confirmación humana; no debe reactivarse como respaldo.
/// </summary>
public sealed class ApiKeyMiddleware(RequestDelegate next, IConfiguration configuration)
{
    public const string HeaderName = "X-Api-Key";

    /// <summary>Valida la clave para las rutas de la API.</summary>
    public async Task InvokeAsync(HttpContext context)
    {
        if (!context.Request.Path.StartsWithSegments("/api"))
        {
            await next(context);
            return;
        }

        var configuredKey = configuration["Api:ApiKey"];
        if (string.IsNullOrWhiteSpace(configuredKey))
        {
            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            await context.Response.WriteAsJsonAsync(
                new ApiError("La clave provisional de la API no está configurada."));
            return;
        }

        var receivedKey = context.Request.Headers[HeaderName].ToString();
        if (!Matches(configuredKey, receivedKey))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            await context.Response.WriteAsJsonAsync(new ApiError("La API key es inválida o no fue enviada."));
            return;
        }

        await next(context);
    }

    private static bool Matches(string expected, string received)
    {
        var expectedBytes = Encoding.UTF8.GetBytes(expected);
        var receivedBytes = Encoding.UTF8.GetBytes(received);
        return expectedBytes.Length == receivedBytes.Length &&
               CryptographicOperations.FixedTimeEquals(expectedBytes, receivedBytes);
    }
}
