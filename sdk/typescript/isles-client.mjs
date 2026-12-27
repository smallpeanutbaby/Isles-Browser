import crypto from 'node:crypto';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';

/**
 * Resolve the platform-default Isles Browser local data directory.
 * @param {string} [overrideDir]
 * @returns {string}
 */
export function resolveDefaultDataDirectory(overrideDir) {
  if (overrideDir && overrideDir.trim().length > 0) {
    return path.resolve(overrideDir.trim());
  }
  if (process.platform === 'win32') {
    const localAppData = process.env.LOCALAPPDATA || path.join(os.homedir(), 'AppData', 'Local');
    return path.join(localAppData, 'IslesBrowser');
  }
  if (process.platform === 'darwin') {
    return path.join(os.homedir(), 'Library', 'Application Support', 'IslesBrowser');
  }
  const xdg = process.env.XDG_DATA_HOME && process.env.XDG_DATA_HOME.trim().length > 0
    ? process.env.XDG_DATA_HOME.trim()
    : path.join(os.homedir(), '.local', 'share');
  return path.join(xdg, 'isles-browser');
}

/**
 * Read the local automation discovery file (`automation-api.json`).
 * @param {{ dataDir?: string, discoveryFile?: string }} [options]
 * @returns {{ baseUrl: string, port: number, token: string, adminToken?: string, processId: number, mode: string }}
 */
export function readDiscoveryFile(options = {}) {
  const filePath = options.discoveryFile
    ? path.resolve(options.discoveryFile)
    : path.join(resolveDefaultDataDirectory(options.dataDir), 'automation-api.json');
  const raw = fs.readFileSync(filePath, 'utf8');
  const parsed = JSON.parse(raw);
  if (!parsed || typeof parsed.baseUrl !== 'string' || typeof parsed.token !== 'string') {
    throw new Error(`Invalid Isles Browser discovery file: ${filePath}`);
  }
  return parsed;
}

/**
 * Zero-dependency HTTP client for the Isles Browser local loopback Automation API (`127.0.0.1` + Bearer).
 */
export class IslesClient {
  /**
   * @param {{ baseUrl: string, token: string, adminToken?: string, timeoutMs?: number }} config
   */
  constructor(config) {
    if (!config || typeof config.baseUrl !== 'string' || typeof config.token !== 'string') {
      throw new Error('IslesClient requires { baseUrl, token }.');
    }
    const url = new URL(config.baseUrl.trim().replace(/\/+$/, ''));
    if (url.protocol !== 'http:' || url.hostname !== '127.0.0.1') {
      throw new Error('IslesClient only accepts loopback http://127.0.0.1:<port> endpoints.');
    }
    this.baseUrl = `${url.protocol}//${url.host}`;
    this.token = config.token;
    this.adminToken = typeof config.adminToken === 'string' && config.adminToken.trim().length > 0
      ? config.adminToken.trim()
      : null;
    this.connectionNonce = crypto.randomUUID().replace(/-/g, '');
    this.timeoutMs = typeof config.timeoutMs === 'number' && config.timeoutMs > 0 ? config.timeoutMs : 40000;
  }

  /**
   * Auto-discover a running Isles Browser daemon or desktop API host from `automation-api.json` or env vars.
   * The env vars set by `isles run` carry no admin token, so admin-only calls fail for clients created from them.
   * @param {{ dataDir?: string, discoveryFile?: string, timeoutMs?: number }} [options]
   * @returns {IslesClient}
   */
  static discover(options = {}) {
    if (!options.dataDir && !options.discoveryFile && process.env.ISLES_API_URL && process.env.ISLES_API_TOKEN) {
      return new IslesClient({
        baseUrl: process.env.ISLES_API_URL,
        token: process.env.ISLES_API_TOKEN,
        timeoutMs: options.timeoutMs,
      });
    }
    const info = readDiscoveryFile(options);
    return new IslesClient({
      baseUrl: info.baseUrl,
      token: info.token,
      adminToken: info.adminToken,
      timeoutMs: options.timeoutMs,
    });
  }

