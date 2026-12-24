using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Auth;

namespace Akryonix.BotIa.Api.Auth;

/// <summary>
/// Remitente por defecto: no hay proveedor de correo aprobado ni conectado, así que las funciones que dependen
/// del correo fallan cerradas (HTTP 503) en lugar de simular una entrega.
/// </summary>
public sealed class UnconfiguredAuthEmailSender : IAuthEmailSender
{
    public bool IsConfigured => false;

    public Task SendAsync(AuthEmailMessage message, CancellationToken cancellationToken) =>
        throw new AuthEmailUnavailableException("No hay un proveedor de correo configurado.");
}
