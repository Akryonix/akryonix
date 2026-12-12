using Npgsql;

namespace Akryonix.BotIa.Infrastructure.Persistence;

/// <summary>
/// Abre una conexión y una transacción con el tenant fijado para el RLS.
/// <para>
/// Según <c>database/README.md</c>, la primera instrucción de cada transacción es
/// <c>set_config('app.current_tenant', tenant, true)</c>. El tercer parámetro hace que el valor
/// dure solo hasta el fin de la transacción; fuera de ella el RLS no devuelve filas.
/// </para>
/// </summary>
public sealed class TenantTransaction : IAsyncDisposable
{
    private TenantTransaction(NpgsqlConnection connection, NpgsqlTransaction transaction)
    {
        Connection = connection;
        Transaction = transaction;
    }

    public NpgsqlConnection Connection { get; }

    public NpgsqlTransaction Transaction { get; }

    /// <summary>Abre la conexión, inicia la transacción y fija el tenant.</summary>
    public static async Task<TenantTransaction> BeginAsync(
        NpgsqlDataSource dataSource,
        Guid tenantId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(dataSource);

        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("El tenant es obligatorio.", nameof(tenantId));
        }

        var connection = await dataSource.OpenConnectionAsync(cancellationToken);

        try
        {
            var transaction = await connection.BeginTransactionAsync(cancellationToken);

            await using var command = new NpgsqlCommand(
                "SELECT set_config('app.current_tenant', @tenant, true)", connection, transaction);
            command.Parameters.AddWithValue("tenant", tenantId.ToString());
            await command.ExecuteNonQueryAsync(cancellationToken);

            return new TenantTransaction(connection, transaction);
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    /// <summary>Crea un comando dentro de esta transacción.</summary>
    public NpgsqlCommand CreateCommand(string sql) => new(sql, Connection, Transaction);

    public Task CommitAsync(CancellationToken cancellationToken) => Transaction.CommitAsync(cancellationToken);

    public async ValueTask DisposeAsync()
    {
        await Transaction.DisposeAsync();
        await Connection.DisposeAsync();
    }
}
