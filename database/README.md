# Base de Datos de Akryonix (`database/`)

Documentación del modelo de datos, estrategia multi-tenant y esquema SQL de **Akryonix** sobre **PostgreSQL + `pgvector`**.

---

## Archivos de Esquema y Seeds

* **Migraciones:**
  * [`database/migrations/001_initial_schema.sql`](migrations/001_initial_schema.sql) — esquema inicial multi-tenant, catálogo SaaS, canales, bots, conversaciones, mensajes, leads y cola de trabajos.
  * [`database/migrations/002_bot_phase.sql`](migrations/002_bot_phase.sql) — roles (`akryonix_owner`, `akryonix_app`), RLS, conocimiento vectorial y autenticación.
  * [`database/migrations/003_telegram_channel.sql`](migrations/003_telegram_channel.sql) — habilitación del canal `telegram` en `channels.type`.
  * [`database/migrations/004_telegram_update_id.sql`](migrations/004_telegram_update_id.sql) — idempotencia durable de updates de Telegram por tenant, canal y `update_id`.
  * [`database/migrations/005_telegram_inbound_processing.sql`](migrations/005_telegram_inbound_processing.sql) — tabla `telegram_inbound_processing`: estado durable del procesamiento de cada mensaje entrante de Telegram (clave única `tenant, canal, chat, mensaje`), con `UNIQUE (tenant_id, id)` adicionales en `messages` y `webhook_events` para las FK compuestas. No modifica restricciones existentes; los ids externos de Telegram en `messages` usan el prefijo `tg:<channel_id>:<chat_id>:<message_id>`, de modo que el índice único por tenant no colisiona entre canales ni con ids de WhatsApp.
  * [`database/migrations/006_telegram_outbound_deliveries.sql`](migrations/006_telegram_outbound_deliveries.sql) — tabla `telegram_outbound_deliveries`: estado durable de entrega de respuestas salientes de Telegram (`pending`, `sending`, `sent`, `failed`, `uncertain`, `suppressed`), con clave única `(tenant_id, outbound_message_id)`, RLS, `UNIQUE (tenant_id, id)` adicional en `telegram_inbound_processing` y FK compuestas por tenant.
  * [`database/migrations/007_restricted_job_claim.sql`](migrations/007_restricted_job_claim.sql) — función `claim_next_job_restricted(producto, tipos, tenants)` (`SECURITY DEFINER`, `search_path` fijo, `EXECUTE` solo para `akryonix_app`): reclama con `FOR UPDATE SKIP LOCKED` únicamente jobs de los tipos y tenants piloto indicados (solo `process_webhook_event`, `process_inbound_message` y `send_outbound_message`). No modifica `claim_next_job`.
  * [`database/migrations/008_user_and_catalog_alignment.sql`](migrations/008_user_and_catalog_alignment.sql) — añade `users.phone`/`country` opcionales y la clasificación canónica `products.item_type` (`product`/`service`); conserva el stock físico, normaliza el stock de servicios a cero y mantiene `attributes.item_type` por compatibilidad.
  * [`database/migrations/009_authentication_foundation.sql`](migrations/009_authentication_foundation.sql) — identidad global `auth_accounts` (correo normalizado único, contraseña opaca, verificación y estado) separada de las membresías `users` (columna `account_id`, una membresía por cuenta y negocio, rol y estado por negocio). Conserva `users.id`/`tenant_id` y las FKs compuestas, mueve las contraseñas heredadas a la cuenta, deja sin vincular (no autenticables) las membresías sin correo válido y aborta sin cambios si hay correos normalizados ambiguos. Sin acceso directo del rol de aplicación a `auth_accounts`: solo funciones `SECURITY DEFINER` (`auth_get_account_by_email`, `auth_list_account_memberships`, `auth_resolve_membership`, `auth_provision_business_owner`). Retira el `EXECUTE` de las funciones `auth_find_*` heredadas.
  * [`database/migrations/010_authentication_sessions.sql`](migrations/010_authentication_sessions.sql) — sesiones de autenticación, refresh tokens rotativos con historial de reutilización y tokens de verificación/recuperación a nivel de cuenta global, con funciones `SECURITY DEFINER` atómicas y sin acceso directo para el rol de aplicación. Conserva todos los registros y las FKs; los tokens heredados no son válidos.
  * [`database/migrations/012_google_account_identities.sql`](migrations/012_google_account_identities.sql) — identidades de Google a nivel de cuenta global (`auth_google_identities`: una por cuenta, `UNIQUE (provider, subject)` con el `sub` estable) y desafíos persistentes de un solo uso (`auth_google_challenges`: solo hashes SHA-256, vigencia máxima de 5 minutos, propósito `login` o `link`; los de vinculación quedan atados a cuenta y sesión). RLS sin políticas ni permisos directos; solo funciones `SECURITY DEFINER` (`auth_google_create_login_challenge`, `auth_google_create_link_challenge`, `auth_google_login`, `auth_google_link`). No toca `user_identities` (heredada, sin efecto en la autenticación) y conserva el control de versión de credencial de la migración 011: la aplicación sigue sin `EXECUTE` sobre `auth_create_session`.
  * [`database/migrations/013_orders_and_inventory.sql`](migrations/013_orders_and_inventory.sql) — pedidos y inventario compartido (`ACR-PILOT-S2`): `orders` (un borrador abierto por contacto, estados `draft`/`pending_payment`/`cancelled`, total en centavos), `order_items` (precio y nombre congelados, cantidad 1–1000) y `inventory_movements` (libro append-only de movimientos de `products.stock_quantity`, clave única por operación para evitar doble descuento y una sola restitución por cancelación). RLS por tenant, FKs compuestas y `UNIQUE (tenant_id, id)` nuevo en `products`; la aplicación solo tiene `SELECT`/`INSERT` sobre el libro. No existe estado «pagado»: la verificación de pagos sigue pendiente.
