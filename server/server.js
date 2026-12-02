'use strict';

const http = require('http');
const fs = require('fs');
const path = require('path');
const crypto = require('crypto');

// Cargar .env local si existe (sin dependencias externas)
loadDotEnv(path.join(__dirname, '.env'));

const PORT = Number(process.env.PORT || 3000);
const PUBLIC_URL = (process.env.PUBLIC_URL || `http://localhost:${PORT}`).replace(/\/+$/, '');
const MP_CLIENT_ID = process.env.MP_CLIENT_ID || '';
const MP_CLIENT_SECRET = process.env.MP_CLIENT_SECRET || '';
const DATA_DIR = path.join(__dirname, 'data');
const MERCHANTS_FILE = path.join(DATA_DIR, 'merchants.json');

// Estado en memoria
const pendingStates = new Map(); // state -> { localPort, createdAt }
const sseClients = new Map();    // userId (string) -> Set<http.ServerResponse>
const recentPaymentIds = new Set();
const seededUsers = new Set();   // userIds cuyo historial inicial ya se cargo para no avisar pagos viejos
const pollingUsers = new Set();  // evita solapar consultas del mismo userId

let merchants = loadMerchants(); // { [sessionToken]: { sessionToken, userId, accessToken, refreshToken, expiresAt, accountLabel } }

const server = http.createServer(async (req, res) => {
  try {
    const url = new URL(req.url, `http://${req.headers.host || 'localhost'}`);

    if (req.method === 'GET' && url.pathname === '/health') {
      return sendJson(res, 200, {
        ok: true,
        merchants: Object.keys(merchants).length,
        connectedStreams: countStreams()
      });
    }

    if (req.method === 'GET' && url.pathname === '/auth/login') {
      return handleAuthLogin(url, res);
    }

    if (req.method === 'GET' && url.pathname === '/auth/callback') {
      return await handleAuthCallback(url, res);
    }

    if (req.method === 'GET' && url.pathname === '/events') {
      return handleSseEvents(url, req, res);
    }

    if (req.method === 'POST' && url.pathname === '/webhook/mercadopago') {
      return await handleMercadoPagoWebhook(url, req, res);
    }

    if (req.method === 'POST' && url.pathname === '/test-event') {
      return handleTestEvent(url, res);
    }

    sendJson(res, 404, { error: 'Not found' });
  } catch (err) {
    console.error('[Error]', err);
    if (!res.headersSent) {
      sendJson(res, 500, { error: 'Internal server error' });
    }
  }
});

// Keepalive SSE cada 25 segundos para evitar cortes por proxies
setInterval(() => {
  for (const clients of sseClients.values()) {
    for (const res of clients) {
      try {
        res.write(': ping\n\n');
      } catch {
        clients.delete(res);
      }
    }
  }
}, 25000);

// Respaldo hibrido: cada 3 segundos consulta nuevos pagos para cuentas con SSE activo.
// Si Mercado Pago no dispara webhook para transferencias por Alias/CVU, esto las detecta igual.
setInterval(() => {
  for (const [userId, clients] of sseClients.entries()) {
    if (!clients || clients.size === 0) continue;
    if (pollingUsers.has(userId)) continue;
    const merchant = Object.values(merchants).find((m) => String(m.userId) === String(userId));
    if (!merchant) continue;

    pollingUsers.add(userId);
    pollMerchantPayments(merchant)
      .catch((err) => console.error(`[Poll] Error user_id=${userId}:`, err.message))
      .finally(() => pollingUsers.delete(userId));
  }
}, 3000);

