# API de configuración de BotIA

API ASP.NET Core para que el panel y el sandbox configuren bots y productos. La API no
contiene reglas de negocio: valida con Core y persiste con Infrastructure, siempre dentro de
una `TenantTransaction` con RLS.

## Configuración local

Levanta PostgreSQL desde la raíz del repositorio:

```powershell
docker compose -f infra/docker-compose.yml up -d
```

Guarda la conexión del usuario de aplicación y una API key de desarrollo en user-secrets:

```powershell
dotnet user-secrets set --project bot-ia/Api "ConnectionStrings:Akryonix" "Host=localhost;Port=5433;Database=akryonix;Username=akryonix_api;Password=akryonix_api_dev"
dotnet user-secrets set --project bot-ia/Api "Api:ApiKey" "local-development-key"
dotnet user-secrets set --project bot-ia/Api "Gemini:ApiKey" "tu-api-key-de-gemini"
```

La autenticación mediante `X-Api-Key` es provisional para el piloto. No reemplaza la futura
autenticación de usuarios del panel. Los valores también pueden configurarse con las variables
`ConnectionStrings__Akryonix`, `Api__ApiKey` y `Gemini__ApiKey`; `appsettings.json` no contiene
secretos.

Inicia la API:

```powershell
dotnet run --project bot-ia/Api
```

El panel local `http://localhost:3000` está autorizado por CORS. Para autorizar otros orígenes
(por ejemplo, el panel desplegado en Vercel) usa `Cors:AllowedOrigins` o la variable
`Cors__AllowedOrigins`, con los orígenes separados por coma.

Para desplegar en Railway, ver [`infra/railway/README.md`](../../infra/railway/README.md).

## Endpoints

Todas las rutas `/api` requieren el encabezado `X-Api-Key`.

| Método | Ruta | Uso |
| --- | --- | --- |
| GET | `/api/tenants/{tenantId}/bots` | Lista bots del tenant. |
| GET | `/api/tenants/{tenantId}/bots/{botId}` | Obtiene un bot. |
| POST | `/api/tenants/{tenantId}/bots` | Crea un bot. |
| PUT | `/api/tenants/{tenantId}/bots/{botId}` | Actualiza un bot. |
| POST | `/api/tenants/{tenantId}/bots/{botId}/preview` | Genera una respuesta sin guardar conversación. |
| GET | `/api/tenants/{tenantId}/products` | Lista productos. |
| POST | `/api/tenants/{tenantId}/products` | Crea un producto. |
| PUT | `/api/tenants/{tenantId}/products/{productId}` | Actualiza un producto. |

`channel_id` es nullable: `null` identifica el bot por defecto del tenant. La base y el
repositorio impiden tener dos bots activos para el mismo canal o dos bots por defecto activos.
Los campos `enabled_tools`, `business_hours` y `attributes` son objetos JSON. Los nombres del
contrato usan `snake_case`.

La vista previa usa Gemini por REST y no guarda conversaciones. Si el bot tiene `catalog`
habilitado, incluye sus productos activos en el contexto enviado al modelo.

## Webhook de Telegram

`POST /webhooks/telegram/{externalAccountId}` recibe updates de Telegram. No usa `X-Api-Key`:
cada cuenta externa se autentica con su propio secreto en el encabezado
`X-Telegram-Bot-Api-Secret-Token`. Está **deshabilitado por defecto** y falla cerrado.

Configuración (user-secrets o variables de entorno; nunca en `appsettings.json`):

```powershell
dotnet user-secrets set --project bot-ia/Api "Telegram:Webhook:Enabled" "true"
dotnet user-secrets set --project bot-ia/Api "Telegram:Webhook:Accounts:0:ExternalAccountId" "<externalAccountId>"
dotnet user-secrets set --project bot-ia/Api "Telegram:Webhook:Accounts:0:Secret" "secreto-de-la-cuenta"
```