* **Seeds:**
  * [`database/seeds/001_initial_seed.sql`](seeds/001_initial_seed.sql) — catálogo SaaS y planes base.
  * [`database/seeds/002_dev_bot_configs_seed.sql`](seeds/002_dev_bot_configs_seed.sql) y [`database/seeds/003_dev_sandbox_ventas_seed.sql`](seeds/003_dev_sandbox_ventas_seed.sql) — datos de desarrollo/pruebas para el sandbox (nunca van a producción).

```bash
psql "$DATABASE_URL" -f database/migrations/001_initial_schema.sql
psql "$DATABASE_URL" -f database/migrations/002_bot_phase.sql
psql "$DATABASE_URL" -f database/migrations/003_telegram_channel.sql
psql "$DATABASE_URL" -f database/migrations/004_telegram_update_id.sql
psql "$DATABASE_URL" -f database/migrations/005_telegram_inbound_processing.sql
psql "$DATABASE_URL" -f database/migrations/006_telegram_outbound_deliveries.sql
psql "$DATABASE_URL" -f database/migrations/007_restricted_job_claim.sql
psql "$DATABASE_URL" -f database/migrations/008_user_and_catalog_alignment.sql
psql "$DATABASE_URL" -f database/migrations/009_authentication_foundation.sql
psql "$DATABASE_URL" -f database/migrations/010_authentication_sessions.sql
psql "$DATABASE_URL" -f database/migrations/011_authentication_credential_fencing.sql
psql "$DATABASE_URL" -f database/migrations/012_google_account_identities.sql
psql "$DATABASE_URL" -f database/migrations/013_orders_and_inventory.sql
psql "$DATABASE_URL" -f database/seeds/001_initial_seed.sql
```

