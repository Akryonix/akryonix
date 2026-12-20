# AGENTS.md — Gobernanza y Reglas de Ingeniería

Fuente normativa raíz de gobernanza y restricciones obligatorias para cualquier agente de IA. `CLAUDE.md` la importa con `@AGENTS.md`.

> **Regla 0 — Lectura dirigida y STOP obligatorio.** Antes de crear, modificar o borrar archivos, lee este documento completo (**obligatorio**) y **solo** las secciones o documentos del Mapa de Contexto aplicables a tu tarea (lectura completa cuando la exactitud o la seguridad lo requieran; no leas todo el repositorio). Si la tarea contradice estas reglas o requiere una decisión pendiente, **DETENTE (STOP)** y solicita confirmación.

---

## 1. Jerarquía de fuentes de verdad

1. `AGENTS.md` — Gobernanza global y restricciones de ingeniería.
2. [`docs/BOTIA_BUSINESS_RULES.md`](docs/BOTIA_BUSINESS_RULES.md) — Reglas de negocio y dominio de BotIA.
3. [`docs/DECISIONS.md`](docs/DECISIONS.md) — Decisiones aprobadas, pendientes, confirmaciones operativas y discrepancias.
4. [`docs/BACKEND_CONTEXT.md`](docs/BACKEND_CONTEXT.md) — Contexto técnico, arquitectura y estado del backend.
5. [`README.md`](README.md) y [`database/README.md`](database/README.md) — Visión general y esquema/convenciones de PostgreSQL.
6. `database/migrations/` — Esquema SQL vigente.

Toda decisión nueva se registra primero en la documentación autorizada antes de implementarse. Los agentes pueden proponer cambios documentales, nunca aprobarlos.

---

## 2. Gobernanza multi-agente

- **Autoridad:** **Jesús** (dueño del backend, autoridad final en backend), **Manuel** (dueño del frontend `web/`), **ChatGPT** (planificación técnica externa, contratos y revisión de informes).
- **Distribución objetivo aproximada (meta de planificación, no cuota obligatoria ni consumo medido):** Codex (~40%: implementación, pruebas y cambios rutinarios), Claude Code (~25%: implementación compleja y crítica), Antigravity (~25%: documentación, investigación, implementación y soporte), GitHub Copilot (~10%: cambios pequeños y asistencia rutinaria).
- **Contrato obligatorio por tarea:** ID único, objetivo explícito, archivos/directorios autorizados, contexto requerido, restricciones, criterios de aceptación, validación, presupuesto de recursos, entregables y condición **STOP**.
- **Alcance e idioma:** Prohibido ampliar alcance, implementar decisiones pendientes o iniciar otra tarea sin autorización. Prompts técnicos preferentemente en inglés; informes y comunicación con dueños en **español**. Código, tipos, miembros, variables, tablas y columnas en **inglés**; comentarios, XML docs (`///`), documentación, commits y PRs en **español**.

---

## 3. Mapa de Contexto

Los contratos de tarea pueden indicar **secciones específicas** en lugar de exigir la lectura completa de documentos de dominio ajenos o de todas las migraciones. Usa lectura completa cuando la exactitud o la seguridad lo requieran (ej. invariantes transversales, autenticación, multi-tenancy o integridad de esquema).

| Alcance de la tarea | Contexto adicional requerido |
| :--- | :--- |
| Reglas de negocio, flujos BotIA, pedidos, pagos, leads | Secciones aplicables de [`docs/BOTIA_BUSINESS_RULES.md`](docs/BOTIA_BUSINESS_RULES.md) (incluida §4 si afecta invariantes) y [`docs/DECISIONS.md`](docs/DECISIONS.md) |
| Código backend (`bot-ia/Core`, `Infrastructure`, `Api`, `Sandbox.Telegram`) | Secciones aplicables de [`docs/BACKEND_CONTEXT.md`](docs/BACKEND_CONTEXT.md) (+ secciones de `BOTIA_BUSINESS_RULES.md` si aplica dominio) |
| Base de datos, SQL, migraciones, seeds, RLS | [`database/README.md`](database/README.md) y **solo** las migraciones relevantes de `database/migrations/` (lectura completa si afecta seguridad, RLS o integridad global) |
| Decisiones aprobadas, pendientes o discrepancias | Secciones aplicables de [`docs/DECISIONS.md`](docs/DECISIONS.md) |
| Pruebas en Railway o visión general | [`README.md`](README.md) y/o [`infra/railway/README.md`](infra/railway/README.md) según aplique |
| Frontend (`web/`) | `web/AGENTS.md` (solo contexto local; ver regla de anidados en §6) |

