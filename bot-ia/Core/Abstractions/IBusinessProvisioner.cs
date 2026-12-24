using Akryonix.BotIa.Core.Auth;

namespace Akryonix.BotIa.Core.Abstractions;

/// <summary>
/// Aprovisionamiento interno y atómico de cuenta, negocio y membresía <c>owner</c>. No es una operación
/// pública: el registro abierto permanece deshabilitado durante el piloto.
/// </summary>
public interface IBusinessProvisioner
{
    /// <summary>
    /// Crea todo o nada. Lanza <see cref="AuthConflictException"/> si el correo o el identificador del
    /// negocio ya existen o el plan no está disponible; nunca vincula una cuenta existente.
    /// </summary>
    Task<ProvisionedBusiness> ProvisionAsync(
        BusinessProvisioningRequest request,
        CancellationToken cancellationToken);
}
