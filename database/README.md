# Base de Datos de Akryonix (`database/`)

Documentación del modelo de datos, estrategia multi-tenant y esquema SQL de **Akryonix** sobre **PostgreSQL + `pgvector`**.

---

## Archivos de Esquema y Seeds

* **Migración inicial:** [`database/migrations/001_initial_schema.sql`](migrations/001_initial_schema.sql)
* **Fase bot (roles, seguridad multi-tenant, canales, conocimiento y autenticación):** [`database/migrations/002_bot_phase.sql`](migrations/002_bot_phase.sql)
* **Seed inicial (catálogo SaaS y planes):** [`database/seeds/001_initial_seed.sql`](seeds/001_initial_seed.sql)

```bash
psql "$DATABASE_URL" -f database/migrations/001_initial_schema.sql
psql "$DATABASE_URL" -f database/migrations/002_bot_phase.sql
psql "$DATABASE_URL" -f database/seeds/001_initial_seed.sql
```

Las migraciones se ejecutan con un usuario administrador (por ejemplo `doadmin` en DigitalOcean). `002` corre en una sola transacción: si algo falla, no se aplica nada.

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
   * **Backend (EF Core):** *Global Query Filters* automáticos por `TenantId` en el `DbContext`.
   * **PostgreSQL (RLS):** Políticas *Row-Level Security* basadas en `current_setting('app.current_tenant', true)::uuid`.
   * **FKs compuestas `(tenant_id, id)`:** Una fila solo puede apuntar a un padre del **mismo** tenant (canal, contacto, conversación, usuario, bot, documento). Así no se pueden mezclar datos de dos clientes aunque falle el filtro de la aplicación.
3. **Escalabilidad multi-producto:** Las tablas de plataforma (`saas_products`, `saas_plans`, `saas_plan_products`, `subscriptions`, `tenant_product_overrides`) desacoplan el catálogo de productos SaaS de Akryonix (`bot_ia`, `producto_b`, `producto_c`) de las tablas operativas de cada módulo. `jobs.product_code` y `usage_daily.product_code` son FK a `saas_products.code`.
4. **Flexibilidad por rubro (`JSONB` + `pgvector`):** Cada cliente maneja atributos variables en su catálogo (`products.attributes`) y base de conocimiento vectorial (`knowledge_items.embedding`) sin crear tablas ni esquemas separados. BotIA se adapta a cada negocio por configuración (`bot_configs`), no con tablas por tipo de negocio.

> **`saas_products` vs. `products`:** `saas_products` son los productos que vende Akryonix; `products` es el catálogo que vende cada cliente. Los tipos de negocio (ventas, citas, etc.) **no** son filas de `saas_products`.

---

## Diagrama Entidad-Relación (Vista Lógica)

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

* **Autenticación Email + OAuth (Google / Facebook):**
  * `users.email` es único a nivel global **sin distinguir mayúsculas** (índice único `uq_users_email_lower` sobre `LOWER(email)`) y `users.password_hash` es *nullable* para permitir registro/login sin contraseña vía OAuth.
  * `user_identities` almacena los proveedores vinculados (`'google'`, `'facebook'`) con restricción `UNIQUE (provider, provider_user_id)` y `UNIQUE (user_id, provider)`, permitiendo que un mismo usuario vincule ambos botones sin duplicar cuentas.
  * `user_sessions` guarda el hash del *refresh token* de cada sesión del dashboard (con `revoked_at` para cerrar sesiones).
  * `auth_tokens` guarda el hash de los tokens de verificación de email y recuperación de contraseña (de un solo uso: `used_at`).
  * `invitations` permite invitar al equipo; el backend valida `saas_plans.max_users` antes de crear la invitación. Solo puede haber una invitación pendiente por email y tenant.
  * Todos los tokens se guardan **hasheados**, nunca en claro.
