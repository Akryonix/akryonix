# Akryonix

Plataforma SaaS multi-tenant de IA para automatización comercial, atención al cliente y CRM. Su primer producto es **BotIA**, un asistente conversacional adaptable a cada negocio mediante configuración en `bot_configs` (sin lógica fija por rubro).

> **Productos SaaS vs. catálogo del cliente:** `saas_products` agrupa los productos que comercializa Akryonix (`bot_ia`, etc.); `products` almacena el catálogo propio de cada negocio cliente (*tenant*).

---

## Estado actual vs. alcance y hoja de ruta

### 1. Implementado actualmente en el repositorio
- **Backend .NET 10 (`bot-ia/`):**
  - `Core` (`Akryonix.BotIa.Core`): reglas de dominio e interfaces para `BotConfigs` (selección de bot, horarios `business_hours`, `enabled_tools`), `Catalog`, `Contacts`, `Conversations` (estados y ventana de servicio), `Messages` y `Orchestration` (`BotReplyGenerator`, `ChannelMessageReceiver`, `InboundMessageProcessor`, `ConversationHistory`).
  - `Infrastructure` (`Akryonix.BotIa.Infrastructure`): acceso a PostgreSQL mediante **Npgsql** y SQL explícito dentro de `TenantTransaction` (con RLS), adaptador REST de **Gemini** (`generateContent`, único proveedor LLM implementado) y `TelegramMessageSender`.
  - `Api` (`Akryonix.BotIa.Api`): endpoints REST de configuración para bots (`/api/tenants/{tenantId}/bots`, incluido `POST /{botId}/preview`) y productos (`/api/tenants/{tenantId}/products`), OpenAPI en `/openapi/v1.json`, JSON en `snake_case`, CORS configurable y autenticación provisional por encabezado `X-Api-Key`.
  - `Sandbox.Telegram` (`Akryonix.BotIa.Sandbox.Telegram`): aplicación de consola para pruebas por *long polling* en **Telegram** (canal inicial del piloto), con modo `/cliente` y modo `/admin` (propuesta y aplicación de configuración vía `Api`).
  - Pruebas automatizadas (`Core.Tests`, `Infrastructure.Tests`, `Api.Tests`).
- **Base de datos (`database/`):** migraciones `001` a `003` (incluyendo soporte de canal `telegram`), seeds inicial y de desarrollo, RLS por `tenant_id` y roles `akryonix_owner`, `akryonix_app` y `akryonix_api`.
- **Entorno de pruebas (`infra/`):** Docker Compose local y guía de pruebas en **Railway** ([`infra/railway/README.md`](infra/railway/README.md), que documenta `pgvector`, `Api` y `Sandbox.Telegram`; la configuración real en ejecución no ha sido verificada — ver [`docs/BACKEND_CONTEXT.md`](docs/BACKEND_CONTEXT.md) §4).
- **Frontend (`web/`):** base inicial en Next.js (TypeScript); las pantallas operativas completas del panel aún no están implementadas.

### 2. Alcance aprobado del piloto (pendiente o parcial en implementación)
- BotIA operando inicialmente en **Telegram**, seguido de canales de Meta (**WhatsApp Cloud API**, Instagram, Messenger).
- Capacidades del asistente: catálogo (implementado en prompt cuando `catalog = true`), detección de leads por IA, traspaso a humano (`handoff_rules`) y FAQ semántico (`pgvector`).
- **Pedidos y pagos manuales (aprobados para el piloto):** registro de pedidos al confirmar intención de compra, modificación previa a verificación, descuentos autorizados, aviso ante stock insuficiente, configuración de métodos/instrucciones de pago, solicitud de comprobante/referencia y verificación manual por dueño o empleado autorizado.
- **Resiliencia y operación:** soporte de modelos IA de respaldo + respuestas predefinidas ante fallas, participación humana en dos modos (traspaso de chat o validación interna) y configuración dinámica del negocio en PostgreSQL.

### 3. Funcionalidad planificada / aún no implementada
- Webhooks entrantes de Meta y worker en segundo plano para procesar `jobs` (`claim_next_job`, `release_stale_jobs`).
- Persistencia automática de leads, ejecución de FAQ semántico en flujo conversacional y flujo completo de handoff/notificaciones en producción.
- Esquema SQL, lógica de dominio y endpoints para pedidos y verificación manual de pagos.
- Autenticación real de usuarios del panel (Next.js + validación de token en `Api`) en reemplazo de `X-Api-Key`.
- Resiliencia multi-modelo de IA y configuración dinámica por negocio en PostgreSQL.