Variables equivalentes: `Telegram__Webhook__Enabled`,
`Telegram__Webhook__Accounts__0__ExternalAccountId` y `Telegram__Webhook__Accounts__0__Secret`.
Para agregar cuentas se usan índices contiguos (`1`, `2`, ...). `externalAccountId` solo admite
letras ASCII, números, `_` y `-`, distingue mayúsculas de minúsculas y debe coincidir exactamente
con `channels.external_account_id` de un canal `telegram` activo. Cada secreto debe ser único entre
cuentas y contener de 1 a 256 letras ASCII, números, `_` o `-`. Una configuración incompleta,
duplicada o ambigua se rechaza por completo; el esquema anterior de claves por cuenta no se admite.

| Respuesta | Causa |
| --- | --- |
| 200 | Evento guardado y job encolado, o duplicado ya aceptado. |
| 400 | Cuerpo no JSON, no objeto o sin `update_id` entero válido. |
| 401 | Secreto ausente, inválido, repetido o no configurado para la cuenta. |
| 403 / 404 | Canal inactivo / webhook deshabilitado, cuenta o canal desconocidos. |
| 413 | Cuerpo mayor a 1 MiB. |
| 500 | Falla de persistencia (sin detalles ni payload). |

El evento y el job se guardan en una sola transacción; la respuesta 200 se envía después del commit.
El tenant se obtiene de la cuenta, nunca del JSON. Esta ruta solo registra: no procesa mensajes.

## OpenAPI

El documento generado está disponible sin API key en:

```text
/openapi/v1.json
```

El panel puede usar ese documento para generar su cliente tipado.

## Worker de Telegram

Procesa de forma **secuencial** los jobs `process_webhook_event`, `process_inbound_message` y
`send_outbound_message` (webhook → mensaje entrante → IA → entrega por Telegram). Está **deshabilitado por
defecto** (`Telegram:Worker:Enabled=false`), no activa webhooks de Telegram y solo reclama jobs de los
**tenants piloto** configurados; nunca reclama `process_knowledge_document` ni otros productos. Requiere la
migración `007_restricted_job_claim.sql`.

Si se habilita con una configuración inválida (valores ausentes, duplicados, ambiguos o fuera de rango), el
host no arranca. Las credenciales se cargan solo desde user-secrets o variables de entorno:

```powershell
dotnet user-secrets set --project bot-ia/Api "Telegram:Worker:Enabled" "true"
dotnet user-secrets set --project bot-ia/Api "Telegram:Worker:PilotTenants:0" "<tenantId>"
dotnet user-secrets set --project bot-ia/Api "Telegram:Worker:Credentials:0:TenantId" "<tenantId>"
dotnet user-secrets set --project bot-ia/Api "Telegram:Worker:Credentials:0:ChannelId" "<channelId>"
dotnet user-secrets set --project bot-ia/Api "Telegram:Worker:Credentials:0:ExternalAccountId" "<externalAccountId>"
dotnet user-secrets set --project bot-ia/Api "Telegram:Worker:Credentials:0:BotToken" "<token de BotFather>"
dotnet user-secrets set --project bot-ia/Api "Gemini:ApiKey" "<api key>"
```

| Clave (`Telegram:Worker:`) | Por defecto | Rango |
| :--- | :--- | :--- |
| `PollingDelayMilliseconds` | 2000 | 50–60 000 |
| `FailureDelayMilliseconds` (espera tras fallos de la cola) | 10 000 | 50–300 000 |
| `RecoveryIntervalMilliseconds` | 60 000 | 50–3 600 000 |
| `StaleThresholdSeconds` | 300 | ≥ presupuesto de IA + timeout HTTP + 120 s |
| `TelegramHttpTimeoutSeconds` | 30 | 1–60 |
| `Llm:FallbackModel` | (ninguno) | modelo alterno opcional |
| `Llm:AttemptTimeoutSeconds` / `Llm:GenerationBudgetSeconds` | 15 / 25 | 1–300 / 1–600 |

Cada credencial se resuelve por coincidencia exacta de tenant, canal y cuenta externa (comparación ordinal);
no existe token global. El cliente HTTP de Telegram no sigue redirecciones, no reintenta y no registra URLs.
La recuperación periódica solo cubre los tenants piloto y esos tres tipos de job; una entrega en `sending`
interrumpida nunca se reenvía: pasa a `uncertain`.
