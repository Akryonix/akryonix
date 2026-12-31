# Registro de Decisiones, Confirmaciones y Pendientes (`DECISIONS.md`)

Fuente única sobre el estado de decisiones de negocio/arquitectura, confirmaciones operativas, discrepancias conocidas y puntos pendientes de definición en **Akryonix**.

> **Regla de gobernanza:** Los agentes no deben promover recomendaciones previas a decisiones aprobadas ni implementar puntos marcados como **Pendiente** sin autorización explícita del dueño del backend (Jesús).

---

## 1. Decisiones aprobadas base del piloto (preservadas de `AGENTS.md`)

| ID / Origen | Tema | Decisión aprobada | Estado técnico |
| :--- | :--- | :--- | :--- |
| Base-01 (`AGENTS.md §7.1`) | Traspaso a humano | Tres motivos: pedido de asesor, palabra clave o exceso de turnos sin resolver (`handoff_rules`: `{"keywords": [...], "max_bot_turns": 10}`). En pruebas del Sandbox avisa a `Telegram:AdminUserIds`. | Regla definida; flujo automático y panel pendientes. |
| Base-02 (`AGENTS.md §7.1`) | Detección de leads | La IA detecta intención de compra (precios, disponibilidad o cómo pagar) y captura nombre, teléfono, producto de interés y cantidad. | Pendiente de implementación y definición de etapas/valores. |
| Base-03 (`AGENTS.md §7.1`) | Varios países | Un número (canal) y un bot por país (una zona horaria IANA por bot; ver [`BOTIA_BUSINESS_RULES.md`](BOTIA_BUSINESS_RULES.md) §2.5). | Soportado por modelo `bot_configs`. |
| Base-04 (`AGENTS.md §7.1`) | Login del panel | **Reemplazada por `ACR-DEC-014`** (2026-12-23): la autenticación, el registro, OAuth y la autorización pertenecen a la `Api` .NET, no a Next.js. Se conserva que solo el `owner` configura su bot (complementado por `ACR-DEC-013`). | Superada. Fundación de identidad y persistencia en la migración `009` (`ACR-INT-B2.1`); endpoints, JWT y Google pendientes de tareas posteriores. |
| Base-05 (`AGENTS.md §7.1`) | Pruebas piloto | El equipo prueba como cliente por Telegram en Railway sin clientes reales. | Operativo en entorno de pruebas Railway. |

---

## 2. Nuevas decisiones y confirmaciones operativas (`ACR-DEC-001` a `ACR-DEC-014`)

### `ACR-DEC-001` — Rotación de credenciales *(Confirmación operativa)*
- **Tipo:** Confirmación operativa reportada por el dueño del backend (no evidencia verificada de forma independiente).
- **Registro:** El dueño del backend confirma que las credenciales expuestas de PostgreSQL y el token del bot de Telegram fueron rotados.
- **Restricción:** Nunca incluir valores secretos en este registro ni en el repositorio.

### `ACR-DEC-002` — Evidencia de incidentes *(Pendiente de recolección)*
- **Tipo:** Registro de investigación pendiente.
- **Registro:** Los logs y conversaciones de las fallas recientes en Telegram están pendientes de recolección.
- **Restricción:** No asumir ni dar por establecida la causa raíz de esas fallas hasta contar con la evidencia.

### `ACR-DEC-003` — Resiliencia de IA *(Aprobada en enfoque; diseño técnico pendiente)*
- **Decisión:** Soportar tanto modelos de IA de respaldo (*fallback*) como respuestas predefinidas cuando falle la generación de IA.
- **Pendiente de diseño:** Selección de proveedores/modelos, políticas de reintento, valores de timeout, estrategias de enrutamiento e implementación de *circuit-breaker*.

### `ACR-DEC-004` — Alcance ampliado del piloto *(Aprobada)*
- **Decisión:** El registro de pedidos y la verificación manual de pagos pasan a ser funcionalidades aprobadas para el piloto.
- **Alcance:** Reemplaza explícitamente la exclusión previa de pedidos y pagos del piloto (`AGENTS.md §6.8`), únicamente dentro del alcance descrito en este registro.
- **Exclusiones expresas:** No están aprobadas integraciones bancarias automáticas, integraciones con Binance ni verificación automática de pagos.