En el entorno de pruebas en Railway la guía documenta [`infra/railway/init-db.sh`](../infra/railway/init-db.sh), que registra archivos aplicados en `akryonix_applied_sql` e incluye los seeds de desarrollo *(estado real de ejecución en Railway no verificado; ver [`docs/BACKEND_CONTEXT.md`](../docs/BACKEND_CONTEXT.md) §4)*. Las migraciones deben ejecutarse con un usuario administrador (por ejemplo `postgres` en local/Railway o un rol administrativo en servidor propio). `002` corre en una sola transacción: si algo falla, no se aplica nada.

### Configuración local de pruebas de autenticación

Aplica las migraciones 011 y 012 antes de ejecutar la API y las pruebas de autenticación. La creación de sesión
comprueba bajo bloqueo de cuenta la versión de credencial observada durante el login. La recuperación
usa el mismo bloqueo, incrementa la versión y revoca las sesiones en una sola transacción. El rol de
aplicación solo puede crear sesiones mediante `auth_create_verified_session`.

Las pruebas de autenticación requieren dos variables de entorno del proceso: `AKRYONIX_TEST_DB` para el rol de
aplicación y `AKRYONIX_TEST_ADMIN_DB` para el rol que crea bases temporales y limpia identidades globales. Ambas
cadenas deben apuntar al mismo host local, puerto y base; las conexiones remotas se rechazan antes de abrirse.
Configura las credenciales locales solo en la sesión de terminal que ejecutará `dotnet test`; no las imprimas ni las
guardes en archivos versionados.

---

## Roles de Base de Datos

`002_bot_phase.sql` crea dos roles sin login:

| Rol | Uso | Notas |
| :--- | :--- | :--- |
| `akryonix_owner` | Dueño de tablas y funciones. Corre las migraciones. | Como dueño **se salta el RLS**: la aplicación nunca debe conectarse con él. Las funciones `SECURITY DEFINER` corren con este rol. |
| `akryonix_app` | Rol de la aplicación. | Sin ownership, sin `BYPASSRLS`. Lectura y escritura en tablas operativas; solo lectura en el catálogo SaaS; solo `INSERT`/`SELECT` en `audit_logs`. |

El usuario con login del backend se crea fuera de las migraciones (la contraseña no va en el repositorio):

```sql
CREATE ROLE akryonix_api LOGIN PASSWORD '***' IN ROLE akryonix_app;
```

> No otorgar `akryonix_owner` al usuario del backend: eso desactivaría el RLS para la aplicación.

---

## Estrategia Multi-Tenant y Escalabilidad

Akryonix utiliza un modelo de **Base de Datos Compartida + Esquema Compartido (Pool)**:

1. **Aislamiento por `tenant_id`:** Toda tabla operativa pertenece a un cliente (`tenant_id UUID NOT NULL`) con índices compuestos encabezados por `tenant_id` para consultas rápidas y aisladas.
2. **Triple capa de seguridad:**
   * **Backend (`Npgsql` y SQL explícito):** Toda consulta y escritura en `Infrastructure` filtra explícitamente por `tenant_id` y se ejecuta dentro de `TenantTransaction`, que fija el contexto de sesión antes de operar.
   * **PostgreSQL (RLS):** Políticas *Row-Level Security* basadas en `current_setting('app.current_tenant', true)::uuid`.
   * **FKs compuestas `(tenant_id, id)`:** Una fila solo puede apuntar a un padre del **mismo** tenant (canal, contacto, conversación, usuario, bot, documento). Así no se pueden mezclar datos de dos clientes aunque falle el filtro de la aplicación.
