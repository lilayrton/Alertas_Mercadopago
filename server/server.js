'use strict';

const http = require('http');
const fs = require('fs');
const path = require('path');
const crypto = require('crypto');
const { ClientStore, normalizeLicense, isSubscriptionValid } = require('./db');

// Cargar .env local si existe (sin dependencias externas)
loadDotEnv(path.join(__dirname, '.env'));

const PORT = Number(process.env.PORT || 3000);
const PUBLIC_URL = (process.env.PUBLIC_URL || `http://localhost:${PORT}`).replace(/\/+$/, '');
const MP_CLIENT_ID = process.env.MP_CLIENT_ID || '';
const MP_CLIENT_SECRET = process.env.MP_CLIENT_SECRET || '';
const ADMIN_PASSWORD = process.env.ADMIN_PASSWORD || '';

const store = new ClientStore();

// Estado en memoria de conexiones activas
const pendingStates = new Map(); // state -> { localPort, clientId, createdAt }
const sseClients = new Map();        // clientId -> Set<{ res, mpUserId, connectedAt }>
const clientSessionStart = new Map(); // clientId -> { startedAt, lastDisconnectedAt }
const clientCache = new Map();       // clientId -> { client, fetchedAt }
const licenseCache = new Map();      // normalizedLicenseKey -> { client, fetchedAt }
const recentPaymentIds = new Set();
const recentSentByChannel = new Map(); // clientId -> Array<{ amount, source, at }> deduplicacion bidireccional Push <-> Poll
const seededUsers = new Set();
const pollingUsers = new Set();

const server = http.createServer(async (req, res) => {
  try {
    const url = new URL(req.url, `http://${req.headers.host || 'localhost'}`);

    if (req.method === 'GET' && url.pathname === '/health') {
      const all = await store.listClients().catch(() => []);
      return sendJson(res, 200, {
        ok: true,
        db: store.mode,
        clients: all.length,
        connectedStreams: countStreams()
      });
    }

    // Pagina publica de descarga para clientes
    if (req.method === 'GET' && (url.pathname === '/' || url.pathname === '/descargar' || url.pathname === '/descargar/')) {
      const html = fs.readFileSync(path.join(__dirname, 'download.html'), 'utf8');
      res.writeHead(200, { 'Content-Type': 'text/html; charset=utf-8' });
      return res.end(html);
    }

    // Consulta de ultima version disponible para auto-actualizacion de AlertasMP.exe
    if (req.method === 'GET' && url.pathname === '/api/version') {
      let info = { version: '1.0.0', notes: '' };
      try {
        info = JSON.parse(fs.readFileSync(path.join(__dirname, 'version.json'), 'utf8'));
      } catch { /* fallback */ }
      return sendJson(res, 200, {
        version: String(info.version || '1.0.0'),
        notes: String(info.notes || ''),
        downloadUrl: `${PUBLIC_URL}/download/AlertasMP.exe`
      });
    }

    // Descarga directa del ejecutable AlertasMP.exe
    if (req.method === 'GET' && url.pathname === '/download/AlertasMP.exe') {
      const exePath = path.join(__dirname, 'downloads', 'AlertasMP.exe');
      if (!fs.existsSync(exePath)) {
        return sendHtml(res, 404, 'El archivo AlertasMP.exe todavía no fue publicado en el servidor.');
      }
      const stat = fs.statSync(exePath);
      res.writeHead(200, {
        'Content-Type': 'application/octet-stream',
        'Content-Disposition': 'attachment; filename="AlertasMP.exe"',
        'Content-Length': stat.size,
        'Cache-Control': 'no-cache'
      });
      return fs.createReadStream(exePath).pipe(res);
    }

    // Panel Admin HTML
    if (req.method === 'GET' && (url.pathname === '/admin' || url.pathname === '/admin/')) {
      const html = fs.readFileSync(path.join(__dirname, 'admin.html'), 'utf8');
      res.writeHead(200, { 'Content-Type': 'text/html; charset=utf-8' });
      return res.end(html);
    }

    // API Admin
    if (url.pathname.startsWith('/api/admin/')) {
      return await handleAdminApi(url, req, res);
    }

    // Verificacion de licencia desde la app de escritorio
    if (req.method === 'POST' && url.pathname === '/api/license/verify') {
      return await handleLicenseVerify(req, res);
    }

    // Puente instantaneo desde notificaciones push Android (MacroDroid / app puente)
    if (req.method === 'POST' && url.pathname === '/api/push-alert') {
      return await handleAndroidPushAlert(url, req, res);
    }

    // Validacion rapida de clave y keep-alive TLS para la app Android Puente
    if (req.method === 'GET' && url.pathname === '/api/push-ping') {
      return await handleAndroidPushPing(url, req, res);
    }

    // Pagina movil para que el dueño vincule Mercado Pago desde su celular sin tocar la PC del kiosco
    if (req.method === 'GET' && url.pathname.startsWith('/vincular/')) {
      return await handleMobileLinkPage(url, res);
    }

    // OAuth Mercado Pago (requiere clave de licencia valida)
    if (req.method === 'GET' && url.pathname === '/auth/login') {
      return await handleAuthLogin(url, res);
    }

    if (req.method === 'GET' && url.pathname === '/auth/callback') {
      return await handleAuthCallback(url, res);
    }

    // Stream en tiempo real para la PC del kiosco
    if (req.method === 'GET' && url.pathname === '/events') {
      return await handleSseEvents(url, req, res);
    }

    // Webhook de Mercado Pago
    if (req.method === 'POST' && url.pathname === '/webhook/mercadopago') {
      return await handleMercadoPagoWebhook(url, req, res);
    }

    sendJson(res, 404, { error: 'Not found' });
  } catch (err) {
    console.error('[Error]', err);
    if (!res.headersSent) {
      sendJson(res, 500, { error: 'Internal server error' });
    }
  }
});