### `ACR-DEC-005` — Configuración dinámica por negocio *(Aprobada en enfoque; diseño técnico pendiente)*
- **Decisión:** El equivalente a un `SKILL.md` específico por negocio debe representarse mediante configuración dinámica almacenada en PostgreSQL.
- **Prohibición:** No crear archivos físicos de skill para negocios individuales.
- **Pendiente de diseño:** Esquema SQL, formato de configuración e implementación en tiempo de ejecución.

### `ACR-DEC-006` — Participación humana *(Aprobada en enfoque; diseño técnico pendiente)*
- **Decisión:** Soportar dos modos configurables de participación humana:
  1. Traspaso tradicional de conversación (`bot` → `human`).
  2. Validación humana interna sin requerir conversación directa con el cliente.
- **Pendiente de diseño:** Transiciones detalladas de estado y comportamiento de notificaciones.

### `ACR-DEC-007` — Creación de pedidos *(Aprobada)*
- **Decisión:** Registrar un pedido cuando el cliente confirme su intención de compra.
- **Restricción:** La intención de compra **no** debe tratarse como pago verificado.

### `ACR-DEC-008` — Modificaciones de pedidos *(Aprobada parcialmente)*
- **Decisión:** Los clientes pueden modificar pedidos **antes** de la verificación del pago.
- **Pendiente:** Reglas detalladas para modificaciones mientras el pago está en revisión.

### `ACR-DEC-009` — Descuentos *(Aprobada)*
- **Decisión:** El bot solo puede ofrecer descuentos previamente autorizados y configurados por el negocio.

### `ACR-DEC-010` — Disponibilidad de stock *(Aprobada parcialmente)*
- **Decisión:** Si el stock es insuficiente, informar al cliente y ofrecer alternativas disponibles.
- **Pendiente:** Estrategias de reserva y deducción de inventario.

### `ACR-DEC-011` — Configuración de pagos *(Aprobada)*
- **Decisión:** Los negocios deben poder configurar sus métodos e instrucciones de pago desde el panel de administración.

### `ACR-DEC-012` — Evidencia de pago *(Aprobada)*
- **Decisión:** Solicitar comprobante o referencia de pago cuando el método de pago configurado lo requiera.

### `ACR-DEC-013` — Autorización de pagos *(Aprobada parcialmente)*
- **Decisión:** Solo el dueño (`owner`) y los empleados con permiso explícito de verificación de pagos pueden verificar pagos.
- **Pendiente:** Modelo completo de roles y permisos.

### `ACR-DEC-014` — Autenticación y cuentas multiempresa *(Aprobada por Jesús; implementación por fases)*
- **Titularidad:** .NET (`Api`) es dueña de la autenticación, el registro, OAuth y la autorización. Next.js consume la API y **no** se conecta a PostgreSQL. Reemplaza a `Base-04`.
- **Métodos:** correo y contraseña, y Google. El teléfono es dato de contacto, **no** identificador de acceso.
- **Verificación:** el correo debe estar verificado antes de acceder al panel.
- **Sesiones:** JWT de acceso de **15 minutos**; sesiones de refresco rotativas de **7 días**.
- **Recuperación:** restablecimiento de contraseña por correo.
- **Registro público:** **deshabilitado durante el piloto**.
- **Multiempresa:** una cuenta global puede pertenecer a varios negocios, con una membresía por cuenta y negocio. Roles por negocio: `owner`, `admin` y `user` (empleado). Solo el `owner` configura los bots.
- **Pagos:** el permiso de verificación de pagos sigue siendo una capacidad independiente del negocio (`ACR-DEC-013`) y no se concede automáticamente a todo el personal.
- **Sin definir (no inventar):** planes comerciales, precios, duración de pruebas y permisos adicionales de empleados.
- **Detalles de implementación aprobados por el dueño en el contrato `ACR-INT-B2.2`:** dependencia oficial `Microsoft.AspNetCore.Authentication.JwtBearer` (única dependencia NuGet directa nueva); contraseña mínima de 15 caracteres y máxima de 256, sin reglas de composición ni truncamiento; hash PBKDF2-HMAC-SHA512 de ASP.NET Core Identity (formato V3, ≥100 000 iteraciones, por defecto 210 000); verificación de correo de 24 h y recuperación de 30 min, de un solo uso; refresh rotativo con detección de reutilización (revoca la familia).
- **Estado técnico:**
  * `ACR-INT-B2.1`: migración `009` y repositorios de `Core/Auth`/`Infrastructure/Auth` (identidad global y membresías).
  * `ACR-INT-B2.2`: migración `010` (sesiones, refresh y tokens de cuenta), endpoints `/api/auth/*` (registro deshabilitado por defecto, login, refresh, logout, me, tenants, select-tenant, verify-email, resend-verification, forgot-password, reset-password), JWT de acceso validado contra la sesión persistida y autorización por negocio y rol (solo `owner` configura bots y catálogo hasta aprobar permisos detallados). El `X-Api-Key` global ya **no** autoriza rutas de negocio ni sirve de respaldo.