* **Operaciones Pre-Tenant con RLS (`SECURITY DEFINER`):**
  * El usuario de BD de la aplicación **no** debe tener `SUPERUSER`, `BYPASSRLS` ni ser dueño de las tablas (ver *Roles*).
  * **Cada request abre una transacción** y ejecuta como primera instrucción `SELECT set_config('app.current_tenant', '<tenant_uuid>', true);`. El tercer parámetro (`true`) hace que el valor dure solo hasta el fin de la transacción: fuera de una transacción se pierde en la siguiente instrucción y el RLS no devolvería filas.
  * Para las consultas previas a conocer el `tenant_id` existen funciones `SECURITY DEFINER` acotadas. Solo `akryonix_app` puede ejecutarlas (`REVOKE EXECUTE ... FROM PUBLIC`):
    * `auth_find_user_by_email(p_email)` — login tradicional.
    * `auth_find_user_by_identity(p_provider, p_provider_user_id)` — login con Google / Facebook.
    * `auth_find_session(p_refresh_token_hash)` — refrescar sesión del dashboard.
    * `auth_find_token(p_token_hash, p_type)` — verificar email / recuperar contraseña.
    * `auth_find_invitation(p_token_hash)` — aceptar una invitación.
    * `resolve_channel_tenant(p_channel_type, p_external_account_id)` — resolución de webhook entrante.
    * `claim_next_job(p_product_code)` — polling del worker con `FOR UPDATE SKIP LOCKED`.
    * `release_stale_jobs(p_timeout)` — liberar jobs trabados.
  * Las funciones de autenticación solo devuelven registros vigentes (no expirados, no usados, no revocados). Después, el backend fija `app.current_tenant` y actualiza la fila bajo RLS.
* **Webhooks e Idempotencia:**
  * Cada webhook de Meta se guarda apenas llega en `webhook_events` y se procesa después por la cola (job `process_webhook_event`). El payload crudo vive aquí; `messages` ya no tiene `raw_payload`.
  * `webhook_events` tiene `UNIQUE (tenant_id, channel_id, payload_hash)`: el backend calcula el SHA-256 del cuerpo y los reintentos de Meta se descartan antes de encolar.
  * `messages` mantiene su índice único parcial sobre `(tenant_id, external_message_id)` como segunda barrera.
  * Conviene depurar periódicamente los `webhook_events` ya procesados (por ejemplo, más de 30 días).
* **Canales:**
  * `channels.waba_id` y `token_expires_at` soportan el *Embedded Signup* de Meta.
  * `channels.connection_status` (`'connected'`, `'token_expired'`, `'error'`) permite avisar en el dashboard cuando un canal se cae.
  * Los tokens de acceso (`channels.encrypted_access_token`) se almacenan cifrados desde la aplicación.
* **Bots (`bot_configs`):**
  * **Un solo bot activo por canal** (`uq_bot_configs_channel_active`) y **un solo bot por defecto por tenant** (`channel_id IS NULL`, `uq_bot_configs_tenant_default`). El worker usa el bot del canal y, si no hay, el bot por defecto.
  * `enabled_tools` (`JSONB`) define qué puede hacer el bot, por ejemplo `{"catalog": true, "leads": true, "faq": true, "handoff": true}`.
  * `handoff_rules`, `business_hours` y `enabled_tools` deben ser objetos JSON (CHECK); su contenido se valida en el backend antes de guardarlo.
  * `conversations.bot_config_id` registra qué bot atendió cada conversación (si el bot se borra, queda en `NULL`).
  * Varios bots en el mismo canal (reglas de enrutamiento), versiones de configuración y conocimiento distinto por bot quedan para después del piloto.
* **Base de Conocimiento:**
  * `knowledge_documents` registra cada archivo subido (PDF, catálogo) y su estado de procesamiento (`'pending'`, `'processing'`, `'ready'`, `'error'`).
  * `knowledge_items.document_id` agrupa los fragmentos de un mismo archivo; al borrar el documento se borran sus fragmentos. Los items cargados a mano (FAQ) quedan con `document_id` en `NULL`.
* **Plantillas de WhatsApp:** `message_templates` guarda las plantillas por canal y su estado en Meta (`meta_status`). Son obligatorias para escribir al cliente fuera de la ventana de 24 h.
* **Control de Ventana de 24h:** `conversations.last_inbound_at` determina si se pueden enviar mensajes libres o si se requiere plantilla aprobada de WhatsApp.
* **Conversaciones de prueba:** `conversations.is_test` permite probar el bot desde el dashboard sin generar leads ni contar consumo.
* **Unicidad de Suscripción y Trial Estilo Stripe (Opcional):**
  * `saas_plans.trial_days` (`0` = sin trial) y `saas_plan_products.trial_limits` (`JSONB`) permiten configurar y editar la duración y el consumo máximo de prueba por plan.
  * El estado de prueba vive **solo** en `subscriptions` (`status = 'trialing'` y `trial_ends_at`). `tenants.status` solo acepta `'active'` o `'suspended'`.
  * Se puede extender o ajustar un trial puntual por cliente desde `subscriptions.trial_ends_at` y `tenant_product_overrides.custom_limits`.
  * `uq_subscriptions_tenant_active` garantiza como máximo una suscripción `'active'` o `'trialing'` por tenant.
* **Unicidad de Conversación Abierta:**
  * `uq_conversations_open_contact` garantiza como máximo una conversación abierta (`'bot'` o `'human'`) por `(tenant_id, channel_id, contact_id)`.
