# Akryonix

Plataforma SaaS multi-tenant impulsada por Inteligencia Artificial para automatización comercial, atención al cliente y gestión de relaciones con clientes (CRM / ARM).

---

## Primer Producto: BotIA

**BotIA** es el primer módulo de Akryonix: un asistente conversacional conectado inicialmente a **WhatsApp Cloud API** capaz de operar según la configuración de cada negocio cliente (*tenant*):

* **Ventas y catálogo:** Consulta de productos, precios, stock y atributos dinámicos.
* **Captación y calificación de leads:** Registro automático de prospectos en el embudo comercial.
* **Atención y consultas (FAQ):** Respuestas contextualizadas mediante búsqueda semántica (`pgvector`) y traspaso fluido a agentes humanos (*handoff*).

---

## Arquitectura y Stack Tecnológico

| Capa | Tecnología | Decisiones clave |
| :--- | :--- | :--- |
| **Backend** | C# / ASP.NET Core | Monolito modular con adaptadores por canal (`WhatsApp`, luego `Instagram` y `Messenger`) e interfaz `ILlmProvider` para modelos de IA. |
| **Base de Datos** | PostgreSQL + `pgvector` | Base compartida con aislamiento lógico por `tenant_id`, Row-Level Security (RLS), `JSONB` para catálogos flexibles y cola de trabajos (`jobs`). |
| **Frontend Web** | Next.js (TypeScript) | Panel multi-producto: bandeja de conversaciones, traspaso a humano, CRM de leads, configuración del bot y carga de catálogo. |
| **Mobile (Futuro)** | React Native (TypeScript) | Aplicación móvil compartiendo contratos OpenAPI con el backend. |
| **Infraestructura** | DigitalOcean + Docker | Contenedores con Docker Compose, PostgreSQL administrado y despliegue continuo vía GitHub Actions. |

---

## Estructura del Monorepo

```text
akryonix/
├── .github/
│   └── workflows/                  # CI/CD (build, pruebas, migraciones y despliegue)
├── database/                       # Esquema SQL, migraciones, seeds y documentación de BD
│   ├── migrations/
│   └── README.md
├── bot-ia/                         # Módulo del producto BotIA (C# / .NET)
│   ├── Api/                        # Webhooks de Meta, endpoints REST y contratos OpenAPI
│   ├── Core/                       # Orquestador IA, reglas de negocio, chats, leads y canales
│   └── Infrastructure/             # Repositorios, cola de trabajos, cifrado y adaptadores LLM/Meta
├── producto-b/                     # Módulo reservado para el segundo producto SaaS
├── producto-c/                     # Módulo reservado para el tercer producto SaaS
├── shared/                         # Núcleo común: multi-tenancy, auth, planes, suscripciones y métricas
├── web/                            # Panel web unificado en Next.js (TypeScript)
│   └── src/
│       ├── app/
│       ├── features/
│       │   ├── bot-ia/
│       │   ├── producto-b/
│       │   └── producto-c/
│       └── shared/
├── mobile/                         # App móvil en React Native (cuando aplique)
├── infra/                          # Docker Compose, reverse proxy y configuración de servidor
└── README.md
```

---

## Flujo Principal del Piloto (BotIA)

1. **Recepción del Webhook:** Meta envía el mensaje entrante al endpoint en C#. El backend valida la firma, verifica idempotencia (`external_message_id`), guarda el mensaje y responde `200 OK` de inmediato.
2. **Encolado y Procesamiento:** Se registra un trabajo en `jobs`. Un *worker* en segundo plano valida la suscripción activa del `tenant`, carga `bot_configs`, recupera contexto y consulta `knowledge_items` (`pgvector`) y `products`.
3. **Respuesta IA y Métricas:** El orquestador consulta `ILlmProvider`, registra tokens y costo estimado en `messages` y `usage_daily`, y envía la respuesta por WhatsApp respetando la ventana de 24 horas.
4. **Traspaso a Humano (`Handoff`):** Si el usuario pide hablar con un asesor, se cumple una regla de traspaso o un operador toma el chat en Next.js, la conversación pasa de estado `bot` a `human`.
5. **Registro de Leads:** Cuando se detecta intención comercial, se crea o actualiza un registro en `leads` vinculado al contacto y a la conversación.

---

## Guía Rápida de Desarrollo

### Requisitos previos
* .NET SDK 8+
* Node.js 20+
* PostgreSQL 16+ con extensiones `pgcrypto` y `vector` (`pgvector`)
* Docker y Docker Compose (opcional para entorno local completo)

### Pasos iniciales
1. **Base de datos:** Revisa `database/README.md` y ejecuta el esquema inicial sobre tu instancia de PostgreSQL.
2. **Variables de entorno:** Configura la cadena de conexión a PostgreSQL, claves de cifrado de tokens, credenciales de la app de Meta y API key del proveedor LLM.
3. **Contrato OpenAPI:** Mantén sincronizados los endpoints entre `bot-ia/Api` y el cliente tipado en `web/`.