3. **Escalabilidad multi-producto:** Las tablas de plataforma (`saas_products`, `saas_plans`, `saas_plan_products`, `subscriptions`, `tenant_product_overrides`) desacoplan el catálogo de productos SaaS de Akryonix (`bot_ia`, etc.) de las tablas operativas de cada módulo. `jobs.product_code` y `usage_daily.product_code` son FK a `saas_products.code`.
4. **Flexibilidad por rubro (`JSONB` + `pgvector`):** Cada cliente maneja atributos variables en su catálogo (`products.attributes`) y base de conocimiento vectorial (`knowledge_items.embedding`) sin crear tablas ni esquemas separados. BotIA se adapta a cada negocio por configuración (`bot_configs`), no con tablas por tipo de negocio.

> **`saas_products` vs. `products`:** `saas_products` son los productos que vende Akryonix; `products` es el catálogo que vende cada cliente. Los tipos de negocio (ventas, citas, etc.) **no** son filas de `saas_products`.

---

## Diagrama Entidad-Relación (Vista Lógica del Esquema Vigente)

```text
[saas_plans] 1───* [saas_plan_products] *───1 [saas_products]
     │ 1                                            │ 1
     ▼ *                                            ▼ *
[subscriptions] *───1 [tenants] 1───* [tenant_product_overrides]
                          │ 1
      ┌──────────────┬────┴─────────────┬─────────────────┐
      ▼ *            ▼ *                ▼ *               ▼ *
   [users]       [channels]    [knowledge_documents]  [usage_daily]
                     │ 1                │ 1
                     │                  ▼ *
                     │           [knowledge_items]
                     ├──* [bot_configs]        (1 activo por canal; channel_id NULL = bot por defecto)
                     ├──* [message_templates]
                     ├──* [webhook_events]
                     └──* [contacts] 1───* [leads]
                              │ 1             ▲
                              ▼ *             │
                        [conversations] ──────┘
                         │ *        │ 1
       [bot_configs] 1───┘          ▼ *
                                [messages]

[users] 1───* [user_identities] · [user_sessions] · [auth_tokens] · [invitations] (invited_by) · [audit_logs]
```

*(Además de las tablas independientes por tenant: `products` y `jobs`).*

---

## Reglas Críticas de Diseño

> **Esquema existente vs. comportamiento de aplicación:** La existencia de una tabla, columna o función `SECURITY DEFINER` en las migraciones **no** implica que el comportamiento correspondiente esté implementado en `bot-ia/` (ver resumen al final de esta sección).

* **Autenticación Email + OAuth (Google / Facebook):** *(esquema y funciones creados; integración de aplicación pendiente)*
  * `users.email` es único a nivel global **sin distinguir mayúsculas** (índice único `uq_users_email_lower` sobre `LOWER(email)`) y `users.password_hash` es *nullable* para permitir registro/login sin contraseña vía OAuth.
  * **Desde la migración 010**, las sesiones del panel viven a nivel de cuenta: `auth_sessions` (expiración absoluta de 7 días, revocación irreversible por trigger, negocio y membresía seleccionados con `selection_version`), `auth_refresh_tokens` (un solo token vigente por sesión por índice parcial único; historial de consumo para detectar reutilización) y `auth_account_tokens` (verificación de correo y recuperación, un solo uso, un pendiente por cuenta y propósito). Solo se guardan hashes SHA-256 hexadecimales (CHECK). Las tres tablas tienen RLS sin políticas y sin `GRANT` para la aplicación; se operan únicamente con funciones `SECURITY DEFINER` (`auth_create_session`, `auth_get_session`, `auth_rotate_refresh_token`, `auth_select_tenant`, `auth_revoke_session`, `auth_issue_account_token`, `auth_verify_email`, `auth_reset_password`, `auth_get_account_summary`). Las tablas heredadas `user_sessions`, `auth_tokens` e `invitations` no se modifican ni se reutilizan: sus tokens no son válidos en el mecanismo nuevo.
  * **Desde la migración 009**, la identidad vive en `auth_accounts` (`email_normalized` único sin distinguir mayúsculas; única fuente de `password_hash`, verificación y estado) y `users` es la membresía por negocio: `UNIQUE (tenant_id, lower(email))`, `UNIQUE (account_id, tenant_id)` y un `CHECK` que impide que una membresía vinculada conserve `password_hash`. `users.password_hash`, `users.email_verified` y las funciones `auth_find_*` son heredados y no autoritativos. Una membresía con `account_id` nulo no puede autenticarse.
  * `users.phone` y `users.country` son opcionales; no participan en autenticación ni tienen restricciones de unicidad.
  * `user_identities` almacena los proveedores vinculados (`'google'`, `'facebook'`) con restricción `UNIQUE (provider, provider_user_id)` y `UNIQUE (user_id, provider)`, permitiendo que un mismo usuario vincule ambos botones sin duplicar cuentas.
  * `user_sessions` guarda el hash del *refresh token* de cada sesión del dashboard (con `revoked_at` para cerrar sesiones).
  * `auth_tokens` guarda el hash de los tokens de verificación de email y recuperación de contraseña (de un solo uso: `used_at`).
  * `invitations` permite invitar al equipo; el comportamiento **esperado** en backend es validar `saas_plans.max_users` antes de crear la invitación *(no implementado)*. Solo puede haber una invitación pendiente por email y tenant.
  * Todos los tokens se deben guardar **hasheados**, nunca en claro.
