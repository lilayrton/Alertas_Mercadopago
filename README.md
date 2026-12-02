# Alertas Mercado Pago (para Kioscos y Comercios)

Aplicación liviana y portable para Windows (**un único archivo `AlertasMP.exe` de ~47 KB**, sin instaladores ni dependencias externas) que recibe tus pagos y transferencias de Mercado Pago y los anuncia con **sonido + voz en español** (ej: *"Transferencia de 2000 pesos"*) mientras corre en segundo plano al lado del reloj de Windows.

---

## Estructura del proyecto

- **`AlertasMP.exe`** — Ejecutable listo para abrir y usar en Windows.
- **`desktop/`** — Código fuente en C# (.NET Framework nativo de Windows):
  - `MainForm.cs`: Interfaz simple, bandeja del sistema (System Tray), historial de pagos y botón de prueba.
  - `SpeechNotifier.cs`: Sonido de aviso + síntesis de voz en español integrada de Windows.
  - `PaymentMonitor.cs`: Motor dual (Modo Directo por polling cada 4s y Modo Servidor por Webhooks en tiempo real vía SSE).
  - `OAuthHelper.cs`: Flujo de conexión en 1 clic abriendo el navegador.
  - `Config.cs`: Guarda configuración en `%APPDATA%\AlertasMP\config.json` y maneja el inicio automático con Windows.
- **`server/`** — Mini-servidor en Node.js (sin dependencias externas) para manejar **OAuth 2.0 ("Conectar con Mercado Pago") + Webhooks instantáneos**.
- **`build.ps1`** — Script para recompilar `AlertasMP.exe` en segundos.

---

## Paso 1: Probar hoy mismo (sin servidor)

1. Hacé doble clic en **`AlertasMP.exe`**.
2. En la pestaña **Alertas en vivo**, tocá **"Probar alerta ($2.000)"** para escuchar el sonido, la voz y ver la notificación de Windows.
3. Para conectarla a tu propia cuenta de Mercado Pago ahora mismo:
   - Entrá a [mercadopago.com.ar/developers/panel](https://www.mercadopago.com.ar/developers/panel).
   - Creá una aplicación y copiá tu **Access Token de Producción** (`APP_USR-...`).
   - En la app, abrí la pestaña **Conectar Mercado Pago**, pegá el token en **Opción 2 (Modo Directo)** y tocá **Guardar y Conectar**.
   - ¡Listo! Cerrando la ventana con la `X`, la app queda activa en segundo plano (ícono azul `$` al lado del reloj).

---

## Paso 2: Preparar el `.exe` para repartir a clientes (Conexión en 1 clic + Tiempo real)

Cuando quieras entregarle `AlertasMP.exe` a un kiosco para que solo haga clic en **"Conectar con Mercado Pago"** sin tocar nunca paneles de desarrollador:

### 1. Subir el mini-servidor (`server/`)
Subí la carpeta `server/` a cualquier hosting Node.js gratuito o económico (por ejemplo **Render**, **Railway** o **Fly.io**).
- Comando de inicio: `node server.js`
- Variables de entorno (ver `server/.env.example`):
  - `PUBLIC_URL`: la URL HTTPS que te dio el hosting (ej. `https://alertas-mp.onrender.com`)
  - `MP_CLIENT_ID`: tu Client ID de Mercado Pago Developers
  - `MP_CLIENT_SECRET`: tu Client Secret de Mercado Pago Developers

### 2. Configurar tu aplicación en Mercado Pago Developers
En [mercadopago.com.ar/developers/panel](https://www.mercadopago.com.ar/developers/panel) dentro de tu aplicación:
1. **Redirect URI (OAuth):** agregá `https://tu-servidor.onrender.com/auth/callback`
2. **Webhooks (Producción):** configurá la URL `https://tu-servidor.onrender.com/webhook/mercadopago` y marcá el evento **Pagos (`payment`)**.

### 3. Compilar el `.exe` con la URL de tu servidor
1. Abrí `desktop/Config.cs` y cambiá `DefaultServerUrl` por la URL de tu servidor:
   ```csharp
   public const string DefaultServerUrl = "https://tu-servidor.onrender.com";
   ```
2. Ejecutá en PowerShell:
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\build.ps1
   ```
3. ¡Listo! Ahora podés pasarle **`AlertasMP.exe`** a cualquier kiosco: lo abre, toca **"Conectar con Mercado Pago"**, inicia sesión, autoriza y ya empieza a escuchar transferencias en tiempo real.
