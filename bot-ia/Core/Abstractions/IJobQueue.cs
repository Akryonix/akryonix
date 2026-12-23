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

    /// <summary>
    /// Registra el fallo del job reclamado, sin incrementar los intentos (solo el reclamo los incrementa).
    /// Con <paramref name="retryAt"/> y intentos restantes vuelve a <c>pending</c> disponible en ese
    /// instante; sin <paramref name="retryAt"/> o sin intentos restantes pasa a <c>failed</c>.
    /// Devuelve <c>false</c> si la reclamación ya no es válida.
    /// </summary>
    /// <param name="job">Job reclamado que falló.</param>
    /// <param name="retryAt">Instante de reintento explícito, o <c>null</c> para fallo definitivo.</param>
    /// <param name="cancellationToken">Token de cancelación.</param>
    Task<bool> FailAsync(ClaimedJob job, DateTimeOffset? retryAt, CancellationToken cancellationToken);

    /// <summary>
    /// Recupera los jobs de un tenant que siguen en <c>processing</c> con <c>locked_at</c> anterior a
    /// <paramref name="staleBefore"/>. Con intentos restantes vuelven a <c>pending</c> disponibles en
    /// <paramref name="retryAt"/>; sin intentos pasan a <c>failed</c>. Devuelve cuántos jobs cambió.
    /// El llamador decide los instantes y el tenant: la cola no tiene reloj ni política propia.
    /// </summary>
    Task<int> RecoverStaleJobsAsync(
        Guid tenantId,
        DateTimeOffset staleBefore,
        DateTimeOffset retryAt,
        CancellationToken cancellationToken);

    /// <summary>
    /// Reclama el siguiente job elegible restringido a los tipos y tenants del filtro, o <c>null</c>.
    /// Nunca reclama otros tipos, tenants ni productos. Operación interna de confianza para workers.
    /// </summary>
    Task<ClaimedJob?> ClaimNextAsync(JobClaimFilter filter, CancellationToken cancellationToken);

    /// <summary>
    /// Igual que <see cref="RecoverStaleJobsAsync(Guid, DateTimeOffset, DateTimeOffset, CancellationToken)"/>
    /// pero solo para los tipos de job indicados.
    /// </summary>
    Task<int> RecoverStaleJobsAsync(
        Guid tenantId,
        IReadOnlyCollection<JobType> types,
        DateTimeOffset staleBefore,
        DateTimeOffset retryAt,
        CancellationToken cancellationToken);
}