- **Reglas del piloto para Google (`ACR-INT-B2.3`, alcance estrecho):** Google Identity Services con ID tokens verificados exclusivamente por la `Api` .NET.
  * El registro público sigue deshabilitado. El inicio de sesión con Google solo admite cuentas **ya vinculadas**: nunca crea cuentas, negocios ni membresías.
  * Nunca se vincula por coincidencia de correo. La vinculación la inicia una cuenta activa y autenticada, con **reautenticación con su contraseña actual**, correo local y de Google **verificados** y con el mismo correo normalizado. La identidad externa es el `sub` estable de Google; el correo local nunca se modifica automáticamente.
  * Máximo una identidad de Google por cuenta, única globalmente. Sin desvinculación ni otros proveedores en esta fase. Las identidades heredadas de `user_identities` no se migran ni se vinculan.
  * Desafíos de un solo uso (nonce aleatorio e identificador opaco, solo hashes en base) con vigencia de 5 minutos; los de vinculación quedan atados a la cuenta y a la sesión.
  * Deshabilitado por defecto (`Auth:Google:Enabled=false`, `Auth:Google:ClientId` vacío); falla cerrado.
  * Pendiente: configuración real de Google Cloud y del cliente (Manuel/Jesús), plan y período comerciales del registro (sin valores por defecto), invitaciones y permisos detallados de empleados.
- **Correo transaccional (`ACR-INT-B2.4`, aprobado por Jesús):** Resend es el primer proveedor para verificar correo y recuperar contraseñas. Está deshabilitado por defecto y requiere remitente, credencial y destinos HTTPS configurados por el operador. Los tokens van en el fragmento y el BFF los remite en el cuerpo de la solicitud. Un fallo esperado de envío conserva la respuesta pública genérica. La activación y la entrega real quedan pendientes de configuración operativa. El registro público sigue deshabilitado.

### `ACR-DEC-015` — Pedidos e inventario compartido del piloto *(Implementada por contrato `ACR-PILOT-S2`; pendiente de revisión del dueño)*
Por instrucción expresa del dueño del backend se implementan los puntos 9, 10 y 12 de la sección 5 en su alcance mínimo: estados `draft` → `pending_payment` → `cancelled`; el stock de `products.stock_quantity` se **reserva únicamente al confirmar** el pedido (los borradores y los servicios nunca lo mueven); modificar o cancelar solo es posible mientras el pedido está pendiente de pago, aplicando solo la diferencia y restituyendo una sola vez; sin expiración ni reposición automática. Toda operación comercial corre en la transacción que completa el mensaje entrante, con precios, totales y stock del backend. Una afirmación de pago («ya pagué») **no** cambia ningún estado: la verificación manual (`ACR-DEC-013`), los métodos de pago (`ACR-DEC-011`), la evidencia (`ACR-DEC-012`) y la política de modificación durante la revisión (`ACR-DEC-008`) siguen pendientes. Los puntos 11 y 14 permanecen sin resolver. Endurecimiento posterior (`ACR-PILOT-S2-FINAL`): la reserva exige que el texto del propio cliente confirme el resumen vigente («confirmo», validado por el backend sin llamar al modelo) y que precios, clasificación y moneda de cada línea sigan vigentes; cancelar o modificar un pedido confirmado exige una petición explícita que nombre el pedido; y la clasificación producto/servicio de un artículo no cambia mientras esté en un pedido pendiente de pago (trigger en la migración `013`).

