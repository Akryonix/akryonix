using System.Globalization;
using Akryonix.BotIa.Core.Commands;
using Akryonix.BotIa.Core.Jobs;
using Akryonix.BotIa.Core.Orchestration;
using Akryonix.BotIa.Infrastructure.Telegram;

namespace Akryonix.BotIa.Api.Workers;

/// <summary>
/// Configuración validada del worker de Telegram (<c>Telegram:Worker</c>). Deshabilitado por defecto:
/// sin <c>Enabled=true</c> explícito no se valida ni se registra nada. Con el worker habilitado,
/// cualquier valor ausente, inválido, duplicado o ambiguo lanza <see cref="InvalidOperationException"/>
/// (falla cerrado al iniciar el host). Los mensajes de error nunca incluyen tokens ni claves.
/// <para>
/// Claves (user-secrets o variables de entorno; nunca en <c>appsettings.json</c> las credenciales):
/// <c>Enabled</c>, <c>PilotTenants:{i}</c>, <c>PollingDelayMilliseconds</c>, <c>FailureDelayMilliseconds</c>,
/// <c>RecoveryIntervalMilliseconds</c>, <c>StaleThresholdSeconds</c>, <c>TelegramHttpTimeoutSeconds</c>,
/// <c>Llm:FallbackModel</c>, <c>Llm:AttemptTimeoutSeconds</c>, <c>Llm:GenerationBudgetSeconds</c> y
/// <c>Credentials:{i}:{TenantId,ChannelId,ExternalAccountId,BotToken}</c>. Además requiere <c>Gemini:ApiKey</c>.
/// Opcional: <c>Admins:{i}:{TenantId,ChannelId,SenderId}</c> (lista explícita de administradores del piloto para
/// <c>/admin</c>: tenant piloto, canal con credenciales y remitente de Telegram); vacía, nadie es administrador.
/// </para>
/// </summary>
public sealed record TelegramWorkerSettings
{
    public const string SectionPath = "Telegram:Worker";

    /// <summary>Tipos de job con implementación real que el worker puede reclamar.</summary>
    public static readonly IReadOnlyList<JobType> SupportedJobTypes =
    [
        JobType.ProcessWebhookEvent,
        JobType.ProcessInboundMessage,
        JobType.SendOutboundMessage,
    ];

    /// <summary>Espera antes de reintentar un job recuperado.</summary>
    public static readonly TimeSpan RecoveryRetryDelay = TimeSpan.FromSeconds(30);

    /// <summary>Margen para transacciones, validaciones y reintentos locales sobre el tiempo de IA y HTTP.</summary>
    public static readonly TimeSpan ProcessingMargin = TimeSpan.FromMinutes(2);

    public bool Enabled { get; init; }

    public TimeSpan PollingDelay { get; init; } = TimeSpan.FromSeconds(2);

    public TimeSpan FailureDelay { get; init; } = TimeSpan.FromSeconds(10);

    public TimeSpan RecoveryInterval { get; init; } = TimeSpan.FromSeconds(60);

    public TimeSpan StaleThreshold { get; init; } = TimeSpan.FromMinutes(5);

    public TimeSpan TelegramHttpTimeout { get; init; } = TimeSpan.FromSeconds(30);

    public string? FallbackModel { get; init; }

    public LlmGenerationOptions? Generation { get; init; }

    public JobClaimFilter? ClaimFilter { get; init; }

    public IReadOnlyList<TelegramBotBinding> Credentials { get; init; } = [];

    /// <summary>Administradores del piloto autorizados para <c>/admin</c> (vacía por defecto: falla cerrado).</summary>
    public IReadOnlyList<TelegramAdminEntry> Admins { get; init; } = [];

