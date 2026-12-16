# Despliegue de pruebas en Railway

Entorno **de pruebas** para que el bot funcione sin depender de una computadora encendida.
No es producción: usa los seeds de desarrollo (Sandbox Ventas) y la autenticación provisional
`X-Api-Key`.

```text
Railway (un proyecto, 3 servicios)
├── pgvector          PostgreSQL 18 + pgvector (plantilla de Railway, con volumen)
├── Api               bot-ia/Api              → dominio público https://….up.railway.app
└── Sandbox.Telegram  bot-ia/Sandbox.Telegram → sin dominio; escucha Telegram (long polling)
```

El Sandbox habla con la Api y con la base por la **red privada** de Railway
(`*.railway.internal`); solo la Api queda expuesta a internet.

> ⚠️ **Un token de bot = un solo Sandbox encendido.** Si `@akryonix_bot` corre en Railway, apaga
> el Sandbox local o crea otro bot en BotFather para tus pruebas locales (ej. `@akryonix_dev_bot`).
> Dos Sandbox con el mismo token se roban los mensajes entre sí.

Pega los comandos de PowerShell **de uno en uno**, desde la raíz del repo
(`C:\Users\USER\source\akryonix`).

---

## Paso 1 — Crear el proyecto y la base

1. Entra a https://railway.com con tu cuenta de GitHub y crea un proyecto vacío
   (**New Project → Empty Project**). Nómbralo `akryonix-pruebas`.
