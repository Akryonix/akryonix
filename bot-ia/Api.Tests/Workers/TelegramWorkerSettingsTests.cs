using Akryonix.BotIa.Api.Workers;
using Akryonix.BotIa.Core.Jobs;
using Microsoft.Extensions.Configuration;

namespace Akryonix.BotIa.Api.Tests.Workers;

public class TelegramWorkerSettingsTests
{
    private const string Tenant = "00000000-0000-4000-a000-0000000000a1";
    private const string OtherTenant = "00000000-0000-4000-a000-0000000000b2";
    private const string Channel = "00000000-0000-4000-b000-0000000000a1";
    private const string Token = "1234567:AAAsecreto_de-prueba";

    private static Dictionary<string, string?> Valid() => new()
    {
        ["Telegram:Worker:Enabled"] = "true",
        ["Telegram:Worker:PilotTenants:0"] = Tenant,
        ["Telegram:Worker:Credentials:0:TenantId"] = Tenant,
        ["Telegram:Worker:Credentials:0:ChannelId"] = Channel,
        ["Telegram:Worker:Credentials:0:ExternalAccountId"] = "cuentaA",
        ["Telegram:Worker:Credentials:0:BotToken"] = Token,
        ["Gemini:ApiKey"] = "clave-de-prueba",
    };

    private static TelegramWorkerSettings Load(Dictionary<string, string?> values) =>
        TelegramWorkerSettings.Load(new ConfigurationBuilder().AddInMemoryCollection(values).Build());

    [Fact]
    public void Load_NoConfiguration_IsDisabled() =>
        Assert.False(Load([]).Enabled);

    [Theory]
    [InlineData("false")]
    [InlineData("")]
    public void Load_NotEnabled_IsDisabledEvenWithInvalidRest(string enabled) =>
        Assert.False(Load(new() { ["Telegram:Worker:Enabled"] = enabled, ["Telegram:Worker:PollingDelayMilliseconds"] = "0" }).Enabled);

    [Fact]
    public void Load_ValidConfiguration_AppliesDocumentedDefaults()
    {
        var settings = Load(Valid());

        Assert.True(settings.Enabled);
        Assert.Equal(TimeSpan.FromSeconds(2), settings.PollingDelay);
        Assert.Equal(TimeSpan.FromSeconds(15), settings.Generation!.AttemptTimeout);
        Assert.Equal(TimeSpan.FromSeconds(25), settings.Generation.GenerationBudget);
        Assert.Equal(TelegramWorkerSettings.SupportedJobTypes, settings.ClaimFilter!.Types);
        Assert.DoesNotContain(JobType.ProcessKnowledgeDocument, settings.ClaimFilter.Types);
        Assert.Equal([Guid.Parse(Tenant)], settings.ClaimFilter.TenantIds);
        Assert.Null(settings.FallbackModel);
        Assert.Single(settings.Credentials);
    }

    [Fact]
    public void Load_CustomValues_AreApplied()
    {
        var values = Valid();
        values["Telegram:Worker:PollingDelayMilliseconds"] = "250";
        values["Telegram:Worker:Llm:FallbackModel"] = " modelo-alterno ";
        values["Telegram:Worker:Llm:AttemptTimeoutSeconds"] = "10";
        values["Telegram:Worker:Llm:GenerationBudgetSeconds"] = "20";

        var settings = Load(values);

        Assert.Equal(TimeSpan.FromMilliseconds(250), settings.PollingDelay);
        Assert.Equal("modelo-alterno", settings.FallbackModel);
        Assert.Equal(TimeSpan.FromSeconds(10), settings.Generation!.AttemptTimeout);
    }

    public static TheoryData<string, string?> InvalidChanges => new()
    {
        { "Telegram:Worker:Enabled", "quizas" },
        { "Telegram:Worker:PilotTenants:0", "no-es-guid" },
        { "Telegram:Worker:PilotTenants:0", "00000000-0000-0000-0000-000000000000" },
        { "Telegram:Worker:PilotTenants:2", OtherTenant }, // índice con hueco
        { "Telegram:Worker:PilotTenants:x", OtherTenant },
        { "Telegram:Worker:PollingDelayMilliseconds", "0" },
        { "Telegram:Worker:PollingDelayMilliseconds", "-5" },
        { "Telegram:Worker:PollingDelayMilliseconds", "abc" },
        { "Telegram:Worker:FailureDelayMilliseconds", "0" },
        { "Telegram:Worker:FailureDelayMilliseconds", "99999999" },
        { "Telegram:Worker:StaleThresholdSeconds", "60" }, // por debajo de presupuesto + HTTP + margen
        { "Telegram:Worker:TelegramHttpTimeoutSeconds", "0" },
        { "Telegram:Worker:Llm:AttemptTimeoutSeconds", "0" },
        { "Telegram:Worker:Llm:AttemptTimeoutSeconds", "30" }, // mayor que el presupuesto por defecto
        { "Telegram:Worker:Credentials:0:BotToken", "sin-formato" },
        { "Telegram:Worker:Credentials:0:BotToken", "" },
        { "Telegram:Worker:Credentials:0:ExternalAccountId", "cuenta con espacio" },
        { "Telegram:Worker:Credentials:0:TenantId", OtherTenant }, // no es tenant piloto
        { "Telegram:Worker:Credentials:0:ChannelId", "no-guid" },
        { "Telegram:Worker:Credentials:0:Extra", "x" },
        { "Telegram:Worker:Credentials:1:TenantId", Tenant }, // incompleto: faltan campos
        { "Gemini:ApiKey", "" },
    };