// Keepalive SSE cada 25 segundos
setInterval(() => {
  for (const entries of sseClients.values()) {
    for (const entry of entries) {
      try {
        entry.res.write(': ping\n\n');
      } catch {
        entries.delete(entry);
      }
    }
  }
}, 25000);

// Respaldo hibrido cada 3 segundos para cuentas conectadas + chequeo de vencimiento
setInterval(async () => {
  for (const [clientId, entries] of sseClients.entries()) {
    if (!entries || entries.size === 0) continue;
    if (pollingUsers.has(clientId)) continue;

    pollingUsers.add(clientId);
    pollClientById(clientId)
      .catch((err) => console.error(`[Poll] Error clientId=${clientId}:`, err.message))
      .finally(() => pollingUsers.delete(clientId));
  }
}, 3000);

async function handleAdminApi(url, req, res) {
  if (!ADMIN_PASSWORD) {
    return sendJson(res, 500, { error: 'Falta configurar ADMIN_PASSWORD en las variables de entorno del servidor.' });
  }
  const provided = String(req.headers['x-admin-password'] || '');
  if (!safeEqual(provided, ADMIN_PASSWORD)) {
    return sendJson(res, 401, { error: 'Contraseña incorrecta.' });
  }

  // GET /api/admin/clients
  if (req.method === 'GET' && url.pathname === '/api/admin/clients') {
    const clients = await store.listClients();
    const enriched = clients.map((c) => ({
      id: c.id,
      name: c.name,
      notes: c.notes,
      license_key: c.license_key,
      status: c.status,
      expires_at: c.expires_at,
      device_id: c.device_id || '',
      device_name: c.device_name || '',
      mp_user_id: c.mp_user_id,
      mp_account_label: c.mp_account_label,
      created_at: c.created_at,
      online: Boolean(sseClients.get(c.id) && sseClients.get(c.id).size > 0)
    }));
    return sendJson(res, 200, { dbMode: store.mode, clients: enriched });
  }

  // POST /api/admin/clients
  if (req.method === 'POST' && url.pathname === '/api/admin/clients') {
    const body = await readJson(req);
    if (!body.name || !String(body.name).trim()) {
      return sendJson(res, 400, { error: 'El nombre es obligatorio.' });
    }
    const client = await store.createClient({
      name: body.name,
      notes: body.notes || '',
      days: body.days !== undefined ? Number(body.days) : 30
    });
    return sendJson(res, 201, { client });
  }

  // Rutas con :id
  const match = url.pathname.match(/^\/api\/admin\/clients\/([^/]+)(?:\/(extend|toggle|unlink|reset-device))?$/);
  if (!match) {
    return sendJson(res, 404, { error: 'Ruta admin no encontrada' });
  }

  const clientId = decodeURIComponent(match[1]);
  const action = match[2] || '';

  if (req.method === 'DELETE' && !action) {
    invalidateClientCache(clientId);
    disconnectClient(clientId, 'Tu licencia fue eliminada por el administrador.');
    await store.deleteClient(clientId);
    return sendJson(res, 200, { ok: true });
  }

  const client = await store.getById(clientId);
  if (!client) {
    return sendJson(res, 404, { error: 'Cliente no encontrado' });
  }

  if (req.method === 'POST' && action === 'extend') {
    const body = await readJson(req);
    const days = Number(body.days || 30);
    const baseTime = client.expires_at && Date.parse(client.expires_at) > Date.now()
      ? Date.parse(client.expires_at)
      : Date.now();
    const newExpires = new Date(baseTime + days * 86400000).toISOString();
    const updated = await store.updateClient(clientId, {
      status: 'active',
      expires_at: newExpires
    });
    invalidateClientCache(clientId, updated && updated.license_key);
    return sendJson(res, 200, { client: updated });
  }

  if (req.method === 'POST' && action === 'toggle') {
    const nextStatus = client.status === 'active' ? 'paused' : 'active';
    const updated = await store.updateClient(clientId, { status: nextStatus });
    invalidateClientCache(clientId, updated && updated.license_key);
    if (nextStatus !== 'active') {
      disconnectClient(clientId, 'Suscripción pausada por el administrador.');
    }
    return sendJson(res, 200, { client: updated });
  }

  if (req.method === 'POST' && action === 'unlink') {
    invalidateClientCache(clientId, client.license_key);
    disconnectClient(clientId, 'Se desvinculó la cuenta de Mercado Pago. Volvé a conectarla.');
    const updated = await store.updateClient(clientId, {
      session_token: null,
      mp_user_id: null,
      mp_account_label: '',
      mp_access_token: '',
      mp_refresh_token: '',
      mp_token_expires_at: 0
    });
    return sendJson(res, 200, { client: updated });
  }

  if (req.method === 'POST' && action === 'reset-device') {
    invalidateClientCache(clientId, client.license_key);
    disconnectClient(clientId, 'Se liberó la PC desde administración. Validá tu clave nuevamente.');
    const updated = await store.updateClient(clientId, {
      device_id: '',
      device_name: ''
    });
    return sendJson(res, 200, { client: updated });
  }

  return sendJson(res, 405, { error: 'Method not allowed' });
}

