# Contexto Técnico del Backend (`bot-ia/`)

Resumen técnico de arquitectura, módulos, estado de implementación, configuración y validación para tareas en el backend de **Akryonix**. Para reglas de negocio y dominio, consultar [`BOTIA_BUSINESS_RULES.md`](BOTIA_BUSINESS_RULES.md); para decisiones y pendientes, consultar [`DECISIONS.md`](DECISIONS.md).

---

## 1. Stack tecnológico

| Capa | Tecnología | Notas |
| :--- | :--- | :--- |
| Lenguaje / Runtime | C# / ASP.NET Core **.NET 10 (LTS)** | SDK fijado en `global.json` (`10.0.402`). Prohibido previews/RC. |
| Pruebas | xUnit + `Microsoft.AspNetCore.Mvc.Testing` | `Core.Tests`, `Infrastructure.Tests`, `Api.Tests`. |
| Base de datos | PostgreSQL 16+ (`pgcrypto`, `pgvector` 0.8+) | Docker local en `infra/docker-compose.yml`. Versión real en Railway no verificada. |
| Acceso a datos | **Npgsql** y SQL explícito | Sin EF Core. Aislamiento por `TenantTransaction` + RLS. |
| Proveedor IA | Gemini (API REST `generateContent`) | Único proveedor implementado en el piloto. |
| Canal piloto | Telegram (long polling en sandbox) | Luego canales de Meta (WhatsApp, Instagram, Messenger). |
| Frontend relacionado | Next.js (TypeScript) en `web/` | Consume OpenAPI (`/openapi/v1.json`) con JSON `snake_case`. |
| Pruebas en la nube | Railway + Docker | Guía en [`infra/railway/README.md`](../infra/railway/README.md). No es producción. |

Paquetes NuGet aprobados: `Npgsql`, `Microsoft.AspNetCore.OpenApi`, `Microsoft.AspNetCore.Mvc.Testing` y paquetes de xUnit (`Microsoft.NET.Test.Sdk`, `xunit`, `xunit.runner.visualstudio`, `coverlet.collector`). Cualquier paquete adicional requiere aprobación explícita.

---

## 2. Arquitectura y responsabilidades por capa

Dependencias permitidas en `Akryonix.slnx`:

```text
Api ──► Core ◄── Infrastructure
 └──────────────► Infrastructure

Sandbox.Telegram ──► Infrastructure ──► Core
```

### `bot-ia/Core` (`Akryonix.BotIa.Core`)
- Capa pura de negocio: modelos inmutables, validaciones, reglas de dominio e interfaces en `Abstractions/` (`IBotConfigRepository`, `IBotConfigAdminRepository`, `IProductRepository`, `IProductCatalogReader`, `IContactRepository`, `IConversationRepository`, `IMessageRepository`, `IMessageSender`, `ILlmProvider`).
- Organizado por capacidad: `Abstractions/`, `BotConfigs/`, `Catalog/`, `Contacts/`, `Conversations/`, `Messages/`, `Orchestration/`.
- Sin I/O ni referencias a Npgsql, EF Core, `HttpClient`, ASP.NET Core o SDKs externos.

### `bot-ia/Infrastructure` (`Akryonix.BotIa.Infrastructure`)
- Implementa las interfaces de `Core` contra PostgreSQL (`Npgsql`), Gemini y Telegram.
- Módulos actuales: `Persistence/TenantTransaction.cs` (fija `app.current_tenant`), `BotConfigs/`, `Catalog/`, `Contacts/`, `Conversations/`, `Messages/`, `Llm/GeminiLlmProvider.cs`, `Telegram/TelegramMessageSender.cs`.

### `bot-ia/Api` (`Akryonix.BotIa.Api`)
- Punto de entrada HTTP; no contiene reglas de negocio (valida entrada, delega en `Core`/`Infrastructure` y traduce errores a HTTP 400/404/409/502 en español).
- Expone OpenAPI en `/openapi/v1.json` (público) y usa serialización `JsonNamingPolicy.SnakeCaseLower`.
- Detalles operativos en [`bot-ia/Api/README.md`](../bot-ia/Api/README.md).

### `bot-ia/Sandbox.Telegram` (`Akryonix.BotIa.Sandbox.Telegram`)
- Aplicación de consola para desarrollo y pruebas del piloto mediante long polling (`deleteWebhook` + `getUpdates`). Nunca se despliega a producción.
- Soporta modo `/cliente` (`ChannelMessageReceiver`) y modo `/admin` (propone cambios JSON con Gemini y los aplica contra la `Api` tras `/confirmar`, validando autorización por `Telegram:AdminUserIds` antes de invocar al modelo y antes de aplicar).
- Detalles en [`bot-ia/Sandbox.Telegram/README.md`](../bot-ia/Sandbox.Telegram/README.md).

