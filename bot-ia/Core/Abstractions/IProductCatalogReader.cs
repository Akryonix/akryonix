using Akryonix.BotIa.Core.Catalog;

namespace Akryonix.BotIa.Core.Abstractions;

/// <summary>Lectura del catÃ¡logo activo que usa el orquestador.</summary>
public interface IProductCatalogReader
{
    /// <summary>Devuelve los productos activos del tenant.</summary>
    Task<IReadOnlyList<Product>> GetActiveByTenantAsync(
        Guid tenantId,
        CancellationToken cancellationToken);
}
