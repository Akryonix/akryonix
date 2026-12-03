# CLAUDE.md

Las reglas, el contexto del proyecto y las convenciones están en `AGENTS.md`, que es la
fuente única para todos los agentes de IA del equipo. Se importa aquí:

@AGENTS.md

---

## Indicaciones adicionales para Claude

- Antes de editar, lee `AGENTS.md` completo y los archivos que vas a tocar. Si algo no está
  definido ahí, pregunta en lugar de suponer.
- Responde y documenta en **español**; escribe el código en **inglés** (ver `AGENTS.md` §8).
- Trabaja en pasos pequeños y verificables: después de cada cambio en .NET, corre los
  comandos de `AGENTS.md` §9.1.
- No implementes las decisiones pendientes (`AGENTS.md` §7) ni hagas push o merge.
- Si cambias una regla de negocio, propón primero la actualización de `AGENTS.md`.
