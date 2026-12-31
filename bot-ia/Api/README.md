# API de configuración de BotIA

API ASP.NET Core para que el panel y el sandbox configuren bots y productos. La API no
contiene reglas de negocio: valida con Core y persiste con Infrastructure, siempre dentro de
una `TenantTransaction` con RLS.

## Configuración local

Levanta PostgreSQL desde la raíz del repositorio:

```powershell
docker compose -f infra/docker-compose.yml up -d
```

Guarda la conexión del usuario de aplicación y la clave de firma de los JWT en user-secrets
(genera la clave con `openssl rand -base64 48` o equivalente; **no existe un valor por defecto**):

```powershell
dotnet user-secrets set --project bot-ia/Api "ConnectionStrings:Akryonix" "Host=localhost;Port=5433;Database=akryonix;Username=akryonix_api;Password=akryonix_api_dev"
dotnet user-secrets set --project bot-ia/Api "Auth:Jwt:SigningKey" "<clave-aleatoria-de-al-menos-32-bytes>"
dotnet user-secrets set --project bot-ia/Api "Gemini:ApiKey" "tu-api-key-de-gemini"
```

Los valores también pueden configurarse con las variables `ConnectionStrings__Akryonix`,
`Auth__Jwt__SigningKey` y `Gemini__ApiKey`; `appsettings.json` no contiene secretos. El antiguo
`X-Api-Key` (`Api:ApiKey`) **ya no se usa**: no autoriza ninguna ruta ni actúa como respaldo.

Inicia la API:

```powershell
dotnet run --project bot-ia/Api
```

El panel local `http://localhost:3000` está autorizado por CORS. Para autorizar otros orígenes
(por ejemplo, el panel desplegado en Vercel) usa `Cors:AllowedOrigins` o la variable
`Cors__AllowedOrigins`, con los orígenes separados por coma.

Para desplegar en Railway, ver [`infra/railway/README.md`](../../infra/railway/README.md).

## Endpoints

