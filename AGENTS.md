# AGENTS.md — Instrucciones para agentes de IA

Este archivo es la **fuente única de contexto y reglas** para cualquier agente de IA que
trabaje en este repositorio (Claude, Codex, Copilot, Gemini, Kilo Code, Cursor u otros).

> **Regla 0 — Obligatoria.** Antes de crear, modificar o borrar cualquier archivo, lee este
> documento completo, `README.md` y, si el cambio toca datos, `database/README.md`.
> Si una tarea contradice estas reglas, **no la ejecutes**: explica el conflicto y pide
> confirmación a una persona del equipo.

---

## 1. Qué es el proyecto

**Akryonix** es una plataforma SaaS multi-tenant de IA para automatización comercial,
atención al cliente y CRM. El primer producto es **BotIA**: un asistente conversacional
que se adapta a cada negocio **por configuración** (tabla `bot_configs`), no por rubro.
El piloto arranca en **Telegram**; después vienen los canales de Meta (WhatsApp Cloud API,
Instagram, Messenger). Ver §6.10.

Capacidades de BotIA (habilitables por bot con `enabled_tools`):

- **Catálogo:** consulta de productos, precios, stock y atributos.
- **Leads:** captación y calificación de prospectos.
- **FAQ:** respuestas por búsqueda semántica (`pgvector`).
- **Handoff:** traspaso de la conversación a un humano.

Fuentes de verdad, en este orden: este archivo → `README.md` → `database/README.md` →
migraciones en `database/migrations/`.

---

## 2. Stack

| Capa | Tecnología |
| :--- | :--- |
| Backend | C# / ASP.NET Core, **.NET 10 (LTS)**. SDK fijado en `global.json` (10.0.402). |
| Pruebas | xUnit; `Microsoft.AspNetCore.Mvc.Testing` para pruebas de la Api |
| Base de datos | PostgreSQL 16+ con `pgcrypto` y `pgvector` 0.8+ (Docker local: `infra/docker-compose.yml`) |
| Acceso a datos | Npgsql (sin EF Core) |
| IA | Gemini (API REST `generateContent`); único proveedor aceptado en el piloto |
| Frontend | Next.js (TypeScript) — carpeta `web/` (panel de Manuel) |
| Infraestructura | Pruebas: **Railway** con Docker (§6.14, `infra/railway/README.md`). Servidor propio (DigitalOcean) más adelante |

No cambies la versión de .NET ni el `global.json` sin acuerdo explícito del equipo.
No uses versiones preview o RC.

Paquetes NuGet aprobados: `Npgsql`, `Microsoft.AspNetCore.OpenApi`,
`Microsoft.AspNetCore.Mvc.Testing` y los de xUnit. Cualquier otro necesita aprobación (§12).

---

## 3. Estructura del repositorio

```text
akryonix/
├── AGENTS.md / CLAUDE.md   # Instrucciones para agentes
├── Akryonix.slnx           # Solución .NET
├── global.json             # Versión fija del SDK
├── database/               # Migraciones, seeds y documentación de la BD
├── infra/                  # docker-compose local y `railway/` (despliegue de pruebas)
├── bot-ia/
│   ├── Core/                   # Akryonix.BotIa.Core — reglas de negocio (biblioteca de clases)
│   ├── Core.Tests/             # Pruebas xUnit de Core (sin red ni base)
│   ├── Infrastructure/         # Repositorios PostgreSQL y adaptador de Gemini
│   ├── Infrastructure.Tests/   # Pruebas de integración contra PostgreSQL local
│   ├── Api/                    # Endpoints REST de configuración (bots, productos), OpenAPI
│   ├── Api.Tests/              # Pruebas de la Api (servidor en memoria + PostgreSQL local)
│   └── Sandbox.Telegram/       # Mock de consola para probar el bot en Telegram (no se despliega)
├── shared/                 # (pendiente) multi-tenancy, auth, planes, suscripciones
└── web/                    # (pendiente) panel en Next.js
```

---

## 4. Arquitectura por capas

Dependencias permitidas (la flecha indica "depende de"):

```text
Api ──► Core ◄── Infrastructure
 └──────────────► Infrastructure
```

