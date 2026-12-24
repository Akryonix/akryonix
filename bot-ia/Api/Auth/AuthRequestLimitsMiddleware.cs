using Akryonix.BotIa.Api.Contracts;
using Microsoft.AspNetCore.Http.Features;

namespace Akryonix.BotIa.Api.Auth;

/// <summary>
/// Para <c>/api/auth</c>: acota el tamaño del cuerpo y marca las respuestas como no almacenables en caché
/// (contienen tokens o datos de sesión).
/// </summary>
public sealed class AuthRequestLimitsMiddleware(RequestDelegate next)
{
    public const long MaxBodyBytes = 16 * 1024;

    public async Task InvokeAsync(HttpContext context)
    {
        if (!context.Request.Path.StartsWithSegments("/api/auth"))
        {
            await next(context);
            return;
        }

        context.Response.OnStarting(() =>
        {
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers.Pragma = "no-cache";
            return Task.CompletedTask;
        });

        if (context.Request.ContentLength > MaxBodyBytes)
        {
            context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            await context.Response.WriteAsJsonAsync(new ApiError("La solicitud es demasiado grande."));
            return;
        }

        var feature = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (feature is { IsReadOnly: false })
        {
            feature.MaxRequestBodySize = MaxBodyBytes;
        }

        await next(context);
    }
}
