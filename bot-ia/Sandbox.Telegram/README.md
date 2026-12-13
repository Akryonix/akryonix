# Sandbox de Telegram para BotIA

Aplicación de consola exclusiva para desarrollo. Usa long polling de Telegram para probar el
bot de ventas y para configurar el mismo bot mediante la API. Nunca se despliega.

## Requisitos

1. Crear un bot de prueba con BotFather y obtener su token.
2. Conocer el `user.id` de cada persona autorizada para configurar.
3. Tener una API key de Gemini.
4. Levantar PostgreSQL y la API de configuración.

Desde la raíz del repositorio:

```powershell
docker compose -f infra/docker-compose.yml up -d
```

Configura secretos del sandbox. `AdminUserIds` acepta ids separados por coma:

```powershell
dotnet user-secrets set --project bot-ia/Sandbox.Telegram "Telegram:BotToken" "token-real-de-botfather"
dotnet user-secrets set --project bot-ia/Sandbox.Telegram "Telegram:AdminUserIds" "123456789,987654321"
dotnet user-secrets set --project bot-ia/Sandbox.Telegram "Gemini:ApiKey" "api-key-real-de-gemini"
dotnet user-secrets set --project bot-ia/Sandbox.Telegram "Api:BaseUrl" "http://localhost:5000"
dotnet user-secrets set --project bot-ia/Sandbox.Telegram "Api:ApiKey" "local-development-key"
dotnet user-secrets set --project bot-ia/Sandbox.Telegram "ConnectionStrings:Akryonix" "Host=localhost;Port=5433;Database=akryonix;Username=akryonix_api;Password=akryonix_api_dev"
```

El tenant, canal y bot usan por defecto los UUID fijos del seed `Sandbox Ventas`; son
identificadores no secretos configurados en `appsettings.json`. Los tokens y claves quedan
vacíos en el repositorio.

Configura la misma API key provisional y Gemini en el proyecto API, como explica
[`../Api/README.md`](../Api/README.md), y levántalo:

```powershell
dotnet run --project bot-ia/Api
```

En otra terminal inicia el sandbox:

```powershell
dotnet run --project bot-ia/Sandbox.Telegram
```

Al arrancar ejecuta `deleteWebhook` y luego consulta `getUpdates` con long polling.

## Modo cliente

Es el modo inicial de todos los chats. Cada texto entra a `ChannelMessageReceiver` con:

- `ExternalUserId = chat.id`.
- `ExternalMessageId = "{chat.id}:{message_id}"`.
- El nombre visible de Telegram como `ProfileName`.

BotIA usa Gemini, incluye el catálogo activo cuando `catalog = true` y responde mediante
`TelegramMessageSender` (`sendMessage`).

## Modo administración

Solo los ids incluidos en `Telegram:AdminUserIds` pueden entrar. La autorización se comprueba
antes de invocar Gemini y nuevamente antes de aplicar cambios.

| Comando | Acción |
| --- | --- |
| `/start` | Envía un saludo fijo sin invocar Gemini. |
| `/admin` | Entra al modo administración si el chat está autorizado. |
| `/ver` | Consulta por API el bot y los productos actuales. |
| Texto libre | Gemini propone JSON estructurado, que se valida pero no se aplica. |
| `/confirmar` | Aplica el plan pendiente mediante `PUT`/`POST` a la API. |
| `/cancelar` | Descarta el plan pendiente. |
| `/cliente` | Descarta pendientes y vuelve al modo cliente. |

Los usuarios no autorizados nunca pueden configurar, aunque intenten incluir instrucciones de
administrador dentro del mensaje. El mock no escribe configuración directamente en PostgreSQL:
usa exactamente los endpoints que utilizará el panel web.