  /**
   * Execute an authenticated JSON request against the local API.
   * @param {string} method
   * @param {string} route
   * @param {unknown} [body]
   * @param {string} [contentType]
   * @param {Record<string, string>} [extraHeaders]
   * @param {number} [extraMs] added to the client timeout for calls that the server itself allows to run longer
   */
  async request(method, route, body = undefined, contentType = 'application/json', extraHeaders = {}, extraMs = 0) {
    const controller = new AbortController();
    const timer = setTimeout(() => controller.abort(), this.timeoutMs + extraMs);
    try {
      const headers = { Authorization: `Bearer ${this.token}`, ...extraHeaders };
      let payload;
      if (body !== undefined) {
        headers['Content-Type'] = contentType;
        payload = contentType === 'application/json' ? JSON.stringify(body) : String(body);
      }
      const res = await fetch(`${this.baseUrl}${route}`, {
        method,
        headers,
        body: payload,
        signal: controller.signal,
      });
      const text = await res.text();
      let parsed = null;
      if (text.length > 0) {
        try {
          parsed = JSON.parse(text);
        } catch {
          parsed = { raw: text };
        }
      }
      if (!res.ok) {
        const msg = parsed && typeof parsed.error === 'string'
          ? parsed.error
          : `Isles API ${method} ${route} failed with HTTP ${res.status}`;
        const err = new Error(msg);
        err.status = res.status;
        err.payload = parsed;
        throw err;
      }
      return parsed;
    } finally {
      clearTimeout(timer);
    }
  }

  /**
   * Issue a short-lived capability token bound to this client and one profile.
   * @param {string} profileId
   * @param {'tier0' | 'tier1' | 'tier2' | 'tier3'} [maxTier]
   * @param {boolean} [interactiveAuthorized]
   */
  async issueCapability(profileId, maxTier = 'tier1', interactiveAuthorized = false) {
    const extraHeaders = { 'X-Isles-Connection-Nonce': this.connectionNonce };
    if (interactiveAuthorized || maxTier === 'tier3') {
      if (!this.adminToken) {
        const err = new Error(
          'This call is admin-only (evaluate, sendCdp, exportCookies, importCookies and sync Evaluate) and this client has no admin token. '
          + 'Create it with IslesClient.discover({ dataDir }) or pass adminToken. Scripts started by `isles run` are not given the token: '
          + 'use page.evaluate(), isles.cookies and isles.cdp() from the script context instead.'
        );
        err.status = 403;
        throw err;
      }
      extraHeaders['X-Isles-Admin-Token'] = this.adminToken;
    }
    return this.request(
      'POST',
      '/api/v1/capabilities/issue',
      {
        profileId,
        audience: 'api',
        maxTier,
        interactiveAuthorized,
        ttlSeconds: 30,
      },
      'application/json',
      extraHeaders
    );
  }

  async managedSessionRequest(profileId, isTier3, method, route, body = undefined, contentType = 'application/json', extraMs = 0) {
    const cap = await this.issueCapability(profileId, isTier3 ? 'tier3' : 'tier1', isTier3);
    return this.request(method, route, body, contentType, {
      'X-Isles-Capability': cap.token,
      'X-Isles-Connection-Nonce': this.connectionNonce,
    }, extraMs);
  }

  getHealth() { return this.request('GET', '/api/v1/health'); }
  listProfiles() { return this.request('GET', '/api/v1/profiles'); }
  getProfile(id) { return this.request('GET', `/api/v1/profiles/${encodeURIComponent(id)}`); }
  createProfile(req) { return this.request('POST', '/api/v1/profiles', req); }
  updateProfile(id, req) { return this.request('PUT', `/api/v1/profiles/${encodeURIComponent(id)}`, req); }
  deleteProfile(id) { return this.request('DELETE', `/api/v1/profiles/${encodeURIComponent(id)}`); }
  cloneProfile(id, req = {}) { return this.request('POST', `/api/v1/profiles/${encodeURIComponent(id)}/clone`, req); }
  bulkAssignProxy(profileIds, proxyId = null) { return this.request('POST', '/api/v1/profiles/bulk-proxy', { profileIds, proxyId }); }
  bulkAssignGroup(profileIds, groupName = null) { return this.request('POST', '/api/v1/profiles/bulk-group', { profileIds, groupName }); }
  bulkAssignExtensions(profileIds, extensionPaths = null) { return this.request('POST', '/api/v1/profiles/bulk-extensions', { profileIds, extensionPaths }); }
  launchProfile(id, req = {}) { return this.request('POST', `/api/v1/profiles/${encodeURIComponent(id)}/launch`, req); }
  stopProfile(id, expectedSessionId = undefined) {
    return this.request('POST', `/api/v1/profiles/${encodeURIComponent(id)}/stop`, expectedSessionId ? { expectedSessionId } : undefined);
  }

  listProxies() { return this.request('GET', '/api/v1/proxies'); }
  importProxies(lines) { return this.request('POST', '/api/v1/proxies/import', { lines }); }
  checkProxy(id, lookupUrl = undefined) { return this.request('POST', `/api/v1/proxies/${encodeURIComponent(id)}/check`, { lookupUrl }); }
  async checkAllProxies(req = {}) {
    const count = req.proxyIds?.length ? req.proxyIds.length : (await this.listProxies()).proxies.length;
    // The server allows 10 seconds per proxy and checks `maxConcurrency` (default 4) of them at a time.
    const rounds = Math.ceil(count / Math.min(Math.max(req.maxConcurrency ?? 4, 1), 16));
    return this.request('POST', '/api/v1/proxies/check-all', req, 'application/json', {}, rounds * 10000);
  }

