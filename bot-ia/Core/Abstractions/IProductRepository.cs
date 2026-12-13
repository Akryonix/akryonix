using Akryonix.BotIa.Core.Catalog;

namespace Akryonix.BotIa.Core.Abstractions;

/// <summary>Acceso al catÃ¡logo de productos. Lo implementa Infrastructure.</summary>
public interface IProductRepository
{
    /// <summary>Devuelve todos los productos del tenant.</summary>
    Task<IReadOnlyList<Product>> GetAllAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>Busca un producto por id dentro del tenant.</summary>
    Task<Product?> GetByIdAsync(Guid tenantId, Guid productId, CancellationToken cancellationToken);

    /// <summary>Crea un producto validado.</summary>
    Task<Product> CreateAsync(Product product, CancellationToken cancellationToken);

    /// <summary>Actualiza un producto o devuelve <c>null</c> si no existe.</summary>
    Task<Product?> UpdateAsync(Product product, CancellationToken cancellationToken);
}