### Core (`bot-ia/Core`) — capa de negocio
- Contiene modelos, reglas de negocio, decisiones e **interfaces** (`ILlmProvider`,
  repositorios, envío de mensajes).
- **Prohibido** referenciar EF Core, Npgsql, `HttpClient`, SDKs de Meta, SDKs de LLM,
  ASP.NET Core o cualquier paquete de infraestructura.
- Decide **qué** hacer; no ejecuta I/O.

### Infrastructure (`bot-ia/Infrastructure`)
- Implementa las interfaces de Core: acceso a PostgreSQL, cola `jobs`, cifrado de tokens,
  adaptadores de Meta y del LLM.
- Convierte los JSONB de la base en los modelos de Core.

### Api (`bot-ia/Api`)
- Punto de entrada HTTP. **No contiene reglas de negocio**: valida la entrada, llama a Core
  o a los repositorios y traduce errores a códigos HTTP (400 validación, 404 no existe,
  409 conflicto, 502 falla del proveedor de IA). Mensajes de error en español.
- Hoy expone la configuración que usa el panel de Manuel:
  `/api/tenants/{tenantId}/bots` (GET, POST, PUT, `POST /{botId}/preview`) y
  `/api/tenants/{tenantId}/products` (GET, POST, PUT). JSON en `snake_case`.
  Documento OpenAPI en `/openapi/v1.json`.
- Pendiente: webhooks de Meta (validar firma, guardar evento, encolar job, `200 OK`).

### Sandbox.Telegram (`bot-ia/Sandbox.Telegram`)
- Aplicación de consola para probar el bot con Telegram (long polling). Nunca se despliega.
- `/admin` configura el bot conversando (Gemini propone un plan JSON y se aplica a través
  de la Api); `/cliente` simula a un cliente. Los administradores se autorizan por el id del
  usuario de Telegram (`from.id`), no por el chat.

### Proyectos de pruebas
- `Core.Tests`, `Infrastructure.Tests`, `Api.Tests`. Nunca se despliegan.

---

## 5. Principios de diseño (SOLID y afines)

Todo el código nuevo debe seguir **SOLID**:

| Principio | Cómo se aplica aquí |
| :--- | :--- |
| **S** — Responsabilidad única | Una clase, un motivo de cambio. Ej.: `BusinessHours` decide horarios; `BotConfigSelector` elige el bot. No mezclar reglas con acceso a datos ni con HTTP. |
| **O** — Abierto/cerrado | Extender sin modificar: nuevos canales (Instagram, Messenger) o proveedores LLM se agregan como nuevas implementaciones de una interfaz, no con `if`/`switch` por proveedor dentro de Core. |
| **L** — Sustitución de Liskov | Toda implementación de una interfaz debe poder reemplazar a otra sin romper el comportamiento esperado ni lanzar `NotImplementedException`. |
| **I** — Segregación de interfaces | Interfaces pequeñas y específicas (`IBotConfigRepository`, `IMessageSender`), no "interfaces dios". |
| **D** — Inversión de dependencias | Core define las interfaces; Infrastructure las implementa; se inyectan por constructor (DI de ASP.NET Core). Core nunca crea dependencias concretas con `new`. |

Además:

- **Inmutabilidad por defecto:** `record`, propiedades `init`, colecciones `IReadOnly*`.
- **Validar en la creación:** los modelos se construyen válidos (métodos `Create`/`Parse`)
  y lanzan `BotConfigValidationException` (o la excepción de dominio que corresponda).
- **Sin lógica por rubro:** nada de `if (tenant es panadería)`. Todo sale de la configuración.
- **KISS / YAGNI:** no agregar abstracciones ni funcionalidades que no se pidieron.
- **Nullable habilitado:** no ignorar advertencias de nulabilidad.

---

## 6. Reglas de negocio vigentes

### 6.1 Multi-tenant
- Toda entidad operativa lleva `TenantId` (Guid). Nunca mezclar datos de dos tenants.
- La base aplica RLS y FKs compuestas `(tenant_id, id)`; el código también debe filtrar
  por tenant.

