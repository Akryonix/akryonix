# CLAUDE.md

Las reglas de gobernanza e ingeniería del proyecto viven en `AGENTS.md` (fuente única). Se importan aquí sin duplicarlas:

@AGENTS.md

---

## Indicaciones operativas para Claude Code

- **Lectura dirigida:** Lee `AGENTS.md` completo (obligatorio) y luego **solo** las secciones o documentos indicados en el contrato o en su Mapa de Contexto (usa lectura completa cuando la exactitud o seguridad lo requieran). No leas todo el repositorio ni modifiques archivos fuera del contrato.
- **Validación escalonada:** Aplica validaciones parciales acordes con cada etapa del contrato durante cambios intermedios; evita ejecutar `restore`/`build`/`test` completo tras cada edición menor si el contrato prevé validación escalonada.
- **Cierre obligatorio en implementación:** Antes de cerrar cualquier tarea con cambios de código, ejecuta la validación completa (`dotnet restore Akryonix.slnx`, `dotnet build Akryonix.slnx --no-restore`, `dotnet test Akryonix.slnx --no-build`) salvo excepción explícita del contrato, e informa en **español**.
- **Control de alcance y STOP:** Si detectas ambigüedad, conflicto con `AGENTS.md` o necesidad de resolver una decisión pendiente (`docs/DECISIONS.md`), detente y consulta antes de editar.