* **Operaciones Pre-Tenant con RLS (`SECURITY DEFINER`):**
  * El usuario de BD de la aplicación **no** debe tener `SUPERUSER`, `BYPASSRLS` ni ser dueño de las tablas (ver *Roles*).
  * **Cada operación tenant abre una transacción** (`TenantTransaction`) y ejecuta como primera instrucción `SELECT set_config('app.current_tenant', '<tenant_uuid>', true);`. El tercer parámetro (`true`) hace que el valor dure solo hasta el fin de la transacción: fuera de una transacción se pierde en la siguiente instrucción y el RLS no devolvería filas.
  * Para las consultas previas a conocer el `tenant_id` existen funciones `SECURITY DEFINER` acotadas. Solo `akryonix_app` puede ejecutarlas (`REVOKE EXECUTE ... FROM PUBLIC`):
    * `auth_find_user_by_email(p_email)` — login tradicional *(no consumida aún por la `Api`)*.
    * `auth_find_user_by_identity(p_provider, p_provider_user_id)` — login con Google / Facebook *(no consumida aún por la `Api`)*.
    * `auth_find_session(p_refresh_token_hash)` — refrescar sesión del dashboard *(no consumida aún por la `Api`)*.
    * `auth_find_token(p_token_hash, p_type)` — verificar email / recuperar contraseña *(no consumida aún por la `Api`)*.
    * `auth_find_invitation(p_token_hash)` — aceptar una invitación *(no consumida aún por la `Api`)*.
    * `resolve_channel_tenant(p_channel_type, p_external_account_id)` — resolución de webhook entrante *(sin endpoint webhook implementado)*.
    * `claim_next_job(p_product_code)` — polling del worker con `FOR UPDATE SKIP LOCKED` *(sin worker implementado)*.
    * `release_stale_jobs(p_timeout)` — liberar jobs trabados *(sin invocación periódica implementada)*.
  * Las funciones de autenticación devuelven solo registros vigentes (no expirados, no usados, no revocados). El consumo desde backend (fijar `app.current_tenant` y actualizar la fila bajo RLS) **aún no está implementado**.
* **Webhooks e Idempotencia:**
  * Diseño objetivo: cada webhook entrante se guarda apenas llega en `webhook_events` y se procesa después por la cola (job `process_webhook_event`). El payload crudo vive aquí; `messages` ya no tiene `raw_payload`.
  * `webhook_events` conserva `UNIQUE (tenant_id, channel_id, payload_hash)` y el backend calcula el SHA-256 del cuerpo crudo para reconocer entregas exactamente iguales.
  * Los eventos `telegram_update` requieren `telegram_update_id` no negativo y son únicos por `(tenant_id, channel_id, telegram_update_id)`, aunque cambie el formato JSON del reintento.
  * `messages` mantiene su índice único parcial sobre `(tenant_id, external_message_id)` como segunda barrera.
  * Depuración periódica de `webhook_events` ya procesados (ej. más de 30 días): recomendación operativa **no implementada**.
