using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Auth;
using Microsoft.Extensions.Logging;

namespace Akryonix.BotIa.Infrastructure.Auth;

/// <summary>Solicita a Resend que acepte un correo transaccional de autenticación.</summary>
public sealed class ResendAuthEmailSender(
    HttpClient client, ResendAuthEmailOptions options, ILogger<ResendAuthEmailSender> logger) : IAuthEmailSender
{
    private static readonly Uri Endpoint = new("https://api.resend.com/emails");

    /// <inheritdoc />
    public bool IsConfigured => true;

    /// <inheritdoc />
    public async Task SendAsync(AuthEmailMessage message, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (destination, subject, instruction) = message.Purpose switch
        {
            AccountTokenPurpose.VerifyEmail => (options.VerificationUrl, "Verifica tu correo de Akryonix",
                "Abre este enlace para verificar tu correo:"),
            AccountTokenPurpose.ResetPassword => (options.ResetPasswordUrl, "Restablece tu contraseña de Akryonix",
                "Abre este enlace para restablecer tu contraseña:"),
            _ => throw new ArgumentOutOfRangeException(nameof(message), "Propósito de correo desconocido.")
        };
        var link = new UriBuilder(destination) { Fragment = "token=" + Uri.EscapeDataString(message.Token) }.Uri;
        var expiry = message.ExpiresAt.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture);
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint)
        {
            Content = JsonContent.Create(new
            {
                from = options.From,
                to = new[] { message.To.Value },
                subject,
                text = $"{instruction}\n\n{link.AbsoluteUri}\n\nEl enlace vence el {expiry}. "
                    + "Si no solicitaste este cambio, puedes ignorar el mensaje."
            })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.ApiKey);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(options.Timeout);
        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
        }
        catch (HttpRequestException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            logger.LogWarning("Falló la conexión con el proveedor de correo de autenticación.");
            throw Rejected();
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Se agotó el tiempo de espera del proveedor de correo de autenticación.");
            throw Rejected();
        }

        using (response)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("El proveedor de correo de autenticación rechazó la solicitud (HTTP {StatusCode}).",
                    (int)response.StatusCode);
                throw Rejected();
            }
        }
    }

    private static AuthEmailUnavailableException Rejected() =>
        new("El proveedor de correo de autenticación no aceptó la solicitud.");
}
