# Actualización del piloto existente en Railway

Esta guía cubre la transición al backend con JWT de Akryonix y webhook de Telegram. El acceso de
administración a PostgreSQL es temporal y la API utiliza el rol existente `akryonix_api` por la red
privada. El worker se ejecuta dentro del mismo proceso que la API. El registro público, Google y
Resend permanecen deshabilitados durante el corte.

## Secuencia de despliegue

1. **Preparar el corte.** Confirma el proyecto, entorno, base, revisión a desplegar y credenciales
   existentes. Verifica PostgreSQL 16 o superior con `pgcrypto` y `pgvector` 0.8 o superior. Usa la
   raíz del repositorio como contexto, `/bot-ia/Api/railway.json` como configuración y una sola
   réplica del servicio en una sola región. Pausa los despliegues automáticos y cualquier inicializador
   de esquema. Durante actualizaciones del worker, detén la instancia anterior antes de activar la
   nueva para evitar solapamiento, incluso con una sola réplica configurada.
2. **Detener los escritores y respaldar.** Detén la API o pon el servicio en mantenimiento y apaga
   `Sandbox.Telegram` tanto en Railway como en equipos que usen el token. El sandbox legado puede
   eliminar el webhook al arrancar. Si había un webhook activo, retíralo sin descartar actualizaciones
   pendientes. Registra el despliegue anterior, el estado del webhook y las referencias a secretos.
   Toma un respaldo verificable después de detener las escrituras, según la sección de respaldo.
   **El sandbox legado debe permanecer deshabilitado durante todo el despliegue y después de él**: no
   crees ni reinicies su servicio, no lo ejecutes con el token del piloto y verifica que no haya
   procesos de `Sandbox.Telegram` activos antes de registrar el webhook. Convive mal con el webhook
   y con el worker (compite por las actualizaciones y puede retirar el webhook).
3. **Migrar antes de publicar la nueva API.** Desde un ejecutor administrativo controlado con acceso
   directo al PostgreSQL objetivo, confirma el destino con `SELECT current_database(), current_user;`.
   Ejecuta desde el checkout de la versión elegida:

   ```bash
   bash infra/railway/upgrade-db.sh
   ```

   El script requiere Bash y `psql`, así como `PGHOST`, `PGUSER` y `PGDATABASE`. Configura
   `PGPORT` según el servicio y suministra la credencial existente mediante `PGPASSFILE` protegido
   o `PGPASSWORD` efímero. Configura SSL conforme al punto de acceso, con verificación de identidad
   para conexiones fuera de la red privada. Evita compartir la conexión en argumentos, historial o logs.
   Espera el mensaje «Actualización hasta 013 confirmada». Revisa que el ledger tenga las trece entradas
   de migraciones preservando las entradas históricas de seeds.
4. **Validar la base y activar solo la API.** Prueba que `akryonix_api` conecta, sin permisos de dueño
   ni `BYPASSRLS`. Comprueba que existen cuentas de prueba verificadas y autorizadas, con credencial
   compatible y membresía de dueño activa. Despliega la API con webhook y worker deshabilitados.
   Usa `GET /openapi/v1.json` para comprobar arranque y luego las pruebas de JWT para comprobar
   acceso real a PostgreSQL. El healthcheck de OpenAPI por sí solo verifica el proceso HTTP.
5. **Activar webhook y worker.** Verifica primero que el canal activo de tipo `telegram`, el
   identificador externo, el tenant y el canal de cada vínculo coinciden con la base. Habilita ambos
   componentes en una sola instancia de la API, con el sandbox todavía detenido. Verifica en logs
   el arranque de un worker y la ausencia de fallos continuos de cola. Después registra el webhook
   desde una sesión segura con la API de Telegram.
6. **Hacer el smoke test y abrir el piloto.** Revisa la recepción y la respuesta de extremo a extremo
   con un bot y chat controlados. Confirma la versión ya desplegada antes de reanudar la política de
   despliegue acordada. Conserva el respaldo durante la ventana de reversión autorizada.

## Qué valida el script de migración

Requiere el ledger original `public.akryonix_applied_sql` y un prefijo contiguo de
`migrations/...` desde 001 que llegue al menos a 003. Reconoce los nombres exactos hasta 013.
Comprueba evidencia de catálogo de cada migración y el aislamiento de los roles y tablas
operativas. Las entradas de seeds quedan intactas. Un ledger ausente, una migración fuera del
prefijo o evidencia de esquema incompatible detienen la ejecución. No rellenes asientos a
partir de suposiciones. Si falla, conserva el respaldo y compara el catálogo y el historial
con una restauración aislada antes de corregir nada en el piloto. El script comprueba
marcadores de versión y seguridad, pero no sustituye una comparación completa de un esquema
modificado manualmente.

El bloqueo transaccional impide otra ejecución de este script en la misma base. La tabla del
ledger se bloquea para impedir escrituras concurrentes. El lote aplica solo las migraciones
pendientes y registra cada entrada dentro de la misma transacción. Si falla una migración,
se revierten los cambios y asientos del lote completo. Tras un resultado incierto por caída
de la conexión, ejecuta otra vez después de confirmar que la primera sesión terminó. La
segunda ejecución usa el ledger para verificar y omitir lo ya aplicado.

`init-db.sh` es el inicializador histórico. Sus seeds de desarrollo y cambios de contraseña lo
hacen inapropiado para este procedimiento. Mantén detenida cualquier ejecución de ese script
y cualquier DDL paralelo durante el corte.