    [Theory]
    [MemberData(nameof(InvalidChanges))]
    public void Load_InvalidEnabledConfiguration_FailsClosedWithoutLeakingSecrets(string key, string? value)
    {
        var values = Valid();
        values[key] = value;

        var exception = Assert.Throws<InvalidOperationException>(() => Load(values));

        Assert.DoesNotContain(Token, exception.Message);
        Assert.DoesNotContain("clave-de-prueba", exception.Message);
    }

    [Fact]
    public void Load_NoPilotTenantsOrNoCredentials_FailsClosed()
    {
        var withoutTenants = Valid();
        withoutTenants.Remove("Telegram:Worker:PilotTenants:0");
        Assert.Throws<InvalidOperationException>(() => Load(withoutTenants));

        var withoutCredentials = Valid()
            .Where(pair => !pair.Key.Contains(":Credentials:"))
            .ToDictionary(pair => pair.Key, pair => pair.Value);
        Assert.Throws<InvalidOperationException>(() => Load(withoutCredentials));
    }

    [Fact]
    public void Load_DuplicateTenantsOrBindings_FailsClosed()
    {
        var duplicateTenant = Valid();
        duplicateTenant["Telegram:Worker:PilotTenants:1"] = Tenant;
        Assert.Throws<InvalidOperationException>(() => Load(duplicateTenant));

        var duplicateBinding = Valid();
        duplicateBinding["Telegram:Worker:Credentials:1:TenantId"] = Tenant;
        duplicateBinding["Telegram:Worker:Credentials:1:ChannelId"] = Channel;
        duplicateBinding["Telegram:Worker:Credentials:1:ExternalAccountId"] = "otraCuenta";
        duplicateBinding["Telegram:Worker:Credentials:1:BotToken"] = "7654321:BBBotro";
        Assert.Throws<InvalidOperationException>(() => Load(duplicateBinding));

        var sharedToken = Valid();
        sharedToken["Telegram:Worker:PilotTenants:1"] = OtherTenant;
        sharedToken["Telegram:Worker:Credentials:1:TenantId"] = OtherTenant;
        sharedToken["Telegram:Worker:Credentials:1:ChannelId"] = "00000000-0000-4000-b000-0000000000b2";
        sharedToken["Telegram:Worker:Credentials:1:ExternalAccountId"] = "cuentaB";
        sharedToken["Telegram:Worker:Credentials:1:BotToken"] = Token;
        var exception = Assert.Throws<InvalidOperationException>(() => Load(sharedToken));
        Assert.DoesNotContain(Token, exception.Message);
    }

    private static Dictionary<string, string?> WithAdmin(string tenant = Tenant, string channel = Channel, string sender = "42")
    {
        var values = Valid();
        values["Telegram:Worker:Admins:0:TenantId"] = tenant;
        values["Telegram:Worker:Admins:0:ChannelId"] = channel;
        values["Telegram:Worker:Admins:0:SenderId"] = sender;
        return values;
    }

    [Fact]
    public void Load_WithoutAdmins_DefaultsToNobody() =>
        Assert.Empty(Load(Valid()).Admins);

    [Fact]
    public void Load_ValidAdmin_IsLoaded()
    {
        var admin = Assert.Single(Load(WithAdmin()).Admins);

        Assert.Equal(Guid.Parse(Tenant), admin.TenantId);
        Assert.Equal(Guid.Parse(Channel), admin.ChannelId);
        Assert.Equal(42, admin.SenderId);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("abc")]
    [InlineData("")]
    public void Load_InvalidAdminSender_Throws(string sender) =>
        Assert.Throws<InvalidOperationException>(() => Load(WithAdmin(sender: sender)));

    [Fact]
    public void Load_AdminOnUnconfiguredChannelOrTenant_Throws()
    {
        Assert.Throws<InvalidOperationException>(() =>
            Load(WithAdmin(channel: "00000000-0000-4000-b000-0000000000b2")));
        Assert.Throws<InvalidOperationException>(() => Load(WithAdmin(tenant: OtherTenant)));
    }

    [Fact]
    public void Load_DuplicateOrExtraFieldAdmin_Throws()
    {
        var duplicate = WithAdmin();
        duplicate["Telegram:Worker:Admins:1:TenantId"] = Tenant;
        duplicate["Telegram:Worker:Admins:1:ChannelId"] = Channel;
        duplicate["Telegram:Worker:Admins:1:SenderId"] = "42";
        Assert.Throws<InvalidOperationException>(() => Load(duplicate));

        var extra = WithAdmin();
        extra["Telegram:Worker:Admins:0:Role"] = "owner";
        Assert.Throws<InvalidOperationException>(() => Load(extra));
    }
}