2. En el proyecto: **Create → Template**, busca **pgvector** y elige la plantilla con la imagen
   `pgvector/pgvector:pg18` (por ejemplo, la de *Brody's Projects*). Despliégala.
   Deja el nombre del servicio como **`pgvector`**: las variables de los pasos siguientes lo usan.
3. Abre el servicio `pgvector` → pestaña **Variables** y ubica:
   - `DATABASE_PUBLIC_URL`: la URL para conectarte **desde tu computadora** (paso 2).
   - `PGDATABASE` (o el nombre al final de `DATABASE_URL`, normalmente `railway`).

   Si no hay `DATABASE_PUBLIC_URL`, ve a **Settings → Networking → TCP Proxy**, actívalo en el
   puerto `5432` y vuelve a mirar las variables.

## Paso 2 — Cargar las migraciones, los seeds y el usuario de la aplicación

Elige una contraseña larga para el usuario `akryonix_api` (la usará la Api; guárdala en tu gestor
de contraseñas, no en el repo). Con **Docker Desktop abierto**, ejecuta (reemplaza lo que está en
MAYÚSCULAS; la URL va completa, entre comillas):

```powershell
docker run --rm -v "${PWD}\database:/akryonix/database:ro" -v "${PWD}\infra\railway:/akryonix/railway:ro" -e DATABASE_URL="URL-DE-DATABASE_PUBLIC_URL" -e AKRYONIX_API_PASSWORD="CLAVE-PARA-AKRYONIX_API" pgvector/pgvector:pg18 bash /akryonix/railway/init-db.sh
```

Debe terminar con `==> Base de Akryonix en Railway lista`. El script lleva la cuenta de lo que ya
aplicó (tabla `akryonix_applied_sql`): cuando llegue una migración nueva (`004…`) se vuelve a
correr el mismo comando y solo aplica lo nuevo.

## Paso 3 — Servicio de la Api

1. En el proyecto: **Create → GitHub Repo → Akryonix/akryonix**. Renombra el servicio a **`Api`**.
2. **Settings** del servicio:
   - **Source → Branch:** `main` (o la rama que quieras probar).
   - **Config-as-code → Railway Config File:** `/bot-ia/Api/railway.json`
     (ahí están el Dockerfile, las rutas que disparan el despliegue y el healthcheck).
   - **Root Directory:** vacío (la raíz del repo).
3. **Variables** (botón *Raw Editor*; reemplaza lo que está en MAYÚSCULAS):

   ```text
   PORT=8080
   ConnectionStrings__Akryonix=Host=${{pgvector.RAILWAY_PRIVATE_DOMAIN}};Port=5432;Database=${{pgvector.PGDATABASE}};Username=akryonix_api;Password=CLAVE-PARA-AKRYONIX_API
   Api__ApiKey=CLAVE-API-DE-RAILWAY
   Gemini__ApiKey=TU-CLAVE-DE-GEMINI
   Cors__AllowedOrigins=http://localhost:3000
   ```

   - `Api__ApiKey`: inventa una **distinta** de la local y compártela con Manuel por un canal
     privado; es la que el panel envía en `X-Api-Key`.
   - `Cors__AllowedOrigins`: cuando el panel esté en Vercel, agrega su URL separada por coma
     (ej. `http://localhost:3000,https://akryonix.vercel.app`).
   - Si `PGDATABASE` no existe en `pgvector`, escribe el nombre de la base directamente
     (ej. `Database=railway`).
4. **Settings → Networking → Generate Domain** (puerto `8080`). Railway te da una URL como
   `https://api-production-xxxx.up.railway.app`.
5. Comprueba: abre `https://TU-DOMINIO/openapi/v1.json` en el navegador; debe salir un JSON grande.

## Paso 4 — Servicio del Sandbox de Telegram

1. **Create → GitHub Repo → Akryonix/akryonix** otra vez. Renombra el servicio a
   **`Sandbox.Telegram`**. **No** le generes dominio: no recibe tráfico.
2. **Settings → Config-as-code → Railway Config File:** `/bot-ia/Sandbox.Telegram/railway.json`
   (misma rama que la Api).
3. **Variables** (las tres últimas copian las de la Api, así no se repiten las claves):

   ```text
   Telegram__BotToken=TOKEN-DE-AKRYONIX_BOT
   Telegram__AdminUserIds=8544047763,ID-DE-MANUEL
   Gemini__ApiKey=TU-CLAVE-DE-GEMINI
   Api__BaseUrl=http://${{Api.RAILWAY_PRIVATE_DOMAIN}}:8080
   Api__ApiKey=${{Api.Api__ApiKey}}
   ConnectionStrings__Akryonix=${{Api.ConnectionStrings__Akryonix}}
   ```

4. **Antes de desplegar, apaga tu Sandbox local** si usa el mismo token (Ctrl + C).
5. En **Deployments → View Logs** debe aparecer
   `Webhook eliminado. Sandbox de Telegram escuchando por long polling.`

## Paso 5 — Probar

- **Telegram:** abre https://t.me/akryonix_bot y sigue las pruebas de la guía rápida (sección 5).
  Manuel puede probar desde su celular al mismo tiempo; para configurar (`/admin`) su id debe
  estar en `Telegram__AdminUserIds`.
- **Api desde PowerShell:**

  ```powershell
  $h = @{ "X-Api-Key" = "CLAVE-API-DE-RAILWAY" }
  ```
  ```powershell
  $t = "https://TU-DOMINIO/api/tenants/00000000-0000-4000-a100-000000000001"
  ```
  ```powershell
  Invoke-RestMethod "$t/bots" -Headers $h
  ```

- **Base de datos con pgAdmin:** registra un servidor con el host, puerto, usuario y contraseña de
  `DATABASE_PUBLIC_URL` (formato `postgresql://USUARIO:CLAVE@HOST:PUERTO/BASE`). Ese usuario es
  el administrador, así que ve todos los tenants.

## Cómo se actualiza

- Cada `push` (o merge) a la rama configurada **vuelve a desplegar** solo los servicios cuyos
  archivos cambiaron (`watchPatterns` en los `railway.json`).
- Si llega una migración nueva, repite el **paso 2** antes (o justo después) del despliegue.
- Para apagar el bot sin borrar la configuración: en el despliegue activo del servicio,
  **⋯ → Remove**. Se vuelve a encender con **Deploy** (o con el siguiente push).

## Problemas comunes

| Síntoma | Causa y solución |
| :--- | :--- |
| El build falla en `dotnet restore` | Revisa que el *Railway Config File* apunte al `railway.json` correcto y que *Root Directory* esté vacío |
| La Api no pasa el healthcheck | Falta `PORT=8080` o una variable obligatoria; mira **View Logs** |
| `Configure ConnectionStrings:Akryonix…` | Falta `ConnectionStrings__Akryonix` (dos guiones bajos) |
| `password authentication failed for user "akryonix_api"` | La contraseña de la variable no es la del paso 2; repite el paso 2 con la misma |
| `relation "bot_configs" does not exist` | No se corrió el paso 2 |
| El bot no responde en Telegram | ¿Otro Sandbox con el mismo token encendido? ¿Logs del Sandbox con error? |
| El Sandbox no llega a la Api (`Connection refused`) | `Api__BaseUrl` debe usar `RAILWAY_PRIVATE_DOMAIN` y el puerto `8080`, y el servicio debe llamarse `Api` |
| El panel en Vercel da error de CORS | Falta su URL en `Cors__AllowedOrigins` |
