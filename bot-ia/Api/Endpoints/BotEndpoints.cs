using System.Text.Json;
using Akryonix.BotIa.Api.Contracts;
using Akryonix.BotIa.Api.Services;
using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.BotConfigs;
using Akryonix.BotIa.Infrastructure.BotConfigs;
using Microsoft.AspNetCore.Mvc;

namespace Akryonix.BotIa.Api.Endpoints;

/// <summary>Endpoints de configuraciÃ³n y vista previa de bots.</summary>
public static class BotEndpoints
{
    /// <summary>Registra las rutas de bots.</summary>
    public static IEndpointRouteBuilder MapBotEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/tenants/{tenantId:guid}/bots").WithTags("Bots");

        group.MapGet("", GetAllAsync).WithName("GetBots");
        group.MapGet("/{botId:guid}", GetByIdAsync).WithName("GetBot");
        group.MapPost("", CreateAsync).WithName("CreateBot");
        group.MapPut("/{botId:guid}", UpdateAsync).WithName("UpdateBot");
        group.MapPost("/{botId:guid}/preview", PreviewAsync).WithName("PreviewBot");

        return endpoints;
    }

    private static async Task<IResult> GetAllAsync(
        Guid tenantId,
        [FromServices] IBotConfigAdminRepository repository,
        CancellationToken cancellationToken)
    {
        var bots = await repository.GetAllAsync(tenantId, cancellationToken);
        return Results.Ok(bots.Select(BotResponse.From));
    }

    private static async Task<IResult> GetByIdAsync(
        Guid tenantId,
        Guid botId,
        [FromServices] IBotConfigAdminRepository repository,
        CancellationToken cancellationToken)
    {
        var bot = await repository.GetByIdAsync(tenantId, botId, cancellationToken);
        return bot is null ? Results.NotFound() : Results.Ok(BotResponse.From(bot));
    }

    private static async Task<IResult> CreateAsync(
        Guid tenantId,
        [FromBody] BotWriteRequest request,
        [FromServices] IBotConfigAdminRepository repository,
        CancellationToken cancellationToken)
    {
        try
        {
            var bot = BuildBot(Guid.CreateVersion7(), tenantId, request);
            var saved = await repository.CreateAsync(bot, cancellationToken);
            return Results.Created(
                $"/api/tenants/{tenantId}/bots/{saved.Id}",
                BotResponse.From(saved));
        }
        catch (BotConfigValidationException exception)
        {
            return Results.BadRequest(new ApiError(exception.Message));
        }
        catch (BotConfigConflictException exception)
        {
            return Results.Conflict(new ApiError(exception.Message));
        }
    }

    private static async Task<IResult> UpdateAsync(
        Guid tenantId,
        Guid botId,
        [FromBody] BotWriteRequest request,
        [FromServices] IBotConfigAdminRepository repository,
        CancellationToken cancellationToken)
    {
        try
        {
            var bot = BuildBot(botId, tenantId, request);
            var saved = await repository.UpdateAsync(bot, cancellationToken);
            return saved is null ? Results.NotFound() : Results.Ok(BotResponse.From(saved));
        }
        catch (BotConfigValidationException exception)
        {
            return Results.BadRequest(new ApiError(exception.Message));
        }
        catch (BotConfigConflictException exception)
        {
            return Results.Conflict(new ApiError(exception.Message));
        }
    }

    private static async Task<IResult> PreviewAsync(
        Guid tenantId,
        Guid botId,
        [FromBody] PreviewRequest request,
        [FromServices] IBotConfigAdminRepository repository,
        [FromServices] ILlmProvider llmProvider,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Text))
        {
            return Results.BadRequest(new ApiError("El mensaje de vista previa es obligatorio."));
        }

        var bot = await repository.GetByIdAsync(tenantId, botId, cancellationToken);
        if (bot is null)
        {
            return Results.NotFound();
        }

        try
        {
            var response = await llmProvider.GenerateAsync(
                new LlmRequest(
                    bot.LlmProvider,
                    bot.LlmModel,
                    bot.SystemPrompt,
                    bot.Tone,
                    request.Text.Trim()),
                cancellationToken);
            return Results.Ok(new PreviewResponse(response.Text, response.InputTokens, response.OutputTokens));
        }
        catch (LlmProviderUnavailableException exception)
        {
            return Results.Json(
                new ApiError(exception.Message),
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    private static BotConfig BuildBot(Guid id, Guid tenantId, BotWriteRequest request)
    {
        var enabledTools = BotConfigJsonMapper.ParseEnabledTools(Json(request.EnabledTools, "enabled_tools"));
        var businessHours = BotConfigJsonMapper.ParseBusinessHours(Json(request.BusinessHours, "business_hours"));

        return BotConfig.Create(
            id,
            tenantId,
            request.ChannelId,
            request.Name,
            request.SystemPrompt,
            request.Tone,
            request.LlmProvider,
            request.LlmModel,
            enabledTools,
            businessHours,
            request.IsActive);
    }

    private static string Json(JsonElement element, string fieldName)
    {
        if (element.ValueKind == JsonValueKind.Undefined)
        {
            throw new BotConfigValidationException($"{fieldName} es obligatorio y debe ser un objeto JSON.");
        }

        return element.GetRawText();
    }
}