async function handleLicenseVerify(req, res) {
  const body = await readJson(req);
  const key = normalizeLicense(body.licenseKey);
  const deviceId = String(body.deviceId || '').trim();
  const deviceName = String(body.deviceName || '').trim().slice(0, 60);

  if (!key) {
    return sendJson(res, 400, { ok: false, error: 'Ingresá tu clave de acceso.' });
  }

  const client = await store.getByLicenseKey(key);
  if (!client) {
    return sendJson(res, 404, { ok: false, error: 'Clave de acceso no válida.' });
  }

  const check = isSubscriptionValid(client);
  if (!check.valid) {
    return sendJson(res, 403, { ok: false, error: check.reason });
  }

  // Candado por PC: 1 clave = 1 computadora
  if (deviceId) {
    if (client.device_id && client.device_id !== deviceId) {
      const boundLabel = client.device_name ? ` (${client.device_name})` : '';
      return sendJson(res, 403, {
        ok: false,
        error: `Esta clave ya está activada en otra computadora${boundLabel}. Contactá al soporte si cambiaste de PC.`
      });
    }
    if (!client.device_id) {
      await store.updateClient(client.id, {
        device_id: deviceId,
        device_name: deviceName || 'PC Windows'
      });
      clientCache.delete(client.id);
    }
  }

  return sendJson(res, 200, {
    ok: true,
    clientName: client.name,
    licenseKey: client.license_key,
    expiresAt: client.expires_at,
    sessionToken: client.session_token || '',
    accountLabel: client.mp_account_label || ''
  });
}

async function handleMobileLinkPage(url, res) {
  const rawKey = decodeURIComponent(url.pathname.slice('/vincular/'.length).replace(/\/+$/, ''));
  const licenseKey = normalizeLicense(rawKey);
  const client = await store.getByLicenseKey(licenseKey);
  const check = isSubscriptionValid(client);

  if (!check.valid) {
    return sendMobileHtml(
      res,
      403,
      'No se puede vincular',
      check.reason,
      '#dc2626',
      ''
    );
  }

  // Salto directo a la autorizacion oficial de Mercado Pago (sin pantalla intermedia)
  const authHref = `/auth/login?license=${encodeURIComponent(client.license_key)}&remote=1`;
  res.writeHead(302, { Location: authHref });
  res.end();
}

async function handleAuthLogin(url, res) {
  if (!MP_CLIENT_ID || !MP_CLIENT_SECRET) {
    return sendHtml(res, 500, 'Falta configurar MP_CLIENT_ID y MP_CLIENT_SECRET en el servidor.');
  }

  const isRemote = url.searchParams.get('remote') === '1';
  const localPort = Number(url.searchParams.get('local_port') || 0);
  const licenseKey = normalizeLicense(url.searchParams.get('license'));
  const deviceId = String(url.searchParams.get('device') || '').trim();

  if (!isRemote && (!localPort || localPort < 1024 || localPort > 65535)) {
    return sendHtml(res, 400, 'Parámetro local_port inválido.');
  }

  if (!licenseKey) {
    return sendHtml(res, 400, 'Falta la clave de acceso. Ingresá tu clave en la aplicación primero.');
  }

  const client = await store.getByLicenseKey(licenseKey);
  const check = isSubscriptionValid(client);
  if (!check.valid) {
    if (isRemote) {
      return sendMobileHtml(res, 403, 'Licencia inactiva', check.reason, '#dc2626', '');
    }
    const localCallback = new URL(`http://127.0.0.1:${localPort}/`);
    localCallback.searchParams.set('error', check.reason);
    res.writeHead(302, { Location: localCallback.toString() });
    return res.end();
  }

  if (!isRemote && deviceId && client.device_id && client.device_id !== deviceId) {
    const localCallback = new URL(`http://127.0.0.1:${localPort}/`);
    localCallback.searchParams.set('error', 'Esta clave pertenece a otra computadora.');
    res.writeHead(302, { Location: localCallback.toString() });
    return res.end();
  }

  const state = crypto.randomBytes(16).toString('hex');
  pendingStates.set(state, { localPort: isRemote ? 0 : localPort, remote: isRemote, clientId: client.id, deviceId, createdAt: Date.now() });

  const cutoff = Date.now() - 20 * 60 * 1000;
  for (const [k, v] of pendingStates.entries()) {
    if (v.createdAt < cutoff) pendingStates.delete(k);
  }

  const redirectUri = `${PUBLIC_URL}/auth/callback`;
  const authUrl = new URL('https://auth.mercadopago.com.ar/authorization');
  authUrl.searchParams.set('client_id', MP_CLIENT_ID);
  authUrl.searchParams.set('response_type', 'code');
  authUrl.searchParams.set('platform_id', 'mp');
  authUrl.searchParams.set('state', state);
  authUrl.searchParams.set('redirect_uri', redirectUri);

  res.writeHead(302, { Location: authUrl.toString() });
  res.end();
}

