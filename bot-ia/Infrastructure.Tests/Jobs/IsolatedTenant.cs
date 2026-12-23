using Akryonix.BotIa.Infrastructure.Persistence;
using Npgsql;

namespace Akryonix.BotIa.Infrastructure.Tests.Jobs;

/// <summary>
/// Tenant creado solo para una prueba: el worker restringido se prueba sobre tenants propios para no tocar
/// jobs de los tenants de desarrollo. Al borrarlo se eliminan en cascada todos sus datos.
/// </summary>
internal sealed class IsolatedTenant
{
    private IsolatedTenant(Guid id) => Id = id;

    public Guid Id { get; }

    public static async Task<IsolatedTenant> CreateAsync(NpgsqlDataSource dataSource)
    {
        var id = Guid.NewGuid();
        await using var connection = await dataSource.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
            "INSERT INTO tenants (id, name, slug) VALUES (@id, @name, @slug)", connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("name", $"Prueba worker {id:N}"[..40]);
        command.Parameters.AddWithValue("slug", $"a62-{id:N}");
        await command.ExecuteNonQueryAsync();
        return new IsolatedTenant(id);
    }

    public async Task DeleteAsync(NpgsqlDataSource dataSource)
    {
        await using var connection = await dataSource.OpenConnectionAsync();
        await using var command = new NpgsqlCommand("DELETE FROM tenants WHERE id = @id", connection);
        command.Parameters.AddWithValue("id", Id);
        await command.ExecuteNonQueryAsync();
    }

    public Task<TenantTransaction> BeginAsync(NpgsqlDataSource dataSource) =>
        TenantTransaction.BeginAsync(dataSource, Id, CancellationToken.None);
}