## Variables del servicio API

| Variables | Uso |
| --- | --- |
| `PORT` | Puerto HTTP asignado al servicio. |
| `ConnectionStrings__Akryonix` | Conexión privada a la base con el rol existente `akryonix_api`. |
| `Auth__Jwt__SigningKey` | Clave estable gestionada como secreto, de al menos 32 bytes. |
| `Auth__Jwt__Issuer`, `Auth__Jwt__Audience` | Configura si se sobrescriben los valores del servicio. |
| `Cors__AllowedOrigins` | Orígenes HTTPS autorizados del panel, separados por coma. |
| `Auth__Registration__Enabled` | Mantener el registro público deshabilitado. |
| `Auth__Google__Enabled`, `Auth__Email__Enabled` | Mantener deshabilitados hasta configurar y validar por separado. |
| `Gemini__ApiKey` | Secreto requerido antes de activar el worker. |
| `Telegram__Webhook__Enabled` | Activa la recepción después del arranque inicial. |
| `Telegram__Webhook__Accounts__{i}__ExternalAccountId`, `Telegram__Webhook__Accounts__{i}__Secret` | Vínculo por cuenta. Cada secreto debe ser distinto y coincidir con el `secret_token` registrado en Telegram. |
| `Telegram__Worker__Enabled` | Activa el worker en la única instancia de la API. |
| `Telegram__Worker__PilotTenants__{i}` | Identificadores UUID de los negocios piloto, con índices desde cero. |
| `Telegram__Worker__Credentials__{i}__TenantId`, `Telegram__Worker__Credentials__{i}__ChannelId`, `Telegram__Worker__Credentials__{i}__ExternalAccountId`, `Telegram__Worker__Credentials__{i}__BotToken` | Vínculos y secretos de salida por canal piloto. |

Usa el catálogo de rutas y [el contrato de autenticación del BFF](../../bot-ia/Api/README.md#autenticación).
Las operaciones de negocio exigen JWT Bearer con tenant seleccionado y rol `owner`. Las
sesiones se verifican en PostgreSQL. La clave global `X-Api-Key` dejó de ser un mecanismo de acceso.

## Registro del webhook y smoke tests

- Llama a `setWebhook` para el bot del piloto, con la URL pública HTTPS
  `/webhooks/telegram/{externalAccountId}`, su `secret_token` y sin descartar actualizaciones.
  Consulta `getWebhookInfo` y comprueba la URL, pendientes y errores. Introduce el token del bot
  mediante el gestor de secretos y evita historiales, trazas HTTP y registros de URLs de la Bot API.
- Comprueba `GET /openapi/v1.json` con `200` y una ruta de negocio sin JWT con `401`.
  Inicia sesión con una cuenta verificada de prueba, selecciona el tenant si corresponde y prueba
  la ruta con JWT como dueño. Una ruta de otro negocio debe responder `403`.
- Comprueba que el registro responde `403`, y que Google y recuperación por correo responden `503`
  mientras las integraciones sigan deshabilitadas, con solicitudes válidas.
- Un POST sin secreto a una cuenta configurada debe responder `401`. Envía un mensaje real solo
  durante el corte autorizado, desde el chat de prueba. Confirma una sola respuesta, recepción sin
  errores y avance de la cola y de la entrega en el tenant correcto. Revisa registros sin copiar
  credenciales, JWT, cabeceras o contenido del webhook.

## Respaldo y reversión

- Antes de migrar, toma un respaldo o snapshot recuperable según la política de Railway y un
  `pg_dump --format=custom --file=...` si procede. Comprueba su inventario con
  `pg_restore --list` y restaura a un destino aislado para verificar datos y ledger.
  Conserva también el inventario de roles y una referencia protegida a las credenciales existentes.
  Un dump de base no incluye los roles del clúster. Protege el archivo como datos del piloto.
- Si el script falla, conserva los servicios detenidos y verifica el ledger y el catálogo. El lote
  debe quedar revertido. Investiga y repite únicamente con evidencia y una copia de respaldo.
- Si falla el corte después de confirmar 013, detén el worker, los escritores y la recepción del
  webhook. Si el problema es solo de la aplicación, usa una revisión comprobada como compatible
  con 013. Para volver a 003, restaura el respaldo previo en un destino separado, verifica roles,
  datos y ledger, y redirige el despliegue anterior solo tras aprobación. Reconcilia el tráfico
  y los cambios posteriores al respaldo antes de conmutar. Arranca el sandbox legado únicamente
  si se aprobó volver a long polling y el webhook ya está retirado.

## Ensayo local

El ensayo requiere PostgreSQL local con `pgvector` y el rol `akryonix_api` ya creado, y un acceso
administrativo de pruebas. Desde un cliente Linux con acceso local a PostgreSQL, configura
`PGHOST` en loopback IPv4, el puerto y las credenciales de la instancia, y ejecuta
`bash infra/railway/tests/rehearse-upgrade.sh`. Usa una base aleatoria, aplica 001–003, inserta
datos sintéticos, comprueba rechazos por discrepancia y bloqueo, verifica la reversión de un fallo
en 008 y realiza el avance 003 → 012, la reversión de un fallo inyectado en 013, el avance 012 → 013 con datos
existentes (RLS, claves foráneas, restricciones, libro de inventario append-only y protección de clasificación),
y la repetición idempotente. El ensayo elimina solo la base que creó.
Construye la imagen desde la raíz con `docker build -f bot-ia/Api/Dockerfile .`.