* **Estados y tipos validados:** Todos los campos de estado y tipo tienen `CHECK` con sus valores permitidos (por ejemplo `conversations.status`, `messages.message_type`, `leads.stage`, `jobs.job_type`). Un valor mal escrito falla al guardar. Para agregar un valor nuevo se crea una migración.
* **Cola de Trabajos (`jobs`):**
  * `claim_next_job` solo toma jobs con `attempts < max_attempts`.
  * Si el worker falla, el backend devuelve el job a `'pending'` con un `available_at` posterior o lo marca `'failed'`.
  * `release_stale_jobs(p_timeout)` (por defecto 5 minutos) libera los jobs trabados en `'processing'`: vuelven a `'pending'` con espera exponencial (30 s, 60 s, 120 s…) o pasan a `'failed'` si agotaron sus intentos. El worker la llama periódicamente.
* **Consumo (`usage_daily`):** El backend escribe con `INSERT ... ON CONFLICT (tenant_id, product_code, usage_date) DO UPDATE` sumando los contadores, para no duplicar filas.
* **Contabilidad de Costos:** Los montos monetarios se guardan en enteros (`price_cents`, `estimated_value_cents`) y los costos granulares de IA/mensajería en micro-dólares (`estimated_cost_micros`, donde $1\text{ USD} = 1{,}000{,}000\text{ micros}$).
* **Leads (núcleo CRM):** `leads` es parte del núcleo, no de un módulo de ventas. Incluye `source` (`'whatsapp_bot'`, `'web_service'`, `'manual'`) y `metadata JSONB` para gestionar tanto leads del bot como solicitudes de páginas web.
* **Auditoría:** `audit_logs` registra quién cambió el prompt, conectó un canal o borró información. Es inmutable: la aplicación solo puede insertar y leer.
* **Dimensión de Embeddings (`pgvector`):** `knowledge_items.embedding` está definido como `vector(1536)`. Si se utiliza Gemini (`gemini-embedding-001`), configurar explícitamente `outputDimensionality = 1536` al generar embeddings (o ajustar la columna a `vector(768)` si se opta por 768 dimensiones).
* **Búsqueda vectorial con RLS:** El filtro de RLS se aplica después del escaneo HNSW, así que un tenant pequeño podría recibir 0 resultados. `002` configura `hnsw.iterative_scan = relaxed_order` a nivel de base de datos (requiere `pgvector` 0.8+). Si no se pudo aplicar (aparece un `WARNING` al migrar), el backend debe ejecutar `SET LOCAL hnsw.iterative_scan = relaxed_order` en la transacción de búsqueda.
* **Triggers `updated_at`:** La función `set_updated_at()` actualiza automáticamente `updated_at` en cada `UPDATE` de las tablas operativas y de catálogo (excepto `messages` y `audit_logs`, que no se editan).

---

## Fuera del Alcance Actual

Se agregarán en migraciones posteriores, cuando se necesiten:

* **Ventas y pagos:** `orders`, `order_items`, `payment_proofs`, métodos de pago y zonas de envío.
* **Facturación del SaaS:** `saas_invoices`, `saas_payments` y factura electrónica del SRI.
* **CRM ampliado:** `tags`, `contact_tags`, `conversation_notes`, `quick_replies`.
* **Bots avanzados:** varios bots por canal (`bot_routing_rules`), versiones de configuración (`bot_config_versions`) y conocimiento por bot (`bot_knowledge`).
* **Crecimiento:** `campaigns`, `product_images`, `api_keys`, `integrations`.

---

## Convenciones para Nuevas Migraciones

* Nombrar los archivos en `database/migrations/` de forma secuencial: `001_initial_schema.sql`, `002_bot_phase.sql`, `003_add_...sql`.
* Envolver cada migración en `BEGIN; ... COMMIT;` y empezar con `SET ROLE akryonix_owner;` para que los objetos nuevos queden con el dueño correcto y hereden los permisos por defecto de `akryonix_app`.
* Toda tabla nueva que almacene datos de un cliente debe incluir:
  * `tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE`.
  * Índice compuesto encabezado por `tenant_id`.
  * FKs compuestas `(tenant_id, <columna>)` hacia otras tablas del tenant (el padre necesita `UNIQUE (tenant_id, id)`). Para columnas *nullable* usar `ON DELETE SET NULL (<columna>)` para no anular `tenant_id`.
  * `CHECK` en cada campo de estado o tipo.
  * Trigger `set_updated_at()` y política RLS `tenant_isolation_policy`.
* Toda función `SECURITY DEFINER` nueva debe declarar `SET search_path = public, pg_temp` y devolver solo las columnas necesarias.
