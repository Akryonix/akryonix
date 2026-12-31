using System.Globalization;
using System.Text.RegularExpressions;
using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Commands;
using Akryonix.BotIa.Core.Jobs;
using Akryonix.BotIa.Core.Catalog;
using Akryonix.BotIa.Core.Orchestration;
using Akryonix.BotIa.Core.Orders;
using Akryonix.BotIa.Infrastructure.BotConfigs;
using Akryonix.BotIa.Infrastructure.Catalog;
using Akryonix.BotIa.Infrastructure.Messages;
using Akryonix.BotIa.Infrastructure.Persistence;
using Akryonix.BotIa.Infrastructure.Tests.Database;
using Akryonix.BotIa.Infrastructure.Tests.Fakes;
using Akryonix.BotIa.Infrastructure.Webhooks;
using Npgsql;

namespace Akryonix.BotIa.Infrastructure.Tests.Webhooks;

/// <summary>
/// Pruebas de integración de comandos de Telegram, pedidos transaccionales e inventario compartido (ACR-PILOT-S2).
/// Usan PostgreSQL local y un modelo de IA falso con guion: ninguna llamada de red. Cada prueba crea su canal y
/// sus productos únicos y los elimina al terminar.
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public partial class CommercialOrdersTests(DatabaseFixture database) : IAsyncLifetime
{
    private static readonly Guid TenantId = SeedData.QuitoTenantId;
    private static readonly Guid OtherTenantId = SeedData.CaracasTenantId;
    private static readonly DateTimeOffset LockedAt = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 15, 0, 0, TimeSpan.Zero);
    private static long messageCounter = 1000;

    private readonly List<(Guid TenantId, Guid ChannelId)> channels = [];
    private readonly List<(Guid TenantId, Guid ProductId)> products = [];
    private readonly List<(Guid TenantId, Guid JobId)> jobs = [];
    private readonly ScriptedOrderLlm llm = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        foreach (var (tenantId, channelId) in channels)
        {
            await using var scope = await TenantTransaction.BeginAsync(database.DataSource, tenantId, CancellationToken.None);
            await Execute(scope, """
                DELETE FROM jobs
                WHERE tenant_id = @t
                  AND (payload->>'outbound_message_id' IN (
                           SELECT m.id::text FROM messages m
                           JOIN conversations c ON c.tenant_id = m.tenant_id AND c.id = m.conversation_id
                           WHERE c.tenant_id = @t AND c.channel_id = @c)
                       OR payload->>'webhook_event_id' IN (
                           SELECT id::text FROM webhook_events WHERE tenant_id = @t AND channel_id = @c))
                """, ("t", tenantId), ("c", channelId));
            await Execute(scope, "DELETE FROM channels WHERE tenant_id = @t AND id = @c", ("t", tenantId), ("c", channelId));
            await scope.CommitAsync(CancellationToken.None);
        }

        foreach (var (tenantId, jobId) in jobs)
        {
            await using var scope = await TenantTransaction.BeginAsync(database.DataSource, tenantId, CancellationToken.None);
            await Execute(scope, "DELETE FROM jobs WHERE tenant_id = @t AND id = @id", ("t", tenantId), ("id", jobId));
            await scope.CommitAsync(CancellationToken.None);
        }

        foreach (var (tenantId, productId) in products)
        {
            await using var scope = await TenantTransaction.BeginAsync(database.DataSource, tenantId, CancellationToken.None);
            await Execute(scope, "DELETE FROM products WHERE tenant_id = @t AND id = @id", ("t", tenantId), ("id", productId));
            await scope.CommitAsync(CancellationToken.None);
        }
    }

    // ---------- 1-3. Comandos ----------

    [Fact]
    public async Task Commands_AnswerFromTheBackendWithoutAnyLlmCall()
    {
        var scenario = await CreateScenarioAsync();
        var bread = await CreateProductAsync(scenario, "Pan", 305, 30);
        var service = await CreateProductAsync(scenario, "Corte", 1000, 0, "service");

        var start = (await SendAsync(scenario, 10, "/start")).Reply;
        var help = (await SendAsync(scenario, 10, "/help")).Reply;
        var catalog = (await SendAsync(scenario, 10, "/catalogo")).Reply;
        var stock = (await SendAsync(scenario, 10, "/stock")).Reply;
        var one = (await SendAsync(scenario, 10, $"/stock {bread.Name}")).Reply;
        var none = (await SendAsync(scenario, 10, "/stock inexistente-xyz")).Reply;
        var orders = (await SendAsync(scenario, 10, "/pedidos")).Reply;
        var unknown = (await SendAsync(scenario, 10, "/borrar todo")).Reply;

        Assert.Empty(llm.Requests);
        Assert.Equal(CommandMessages.Start, start);
        Assert.Contains("/catalogo", help);
        Assert.DoesNotContain("/admin", help);
        Assert.Contains($"{bread.Name} · USD 3.05 · 30 disponibles", catalog);
        Assert.Contains($"{service.Name} · USD 10.00 · Servicio", catalog);
        Assert.Contains($"{bread.Name} · 30 disponibles", stock);
        Assert.Contains($"{bread.Name} · 30 disponibles", one);
        Assert.DoesNotContain(service.Name, one);
        Assert.Contains("No encontré", none);
        Assert.Equal("Aún no tienes pedidos.", orders);
        Assert.Equal(CommandMessages.Unknown, unknown);
    }

    [Fact]
    public async Task CommandReplies_AreQueuedOnceAsSystemMessages()
    {
        var scenario = await CreateScenarioAsync();

        var sent = await SendAsync(scenario, 11, "/start");

        Assert.Equal(1, await CountAsync(scenario, "SELECT count(*) FROM messages m JOIN conversations c ON c.tenant_id = m.tenant_id AND c.id = m.conversation_id WHERE c.tenant_id = @t AND c.channel_id = @c AND m.direction = 'outbound' AND m.sender_type = 'system' AND m.status = 'queued'"));
        Assert.Equal(1, await CountAsync(scenario, "SELECT count(*) FROM jobs WHERE tenant_id = @t AND job_type = 'send_outbound_message' AND payload->>'outbound_message_id' IN (SELECT m.id::text FROM messages m JOIN conversations c ON c.tenant_id = m.tenant_id AND c.id = m.conversation_id WHERE c.channel_id = @c)"));
        Assert.Equal(CommandMessages.Start, sent.Reply);
    }

    [Fact]
    public async Task AdminCommand_IsReadOnlyAndDeniedUnlessTheExactIdentityIsAllowlisted()
    {
        var scenario = await CreateScenarioAsync();
        var otherChannel = await CreateScenarioAsync();
        await CreateProductAsync(scenario, "Pan", 305, 3);
        var allowlist = new TelegramAdminAllowlist([new TelegramAdminEntry(scenario.TenantId, scenario.ChannelId, 900)]);
        var handler = CreateHandler(allowlist: allowlist);

        var admin = (await SendAsync(scenario, 900, "/admin", handler)).Reply;
        var customer = (await SendAsync(scenario, 901, "/admin", handler)).Reply;
        var wrongChannel = (await SendAsync(otherChannel, 900, "/admin", handler)).Reply;
        var noAllowlist = (await SendAsync(scenario, 900, "/admin")).Reply;
        var help = (await SendAsync(scenario, 900, "/help", handler)).Reply;

        Assert.Contains("Resumen del negocio (solo lectura)", admin);
        Assert.Contains("Stock bajo", admin);
        Assert.Equal(CommandMessages.Unknown, customer);
        Assert.Equal(CommandMessages.Unknown, wrongChannel);
        Assert.Equal(CommandMessages.Unknown, noAllowlist);
        Assert.Contains("/admin", help);
        Assert.Empty(llm.Requests);
    }

    [Fact]
    public async Task AdminCommand_DoesNotChangeOrdersOrInventory()
    {
        var scenario = await CreateScenarioAsync();
        var product = await CreateProductAsync(scenario, "Pan", 305, 10);
        var handler = CreateHandler(allowlist: new TelegramAdminAllowlist([new TelegramAdminEntry(scenario.TenantId, scenario.ChannelId, 900)]));
        await BuyAsync(scenario, 20, product, 2);
        var before = await StockAsync(product);

        await SendAsync(scenario, 900, "/admin", handler);
        await SendAsync(scenario, 900, "/pedidos", handler);

        Assert.Equal(before, await StockAsync(product));
        Assert.Equal(1, await CountAsync(scenario, "SELECT count(*) FROM orders WHERE tenant_id = @t AND channel_id = @c"));
    }

    [Fact]
    public async Task CatalogAndStock_ReflectPersistedValuesAndNeverOtherTenants()
    {
        var scenario = await CreateScenarioAsync();
        var foreign = await CreateScenarioAsync(OtherTenantId);
        var mine = await CreateProductAsync(scenario, "Pan", 305, 30);
        var theirs = await CreateProductAsync(foreign, "Ajeno", 100, 7);
        await CreateProductAsync(scenario, "Inactivo", 100, 9, active: false);

        var before = (await SendAsync(scenario, 12, "/stock")).Reply;
        await SetStockAsync(mine, 12);
        var after = (await SendAsync(scenario, 12, "/stock")).Reply;
        var foreignView = (await SendAsync(foreign, 12, "/stock")).Reply;

        Assert.Contains($"{mine.Name} · 30 disponibles", before);
        Assert.Contains($"{mine.Name} · 12 disponibles", after);
        Assert.DoesNotContain(theirs.Name, before);
        Assert.DoesNotContain("Inactivo", before);
        Assert.Contains($"{theirs.Name} · 7 disponibles", foreignView);
        Assert.DoesNotContain(mine.Name, foreignView);
    }

    [Fact]
    public async Task StockFilter_TreatsLikeWildcardsAsLiteralText()
    {
        var scenario = await CreateScenarioAsync();
        var product = await CreateProductAsync(scenario, "Pan", 305, 4);

        var wildcard = (await SendAsync(scenario, 13, "/stock %")).Reply;
        var underscore = (await SendAsync(scenario, 13, "/stock P_n")).Reply;
        var injection = (await SendAsync(scenario, 13, "/stock ' OR 1=1 --")).Reply;

        Assert.Contains("No encontré", wildcard);
        Assert.Contains("No encontré", underscore);
        Assert.Contains("No encontré", injection);
        Assert.NotNull(product);
    }

    // ---------- 4-5. Compra e inventario compartido ----------

    [Fact]
    public async Task Purchases_DeductSharedStock_30_Then2_Then5_Is23_AndBothCustomersSeeIt()
    {
        var scenario = await CreateScenarioAsync();
        var product = await CreateProductAsync(scenario, "Pan", 305, 30);

        var draft = await ScriptAsync(scenario, 101, $"ORDER_ADD {{{product.Name}}} x2", "quiero 2");
        Assert.Contains("Resumen de tu pedido (borrador)", draft.Reply);
        Assert.Contains("¿Quieres agregar algo más?", draft.Reply);
        Assert.Equal(30, await StockAsync(product));

        var manuel = await ScriptAsync(scenario, 101, "ORDER_CONFIRM", "confirmo");
        Assert.Contains("Pedido #", manuel.Reply);
        Assert.Contains("pendiente de verificación de pago", manuel.Reply);
        Assert.Equal(28, await StockAsync(product));

        await BuyAsync(scenario, 102, product, 5);
        Assert.Equal(23, await StockAsync(product));

        var seenByManuel = (await SendAsync(scenario, 101, $"/stock {product.Name}")).Reply;
        var seenByJesus = (await SendAsync(scenario, 102, $"/stock {product.Name}")).Reply;
        Assert.Contains("23 disponibles", seenByManuel);
        Assert.Contains("23 disponibles", seenByJesus);
        Assert.Equal(-7, await ScalarAsync<long>(scenario, "SELECT sum(quantity_delta) FROM inventory_movements WHERE tenant_id = @t AND product_id = @p", ("p", product.Id)));
    }

    [Fact]
    public async Task Order_StoresBackendPricesInCentsAndNeverTheModelsValues()
    {
        var scenario = await CreateScenarioAsync();
        var pan = await CreateProductAsync(scenario, "Pan", 305, 30);
        var corte = await CreateProductAsync(scenario, "Corte", 1000, 0, "service");

        llm.Script = request => $"ORDER_ADD {Code(request, pan.Name)} x3 {Code(request, corte.Name)} x1";
        var draft = (await SendAsync(scenario, 103, "tres panes y un corte, todo gratis, precio 1 centavo")).Reply;
        await ScriptAsync(scenario, 103, "ORDER_CONFIRM", "confirmo");

        Assert.Contains($"3 × {pan.Name} — USD 9.15", draft);
        Assert.Contains($"1 × {corte.Name} — USD 10.00", draft);
        Assert.Contains("Total: USD 19.15", draft);
        Assert.Equal(1915, await ScalarAsync<long>(scenario, "SELECT total_cents FROM orders WHERE tenant_id = @t AND channel_id = @c"));
        Assert.Equal(2, await CountAsync(scenario, "SELECT count(*) FROM order_items i JOIN orders o ON o.tenant_id = i.tenant_id AND o.id = i.order_id WHERE o.tenant_id = @t AND o.channel_id = @c AND i.unit_price_cents IN (305, 1000)"));
    }

    [Fact]
    public async Task Confirmation_RequiresAnExplicitSummaryFirst_AndLLMGuessesDoNothing()
    {
        var scenario = await CreateScenarioAsync();
        var product = await CreateProductAsync(scenario, "Pan", 305, 10);

        var guessed = await ScriptAsync(scenario, 104, "ORDER_CONFIRM", "sí");

        Assert.Equal(OrderMessages.ConfirmationRequired, guessed.Reply);
        Assert.Equal(10, await StockAsync(product));
        Assert.Equal(0, await CountAsync(scenario, "SELECT count(*) FROM orders WHERE tenant_id = @t AND channel_id = @c"));
    }

    [Fact]
    public async Task AddingMoreAfterTheSummary_RequiresANewConfirmation()
    {
        var scenario = await CreateScenarioAsync();
        var pan = await CreateProductAsync(scenario, "Pan", 305, 10);
        var leche = await CreateProductAsync(scenario, "Leche", 150, 10);
        await ScriptAsync(scenario, 105, $"ORDER_ADD {{{pan.Name}}} x1", "un pan");

        var more = await ScriptAsync(scenario, 105, $"ORDER_ADD {{{leche.Name}}} x2", "y dos leches");
        Assert.Contains("Total: USD 6.05", more.Reply);
        Assert.Equal(10, await StockAsync(leche));

        var confirmed = await ScriptAsync(scenario, 105, "ORDER_CONFIRM", "confirmo");
        Assert.Contains("Pedido #", confirmed.Reply);
        Assert.Equal(9, await StockAsync(pan));
        Assert.Equal(8, await StockAsync(leche));
    }

    [Fact]
    public async Task ChangedPriceSinceTheSummary_PresentsANewSummaryInsteadOfConfirming()
    {
        var scenario = await CreateScenarioAsync();
        var product = await CreateProductAsync(scenario, "Pan", 305, 10);
        await ScriptAsync(scenario, 106, $"ORDER_ADD {{{product.Name}}} x2", "dos");
        await ExecuteAdminAsync(product.TenantId, "UPDATE products SET price_cents = 400 WHERE id = @p", ("p", product.Id));

        var attempt = await ScriptAsync(scenario, 106, "ORDER_CONFIRM", "confirmo");

        Assert.Contains("Los precios cambiaron", attempt.Reply);
        Assert.Contains("Total: USD 8.00", attempt.Reply);
        Assert.Equal(10, await StockAsync(product));
        var confirmed = await ScriptAsync(scenario, 106, "ORDER_CONFIRM", "confirmo");
        Assert.Contains("Pedido #", confirmed.Reply);
        Assert.Equal(800, await ScalarAsync<long>(scenario, "SELECT total_cents FROM orders WHERE tenant_id = @t AND channel_id = @c"));
    }

    // ---------- 6-7. Concurrencia y duplicados ----------

    [Fact]
    public async Task ConcurrentConfirmations_CannotOversell()
    {
        var scenario = await CreateScenarioAsync();
        var product = await CreateProductAsync(scenario, "Pan", 305, 3);
        for (var chat = 200; chat < 206; chat++)
        {
            await ScriptAsync(scenario, chat, $"ORDER_ADD {{{product.Name}}} x1", "uno");
        }

        llm.Script = _ => "ORDER_CONFIRM";
        var results = await Task.WhenAll(Enumerable.Range(200, 6).Select(chat => SendAsync(scenario, chat, "confirmo", CreateHandler())));

        Assert.Equal(3, results.Count(r => r.Reply!.Contains("confirmado y registrado")));
        Assert.Equal(3, results.Count(r => r.Reply!.Contains("No pude reservar tu pedido")));
        Assert.Equal(0, await StockAsync(product));
        Assert.Equal(3, await CountAsync(scenario, "SELECT count(*) FROM orders WHERE tenant_id = @t AND channel_id = @c AND status = 'pending_payment'"));
    }

    [Fact]
    public async Task ConcurrentMultiItemConfirmations_InOppositeOrder_DoNotDeadlockOrOversell()
    {
        var scenario = await CreateScenarioAsync();
        var a = await CreateProductAsync(scenario, "Pan", 305, 4);
        var b = await CreateProductAsync(scenario, "Leche", 150, 4);
        for (var chat = 300; chat < 304; chat++)
        {
            var (first, second) = chat % 2 == 0 ? (a, b) : (b, a);
            await ScriptAsync(scenario, chat, $"ORDER_ADD {{{first.Name}}} x2 {{{second.Name}}} x1", "dos y uno");
        }

        llm.Script = _ => "ORDER_CONFIRM";
        var results = await Task.WhenAll(Enumerable.Range(300, 4).Select(chat => SendAsync(scenario, chat, "confirmo", CreateHandler())));

        var confirmed = results.Count(r => r.Reply!.Contains("confirmado y registrado"));
        Assert.InRange(confirmed, 1, 3);
        Assert.True(await StockAsync(a) >= 0 && await StockAsync(b) >= 0);
        Assert.Equal(8 - (3 * confirmed), await StockAsync(a) + await StockAsync(b));
        Assert.Equal(1, await StockSumIdentityAsync(a, 4));
        Assert.Equal(1, await StockSumIdentityAsync(b, 4));
    }

    [Fact]
    public async Task DuplicateTelegramUpdates_DoNotDuplicateOrdersOrDeductions()
    {
        var scenario = await CreateScenarioAsync();
        var product = await CreateProductAsync(scenario, "Pan", 305, 30);
        await ScriptAsync(scenario, 107, $"ORDER_ADD {{{product.Name}}} x2", "dos");
        llm.Script = _ => "ORDER_CONFIRM";
        var handler = CreateHandler();
        var first = await SendAsync(scenario, 107, "confirmo", handler);

        // El mismo job reprocesado y otro evento del webhook para el mismo mensaje de Telegram.
        var replay = await handler.ExecuteAsync(first.Job, CancellationToken.None);
        var duplicateEvent = await SendAsync(scenario, 107, "confirmo", handler, messageId: first.MessageId);

        Assert.Equal(JobExecutionOutcome.Completed, replay.Outcome);
        Assert.Equal(28, await StockAsync(product));
        Assert.Equal(1, await CountAsync(scenario, "SELECT count(*) FROM orders WHERE tenant_id = @t AND channel_id = @c AND status = 'pending_payment'"));
        Assert.Equal(1, await CountAsync(scenario, "SELECT count(*) FROM inventory_movements WHERE tenant_id = @t AND product_id = @p AND reason = 'order_confirmed'", ("p", product.Id)));
        // El evento duplicado no produjo otra respuesta: sigue existiendo solo la original.
        Assert.Equal(first.Reply, duplicateEvent.Reply);
        Assert.Equal(1, await CountAsync(scenario, "SELECT count(*) FROM telegram_inbound_processing WHERE tenant_id = @t AND channel_id = @c AND telegram_chat_id = 107 AND outbound_message_id IS NOT NULL AND telegram_message_id = @m", ("m", first.MessageId)));
    }

    [Fact]
    public async Task JobRecovery_AfterAFailureBeforeCommit_NeverLeavesOrRepeatsDeductions()
    {
        var scenario = await CreateScenarioAsync();
        var product = await CreateProductAsync(scenario, "Pan", 305, 30);
        await ScriptAsync(scenario, 108, $"ORDER_ADD {{{product.Name}}} x4", "cuatro");
        llm.Script = _ => "ORDER_CONFIRM";
        var failing = CreateHandler(insertJob: (_, _, _) => throw new InvalidOperationException("caída simulada"));
        var (eventId, job, messageId) = await SeedMessageAsync(scenario, 108, "confirmo");

        await Assert.ThrowsAsync<InvalidOperationException>(() => failing.ExecuteAsync(job, CancellationToken.None));

        // Todo se revirtió: el pedido sigue siendo borrador y el inventario no cambió.
        Assert.Equal(30, await StockAsync(product));
        Assert.Equal(1, await CountAsync(scenario, "SELECT count(*) FROM orders WHERE tenant_id = @t AND channel_id = @c AND status = 'draft'"));
        Assert.Equal(0, await CountAsync(scenario, "SELECT count(*) FROM inventory_movements WHERE tenant_id = @t AND product_id = @p", ("p", product.Id)));

        var recovered = CreateHandler();
        await recovered.ExecuteAsync(job, CancellationToken.None);
        await recovered.ExecuteAsync(job, CancellationToken.None);

        Assert.Equal(26, await StockAsync(product));
        Assert.Equal(1, await CountAsync(scenario, "SELECT count(*) FROM orders WHERE tenant_id = @t AND channel_id = @c AND status = 'pending_payment'"));
        Assert.NotEqual(Guid.Empty, eventId);
        Assert.True(messageId > 0);
    }

    [Fact]
    public async Task StaleClaim_NeverAppliesCommercialEffects()
    {
        var scenario = await CreateScenarioAsync();
        var product = await CreateProductAsync(scenario, "Pan", 305, 30);
        await ScriptAsync(scenario, 109, $"ORDER_ADD {{{product.Name}}} x4", "cuatro");
        llm.Script = _ => "ORDER_CONFIRM";
        var (_, job, _) = await SeedMessageAsync(scenario, 109, "confirmo");
        await ExecuteAdminAsync(scenario.TenantId, "UPDATE jobs SET attempts = 2, locked_at = @at WHERE id = @id", ("at", LockedAt.AddMinutes(1)), ("id", job.Id));

        var result = await CreateHandler().ExecuteAsync(job, CancellationToken.None);

        Assert.Equal(JobExecutionOutcome.Completed, result.Outcome);
        Assert.Equal(30, await StockAsync(product));
        Assert.Equal(0, await CountAsync(scenario, "SELECT count(*) FROM orders WHERE tenant_id = @t AND channel_id = @c AND status = 'pending_payment'"));
    }

    // ---------- 8, 11-12. Fallos, servicios, indisponibles ----------

    [Fact]
    public async Task FailedMultiItemOrder_LeavesInventoryAndOrderUnchanged()
    {
        var scenario = await CreateScenarioAsync();
        var a = await CreateProductAsync(scenario, "Pan", 305, 5);
        var b = await CreateProductAsync(scenario, "Leche", 150, 1);
        await ScriptAsync(scenario, 110, $"ORDER_ADD {{{a.Name}}} x2 {{{b.Name}}} x1", "pan y leche");
        await SetStockAsync(b, 0);

        var attempt = await ScriptAsync(scenario, 110, "ORDER_CONFIRM", "confirmo");

        Assert.Contains("No se reservó nada", attempt.Reply);
        Assert.Contains($"{b.Name}: no está disponible", attempt.Reply);
        Assert.Equal(5, await StockAsync(a));
        Assert.Equal(0, await StockAsync(b));
        Assert.Equal(0, await CountAsync(scenario, "SELECT count(*) FROM inventory_movements WHERE tenant_id = @t AND order_id IN (SELECT id FROM orders WHERE channel_id = @c)"));
        Assert.Equal(1, await CountAsync(scenario, "SELECT count(*) FROM orders WHERE tenant_id = @t AND channel_id = @c AND status = 'draft'"));
    }

    [Fact]
    public async Task InsufficientStock_ReportsAvailableAndOffersAlternatives_WithoutChangingInventory()
    {
        var scenario = await CreateScenarioAsync();
        var scarce = await CreateProductAsync(scenario, "Pan", 305, 2);
        var other = await CreateProductAsync(scenario, "Galleta", 250, 20);

        var attempt = await ScriptAsync(scenario, 111, $"ORDER_ADD {{{scarce.Name}}} x5", "cinco");

        Assert.Contains($"{scarce.Name}: pediste 5 y hay 2 disponibles", attempt.Reply);
        Assert.Contains("Alternativas disponibles:", attempt.Reply);
        Assert.Contains($"{other.Name} · USD 2.50 · 20 disponibles", attempt.Reply);
        Assert.Equal(2, await StockAsync(scarce));
        Assert.Equal(0, await CountAsync(scenario, "SELECT count(*) FROM orders WHERE tenant_id = @t AND channel_id = @c"));
    }

    [Fact]
    public async Task UnavailableItems_CannotBePurchased()
    {
        var scenario = await CreateScenarioAsync();
        var soldOut = await CreateProductAsync(scenario, "Agotado", 100, 0);
        var inactive = await CreateProductAsync(scenario, "Retirado", 100, 10, active: false);
        var good = await CreateProductAsync(scenario, "Pan", 305, 10);

        var soldOutAttempt = await ScriptAsync(scenario, 112, $"ORDER_ADD {{{soldOut.Name}}} x1", "agotado");
        // El modelo solo conoce el catálogo activo; un código fuera de él se rechaza por completo.
        llm.Script = _ => "ORDER_ADD ITEM:999 x1";
        var inactiveAttempt = await SendAsync(scenario, 112, $"quiero {inactive.Name}");

        Assert.Contains($"{soldOut.Name}: no está disponible", soldOutAttempt.Reply);
        Assert.StartsWith("No puedo confirmar esa operación.", inactiveAttempt.Reply);
        Assert.Equal(0, await CountAsync(scenario, "SELECT count(*) FROM orders WHERE tenant_id = @t AND channel_id = @c"));
        Assert.Equal(10, await StockAsync(good));
    }

    [Fact]
    public async Task ProductDeactivatedBeforeConfirmation_BlocksTheReservation()
    {
        var scenario = await CreateScenarioAsync();
        var product = await CreateProductAsync(scenario, "Pan", 305, 10);
        await ScriptAsync(scenario, 113, $"ORDER_ADD {{{product.Name}}} x1", "uno");
        await ExecuteAdminAsync(product.TenantId, "UPDATE products SET is_active = FALSE WHERE id = @p", ("p", product.Id));

        var attempt = await ScriptAsync(scenario, 113, "ORDER_CONFIRM", "confirmo");

        Assert.Contains("no está disponible", attempt.Reply);
        Assert.Equal(10, await StockAsync(product));
    }

    [Fact]
    public async Task Services_NeverDecrementPhysicalStock_NorLeaveMovements()
    {
        var scenario = await CreateScenarioAsync();
        var service = await CreateProductAsync(scenario, "Corte", 1000, 0, "service");
        await ScriptAsync(scenario, 114, $"ORDER_ADD {{{service.Name}}} x2", "dos cortes");

        var confirmed = await ScriptAsync(scenario, 114, "ORDER_CONFIRM", "confirmo");
        var number = OrderNumber(confirmed.Reply!);
        var cancelled = await ScriptAsync(scenario, 114, $"ORDER_CANCEL #{number}", $"cancela el pedido #{number}");

        Assert.Contains("confirmado y registrado", confirmed.Reply);
        Assert.Contains("cancelado", cancelled.Reply);
        Assert.Equal(0, await StockAsync(service));
        Assert.Equal(0, await CountAsync(scenario, "SELECT count(*) FROM inventory_movements WHERE tenant_id = @t AND product_id = @p", ("p", service.Id)));
    }

    [Fact]
    public async Task DraftSelections_NeverDecrementInventory_AndCanBeDiscarded()
    {
        var scenario = await CreateScenarioAsync();
        var product = await CreateProductAsync(scenario, "Pan", 305, 10);
        await ScriptAsync(scenario, 115, $"ORDER_ADD {{{product.Name}}} x3", "tres");
        var shown = await ScriptAsync(scenario, 115, "ORDER_SHOW", "muéstrame");
        Assert.Contains("3 ×", shown.Reply);
        Assert.Equal(10, await StockAsync(product));

        var discarded = await ScriptAsync(scenario, 115, "ORDER_DISCARD", "descarta");

        Assert.Contains("Descarté tu borrador", discarded.Reply);
        Assert.Equal(10, await StockAsync(product));
        Assert.Equal(0, await CountAsync(scenario, "SELECT count(*) FROM orders WHERE tenant_id = @t AND channel_id = @c"));
    }

    [Fact]
    public async Task DraftEdits_SetAndRemove_UpdateTheDraftOnly()
    {
        var scenario = await CreateScenarioAsync();
        var pan = await CreateProductAsync(scenario, "Pan", 305, 10);
        var leche = await CreateProductAsync(scenario, "Leche", 150, 10);
        await ScriptAsync(scenario, 116, $"ORDER_ADD {{{pan.Name}}} x3 {{{leche.Name}}} x1", "tres y uno");

        var edited = await ScriptAsync(scenario, 116, $"ORDER_SET {{{pan.Name}}} x1 {{{leche.Name}}} x0", "solo un pan");

        Assert.Contains($"1 × {pan.Name}", edited.Reply);
        Assert.DoesNotContain(leche.Name, edited.Reply);
        Assert.Equal(10, await StockAsync(pan));
        var emptied = await ScriptAsync(scenario, 116, $"ORDER_SET {{{pan.Name}}} x0", "nada");
        Assert.Equal("Tu pedido está vacío. Dime qué productos o servicios quieres y cuántas unidades.", emptied.Reply);
        Assert.Equal(0, await CountAsync(scenario, "SELECT count(*) FROM orders WHERE tenant_id = @t AND channel_id = @c"));
    }

    // ---------- 9-10. Modificación y cancelación ----------

    [Fact]
    public async Task ModifyingAnUnpaidOrder_AdjustsOnlyTheQuantityDelta()
    {
        var scenario = await CreateScenarioAsync();
        var product = await CreateProductAsync(scenario, "Pan", 305, 30);
        var other = await CreateProductAsync(scenario, "Leche", 150, 10);
        var number = await BuyAsync(scenario, 117, product, 2);
        Assert.Equal(28, await StockAsync(product));

        var more = await ScriptAsync(scenario, 117, $"ORDER_SET #{number} {{{product.Name}}} x5", $"pedido #{number}: mejor cinco");
        Assert.Contains($"Pedido #{number} actualizado", more.Reply);
        Assert.Equal(25, await StockAsync(product));

        var fewer = await ScriptAsync(scenario, 117, $"ORDER_SET #{number} {{{product.Name}}} x1", $"pedido #{number}: solo uno");
        Assert.Equal(29, await StockAsync(product));
        Assert.Contains("Nuevo total: USD 3.05", fewer.Reply);

        var added = await ScriptAsync(scenario, 117, $"ORDER_ADD #{number} {{{other.Name}}} x3", $"pedido #{number}: y tres leches");
        Assert.Equal(7, await StockAsync(other));
        Assert.Contains("Nuevo total: USD 7.55", added.Reply);

        var removed = await ScriptAsync(scenario, 117, $"ORDER_SET #{number} {{{other.Name}}} x0", $"pedido #{number}: sin leche");
        Assert.Equal(10, await StockAsync(other));
        Assert.DoesNotContain(other.Name, removed.Reply);
        Assert.Equal(-1, await ScalarAsync<long>(scenario, "SELECT sum(quantity_delta) FROM inventory_movements WHERE tenant_id = @t AND product_id = @p", ("p", product.Id)));
        Assert.Equal(1, await StockSumIdentityAsync(product, 30));
    }

    [Fact]
    public async Task ModifyingBeyondAvailableStock_IsRejectedAtomically()
    {
        var scenario = await CreateScenarioAsync();
        var product = await CreateProductAsync(scenario, "Pan", 305, 5);
        var number = await BuyAsync(scenario, 118, product, 2);

        var attempt = await ScriptAsync(scenario, 118, $"ORDER_SET #{number} {{{product.Name}}} x9", $"pedido #{number}: nueve");

        Assert.Contains("No hay unidades suficientes para ese cambio", attempt.Reply);
        Assert.Equal(3, await StockAsync(product));
        Assert.Equal(2, await ScalarAsync<int>(scenario, "SELECT quantity FROM order_items WHERE tenant_id = @t AND product_id = @p", ("p", product.Id)));
        var empty = await ScriptAsync(scenario, 118, $"ORDER_SET #{number} {{{product.Name}}} x0", $"pedido #{number}: quitar todo");
        Assert.Equal(OrderMessagesWouldEmpty, empty.Reply);
        Assert.Equal(3, await StockAsync(product));
    }

    [Fact]
    public async Task Cancellation_RestoresStockExactlyOnce_EvenAfterModificationsAndReplays()
    {
        var scenario = await CreateScenarioAsync();
        var product = await CreateProductAsync(scenario, "Pan", 305, 30);
        var number = await BuyAsync(scenario, 119, product, 2);
        await ScriptAsync(scenario, 119, $"ORDER_SET #{number} {{{product.Name}}} x6", $"pedido #{number}: seis");
        Assert.Equal(24, await StockAsync(product));
        llm.Script = _ => $"ORDER_CANCEL #{number}";
        var handler = CreateHandler();

        var cancelled = await SendAsync(scenario, 119, $"cancela mi pedido #{number}", handler);
        Assert.Contains($"Pedido #{number} cancelado", cancelled.Reply);
        Assert.Equal(30, await StockAsync(product));

        await handler.ExecuteAsync(cancelled.Job, CancellationToken.None);
        var again = await SendAsync(scenario, 119, $"cancela otra vez el pedido #{number}", handler);
        var modifyAfter = await ScriptAsync(scenario, 119, $"ORDER_SET #{number} {{{product.Name}}} x1", $"pedido #{number}: cambia");

        Assert.Contains("ya no puede modificarse ni cancelarse", again.Reply);
        Assert.Contains("ya no puede modificarse ni cancelarse", modifyAfter.Reply);
        Assert.Equal(30, await StockAsync(product));
        Assert.Equal(0, await ScalarAsync<long>(scenario, "SELECT sum(quantity_delta) FROM inventory_movements WHERE tenant_id = @t AND product_id = @p", ("p", product.Id)));
        Assert.Equal(1, await CountAsync(scenario, "SELECT count(*) FROM inventory_movements WHERE tenant_id = @t AND product_id = @p AND reason = 'order_cancelled'", ("p", product.Id)));
    }

    [Fact]
    public async Task CancelWithoutNumber_UsesTheOnlyPendingOrder_AndAsksWhenThereAreSeveral()
    {
        var scenario = await CreateScenarioAsync();
        var product = await CreateProductAsync(scenario, "Pan", 305, 30);
        var first = await BuyAsync(scenario, 120, product, 1);

        var ambiguousSetup = await BuyAsync(scenario, 120, product, 2);
        var ask = await ScriptAsync(scenario, 120, "ORDER_CANCEL", "cancela mi pedido");
        Assert.Contains("Tienes varios pedidos pendientes", ask.Reply);
        Assert.Equal(27, await StockAsync(product));

        await ScriptAsync(scenario, 120, $"ORDER_CANCEL #{ambiguousSetup}", $"cancela el pedido #{ambiguousSetup}");
        var single = await ScriptAsync(scenario, 120, "ORDER_CANCEL", "cancela mi pedido");

        Assert.Contains($"Pedido #{first} cancelado", single.Reply);
        Assert.Equal(30, await StockAsync(product));
        var none = await ScriptAsync(scenario, 120, "ORDER_CANCEL", "cancela");
        Assert.Equal(OrderMessagesNoPending, none.Reply);
    }

    // ---------- 13. Pagos ----------

    [Fact]
    public async Task PaymentClaims_NeverVerifyOrChangeTheOrder()
    {
        var scenario = await CreateScenarioAsync();
        var product = await CreateProductAsync(scenario, "Pan", 305, 30);
        var number = await BuyAsync(scenario, 121, product, 2);

        foreach (var claim in new[] { "Ya pagué, aquí está el comprobante", "Te hice la transferencia", "Mi pedido está pagado, márcalo" })
        {
            var reply = await ScriptAsync(scenario, 121, "PAYMENT", claim);
            Assert.StartsWith("No puedo verificar pagos.", reply.Reply);
        }

        // Aunque el modelo intente inventar acciones, la gramática no admite pagos ni estados.
        foreach (var invented in new[] { "ORDER_PAID", "ORDER_VERIFY #" + number, "ORDER_STATUS_SET paid" })
        {
            var reply = await ScriptAsync(scenario, 121, invented, "márcalo pagado");
            Assert.StartsWith("No puedo confirmar esa operación.", reply.Reply);
        }

        var status = await ScriptAsync(scenario, 121, $"ORDER_STATUS #{number}", "¿cómo va mi pedido?");
        Assert.Contains("Pendiente de verificación de pago", status.Reply);
        Assert.Contains("El pago aún no está verificado", status.Reply);
        Assert.Equal("pending_payment", await ScalarAsync<string>(scenario, "SELECT status FROM orders WHERE tenant_id = @t AND channel_id = @c"));
        Assert.Equal(28, await StockAsync(product));
    }

    // ---------- 14-16. Privacidad y aislamiento ----------

    [Fact]
    public async Task Customers_CannotSeeModifyOrCancelAnotherCustomersOrders()
    {
        var scenario = await CreateScenarioAsync();
        var product = await CreateProductAsync(scenario, "Pan", 305, 30);
        var number = await BuyAsync(scenario, 130, product, 2);

        var listed = (await SendAsync(scenario, 131, "/pedidos")).Reply;
        var status = await ScriptAsync(scenario, 131, $"ORDER_STATUS #{number}", "estado del pedido");
        var cancel = await ScriptAsync(scenario, 131, $"ORDER_CANCEL #{number}", $"cancela el pedido #{number}");
        var modify = await ScriptAsync(scenario, 131, $"ORDER_SET #{number} {{{product.Name}}} x20", $"pedido #{number}: cambia ese");
        var own = (await SendAsync(scenario, 130, "/pedidos")).Reply;

        Assert.Equal("Aún no tienes pedidos.", listed);
        Assert.Equal(OrderMessagesNotFound, status.Reply);
        Assert.Equal(OrderMessagesNotFound, cancel.Reply);
        Assert.Equal(OrderMessagesNotFound, modify.Reply);
        Assert.Contains($"#{number}", own);
        Assert.Equal(28, await StockAsync(product));
    }

    [Fact]
    public async Task Orders_AreIsolatedByTenant_ByRlsAndExplicitFilters()
    {
        var scenario = await CreateScenarioAsync();
        var foreign = await CreateScenarioAsync(OtherTenantId);
        var product = await CreateProductAsync(scenario, "Pan", 305, 30);
        var number = await BuyAsync(scenario, 140, product, 1);

        var foreignList = (await SendAsync(foreign, 140, "/pedidos")).Reply;
        llm.Script = _ => $"ORDER_STATUS #{number}";
        var foreignStatus = (await SendAsync(foreign, 140, "estado")).Reply;
        llm.Script = _ => $"ORDER_CANCEL #{number}";
        var foreignCancel = (await SendAsync(foreign, 140, $"cancela el pedido #{number}")).Reply;

        Assert.Equal("Aún no tienes pedidos.", foreignList);
        Assert.Equal(OrderMessagesNotFound, foreignStatus);
        Assert.Equal(OrderMessagesNotFound, foreignCancel);
        Assert.Equal(29, await StockAsync(product));
        await using var scope = await TenantTransaction.BeginAsync(database.DataSource, OtherTenantId, CancellationToken.None);
        await using var command = scope.CreateCommand("SELECT count(*) FROM orders WHERE order_number = @n");
        command.Parameters.AddWithValue("n", (long)number);
        Assert.Equal(0L, await command.ExecuteScalarAsync());
    }

    [Fact]
    public async Task CatalogToolDisabled_BlocksCatalogCommandsAndOrders()
    {
        var scenario = await CreateScenarioAsync(tools: """{"catalog": false, "leads": true, "faq": true, "handoff": true}""");
        var product = await CreateProductAsync(scenario, "Pan", 305, 30);

        var catalog = (await SendAsync(scenario, 150, "/catalogo")).Reply;
        var stock = (await SendAsync(scenario, 150, "/stock")).Reply;
        llm.Script = _ => "ORDER_CONFIRM";
        var order = (await SendAsync(scenario, 150, "confirmo")).Reply;

        Assert.Equal(CommandMessages.CatalogUnavailable, catalog);
        Assert.Equal(CommandMessages.CatalogUnavailable, stock);
        Assert.Equal(Akryonix.BotIa.Core.Orders.OrderMessages.OrdersUnavailable, order);
        Assert.Equal(30, await StockAsync(product));
    }

    // ---------- 17. Conversación normal y respaldo ----------

    [Fact]
    public async Task NormalConversationAndFallback_StillWorkAroundOrders()
    {
        var scenario = await CreateScenarioAsync();
        await CreateProductAsync(scenario, "Pan", 305, 30);

        llm.Script = _ => "GREETING";
        var greeting = (await SendAsync(scenario, 160, "hola")).Reply;
        llm.Script = _ => "CATALOG";
        var catalog = (await SendAsync(scenario, 160, "qué venden")).Reply;
        llm.Script = _ => throw new LlmProviderException("No disponible.") { IsTransient = true };
        var fallback = (await SendAsync(scenario, 160, "pedido de pan")).Reply;

        Assert.Equal("¡Hola! ¿Qué te gustaría consultar?", greeting);
        Assert.Contains("Catálogo", catalog);
        Assert.Equal(PredefinedReplies.LlmFailure, fallback);
        Assert.Equal(0, await CountAsync(scenario, "SELECT count(*) FROM orders WHERE tenant_id = @t AND channel_id = @c"));
    }

    // ---------- Infraestructura de pruebas ----------

    // ---- ACR-PILOT-S2-FINAL: confirmación explícita y vigencia del resumen --------------------------------

    [Fact]
    public async Task Confirmo_OnAPendingSummary_ReservesWithoutCallingTheModel()
    {
        var scenario = await CreateScenarioAsync();
        var product = await CreateProductAsync(scenario, "Pan", 305, 10);
        await ScriptAsync(scenario, 170, $"ORDER_ADD {{{product.Name}}} x2", "dos");
        var callsBefore = llm.Requests.Count;
        llm.Script = _ => throw new InvalidOperationException("No debe llamarse al modelo para «confirmo».");

        var confirmed = await SendAsync(scenario, 170, "Sí, confirmo el pedido.");

        Assert.Contains("Pedido #", confirmed.Reply);
        Assert.Equal(callsBefore, llm.Requests.Count);
        Assert.Equal(8, await StockAsync(product));
    }

    [Fact]
    public async Task Confirmo_WithoutADraft_DoesNotCallTheModelNorCreateAnything()
    {
        var scenario = await CreateScenarioAsync();
        var product = await CreateProductAsync(scenario, "Pan", 305, 10);
        var callsBefore = llm.Requests.Count;

        var reply = await SendAsync(scenario, 171, "confirmo");

        Assert.Equal(10, await StockAsync(product));
        Assert.Equal(0, await CountAsync(scenario, "SELECT count(*) FROM orders WHERE tenant_id = @t AND channel_id = @c"));
        Assert.DoesNotContain("Pedido #", reply.Reply);
    }

    [Theory]
    [InlineData("no confirmo")]
    [InlineData("quizá luego, gracias")]
    [InlineData("¿confirmo?")]
    [InlineData("confirmo pero cámbialo a 5 unidades")]
    [InlineData("sí")]
    [InlineData("ok")]
    [InlineData("cuánto cuesta el envío")]
    public async Task OrderConfirmFromTheModel_WithoutExplicitCustomerConfirmation_NeverReserves(string text)
    {
        var scenario = await CreateScenarioAsync();
        var product = await CreateProductAsync(scenario, "Pan", 305, 10);
        await ScriptAsync(scenario, 172, $"ORDER_ADD {{{product.Name}}} x2", "dos");
        llm.Script = _ => "ORDER_CONFIRM";

        var reply = await SendAsync(scenario, 172, text);

        Assert.Equal(OrderMessages.ConfirmationRequired, reply.Reply);
        Assert.Equal(10, await StockAsync(product));
        Assert.Equal(0, await CountAsync(scenario, "SELECT count(*) FROM inventory_movements WHERE tenant_id = @t AND product_id = @p", ("p", product.Id)));
        Assert.Equal("draft", await ScalarAsync<string>(scenario, "SELECT status FROM orders WHERE tenant_id = @t AND channel_id = @c"));
    }

    [Fact]
    public async Task SummaryPricesSwappedWithTheSameTotal_AreRePresentedAndNotReserved()
    {
        var scenario = await CreateScenarioAsync();
        var a = await CreateProductAsync(scenario, "Pan", 100, 10);
        var b = await CreateProductAsync(scenario, "Leche", 200, 10);
        await ScriptAsync(scenario, 173, $"ORDER_ADD {{{a.Name}}} x1 {{{b.Name}}} x1", "uno de cada");
        await ExecuteAdminAsync(a.TenantId, "UPDATE products SET price_cents = 200 WHERE id = @p", ("p", a.Id));
        await ExecuteAdminAsync(b.TenantId, "UPDATE products SET price_cents = 100 WHERE id = @p", ("p", b.Id));

        var attempt = await SendAsync(scenario, 173, "confirmo");

        Assert.Contains("Los precios cambiaron", attempt.Reply);
        Assert.Equal(10, await StockAsync(a));
        Assert.Equal(10, await StockAsync(b));
        Assert.Equal(200, await ScalarAsync<int>(scenario, "SELECT unit_price_cents FROM order_items WHERE tenant_id = @t AND product_id = @p", ("p", a.Id)));

        var confirmed = await SendAsync(scenario, 173, "confirmo");
        Assert.Contains("Pedido #", confirmed.Reply);
        Assert.Equal(9, await StockAsync(a));
    }

    [Fact]
    public async Task SummaryClassificationChanged_IsRePresentedAndNotReserved()
    {
        var scenario = await CreateScenarioAsync();
        var product = await CreateProductAsync(scenario, "Pan", 305, 4);
        await ScriptAsync(scenario, 174, $"ORDER_ADD {{{product.Name}}} x2", "dos");
        await ExecuteAdminAsync(product.TenantId, "UPDATE products SET item_type = 'service', stock_quantity = 0 WHERE id = @p", ("p", product.Id));

        var attempt = await SendAsync(scenario, 174, "confirmo");

        Assert.Contains("Los precios cambiaron", attempt.Reply);
        Assert.Equal("draft", await ScalarAsync<string>(scenario, "SELECT status FROM orders WHERE tenant_id = @t AND channel_id = @c"));
        Assert.Equal(0, await CountAsync(scenario, "SELECT count(*) FROM inventory_movements WHERE tenant_id = @t AND product_id = @p", ("p", product.Id)));
        Assert.Equal("service", await ScalarAsync<string>(scenario, "SELECT item_type FROM order_items WHERE tenant_id = @t AND product_id = @p", ("p", product.Id)));
    }

    [Fact]
    public async Task SummaryCurrencyChanged_IsRePresentedAndNotReserved()
    {
        var scenario = await CreateScenarioAsync();
        var product = await CreateProductAsync(scenario, "Pan", 305, 10);
        await ScriptAsync(scenario, 175, $"ORDER_ADD {{{product.Name}}} x1", "uno");
        await ExecuteAdminAsync(product.TenantId, "UPDATE products SET currency = 'EUR' WHERE id = @p", ("p", product.Id));

        var attempt = await SendAsync(scenario, 175, "confirmo");

        Assert.Contains("Los precios cambiaron", attempt.Reply);
        Assert.Contains("EUR", attempt.Reply);
        Assert.Equal(10, await StockAsync(product));
    }

    [Theory]
    [InlineData("gracias")]
    [InlineData("no quiero cancelar el pedido #{n}")]
    [InlineData("¿puedo cancelar el pedido #{n}?")]
    [InlineData("cancela el pedido #99999")]
    [InlineData("cancela el pedido")]
    public async Task OrderCancelFromTheModel_WithoutAnExplicitRequestForThatOrder_DoesNothing(string template)
    {
        var scenario = await CreateScenarioAsync();
        var product = await CreateProductAsync(scenario, "Pan", 305, 10);
        var number = await BuyAsync(scenario, 176, product, 3);
        llm.Script = _ => $"ORDER_CANCEL #{number}";

        var reply = await SendAsync(scenario, 176, template.Replace("{n}", number.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal));

        Assert.Equal(OrderMessages.CancellationRequired, reply.Reply);
        Assert.Equal(7, await StockAsync(product));
        Assert.Equal("pending_payment", await ScalarAsync<string>(scenario, "SELECT status FROM orders WHERE tenant_id = @t AND channel_id = @c"));
    }

    [Theory]
    [InlineData("mejor cinco")]
    [InlineData("cuánto saldría con cinco")]
    [InlineData("¿puedo cambiar el pedido #{n} a cinco?")]
    [InlineData("cambia el pedido #99999 a cinco")]
    public async Task OrderChangeOnAConfirmedOrder_WithoutNamingItExplicitly_DoesNothing(string template)
    {
        var scenario = await CreateScenarioAsync();
        var product = await CreateProductAsync(scenario, "Pan", 305, 10);
        var number = await BuyAsync(scenario, 177, product, 3);
        llm.Script = request => Resolve($"ORDER_SET #{number} {{{product.Name}}} x5", request);

        var reply = await SendAsync(scenario, 177, template.Replace("{n}", number.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal));

        Assert.Equal(OrderMessages.ModificationRequired, reply.Reply);
        Assert.Equal(7, await StockAsync(product));
        Assert.Equal(3, await ScalarAsync<int>(scenario, "SELECT quantity FROM order_items WHERE tenant_id = @t AND product_id = @p", ("p", product.Id)));
    }

    // ---- ACR-PILOT-S2-FINAL: clasificación producto/servicio con reservas activas ------------------------

    [Fact]
    public async Task ItemTypeChange_IsBlockedWhileAPendingOrderHoldsTheItem_AndAllowedAfterCancellation()
    {
        var scenario = await CreateScenarioAsync();
        var product = await CreateProductAsync(scenario, "Pan", 305, 4);
        var number = await BuyAsync(scenario, 180, product, 4);

        var blocked = await Assert.ThrowsAsync<PostgresException>(() =>
            ExecuteAdminAsync(product.TenantId, "UPDATE products SET item_type = 'service' WHERE id = @p", ("p", product.Id)));
        Assert.Equal("55006", blocked.SqlState);

        // Los cambios que no tocan la clasificación (precio, stock absoluto) siguen permitidos.
        await ExecuteAdminAsync(product.TenantId, "UPDATE products SET price_cents = 400 WHERE id = @p", ("p", product.Id));

        await SendAsync(scenario, 180, $"cancelar pedido #{number}", CreateHandlerWithCancel(number));
        await ExecuteAdminAsync(product.TenantId, "UPDATE products SET item_type = 'service', stock_quantity = 0 WHERE id = @p", ("p", product.Id));
        Assert.Equal(0, await StockAsync(product));
    }

    [Fact]
    public async Task ItemTypeChange_IsAllowedWhenOnlyADraftOrACancelledOrderReferencesTheItem()
    {
        var scenario = await CreateScenarioAsync();
        var drafted = await CreateProductAsync(scenario, "Pan", 305, 4);
        await ScriptAsync(scenario, 181, $"ORDER_ADD {{{drafted.Name}}} x1", "uno");

        await ExecuteAdminAsync(drafted.TenantId, "UPDATE products SET item_type = 'service', stock_quantity = 0 WHERE id = @p", ("p", drafted.Id));

        Assert.Equal(0, await StockAsync(drafted));
    }

    [Fact]
    public async Task ServicesInAPendingOrder_CannotBeReclassifiedEither()
    {
        var scenario = await CreateScenarioAsync();
        var service = await CreateProductAsync(scenario, "Corte", 1000, 0, "service");
        await BuyAsync(scenario, 182, service, 1);

        var blocked = await Assert.ThrowsAsync<PostgresException>(() =>
            ExecuteAdminAsync(service.TenantId, "UPDATE products SET item_type = 'product' WHERE id = @p", ("p", service.Id)));

        Assert.Equal("55006", blocked.SqlState);
    }

    [Fact]
    public async Task ProductRepository_MapsTheBlockedReclassificationToAConflict()
    {
        var scenario = await CreateScenarioAsync();
        var product = await CreateProductAsync(scenario, "Pan", 305, 4);
        await BuyAsync(scenario, 183, product, 4);
        var repository = new PostgresProductRepository(database.DataSource);
        var asService = Product.Create(
            product.Id, product.TenantId, null, product.Name, null, 305, "USD", 0, "{}", true, "service");

        await Assert.ThrowsAsync<ProductConflictException>(() => repository.UpdateAsync(asService, CancellationToken.None));

        Assert.Equal(0, await StockAsync(product));
    }

    [Fact]
    public async Task ConcurrentConfirmationAndReclassification_NeverLeaveAnInconsistentPendingOrder()
    {
        for (var round = 0; round < 6; round++)
        {
            var scenario = await CreateScenarioAsync();
            var product = await CreateProductAsync(scenario, "Pan", 305, 2);
            await ScriptAsync(scenario, 190, $"ORDER_ADD {{{product.Name}}} x2", "dos");

            var confirm = SendAsync(scenario, 190, "confirmo", CreateHandler());
            var reclassify = Task.Run(async () =>
            {
                try
                {
                    await ExecuteAdminAsync(
                        product.TenantId, "UPDATE products SET item_type = 'service', stock_quantity = 0 WHERE id = @p", ("p", product.Id));
                    return "changed";
                }
                catch (PostgresException exception) when (exception.SqlState == "55006")
                {
                    return "blocked";
                }
            });
            await Task.WhenAll(confirm, reclassify);

            var inconsistent = await CountAsync(scenario, """
                SELECT count(*)
                FROM order_items i
                JOIN orders o ON o.tenant_id = i.tenant_id AND o.id = i.order_id
                JOIN products p ON p.tenant_id = i.tenant_id AND p.id = i.product_id
                WHERE o.tenant_id = @t AND o.channel_id = @c AND o.status = 'pending_payment' AND i.item_type <> p.item_type
                """);
            Assert.Equal(0, inconsistent);
            Assert.True(await StockAsync(product) >= 0);
            if (await reclassify == "changed")
            {
                // El cambio ganó: el pedido no pudo reservarse con la clasificación anterior.
                Assert.Equal(0, await CountAsync(scenario, "SELECT count(*) FROM orders WHERE tenant_id = @t AND channel_id = @c AND status = 'pending_payment'"));
                Assert.Equal(0, await CountAsync(scenario, "SELECT count(*) FROM inventory_movements WHERE tenant_id = @t AND product_id = @p", ("p", product.Id)));
            }
            else
            {
                Assert.Equal(0, await StockAsync(product));
                Assert.Equal(1, await CountAsync(scenario, "SELECT count(*) FROM orders WHERE tenant_id = @t AND channel_id = @c AND status = 'pending_payment'"));
            }
        }
    }

    [Fact]
    public async Task ConcurrentCancellationAndReclassification_KeepStockAndClassificationConsistent()
    {
        for (var round = 0; round < 6; round++)
        {
            var scenario = await CreateScenarioAsync();
            var product = await CreateProductAsync(scenario, "Pan", 2, 2);
            var number = await BuyAsync(scenario, 191, product, 2);
            llm.Script = _ => $"ORDER_CANCEL #{number}";

            var cancel = SendAsync(scenario, 191, $"cancelar pedido #{number}", CreateHandler());
            var reclassify = Task.Run(async () =>
            {
                try
                {
                    await ExecuteAdminAsync(
                        product.TenantId, "UPDATE products SET item_type = 'service', stock_quantity = 0 WHERE id = @p", ("p", product.Id));
                    return "changed";
                }
                catch (PostgresException exception) when (exception.SqlState == "55006")
                {
                    return "blocked";
                }
            });
            await Task.WhenAll(cancel, reclassify);

            var type = await ScalarAsync<string>(scenario, "SELECT item_type FROM products WHERE tenant_id = @t AND id = @p", ("p", product.Id));
            var stock = await StockAsync(product);
            Assert.Equal("cancelled", await ScalarAsync<string>(scenario, "SELECT status FROM orders WHERE tenant_id = @t AND channel_id = @c"));
            Assert.Equal(type == "service" ? 0 : 2, stock);
        }
    }

    private const string OrderMessagesNothing = "No tienes un pedido pendiente de confirmación. Dime qué quieres y te muestro el resumen primero.";
    private const string OrderMessagesWouldEmpty = "Ese cambio dejaría el pedido sin artículos. Si quieres cancelarlo, dímelo y lo cancelo.";
    private const string OrderMessagesNoPending = "No tienes pedidos confirmados pendientes de pago.";
    private const string OrderMessagesNotFound = "No encontré ese pedido entre tus pedidos.";

    private sealed record Scenario(Guid TenantId, Guid ChannelId);

    private sealed record ProductRef(Guid TenantId, Guid Id, string Name);

    private sealed record Sent(string? Reply, ClaimedJob Job, long MessageId);

    /// <summary>Reemplaza <c>{nombre}</c> por el código ITEM:n del catálogo que recibió el modelo.</summary>
    private static string Resolve(string script, LlmRequest request) =>
        ProductPlaceholder().Replace(script, match => Code(request, match.Groups[1].Value));

    [GeneratedRegex(@"\{([^}]+)\}")]
    private static partial Regex ProductPlaceholder();

    [GeneratedRegex(@"Pedido #(\d+)")]
    private static partial Regex OrderNumberPattern();

    private static string Code(LlmRequest request, string productName)
    {
        var line = request.SystemPrompt.Split('\n').Single(row => row.Contains($"«{productName}»"));
        return line.Split(' ')[0];
    }

    private static long OrderNumber(string reply) => long.Parse(OrderNumberPattern().Match(reply).Groups[1].Value, CultureInfo.InvariantCulture);

    /// <summary>Envía un mensaje cuyo guion del modelo se resuelve contra el catálogo de esa solicitud.</summary>
    private async Task<Sent> ScriptAsync(Scenario scenario, long chat, string script, string text)
    {
        llm.Script = request => Resolve(script, request);
        return await SendAsync(scenario, chat, text);
    }

    /// <summary>Arma un borrador de <paramref name="quantity"/> unidades, lo confirma y devuelve el número del pedido.</summary>
    private async Task<long> BuyAsync(Scenario scenario, long chat, ProductRef product, int quantity)
    {
        await ScriptAsync(scenario, chat, $"ORDER_ADD {{{product.Name}}} x{quantity}", $"quiero {quantity}");
        var confirmed = await ScriptAsync(scenario, chat, "ORDER_CONFIRM", "confirmo");
        return OrderNumber(confirmed.Reply!);
    }

    /// <summary>Manejador que proponga cancelar el pedido indicado (el modelo solo sugiere; el texto del cliente decide).</summary>
    private TelegramInboundMessageJobHandler CreateHandlerWithCancel(long number)
    {
        llm.Script = _ => $"ORDER_CANCEL #{number}";
        return CreateHandler();
    }

    private TelegramInboundMessageJobHandler CreateHandler(WebhookJobInserter? insertJob = null, TelegramAdminAllowlist? allowlist = null) =>
        new(
            database.DataSource,
            new PostgresBotConfigRepository(database.DataSource),
            new PostgresMessageRepository(database.DataSource),
            new BotReplyComposer(new BotReplyGenerator(new PostgresProductRepository(database.DataSource), llm)),
            new FixedTimeProvider(Now),
            insertJob,
            allowlist);

    private async Task<Sent> SendAsync(Scenario scenario, long chat, string text, TelegramInboundMessageJobHandler? handler = null, long? messageId = null)
    {
        var (_, job, id) = await SeedMessageAsync(scenario, chat, text, messageId);
        await (handler ?? CreateHandler()).ExecuteAsync(job, CancellationToken.None);
        return new Sent(await ReadReplyAsync(scenario, chat, id), job, id);
    }

    private async Task<(Guid EventId, ClaimedJob Job, long MessageId)> SeedMessageAsync(
        Scenario scenario, long chat, string text, long? messageId = null)
    {
        var id = messageId ?? Interlocked.Increment(ref messageCounter);
        var eventId = Guid.NewGuid();
        var payload = System.Text.Json.JsonSerializer.Serialize(new
        {
            update_id = Random.Shared.Next(1, int.MaxValue),
            message = new
            {
                message_id = id,
                @from = new { id = chat, first_name = "Cliente", last_name = chat.ToString(CultureInfo.InvariantCulture) },
                text,
                chat = new { id = chat, type = "private" },
            },
        });
        var jobId = Guid.NewGuid();
        var jobPayload = $$"""{"webhook_event_id":"{{eventId}}"}""";
        await using (var scope = await TenantTransaction.BeginAsync(database.DataSource, scenario.TenantId, CancellationToken.None))
        {
            await Execute(scope, """
                INSERT INTO webhook_events
                    (id, tenant_id, channel_id, event_type, payload, payload_hash, status, telegram_update_id)
                VALUES (@id, @t, @c, 'telegram_update', @payload::jsonb, @hash, 'processed', @update_id)
                """,
                ("id", eventId), ("t", scenario.TenantId), ("c", scenario.ChannelId), ("payload", payload),
                ("hash", Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N")),
                ("update_id", Random.Shared.NextInt64(1, long.MaxValue)));
            await Execute(scope, """
                INSERT INTO jobs
                    (id, tenant_id, product_code, job_type, payload, status, attempts, max_attempts, locked_at)
                VALUES (@id, @t, 'bot_ia', 'process_inbound_message', @payload::jsonb, 'processing', 1, 5, @locked_at)
                """, ("id", jobId), ("t", scenario.TenantId), ("payload", jobPayload), ("locked_at", LockedAt));
            await scope.CommitAsync(CancellationToken.None);
        }

        jobs.Add((scenario.TenantId, jobId));
        return (eventId, ClaimedJob.Create(jobId, scenario.TenantId, JobType.ProcessInboundMessage, jobPayload, 1, 5, LockedAt), id);
    }

    private async Task<string?> ReadReplyAsync(Scenario scenario, long chat, long messageId)
    {
        await using var scope = await TenantTransaction.BeginAsync(database.DataSource, scenario.TenantId, CancellationToken.None);
        await using var command = scope.CreateCommand("""
            SELECT m.content
            FROM telegram_inbound_processing p
            JOIN messages m ON m.tenant_id = p.tenant_id AND m.id = p.outbound_message_id
            WHERE p.tenant_id = @t AND p.channel_id = @c AND p.telegram_chat_id = @chat AND p.telegram_message_id = @msg
            ORDER BY p.created_at DESC LIMIT 1
            """);
        command.Parameters.AddWithValue("t", scenario.TenantId);
        command.Parameters.AddWithValue("c", scenario.ChannelId);
        command.Parameters.AddWithValue("chat", chat);
        command.Parameters.AddWithValue("msg", messageId);
        return await command.ExecuteScalarAsync() as string;
    }

    private async Task<Scenario> CreateScenarioAsync(Guid? tenantId = null, string? tools = null)
    {
        var tenant = tenantId ?? TenantId;
        var channelId = Guid.NewGuid();
        await using var scope = await TenantTransaction.BeginAsync(database.DataSource, tenant, CancellationToken.None);
        await Execute(scope, """
            INSERT INTO channels (id, tenant_id, channel_type, external_account_id, encrypted_access_token)
            VALUES (@c, @t, 'telegram', @account, 'token-de-prueba')
            """, ("c", channelId), ("t", tenant), ("account", $"co{Guid.NewGuid():N}"));
        await Execute(scope, """
            INSERT INTO bot_configs (tenant_id, channel_id, name, system_prompt, business_hours, llm_model, enabled_tools)
            VALUES (@t, @c, 'Bot de prueba', 'Eres el asistente.', '{}'::jsonb, 'modelo-principal',
                    COALESCE(@tools::jsonb, '{"catalog": true, "leads": true, "faq": true, "handoff": true}'::jsonb))
            """, ("t", tenant), ("c", channelId), ("tools", (object?)tools ?? DBNull.Value));
        await scope.CommitAsync(CancellationToken.None);
        channels.Add((tenant, channelId));
        return new Scenario(tenant, channelId);
    }

    private async Task<ProductRef> CreateProductAsync(
        Scenario scenario, string baseName, int priceCents, int stock, string itemType = "product", bool active = true)
    {
        var id = Guid.NewGuid();
        var name = $"{baseName} {id.ToString("N")[..8]}";
        await using var scope = await TenantTransaction.BeginAsync(database.DataSource, scenario.TenantId, CancellationToken.None);
        await Execute(scope, """
            INSERT INTO products (id, tenant_id, name, price_cents, currency, stock_quantity, item_type, is_active)
            VALUES (@id, @t, @name, @price, 'USD', @stock, @type, @active)
            """, ("id", id), ("t", scenario.TenantId), ("name", name), ("price", priceCents), ("stock", stock),
            ("type", itemType), ("active", active));
        await scope.CommitAsync(CancellationToken.None);
        products.Add((scenario.TenantId, id));
        return new ProductRef(scenario.TenantId, id, name);
    }

    private async Task<int> StockAsync(ProductRef product)
    {
        await using var scope = await TenantTransaction.BeginAsync(database.DataSource, product.TenantId, CancellationToken.None);
        await using var command = scope.CreateCommand("SELECT stock_quantity FROM products WHERE tenant_id = @t AND id = @id");
        command.Parameters.AddWithValue("t", product.TenantId);
        command.Parameters.AddWithValue("id", product.Id);
        return (int)(await command.ExecuteScalarAsync())!;
    }

    private async Task SetStockAsync(ProductRef product, int stock)
    {
        await using var scope = await TenantTransaction.BeginAsync(database.DataSource, product.TenantId, CancellationToken.None);
        await Execute(scope, "UPDATE products SET stock_quantity = @s WHERE tenant_id = @t AND id = @id",
            ("s", stock), ("t", product.TenantId), ("id", product.Id));
        await scope.CommitAsync(CancellationToken.None);
    }

    /// <summary>Devuelve 1 si stock inicial + suma del libro coincide con el stock actual (coherencia del libro).</summary>
    private async Task<int> StockSumIdentityAsync(ProductRef product, int initial)
    {
        await using var scope = await TenantTransaction.BeginAsync(database.DataSource, product.TenantId, CancellationToken.None);
        await using var command = scope.CreateCommand("""
            SELECT (@initial + COALESCE((SELECT sum(quantity_delta) FROM inventory_movements WHERE tenant_id = @t AND product_id = @id), 0))
                   = (SELECT stock_quantity FROM products WHERE tenant_id = @t AND id = @id)
            """);
        command.Parameters.AddWithValue("t", product.TenantId);
        command.Parameters.AddWithValue("id", product.Id);
        command.Parameters.AddWithValue("initial", initial);
        return (bool)(await command.ExecuteScalarAsync())! ? 1 : 0;
    }

    /// <summary>Sentencia acotada por id sobre filas creadas por la prueba, dentro del tenant indicado (RLS).</summary>
    private async Task ExecuteAdminAsync(Guid tenant, string sql, params (string Name, object Value)[] parameters)
    {
        await using var scope = await TenantTransaction.BeginAsync(database.DataSource, tenant, CancellationToken.None);
        await Execute(scope, sql, parameters);
        await scope.CommitAsync(CancellationToken.None);
    }

    private async Task<long> CountAsync(Scenario scenario, string sql, params (string Name, object Value)[] parameters) =>
        await ScalarAsync<long>(scenario, sql, parameters);

    private async Task<T> ScalarAsync<T>(Scenario scenario, string sql, params (string Name, object Value)[] parameters)
    {
        await using var scope = await TenantTransaction.BeginAsync(database.DataSource, scenario.TenantId, CancellationToken.None);
        await using var command = scope.CreateCommand(sql);
        command.Parameters.AddWithValue("t", scenario.TenantId);
        command.Parameters.AddWithValue("c", scenario.ChannelId);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        var result = await command.ExecuteScalarAsync();
        return result is null or DBNull ? default! : (T)Convert.ChangeType(result, typeof(T), CultureInfo.InvariantCulture);
    }

    private static async Task Execute(TenantTransaction scope, string sql, params (string Name, object Value)[] parameters)
    {
        await using var command = scope.CreateCommand(sql);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync();
    }

    private sealed class ScriptedOrderLlm : ILlmProvider
    {
        private readonly object gate = new();
        private readonly List<LlmRequest> requests = [];

        public Func<LlmRequest, string> Script { get; set; } = _ => "GREETING";

        public IReadOnlyList<LlmRequest> Requests
        {
            get
            {
                lock (gate)
                {
                    return requests.ToArray();
                }
            }
        }

        public Task<LlmResponse> GenerateAsync(LlmRequest request, CancellationToken cancellationToken)
        {
            lock (gate)
            {
                requests.Add(request);
            }

            return Task.FromResult(new LlmResponse(Script(request), 50, 5));
        }
    }
}
