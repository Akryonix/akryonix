using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Messages;

namespace Akryonix.BotIa.Infrastructure.Telegram;

/// <summary>
/// Transporte tipado sobre <c>sendMessage</c> de Telegram Bot API.
/// <para>
/// Valida estrictamente el sobre JSON de respuesta (<c>ok</c> y <c>result.message_id</c>).
/// Solo clasifica como reintentable un rechazo explícito de no entrega; ante timeouts, pérdidas
/// de conexión o respuestas ambiguas devuelve <see cref="OutboundDeliveryOutcome.Uncertain"/>.
/// Nunca expone tokens, URLs con credenciales, contenido ni mensajes crudos del proveedor.
/// </para>
/// </summary>
public sealed class TelegramOutboundTransport(HttpClient httpClient) : ITelegramOutboundTransport
{
    private const string BaseUrl = "https://api.telegram.org";

    public async Task<OutboundDeliveryResult> SendTextAsync(
        TelegramSendRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(httpClient);
        cancellationToken.ThrowIfCancellationRequested();

        var endpoint = $"{BaseUrl}/bot{request.BotToken}/sendMessage";
        HttpResponseMessage response;
        try
        {
            response = await httpClient.PostAsJsonAsync(
                endpoint,
                new { chat_id = request.ChatId, text = request.Text },
                cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return OutboundDeliveryResult.Ambiguous(OutboundDeliveryReason.TransportTimeout);
        }
        catch (HttpRequestException)
        {
            return OutboundDeliveryResult.Ambiguous(OutboundDeliveryReason.TransportError);
        }

        using (response)
        {
            string body;
            try
            {
                body = await response.Content.ReadAsStringAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                return OutboundDeliveryResult.Ambiguous(OutboundDeliveryReason.TransportTimeout);
            }
            catch (Exception)
            {
                return OutboundDeliveryResult.Ambiguous(
                    OutboundDeliveryReason.AmbiguousResponse,
                    (int)response.StatusCode);
            }

            return ClassifyResponse(response, body, request.ChatId);
        }
    }

    private static OutboundDeliveryResult ClassifyResponse(
        HttpResponseMessage response,
        string body,
        long expectedChatId)
    {
        var statusCode = (int)response.StatusCode;
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(body);
        }
        catch (JsonException)
        {
            return OutboundDeliveryResult.Ambiguous(OutboundDeliveryReason.AmbiguousResponse, statusCode);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("ok", out var okElement) ||
                okElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                return OutboundDeliveryResult.Ambiguous(OutboundDeliveryReason.AmbiguousResponse, statusCode);
            }

            if (okElement.GetBoolean())
            {
                if (!response.IsSuccessStatusCode)
                {
                    return OutboundDeliveryResult.Ambiguous(OutboundDeliveryReason.AmbiguousResponse, statusCode);
                }

                return ParseSuccess(root, expectedChatId, statusCode);
            }

            return ParseRejection(root, response, statusCode);
        }
    }

    private static OutboundDeliveryResult ParseSuccess(
        JsonElement root,
        long expectedChatId,
        int statusCode)
    {
        if (!root.TryGetProperty("result", out var result) ||
            result.ValueKind != JsonValueKind.Object ||
            !result.TryGetProperty("message_id", out var messageIdElement) ||
            messageIdElement.ValueKind != JsonValueKind.Number ||
            !messageIdElement.TryGetInt64(out var messageId) ||
            messageId < 0)
        {
            return OutboundDeliveryResult.Ambiguous(OutboundDeliveryReason.AmbiguousResponse, statusCode);
        }

        if (!result.TryGetProperty("chat", out var chat) ||
            chat.ValueKind != JsonValueKind.Object ||
            !chat.TryGetProperty("id", out var chatIdElement) ||
            chatIdElement.ValueKind != JsonValueKind.Number ||
            !chatIdElement.TryGetInt64(out var returnedChatId) ||
            returnedChatId != expectedChatId)
        {
            return OutboundDeliveryResult.Ambiguous(OutboundDeliveryReason.AmbiguousResponse, statusCode);
        }

        return OutboundDeliveryResult.ConfirmedSent(messageId);
    }

    private static OutboundDeliveryResult ParseRejection(
        JsonElement root,
        HttpResponseMessage response,
        int statusCode)
    {
        var errorCode = statusCode;
        if (root.TryGetProperty("error_code", out var errorCodeElement) &&
            errorCodeElement.ValueKind == JsonValueKind.Number &&
            errorCodeElement.TryGetInt32(out var parsedErrorCode))
        {
            errorCode = parsedErrorCode;
        }

        if (response.IsSuccessStatusCode || errorCode != statusCode)
        {
            return OutboundDeliveryResult.Ambiguous(OutboundDeliveryReason.AmbiguousResponse, errorCode);
        }

        if (errorCode == (int)HttpStatusCode.TooManyRequests)
        {
            var retryAfter = ReadRetryAfter(root, response);
            if (!retryAfter.IsValid)
            {
                return OutboundDeliveryResult.Ambiguous(OutboundDeliveryReason.AmbiguousResponse, errorCode);
            }

            return OutboundDeliveryResult.Retryable(
                OutboundDeliveryReason.RetryableRejection,
                errorCode,
                retryAfter.Value);
        }

        if (errorCode == (int)HttpStatusCode.Unauthorized)
        {
            return OutboundDeliveryResult.Permanent(OutboundDeliveryReason.InvalidCredentials, errorCode);
        }

        if (errorCode is >= 400 and < 500 && errorCode != (int)HttpStatusCode.RequestTimeout)
        {
            return OutboundDeliveryResult.Permanent(OutboundDeliveryReason.PermanentRejection, errorCode);
        }

        return OutboundDeliveryResult.Ambiguous(OutboundDeliveryReason.AmbiguousResponse, errorCode);
    }

    private static RetryAfterValue ReadRetryAfter(JsonElement root, HttpResponseMessage response)
    {
        TimeSpan? jsonDelay = null;
        if (root.TryGetProperty("parameters", out var parameters) &&
            parameters.ValueKind == JsonValueKind.Object &&
            parameters.TryGetProperty("retry_after", out var retryAfterElement))
        {
            if (retryAfterElement.ValueKind != JsonValueKind.Number ||
                !retryAfterElement.TryGetInt64(out var seconds) ||
                seconds <= 0 ||
                seconds > TimeSpan.MaxValue.Ticks / TimeSpan.TicksPerSecond)
            {
                return RetryAfterValue.Invalid;
            }

            jsonDelay = TimeSpan.FromSeconds(seconds);
        }

        TimeSpan? headerDelay = null;
        if (response.Headers.Contains("Retry-After") && response.Headers.RetryAfter is not { } parsedHeader)
        {
            return RetryAfterValue.Invalid;
        }

        if (response.Headers.RetryAfter is { } header)
        {
            if (header.Delta is not { } delta || delta <= TimeSpan.Zero)
            {
                return RetryAfterValue.Invalid;
            }

            headerDelay = delta;
        }

        var selectedDelay = jsonDelay;
        if (headerDelay is { } validHeaderDelay &&
            (selectedDelay is null || validHeaderDelay > selectedDelay.Value))
        {
            selectedDelay = validHeaderDelay;
        }

        return new RetryAfterValue(true, selectedDelay);
    }

    private readonly record struct RetryAfterValue(bool IsValid, TimeSpan? Value)
    {
        public static RetryAfterValue Invalid => new(false, null);
    }
}
