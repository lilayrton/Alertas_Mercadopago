'use strict';

const fs = require('fs');
const path = require('path');
const crypto = require('crypto');

const DATA_DIR = path.join(__dirname, 'data');
const LOCAL_FILE = path.join(DATA_DIR, 'clients.json');

class ClientStore {
  constructor() {
    this.supabaseUrl = (process.env.SUPABASE_URL || '').replace(/\/+$/, '');
    this.supabaseKey = process.env.SUPABASE_SERVICE_ROLE_KEY || '';
    this.useSupabase = Boolean(this.supabaseUrl && this.supabaseKey);
    this.localClients = this.useSupabase ? [] : this._loadLocal();
  }

  get mode() {
    return this.useSupabase ? 'supabase' : 'local-json';
  }

  _headers(extra = {}) {
    const h = {
      apikey: this.supabaseKey,
      'Content-Type': 'application/json',
      ...extra
    };
    // Las nuevas Secret Keys (sb_secret_...) se envian solo en 'apikey';
    // las claves legacy JWT (eyJ...) requieren tambien 'Authorization: Bearer'.
    if (!this.supabaseKey.startsWith('sb_secret_')) {
      h.Authorization = `Bearer ${this.supabaseKey}`;
    }
    return h;
  }

  async _sb(method, query, body) {
    const url = `${this.supabaseUrl}/rest/v1/clients${query}`;
    const opts = {
      method,
      headers: this._headers(
        method === 'POST' || method === 'PATCH'
          ? { Prefer: 'return=representation' }
          : {}
      )
    };
    if (body !== undefined) {
      opts.body = JSON.stringify(body);
    }
    const resp = await fetch(url, opts);
    if (!resp.ok) {
      const text = await resp.text().catch(() => '');
      throw new Error(`Supabase HTTP ${resp.status}: ${text.slice(0, 250)}`);
    }
    if (resp.status === 204) return null;
    const text = await resp.text();
    return text ? JSON.parse(text) : null;
  }

  async listClients() {
    if (this.useSupabase) {
      const rows = await this._sb('GET', '?select=*&order=created_at.desc');
      return Array.isArray(rows) ? rows : [];
    }
    return [...this.localClients].sort((a, b) => (b.created_at || '').localeCompare(a.created_at || ''));
  }

  async getById(id) {
    if (this.useSupabase) {
      const rows = await this._sb('GET', `?id=eq.${encodeURIComponent(id)}&limit=1`);
      return rows && rows[0] ? rows[0] : null;
    }
    return this.localClients.find((c) => c.id === id) || null;
  }

  async getByLicenseKey(licenseKey) {
    const clean = normalizeLicense(licenseKey);
    if (!clean) return null;
    if (this.useSupabase) {
      const rows = await this._sb('GET', `?license_key=eq.${encodeURIComponent(clean)}&limit=1`);
      return rows && rows[0] ? rows[0] : null;
    }
    return this.localClients.find((c) => c.license_key === clean) || null;
  }

  async getBySessionToken(sessionToken) {
    if (!sessionToken) return null;
    if (this.useSupabase) {
      const rows = await this._sb('GET', `?session_token=eq.${encodeURIComponent(sessionToken)}&limit=1`);
      return rows && rows[0] ? rows[0] : null;
    }
    return this.localClients.find((c) => c.session_token === sessionToken) || null;
  }

  async getByMpUserId(mpUserId) {
    if (!mpUserId) return [];
    const uid = String(mpUserId);
    if (this.useSupabase) {
      const rows = await this._sb('GET', `?mp_user_id=eq.${encodeURIComponent(uid)}`);
      return Array.isArray(rows) ? rows : [];
    }
    return this.localClients.filter((c) => String(c.mp_user_id || '') === uid);
  }

  async createClient({ name, notes = '', days = 30, license_key }) {
    const key = normalizeLicense(license_key) || generateLicenseKey();
    const expiresAt = days && Number(days) > 0
      ? new Date(Date.now() + Number(days) * 86400000).toISOString()
      : null;

    const record = {
      name: String(name || 'Nuevo Kiosco').trim(),
      notes: String(notes || '').trim(),
      license_key: key,
      status: 'active',
      expires_at: expiresAt,
      session_token: null,
      device_id: '',
      device_name: '',
      mp_user_id: null,
      mp_account_label: '',
      mp_access_token: '',
      mp_refresh_token: '',
      mp_token_expires_at: 0
    };

    if (this.useSupabase) {
      const rows = await this._sb('POST', '', record);
      return rows[0];
    }

    const localRecord = {
      id: crypto.randomUUID(),
      ...record,
      created_at: new Date().toISOString()
    };
    this.localClients.push(localRecord);
    this._saveLocal();
    return localRecord;
  }

  async updateClient(id, patch) {
    if (this.useSupabase) {
      const rows = await this._sb('PATCH', `?id=eq.${encodeURIComponent(id)}`, patch);
      return rows && rows[0] ? rows[0] : null;
    }
    const idx = this.localClients.findIndex((c) => c.id === id);
    if (idx === -1) return null;
    this.localClients[idx] = { ...this.localClients[idx], ...patch };
    this._saveLocal();
    return this.localClients[idx];
  }

  async deleteClient(id) {
    if (this.useSupabase) {
      await this._sb('DELETE', `?id=eq.${encodeURIComponent(id)}`);
      return true;
    }
    this.localClients = this.localClients.filter((c) => c.id !== id);
    this._saveLocal();
    return true;
  }

  _loadLocal() {
    try {
      if (fs.existsSync(LOCAL_FILE)) {
        const parsed = JSON.parse(fs.readFileSync(LOCAL_FILE, 'utf8'));
        return Array.isArray(parsed) ? parsed : [];
      }
    } catch (err) {
      console.error('[DB] Error leyendo clients.json:', err.message);
    }
    return [];
  }

  _saveLocal() {
    fs.mkdirSync(DATA_DIR, { recursive: true });
    fs.writeFileSync(LOCAL_FILE, JSON.stringify(this.localClients, null, 2), 'utf8');
  }
}

function normalizeLicense(raw) {
  return String(raw || '').trim().toUpperCase();
}

function generateLicenseKey() {
  const alphabet = 'ABCDEFGHJKLMNPQRSTUVWXYZ23456789';
  const part = (len) => {
    let out = '';
    const bytes = crypto.randomBytes(len);
    for (let i = 0; i < len; i++) {
      out += alphabet[bytes[i] % alphabet.length];
    }
    return out;
  };
  return `MP-${part(4)}-${part(4)}`;
}

function isSubscriptionValid(client) {
  if (!client) return { valid: false, reason: 'Licencia inexistente' };
  if (client.status !== 'active') {
    return { valid: false, reason: 'Suscripción pausada. Contactá al administrador.' };
  }
  if (client.expires_at) {
    const exp = Date.parse(client.expires_at);
    if (!Number.isNaN(exp) && Date.now() > exp) {
      return { valid: false, reason: 'Suscripción vencida. Contactá al administrador para renovar.' };
    }
  }
  return { valid: true, reason: '' };
}

module.exports = {
  ClientStore,
  normalizeLicense,
  generateLicenseKey,
  isSubscriptionValid
};