    /// <summary>Carga y valida la configuración. Devuelve un valor deshabilitado si no hay opt-in explícito.</summary>
    public static TelegramWorkerSettings Load(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var section = configuration.GetSection(SectionPath);
        var enabledValue = section["Enabled"];
        if (string.IsNullOrWhiteSpace(enabledValue))
        {
            return new TelegramWorkerSettings();
        }

        if (!bool.TryParse(enabledValue, out var enabled))
        {
            throw Invalid("Enabled debe ser 'true' o 'false'.");
        }

        if (!enabled)
        {
            return new TelegramWorkerSettings();
        }

        var polling = ReadInt(section, "PollingDelayMilliseconds", 2000, 50, 60_000);
        var failure = ReadInt(section, "FailureDelayMilliseconds", 10_000, 50, 300_000);
        var recovery = ReadInt(section, "RecoveryIntervalMilliseconds", 60_000, 50, 3_600_000);
        var stale = ReadInt(section, "StaleThresholdSeconds", 300, 1, 3600);
        var httpTimeout = ReadInt(section, "TelegramHttpTimeoutSeconds", 30, 1, 60);
        var attemptTimeout = ReadInt(
            section, "Llm:AttemptTimeoutSeconds", LlmGenerationOptions.DefaultAttemptTimeoutSeconds, 1, 300);
        var budget = ReadInt(
            section, "Llm:GenerationBudgetSeconds", LlmGenerationOptions.DefaultGenerationBudgetSeconds, 1, 600);

        LlmGenerationOptions generation;
        try
        {
            generation = LlmGenerationOptions.Create(attemptTimeout, budget);
        }
        catch (ArgumentException)
        {
            throw Invalid("Los límites de generación de IA no son válidos.");
        }

        // Si la reclamación venciera antes de terminar un procesamiento normal, otro ciclo podría duplicar trabajo.
        var minimumStale = generation.GenerationBudget + TimeSpan.FromSeconds(httpTimeout) + ProcessingMargin;
        if (TimeSpan.FromSeconds(stale) < minimumStale)
        {
            throw Invalid(
                $"StaleThresholdSeconds debe ser al menos {minimumStale.TotalSeconds:0} segundos " +
                "(presupuesto de IA + timeout HTTP + margen).");
        }

        if (string.IsNullOrWhiteSpace(configuration["Gemini:ApiKey"]))
        {
            throw Invalid("Falta Gemini:ApiKey.");
        }

        var tenants = ReadTenants(section.GetSection("PilotTenants"));
        var credentials = ReadCredentials(section.GetSection("Credentials"), tenants);
        var admins = ReadAdmins(section.GetSection("Admins"), credentials);

        var fallbackModel = section["Llm:FallbackModel"];
        if (fallbackModel is not null && fallbackModel.Length > 100)
        {
            throw Invalid("Llm:FallbackModel es demasiado largo.");
        }

        return new TelegramWorkerSettings
        {
            Enabled = true,
            PollingDelay = TimeSpan.FromMilliseconds(polling),
            FailureDelay = TimeSpan.FromMilliseconds(failure),
            RecoveryInterval = TimeSpan.FromMilliseconds(recovery),
            StaleThreshold = TimeSpan.FromSeconds(stale),
            TelegramHttpTimeout = TimeSpan.FromSeconds(httpTimeout),
            FallbackModel = string.IsNullOrWhiteSpace(fallbackModel) ? null : fallbackModel.Trim(),
            Generation = generation,
            ClaimFilter = JobClaimFilter.Create(SupportedJobTypes, tenants),
            Credentials = credentials,
            Admins = admins,
        };
    }

    private static List<Guid> ReadTenants(IConfigurationSection section)
    {
        var entries = ReadIndexed(section, "PilotTenants");
        var tenants = new List<Guid>();
        foreach (var entry in entries)
        {
            if (entry.Value is not { } value ||
                !Guid.TryParse(value, out var tenantId) ||
                tenantId == Guid.Empty ||
                tenants.Contains(tenantId))
            {
                throw Invalid("PilotTenants contiene un tenant inválido o repetido.");
            }

            tenants.Add(tenantId);
        }

        if (tenants.Count is 0 or > JobClaimFilter.MaxTenants)
        {
            throw Invalid($"PilotTenants debe tener entre 1 y {JobClaimFilter.MaxTenants} tenants.");
        }

        return tenants;
    }