---

## 4. Stack y límites de arquitectura

- **Stack:** C# / ASP.NET Core **.NET 10 (LTS)** (SDK `10.0.402` en `global.json`), xUnit + `Microsoft.AspNetCore.Mvc.Testing`, PostgreSQL 16+ (`pgcrypto`, `pgvector` 0.8+), **Npgsql** (sin EF Core), Gemini REST (`generateContent`), Next.js (`web/`).
- **NuGet aprobados:** `Npgsql`, `Microsoft.AspNetCore.OpenApi`, `Microsoft.AspNetCore.Mvc.Testing` y xUnit. Prohibido agregar otros paquetes, usar previews/RC o cambiar `global.json` sin acuerdo explícito.
- **Dependencias:** `Api ──► Core ◄── Infrastructure` y `Api ──► Infrastructure`.
  - `bot-ia/Core`: reglas de negocio e interfaces; prohibido EF Core, Npgsql, `HttpClient`, ASP.NET Core o SDKs de Meta/LLM; no ejecuta I/O ni instancia dependencias externas.
  - `bot-ia/Infrastructure`: implementa interfaces de `Core` (PostgreSQL/Npgsql, Gemini, Telegram).
  - `bot-ia/Api`: HTTP sin reglas de negocio; JSON `snake_case`; errores en español (400/404/409/502); mantener sincronizado `/openapi/v1.json` con los contratos de integración del frontend (`web/`); `X-Api-Key` provisional (tiempo constante, fail-closed); rol BD `akryonix_api` (con RLS, nunca `postgres` ni `akryonix_owner`).
  - `bot-ia/Sandbox.Telegram`: consola de pruebas; nunca producción.

---

## 5. Principios de diseño y convenciones

- **SOLID:** Responsabilidad única (S), Abierto/Cerrado sin `if`/`switch` por proveedor/canal en `Core` (O), Sustitución de Liskov sin `NotImplementedException` (L), Interfaces segregadas (I), Inversión de dependencias por constructor (D).
- **Modelo y estilo:** `record`, `init`, `IReadOnly*`; validar al construir (`Create`/`Parse` con excepciones de dominio); cero lógica por rubro (todo por configuración); KISS/YAGNI; nullable habilitado sin suprimir advertencias.
- **Estructura:** file-scoped namespaces por carpeta (`Akryonix.BotIa.Core.BotConfigs`); un tipo por archivo con igual nombre; columnas `snake_case` de BD → propiedades `PascalCase` en C#; `Core` por capacidad (`BotConfigs/`, `Conversations/`, etc.); XML docs `///` en públicos en español.

---

## 6. Reglas transversales obligatorias