* **Canales:**
  * El esquema soporta `'telegram'` (migración `003`), además de los canales de Meta (`whatsapp`, etc.).
  * `channels.waba_id` y `token_expires_at` soportan el *Embedded Signup* de Meta *(flujo no implementado)*.
  * `channels.connection_status` (`'connected'`, `'token_expired'`, `'error'`) permite avisar en el dashboard cuando un canal se cae *(gestión en panel no implementada)*.
  * `channels.encrypted_access_token` existe para almacenar tokens de acceso cifrados desde la aplicación; **el cifrado/descifrado en aplicación aún no está implementado**.
* **Bots (`bot_configs`):**
  * **Un solo bot activo por canal** (`uq_bot_configs_channel_active`) y **un solo bot por defecto por tenant** (`channel_id IS NULL`, `uq_bot_configs_tenant_default`). El selector usa el bot del canal y, si no hay, el bot por defecto.
  * `enabled_tools` (`JSONB`) define qué puede hacer el bot, por ejemplo `{"catalog": true, "leads": true, "faq": true, "handoff": true}`.
  * `handoff_rules`, `business_hours` y `enabled_tools` deben ser objetos JSON (CHECK); su contenido se valida en el backend antes de guardarlo.
  * `conversations.bot_config_id` registra qué bot atendió cada conversación (si el bot se borra, queda en `NULL`).
  * Varios bots en el mismo canal (reglas de enrutamiento), versiones de configuración y conocimiento distinto por bot quedan para después del piloto.
* **Base de Conocimiento:**
  * `knowledge_documents` registra cada archivo subido (PDF, catálogo) y su estado de procesamiento (`'pending'`, `'processing'`, `'ready'`, `'error'`).
  * `knowledge_items.document_id` agrupa los fragmentos de un mismo archivo; al borrar el documento se borran sus fragmentos. Los items cargados a mano (FAQ) quedan con `document_id` en `NULL`.
* **Plantillas de WhatsApp:** `message_templates` guarda las plantillas por canal y su estado en Meta (`meta_status`). Son obligatorias para escribir al cliente fuera de la ventana de 24 h de WhatsApp.
* **Control de Ventana de 24h (WhatsApp):** `conversations.last_inbound_at` determina si en WhatsApp se pueden enviar mensajes libres o si se requiere plantilla aprobada.
* **Conversaciones de prueba:** `conversations.is_test` permite probar el bot sin generar leads ni contar consumo.
* **Unicidad de Suscripción y Trial Estilo Stripe (Opcional):**
  * `saas_plans.trial_days` (`0` = sin trial) y `saas_plan_products.trial_limits` (`JSONB`) permiten configurar y editar la duración y el consumo máximo de prueba por plan.
  * El estado de prueba vive **solo** en `subscriptions` (`status = 'trialing'` y `trial_ends_at`). `tenants.status` solo acepta `'active'` o `'suspended'`.
  * Se puede extender o ajustar un trial puntual por cliente desde `subscriptions.trial_ends_at` y `tenant_product_overrides.custom_limits`.
  * `uq_subscriptions_tenant_active` garantiza como máximo una suscripción `'active'` o `'trialing'` por tenant.
* **Unicidad de Conversación Abierta:**
  * `uq_conversations_open_contact` garantiza como máximo una conversación abierta (`'bot'` o `'human'`) por `(tenant_id, channel_id, contact_id)`.