### Proyectos de pruebas
- `bot-ia/Core.Tests`: pruebas unitarias puras sin red ni PostgreSQL (incluye fakes en `Orchestration/Fakes/`).
- `bot-ia/Infrastructure.Tests`: pruebas de integración contra PostgreSQL local con proveedor IA/HTTP falsos.
- `bot-ia/Api.Tests`: pruebas HTTP con `WebApplicationFactory` contra PostgreSQL local y `StubLlmProvider`/`FailingLlmProvider`.

---

## 3. Estado de implementación (implementado vs. planificado)

### Implementado actualmente
- **Reglas de dominio en `Core`:** `BotConfig`, `BotConfigSelector`, `BusinessHours`, `TimeRange`, `EnabledTools`, `Product`, `Contact`, `Conversation`, `CustomerServiceWindow`, `InboundConversationResolver`, `Message`, `ConversationHistory`, `BotReplyGenerator`, `ChannelMessageReceiver`, `InboundMessageProcessor`.
- **Persistencia e integraciones en `Infrastructure`:** repositorios Npgsql para bots, productos, contactos, conversaciones y mensajes; `TenantTransaction` con RLS; `GeminiLlmProvider`; `TelegramMessageSender`.
- **API REST en `Api`** *(rutas verificadas en `BotEndpoints.cs` y `ProductEndpoints.cs`)*:
  - Bots (`/api/tenants/{tenantId:guid}/bots`):
    - Colección: `GET /api/tenants/{tenantId:guid}/bots` (`GetBots`), `POST /api/tenants/{tenantId:guid}/bots` (`CreateBot`)
    - Recurso: `GET /api/tenants/{tenantId:guid}/bots/{botId:guid}` (`GetBot`), `PUT /api/tenants/{tenantId:guid}/bots/{botId:guid}` (`UpdateBot`)
    - Vista previa (sin historial): `POST /api/tenants/{tenantId:guid}/bots/{botId:guid}/preview` (`PreviewBot`)
  - Productos (`/api/tenants/{tenantId:guid}/products`):
    - Colección: `GET /api/tenants/{tenantId:guid}/products` (`GetProducts`), `POST /api/tenants/{tenantId:guid}/products` (`CreateProduct`)
    - Recurso: `PUT /api/tenants/{tenantId:guid}/products/{productId:guid}` (`UpdateProduct`)
  - Middleware `ApiKeyMiddleware` (`X-Api-Key`), CORS (`Cors:AllowedOrigins`) y `/openapi/v1.json`.
- **Sandbox:** `SandboxRunner` y `AdminConfigurator` funcionando sobre Telegram long polling.
- **Autenticación por correo y sesiones (`ACR-INT-B2.2`, `ACR-DEC-014`):** `Core/Auth` (`AuthenticationService`, `PasswordPolicy`, `OpaqueToken`, `SessionState`, `BusinessSlug`), puertos `IAuthSessionStore`, `IAccountTokenStore`, `IAccountPasswordHasher` e `IAuthEmailSender`; `Infrastructure/Auth` (`PostgresAuthSessionStore`, `PostgresAccountTokenStore`) sobre la migración `010`; `Api/Auth` (JWT, `JwtBearerConfigurator`, `TenantOwnerHandler`, hasher de ASP.NET Core Identity, límites de tasa) y `Api/Endpoints/AuthEndpoints.cs`. Contrato HTTP en [`bot-ia/Api/README.md`](../bot-ia/Api/README.md).
- **Fundación de autenticación (`ACR-INT-B2.1`, `ACR-DEC-014`):** `Core/Auth` (`EmailAddress`, `PasswordHash` opaco y no serializable, `AuthAccount`, `TenantMembership`, `MembershipAuthorization`, `BusinessProvisioningRequest`) y `Infrastructure/Auth` (`PostgresAuthAccountRepository`, `PostgresBusinessProvisioner`) sobre la migración `009`. Sin endpoints, JWT, Google, correo ni cambio del `X-Api-Key` provisional; el aprovisionamiento es interno.

### Planificado (NO implementado aún en código)
- Webhooks de Meta (validación de firma, registro en `webhook_events`, encolado de `jobs`) y worker en segundo plano (`claim_next_job`, `release_stale_jobs`).
- Integración de búsqueda semántica FAQ (`pgvector`) dentro del flujo conversacional.
- Detección y persistencia automática de `leads` y flujo completo de traspaso (`handoff_rules`) + validación humana interna (`ACR-DEC-006`).
- Registro de pedidos, control de stock/descuentos, configuración de métodos de pago y verificación manual de pagos (`ACR-DEC-004` a `ACR-DEC-013`).
- Resiliencia de IA con modelos de respaldo y respuestas predefinidas (`ACR-DEC-003`).
- Configuración dinámica por negocio en PostgreSQL (`ACR-DEC-005`).
- Google OAuth (`ACR-INT-B2.3`) y un proveedor real de correo para verificación y recuperación (ver `ACR-DEC-014`).

---

## 4. Convenciones de configuración, seguridad y entorno

