# Reglas de Negocio de BotIA

Este documento consolida las reglas de dominio y negocio vigentes de **BotIA** (antes contenidas en las secciones §6 y §7.1 de `AGENTS.md`), junto con los invariantes críticos y las reglas aprobadas del piloto ampliado.

> **Nota sobre estado de implementación:** Que una regla esté aprobada aquí define el comportamiento esperado del dominio, pero no implica que ya esté implementada en código o base de datos. Para el estado técnico actual ver [`BACKEND_CONTEXT.md`](BACKEND_CONTEXT.md) y [`DECISIONS.md`](DECISIONS.md).

---

## 1. Mapa de equivalencias desde `AGENTS.md` (previo a `ACR-F0-B1`)

| Sección original en `AGENTS.md` | Ubicación actual autorizada |
| :--- | :--- |
| §6.1 Multi-tenant | [`BOTIA_BUSINESS_RULES.md` §2.1](#21-aislamiento-multi-tenant) y `AGENTS.md` §6 |
| §6.2 Dinero y costos | [`BOTIA_BUSINESS_RULES.md` §2.2](#22-dinero-y-costos) y `AGENTS.md` §6 |
| §6.3 Selección de bot (`BotConfigSelector`) | [`BOTIA_BUSINESS_RULES.md` §2.3](#23-selección-de-bot-botconfigselector) |
| §6.4 Herramientas habilitadas (`enabled_tools`) | [`BOTIA_BUSINESS_RULES.md` §2.4](#24-herramientas-habilitadas-enabled_tools) |
| §6.5 Horario de atención (`business_hours`) | [`BOTIA_BUSINESS_RULES.md` §2.5](#25-horario-de-atención-business_hours) |
| §6.6 Ventana de 24 horas (`CustomerServiceWindow`) | [`BOTIA_BUSINESS_RULES.md` §2.6](#26-ventana-de-24-horas-de-whatsapp-customerservicewindow) |
| §6.7 Conversaciones de prueba (`is_test`) | [`BOTIA_BUSINESS_RULES.md` §2.7](#27-conversaciones-de-prueba) |
| §6.8 Fuera de alcance del piloto | [`BOTIA_BUSINESS_RULES.md` §5](#5-alcance-del-piloto-y-exclusiones-vigentes) y [`DECISIONS.md`](DECISIONS.md) |
| §6.9 Estados de la conversación (`Conversation`) | [`BOTIA_BUSINESS_RULES.md` §2.8](#28-estados-de-la-conversación-conversation) |
| §6.10 Canales | [`BOTIA_BUSINESS_RULES.md` §2.9](#29-canales) |
| §6.11 Tipos de bot (plantillas) | [`BOTIA_BUSINESS_RULES.md` §2.10](#210-tipos-de-bot-plantillas) |
| §6.12 Autenticación provisional de la Api | [`BACKEND_CONTEXT.md`](BACKEND_CONTEXT.md) y `AGENTS.md` §4 |
| §6.13 Memoria de conversación | [`BOTIA_BUSINESS_RULES.md` §2.11](#211-memoria-de-conversación) |
| §6.14 Entorno de pruebas en Railway | [`BACKEND_CONTEXT.md`](BACKEND_CONTEXT.md) e [`infra/railway/README.md`](../infra/railway/README.md) |
| §7.1 Decisiones definidas del piloto | [`BOTIA_BUSINESS_RULES.md` §2.12–§2.13](#212-traspaso-a-humano-handoff_rules) y [`DECISIONS.md`](DECISIONS.md) |
| §7.2 Decisiones pendientes | [`DECISIONS.md`](DECISIONS.md) |

---

## 2. Reglas de negocio vigentes de BotIA

### 2.1 Aislamiento multi-tenant
- Toda entidad operativa lleva `TenantId` (`Guid`). Nunca mezclar datos de dos tenants.
- La base aplica RLS y FKs compuestas `(tenant_id, id)`; el código debe filtrar explícitamente por tenant en toda consulta y escritura.

### 2.2 Dinero y costos
- Precios y montos monetarios en **centavos** enteros (`int`/`long`, ej. `PriceCents`).
- Costos de IA en **micro-dólares** enteros (`EstimatedCostMicros`, 1 USD = 1 000 000).
- Prohibido `double` o `float` para dinero o costos.

### 2.3 Selección de bot (`BotConfigSelector`)
1. Usar el bot **activo** del canal del mensaje.
2. Si no hay, usar el bot **por defecto** del tenant (`ChannelId == null`).
3. Si no hay ninguno, no responde ningún bot.
- Ignorar bots inactivos y bots de otros tenants.

### 2.4 Herramientas habilitadas (`enabled_tools`)
```json
{ "catalog": true, "leads": true, "faq": true, "handoff": true }
```
Una clave ausente se considera `false`.

### 2.5 Horario de atención (`business_hours`)
Estructura JSON acordada:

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

- `{}` equivale a atención **24/7**.
- `time_zone`: identificador **IANA** obligatorio (`America/Guayaquil`, `America/Caracas`, `America/Santiago`). **Nunca** usar offsets fijos como `-05:00` (hay países con cambio de hora).
- `mode`:
  - `handoff_only` (por defecto): el bot responde siempre; fuera de horario **no** transfiere a un humano.
  - `full`: fuera de horario solo se envía `out_of_hours_message`.
- Día ausente = cerrado. Un día admite varios rangos; no pueden solaparse.
- Rango: `open` inclusiva, `close` exclusiva (`08:00–18:00` incluye `08:00` y excluye `18:00`).
- `open` < `close`; los horarios que cruzan medianoche aún no están soportados.
- El servidor trabaja en **UTC**; se convierte a la hora local del bot para evaluar.
- Resultado de la regla (`AvailabilityAction`): `RespondNormally`, `RespondWithoutHandoff` o `SendOutOfHoursMessage`.
- Cada bot tiene **una** zona horaria. Un negocio con presencia en varios países usa un número (canal) y un bot por país.

### 2.6 Ventana de 24 horas de WhatsApp (`CustomerServiceWindow`)
- Esta regla aplica **exclusivamente a WhatsApp** (ver §2.9).
- Mientras no se cumplan 24 horas desde el último mensaje del cliente (`conversations.last_inbound_at`), se pueden enviar mensajes libres.
- Al cumplirse exactamente las 24 horas la ventana ya está cerrada: solo se permiten plantillas.
- Si el cliente nunca escribió (`last_inbound_at` es `NULL`), solo se permiten plantillas.
- Solo se envían plantillas con `meta_status = 'approved'`.

> **Discrepancia conocida de implementación (no es una regla nueva):** En la auditoría previa (`ACR-F0-A1`) se reportó una diferencia entre esta regla aprobada (exclusiva de WhatsApp) y el comportamiento observado en la implementación para Telegram. Se mantiene registrada como **discrepancia de implementación** en [`DECISIONS.md`](DECISIONS.md) para su corrección futura; **no** debe documentarse ni adoptarse como regla aplicable a Telegram.

### 2.7 Conversaciones de prueba
- `conversations.is_test = true` no genera leads ni cuenta como consumo.

### 2.8 Estados de la conversación (`Conversation`)
Estados: `bot`, `human`, `closed` (restricción `ck_conversations_status`).

```text
[bot] ──(traspaso / un operador la toma)──► [human]
  ▲                                            │
  └──────────(el asesor la devuelve)───────────┤
[bot] o [human] ──(se resuelve)──► [closed]
```

- Toda conversación nace en `bot` cuando el cliente escribe y no tiene una abierta.
- `bot` → `human`: cuando un operador toma el chat o se dispara una condición de traspaso. En `human` **el bot no responde**.
- `human` → `bot`: permitido; se quita el asesor asignado.
- `bot` o `human` → `closed`: permitido.
- `closed` es final: no se reabre. Si el cliente vuelve a escribir, se crea una **conversación nueva**. Hay como máximo una conversación abierta por contacto y canal (`uq_conversations_open_contact`); el historial se conserva por contacto.
- `last_inbound_at` y `last_message_at` nunca retroceden (protección ante webhooks fuera de orden).
- Post-piloto: cierre automático por inactividad, devolver al bot si el asesor no responde y reabrir si el cliente escribe poco después de cerrar.

### 2.9 Canales
- Orden acordado: **Telegram primero** (`channels.type = 'telegram'`, migración `003`), luego WhatsApp, Instagram y Messenger.
- El id externo de un mensaje de Telegram es `"{chatId}:{messageId}"` (único por canal).
- Las reglas de ventana de 24 horas (§2.6) son exclusivas de WhatsApp.

### 2.10 Tipos de bot (plantillas)
- Hay **un solo motor**; el tipo de bot (ventas, citas, …) surge de la configuración (`system_prompt` y `enabled_tools`), sin proyectos ni clases separadas por tipo.
- Primero se construye **Ventas** (catálogo). Citas llegará después como herramienta nueva.
- Con `catalog = true`, el catálogo activo del tenant se agrega al prompt del sistema.

### 2.11 Memoria de conversación
- Antes de responder, el bot envía a la IA los últimos mensajes de la **misma conversación** como historial (`ConversationHistory.MaxMessages` = 20: unas 10 preguntas con su respuesta).
- Los mensajes del cliente van como usuario; los del bot, de un asesor o del sistema van como asistente. Se omiten mensajes sin texto.
- Una conversación cerrada no se arrastra: si el cliente vuelve a escribir, la nueva conversación empieza sin historial (§2.8).
- La vista previa de la Api (`/preview`) no usa historial.
- El historial sale de la tabla `messages`; no se almacena en otro lugar.

### 2.12 Traspaso a humano (`handoff_rules`)
- Motivos de traspaso aprobados:
  1. El cliente pide hablar con un asesor.
  2. El cliente usa una palabra clave configurada.
  3. El bot acumula demasiados mensajes/turnos sin resolver.
- Estructura `handoff_rules` por bot: `{"keywords": [...], "max_bot_turns": 10}`. Cada negocio la configura desde el panel en la pantalla del bot.
- En pruebas del piloto, al traspasar, el Sandbox avisa por Telegram a los ids configurados en `Telegram:AdminUserIds`.
- **Modos de participación humana (`ACR-DEC-006`):** Se deben soportar dos modos configurables: traspaso tradicional de conversación y validación humana interna sin requerir conversación directa con el cliente (transiciones de estado y notificaciones pendientes de diseño técnico).

### 2.13 Detección de leads
- Los leads los detecta la **IA** por intención de compra (cuando el cliente pregunta precios, disponibilidad o cómo pagar).
- Datos objetivo a registrar: nombre, teléfono, producto de interés y cantidad. *(Etapas y valores estimados pendientes de definición en `DECISIONS.md`).*

---

## 3. Reglas aprobadas del piloto ampliado (pendientes de diseño/implementación)

Las siguientes reglas provienen de las decisiones `ACR-DEC-003` a `ACR-DEC-013` (ver detalle de estado y pendientes en [`DECISIONS.md`](DECISIONS.md)):

- **Resiliencia IA (`ACR-DEC-003`):** Soportar modelos de IA de respaldo (*fallback*) y respuestas predefinidas cuando falle la generación de IA (diseño técnico pendiente).
- **Configuración dinámica por negocio (`ACR-DEC-005`):** El equivalente a un `SKILL.md` específico por negocio debe representarse mediante configuración dinámica almacenada en PostgreSQL; prohibido crear archivos físicos por negocio (esquema, formato y runtime pendientes de diseño).
- **Pedidos (`ACR-DEC-004`, `ACR-DEC-007`, `ACR-DEC-008`):**
  - Registrar un pedido cuando el cliente confirme intención de compra.
  - La intención de compra **no** debe tratarse como pago verificado.
  - Los clientes pueden modificar sus pedidos **antes** de la verificación del pago (las reglas para modificaciones durante la revisión de pago quedan pendientes).
- **Descuentos y stock (`ACR-DEC-009`, `ACR-DEC-010`):**
  - El bot solo puede ofrecer descuentos previamente autorizados y configurados por el negocio.
  - Si el stock es insuficiente, informar al cliente y ofrecer alternativas disponibles (reserva y deducción de inventario pendientes de diseño).
- **Pagos manuales (`ACR-DEC-004`, `ACR-DEC-011`, `ACR-DEC-012`, `ACR-DEC-013`):**
  - Cada negocio configura sus métodos e instrucciones de pago desde el panel de administración.
  - Solicitar comprobante o referencia de pago cuando el método configurado lo requiera.
  - Solo el dueño (`owner`) y los empleados con permiso explícito de verificación de pagos pueden verificar pagos (modelo completo de roles/permisos pendiente).
  - No están aprobadas integraciones bancarias automáticas, integraciones con Binance ni verificación automática de pagos.

---

## 4. Invariantes críticos de negocio

Restricciones obligatorias para todo diseño e implementación futura (no negociables por configuración de tenant):

1. El texto generado por IA **no** es prueba de pago.
2. La **intención de compra** y la **verificación de pago** son conceptos separados.
3. Los precios, descuentos, stock y estados de pago deben basarse en **datos autoritativos del backend**.
4. Un modelo de IA **no** debe confirmar un pago verificado sin un resultado validado por el backend.
5. Una respuesta predefinida **no** debe afirmar que una operación fue completada si dicha operación no tuvo éxito real.
6. La configuración de un negocio **no** puede anular las restricciones globales de seguridad.
7. Los datos de cada tenant deben permanecer **estrictamente aislados**.

---

## 5. Alcance del piloto y exclusiones vigentes

- **Dentro del piloto:** Telegram inicial (luego canales Meta), un bot activo por canal + opcional por defecto, catálogo, FAQ (`pgvector`), leads, handoff/participación humana, horarios, resiliencia IA, configuración dinámica en PostgreSQL, registro de pedidos y verificación manual de pagos (`ACR-DEC-004`).
- **Fuera del alcance del piloto (no implementar):** varios bots con enrutamiento por canal, versiones de configuración, conocimiento separado por bot, integraciones bancarias automáticas, Binance, verificación automática de pagos y facturación del SaaS.
- **Integraciones pendientes (sin exclusión expresa del piloto):** canal Discord (después de webhooks y worker; ver [`DECISIONS.md`](DECISIONS.md)).
