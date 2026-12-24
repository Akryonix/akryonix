using System.Text.Json;
using Akryonix.BotIa.Api.Auth;
using Akryonix.BotIa.Api.Contracts;
using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Catalog;
using Microsoft.AspNetCore.Mvc;

namespace Akryonix.BotIa.Api.Endpoints;

/// <summary>Endpoints del catálogo de productos.</summary>
public static class ProductEndpoints
{
    /// <summary>Registra las rutas de productos.</summary>
    public static IEndpointRouteBuilder MapProductEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/tenants/{tenantId:guid}/products").WithTags("Products");
        group.RequireAuthorization(TenantOwnerRequirement.PolicyName);

        group.MapGet("", GetAllAsync).WithName("GetProducts");
        group.MapPost("", CreateAsync).WithName("CreateProduct");
        group.MapPut("/{productId:guid}", UpdateAsync).WithName("UpdateProduct");

        return endpoints;
    }

    private static async Task<IResult> GetAllAsync(
        Guid tenantId,
        [FromServices] IProductRepository repository,
        CancellationToken cancellationToken)
    {
        var products = await repository.GetAllAsync(tenantId, cancellationToken);
        return Results.Ok(products.Select(ProductResponse.From));
    }

    private static async Task<IResult> CreateAsync(
        Guid tenantId,
        [FromBody] ProductWriteRequest request,
        [FromServices] IProductRepository repository,
        CancellationToken cancellationToken)
    {
        try
        {
            var product = BuildProduct(Guid.CreateVersion7(), tenantId, request);
            var saved = await repository.CreateAsync(product, cancellationToken);
            return Results.Created(
                $"/api/tenants/{tenantId}/products/{saved.Id}",
                ProductResponse.From(saved));
        }
        catch (ProductValidationException exception)
        {
            return Results.BadRequest(new ApiError(exception.Message));
        }
        catch (ProductConflictException exception)
        {
            return Results.Conflict(new ApiError(exception.Message));
        }
    }

    private static async Task<IResult> UpdateAsync(
        Guid tenantId,
        Guid productId,
        [FromBody] ProductWriteRequest request,
        [FromServices] IProductRepository repository,
        CancellationToken cancellationToken)
    {
        try
        {
            var product = BuildProduct(productId, tenantId, request);
            var saved = await repository.UpdateAsync(product, cancellationToken);
            return saved is null ? Results.NotFound() : Results.Ok(ProductResponse.From(saved));
        }
        catch (ProductValidationException exception)
        {
            return Results.BadRequest(new ApiError(exception.Message));
        }
        catch (ProductConflictException exception)
        {
            return Results.Conflict(new ApiError(exception.Message));
        }
    }

    private static Product BuildProduct(Guid id, Guid tenantId, ProductWriteRequest request) =>
        Product.Create(
            id,
            tenantId,
            request.Sku,
            request.Name,
            request.Description,
            request.PriceCents,
            request.Currency,
            request.StockQuantity,
            AttributesJson(request.Attributes),
            request.IsActive,
            request.ItemType);

    private static string AttributesJson(JsonElement attributes) =>
        attributes.ValueKind == JsonValueKind.Undefined ? "{}" : attributes.GetRawText();
}