### 6.2 Dinero y costos
- Precios en **centavos** (`int`/`long`, ej. `PriceCents`).
- Costos de IA en **micro-dólares** (`EstimatedCostMicros`, 1 USD = 1 000 000).
- Prohibido `double`/`float` para dinero.

### 6.3 Selección de bot (`BotConfigSelector`)
1. Usar el bot **activo** del canal del mensaje.
2. Si no hay, usar el bot **por defecto** del tenant (`ChannelId == null`).
3. Si no hay ninguno, no responde ningún bot.
- Ignorar bots inactivos y de otros tenants.

### 6.4 Herramientas habilitadas (`enabled_tools`)
```json
{ "catalog": true, "leads": true, "faq": true, "handoff": true }
```
Una clave ausente se considera `false`.

### 6.5 Horario de atención (`business_hours`) — estructura acordada
```json
{
  "time_zone": "America/Guayaquil",
  "mode": "handoff_only",
  "days": {
    "monday": [{ "open": "08:00", "close": "18:00" }],
    "friday": [{ "open": "08:00", "close": "13:00" },
               { "open": "14:00", "close": "18:00" }]
  },
  "out_of_hours_message": "Atendemos de lunes a viernes de 8:00 a 18:00."
}
```
- `{}` = atiende **24/7**.
- `time_zone`: identificador **IANA** obligatorio (`America/Guayaquil`, `America/Caracas`,
  `America/Santiago`). **Nunca** offsets fijos como `-05:00`: Chile cambia de hora.
- `mode`:
  - `handoff_only` (por defecto): el bot responde siempre; fuera de horario **no** transfiere
    a un humano.
  - `full`: fuera de horario solo se envía `out_of_hours_message`.
- Día ausente = cerrado. Un día admite varios rangos; no pueden solaparse.
- Rango: `open` inclusiva, `close` exclusiva (08:00–18:00 incluye 08:00, excluye 18:00).
- `open` < `close`; los horarios que cruzan medianoche aún no están soportados.
- El servidor trabaja en **UTC**; se convierte a la hora local del bot para evaluar.
- Resultado de la regla (`AvailabilityAction`): `RespondNormally`, `RespondWithoutHandoff`
  o `SendOutOfHoursMessage`.
- Cada bot tiene **una** zona horaria. Un negocio con presencia en varios países usa un
  número (canal) y un bot por país.

### 6.6 Ventana de 24 horas de WhatsApp (`CustomerServiceWindow`)
- Mientras no se cumplan 24 h desde el último mensaje del cliente
  (`conversations.last_inbound_at`), se pueden enviar mensajes libres.
- Al cumplirse exactamente las 24 h la ventana ya está cerrada: solo plantillas.
- Si el cliente nunca escribió (`last_inbound_at` es `NULL`), solo plantillas.
- Solo se envían plantillas con `meta_status = 'approved'`.

### 6.7 Conversaciones de prueba
- `conversations.is_test = true` no genera leads ni cuenta como consumo.

### 6.8 Fuera de alcance del piloto
Varios bots por canal, versiones de configuración, conocimiento por bot, pedidos y pagos,
facturación del SaaS. **No implementar.**

### 6.9 Estados de la conversación (`Conversation`)
Estados: `bot`, `human`, `closed` (CHECK `ck_conversations_status`).

```text
[bot] ──(traspaso / un operador la toma)──► [human]
  ▲                                            │
  └──────────(el asesor la devuelve)───────────┤
[bot] o [human] ──(se resuelve)──► [closed]
```

- Toda conversación nace en `bot` cuando el cliente escribe y no tiene una abierta.
- `bot` → `human`: cuando un operador toma el chat (las demás condiciones de traspaso están
  definidas en §7.1, aún sin implementar). En `human` **el bot no responde**.
- `human` → `bot`: permitido; se quita el asesor asignado.
- `bot` o `human` → `closed`: permitido.
- `closed` es final: no se reabre. Si el cliente vuelve a escribir, se crea una
  **conversación nueva**. Hay como máximo una conversación abierta por contacto y canal
  (`uq_conversations_open_contact`); el historial se conserva por contacto.
