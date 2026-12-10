using Akryonix.BotIa.Infrastructure.Persistence;
using Npgsql;

namespace Akryonix.BotIa.Infrastructure.Tests.Database;

/// <summary>
/// Contacto temporal para pruebas de integración. Se crea en la base local y se borra al final
/// (el borrado arrastra sus conversaciones por <c>ON DELETE CASCADE</c>), así no quedan datos sueltos.
/// </summary>
public sealed class TestContact : IAsyncDisposable
{
    private readonly NpgsqlDataSource _dataSource;

    private TestContact(NpgsqlDataSource dataSource, Guid id, Guid tenantId, Guid channelId)
    {
        _dataSource = dataSource;
        Id = id;
        TenantId = tenantId;
        ChannelId = channelId;
    }

    public Guid Id { get; }

    public Guid TenantId { get; }

    public Guid ChannelId { get; }

    public static async Task<TestContact> CreateAsync(NpgsqlDataSource dataSource, Guid tenantId, Guid channelId)
    {
        var id = Guid.NewGuid();

        await using var scope = await TenantTransaction.BeginAsync(dataSource, tenantId, CancellationToken.None);
        await using var command = scope.CreateCommand("""
            INSERT INTO contacts (id, tenant_id, channel_id, external_user_id, full_name)
            VALUES (@id, @tenant_id, @channel_id, @external_user_id, 'Contacto de prueba')
            """);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("channel_id", channelId);
        command.Parameters.AddWithValue("external_user_id", $"test-{id:N}");
        await command.ExecuteNonQueryAsync();
        await scope.CommitAsync(CancellationToken.None);

        return new TestContact(dataSource, id, tenantId, channelId);
    }

    public ValueTask DisposeAsync() => new(DeleteAsync(_dataSource, TenantId, Id));

    /// <summary>Borra un contacto (y sus conversaciones y mensajes) creado durante una prueba.</summary>
    public static async Task DeleteAsync(NpgsqlDataSource dataSource, Guid tenantId, Guid contactId)
    {
        await using var scope = await TenantTransaction.BeginAsync(dataSource, tenantId, CancellationToken.None);
        await using var command = scope.CreateCommand("DELETE FROM contacts WHERE tenant_id = @tenant_id AND id = @id");
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("id", contactId);
        await command.ExecuteNonQueryAsync();
        await scope.CommitAsync(CancellationToken.None);
    }
}
