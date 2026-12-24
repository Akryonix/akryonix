using Akryonix.BotIa.Core.Auth;

namespace Akryonix.BotIa.Core.Abstractions;

/// <summary>
/// Derivación y verificación de contraseñas con un algoritmo adaptativo y sal. La verificación es de tiempo
/// constante y falla cerrada ante formatos desconocidos o corruptos.
/// </summary>
public interface IAccountPasswordHasher
{
    /// <summary>Deriva el hash. Lanza <see cref="AuthBusyException"/> si hay saturación.</summary>
    Task<PasswordHash> HashAsync(string password, CancellationToken cancellationToken);

    /// <summary>
    /// Verifica la contraseña. Con <paramref name="stored"/> nulo (cuenta inexistente o sin contraseña) realiza un
    /// trabajo comparable contra un hash señuelo y devuelve <c>false</c>.
    /// </summary>
    Task<bool> VerifyAsync(PasswordHash? stored, string password, CancellationToken cancellationToken);
}
