using Akryonix.BotIa.Core.Jobs;

namespace Akryonix.BotIa.Core.Abstractions;

/// <summary>
/// Cola persistente de jobs del producto <c>bot_ia</c>. Solo encola, reclama y completa:
/// no ejecuta jobs ni define reintentos u ordenamiento propios.
/// </summary>
public interface IJobQueue
{
    /// <summary>Encola un job pendiente y devuelve su id.</summary>
    Task<Guid> EnqueueAsync(NewJob job, CancellationToken cancellationToken);

    /// <summary>
    /// Reclama el siguiente job elegible de cualquier tenant, o <c>null</c> si no hay ninguno.
    /// Operación interna de confianza para workers; nunca debe exponerse a clientes.
    /// </summary>
    Task<ClaimedJob?> ClaimNextAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Marca como completado el job reclamado. Devuelve <c>false</c> si la reclamación ya no es
    /// válida (otro worker lo reclamó, ya estaba completado o no existe para ese tenant).
    /// </summary>
    Task<bool> CompleteAsync(ClaimedJob job, CancellationToken cancellationToken);
}