- `last_inbound_at` y `last_message_at` nunca retroceden (webhooks fuera de orden).
- Para después del piloto: cierre automático por inactividad, devolver al bot si el asesor
  no responde y reabrir si el cliente escribe poco después de cerrar.

### 6.10 Canales
- Orden acordado: **Telegram primero** (`channels.type = 'telegram'`, migración 003), luego
  WhatsApp, Instagram y Messenger.
- El id externo de un mensaje de Telegram es `"{chatId}:{messageId}"` (único por canal).
- Las reglas de §6.6 (ventana de 24 h) son solo de WhatsApp.

### 6.11 Tipos de bot (plantillas)
- Hay **un solo motor**; el tipo de bot (ventas, citas, …) sale de la configuración
  (`system_prompt` y `enabled_tools`), no de proyectos ni clases separadas por tipo.
- Primero se construye **Ventas** (catálogo). Citas llegará después como una herramienta nueva.
- Con `catalog = true`, el catálogo activo del tenant se agrega al prompt del sistema.

### 6.12 Autenticación provisional de la Api
- Solo para el piloto: encabezado `X-Api-Key`, comparado en tiempo constante. Si la clave no
  está configurada, la Api rechaza todo (fail-closed). `/openapi/v1.json` es público.
- La clave vive en `dotnet user-secrets` o variables de entorno (`Api__ApiKey`), nunca en el
  repositorio. Se reemplazará por autenticación real por usuario y tenant.
- La Api se conecta siempre como `akryonix_api` (rol con RLS), nunca como `postgres` ni como
  el dueño de las tablas.
- CORS: orígenes en `Cors:AllowedOrigins` / `Cors__AllowedOrigins`, separados por coma; por
  defecto solo `http://localhost:3000` (panel en desarrollo).

### 6.13 Memoria de conversación
- Antes de responder, el bot envía a la IA los últimos mensajes de la **misma conversación**
  como historial (`ConversationHistory.MaxMessages` = 20: unas 10 preguntas con su respuesta).
- Los mensajes del cliente van como usuario; los del bot, de un asesor o del sistema, como
  asistente. Se omiten los mensajes sin texto.
- Una conversación cerrada no se arrastra: si el cliente vuelve a escribir, la conversación nueva
  empieza sin historial (§6.9).
- La vista previa de la Api (`/preview`) no usa historial.
- El historial sale de la tabla `messages`; no se guarda en otro lugar.

### 6.14 Entorno de pruebas en Railway
- Un proyecto con tres servicios: `pgvector` (PostgreSQL + pgvector), `Api` (dominio público)
  y `Sandbox.Telegram` (sin dominio, long polling). Guía: `infra/railway/README.md`.
- Cada servicio se construye con su `Dockerfile` y su `railway.json` (`bot-ia/Api/`,
  `bot-ia/Sandbox.Telegram/`). La Api escucha en el puerto de la variable `PORT`.
- La configuración va en **variables de Railway** (`ConnectionStrings__Akryonix`,
  `Api__ApiKey`, `Gemini__ApiKey`, `Telegram__…`), nunca en el repositorio.
- La base se inicializa con `infra/railway/init-db.sh`, que aplica las migraciones y seeds
  pendientes (tabla `akryonix_applied_sql`) y crea `akryonix_api`. Usa los seeds de desarrollo:
  **no es producción**.
- Un token de bot de Telegram solo puede tener un Sandbox encendido a la vez.

---

## 7. Decisiones del piloto

### 7.1 Definidas (diciembre 2026) — se pueden implementar
- **Traspaso a humano** por tres motivos: el cliente pide un asesor, el cliente usa una palabra
  clave, o el bot lleva demasiados mensajes sin resolver.
- **`handoff_rules`** por bot: `{"keywords": [...], "max_bot_turns": 10}`. Cada negocio lo
  configura desde el panel, en la pantalla del bot.
- En pruebas, al traspasar, el Sandbox **avisa por Telegram** a los ids de
  `Telegram:AdminUserIds` (aún no hay pantalla de asesores en el panel).
- **Leads**: los detecta la **IA** por intención de compra (pregunta precios, disponibilidad o
  cómo pagar). Se guardan nombre, teléfono, producto de interés y cantidad.