async function handleAuthCallback(url, res) {
  const code = url.searchParams.get('code');
  const state = url.searchParams.get('state');
  const error = url.searchParams.get('error');

  const pending = state ? pendingStates.get(state) : null;
  if (state) pendingStates.delete(state);

  if (!pending) {
    return sendMobileHtml(res, 400, 'Sesión expirada', 'El enlace de autorización venció. Volvé a intentarlo.', '#dc2626', '');
  }

  const localCallback = pending.remote ? null : new URL(`http://127.0.0.1:${pending.localPort}/`);

  if (error || !code) {
    if (pending.remote) {
      return sendMobileHtml(res, 400, 'Autorización cancelada', error || 'No se completó la autorización en Mercado Pago.', '#dc2626', '');
    }
    localCallback.searchParams.set('error', error || 'Autorización cancelada');
    res.writeHead(302, { Location: localCallback.toString() });
    return res.end();
  }

  try {
    const client = await store.getById(pending.clientId);
    const check = isSubscriptionValid(client);
    if (!check.valid) {
      throw new Error(check.reason);
    }

    const tokenResp = await fetch('https://api.mercadopago.com/oauth/token', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', Accept: 'application/json' },
      body: JSON.stringify({
        client_id: MP_CLIENT_ID,
        client_secret: MP_CLIENT_SECRET,
        grant_type: 'authorization_code',
        code,
        redirect_uri: `${PUBLIC_URL}/auth/callback`
      })
    });

    const tokenData = await tokenResp.json();
    if (!tokenResp.ok || !tokenData.access_token) {
      throw new Error(tokenData.message || 'No se pudo obtener el token de Mercado Pago');
    }

    const mpUserId = String(tokenData.user_id || '');
    // Candado por cuenta de Mercado Pago: no permitir vincular otra cuenta distinta sin que el admin desvincule
    if (client.mp_user_id && String(client.mp_user_id) !== mpUserId) {
      throw new Error('Esta licencia ya está vinculada a otra cuenta de Mercado Pago. Pedile al soporte que la desvincule.');
    }

    let accountLabel = mpUserId ? `Cuenta #${mpUserId}` : 'Mercado Pago';

    try {
      const meResp = await fetch('https://api.mercadopago.com/users/me', {
        headers: { Authorization: `Bearer ${tokenData.access_token}` }
      });
      if (meResp.ok) {
        const me = await meResp.json();
        accountLabel = me.nickname || me.email || `${me.first_name || ''} ${me.last_name || ''}`.trim() || accountLabel;
      }
    } catch {
      // No es critico si falla /users/me
    }

    const sessionToken = client.session_token || crypto.randomBytes(24).toString('hex');
    await store.updateClient(client.id, {
      session_token: sessionToken,
      mp_user_id: mpUserId,
      mp_account_label: accountLabel,
      mp_access_token: tokenData.access_token,
      mp_refresh_token: tokenData.refresh_token || '',
      mp_token_expires_at: Date.now() + Number(tokenData.expires_in || 15552000) * 1000
    });

    seededUsers.delete(client.id);
    invalidateClientCache(client.id, client.license_key);

    if (pending.remote) {
      return sendMobileHtml(
        res,
        200,
        '¡Cuenta vinculada correctamente!',
        `Tu cuenta de Mercado Pago (<b>${escapeHtml(accountLabel)}</b>) quedó conectada a <b>${escapeHtml(client.name)}</b>.`,
        '#059669',
        '<p style="margin-top:16px;font-size:13.5px;color:#475569;">Ya podés cerrar esta página. La computadora del negocio comenzará a recibir alertas automáticamente sin que dejes tu cuenta abierta ahí.</p>'
      );
    }

    localCallback.searchParams.set('session', sessionToken);
    localCallback.searchParams.set('account', accountLabel);
    localCallback.searchParams.set('client', client.name);
    res.writeHead(302, { Location: localCallback.toString() });
    res.end();
  } catch (err) {
    if (pending.remote) {
      return sendMobileHtml(res, 400, 'No se pudo vincular', escapeHtml(err.message || 'Error al intercambiar token'), '#dc2626', '');
    }
    localCallback.searchParams.set('error', err.message || 'Error al intercambiar token');
    res.writeHead(302, { Location: localCallback.toString() });
    res.end();
  }
}

async function handleSseEvents(url, req, res) {
  const sessionToken = url.searchParams.get('session') || '';
  const deviceId = String(url.searchParams.get('device') || '').trim();
  const client = await store.getBySessionToken(sessionToken);

  if (!client || !client.mp_access_token) {
    return sendJson(res, 401, { error: 'Sesión inválida o cuenta no vinculada.' });
  }

  const check = isSubscriptionValid(client);
  if (!check.valid) {
    return sendJson(res, 403, { error: check.reason });
  }

  // Bloquear si intentan copiar config.json a otra computadora
  if (client.device_id && deviceId && client.device_id !== deviceId) {
    return sendJson(res, 403, { error: 'Esta licencia pertenece a otra computadora.' });
  }

  // Solo 1 conexion simultanea por licencia: cerrar conexiones anteriores si hubiera
  const existing = sseClients.get(client.id);
  if (existing && existing.size > 0) {
    for (const old of existing) {
      try { old.res.end(); } catch { /* ignore */ }
    }
    existing.clear();
  }

  res.writeHead(200, {
    'Content-Type': 'text/event-stream',
    'Cache-Control': 'no-cache',
    Connection: 'keep-alive',
    'X-Accel-Buffering': 'no'
  });

  res.write(`event: connected\ndata: ${JSON.stringify({ account: client.mp_account_label, clientName: client.name })}\n\n`);

  const now = Date.now();
  const prevSession = clientSessionStart.get(client.id);
  if (!prevSession || (prevSession.lastDisconnectedAt && now - prevSession.lastDisconnectedAt > 5 * 60 * 1000)) {
    clientSessionStart.set(client.id, { startedAt: now, lastDisconnectedAt: 0 });
  } else {
    prevSession.lastDisconnectedAt = 0;
  }

  const entry = { res, mpUserId: String(client.mp_user_id || ''), connectedAt: now };
  if (!sseClients.has(client.id)) {
    sseClients.set(client.id, new Set());
  }
  sseClients.get(client.id).add(entry);

  console.log(`[SSE] Conectado: ${client.name} (${client.mp_account_label}, mp_user_id=${client.mp_user_id})`);

  if (!seededUsers.has(client.id) && !pollingUsers.has(client.id)) {
    pollingUsers.add(client.id);
    pollClientById(client.id)
      .catch((err) => console.error(`[Poll-Init] Error clientId=${client.id}:`, err.message))
      .finally(() => pollingUsers.delete(client.id));
  }

  req.on('close', () => {
    const set = sseClients.get(client.id);
    if (set) {
      set.delete(entry);
      if (set.size === 0) {
        sseClients.delete(client.id);
        const sess = clientSessionStart.get(client.id);
        if (sess) sess.lastDisconnectedAt = Date.now();
      }
    }
    console.log(`[SSE] Desconectado: ${client.name}`);
  });
}