- **Multi-tenant:** Todo dato operativo lleva `TenantId` (`Guid`). Filtrar siempre por tenant en código, respaldado por RLS (`app.current_tenant`) y FKs compuestas `(tenant_id, id)`.
- **Secretos:** Prohibido versionar o loguear cadenas de conexión, tokens o API keys; usar `dotnet user-secrets` o variables de entorno.
- **Dinero y costos:** Precios en centavos enteros (`int`/`long`, ej. `PriceCents`); costos IA en micro-dólares enteros (`EstimatedCostMicros`, 1 USD = 1 000 000). Prohibido `double`/`float`.
- **Invariantes críticos:** Texto IA no es prueba de pago; intención de compra ≠ pago verificado; precios, descuentos, stock y estado de pago vienen de datos autoritativos del backend; ni IA ni respuestas predefinidas confirman operaciones no completadas en backend; la config del negocio no anula seguridad global ni aislamiento tenant.
- **Migraciones:** Prohibido modificar migraciones existentes en `database/migrations/`. Cambios en migración nueva secuencial (`database/README.md`). Seeds `*_dev_*.sql` nunca a producción.
- **Git y herramientas:** No trabajar directo en `main`; ramas `feature/<tema>`; un PR chico y revisable por tema; commits en español, en imperativo y descriptivos; prohibido `push --force`, reescribir historial o hacer merge sin decisión humana; excluir `bin/`, `obj/`, `.vs/` y secretos. No duplicar reglas en `CLAUDE.md` ni versionar `AGENTS.override.md`. Archivos `AGENTS.md` anidados solo agregan contexto local y nunca contradicen este archivo. En entornos restringidos de Codex en la nube (sin internet ni PostgreSQL), SDKs y dependencias se preparan en la configuración del entorno, nunca se instalan durante la tarea.

---

## 7. Pruebas y validación

- Toda regla nueva o modificada en `Core` requiere pruebas xUnit en `Core.Tests`, dentro del directorio equivalente del módulo (ej. `Core.Tests/BotConfigs/`), con nombres `Metodo_Escenario_ResultadoEsperado` y casos límite, sin red ni PostgreSQL.
- Prohibido `DateTime.Now`, `DateTime.UtcNow` o `DateTimeOffset.Now` en reglas de `Core`: pasar el instante como parámetro (`DateTimeOffset`).
- `Infrastructure.Tests` y `Api.Tests` requieren PostgreSQL local con migraciones y seeds, limpian lo que crean y usan proveedor IA falso.
- **Validación:** Pasos intermedios admiten validación escalonada según el contrato. Al cerrar toda tarea de implementación, ejecutar desde la raíz:
  `dotnet restore Akryonix.slnx` · `dotnet build Akryonix.slnx --no-restore` · `dotnet test Akryonix.slnx --no-build`.
  Si faltan prerrequisitos o no puedes ejecutar alguno de estos comandos, repórtalo explícitamente; nunca afirmes que pasan sin correrlos. En tareas exclusivamente documentales aplican los checks de Git del contrato.

---

## 8. Prohibiciones sin confirmación humana

Cambiar capas o meter infraestructura en `Core`; implementar decisiones pendientes (`docs/DECISIONS.md`) o funcionalidades fuera de alcance; modificar migraciones existentes, `global.json` o versión de .NET; borrar archivos o carpetas no creados en la misma tarea autorizada; agregar paquetes NuGet; hacer `commit`, `push`, `merge` o cambios en GitHub sin autorización.

---

## 9. Code Review Rules

Citar la sección correspondiente al reportar hallazgos:

- **P0 — Fuga entre tenants:** Consulta o escritura sin filtro `TenantId`, o mezcla de datos entre tenants (§6).
- **P0 — Secretos en el código:** Cadenas de conexión, tokens o API keys en código, config versionada o logs (§6).
- **P1 — Core con dependencias de infraestructura:** Referencia desde `bot-ia/Core` a EF Core, Npgsql, `HttpClient`, ASP.NET Core o SDKs de Meta/LLM (§4).
- **P1 — Dinero con decimales flotantes:** `double` o `float` para precios o costos (§6).
- **P1 — Hora real dentro de reglas:** `DateTime.Now`, `DateTime.UtcNow` o `DateTimeOffset.Now` en reglas de `Core` (§7).
- **P1 — Migración existente modificada:** Cambio en cualquier archivo existente de `database/migrations/` (§6).
- **P1 — Regla nueva sin pruebas:** Regla nueva o modificada en `Core` sin pruebas xUnit (§7).
- **P1 — Fuera de alcance:** Código que implementa decisiones pendientes o fuera de alcance (§2, §8).