- **Varios países**: un número (canal) y un bot por país (§6.5).
- **Login del panel**: correo y contraseña, y Google. Lo implementa el panel (Next.js);
  la Api valida el token y obtiene de él el usuario y el tenant. Solo el `owner` configura su bot.
- **Pruebas sin clientes reales**: el equipo hace de cliente por Telegram, en Railway (§6.14).

### 7.2 Pendientes — NO implementar hasta que estén definidas
- [ ] Quién crea la cuenta de Meta Business, con qué número y quién verifica el negocio.
- [ ] Formato del token del panel y cómo lo valida la Api (acordar con Manuel).
- [ ] Canal Discord (después de webhooks y worker).
- [ ] Servidor propio para producción.

Si una tarea requiere alguno de estos puntos, detente y pide la definición.

---

## 8. Convenciones de código

- **Idioma:** código, clases, métodos, propiedades, variables, tablas y columnas en
  **inglés**. Comentarios, documentación, commits y PRs en **español**.
- Columnas `snake_case` de la base → propiedades `PascalCase` en C#.
- `namespace` con alcance de archivo; namespaces según la carpeta
  (`Akryonix.BotIa.Core.BotConfigs`).
- Una clase/record/enum por archivo; el nombre del archivo igual al del tipo.
- Organizar Core por capacidad: `BotConfigs/`, `Conversations/`, `Catalog/`, `Leads/`,
  `Faq/`, `Handoff/`, `Abstractions/`.
- Comentarios XML (`///`) en tipos y miembros públicos, en español.
- Sin secretos en el código ni en el repositorio (cadenas de conexión, tokens, API keys).

---

## 9. Pruebas

- Toda regla de negocio nueva en Core debe tener pruebas xUnit en `Core.Tests`, en la carpeta
  equivalente (`Core.Tests/BotConfigs/...`).
- Nombres: `Metodo_Escenario_ResultadoEsperado`.
- Cubrir casos límite: bordes de rangos, valores vacíos, datos inválidos, zonas horarias.
- No usar la hora real (`DateTime.Now`) dentro de las reglas: recibir el instante como
  parámetro (`DateTimeOffset`) para que sea comprobable en pruebas.
- Las pruebas de Core no dependen de red, de PostgreSQL ni de servicios externos: deben
  pasar en un entorno sin internet.
- `Infrastructure.Tests` y `Api.Tests` necesitan el PostgreSQL local de `infra/` con las
  migraciones y seeds aplicados. Deben limpiar lo que crean y nunca llamar a Gemini real:
  el proveedor de IA se reemplaza por uno falso.
- Antes de dar un cambio por terminado, corre los comandos de la sección 9.1 sin errores.

### 9.1 Comandos de verificación

Ejecutar desde la raíz del repositorio:

```bash
dotnet restore Akryonix.slnx
dotnet build Akryonix.slnx --no-restore
dotnet test Akryonix.slnx --no-build
```

- Un cambio solo está terminado si los tres comandos terminan sin errores ni pruebas fallidas.
- Si no puedes ejecutarlos (por ejemplo, falta el SDK o no hay red para restaurar paquetes),
  dilo explícitamente en tu respuesta o en el PR. No afirmes que las pruebas pasan sin
  haberlas corrido.

---

## 10. Base de datos

- No modificar migraciones ya existentes. Todo cambio va en una migración nueva y
  secuencial (`003_...sql`), siguiendo las convenciones de `database/README.md`.
- Toda tabla de cliente: `tenant_id`, índice encabezado por `tenant_id`, FKs compuestas,
  `CHECK` en estados, trigger `set_updated_at()` y política RLS.
- Los seeds de desarrollo (`database/seeds/002_dev_*.sql`) **nunca** van a producción.

---

## 11. Flujo de trabajo con Git

- No trabajar directo en `main`. Ramas `feature/<tema>`; un PR por tema, chico y revisable.
- Commits en español, en imperativo y descriptivos
  (ej. "Agregar reglas de horario y selección de bot en BotConfigs").
- No hacer `push --force`, no reescribir historial compartido, no hacer merge de PRs:
  eso lo deciden las personas del equipo.
- No incluir `bin/`, `obj/`, `.vs/` ni archivos de secretos.