### `ACR-F2-A4` — Recepción de webhooks de Telegram *(Implementada; pendiente de revisión del dueño)*
- **Diseño implementado:** `POST /webhooks/telegram/{externalAccountId}`, fuera de `/api` (no usa `X-Api-Key`). Cada cuenta se autentica con su propio secreto en `X-Telegram-Bot-Api-Secret-Token`, comparado en tiempo constante; no existe un secreto global. Las cuentas se configuran como vínculos indexados `Telegram:Webhook:Accounts:{n}:{ExternalAccountId|Secret}` y se resuelven con igualdad ordinal sensible a mayúsculas. Identificadores duplicados, secretos compartidos o vínculos malformados invalidan toda la configuración; los secretos admiten de 1 a 256 letras ASCII, números, `_` o `-`. No existe compatibilidad con las claves anteriores por nombre de cuenta. Deshabilitado por defecto (`Telegram:Webhook:Enabled`).
- **Persistencia:** el tenant y el canal salen de `resolve_channel_tenant` (nunca del JSON) y se confirman dentro de `TenantTransaction`. El evento (`webhook_events`, deduplicado por `uq_webhook_events_dedupe`) y un job `process_webhook_event` que solo referencia el evento se guardan en una única transacción; los duplicados se reconocen con 200 sin crear otro job.
- **Fuera de alcance:** idempotencia de extremo a extremo por `update_id`, worker que procese los jobs y llamadas a `setWebhook`.

---

## 3. Invariantes críticos de negocio