    private static List<TelegramBotBinding> ReadCredentials(IConfigurationSection section, List<Guid> pilotTenants)
    {
        var bindings = new List<TelegramBotBinding>();
        foreach (var entry in ReadIndexed(section, "Credentials"))
        {
            var fields = entry.GetChildren().ToArray();
            string[] expected = ["TenantId", "ChannelId", "ExternalAccountId", "BotToken"];
            if (fields.Length != expected.Length ||
                fields.Any(field => !expected.Contains(field.Key, StringComparer.OrdinalIgnoreCase)) ||
                !Guid.TryParse(entry["TenantId"], out var tenantId) ||
                !Guid.TryParse(entry["ChannelId"], out var channelId))
            {
                throw Invalid($"El vínculo de credenciales #{entry.Key} no es válido.");
            }

            var binding = new TelegramBotBinding(
                tenantId, channelId, entry["ExternalAccountId"] ?? string.Empty, entry["BotToken"] ?? string.Empty);
            if (!binding.IsValid || !pilotTenants.Contains(tenantId))
            {
                throw Invalid($"El vínculo de credenciales #{entry.Key} no es válido o no pertenece a un tenant piloto.");
            }

            bindings.Add(binding);
        }

        try
        {
            _ = new ConfiguredTelegramBotTokenResolver(bindings);
        }
        catch (ArgumentException exception)
        {
            // El mensaje del resolvedor no contiene tokens.
            throw Invalid(exception.Message);
        }

        return bindings;
    }

    private static List<TelegramAdminEntry> ReadAdmins(IConfigurationSection section, List<TelegramBotBinding> credentials)
    {
        var admins = new List<TelegramAdminEntry>();
        foreach (var entry in ReadIndexed(section, "Admins"))
        {
            var fields = entry.GetChildren().ToArray();
            string[] expected = ["TenantId", "ChannelId", "SenderId"];
            if (fields.Length != expected.Length ||
                fields.Any(field => !expected.Contains(field.Key, StringComparer.OrdinalIgnoreCase)) ||
                !Guid.TryParse(entry["TenantId"], out var tenantId) ||
                !Guid.TryParse(entry["ChannelId"], out var channelId) ||
                !long.TryParse(entry["SenderId"], NumberStyles.None, CultureInfo.InvariantCulture, out var senderId) ||
                senderId <= 0)
            {
                throw Invalid($"El administrador #{entry.Key} no es válido.");
            }

            // Debe pertenecer a un canal con credenciales configuradas del mismo tenant y no repetirse.
            var admin = new TelegramAdminEntry(tenantId, channelId, senderId);
            if (!credentials.Any(binding => binding.TenantId == tenantId && binding.ChannelId == channelId) ||
                admins.Contains(admin))
            {
                throw Invalid($"El administrador #{entry.Key} no corresponde a un canal configurado o está repetido.");
            }

            admins.Add(admin);
        }

        return admins;
    }

    /// <summary>Lee entradas con índices contiguos 0..n-1; cualquier hueco, duplicado o clave no numérica es inválido.</summary>
    private static List<IConfigurationSection> ReadIndexed(IConfigurationSection section, string name)
    {
        var children = section.GetChildren().ToList();
        var seen = new HashSet<int>();
        foreach (var child in children)
        {
            if (!int.TryParse(child.Key, NumberStyles.None, CultureInfo.InvariantCulture, out var index) ||
                child.Key != index.ToString(CultureInfo.InvariantCulture) ||
                !seen.Add(index))
            {
                throw Invalid($"{name} tiene un índice no válido.");
            }
        }

        if (!seen.SetEquals(Enumerable.Range(0, children.Count)))
        {
            throw Invalid($"{name} requiere índices contiguos desde 0.");
        }

        return children.OrderBy(child => int.Parse(child.Key, CultureInfo.InvariantCulture)).ToList();
    }

    private static int ReadInt(IConfigurationSection section, string key, int defaultValue, int min, int max)
    {
        var raw = section[key];
        if (raw is null)
        {
            return defaultValue;
        }

        if (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ||
            value < min || value > max)
        {
            throw Invalid($"{key} debe ser un entero entre {min} y {max}.");
        }

        return value;
    }

    private static InvalidOperationException Invalid(string reason) =>
        new($"Configuración inválida de {SectionPath}: {reason}");
}
