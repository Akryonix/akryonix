# Base de Datos de Akryonix (`database/`)

Documentación del modelo de datos, estrategia multi-tenant y esquema SQL de **Akryonix** sobre **PostgreSQL + `pgvector`**.

---

## Archivos de Esquema y Seeds

* **Migración inicial:** [`database/migrations/001_initial_schema.sql`](migrations/001_initial_schema.sql)
* **Seed inicial (catálogo SaaS y planes):** [`database/seeds/001_initial_seed.sql`](seeds/001_initial_seed.sql)

```bash
psql "$DATABASE_URL" -f database/migrations/001_initial_schema.sql
psql "$DATABASE_URL" -f database/seeds/001_initial_seed.sql
```

---

## Estrategia Multi-Tenant y Escalabilidad

Akryonix utiliza un modelo de **Base de Datos Compartida + Esquema Compartido (Pool)**:

1. **Aislamiento por `tenant_id`:** Toda tabla operativa pertenece a un cliente (`tenant_id UUID NOT NULL`) con índices compuestos encabezados por `tenant_id` para consultas rápidas y aisladas.
2. **Doble capa de seguridad:**
   * **Backend (EF Core):** *Global Query Filters* automáticos por `TenantId` en el `DbContext`.
   * **PostgreSQL (RLS):** Políticas *Row-Level Security* basadas en `current_setting('app.current_tenant', true)::uuid`.
3. **Escalabilidad multi-producto:** Las tablas de plataforma (`saas_products`, `saas_plans`, `saas_plan_products`, `subscriptions`, `tenant_product_overrides`) desacoplan el catálogo de productos SaaS de Akryonix (`bot_ia`, `producto_b`, `producto_c`) de las tablas operativas de cada módulo.
4. **Flexibilidad por rubro (`JSONB` + `pgvector`):** Cada cliente maneja atributos variables en su catálogo (`products.attributes`) y base de conocimiento vectorial (`knowledge_items.embedding`) sin crear tablas ni esquemas separados.

---

## Diagrama Entidad-Relación (Vista Lógica)

```text
[saas_plans] 1───* [saas_plan_products] *───1 [saas_products]
     │                                              │
     │ 1                                            │ 1
     ▼ *                                            ▼ *
[subscriptions] *───1 [tenants] 1───* [tenant_product_overrides]
                         │
        ┌────────────────┼────────────────┬────────────────┐
        ▼ *              ▼ *              ▼ *              ▼ *
     [users]        [channels]      [bot_configs]   [usage_daily]
        │                │
        ▼ *              ▼ *
[user_identities]   [contacts] 1───* [leads]
                         │              ▲
                         ▼ *            │
                  [conversations] ──────┘
                         │
                         ▼ *
                     [messages]
```

*(Además de las tablas independientes por tenant: `products`, `knowledge_items` y `jobs`).*

---

## Reglas Críticas de Diseño

* **Autenticación Email + OAuth (Google / Facebook):**
  * `users.email` es único a nivel global y `users.password_hash` es *nullable* para permitir registro/login sin contraseña vía OAuth.
  * `user_identities` almacena los proveedores vinculados (`'google'`, `'facebook'`) con restricción `UNIQUE (provider, provider_user_id)` y `UNIQUE (user_id, provider)`, permitiendo que un mismo usuario vincule ambos botones sin duplicar cuentas.
* **Operaciones Pre-Tenant con RLS (`SECURITY DEFINER`):**
  * El usuario de BD de la aplicación **no** debe tener `SUPERUSER` ni `BYPASSRLS`. Antes de operar en cada request/transacción se ejecuta `SELECT set_config('app.current_tenant', '<tenant_uuid>', true);`.
  * Para las 4 consultas previas a conocer el `tenant_id`, `001_initial_schema.sql` incluye funciones `SECURITY DEFINER` acotadas:
    * `auth_find_user_by_email(p_email)` — login tradicional.
    * `auth_find_user_by_identity(p_provider, p_provider_user_id)` — login con Google / Facebook.
    * `resolve_channel_tenant(p_channel_type, p_external_account_id)` — resolución de webhook entrante.
    * `claim_next_job(p_product_code)` — polling del worker con `FOR UPDATE SKIP LOCKED`.
* **Idempotencia en Webhooks:** `messages` posee un índice único parcial sobre `(tenant_id, external_message_id)` para descartar reintentos duplicados de Meta.
* **Unicidad de Suscripción y Trial Estilo Stripe (Opcional):**
  * `saas_plans.trial_days` (`0` = sin trial) y `saas_plan_products.trial_limits` (`JSONB`) permiten configurar y editar la duración y el consumo máximo de prueba por plan.
  * `subscriptions` soporta `status = 'trialing'` y `trial_ends_at` (opcional / *nullable*), permitiendo también extender o ajustar un trial puntual por cliente desde `subscriptions.trial_ends_at` y `tenant_product_overrides.custom_limits`.
  * `uq_subscriptions_tenant_active` garantiza como máximo una suscripción `'active'` o `'trialing'` por tenant.
* **Unicidad de Conversación Abierta:**
  * `uq_conversations_open_contact` garantiza como máximo una conversación abierta (`'bot'` o `'human'`) por `(tenant_id, channel_id, contact_id)`.
* **Seguridad de Credenciales:** Los tokens de acceso de canales (`channels.encrypted_access_token`) se almacenan cifrados desde la aplicación.
* **Control de Ventana de 24h:** `conversations.last_inbound_at` determina si se pueden enviar mensajes libres o si se requiere plantilla aprobada de WhatsApp.
* **Contabilidad de Costos:** Los montos monetarios se guardan en enteros (`price_cents`, `estimated_value_cents`) y los costos granulares de IA/mensajería en micro-dólares (`estimated_cost_micros`, donde $1\text{ USD} = 1{,}000{,}000\text{ micros}$).
* **Leads y Servicios Complementarios:** `leads` incluye `source` (`'whatsapp_bot'`, `'web_service'`, `'manual'`) y `metadata JSONB` para gestionar tanto leads del bot como solicitudes de páginas web.
* **Dimensión de Embeddings (`pgvector`):** `knowledge_items.embedding` está definido como `vector(1536)`. Si se utiliza Gemini (`gemini-embedding-001`), configurar explícitamente `outputDimensionality = 1536` al generar embeddings (o ajustar la columna a `vector(768)` si se opta por 768 dimensiones).
* **Triggers `updated_at`:** La función `set_updated_at()` actualiza automáticamente `updated_at` en cada `UPDATE` de las tablas operativas y de catálogo.

---

## Convenciones para Nuevas Migraciones

* Nombrar los archivos en `database/migrations/` de forma secuencial: `001_initial_schema.sql`, `002_add_...sql`.
* Toda tabla nueva que almacene datos de un cliente debe incluir `tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE`, índice compuesto con `tenant_id`, trigger `set_updated_at()` y su política RLS correspondiente.
