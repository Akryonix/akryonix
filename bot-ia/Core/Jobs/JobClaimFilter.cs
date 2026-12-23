namespace Akryonix.BotIa.Core.Jobs;

/// <summary>
/// Alcance explícito de un worker restringido: tipos de job y tenants piloto que puede reclamar.
/// Es inmutable y se valida al crearlo; un filtro vacío o con valores no válidos nunca existe.
/// </summary>
public sealed record JobClaimFilter
{
    /// <summary>Máximo de tenants piloto admitidos por filtro.</summary>
    public const int MaxTenants = 50;

    private JobClaimFilter(IReadOnlyList<JobType> types, IReadOnlyList<Guid> tenantIds)
    {
        Types = types;
        TenantIds = tenantIds;
    }

    /// <summary>Tipos de job elegibles, sin duplicados y en orden estable.</summary>
    public IReadOnlyList<JobType> Types { get; }

    /// <summary>Tenants piloto elegibles, sin duplicados y en orden estable.</summary>
    public IReadOnlyList<Guid> TenantIds { get; }

    /// <summary>Crea el filtro validando que no haya valores vacíos, desconocidos ni duplicados.</summary>
    public static JobClaimFilter Create(IEnumerable<JobType> types, IEnumerable<Guid> tenantIds)
    {
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(tenantIds);

        var typeList = types.ToArray();
        if (typeList.Length == 0)
        {
            throw new ArgumentException("Se requiere al menos un tipo de job.", nameof(types));
        }

        if (typeList.Any(type => !Enum.IsDefined(type)) || typeList.Distinct().Count() != typeList.Length)
        {
            throw new ArgumentException("Los tipos de job deben ser válidos y no repetirse.", nameof(types));
        }

        var tenantList = tenantIds.ToArray();
        if (tenantList.Length is 0 or > MaxTenants)
        {
            throw new ArgumentException(
                $"Se requieren entre 1 y {MaxTenants} tenants piloto.", nameof(tenantIds));
        }

        if (tenantList.Any(tenant => tenant == Guid.Empty) || tenantList.Distinct().Count() != tenantList.Length)
        {
            throw new ArgumentException("Los tenants deben ser válidos y no repetirse.", nameof(tenantIds));
        }

        return new JobClaimFilter(typeList, tenantList);
    }
}