---

## 12. Lo que un agente NUNCA debe hacer sin confirmación humana

- Cambiar la arquitectura de capas o agregar dependencias de infraestructura a Core.
- Implementar decisiones pendientes (sección 7.2) o funcionalidades fuera de alcance (6.8).
- Modificar migraciones existentes, `global.json` o la versión de .NET.
- Borrar archivos o carpetas que no creó en la misma tarea.
- Agregar paquetes NuGet nuevos.
- Hacer push, merge o cambios en la configuración del repositorio en GitHub.

---

## 13. Mantenimiento de este archivo

- Cuando el equipo tome una decisión nueva (por ejemplo, la estructura de `handoff_rules`),
  se actualiza **primero este archivo** y luego el código.
- Los agentes pueden **proponer** cambios a este archivo, pero no aplicarlos sin aprobación.

---

## 14. Notas por herramienta

Este archivo lo leen directamente Codex, Copilot, Cursor y otros agentes. Claude lo recibe
a través de `CLAUDE.md`, que lo importa con `@AGENTS.md`. Para que todos se comporten igual:

- **Un solo reglamento.** No dupliques reglas en `CLAUDE.md` ni en archivos de otra
  herramienta: cualquier regla nueva va aquí.
- **Archivos anidados solo agregan.** Si en el futuro se crea un `AGENTS.md` dentro de una
  carpeta (por ejemplo `database/AGENTS.md` o `web/AGENTS.md`), debe **agregar** detalles de
  esa carpeta y nunca contradecir este archivo. Codex da prioridad al archivo más cercano,
  mientras que Claude concatena todos: una contradicción haría que se comporten distinto.
- **Prohibido versionar `AGENTS.override.md`.** Codex lo usa en lugar del `AGENTS.md` de su
  misma carpeta, lo que dejaría a Codex con reglas distintas al resto. Solo se permite en la
  máquina de cada persona y fuera de Git.
- **Tamaño.** Codex corta las instrucciones que superan su límite (32 KB por defecto).
  Mantén este archivo conciso; si crece mucho, mueve las reglas específicas de una carpeta
  a un `AGENTS.md` anidado.
- **Codex en la nube.** En la fase del agente no hay internet ni PostgreSQL: el SDK de .NET
  y los paquetes NuGet se instalan en el script de configuración del entorno (en los ajustes
  de Codex, no en este repositorio). No intentes instalar paquetes ni descargar herramientas
  durante la tarea.

---

## Code Review Rules

Reglas para revisar pull requests (las usa Codex Code Review y sirven a cualquier revisor).
Al reportar un hallazgo, cita la sección de este archivo que lo respalda.

- **P0 — Fuga entre tenants.** Toda consulta o escritura de datos de cliente debe filtrar por
  `TenantId`. Una consulta sin filtro de tenant, o que mezcla datos de dos tenants, es P0
  (§6.1).
- **P0 — Secretos en el código.** Cadenas de conexión, tokens de Meta, API keys o claves en el
  código, en la configuración versionada o en los logs son P0 (§8).
- **P1 — Core con dependencias de infraestructura.** Cualquier referencia desde
  `bot-ia/Core` a EF Core, Npgsql, `HttpClient`, ASP.NET Core o SDKs de Meta o de LLM es P1
  (§4).
- **P1 — Dinero con decimales flotantes.** `double` o `float` para precios o costos es P1;
  usar centavos o micro-dólares en enteros (§6.2).
- **P1 — Hora real dentro de reglas.** `DateTime.Now`, `DateTime.UtcNow` o
  `DateTimeOffset.Now` dentro de una regla de negocio de Core es P1; el instante entra como
  parámetro (§9).
- **P1 — Migración existente modificada.** Cualquier cambio en un archivo ya existente de
  `database/migrations/` es P1; los cambios van en una migración nueva (§10).
- **P1 — Regla nueva sin pruebas.** Una regla de negocio nueva o modificada en Core sin
  pruebas xUnit que la cubran es P1 (§9).
- **P1 — Fuera de alcance.** Código que implementa decisiones pendientes (§7.2) o
  funcionalidades fuera de alcance (§6.8) es P1.
