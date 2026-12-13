using Akryonix.BotIa.Core.Orchestration;
using Akryonix.BotIa.Sandbox.Telegram.Admin;
using Akryonix.BotIa.Sandbox.Telegram.Configuration;
using Akryonix.BotIa.Sandbox.Telegram.Telegram;

namespace Akryonix.BotIa.Sandbox.Telegram;

/// <summary>Ejecuta el long polling y separa estrictamente los modos cliente y administración.</summary>
public sealed class SandboxRunner(
    TelegramBotClient telegram,
    ChannelMessageReceiver receiver,
    AdminConfigurator configurator,
    SandboxApiOptions apiOptions,
    IReadOnlySet<long> adminUserIds)
{
    private readonly HashSet<long> _adminMode = [];
    private readonly Dictionary<long, ConfigurationChangePlan> _pendingChanges = [];

    /// <summary>Procesa actualizaciones hasta que se cancele la aplicación.</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        await telegram.DeleteWebhookAsync(cancellationToken);
        Console.WriteLine("Webhook eliminado. Sandbox de Telegram escuchando por long polling.");

        long offset = 0;
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var updates = await telegram.GetUpdatesAsync(offset, cancellationToken);
                foreach (var update in updates)
                {
                    offset = Math.Max(offset, update.UpdateId + 1);
                    if (update.Message is not null)
                    {
                        await HandleAsync(update.Message, cancellationToken);
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                Console.Error.WriteLine($"Error en long polling: {exception.Message}");
                await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
            }
        }
    }

    private async Task HandleAsync(
        TelegramIncomingMessage message,
        CancellationToken cancellationToken)
    {
        var command = message.Text.Trim().ToLowerInvariant();

        if (command == "/start")
        {
            await telegram.SendTextAsync(
                message.ChatId,
                "Hola. Soy el bot de prueba de Akryonix. Escribe tu consulta o usa /admin si est\u00e1s autorizado.",
                cancellationToken);
            return;
        }

        if (command == "/admin")
        {
            if (!IsAuthorizedAdmin(message))
            {
                await telegram.SendTextAsync(
                    message.ChatId,
                    "No tienes permiso para configurar este bot.",
                    cancellationToken);
                return;
            }

            _adminMode.Add(message.ChatId);
            await telegram.SendTextAsync(
                message.ChatId,
                "Modo administración activo. Escribe cambios, /ver, /confirmar, /cancelar o /cliente.",
                cancellationToken);
            return;
        }

        if (command == "/cliente")
        {
            _adminMode.Remove(message.ChatId);
            _pendingChanges.Remove(message.ChatId);
            await telegram.SendTextAsync(message.ChatId, "Modo cliente activo.", cancellationToken);
            return;
        }

        if (_adminMode.Contains(message.ChatId))
        {
            try
            {
                await HandleAdminAsync(message, command, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                await telegram.SendTextAsync(
                    message.ChatId,
                    $"No se pudo procesar la configuración: {exception.Message}",
                    cancellationToken);
            }

            return;
        }

        await receiver.ReceiveAsync(
            new IncomingChannelTextMessage(
                apiOptions.TenantId,
                apiOptions.ChannelId,
                message.ChatId.ToString(),
                message.ProfileName,
                Phone: null,
                message.Text,
                $"{message.ChatId}:{message.MessageId}",
                message.ReceivedAt),
            cancellationToken);
    }

    private async Task HandleAdminAsync(
        TelegramIncomingMessage message,
        string command,
        CancellationToken cancellationToken)
    {
        if (!IsAuthorizedAdmin(message))
        {
            _adminMode.Remove(message.ChatId);
            _pendingChanges.Remove(message.ChatId);
            await telegram.SendTextAsync(
                message.ChatId,
                "No tienes permiso para configurar este bot.",
                cancellationToken);
            return;
        }

        switch (command)
        {
            case "/ver":
                await telegram.SendTextAsync(
                    message.ChatId,
                    await configurator.DescribeCurrentAsync(cancellationToken),
                    cancellationToken);
                return;

            case "/confirmar":
                if (!_pendingChanges.TryGetValue(message.ChatId, out var plan))
                {
                    await telegram.SendTextAsync(
                        message.ChatId,
                        "No hay cambios pendientes.",
                        cancellationToken);
                    return;
                }

                await configurator.ApplyAsync(plan, cancellationToken);
                _pendingChanges.Remove(message.ChatId);
                await telegram.SendTextAsync(
                    message.ChatId,
                    "Cambios aplicados mediante la API.",
                    cancellationToken);
                return;

            case "/cancelar":
                _pendingChanges.Remove(message.ChatId);
                await telegram.SendTextAsync(message.ChatId, "Cambios descartados.", cancellationToken);
                return;
        }

        var proposal = await configurator.ProposeAsync(message.Text, cancellationToken);
        _pendingChanges[message.ChatId] = proposal;
        await telegram.SendTextAsync(
            message.ChatId,
            AdminConfigurator.DescribePlan(proposal) +
            "\n\nUsa /confirmar para aplicar o /cancelar para descartar.",
            cancellationToken);
    }

    private bool IsAuthorizedAdmin(TelegramIncomingMessage message)
    {
        return message.SenderUserId is { } senderUserId && adminUserIds.Contains(senderUserId);
    }
}
