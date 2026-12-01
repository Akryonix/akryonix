# Akryonix

Plataforma SaaS multi-tenant impulsada por Inteligencia Artificial para automatización comercial, atención al cliente y gestión de relaciones con clientes (CRM / ARM).

---

## Primer Producto: BotIA

**BotIA** es el primer módulo de Akryonix: un asistente conversacional conectado inicialmente a **WhatsApp Cloud API** capaz de operar según la configuración de cada negocio cliente (*tenant*):

* **Ventas y catálogo:** Consulta de productos, precios, stock y atributos dinámicos.
* **Captación y calificación de leads:** Registro automático de prospectos en el embudo comercial.
* **Atención y consultas (FAQ):** Respuestas contextualizadas mediante búsqueda semántica (`pgvector`) y traspaso fluido a agentes humanos (*handoff*).

BotIA es **un solo producto que se adapta por configuración**, no un producto distinto por rubro. Cada bot (`bot_configs`) define su prompt, tono, modelo, reglas de traspaso, horario y qué herramientas tiene habilitadas (`enabled_tools`: catálogo, leads, FAQ, handoff). En el piloto hay **un bot activo por canal** (número de WhatsApp) y, opcionalmente, un bot por defecto por tenant.

> **Productos vs. catálogo:** `saas_products` son los productos que vende Akryonix (`bot_ia`, `producto_b`, `producto_c`); `products` es el catálogo que vende cada cliente (SKU, precio, stock). No se mezclan.

---

## Arquitectura y Stack Tecnológico

| Capa | Tecnología | Decisiones clave |
| :--- | :--- | :--- |
| **Backend** | C# / ASP.NET Core | Monolito modular con adaptadores por canal (`WhatsApp`, luego `Instagram` y `Messenger`) e interfaz `ILlmProvider` para modelos de IA. |
| **Base de Datos** | PostgreSQL + `pgvector` | Base compartida con aislamiento lógico por `tenant_id`, Row-Level Security (RLS), FKs compuestas `(tenant_id, id)`, `JSONB` para catálogos flexibles y cola de trabajos (`jobs`). |
| **Frontend Web** | Next.js (TypeScript) | Panel multi-producto: bandeja de conversaciones, traspaso a humano, CRM de leads, configuración del bot, conexión de canales y carga de catálogo y documentos. |
| **Mobile (Futuro)** | React Native (TypeScript) | Aplicación móvil compartiendo contratos OpenAPI con el backend. |
| **Infraestructura** | DigitalOcean + Docker | Contenedores con Docker Compose, PostgreSQL administrado y despliegue continuo vía GitHub Actions. |

---

## Estructura del Monorepo

```text
akryonix/
├── .github/
│   └── workflows/          # CI/CD (build, pruebas, migraciones y despliegue)
├── database/               # Esquema SQL, migraciones, seeds y documentación de BD
│   ├── migrations/
│   ├── seeds/
│   └── README.md
├── bot-ia/                 # Módulo del producto BotIA (C# / .NET)
│   ├── Api/                # Webhooks de Meta, endpoints REST y contratos OpenAPI
│   ├── Core/               # Orquestador IA, reglas de negocio, chats, leads y canales
│   └── Infrastructure/     # Repositorios, cola de trabajos, cifrado y adaptadores LLM/Meta
├── producto-b/             # Módulo reservado para el segundo producto SaaS
├── producto-c/             # Módulo reservado para el tercer producto SaaS
├── shared/                 # Núcleo común: multi-tenancy, auth, planes, suscripciones y métricas
├── web/                    # Panel web unificado en Next.js (TypeScript)
│   └── src/
│       ├── app/
│       ├── features/
│       │   ├── bot-ia/
│       │   ├── producto-b/
│       │   └── producto-c/
│       └── shared/
├── mobile/                 # App móvil en React Native (cuando aplique)
├── infra/                  # Docker Compose, reverse proxy y configuración de servidor
└── README.md
```

---

## Flujo Principal del Piloto (BotIA)

1. **Recepción del Webhook:** Meta envía el evento al endpoint en C#. El backend valida la firma, resuelve el canal y el tenant con `resolve_channel_tenant`, guarda el evento en `webhook_events` (descartando reintentos de Meta por `payload_hash`), encola un job `process_webhook_event` y responde `200 OK` de inmediato.
2. **Encolado y Procesamiento:** Un *worker* en segundo plano toma el job con `claim_next_job`, valida la suscripción activa del tenant y guarda el mensaje en `messages` (idempotente por `external_message_id`). Luego carga el bot del canal (o el bot por defecto del tenant), recupera contexto y, según `enabled_tools`, consulta `knowledge_items` (`pgvector`) y `products`. La conversación queda vinculada al bot que la atendió (`conversations.bot_config_id`).
3. **Respuesta IA y Métricas:** El orquestador consulta `ILlmProvider`, registra tokens y costo estimado en `messages` y `usage_daily` (upsert), y envía la respuesta por WhatsApp respetando la ventana de 24 horas; fuera de ella solo se usan plantillas aprobadas (`message_templates`). Las conversaciones de prueba (`is_test`) no cuentan como lead ni como consumo.
4. **Traspaso a Humano (`Handoff`):** Si el usuario pide hablar con un asesor, se cumple una regla de traspaso o un operador toma el chat en Next.js, la conversación pasa de estado `bot` a `human`.
5. **Registro de Leads:** Cuando se detecta intención comercial, se crea o actualiza un registro en `leads` vinculado al contacto y a la conversación. Los leads son parte del núcleo (CRM) y también pueden venir de servicios web o carga manual.
6. **Recuperación de la cola:** El worker ejecuta periódicamente `release_stale_jobs` para devolver a la cola los jobs que quedaron trabados en `processing`; los que agotan sus intentos pasan a `failed`.

---

## Guía Rápida de Desarrollo

### Requisitos previos
* .NET SDK 8+
* Node.js 20+
* PostgreSQL 16+ con extensiones `pgcrypto` y `vector` (`pgvector` 0.8+)
* Docker y Docker Compose (opcional para entorno local completo)

### Pasos iniciales
1. **Base de datos:** Revisa [`database/README.md`](database/README.md), aplica las migraciones en orden (`001`, `002`, …) y el seed.
2. **Usuario de la aplicación:** Crea un usuario con login que sea miembro de `akryonix_app` (nunca de `akryonix_owner`) y úsalo en la cadena de conexión del backend.
3. **Variables de entorno:** Configura la cadena de conexión a PostgreSQL, claves de cifrado de tokens, credenciales de la app de Meta y API key del proveedor LLM.
4. **Contrato OpenAPI:** Mantén sincronizados los endpoints entre `bot-ia/Api` y el cliente tipado en `web/`.