async function handleMercadoPagoWebhook(url, req, res) {
  const rawBody = await readBody(req);
  let body = {};
  try {
    body = rawBody ? JSON.parse(rawBody) : {};
  } catch {
    body = {};
  }

  sendJson(res, 200, { received: true });
  console.log(`[Webhook RAW] query=${url.search} body=${rawBody.slice(0, 300)}`);

  const topic = body.type || body.topic || url.searchParams.get('type') || url.searchParams.get('topic');
  const paymentId = String(
    (body.data && body.data.id) ||
    url.searchParams.get('data.id') ||
    url.searchParams.get('id') ||
    ''
  );
  const mpUserId = String(body.user_id || '');

  if (topic !== 'payment' || !paymentId || !mpUserId) {
    return;
  }

  const matchedClients = await store.getByMpUserId(mpUserId);
  for (const client of matchedClients) {
    const check = isSubscriptionValid(client);
    if (!check.valid || !client.mp_access_token) continue;

    try {
      const accessToken = await getValidAccessToken(client);
      const payResp = await fetch(`https://api.mercadopago.com/v1/payments/${encodeURIComponent(paymentId)}`, {
        headers: { Authorization: `Bearer ${accessToken}` }
      });
      if (!payResp.ok) continue;

      const payment = await payResp.json();
      emitIfIncomingApproved(client, payment, 'Webhook');
    } catch (err) {
      console.error(`[Webhook] Error procesando pago ${paymentId}:`, err.message);
    }
  }
}

async function pollClientById(clientId) {
  let cached = clientCache.get(clientId);
  let client = cached && (Date.now() - cached.fetchedAt < 30000) ? cached.client : null;
  if (!client) {
    client = await store.getById(clientId);
    if (client) {
      const nowMs = Date.now();
      clientCache.set(clientId, { client, fetchedAt: nowMs });
      if (client.license_key) {
        licenseCache.set(normalizeLicense(client.license_key), { client, fetchedAt: nowMs });
      }
    }
  }

  if (!client || !client.mp_access_token) {
    clientCache.delete(clientId);
    disconnectClient(clientId, 'Cuenta desvinculada.');
    return;
  }

  const check = isSubscriptionValid(client);
  if (!check.valid) {
    clientCache.delete(clientId);
    disconnectClient(clientId, check.reason);
    return;
  }

  const accessToken = await getValidAccessToken(client);
  const searchUrl = 'https://api.mercadopago.com/v1/payments/search?sort=date_created&criteria=desc&status=approved&range=date_created&begin_date=NOW-1HOURS&end_date=NOW&limit=10';

  const resp = await fetch(searchUrl, {
    headers: {
      Authorization: `Bearer ${accessToken}`,
      Accept: 'application/json'
    },
    signal: AbortSignal.timeout(4500)
  });

  if (!resp.ok) {
    const errText = await resp.text().catch(() => '');
    console.error(`[Poll] HTTP ${resp.status} para ${client.name}: ${errText.slice(0, 180)}`);
    return;
  }

  const data = await resp.json();
  const results = Array.isArray(data.results) ? data.results : [];

  if (!seededUsers.has(client.id)) {
    for (const p of results) {
      if (p && p.id) recentPaymentIds.add(`${client.id}:${p.id}`);
    }
    seededUsers.add(client.id);
    console.log(`[Poll] Historial inicial cargado para ${client.name} (${results.length} pagos previos ignorados)`);
    return;
  }

  const reversed = [...results].reverse();
  for (const payment of reversed) {
    emitIfIncomingApproved(client, payment, 'Poll');
  }
}

function emitIfIncomingApproved(client, payment, source) {
  if (!payment || !payment.id || payment.status !== 'approved') return;

  const dedupKey = `${client.id}:${payment.id}`;
  if (recentPaymentIds.has(dedupKey)) return;
  recentPaymentIds.add(dedupKey);
  if (recentPaymentIds.size > 5000) recentPaymentIds.clear();

  // Filtro estricto de antiguedad: nunca anunciar transferencias viejas (> 10 minutos)
  // ni anteriores al momento en que el kiosco abrio la aplicacion.
  const dateStr = payment.date_approved || payment.date_created || '';
  const approvedMs = dateStr ? Date.parse(dateStr) : NaN;
  if (!Number.isNaN(approvedMs)) {
    const ageMs = Date.now() - approvedMs;
    if (ageMs > 10 * 60 * 1000) {
      console.log(`[${source}] Ignorado por antiguo (${Math.round(ageMs / 1000)}s) id=${payment.id} (${client.name})`);
      return;
    }

    const sess = clientSessionStart.get(client.id);
    // Tolerancia de 10 segundos por posibles diferencias de reloj con Mercado Pago
    // No se resetea en microcortes de Render (< 5 min) para no descartar cobros reales.
    if (sess && sess.startedAt && approvedMs < sess.startedAt - 10000) {
      console.log(`[${source}] Ignorado por ser anterior a la conexion id=${payment.id} (${client.name})`);
      return;
    }
  }

  const mpUserId = String(client.mp_user_id || '');
  const collectorId = String(payment.collector_id || (payment.collector && payment.collector.id) || '');

  if (payment.live_mode === false) return;

  // 1. Solo INGRESOS: exigir que la cuenta vinculada sea la cobradora (sin filtrar payerId para permitir INTER_PSP / otros bancos)
  if (!collectorId || collectorId !== mpUserId) {
    console.log(`[${source}] Ignorado saliente/egreso id=${payment.id} (${client.name})`);
    return;
  }

  // 2. Ignorar cobros con terminal fisica Mercado Pago Point (mantener Transferencias y QR)
  const poi = payment.point_of_interaction || {};
  const poiType = String(poi.type || '').toUpperCase();
  const poiSubType = String(poi.sub_type || '').toUpperCase();
  const poiUnit = String((poi.business_info && poi.business_info.unit) || '').toLowerCase();
  if (poiType === 'POINT' || poiSubType.includes('POINT') || poiUnit === 'point') {
    console.log(`[${source}] Ignorado cobro Point id=${payment.id} (${client.name})`);
    return;
  }

  const payer = payment.payer || {};
  const payerName = `${payer.first_name || ''} ${payer.last_name || ''}`.trim() || payer.email || 'Cliente';

  let paymentType = 'Transferencia / Pago';
  if (poiType === 'QR_CODE' || poiUnit === 'qr_code' || poiUnit === 'instore') {
    paymentType = 'Cobro con QR';
  } else if (payment.operation_type === 'account_fund' || payment.operation_type === 'money_transfer' || payment.payment_type_id === 'bank_transfer') {
    paymentType = 'Transferencia';
  } else if (payment.payment_type_id === 'account_money') {
    paymentType = 'Dinero en cuenta / QR';
  }

  const payload = {
    id: String(payment.id),
    amount: Number(payment.transaction_amount || 0),
    payerName,
    paymentType
  };

  if (payload.amount > 0) {
    // Deduplicacion bidireccional: si ya se aviso este mismo monto por el otro canal (Push <-> Poll/Webhook), no repetir
    const delaySec = !Number.isNaN(approvedMs) ? Math.round((Date.now() - approvedMs) / 1000) : -1;
    if (consumeOtherChannelAlert(client.id, payload.amount, source, approvedMs)) {
      console.log(`[${source}] Deduplicado (ya avisado por otro canal, delay=${delaySec}s) $${payload.amount} id=${payment.id} (${client.name})`);
      return;
    }
    recordSentAlert(client.id, payload.amount, source, approvedMs);
    pushEventToClient(client.id, 'payment', payload);
    console.log(`[${source}] Alerta $${payload.amount} (delay=${delaySec}s) enviada a ${client.name} (${client.mp_account_label})`);
  }
}