  listTemplates() { return this.request('GET', '/api/v1/templates'); }
  createTemplate(req) { return this.request('POST', '/api/v1/templates', req); }
  updateTemplate(id, req) { return this.request('PUT', `/api/v1/templates/${encodeURIComponent(id)}`, req); }
  deleteTemplate(id) { return this.request('DELETE', `/api/v1/templates/${encodeURIComponent(id)}`); }
  getHardwareCorpus() { return this.request('GET', '/api/v1/hardware-corpus'); }

  listSessions() { return this.request('GET', '/api/v1/sessions'); }
  stopAllSessions() { return this.request('POST', '/api/v1/sessions/stop-all'); }
  arrangeWindows(req = {}) { return this.request('POST', '/api/v1/sessions/arrange', req); }
  listTargets(profileId) { return this.managedSessionRequest(profileId, false, 'GET', `/api/v1/sessions/${encodeURIComponent(profileId)}/targets`); }
  exportCookies(profileId) { return this.managedSessionRequest(profileId, true, 'GET', `/api/v1/sessions/${encodeURIComponent(profileId)}/cookies`); }
  importCookies(profileId, rawPayload) {
    return this.managedSessionRequest(profileId, true, 'POST', `/api/v1/sessions/${encodeURIComponent(profileId)}/cookies`, rawPayload, 'text/plain');
  }
  navigate(profileId, url, targetId = undefined) {
    return this.managedSessionRequest(profileId, false, 'POST', `/api/v1/sessions/${encodeURIComponent(profileId)}/navigate`, { url, targetId });
  }
  observe(profileId, options = {}) {
    return this.managedSessionRequest(profileId, false, 'POST', `/api/v1/sessions/${encodeURIComponent(profileId)}/observe`, options);
  }
  evaluate(profileId, expression, options = {}) {
    return this.managedSessionRequest(profileId, true, 'POST', `/api/v1/sessions/${encodeURIComponent(profileId)}/eval`, { expression, ...options });
  }
  screenshot(profileId, options = {}) {
    return this.managedSessionRequest(profileId, false, 'POST', `/api/v1/sessions/${encodeURIComponent(profileId)}/screenshot`, options);
  }
  click(profileId, selector, targetId = undefined) {
    return this.managedSessionRequest(profileId, false, 'POST', `/api/v1/sessions/${encodeURIComponent(profileId)}/click`, { selector, targetId });
  }
  type(profileId, text, options = {}) {
    return this.managedSessionRequest(profileId, false, 'POST', `/api/v1/sessions/${encodeURIComponent(profileId)}/type`, { text, ...options });
  }
  waitFor(profileId, selector, options = {}) {
    const waitMs = Math.min(Math.max(options.timeoutMs ?? 10000, 0), 60000);
    return this.managedSessionRequest(
      profileId,
      false,
      'POST',
      `/api/v1/sessions/${encodeURIComponent(profileId)}/wait`,
      { selector, ...options },
      'application/json',
      waitMs
    );
  }
  scroll(profileId, options = {}) {
    return this.managedSessionRequest(profileId, false, 'POST', `/api/v1/sessions/${encodeURIComponent(profileId)}/scroll`, options);
  }
  sendCdp(profileId, method, params = undefined, options = {}) {
    return this.managedSessionRequest(profileId, true, 'POST', `/api/v1/sessions/${encodeURIComponent(profileId)}/cdp`, { method, params, ...options });
  }

  getSyncStatus() { return this.request('GET', '/api/v1/sync'); }
  startSync(masterProfileId, followerProfileIds, jitterMinMs = 20, jitterMaxMs = 120) {
    return this.managedSessionRequest(masterProfileId, false, 'POST', '/api/v1/sync/start', {
      masterProfileId, followerProfileIds, jitterMinMs, jitterMaxMs,
    });
  }
  stopSync() { return this.request('POST', '/api/v1/sync/stop'); }
  /**
   * Broadcast one action to the active sync group; `Evaluate` actions need the local admin token.
   * @param {Record<string, unknown>} action
   * @param {boolean} [includeMaster]
   */
  async broadcastSyncAction(action, includeMaster = true) {
    const body = { action, includeMaster };
    const { masterProfileId } = await this.getSyncStatus();
    if (!masterProfileId) {
      return this.request('POST', '/api/v1/sync/action', body); // The server explains that no group is active.
    }
    const isEvaluate = String(action?.kind ?? '').toLowerCase() === 'evaluate';
    return this.managedSessionRequest(masterProfileId, isEvaluate, 'POST', '/api/v1/sync/action', body);
  }
}