* **Estados y tipos validados:** Todos los campos de estado y tipo tienen `CHECK` con sus valores permitidos (por ejemplo `conversations.status`, `messages.message_type`, `leads.stage`, `jobs.job_type`). Un valor mal escrito falla al guardar. Para agregar un valor nuevo se crea una migración.
* **Cola de Trabajos (`jobs`):** *(esquema y funciones creados; worker no implementado)*
  * `claim_next_job` solo toma jobs con `attempts < max_attempts`.
  * Comportamiento previsto: si el worker falla, el backend devuelve el job a `'pending'` con un `available_at` posterior o lo marca `'failed'`.
  * `release_stale_jobs(p_timeout)` (documentado con valor por defecto de 5 minutos, espera exponencial 30 s, 60 s, 120 s… o `'failed'` al agotar intentos; *detalle exacto en SQL requiere verificación si se modifica*) libera los jobs trabados en `'processing'`. La llamada periódica desde el worker **no está implementada**.
* **Consumo (`usage_daily`):** *(tabla creada; escritura automática no verificada/no implementada en el flujo actual)* El comportamiento previsto en backend es `INSERT ... ON CONFLICT (tenant_id, product_code, usage_date) DO UPDATE` sumando los contadores, para no duplicar filas.
* **Contabilidad de Costos:** Los montos monetarios se guardan en enteros (`price_cents`, `estimated_value_cents`) y los costos granulares de IA/mensajería en micro-dólares (`estimated_cost_micros`, donde $1\text{ USD} = 1{,}000{,}000\text{ micros}$).
* **Leads (núcleo CRM):** `leads` es parte del núcleo, no de un módulo de ventas. Incluye `source` (documentado originalmente como `'whatsapp_bot'`, `'web_service'`, `'manual'`; *verificar valores vigentes del `CHECK` en SQL*) y `metadata JSONB` para gestionar tanto leads del bot como solicitudes de páginas web.
* **Auditoría (`audit_logs`):** *(tabla inmutable creada; integración en aplicación no implementada)* Está diseñada para registrar quién cambió el prompt, conectó un canal o borró información. La aplicación solo puede insertar y leer.
* **Dimensión de Embeddings (`pgvector`):** `knowledge_items.embedding` está definido como `vector(1536)`. Si se utiliza Gemini (`gemini-embedding-001`), configurar explícitamente `outputDimensionality = 1536` al generar embeddings (o ajustar la columna a `vector(768)` si se opta por 768 dimensiones).
* **Búsqueda vectorial con RLS:** El filtro de RLS se aplica después del escaneo HNSW, así que un tenant pequeño podría recibir 0 resultados. `002` configura `hnsw.iterative_scan = relaxed_order` a nivel de base de datos (requiere `pgvector` 0.8+). Si no se pudo aplicar (aparece un `WARNING` al migrar), el backend debe ejecutar `SET LOCAL hnsw.iterative_scan = relaxed_order` en la transacción de búsqueda.
* **Catálogo de productos y servicios:** `products.item_type` es la clasificación canónica (`product` o `service`). Los productos físicos conservan `stock_quantity >= 0`; los servicios siempre guardan `stock_quantity = 0` y no representan inventario. `attributes.item_type` se conserva como representación compatible para clientes existentes.
* **Triggers `updated_at`:** La función `set_updated_at()` actualiza automáticamente `updated_at` en cada `UPDATE` de las tablas operativas y de catálogo (excepto `messages` y `audit_logs`, que no se editan).

### Estado de implementación (estructura SQL vs. comportamiento en aplicación)