async function getClientByLicenseCached(normalizedKey) {
  const cached = licenseCache.get(normalizedKey);
  if (cached && Date.now() - cached.fetchedAt < 60000) {
    return { client: cached.client, fromCache: true };
  }
  const client = await store.getByLicenseKey(normalizedKey);
  if (client) {
    const nowMs = Date.now();
    licenseCache.set(normalizedKey, { client, fetchedAt: nowMs });
    clientCache.set(client.id, { client, fetchedAt: nowMs });
  }
  return { client, fromCache: false };
}

function invalidateClientCache(clientId, licenseKey) {
  if (clientId) clientCache.delete(clientId);
  if (licenseKey) licenseCache.delete(normalizeLicense(licenseKey));
  if (clientId) {
    for (const [k, v] of licenseCache.entries()) {
      if (v && v.client && v.client.id === clientId) {
        licenseCache.delete(k);
      }
    }
  }
}

async function handleAndroidPushPing(url, req, res) {
  const rawKey = url.searchParams.get('license') || req.headers['x-license-key'] || '';
  const key = normalizeLicense(rawKey);
  if (!key) {
    return sendJson(res, 200, { ok: true, ts: Date.now() });
  }
  const { client } = await getClientByLicenseCached(key);
  const check = isSubscriptionValid(client);
  if (!check.valid) {
    return sendJson(res, 403, { ok: false, error: check.reason });
  }
  const pcOnline = Boolean(sseClients.get(client.id) && sseClients.get(client.id).size > 0);
  return sendJson(res, 200, {
    ok: true,
    clientName: client.name,
    accountLabel: client.mp_account_label || '',
    pcOnline,
    ts: Date.now()
  });
}

async function handleAndroidPushAlert(url, req, res) {
  const tStart = Date.now();
  const body = await readJson(req);
  const rawKey = body.licenseKey || body.license || url.searchParams.get('license') || req.headers['x-license-key'] || '';
  const key = normalizeLicense(rawKey);
  const title = String(body.title || url.searchParams.get('title') || '').trim();
  const text = String(body.text || body.body || url.searchParams.get('text') || '').trim();
  const explicitAmount = body.amount !== undefined ? Number(body.amount) : NaN;
  const notifiedAt = body.notifiedAt ? Number(body.notifiedAt) : NaN;
  const sentAt = body.sentAt ? Number(body.sentAt) : NaN;
  const pushClient = String(body.client || 'macrodroid/other').trim();

  if (!key) {
    return sendJson(res, 400, { ok: false, error: 'Falta licenseKey' });
  }

  const { client, fromCache } = await getClientByLicenseCached(key);
  const dbMs = Date.now() - tStart;
  const check = isSubscriptionValid(client);
  if (!check.valid) {
    return sendJson(res, 403, { ok: false, error: check.reason });
  }

  console.log(`[Push RAW] (${client.name}, via=${pushClient}) title="${title}" text="${text}"`);

  const parsed = !Number.isNaN(explicitAmount) && explicitAmount > 0
    ? { accepted: true, amount: explicitAmount, payerName: 'Mercado Pago', paymentType: 'Transferencia (Push)' }
    : parseMercadoPagoPush(title, text);

  if (!parsed.accepted || !parsed.amount || parsed.amount <= 0) {
    console.log(`[Push] Ignorado (${parsed.reason || 'no es ingreso'}) (${client.name})`);
    return sendJson(res, 200, { ok: true, ignored: true, reason: parsed.reason || 'not_incoming' });
  }

  // Si [Poll] ya aviso este mismo monto unos segundos antes, evitar duplicar el sonido
  if (consumeOtherChannelAlert(client.id, parsed.amount, 'Push')) {
    console.log(`[Push] Deduplicado (ya avisado por Poll) $${parsed.amount} (${client.name})`);
    return sendJson(res, 200, { ok: true, deduplicated: true, amount: parsed.amount });
  }

  recordSentAlert(client.id, parsed.amount, 'Push');

  const serverSentAt = Date.now();
  const payload = {
    id: `PUSH-${serverSentAt}-${Math.floor(Math.random() * 10000)}`,
    amount: parsed.amount,
    payerName: parsed.payerName,
    paymentType: parsed.paymentType,
    serverSentAt
  };

  pushEventToClient(client.id, 'payment', payload);
  const totalServerMs = serverSentAt - tStart;
  const phoneToServerMs = !Number.isNaN(notifiedAt) ? (tStart - notifiedAt) : null;
  const netMs = !Number.isNaN(sentAt) ? (tStart - sentAt) : null;
  const timingParts = [`srv=${totalServerMs}ms`, `db=${dbMs}ms(${fromCache ? 'ram' : 'db'})`];
  if (phoneToServerMs !== null && Math.abs(phoneToServerMs) < 120000) {
    timingParts.push(`phone->srv=${phoneToServerMs}ms`);
  }
  if (netMs !== null && Math.abs(netMs) < 120000) {
    timingParts.push(`net=${netMs}ms`);
  }
  console.log(`[Push] Alerta $${payload.amount} (${timingParts.join(', ')}) enviada a ${client.name} (${client.mp_account_label})`);
  return sendJson(res, 200, { ok: true, sent: true, amount: payload.amount, serverMs: totalServerMs });
}

