using Akryonix.BotIa.Core.Auth;

namespace Akryonix.BotIa.Core.Abstractions;

/// <summary>Entrega de correos de autenticación. Sin proveedor configurado debe fallar cerrado.</summary>
public interface IAuthEmailSender
{
    /// <summary>Indica si existe un proveedor de entrega configurado.</summary>
    bool IsConfigured { get; }

    /// <summary>Envía el mensaje; lanza <see cref="AuthEmailUnavailableException"/> si no se puede entregar.</summary>
    Task SendAsync(AuthEmailMessage message, CancellationToken cancellationToken);
}