- Canal **Discord**: integración pendiente (después de webhooks y worker; ver [`docs/DECISIONS.md`](docs/DECISIONS.md)).

### 4. Funcionalidad futura (fuera del piloto)
- Integraciones automáticas de pago (bancos, Binance, verificación automática).
- Facturación SaaS (`saas_invoices`, `saas_payments`, SRI), múltiples bots con enrutamiento por canal, versionado de configuración, conocimiento por bot, productos adicionales (`producto-b`, `producto-c`), aplicación móvil e infraestructura propia de producción (DigitalOcean).

---

## Arquitectura y Stack Tecnológico

| Capa | Tecnología | Estado y notas clave |
| :--- | :--- | :--- |
| **Backend** | C# / ASP.NET Core **.NET 10** (`10.0.402`) | Arquitectura en capas (`Api`, `Core`, `Infrastructure`) + `Sandbox.Telegram`. |
| **Base de datos** | PostgreSQL 16+ + `pgcrypto` + `pgvector` 0.8+ | Acceso con **Npgsql** (sin EF Core), aislamiento por `tenant_id`, RLS y FKs compuestas. Versión real en Railway no verificada. |
| **IA** | Gemini REST (`generateContent`) | Único proveedor implementado; resiliencia/fallback aprobada pero pendiente de diseño. |
| **Frontend** | Next.js (TypeScript) en `web/` | Base inicial creada; panel completo en desarrollo. |
| **Pruebas piloto** | Railway + Docker | Entorno de pruebas (no producción). La guía documentada difiere de observaciones previas; estado real en ejecución no verificado. |

---

## Estructura actual del repositorio

```text
akryonix/
├── AGENTS.md                 # Gobernanza global y reglas obligatorias de ingeniería
├── CLAUDE.md                 # Adaptador ligero para Claude Code
├── Akryonix.slnx             # Solución .NET 10
├── global.json               # Versión fijada del SDK .NET (10.0.402)
├── docs/                     # Reglas de negocio, contexto técnico del backend y decisiones
├── database/                 # Migraciones SQL (001–003), seeds y documentación de BD
├── infra/                    # Docker Compose local y guías/scripts de pruebas en Railway
├── bot-ia/
│   ├── Core/                 # Reglas de negocio e interfaces (sin I/O ni paquetes externos)
│   ├── Core.Tests/           # Pruebas unitarias xUnit de Core
│   ├── Infrastructure/       # Repositorios Npgsql, GeminiLlmProvider y TelegramMessageSender
│   ├── Infrastructure.Tests/ # Pruebas de integración contra PostgreSQL local
│   ├── Api/                  # Endpoints REST de configuración (/api/tenants/...), OpenAPI
│   ├── Api.Tests/            # Pruebas HTTP de la Api
│   └── Sandbox.Telegram/     # Consola de pruebas por long polling en Telegram (no producción)
└── web/                      # Base inicial del panel web en Next.js (TypeScript)
```

---

## Guía rápida y documentación relacionada

### Requisitos previos (backend)
- .NET SDK **10.0.402** (fijado en `global.json`)
- PostgreSQL 16+ con `pgcrypto` y `pgvector` 0.8+ (local vía `infra/docker-compose.yml`)
- Clave de API de Gemini y credenciales locales en `dotnet user-secrets` (nunca en el repositorio)
- **Contrato OpenAPI:** mantener sincronizados los endpoints de `bot-ia/Api` (`/openapi/v1.json`) con los contratos de integración del frontend (`web/`).

### Documentos de referencia
- Gobernanza y reglas obligatorias: [`AGENTS.md`](AGENTS.md)
- Reglas de negocio de BotIA: [`docs/BOTIA_BUSINESS_RULES.md`](docs/BOTIA_BUSINESS_RULES.md)
- Contexto técnico del backend: [`docs/BACKEND_CONTEXT.md`](docs/BACKEND_CONTEXT.md)
- Registro de decisiones y pendientes: [`docs/DECISIONS.md`](docs/DECISIONS.md)
- Base de datos y migraciones: [`database/README.md`](database/README.md)
- API REST local: [`bot-ia/Api/README.md`](bot-ia/Api/README.md)
- Sandbox de Telegram: [`bot-ia/Sandbox.Telegram/README.md`](bot-ia/Sandbox.Telegram/README.md)
- Entorno de pruebas en Railway: [`infra/railway/README.md`](infra/railway/README.md)