function parseMercadoPagoPush(title, text) {
  const combined = `${title} ${text}`.trim();
  const lower = combined.toLowerCase();

  if (!combined) return { accepted: false, reason: 'empty' };

  // Descartar egresos, promos, rendimientos y cobros de Point
  const blockedRegex = /(pagaste|transferiste|enviaste|retiraste|compraste|debit|cuota|rendimiento|pr[eé]stamo|promoci|descuento|cashback|vencimiento|point|rechazad|cancelad)/i;
  if (blockedRegex.test(lower)) {
    return { accepted: false, reason: 'blocked_keyword' };
  }

  // Exigir señal clara de ingreso de dinero
  const incomingRegex = /(recibiste|te transfir|te pag|ingres[oó]|acredit|cobro|cobraste|transferencia recibida|pago recibido|dinero recibido)/i;
  if (!incomingRegex.test(lower)) {
    return { accepted: false, reason: 'no_incoming_keyword' };
  }

  // Extraer monto en formato argentino: "$ 15.300,50", "$10", "$ 2.500", "ARS 1.200"
  const amountMatch = combined.match(/(?:\$|ARS)\s*([0-9]{1,3}(?:\.[0-9]{3})*(?:,[0-9]{1,2})?|[0-9]+(?:,[0-9]{1,2})?)/i);
  if (!amountMatch) {
    return { accepted: false, reason: 'no_amount_found' };
  }

  const normalized = amountMatch[1].replace(/\./g, '').replace(',', '.');
  const amount = Number(normalized);
  if (!Number.isFinite(amount) || amount <= 0) {
    return { accepted: false, reason: 'invalid_amount' };
  }

  // Extraer nombre del pagador:
  // Ej: "De Ariadna Mailen Ferreira Nieto desde su cuenta de Mercado Pago."
  // Ej: "Juan Perez te transfirio..."
  let payerName = 'Mercado Pago';
  const deDesde = text.match(/^De\s+([A-ZÁÉÍÓÚÑ][A-Za-zÁÉÍÓÚÑáéíóúñ\s]{2,50}?)(?:\s+desde\b|\s+por\b|\s+con\b|\.$|$)/i);
  const beforeVerb = text.match(/^([A-ZÁÉÍÓÚÑ][A-Za-zÁÉÍÓÚÑáéíóúñ\s]{2,40}?)\s+(?:te\s+transfir|te\s+pag)/);
  const afterDe = text.match(/\bde\s+([A-ZÁÉÍÓÚÑ][A-Za-zÁÉÍÓÚÑáéíóúñ\s]{2,40})$/);
  if (deDesde) payerName = deDesde[1].trim();
  else if (beforeVerb) payerName = beforeVerb[1].trim();
  else if (afterDe) payerName = afterDe[1].trim();

  const paymentType = lower.includes('qr') ? 'Cobro con QR' : 'Transferencia';
  return { accepted: true, amount, payerName, paymentType };
}

function recordSentAlert(clientId, amount, source, approvedMs = NaN) {
  const now = Date.now();
  const list = recentSentByChannel.get(clientId) || [];
  const fresh = list.filter((x) => now - x.at < 15 * 60 * 1000);
  fresh.push({
    amount: Math.round(amount * 100),
    source,
    at: now,
    approvedMs: Number.isNaN(approvedMs) ? now : approvedMs
  });
  recentSentByChannel.set(clientId, fresh);
}

function consumeOtherChannelAlert(clientId, amount, currentSource, currentApprovedMs = NaN) {
  const list = recentSentByChannel.get(clientId);
  if (!list || list.length === 0) return false;
  const now = Date.now();
  const targetCents = Math.round(amount * 100);
  const isPush = currentSource === 'Push';
  // Si llega Push, busca si Poll/Webhook ya lo aviso en los ultimos 90s;
  // si llega Poll/Webhook, busca si Push ya lo aviso en los ultimos 15 min,
  // PERO verificando que la fecha de aprobacion del pago sea anterior o igual
  // al momento del Push (+15s de margen de reloj). Asi un Push huerfano anterior
  // NUNCA puede comerse una transferencia nueva del mismo monto.
  const maxWindowMs = isPush ? 90 * 1000 : 15 * 60 * 1000;
  const idx = list.findIndex((x) => {
    if (x.amount !== targetCents) return false;
    if (isPush ? x.source === 'Push' : x.source !== 'Push') return false;
    if (now - x.at >= maxWindowMs) return false;
    if (!isPush && !Number.isNaN(currentApprovedMs)) {
      // Un pago aprobado DESPUES de que llego un Push anterior no puede ser ese mismo Push
      if (currentApprovedMs > x.at + 15000) return false;
      // Tampoco puede ser un pago aprobado mas de 2 min antes de ese Push
      if (x.at - currentApprovedMs > 2 * 60 * 1000) return false;
    }
    return true;
  });
  if (idx === -1) return false;
  list.splice(idx, 1);
  return true;
}

