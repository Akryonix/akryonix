namespace Akryonix.BotIa.Api.Contracts;

public sealed record AuthMeResponse(
    AuthAccountResponse Account,
    bool TenantSelectionRequired,
    AuthTenantResponse? Tenant,
    IReadOnlyList<AuthTenantResponse> Tenants);
