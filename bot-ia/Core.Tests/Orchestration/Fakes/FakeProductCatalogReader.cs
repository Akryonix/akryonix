using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Catalog;

namespace Akryonix.BotIa.Core.Tests.Orchestration.Fakes;

/// <summary>CatÃ¡logo activo en memoria para pruebas del orquestador.</summary>
public sealed class FakeProductCatalogReader : IProductCatalogReader
{
    public List<Product> Products { get; } = [];

    public int CallCount { get; private set; }

    public Task<IReadOnlyList<Product>> GetActiveByTenantAsync(
        Guid tenantId,
        CancellationToken cancellationToken)
    {
        CallCount++;
        return Task.FromResult<IReadOnlyList<Product>>(
            Products.Where(product => product.TenantId == tenantId && product.IsActive).ToArray());
    }
}