function handleAuthLogin(url, res) {
  if (!MP_CLIENT_ID || !MP_CLIENT_SECRET) {
    return sendHtml(
      res,
      500,
      'Falta configurar MP_CLIENT_ID y MP_CLIENT_SECRET en el servidor.'
    );
  }

  const localPort = Number(url.searchParams.get('local_port') || 0);
  if (!localPort || localPort < 1024 || localPort > 65535) {
    return sendHtml(res, 400, 'Parámetro local_port inválido.');
  }

  const state = crypto.randomBytes(16).toString('hex');
  pendingStates.set(state, { localPort, createdAt: Date.now() });

  // Limpiar states viejos (> 10 min)
  const cutoff = Date.now() - 10 * 60 * 1000;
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
    return sendHtml(res, 400, 'La sesión de autorización expiró. Volvé a intentarlo desde la app.');
  }

  const localCallback = new URL(`http://127.0.0.1:${pending.localPort}/`);

  if (error || !code) {
    localCallback.searchParams.set('error', error || 'Autorización cancelada');
    res.writeHead(302, { Location: localCallback.toString() });
    return res.end();
  }

  try {
    const tokenResp = await fetch('https://api.mercadopago.com/oauth/token', {
      method: 'POST',
      headers: {
        'Content-Type': 'application/json',
        Accept: 'application/json'
      },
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

    const userId = String(tokenData.user_id || '');
    let accountLabel = userId ? `Cuenta #${userId}` : 'Mercado Pago';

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

    // Reutilizar sessionToken si el mismo userId ya estaba registrado
    let existingSession = Object.keys(merchants).find((s) => merchants[s].userId === userId);
    const sessionToken = existingSession || crypto.randomBytes(24).toString('hex');

    merchants[sessionToken] = {
      sessionToken,
      userId,
      accessToken: tokenData.access_token,
      refreshToken: tokenData.refresh_token || '',
      expiresAt: Date.now() + Number(tokenData.expires_in || 15552000) * 1000,
      accountLabel
    };
    saveMerchants(merchants);

    localCallback.searchParams.set('session', sessionToken);
    localCallback.searchParams.set('account', accountLabel);
    res.writeHead(302, { Location: localCallback.toString() });
    res.end();
  } catch (err) {
    localCallback.searchParams.set('error', err.message || 'Error al intercambiar token');
    res.writeHead(302, { Location: localCallback.toString() });
    res.end();
  }
}

function handleSseEvents(url, req, res) {
  const sessionToken = url.searchParams.get('session') || '';
  const merchant = merchants[sessionToken];

  if (!merchant) {
    return sendJson(res, 401, { error: 'Sesión inválida' });
  }

  res.writeHead(200, {
    'Content-Type': 'text/event-stream',
    'Cache-Control': 'no-cache',
    Connection: 'keep-alive',
    'X-Accel-Buffering': 'no'
  });

  res.write(`event: connected\ndata: ${JSON.stringify({ account: merchant.accountLabel })}\n\n`);

  const userId = String(merchant.userId);
  if (!sseClients.has(userId)) {
    sseClients.set(userId, new Set());
  }
  sseClients.get(userId).add(res);

  console.log(`[SSE] Conectado: ${merchant.accountLabel} (user_id=${userId})`);

  // Si es la primera conexion de este usuario, sembrar IDs recientes de inmediato
  if (!seededUsers.has(userId) && !pollingUsers.has(userId)) {
    pollingUsers.add(userId);
    pollMerchantPayments(merchant)
      .catch((err) => console.error(`[Poll-Init] Error user_id=${userId}:`, err.message))
      .finally(() => pollingUsers.delete(userId));
  }

  req.on('close', () => {
    const set = sseClients.get(userId);
    if (set) {
      set.delete(res);
      if (set.size === 0) sseClients.delete(userId);
    }
    console.log(`[SSE] Desconectado: ${merchant.accountLabel}`);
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

  // Responder 200 inmediatamente a Mercado Pago
  sendJson(res, 200, { received: true });

  console.log(`[Webhook RAW] query=${url.search} body=${rawBody.slice(0, 300)}`);

  const topic = body.type || body.topic || url.searchParams.get('type') || url.searchParams.get('topic');
  const paymentId = String(
    (body.data && body.data.id) ||
    url.searchParams.get('data.id') ||
    url.searchParams.get('id') ||
    ''
  );
  const userId = String(body.user_id || '');

  if (topic !== 'payment' || !paymentId) {
    return;
  }

  const merchant = Object.values(merchants).find((m) => String(m.userId) === userId);
  if (!merchant) {
    console.log(`[Webhook] Pago ${paymentId} ignorado: user_id=${userId} no registrado.`);
    return;
  }

  try {
    const accessToken = await getValidAccessToken(merchant);
    const payResp = await fetch(`https://api.mercadopago.com/v1/payments/${encodeURIComponent(paymentId)}`, {
      headers: { Authorization: `Bearer ${accessToken}` }
    });

    if (!payResp.ok) {
      console.error(`[Webhook] Error consultando pago ${paymentId}: HTTP ${payResp.status}`);
      return;
    }

    const payment = await payResp.json();
    if (payment.status !== 'approved') {
      return;
    }

    // Ignorar pagos de prueba / simulacion y pagos SALIENTES (donde la cuenta conectada es quien paga)
    if (payment.live_mode === false) {
      console.log(`[Webhook] Pago ${paymentId} ignorado (live_mode=false)`);
      return;
    }

    const payerId = payment.payer && payment.payer.id ? String(payment.payer.id) : '';
    const collectorId = payment.collector_id ? String(payment.collector_id) : '';
    if ((collectorId && collectorId !== String(userId)) || (payerId && payerId === String(userId) && collectorId !== String(userId))) {
      console.log(`[Webhook] Pago ${paymentId} ignorado (saliente: collector_id=${collectorId}, payer_id=${payerId}, user_id=${userId})`);
      return;
    }

    const dedupKey = `${userId}:${payment.id}`;
    if (recentPaymentIds.has(dedupKey)) {
      return;
    }
    recentPaymentIds.add(dedupKey);
    if (recentPaymentIds.size > 5000) {
      recentPaymentIds.clear();
    }

    const payer = payment.payer || {};
    const payerName = `${payer.first_name || ''} ${payer.last_name || ''}`.trim() || payer.email || 'Cliente';

    let paymentType = 'Transferencia / Pago';
    if (payment.operation_type === 'money_transfer' || payment.payment_type_id === 'bank_transfer') {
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

    pushEventToUser(userId, 'payment', payload);
    console.log(`[Webhook] Enviada alerta $${payload.amount} a ${merchant.accountLabel}`);
  } catch (err) {
    console.error('[Webhook] Error procesando pago:', err.message);
  }
}

function handleTestEvent(url, res) {
  const sessionToken = url.searchParams.get('session') || '';
  const amount = Number(url.searchParams.get('amount') || 2000);
  const merchant = merchants[sessionToken];
  if (!merchant) {
    return sendJson(res, 404, { error: 'Sesión no encontrada' });
  }

  pushEventToUser(String(merchant.userId), 'payment', {
    id: `TEST-${Date.now()}`,
    amount,
    payerName: 'Prueba servidor',
    paymentType: 'Transferencia'
  });

  sendJson(res, 200, { sent: true, amount });
}

function pushEventToUser(userId, eventName, data) {
  const clients = sseClients.get(String(userId));
  if (!clients || clients.size === 0) return;

  const message = `event: ${eventName}\ndata: ${JSON.stringify(data)}\n\n`;
  for (const res of clients) {
    try {
      res.write(message);
    } catch {
      clients.delete(res);
    }
  }
}

async function pollMerchantPayments(merchant) {
  const userId = String(merchant.userId);
  const accessToken = await getValidAccessToken(merchant);
  const searchUrl = 'https://api.mercadopago.com/v1/payments/search?sort=date_approved&criteria=desc&status=approved&limit=10';

  const resp = await fetch(searchUrl, {
    headers: {
      Authorization: `Bearer ${accessToken}`,
      Accept: 'application/json'
    }
  });

  if (!resp.ok) {
    const errText = await resp.text().catch(() => '');
    console.error(`[Poll] Error HTTP ${resp.status} para ${merchant.accountLabel}: ${errText.slice(0, 200)}`);
    return;
  }

  const data = await resp.json();
  const results = Array.isArray(data.results) ? data.results : [];

  if (!seededUsers.has(userId)) {
    for (const p of results) {
      if (p && p.id) recentPaymentIds.add(`${userId}:${p.id}`);
    }
    seededUsers.add(userId);
    console.log(`[Poll] Historial inicial cargado para ${merchant.accountLabel} (${results.length} pagos previos ignorados)`);
    return;
  }

  const newPayments = [];
  for (const p of results) {
    if (!p || !p.id) continue;

    const dedupKey = `${userId}:${p.id}`;
    if (recentPaymentIds.has(dedupKey)) continue;
    recentPaymentIds.add(dedupKey);
    if (recentPaymentIds.size > 5000) recentPaymentIds.clear();

    const payerId = p.payer && p.payer.id ? String(p.payer.id) : '';
    const collectorId = p.collector_id ? String(p.collector_id) : '';
    console.log(`[Poll] Nuevo movimiento id=${p.id} monto=${p.transaction_amount} op=${p.operation_type} type=${p.payment_type_id} collector=${collectorId} payer=${payerId} user=${userId} live=${p.live_mode}`);

    if (p.live_mode === false) continue;
    if ((collectorId && collectorId !== userId) || (payerId && payerId === userId && collectorId !== userId)) {
      console.log(`[Poll] Ignorado por ser saliente (id=${p.id})`);
      continue;
    }

    newPayments.push(p);
  }

  newPayments.reverse();
  for (const payment of newPayments) {
    const payer = payment.payer || {};
    const payerName = `${payer.first_name || ''} ${payer.last_name || ''}`.trim() || payer.email || 'Cliente';

    let paymentType = 'Transferencia / Pago';
    if (payment.operation_type === 'money_transfer' || payment.payment_type_id === 'bank_transfer') {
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
      pushEventToUser(userId, 'payment', payload);
      console.log(`[Poll] Enviada alerta $${payload.amount} (${payment.operation_type}/${payment.payment_type_id}) a ${merchant.accountLabel}`);
    }
  }
}

async function getValidAccessToken(merchant) {
  // Refrescar si vence en menos de 1 dia
  if (merchant.refreshToken && merchant.expiresAt && Date.now() > merchant.expiresAt - 86400000) {
    const resp = await fetch('https://api.mercadopago.com/oauth/token', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', Accept: 'application/json' },
      body: JSON.stringify({
        client_id: MP_CLIENT_ID,
        client_secret: MP_CLIENT_SECRET,
        grant_type: 'refresh_token',
        refresh_token: merchant.refreshToken
      })
    });
    if (resp.ok) {
      const data = await resp.json();
      if (data.access_token) {
        merchant.accessToken = data.access_token;
        if (data.refresh_token) merchant.refreshToken = data.refresh_token;
        merchant.expiresAt = Date.now() + Number(data.expires_in || 15552000) * 1000;
        saveMerchants(merchants);
      }
    }
  }
  return merchant.accessToken;
}

function loadMerchants() {
  try {
    if (fs.existsSync(MERCHANTS_FILE)) {
      return JSON.parse(fs.readFileSync(MERCHANTS_FILE, 'utf8'));
    }
  } catch (err) {
    console.error('[Storage] No se pudo leer merchants.json:', err.message);
  }
  return {};
}

function saveMerchants(data) {
  fs.mkdirSync(DATA_DIR, { recursive: true });
  fs.writeFileSync(MERCHANTS_FILE, JSON.stringify(data, null, 2), 'utf8');
}

function countStreams() {
  let n = 0;
  for (const set of sseClients.values()) n += set.size;
  return n;
}

function readBody(req) {
  return new Promise((resolve, reject) => {
    const chunks = [];
    req.on('data', (c) => chunks.push(c));
    req.on('end', () => resolve(Buffer.concat(chunks).toString('utf8')));
    req.on('error', reject);
  });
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
  console.log(`Servidor de Alertas Mercado Pago escuchando en ${PUBLIC_URL} (puerto ${PORT})`);
});