| Capacidad | En esquema SQL (`database/migrations/`) | Comportamiento en aplicación (`bot-ia/`) |
| :--- | :--- | :--- |
| **Webhooks** | Tabla `webhook_events` (`UNIQUE` por `payload_hash`), índice único parcial en `messages`, `resolve_channel_tenant`. | **No implementado** (recepción HTTP, hash SHA-256, deduplicación, encolado y depuración). |
| **Worker y cola `jobs`** | Tabla `jobs`, `CHECK` en `job_type`, `claim_next_job`. | **No implementado** (polling y ejecución en segundo plano). |
| **Reintentos y recuperación** | Función `release_stale_jobs(p_timeout)` *(detalles de backoff/timeout a verificar en SQL)*. | **No implementado** (invocación periódica y programación de reintentos). |
| **Contabilidad de consumo** | Tabla `usage_daily` y columnas enteras de costos. | **No implementado / requiere verificación** (upsert automático desde backend). |
| **Cifrado de tokens de canal** | Columna `channels.encrypted_access_token`. | **No implementado** (cifrado/descifrado en capa de aplicación). |
| **Registro de auditoría** | Tabla inmutable `audit_logs` (`INSERT`/`SELECT` para `akryonix_app`). | **No implementado** (escritura automática ante cambios sensibles). |
| **Funciones de autenticación** | Tablas `users`, `user_identities`, `user_sessions`, `auth_tokens`, `invitations` y funciones `auth_find_*`. | **No implementado en `Api`** (validación de token, sesiones, OAuth, invitaciones y `max_users`). |

---

## Planificado vs. Fuera del Alcance Actual

### Planificado dentro del piloto (NO implementado aún en el esquema SQL)
* **Pedidos y verificación manual de pagos (`ACR-DEC-004` a `ACR-DEC-013`):** El registro de pedidos tras confirmación de intención de compra, modificación antes de verificación, configuración de métodos e instrucciones de pago, registro de comprobantes/referencias y verificación manual de pagos están aprobados para el piloto, pero solo existen las tablas del pedido y del inventario (migración `013`, `ACR-DEC-015`); la verificación manual de pagos, los métodos de pago y la evidencia siguen **sin tablas ni migraciones** y se diseñarán en una migración futura.
* **Configuración dinámica por negocio (`ACR-DEC-005`):** Su almacenamiento en PostgreSQL (equivalente dinámico a un `SKILL.md` por negocio) está aprobado como enfoque, pendiente de diseño de esquema y formato.

### Fuera del Alcance Actual (pospiloto)
Se evaluarán en migraciones posteriores cuando se definan:

* **Pagos automáticos y facturación SaaS:** integraciones bancarias automáticas, Binance, verificación automática de pagos, `saas_invoices`, `saas_payments` y factura electrónica del SRI.
* **CRM ampliado:** `tags`, `contact_tags`, `conversation_notes`, `quick_replies`.
* **Bots avanzados:** varios bots por canal (`bot_routing_rules`), versiones de configuración (`bot_config_versions`) y conocimiento por bot (`bot_knowledge`).
* **Crecimiento:** `campaigns`, `product_images`, `api_keys`, `integrations`.

---

## Convenciones para Nuevas Migraciones

* No modificar migraciones ya aplicadas o existentes (`001`, `002`, `003`).
* Nombrar los archivos en `database/migrations/` de forma secuencial: `004_...sql`, etc.
* Envolver cada migración en `BEGIN; ... COMMIT;` y empezar con `SET ROLE akryonix_owner;` para que los objetos nuevos queden con el dueño correcto y hereden los permisos por defecto de `akryonix_app`.
* Toda tabla nueva que almacene datos de un cliente debe incluir:
  * `tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE`.
  * Índice compuesto encabezado por `tenant_id`.
  * FKs compuestas `(tenant_id, <columna>)` hacia otras tablas del tenant (el padre necesita `UNIQUE (tenant_id, id)`). Para columnas *nullable* usar `ON DELETE SET NULL (<columna>)` para no anular `tenant_id`.
  * `CHECK` en cada campo de estado o tipo.
  * Trigger `set_updated_at()` y política RLS `tenant_isolation_policy`.
* Toda función `SECURITY DEFINER` nueva debe declarar `SET search_path = public, pg_temp` y devolver solo las columnas necesarias.
