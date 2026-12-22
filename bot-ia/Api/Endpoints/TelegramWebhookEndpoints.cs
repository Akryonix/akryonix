using Akryonix.BotIa.Api.Contracts;
using Akryonix.BotIa.Api.Webhooks;
using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Webhooks;
using Microsoft.AspNetCore.Mvc;

namespace Akryonix.BotIa.Api.Endpoints;

/// <summary>Recepción de webhooks de Telegram (fuera de <c>/api</c>: usa su propio secreto por cuenta).</summary>
public static class TelegramWebhookEndpoints
{
    public static IEndpointRouteBuilder MapTelegramWebhookEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/webhooks/telegram/{externalAccountId}", ReceiveAsync);
        return app;
    }

    private static async Task<IResult> ReceiveAsync(
        string externalAccountId,
        HttpContext context,
        [FromServices] TelegramWebhookAuthenticator authenticator,
        [FromServices] ITelegramWebhookIngestor ingestor,
        [FromServices] ILogger<TelegramWebhookAuthenticator> logger,
        CancellationToken cancellationToken)
    {
        switch (authenticator.Authenticate(externalAccountId, context.Request.Headers))
        {
            case TelegramWebhookAuthResult.NotAvailable:
                return Results.NotFound();
            case TelegramWebhookAuthResult.Unauthorized:
                return Results.Json(
                    new ApiError("El secreto del webhook es inválido o no fue enviado."),
                    statusCode: StatusCodes.Status401Unauthorized);
        }

        if (context.Request.ContentLength > TelegramWebhookUpdate.MaxBodyBytes)
        {
            return TooLarge();
        }

        var body = await ReadBodyAsync(context.Request.Body, cancellationToken);
        if (body is null)
        {
            return TooLarge();
        }

        TelegramWebhookUpdate update;
        try
        {
            update = TelegramWebhookUpdate.Parse(body);
        }
        catch (WebhookValidationException exception)
        {
            return Results.BadRequest(new ApiError(exception.Message));
        }

        try
        {
            var outcome = await ingestor.IngestAsync(externalAccountId, update, cancellationToken);
            return outcome switch
            {
                WebhookIngestionOutcome.Accepted => Results.Ok(new WebhookAck("accepted")),
                WebhookIngestionOutcome.Duplicate => Results.Ok(new WebhookAck("duplicate")),
                WebhookIngestionOutcome.ChannelInactive => Results.Json(
                    new ApiError("El canal está inactivo."), statusCode: StatusCodes.Status403Forbidden),
                _ => Results.NotFound(),
            };
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Solo el tipo: ni el payload ni el mensaje de la excepción llegan a los logs ni a la respuesta.
            logger.LogError("No se pudo registrar el webhook de Telegram ({ExceptionType}).", exception.GetType().Name);
            return Results.Json(
                new ApiError("No se pudo registrar el webhook."),
                statusCode: StatusCodes.Status500InternalServerError);
        }
    }

    private static IResult TooLarge() =>
        Results.Json(
            new ApiError("El cuerpo del webhook supera el tamaño máximo permitido."),
            statusCode: StatusCodes.Status413PayloadTooLarge);

    /// <summary>Lee el cuerpo con tope; devuelve <c>null</c> si lo supera.</summary>
    private static async Task<byte[]?> ReadBodyAsync(Stream stream, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > TelegramWebhookUpdate.MaxBodyBytes)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    private sealed record WebhookAck(string Status);
}