Las rutas `/api/tenants/{tenantId}/...` requieren `Authorization: Bearer <access_token>` con
alcance de negocio y rol `owner` (ver [Autenticación](#autenticación)). Una cuenta sin
selección de negocio, un negocio distinto al de la ruta, el rol `admin`/`user` o una cuenta,
correo, negocio o membresía no vigentes reciben **403**; sin token válido, **401**.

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

## Autenticación

La API es la dueña de la autenticación y la autorización (`ACR-DEC-014`). Next.js solo la
consume. Todas las respuestas de `/api/auth/*` llevan `Cache-Control: no-store`; los cuerpos
están limitados a 16 KB. Los errores son `{ "error": "<mensaje en español>" }`.

### Rutas

| Método | Ruta | Autenticación | Resultado |
| --- | --- | --- | --- |
| POST | `/api/auth/register` | pública (deshabilitada por defecto) | `202` genérico, `403` si está deshabilitado |
| POST | `/api/auth/login` | pública | `200` sesión, `401` credenciales, `403` correo sin verificar |
| POST | `/api/auth/refresh` | pública (refresh token) | `200` sesión nueva, `401` |
| POST | `/api/auth/logout` | access token | `204`, revoca la sesión del servidor |
| GET | `/api/auth/me` | access token | `200` cuenta, negocio actual y negocios elegibles |
| GET | `/api/auth/tenants` | access token | `200` lista de negocios elegibles |
| POST | `/api/auth/select-tenant` | access token | `200` nuevo access token, `403` |
| POST | `/api/auth/verify-email` | pública (token del correo) | `200`, `400` |
| POST | `/api/auth/resend-verification` | pública | `202` genérico |
| POST | `/api/auth/forgot-password` | pública | `202` genérico |
| POST | `/api/auth/reset-password` | pública (token del correo) | `200`, `400` |
| POST | `/api/auth/google/challenge` | pública | `200` desafío, `503` si Google está deshabilitado |
| POST | `/api/auth/google/login` | pública (ID token + desafío) | `200` sesión (mismo contrato que `login`), `401` genérico |
| POST | `/api/auth/google/link/challenge` | access token | `200` desafío, `403`, `409` ya vinculada |
| POST | `/api/auth/google/link` | access token + contraseña | `204`, `400`, `401`, `403`, `409` |

Códigos comunes: `400` validación, `401` sin sesión válida, `403` sin permiso, `413` cuerpo
demasiado grande, `429` límite de tasa (con `Retry-After`) y `503` configuración o persistencia no
disponibles (falla cerrado).

### Contratos (JSON `snake_case`)

**`POST /api/auth/login`** — solicitud `{ "identifier": "<correo>", "password": "..." }`. El
identificador debe ser un correo (un teléfono nunca es válido); `email` se acepta como alias de
`identifier`. Respuesta (también la de `/api/auth/refresh`):

```json
{
  "access_token": "<JWT>", "token_type": "Bearer", "expires_in": 900,
  "refresh_token": "<token opaco>", "refresh_expires_at": "2026-12-30T12:00:00+00:00",
  "account": { "id": "<guid>", "email": "ana@ejemplo.com", "email_verified": true },
  "tenant_selection_required": false,
  "tenant": { "tenant_id": "<guid>", "name": "Negocio", "role": "owner" },
  "tenants": [ { "tenant_id": "<guid>", "name": "Negocio", "role": "owner" } ]
}
```

Con un único negocio elegible se selecciona automáticamente. Con varios, `tenant` es `null`,
`tenant_selection_required` es `true` y el token es solo de cuenta: sirve para `/api/auth/*`, nunca
para rutas de negocio. Sin negocios elegibles, `tenants` está vacío. `role` es informativo; el
servidor nunca acepta rol ni negocio del cliente.

**`POST /api/auth/refresh`** — `{ "refresh_token": "..." }`. Cada uso rota el refresh token
(el anterior queda consumido). Reutilizar un token ya consumido, o refrescar con una sesión
vencida o revocada, devuelve `401` y **revoca toda la sesión**. Dos refrescos concurrentes con el
mismo token no pueden emitir dos reemplazos: el segundo recibe `401` y la sesión queda revocada, así
que el cliente debe serializar los refrescos.

**`POST /api/auth/select-tenant`** — `{ "tenant_id": "<guid>" }` con `Authorization: Bearer`.
Respuesta `{ "access_token", "token_type", "expires_in", "tenant": { ... } }`. El nuevo token
reemplaza al anterior: los access tokens previos de la sesión dejan de ser válidos. El refresh token
no cambia.

**`POST /api/auth/register`** — `{ "first_name", "last_name", "full_name", "business_name",
"email", "phone", "country", "password" }` (`full_name` opcional si hay nombre y apellido). Rol,
verificación y plan no se aceptan del cliente. Responde `202` con un mensaje genérico, también si el
correo ya existe. No emite sesión: hay que verificar el correo. Está **deshabilitado por defecto**.

**`POST /api/auth/verify-email`** — `{ "token": "..." }`. **`POST /api/auth/resend-verification`**
y **`POST /api/auth/forgot-password`** — `{ "email": "..." }` (`202` idéntico exista o no la
cuenta). **`POST /api/auth/reset-password`** — `{ "token": "...", "password": "..." }`: cambia la
contraseña, revoca todas las sesiones de la cuenta y **no** inicia sesión.

Contraseñas: de 15 a 256 caracteres, sin reglas de composición, sin truncamiento.

### Token y sesión

- **Access JWT** (HS256, 15 min): claims `iss`, `aud`, `sub` (cuenta), `sid` (sesión), `jti`,
  `iat`/`nbf`/`exp`, `sv` (versión de selección) y, con negocio seleccionado, `tid` y `mid`. No
  lleva rol. Cada petición se contrasta con la sesión persistida (vigente, no revocada, cuenta activa
  y verificada, y selección igual a la del token), por lo que `logout`, un reinicio de contraseña o un
  cambio de negocio invalidan los tokens emitidos de inmediato. Rutas de negocio: negocio de la ruta =
  negocio de la sesión; cuenta, correo, negocio y membresía se releen de PostgreSQL y el rol
  `owner` sale de la base.
- **Refresh token**: opaco, 256 bits, 7 días de expiración **absoluta** (rotar no la extiende). Solo
  se almacena su hash.
- Tokens de verificación (24 h) y recuperación (30 min): de un solo uso, solo su hash se almacena y
  la emisión se limita a una por minuto por cuenta y propósito.

### Configuración

| Clave | Descripción |
| --- | --- |
| `Auth:Jwt:SigningKey` | **Obligatoria**, ≥32 bytes (secreto/variable de entorno). Sin ella: `503` y ningún token se acepta. |
| `Auth:Jwt:Issuer`, `Auth:Jwt:Audience` | No secretos; por defecto `akryonix-api` y `akryonix-dashboard`. |
| `Auth:Registration:Enabled` | `false` por defecto. |
| `Auth:Registration:PlanId`, `SubscriptionStatus` (`active`\|`trialing`), `PeriodDays`, `TrialDays` | Plan y período del registro; **sin valores por defecto** (si faltan: `503`). |
| `Auth:Password:Iterations` | PBKDF2-HMAC-SHA512; por defecto 210 000, mínimo efectivo 100 000. |
| `Auth:Password:MaxConcurrency` | Verificaciones de contraseña simultáneas (por defecto 4; saturado: `503`). |
| `Auth:RateLimits:Login`/`Register`/`Verify`/`Recovery`/`Refresh`/`Google` | Solicitudes por minuto y dirección de origen (por defecto 10/5/10/5/30/20). |
| `Auth:Google:Enabled` | `false` por defecto. Con `false`, o sin `ClientId` válido, todas las rutas de Google responden `503` (falla cerrado). |
| `Auth:Google:ClientId` | Client ID de OAuth web de Google (no es secreto; vacío por defecto, sin espacios, ≤256). Es la única audiencia aceptada. |

### Correo transaccional (`ACR-INT-B2.4`)

| Clave | Descripción |
| --- | --- |
| `Auth:Email:Enabled` | `false` por defecto. |
| `Auth:Email:Provider` | `resend`, único proveedor admitido. |
| `Auth:Email:From` | Dirección remitente de un dominio verificado en Resend. Configurar fuera de Git. |
| `Auth:Email:VerificationUrl`, `Auth:Email:ResetPasswordUrl` | Páginas HTTPS del frontend de confianza, con nombre de dominio y sin credenciales, consulta ni fragmento. Los destinos se fijan en la configuración del servidor. |
| `Auth:Email:TimeoutSeconds` | Plazo por solicitud, de 1 a 30 segundos (10 por defecto). |
| `Auth:Email:Resend:ApiKey` | Secreto, mediante user-secrets o `Auth__Email__Resend__ApiKey`. |

Antes de habilitar el correo, configura remitente, credencial y destinos en el entorno y desactiva el
seguimiento de clics del dominio de envío en Resend para evitar la reescritura de enlaces de autenticación.
Si el correo está deshabilitado o la configuración es inválida, `resend-verification` y `forgot-password`
devuelven el mismo `503` antes de buscar una cuenta. El registro requiere su propia habilitación y sigue
deshabilitado por defecto. Con correo configurado, el `202` público expresa aceptación de la solicitud,
incluso si el proveedor falla. La aceptación de Resend tampoco confirma la entrega. No hay reintentos del
proveedor desde la aplicación. Una emisión ya persistida conserva el intervalo mínimo y su vencimiento
aunque falle el envío. La llamada usa el [endpoint fijo de Resend](https://resend.com/docs/api-reference/emails/send-email).

Al abrir el enlace, el frontend debe leer `#token=…` desde `window.location.hash`, quitar el fragmento de
la barra de direcciones mediante `history.replaceState` y mantener el token en memoria hasta enviar la
solicitud correspondiente por el BFF con la protección CSRF habitual. El BFF remite el token en el cuerpo
JSON a `POST /api/auth/verify-email` o, junto a la contraseña nueva, a `POST /api/auth/reset-password`.
Evitar query strings, registros, analítica o almacenamiento persistente para esos valores.

### Google (`ACR-INT-B2.3`, política del piloto en `ACR-DEC-014`)

Google **solo inicia sesión en cuentas ya vinculadas**. Nunca crea cuentas, negocios ni membresías, nunca
vincula por coincidencia de correo y el registro público sigue deshabilitado. El proveedor real (proyecto de
Google Cloud, cliente OAuth, orígenes autorizados) está pendiente de configurar por Manuel/Jesús.

**Flujo de inicio de sesión (Google Identity Services con nonce):**

1. `POST /api/auth/google/challenge` (sin cuerpo) → `200 { "challenge_id", "nonce", "expires_in": 300 }`.
   El desafío es de un solo uso y vence a los 5 minutos; solo se guardan sus hashes.
2. El navegador inicializa GIS con ese `nonce` y obtiene el `credential` (ID token).
3. El BFF llama a `POST /api/auth/google/login` con `{ "challenge_id", "id_token" }` → `200` con la misma
   respuesta que `/api/auth/login` (access token, refresh token, cuenta, negocios, selección de negocio).
   Cualquier rechazo (firma, emisor, audiencia, `azp`, vigencia, correo no verificado, nonce incorrecto,
   desafío usado o vencido, `sub` no vinculado, cuenta deshabilitada o sin verificar) devuelve el mismo
   `401` genérico. Un desafío se consume en el primer intento con un token válido de Google, aunque el nonce
   no coincida. La sesión resultante usa los mismos JWT, refresh rotativo, `logout` y autorización por negocio.

**Validación del ID token** (componentes estándar de Microsoft IdentityModel, sin criptografía propia):
firma RS256 con las claves del documento de descubrimiento de Google (solo HTTPS, con caché y refresco
acotado; nunca `tokeninfo`), emisor `https://accounts.google.com`/`accounts.google.com`, audiencia = client ID,
`azp` si existe, `exp`/`iat` (vida máxima 70 min, tolerancia 1 min), `sub` no vacío (≤255), `email` válido con
`email_verified=true` y `nonce` presente. El nonce del token se compara por hash con el del desafío dentro
de la misma transacción que lo consume. Si no se pueden obtener las claves: `503`.

**Vinculación (cuenta activa, con sesión y contraseña actual):**

1. `POST /api/auth/google/link/challenge` con `Authorization: Bearer` → `200` (mismo formato). Atado a la
   cuenta y a la sesión; uno nuevo reemplaza al anterior sin consumir. `409` si la cuenta ya tiene Google.
2. `POST /api/auth/google/link` con `{ "challenge_id", "id_token", "password" }` → `204`. `403` contraseña
   incorrecta (no consume el desafío), `400` token/desafío inválido o correo de Google distinto del local
   (comparación normalizada; el correo local nunca se modifica), `409` si ese Google ya está vinculado a otra
   cuenta (sin revelar cuál) y `401` si la sesión o la credencial dejaron de ser vigentes (por ejemplo, tras
   un restablecimiento de contraseña concurrente). No existe desvinculación ni otros proveedores.

**Requisitos del BFF para Google:** HTTPS; protección CSRF en las rutas del BFF; ligar el `challenge_id` y el
`nonce` al navegador que los pidió (cookie `HttpOnly; Secure; SameSite` o estado de servidor) y no reutilizarlos;
no enviar el `id_token` ni las contraseñas a registros; guardar los tokens de Akryonix solo en el servidor
(cookies `HttpOnly; Secure`); reenviar la IP real únicamente desde un proxy de confianza para que el límite de
tasa `auth-google` funcione; y tratar `503` como "Google no disponible" sin degradar la seguridad.

### Contrato para el BFF de Next.js (futuro; `web/` no se modifica aquí)

El navegador nunca debe ver los tokens. El BFF (rutas de Next.js en el servidor) debe:

1. Llamar a `login`/`refresh` desde el servidor y guardar el `refresh_token` (y el access token) en
   cookies **`HttpOnly; Secure; SameSite=Lax` o `Strict`** con alcance mínimo.
2. Proteger las mutaciones del BFF con **CSRF** (token por doble envío o verificación de `Origin`).
3. Reenviar al backend con `Authorization: Bearer <access_token>` en el servidor; nunca exponer el JWT
   a JavaScript del cliente.
4. **Serializar** los refrescos por sesión (un solo `refresh` en vuelo) y reemplazar el refresh token
   guardado en cada respuesta.
5. Tratar `401` como sesión terminada (volver a iniciar sesión) y `403` como falta de permiso.
6. Reenviar la IP del cliente solo si el despliegue confía en un proxy conocido: los límites de tasa se
   calculan por dirección de origen y, sin esto, todo el tráfico del BFF compartiría un único cubo.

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
| `Admins:{i}:TenantId` / `ChannelId` / `SenderId` | (nadie) | allowlist de `/admin` (solo lectura); cada entrada debe coincidir con una credencial del mismo tenant y canal, `SenderId` es el id numérico de Telegram; sin entradas, `/admin` responde como un comando desconocido |

Comandos de Telegram resueltos sin IA (`ACR-PILOT-S2`): `/start`, `/help`, `/catalogo`, `/stock [producto]`, `/pedidos` (solo los del propio cliente) y `/admin`. `/catalogo`, `/stock` y los pedidos requieren la herramienta de catálogo habilitada en el bot (`bot.EnabledTools.Catalog`). Requiere la migración `013_orders_and_inventory.sql`. Reservar stock exige que el cliente escriba «confirmo» sobre el resumen vigente; la IA sola no puede reservar, cancelar ni modificar pedidos confirmados.

Cada credencial se resuelve por coincidencia exacta de tenant, canal y cuenta externa (comparación ordinal);
no existe token global. El cliente HTTP de Telegram no sigue redirecciones, no reintenta y no registra URLs.
La recuperación periódica solo cubre los tenants piloto y esos tres tipos de job; una entrega en `sending`
interrumpida nunca se reenvía: pasa a `uncertain`.