- **Rol de base de datos:** La `Api` y el backend operativo se conectan siempre como `akryonix_api` (miembro de `akryonix_app`, sujeto a RLS), nunca como `postgres` ni `akryonix_owner`.
- **Autenticación:** JWT de acceso (HS256, 15 min) validado con el handler oficial `JwtBearer` y contrastado en cada petición con la sesión persistida (`auth_get_session`); las rutas `/api/tenants/{tenantId}/...` exigen la política `TenantOwner` (negocio de la ruta = negocio de la sesión, y cuenta, correo, negocio y membresía releídos de PostgreSQL; rol `owner`). El `X-Api-Key` global ya no autoriza nada (`ApiKeyMiddleware` quedó sin registrar). `/openapi/v1.json` y el webhook de Telegram (secreto propio) no cambian. Configuración: `Auth:Jwt:SigningKey` (≥32 bytes, sin valor por defecto; sin ella todo falla cerrado), `Auth:Jwt:Issuer`/`Audience`, `Auth:Registration:*`, `Auth:RateLimits:*`, `Auth:Password:*`.
- **CORS:** Orígenes en `Cors:AllowedOrigins` (`Cors__AllowedOrigins`), separados por coma; por defecto `http://localhost:3000`.
- **Secretos:** Nunca en el repositorio. Usar `dotnet user-secrets` en local o variables de entorno (`ConnectionStrings__Akryonix`, `Api__ApiKey`, `Gemini__ApiKey`, `Telegram__BotToken`, `Telegram__AdminUserIds`).
- **Entorno Railway:**
  - *Instrucciones documentadas (`infra/railway/README.md`):* describe 3 servicios (`pgvector`, `Api`, `Sandbox.Telegram`), inicialización con `infra/railway/init-db.sh` (usa seeds de desarrollo) y la restricción de que un token de bot de Telegram solo admite un sandbox encendido a la vez.
  - *Observaciones reportadas en auditoría previa:* diferencias entre la documentación de Railway y el despliegue observado (versión de PostgreSQL y nombres de servicios) y una fecha límite reportada de migración de configuración al **1 de enero de 2027**.
  - *Configuración actual en ejecución:* **no verificada**. No asumir que el servicio `pgvector` documentado ni PostgreSQL 18 representan el despliegue activo.
- **Limitaciones de seguridad y confiabilidad conocidas (reportadas en auditoría previa):**
  - `SEC-01`: la clave global `X-Api-Key` no provee autorización usuario→tenant; RLS **no** reemplaza la autorización en la `Api`.
  - El manejo de fallas en `Sandbox.Telegram` puede avanzar el offset de *long polling* sin entregar respuesta.
  - El modelo Gemini configurado y el modelo por defecto en BD difieren según lo reportado *(causa raíz de incidentes recientes en Telegram no confirmada)*.
  - La rotación de credenciales fue reportada por el dueño, pero **no verificada de forma independiente**.
  - Ver detalle en [`DECISIONS.md` §4](DECISIONS.md#4-discrepancias-y-limitaciones-conocidas-reportadas).

---

## 5. Pruebas y comandos de verificación

### Prerrequisitos
- `Core.Tests`: solo .NET SDK `10.0.402` (sin red ni BD).
- `Infrastructure.Tests` y `Api.Tests`: PostgreSQL local levantado (`docker compose -f infra/docker-compose.yml up -d`) con migraciones (`001`–`003`) y seeds aplicados; deben limpiar los datos que crean y nunca llamar a Gemini real.

### Comandos obligatorios de cierre (tareas de implementación)
Ejecutar desde la raíz del repositorio:

```bash
dotnet restore Akryonix.slnx
dotnet build Akryonix.slnx --no-restore
dotnet test Akryonix.slnx --no-build
```

---

## 6. Mapa de contexto para futuras tareas

Los contratos pueden referenciar **secciones específicas** en lugar de exigir lectura completa de documentos ajenos o de todas las migraciones (`AGENTS.md` completo sigue siendo obligatorio; ampliar a lectura completa cuando la exactitud o la seguridad lo requieran):

- **Reglas generales, límites de capas y P0/P1:** [`../AGENTS.md`](../AGENTS.md) (obligatorio completo)
- **Reglas de dominio BotIA e invariantes:** [`BOTIA_BUSINESS_RULES.md`](BOTIA_BUSINESS_RULES.md) (§2.x según tema; §4 para invariantes)
- **Decisiones aprobadas, pendientes y limitaciones:** [`DECISIONS.md`](DECISIONS.md) (§1–§2 decisiones, §4 discrepancias/limitaciones, §5 pendientes)
- **Esquema SQL, RLS y convenciones de migración:** [`../database/README.md`](../database/README.md) + **solo** las migraciones relevantes
- **Configuración local de Api y Sandbox:** [`../bot-ia/Api/README.md`](../bot-ia/Api/README.md), [`../bot-ia/Sandbox.Telegram/README.md`](../bot-ia/Sandbox.Telegram/README.md)
- **Despliegue de pruebas en Railway:** [`../infra/railway/README.md`](../infra/railway/README.md) (referencia documental; runtime actual no verificado)