function pushEventToClient(clientId, eventName, data) {
  const entries = sseClients.get(clientId);
  if (!entries || entries.size === 0) return;

  const message = `event: ${eventName}\ndata: ${JSON.stringify(data)}\n\n`;
  for (const entry of entries) {
    try {
      entry.res.write(message);
    } catch {
      entries.delete(entry);
    }
  }
}

function disconnectClient(clientId, reason) {
  const entries = sseClients.get(clientId);
  if (!entries) return;
  const msg = `event: revoked\ndata: ${JSON.stringify({ reason: reason || 'Suscripción inactiva' })}\n\n`;
  for (const entry of entries) {
    try {
      entry.res.write(msg);
      entry.res.end();
    } catch {
      // ignore
    }
  }
  sseClients.delete(clientId);
}

async function getValidAccessToken(client) {
  if (client.mp_refresh_token && client.mp_token_expires_at && Date.now() > Number(client.mp_token_expires_at) - 86400000) {
    const resp = await fetch('https://api.mercadopago.com/oauth/token', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', Accept: 'application/json' },
      body: JSON.stringify({
        client_id: MP_CLIENT_ID,
        client_secret: MP_CLIENT_SECRET,
        grant_type: 'refresh_token',
        refresh_token: client.mp_refresh_token
      })
    });
    if (resp.ok) {
      const data = await resp.json();
      if (data.access_token) {
        await store.updateClient(client.id, {
          mp_access_token: data.access_token,
          mp_refresh_token: data.refresh_token || client.mp_refresh_token,
          mp_token_expires_at: Date.now() + Number(data.expires_in || 15552000) * 1000
        });
        return data.access_token;
      }
    }
  }
  return client.mp_access_token;
}

function countStreams() {
  let n = 0;
  for (const set of sseClients.values()) n += set.size;
  return n;
}

function safeEqual(a, b) {
  const ba = Buffer.from(a);
  const bb = Buffer.from(b);
  if (ba.length !== bb.length) return false;
  return crypto.timingSafeEqual(ba, bb);
}

function readBody(req) {
  return new Promise((resolve, reject) => {
    const chunks = [];
    req.on('data', (c) => chunks.push(c));
    req.on('end', () => resolve(Buffer.concat(chunks).toString('utf8')));
    req.on('error', reject);
  });
}

async function readJson(req) {
  const raw = await readBody(req);
  if (!raw) return {};
  try {
    return JSON.parse(raw);
  } catch {
    return {};
  }
}

function sendJson(res, status, obj) {
  const body = JSON.stringify(obj);
  res.writeHead(status, { 'Content-Type': 'application/json; charset=utf-8' });
  res.end(body);
}

function sendHtml(res, status, message) {
  res.writeHead(status, { 'Content-Type': 'text/html; charset=utf-8' });
  res.end(`<!doctype html><html><body style="font-family:Segoe UI,sans-serif;padding:40px;text-align:center;"><h3>${message}</h3></body></html>`);
}

function sendMobileHtml(res, status, title, subtitle, titleColor, extraHtml) {
  res.writeHead(status, { 'Content-Type': 'text/html; charset=utf-8' });
  res.end(`<!doctype html>
<html lang="es">
<head>
  <meta charset="utf-8" />
  <meta name="viewport" content="width=device-width, initial-scale=1" />
  <title>${title} · Alertas Mercado Pago</title>
</head>
<body style="margin:0;min-height:100vh;display:flex;align-items:center;justify-content:center;padding:20px;font-family:'Segoe UI',system-ui,sans-serif;background:#0b1120;">
  <div style="width:100%;max-width:420px;background:#fff;border-radius:18px;padding:32px 26px;text-align:center;box-shadow:0 20px 50px rgba(0,0,0,0.35);">
    <div style="width:52px;height:52px;border-radius:14px;background:linear-gradient(135deg,#00b4ff,#0084c2);color:#fff;font-size:26px;font-weight:700;display:inline-flex;align-items:center;justify-content:center;margin-bottom:16px;">$</div>
    <h2 style="margin:0 0 10px;font-size:21px;color:${titleColor};">${title}</h2>
    <p style="margin:0 0 12px;font-size:14.5px;color:#334155;line-height:1.5;">${subtitle}</p>
    ${extraHtml || ''}
  </div>
</body>
</html>`);
}

function escapeHtml(s) {
  return String(s || '').replace(/[&<>"']/g, (m) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[m]));
}

function loadDotEnv(filePath) {
  if (!fs.existsSync(filePath)) return;
  const lines = fs.readFileSync(filePath, 'utf8').split(/\r?\n/);
  for (const line of lines) {
    const trimmed = line.trim();
    if (!trimmed || trimmed.startsWith('#')) continue;
    const idx = trimmed.indexOf('=');
    if (idx === -1) continue;
    const key = trimmed.slice(0, idx).trim();
    let val = trimmed.slice(idx + 1).trim();
    if ((val.startsWith('"') && val.endsWith('"')) || (val.startsWith("'") && val.endsWith("'"))) {
      val = val.slice(1, -1);
    }
    if (!(key in process.env)) process.env[key] = val;
  }
}

server.listen(PORT, () => {
  console.log(`Servidor de Alertas Mercado Pago escuchando en ${PUBLIC_URL} (puerto ${PORT}, DB: ${store.mode})`);
});
