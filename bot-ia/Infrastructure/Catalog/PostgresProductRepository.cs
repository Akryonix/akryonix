using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Catalog;
using Akryonix.BotIa.Infrastructure.Persistence;
using Npgsql;
using NpgsqlTypes;

namespace Akryonix.BotIa.Infrastructure.Catalog;

/// <summary>Repositorio PostgreSQL del catálogo, aislado por tenant mediante RLS.</summary>
public sealed class PostgresProductRepository(NpgsqlDataSource dataSource) :
    IProductRepository,
    IProductCatalogReader
{
    private const string SelectAll = """
        SELECT id, tenant_id, sku, name, description, price_cents, currency, stock_quantity, item_type,
               attributes::text, is_active, created_at, updated_at
        FROM products
        WHERE tenant_id = @tenant_id
        ORDER BY name, id
        """;

    private const string SelectById = """
        SELECT id, tenant_id, sku, name, description, price_cents, currency, stock_quantity, item_type,
               attributes::text, is_active, created_at, updated_at
        FROM products
        WHERE tenant_id = @tenant_id AND id = @id
        """;

    private const string SelectActive = """
        SELECT id, tenant_id, sku, name, description, price_cents, currency, stock_quantity, item_type,
               attributes::text, is_active, created_at, updated_at
        FROM products
        WHERE tenant_id = @tenant_id AND is_active
        ORDER BY name, id
        """;

    private const string Insert = """
        INSERT INTO products (
            id, tenant_id, sku, name, description, price_cents, currency, stock_quantity, item_type,
            attributes, is_active)
        VALUES (
            @id, @tenant_id, @sku, @name, @description, @price_cents, @currency, @stock_quantity, @item_type,
            @attributes, @is_active)
        RETURNING id, tenant_id, sku, name, description, price_cents, currency, stock_quantity, item_type,
                  attributes::text, is_active, created_at, updated_at
        """;

    private const string Update = """
        UPDATE products
        SET sku = @sku,
            name = @name,
            description = @description,
            price_cents = @price_cents,
            currency = @currency,
            stock_quantity = @stock_quantity,
            item_type = @item_type,
            attributes = @attributes,
            is_active = @is_active
        WHERE tenant_id = @tenant_id AND id = @id
        RETURNING id, tenant_id, sku, name, description, price_cents, currency, stock_quantity, item_type,
                  attributes::text, is_active, created_at, updated_at
        """;

    public async Task<IReadOnlyList<Product>> GetAllAsync(
        Guid tenantId,
        CancellationToken cancellationToken) =>
        await QueryManyAsync(tenantId, SelectAll, cancellationToken);

    public async Task<IReadOnlyList<Product>> GetActiveByTenantAsync(
        Guid tenantId,
        CancellationToken cancellationToken) =>
        await QueryManyAsync(tenantId, SelectActive, cancellationToken);

    private async Task<IReadOnlyList<Product>> QueryManyAsync(
        Guid tenantId,
        string sql,
        CancellationToken cancellationToken)
    {
        await using var scope = await TenantTransaction.BeginAsync(dataSource, tenantId, cancellationToken);
        await using var command = scope.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);

        var products = new List<Product>();
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                products.Add(Map(reader));
            }
        }

        await scope.CommitAsync(cancellationToken);
        return products;
    }

    public async Task<Product?> GetByIdAsync(
        Guid tenantId,
        Guid productId,
        CancellationToken cancellationToken)
    {
        await using var scope = await TenantTransaction.BeginAsync(dataSource, tenantId, cancellationToken);
        await using var command = scope.CreateCommand(SelectById);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("id", productId);

        var product = await ReadSingleAsync(command, cancellationToken);
        await scope.CommitAsync(cancellationToken);
        return product;
    }

    public Task<Product> CreateAsync(Product product, CancellationToken cancellationToken) =>
        WriteAsync(product, Insert, cancellationToken);

    public async Task<Product?> UpdateAsync(Product product, CancellationToken cancellationToken)
    {
        try
        {
            return await WriteAsync(product, Update, cancellationToken);
        }
        catch (ProductNotFoundException)
        {
            return null;
        }
    }

    private async Task<Product> WriteAsync(
        Product product,
        string sql,
        CancellationToken cancellationToken)
    {
        await using var scope = await TenantTransaction.BeginAsync(dataSource, product.TenantId, cancellationToken);
        await using var command = scope.CreateCommand(sql);
        AddParameters(command, product);

        try
        {
            var saved = await ReadSingleAsync(command, cancellationToken);
            if (saved is null)
            {
                throw new ProductNotFoundException();
            }

            await scope.CommitAsync(cancellationToken);
            return saved;
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.ObjectInUse)
        {
            throw new ProductConflictException(
                "No se puede cambiar el tipo (producto/servicio) de un artículo con pedidos pendientes de pago.");
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw new ProductConflictException("Ya existe un producto con ese SKU en el tenant.");
        }
    }

    private static async Task<Product?> ReadSingleAsync(
        NpgsqlCommand command,
        CancellationToken cancellationToken)
    {
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? Map(reader) : null;
    }

    private static void AddParameters(NpgsqlCommand command, Product product)
    {
        command.Parameters.AddWithValue("id", product.Id);
        command.Parameters.AddWithValue("tenant_id", product.TenantId);
        command.Parameters.AddWithValue("sku", NpgsqlDbType.Varchar, (object?)product.Sku ?? DBNull.Value);
        command.Parameters.AddWithValue("name", product.Name);
        command.Parameters.AddWithValue(
            "description", NpgsqlDbType.Text, (object?)product.Description ?? DBNull.Value);
        command.Parameters.AddWithValue("price_cents", product.PriceCents);
        command.Parameters.AddWithValue("currency", product.Currency);
        command.Parameters.AddWithValue("stock_quantity", product.StockQuantity);
        command.Parameters.AddWithValue("item_type", product.ItemType);
        command.Parameters.AddWithValue("attributes", NpgsqlDbType.Jsonb, product.AttributesJson);
        command.Parameters.AddWithValue("is_active", product.IsActive);
    }

    private static Product Map(NpgsqlDataReader reader) => new()
    {
        Id = reader.GetGuid(0),
        TenantId = reader.GetGuid(1),
        Sku = reader.IsDBNull(2) ? null : reader.GetString(2),
        Name = reader.GetString(3),
        Description = reader.IsDBNull(4) ? null : reader.GetString(4),
        PriceCents = reader.GetInt32(5),
        Currency = reader.GetString(6),
        StockQuantity = reader.GetInt32(7),
        ItemType = reader.GetString(8),
        AttributesJson = reader.GetString(9),
        IsActive = reader.GetBoolean(10),
        CreatedAt = reader.GetFieldValue<DateTimeOffset>(11),
        UpdatedAt = reader.GetFieldValue<DateTimeOffset>(12),
    };

    private sealed class ProductNotFoundException : Exception;
}
