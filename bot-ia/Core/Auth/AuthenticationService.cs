using Akryonix.BotIa.Core.Abstractions;

namespace Akryonix.BotIa.Core.Auth;

/// <summary>
/// Casos de uso de autenticación por correo y contraseña: registro, inicio de sesión, refresco, selección de
/// negocio, verificación de correo y recuperación de contraseña. El instante se recibe como parámetro.
/// No decide transporte (HTTP/JWT): devuelve estados y tokens opacos para que la capa de API los exponga.
/// </summary>
public sealed class AuthenticationService(
    IAuthAccountRepository accounts,
    IBusinessProvisioner provisioner,
    IAuthSessionStore sessions,
    IAccountTokenStore tokens,
    IAccountPasswordHasher hasher,
    IAuthEmailSender emailSender,
    AuthenticationOptions options)
{
    /// <summary>
    /// Registra cuenta, negocio y membresía owner. La respuesta es idéntica si el correo ya existe (sin
    /// enumeración). No emite sesión: exige verificar el correo antes.
    /// </summary>
    public async Task RegisterAsync(
        RegistrationRequest request,
        RegistrationPlan plan,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(plan);
        EnsureEmailAvailable();

        var email = EmailAddress.Parse(request.Email);
        PasswordPolicy.Validate(request.Password);
        var hash = await hasher.HashAsync(request.Password!, cancellationToken);

        DateTimeOffset? trialEndsAt = null;
        if (plan.Status == ProvisionedSubscriptionStatus.Trialing)
        {
            trialEndsAt = plan.TrialDays is > 0
                ? now.AddDays(plan.TrialDays.Value)
                : throw new InvalidOperationException("La configuración de prueba del registro es inválida.");
        }

        if (plan.PeriodDays <= 0)
        {
            throw new InvalidOperationException("La configuración del período del registro es inválida.");
        }

        var provisioning = BusinessProvisioningRequest.Create(
            email,
            hash,
            emailVerifiedAt: null,
            request.FullName ?? string.Empty,
            request.Phone,
            request.Country,
            request.BusinessName ?? string.Empty,
            BusinessSlug.Create(request.BusinessName ?? string.Empty, Convert.ToHexStringLower(
                System.Security.Cryptography.RandomNumberGenerator.GetBytes(4))),
            plan.PlanId,
            plan.Status,
            trialEndsAt,
            now,
            now.AddDays(plan.PeriodDays));

        ProvisionedBusiness provisioned;
        try
        {
            provisioned = await provisioner.ProvisionAsync(provisioning, cancellationToken);
        }
        catch (AuthConflictException exception) when (exception.Reason == AuthConflictReason.EmailAlreadyRegistered)
        {
            return;
        }

        await IssueAndSendAsync(provisioned.AccountId, email, AccountTokenPurpose.VerifyEmail, now, cancellationToken);
    }

    /// <summary>Valida las credenciales y emite la sesión. Los errores no revelan si la cuenta existe.</summary>
    public async Task<LoginResult> LoginAsync(
        string? identifier,
        string? password,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var passwordText = password is { Length: <= PasswordPolicy.MaxLength } ? password : string.Empty;
        EmailAddress.TryParse(identifier, out var email);
        var account = email is null ? null : await accounts.FindByEmailAsync(email, cancellationToken);

        // Siempre se realiza una verificación (señuelo si no hay cuenta) para igualar el trabajo.
        var valid = await hasher.VerifyAsync(account?.PasswordHash, passwordText, cancellationToken);
        if (account is null || !valid || !account.IsActive)
        {
            return new LoginResult(LoginOutcome.InvalidCredentials, null);
        }

        if (!account.IsEmailVerified)
        {
            return new LoginResult(LoginOutcome.EmailNotVerified, null);
        }

        var memberships = await ListEligibleAsync(account.Id, cancellationToken);
        Guid? tenantId = memberships.Count == 1 ? memberships[0].TenantId : null;
        var refresh = OpaqueToken.Generate();
        var expiresAt = now.Add(options.SessionLifetime);
        var state = await sessions.CreateAsync(
            account.Id, account.CredentialVersion, refresh.Hash, now, expiresAt, tenantId, cancellationToken);
        if (state is null)
        {
            return new LoginResult(LoginOutcome.InvalidCredentials, null);
        }

        return new LoginResult(
            LoginOutcome.Success,
            new AuthenticatedSession(state, refresh.Reveal(), expiresAt, WithoutCredential(account), memberships));
    }

    /// <summary>Rota el refresh token. <c>null</c> ante cualquier rechazo (inválido, reutilizado, vencido, denegado).</summary>
    public async Task<AuthenticatedSession?> RefreshAsync(
        string? refreshToken,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var currentHash = OpaqueToken.TryHash(refreshToken);
        if (currentHash is null)
        {
            return null;
        }

        var replacement = OpaqueToken.Generate();
        var rotation = await sessions.RotateAsync(currentHash, replacement.Hash, now, cancellationToken);
        if (rotation.Status != RefreshStatus.Rotated || rotation.Session is null || rotation.ExpiresAt is null)
        {
            return null;
        }

        var account = await accounts.FindSummaryByIdAsync(rotation.Session.AccountId, cancellationToken);
        if (account is null)
        {
            return null;
        }

        var memberships = await ListEligibleAsync(account.Id, cancellationToken);
        return new AuthenticatedSession(rotation.Session, replacement.Reveal(), rotation.ExpiresAt.Value, account, memberships);
    }

    /// <summary>
    /// Completa la respuesta de una sesión recién creada por otro método (p. ej. Google): lee la cuenta y sus
    /// membresías elegibles. <c>null</c> si la cuenta ya no existe.
    /// </summary>
    public async Task<AuthenticatedSession?> CompleteSessionAsync(
        SessionState state,
        string refreshToken,
        DateTimeOffset refreshExpiresAt,
        CancellationToken cancellationToken)
    {
        var account = await accounts.FindSummaryByIdAsync(state.AccountId, cancellationToken);
        if (account is null)
        {
            return null;
        }

        var memberships = await ListEligibleAsync(account.Id, cancellationToken);
        return new AuthenticatedSession(state, refreshToken, refreshExpiresAt, account, memberships);
    }

    /// <summary>Cambia el negocio activo de la sesión tras validar la membresía; <c>null</c> si no procede.</summary>
    public async Task<(SessionState State, TenantMembership Membership)?> SelectTenantAsync(
        Guid sessionId,
        Guid accountId,
        Guid tenantId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var state = await sessions.SelectTenantAsync(sessionId, accountId, tenantId, now, cancellationToken);
        if (state is null)
        {
            return null;
        }

        var membership = (await ListEligibleAsync(accountId, cancellationToken))
            .FirstOrDefault(m => m.MembershipId == state.MembershipId && m.TenantId == tenantId);
        return membership is null ? null : (state, membership);
    }

    public Task<bool> LogoutAsync(Guid sessionId, Guid accountId, DateTimeOffset now, CancellationToken cancellationToken) =>
        sessions.RevokeAsync(sessionId, accountId, now, cancellationToken);

    /// <summary>Membresías elegibles (membresía y negocio activos) de la cuenta autenticada.</summary>
    public async Task<IReadOnlyList<TenantMembership>> ListEligibleAsync(
        Guid accountId,
        CancellationToken cancellationToken) =>
        (await accounts.ListMembershipsAsync(accountId, cancellationToken))
            .Where(membership => membership.IsActive && membership.TenantIsActive)
            .ToList();

    /// <summary>Consume el token de verificación. <c>false</c> si es inválido, usado o vencido.</summary>
    public async Task<bool> VerifyEmailAsync(string? token, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var hash = OpaqueToken.TryHash(token);
        return hash is not null && await tokens.VerifyEmailAsync(hash, now, cancellationToken);
    }

    /// <summary>Reenvía la verificación. Respuesta idéntica exista o no la cuenta.</summary>
    public async Task ResendVerificationAsync(EmailAddress email, DateTimeOffset now, CancellationToken cancellationToken)
    {
        EnsureEmailAvailable();
        var account = await accounts.FindByEmailAsync(email, cancellationToken);
        if (account is { IsActive: true, IsEmailVerified: false })
        {
            await IssueAndSendAsync(account.Id, email, AccountTokenPurpose.VerifyEmail, now, cancellationToken);
        }
    }

    /// <summary>Inicia la recuperación. Respuesta idéntica exista o no la cuenta.</summary>
    public async Task ForgotPasswordAsync(EmailAddress email, DateTimeOffset now, CancellationToken cancellationToken)
    {
        EnsureEmailAvailable();
        var account = await accounts.FindByEmailAsync(email, cancellationToken);
        if (account is { IsActive: true })
        {
            await IssueAndSendAsync(account.Id, email, AccountTokenPurpose.ResetPassword, now, cancellationToken);
        }
    }

    /// <summary>Restablece la contraseña (revoca todas las sesiones; no inicia sesión).</summary>
    public async Task<bool> ResetPasswordAsync(
        string? token,
        string? newPassword,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        PasswordPolicy.Validate(newPassword);
        var hash = OpaqueToken.TryHash(token);
        if (hash is null)
        {
            return false;
        }

        var derived = await hasher.HashAsync(newPassword!, cancellationToken);
        return await tokens.ResetPasswordAsync(hash, derived, now, cancellationToken);
    }

    private async Task IssueAndSendAsync(
        Guid accountId,
        EmailAddress email,
        AccountTokenPurpose purpose,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var token = OpaqueToken.Generate();
        var expiresAt = now.Add(purpose == AccountTokenPurpose.VerifyEmail
            ? options.VerificationLifetime
            : options.ResetLifetime);

        var issued = await tokens.IssueAsync(
            accountId, purpose, token.Hash, now, expiresAt, options.MinimumIssueInterval, cancellationToken);
        if (issued)
        {
            try
            {
                await emailSender.SendAsync(new AuthEmailMessage(email, purpose, token.Reveal(), expiresAt), cancellationToken);
            }
            catch (AuthEmailUnavailableException)
            {
                // El proveedor registra el fallo sin datos sensibles. La respuesta pública sigue siendo genérica.
                cancellationToken.ThrowIfCancellationRequested();
            }
        }
    }

    private void EnsureEmailAvailable()
    {
        if (!emailSender.IsConfigured)
        {
            throw new AuthEmailUnavailableException("No hay un proveedor de correo configurado.");
        }
    }

    private static AuthAccount WithoutCredential(AuthAccount account) =>
        account with { PasswordHash = null, CredentialVersion = 0 };
}