Todo diseño derivado de las decisiones anteriores debe respetar los 7 invariantes documentados en [`BOTIA_BUSINESS_RULES.md` §4](BOTIA_BUSINESS_RULES.md#4-invariantes-críticos-de-negocio) (texto IA ≠ prueba de pago; intención ≠ verificación; precios/descuentos/stock/estado de pago desde backend autoritativo; no confirmar operaciones no completadas; la configuración del negocio no anula seguridad global ni aislamiento multi-tenant).

---

## 4. Discrepancias y limitaciones conocidas reportadas

| ID | Área | Hallazgo / discrepancia reportada | Estado y acción requerida |
| :--- | :--- | :--- | :--- |
| `ACR-DISC-001` | Ventana de 24 h en Telegram | La regla aprobada ([`BOTIA_BUSINESS_RULES.md` §2.6 y §2.9](BOTIA_BUSINESS_RULES.md#26-ventana-de-24-horas-de-whatsapp-customerservicewindow)) establece que la ventana de servicio de 24 horas aplica **solo a WhatsApp**. La auditoría `ACR-F0-A1` reportó una diferencia en el comportamiento implementado para Telegram. | Mantener documentada como discrepancia de implementación y corregir en código bajo contrato futuro; **no** convertirla en regla de negocio. |
| `ACR-DISC-002` | Documentación vs. despliegue en Railway | La auditoría previa reportó diferencias entre la guía (`infra/railway/README.md`, que documenta `pgvector` y otros detalles) y el despliegue observado (incluyendo versión de PostgreSQL y nombres de servicios). | Estado actual en ejecución **no verificado**; no asumir que `pgvector` ni PostgreSQL 18 coinciden con lo desplegado. Verificar y actualizar con dueño (fecha límite de migración de config reportada: **1 de enero de 2027**). |
| `SEC-01` | Autorización por tenant (`X-Api-Key`) | La clave API global provisional no provee autorización usuario→tenant. **RLS no reemplaza la autorización en la `Api`.** | Limitación conocida previa al auth real (ver §5 ítem 1). No se corrige en esta tarea documental. |
| `REL-01` | Manejo de fallas en `Sandbox.Telegram` | Reportado en auditoría previa: el manejo de fallas puede avanzar el offset de *long polling* sin entregar respuesta. | Limitación de confiabilidad conocida; pendiente de revisión y corrección futura. |
| `CFG-01` | Modelo Gemini configurado vs. default BD | Reportado en auditoría previa: el modelo Gemini configurado y el modelo por defecto en base de datos difieren. | Pendiente de verificación; **no** confirma la causa de los incidentes recientes en Telegram (`ACR-DEC-002`). |
| `OPS-01` | Rotación de credenciales (`ACR-DEC-001`) | Rotación reportada por el dueño del backend, **no verificada de forma independiente**. | Mantener registrada como confirmación reportada hasta contar con verificación si se requiere. |

*(Nota: no se ha confirmado la causa raíz de los incidentes recientes en Telegram — ver `ACR-DEC-002`. Las discrepancias documentales detectadas en `ACR-F0-A1` sobre versión de .NET, canal inicial del piloto y uso de Npgsql frente a EF Core quedaron corregidas en `README.md`, `database/README.md` y `docs/BACKEND_CONTEXT.md`.)*

---

## 5. Decisiones pendientes (NO resolver ni implementar)

Los siguientes puntos requieren definición explícita antes de cualquier diseño SQL o implementación en código:

1. **Autenticación del panel:** la `Api` emite y valida los tokens según `ACR-DEC-014`. Quedan pendientes la configuración operativa de Google y Resend y la implementación del BFF de Next.js (cookies HttpOnly + CSRF) en `web/`.
2. **Propiedad multi-negocio:** soporte de una cuenta en varios negocios aprobado en `ACR-DEC-014`. Pendiente: transferencia de propiedad, límites por plan y eliminación de membresías.
3. **Roles y permisos:** los roles `owner`, `admin` y `user` están aprobados en `ACR-DEC-014`. Pendiente: el modelo completo de permisos de empleados (incluyendo permisos de verificación de pagos de `ACR-DEC-013`).
4. **Cuenta de Meta Business:** quién la crea, con qué número y quién verifica el negocio (preservado de `AGENTS.md §7.2`).
5. **Infraestructura de producción:** definición del servidor propio de producción (DigitalOcean u otro; preservado de `AGENTS.md §7.2`).
6. **Migración de configuración en Railway:** verificar la fecha límite reportada (**1 de enero de 2027**), el despliegue actual (versión de PostgreSQL y nombres de servicios) y definir la estrategia de migración/acción del dueño.
7. **Proveedores y modelos de IA de respaldo:** qué proveedores/modelos específicos usar como *fallback* (`ACR-DEC-003`).
8. **Resiliencia y mensajería:** políticas de reintentos, timeouts, *circuit-breaker* y estrategias de ordenamiento de mensajes.
9. **Máquinas de estados de pedidos y pagos:** estados, transiciones y eventos (`ACR-DEC-004`, `ACR-DEC-007`).
10. **Inventario:** estrategias de reserva y deducción de stock (`ACR-DEC-010`).
11. **Modificaciones en revisión de pago:** cómo manejar cambios al pedido mientras el pago está en revisión (`ACR-DEC-008`).
12. **Cancelación de pedidos:** reglas, plazos y efectos de cancelación.
13. **Leads:** etapas (`leads.stage`) y cálculo/registro de valores estimados.
14. **Pagos automáticos:** integraciones bancarias automáticas, Binance u otras pasarelas (excluidas del piloto por `ACR-DEC-004`).
15. **Planes comerciales:** precios comerciales y planes de suscripción SaaS.
16. **Canal Discord:** integración pendiente después de webhooks y worker (preservado de `AGENTS.md §7.2`).
