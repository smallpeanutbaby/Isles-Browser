// MIT License - Copyright (c) 2026 Isles Browser Contributors
// Zero-dependency Node.js (>= 22, using built-in global WebSocket) runtime for driving Isles Browser over local CDP & Automation API.
// Automatically upgrades page/context to Playwright when `playwright` or `playwright-core` is installed,
// and falls back cleanly to a native WebSocket CDP driver with zero npm dependencies required.

import crypto from 'node:crypto';
import fs from 'node:fs/promises';
import { createRequire } from 'node:module';
import path from 'node:path';

/**
 * Validate that a candidate CDP URL strictly targets localhost / 127.0.0.1.
 * @param {string} rawUrl
 * @param {string} allowedProtocol
 */
function assertLoopbackUrl(rawUrl, allowedProtocol) {
  const parsed = new URL(rawUrl);
  if (parsed.protocol !== allowedProtocol) {
    throw new Error(`Expected ${allowedProtocol} URL, got '${parsed.protocol}'.`);
  }
  const host = parsed.hostname.toLowerCase();
  if (host !== '127.0.0.1' && host !== 'localhost' && host !== '::1' && host !== '[::1]') {
    throw new Error(`Refusing non-loopback endpoint '${parsed.hostname}'.`);
  }
  return parsed.toString();
}

/**
 * Lightweight assertion helper compatible with common expect(...) idioms.
 * @param {unknown} actual
 */
export function expect(actual) {
  const makeMatchers = (inverted) => {
    const check = (passed, message) => {
      const ok = inverted ? !passed : passed;
      if (!ok) {
        throw new Error(inverted ? `Expected NOT: ${message}` : message);
      }
    };
    return {
      toBe(expected) {
        check(Object.is(actual, expected), `Expected ${JSON.stringify(actual)} to be ${JSON.stringify(expected)}`);
      },
      toEqual(expected) {
        check(
          JSON.stringify(actual) === JSON.stringify(expected),
          `Expected ${JSON.stringify(actual)} to equal ${JSON.stringify(expected)}`
        );
      },
      toContain(needle) {
        const has = typeof actual === 'string'
          ? actual.includes(String(needle))
          : Array.isArray(actual) && actual.includes(needle);
        check(has, `Expected ${JSON.stringify(actual)} to contain ${JSON.stringify(needle)}`);
      },
      toMatch(pattern) {
        const re = pattern instanceof RegExp ? pattern : new RegExp(String(pattern));
        check(re.test(String(actual ?? '')), `Expected ${JSON.stringify(actual)} to match ${re}`);
      },
      toBeTruthy() {
        check(Boolean(actual), `Expected ${JSON.stringify(actual)} to be truthy`);
      },
      toBeFalsy() {
        check(!actual, `Expected ${JSON.stringify(actual)} to be falsy`);
      },
      toHaveLength(expected) {
        const len = actual != null && typeof actual.length === 'number' ? actual.length : -1;
        check(len === expected, `Expected length ${len} to be ${expected}`);
      },
    };
  };

  return {
    ...makeMatchers(false),
    get not() {
      return makeMatchers(true);
    },
  };
}

/**
 * Minimal persistent CDP WebSocket JSON-RPC client using Node's built-in WebSocket.
 */
class NativeCdpConnection {
  constructor(wsUrl) {
    this.wsUrl = assertLoopbackUrl(wsUrl, 'ws:');
    this.ws = null;
    this.connectPromise = null;
    this.closed = false;
    this.nextId = 1;
    this.pending = new Map();
  }

  async connect(timeoutMs = 10000) {
    if (this.closed) {
      throw new Error('CDP connection has already been closed.');
    }
    if (this.ws && this.ws.readyState === WebSocket.OPEN) {
      return;
    }
    if (this.connectPromise) {
      let raceTimer;
      try {
        return await Promise.race([
          this.connectPromise,
          new Promise((_, reject) => {
            raceTimer = setTimeout(() => {
              reject(new Error(`Timed out connecting to CDP endpoint ${this.wsUrl}`));
            }, timeoutMs);
          }),
        ]);
      } finally {
        clearTimeout(raceTimer);
      }
    }
    if (typeof globalThis.WebSocket !== 'function') {
      throw new Error(
        'Isles zero-dependency CDP runtime requires Node.js >= 22 (with global WebSocket) or an installed playwright/playwright-core package.'
      );
    }

    const attempt = new Promise((resolve, reject) => {
      const ws = new WebSocket(this.wsUrl);
      this.ws = ws;
      let settled = false;
      const timer = setTimeout(() => {
        if (settled) return;
        settled = true;
        try { ws.close(); } catch {}
        if (this.ws === ws) this.ws = null;
        reject(new Error(`Timed out connecting to CDP endpoint ${this.wsUrl}`));
      }, timeoutMs);

      ws.addEventListener('open', () => {
        clearTimeout(timer);
        if (this.closed) {
          try { ws.close(); } catch {}
          if (!settled) {
            settled = true;
            reject(new Error('CDP connection closed during handshake.'));
          }
          return;
        }
        if (!settled) {
          settled = true;
          resolve();
        }
      });

      ws.addEventListener('error', (ev) => {
        clearTimeout(timer);
        if (this.ws === ws) this.ws = null;
        if (!settled) {
          settled = true;
          reject(new Error(`CDP WebSocket error: ${ev?.message || 'connection failed'}`));
        }
      });

      ws.addEventListener('message', (ev) => {
        let msg;
        try {
          msg = JSON.parse(String(ev.data));
        } catch {
          return;
        }
        if (typeof msg.id === 'number' && this.pending.has(msg.id)) {
          const entry = this.pending.get(msg.id);
          this.pending.delete(msg.id);
          clearTimeout(entry.timer);
          if (msg.error) {
            entry.reject(new Error(`CDP ${entry.method} failed (${msg.error.code}): ${msg.error.message}`));
          } else {
            entry.resolve(msg.result ?? {});
          }
        }
      });

      ws.addEventListener('close', () => {
        clearTimeout(timer);
        if (this.ws === ws) this.ws = null;
        if (!settled) {
          settled = true;
          reject(new Error(`CDP WebSocket closed before open: ${this.wsUrl}`));
        }
        for (const [, entry] of this.pending) {
          clearTimeout(entry.timer);
          entry.reject(new Error(`CDP WebSocket closed while waiting for ${entry.method}`));
        }
        this.pending.clear();
      });
    });

    this.connectPromise = attempt;
    try {
      await attempt;
    } finally {
      if (this.connectPromise === attempt) {
        this.connectPromise = null;
      }
    }
  }

  async send(method, params = {}, timeoutMs = 15000) {
    const budgetMs = Number(timeoutMs);
    if (!Number.isFinite(budgetMs) || budgetMs <= 0) {
      throw new Error(`CDP ${method} timed out after ${timeoutMs}ms`);
    }
    const deadline = Date.now() + budgetMs;
    await this.connect(budgetMs);
    const remaining = deadline - Date.now();
    if (remaining <= 0) {
      throw new Error(`CDP ${method} timed out after ${budgetMs}ms`);
    }
    const id = this.nextId++;
    return await new Promise((resolve, reject) => {
      const timer = setTimeout(() => {
        this.pending.delete(id);
        reject(new Error(`CDP ${method} timed out after ${budgetMs}ms`));
      }, remaining);
      this.pending.set(id, {
        resolve: (val) => {
          if (Date.now() > deadline) {
            reject(new Error(`CDP ${method} timed out after ${budgetMs}ms`));
            return;
          }
          resolve(val);
        },
        reject,
        timer,
        method,
      });
      this.ws.send(JSON.stringify({ id, method, params }));
    });
  }

  async close() {
    this.closed = true;
    const current = this.ws;
    this.ws = null;
    if (current) {
      try { current.close(); } catch {}
    }
    if (this.connectPromise) {
      try { await this.connectPromise; } catch {}
    }
  }
}

/**
 * Lightweight zero-dependency Page wrapper backed directly by CDP.
 */
class NativeCdpPage {
  constructor(target, cdpHttpUrl) {
    this.target = target;
    this.cdpHttpUrl = cdpHttpUrl;
    this.conn = new NativeCdpConnection(target.webSocketDebuggerUrl);
  }

  async send(method, params = {}, timeoutMs = 15000) {
    return await this.conn.send(method, params, timeoutMs);
  }

  async goto(url, options = {}) {
    const parsed = new URL(url);
    if (parsed.protocol !== 'http:' && parsed.protocol !== 'https:' && parsed.href !== 'about:blank') {
      throw new Error(`Unsupported navigation URL scheme: ${parsed.protocol}`);
    }
    const timeoutMs = Number(options.timeout ?? 15000);
    if (!Number.isFinite(timeoutMs) || timeoutMs <= 0) {
      throw new Error(`Invalid navigation timeout: ${options.timeout}`);
    }
    const deadline = Date.now() + timeoutMs;
    const remainingMs = () => deadline - Date.now();
    const requireBudget = () => {
      const rem = remainingMs();
      if (rem <= 0) {
        throw new Error(`Navigation to '${parsed.toString()}' timed out after ${timeoutMs}ms.`);
      }
      return rem;
    };

    await this.conn.send('Page.enable', {}, requireBudget());
    const res = await this.conn.send('Page.navigate', { url: parsed.toString() }, requireBudget());
    if (res.errorText) {
      throw new Error(`Navigation failed: ${res.errorText}`);
    }
    requireBudget();

    let ready = false;
    while (true) {
      const rem = remainingMs();
      if (rem <= 0) {
        break;
      }
      const state = await this._evaluateWithTimeout(() => document.readyState, [], rem);
      if (remainingMs() <= 0) {
        break;
      }
      if (state === 'complete' || state === 'interactive') {
        ready = true;
        break;
      }
      const sleepMs = Math.min(100, remainingMs());
      if (sleepMs <= 0) {
        break;
      }
      await new Promise((r) => setTimeout(r, sleepMs));
    }
    if (!ready) {
      throw new Error(`Navigation to '${parsed.toString()}' timed out after ${timeoutMs}ms (document.readyState did not become ready).`);
    }
    return res;
  }

  async _evaluateWithTimeout(fnOrExpression, args, timeoutMs) {
    const expression = typeof fnOrExpression === 'function'
      ? `(${fnOrExpression.toString()})(${args.map((a) => JSON.stringify(a)).join(',')})`
      : String(fnOrExpression);
    const res = await this.conn.send('Runtime.evaluate', {
      expression,
      returnByValue: true,
      awaitPromise: true,
    }, timeoutMs);
    if (res.exceptionDetails) {
      const msg = res.exceptionDetails.exception?.description || res.exceptionDetails.text || 'Evaluation failed';
      throw new Error(msg);
    }
    return res.result ? res.result.value : undefined;
  }

  async evaluate(fnOrExpression, ...args) {
    return await this._evaluateWithTimeout(fnOrExpression, args, 15000);
  }

  async url() {
    return await this.evaluate(() => String(window.location.href || ''));
  }

  async title() {
    return await this.evaluate(() => String(document.title || ''));
  }

  async content() {
    return await this.evaluate(() => document.documentElement ? document.documentElement.outerHTML : '');
  }

  async waitForSelector(selector, options = {}) {
    const timeoutMs = Number(options.timeout ?? 10000);
    const deadline = Date.now() + timeoutMs;
    while (Date.now() < deadline) {
      const found = await this.evaluate((sel) => Boolean(document.querySelector(sel)), selector);
      if (found) {
        return true;
      }
      await new Promise((r) => setTimeout(r, 100));
    }
    throw new Error(`Timed out waiting for selector '${selector}'`);
  }

  async click(selector) {
    const ok = await this.evaluate((sel) => {
      const el = document.querySelector(sel);
      if (!el) return false;
      el.scrollIntoView({ block: 'center', inline: 'center' });
      el.click();
      return true;
    }, selector);
    if (!ok) {
      throw new Error(`Element not found for click: '${selector}'`);
    }
  }

  async fill(selector, value) {
    const ok = await this.evaluate((sel, val) => {
      const el = document.querySelector(sel);
      if (!el) return false;
      el.focus();
      const text = String(val);
      const nativeType = [HTMLInputElement, HTMLTextAreaElement, HTMLSelectElement].find((type) => el instanceof type);
      if (nativeType) {
        // React and similar frameworks shadow `value` on the element itself and ignore edits made through that copy,
        // so write through the browser's own setter.
        Object.getOwnPropertyDescriptor(nativeType.prototype, 'value').set.call(el, text);
      } else {
        el.value = text;
      }
      el.dispatchEvent(new Event('input', { bubbles: true }));
      el.dispatchEvent(new Event('change', { bubbles: true }));
      return true;
    }, selector, value);
    if (!ok) {
      throw new Error(`Element not found for fill: '${selector}'`);
    }
  }

  async screenshot(options = {}) {
    const params = { format: 'png' };
    if (options.fullPage) {
      params.captureBeyondViewport = true;
    }
    const res = await this.conn.send('Page.captureScreenshot', params);
    const buf = Buffer.from(res.data || '', 'base64');
    if (options.path) {
      await fs.mkdir(path.dirname(options.path), { recursive: true });
      await fs.writeFile(options.path, buf);
    }
    return buf;
  }

  async close() {
    await this.conn.close();
  }
}

/**
 * Try loading Playwright: first as installed for the user's script, then as installed next to this runtime.
 * @param {string | undefined} scriptPath
 */
async function tryLoadPlaywright(scriptPath) {
  const packages = ['playwright', 'playwright-core'];
  if (scriptPath) {
    const requireFromScript = createRequire(path.resolve(scriptPath));
    for (const pkg of packages) {
      try {
        const mod = requireFromScript(pkg);
        if (mod?.chromium?.connectOverCDP) {
          return mod;
        }
      } catch {
        // Not installed for the script; keep looking.
      }
    }
  }
  for (const pkg of packages) {
    try {
      const mod = await import(pkg);
      if (mod?.chromium?.connectOverCDP) {
        return mod;
      }
    } catch {
      // Optional dependency; native CDP driver handles fallback seamlessly.
    }
  }
  return null;
}

/**
 * Connect to a running Isles Browser profile over local loopback CDP (and optional Automation API).
 * Returns `{ page, context, browser, isles, expect, dispose }`.
 * `config.scriptPath` tells where to look for the user's Playwright; it defaults to the script Node was started with.
 * @param {object} config
 */
export async function connectIsles(config = {}) {
  const cdpHttpUrl = assertLoopbackUrl(config.cdpHttpUrl || process.env.ISLES_CDP_URL, 'http:');
  const cdpWsUrl = assertLoopbackUrl(config.cdpWsUrl || process.env.ISLES_CDP_WS, 'ws:');
  const apiUrl = config.apiUrl || process.env.ISLES_API_URL || null;
  const apiToken = config.apiToken || process.env.ISLES_API_TOKEN || null;
  const profileId = config.profileId || process.env.ISLES_PROFILE_ID || null;
  const artifactsDir = path.resolve(config.artifactsDir || process.env.ISLES_ARTIFACTS_DIR || process.cwd());
  await fs.mkdir(artifactsDir, { recursive: true });

  const browserConn = new NativeCdpConnection(cdpWsUrl);
  const recordedArtifacts = [];

  const artifactPath = (relativeName) => {
    const clean = String(relativeName || '').trim();
    if (!clean) {
      throw new Error('Artifact filename must not be empty.');
    }
    const resolved = path.resolve(artifactsDir, clean);
    const rel = path.relative(artifactsDir, resolved);
    if (!rel || rel.startsWith('..') || path.isAbsolute(rel)) {
      throw new Error(`Artifact path escapes artifacts directory: '${relativeName}'`);
    }
    if (!recordedArtifacts.includes(resolved)) {
      recordedArtifacts.push(resolved);
    }
    return resolved;
  };

  const connectionNonce = crypto.randomUUID().replace(/-/g, '');

  const apiCall = async (method, route, body, extraHeaders = {}) => {
    if (!apiUrl || !apiToken) {
      return null;
    }
    const endpoint = assertLoopbackUrl(`${apiUrl.replace(/\/$/, '')}${route}`, 'http:');
    const headers = { Authorization: `Bearer ${apiToken}`, ...extraHeaders };
    let payload;
    if (body !== undefined) {
      headers['Content-Type'] = 'application/json';
      payload = JSON.stringify(body);
    }
    const resp = await fetch(endpoint, { method, headers, body: payload });
    if (!resp.ok) {
      const txt = await resp.text();
      throw new Error(`Isles API ${method} ${route} failed (${resp.status}): ${txt}`);
    }
    return await resp.json();
  };

  const issueManagedCapability = async (targetProfileId) => {
    const cap = await apiCall(
      'POST',
      '/api/v1/capabilities/issue',
      {
        profileId: targetProfileId,
        audience: 'api',
        maxTier: 'tier1',
        interactiveAuthorized: false,
        ttlSeconds: 30,
      },
      { 'X-Isles-Connection-Nonce': connectionNonce }
    );
    return cap?.token || null;
  };

  let driver = 'cdp-native';
  let browser = null;
  let context = null;
  let page = null;
  const nativePages = [];

  const pw = config.preferNativeCdp ? null : await tryLoadPlaywright(config.scriptPath || process.argv[1]);
  if (pw) {
    driver = 'playwright';
    browser = await pw.chromium.connectOverCDP(cdpHttpUrl);
    context = browser.contexts()[0] || await browser.newContext();
    page = context.pages()[0] || await context.newPage();
  } else {
    const listResp = await fetch(`${cdpHttpUrl.replace(/\/$/, '')}/json/list`);
    if (!listResp.ok) {
      throw new Error(`Failed to query CDP targets at ${cdpHttpUrl}/json/list`);
    }
    const targets = await listResp.json();
    let pageTarget = targets.find((t) => t.type === 'page' && t.webSocketDebuggerUrl && !String(t.url || '').startsWith('devtools://'));
    if (!pageTarget) {
      const createdResp = await fetch(`${cdpHttpUrl.replace(/\/$/, '')}/json/new?about:blank`, { method: 'PUT' });
      if (!createdResp.ok) {
        throw new Error('Failed to create initial CDP page target.');
      }
      pageTarget = await createdResp.json();
    }
    page = new NativeCdpPage(pageTarget, cdpHttpUrl);
    nativePages.push(page);
    context = {
      pages: () => [...nativePages],
      async newPage() {
        const resp = await fetch(`${cdpHttpUrl.replace(/\/$/, '')}/json/new?about:blank`, { method: 'PUT' });
        if (!resp.ok) {
          throw new Error('Failed to open new CDP tab.');
        }
        const t = await resp.json();
        const p = new NativeCdpPage(t, cdpHttpUrl);
        nativePages.push(p);
        return p;
      },
      async cookies() {
        const res = await browserConn.send('Storage.getCookies', {});
        return res.cookies || [];
      },
      async addCookies(cookies) {
        await browserConn.send('Storage.setCookies', { cookies });
      },
    };
  }

  const isles = {
    session: {
      profileId,
      cdpHttpUrl,
      cdpWsUrl,
      driver,
      artifactsDir,
    },
    artifactPath,
    getRecordedArtifacts: () => [...recordedArtifacts],
    async observe(options = {}) {
      if (apiUrl && apiToken && profileId) {
        const capToken = await issueManagedCapability(profileId);
        return await apiCall(
          'POST',
          `/api/v1/sessions/${profileId}/observe`,
          {
            targetId: options.targetId || null,
            includeScreenshot: Boolean(options.screenshot),
          },
          {
            'X-Isles-Capability': capToken || '',
            'X-Isles-Connection-Nonce': connectionNonce,
          }
        );
      }
      const data = await page.evaluate(() => {
        const selector = 'a[href],button,input,textarea,select,[role="button"],[role="link"]';
        const nodes = Array.from(document.querySelectorAll(selector)).slice(0, 80);
        return {
          url: String(window.location.href || ''),
          title: String(document.title || ''),
          readyState: String(document.readyState || ''),
          viewportWidth: Number(window.innerWidth || 0),
          viewportHeight: Number(window.innerHeight || 0),
          textSnippet: (document.body?.innerText || '').replace(/\s+/g, ' ').trim().slice(0, 2000),
          elements: nodes.map((el, index) => {
            const rect = el.getBoundingClientRect();
            return {
              index,
              tag: el.tagName.toLowerCase(),
              text: (el.innerText || el.textContent || el.getAttribute('aria-label') || '').replace(/\s+/g, ' ').trim().slice(0, 120),
              id: el.id || null,
              name: el.getAttribute('name') || null,
              href: el.tagName === 'A' ? (el.getAttribute('href') || null) : null,
              visible: rect.width > 0 && rect.height > 0,
            };
          }),
        };
      });
      if (options.screenshot) {
        const buf = await page.screenshot({});
        data.screenshotBase64 = Buffer.from(buf).toString('base64');
      }
      return data;
    },
    cookies: {
      async export() {
        const res = await browserConn.send('Storage.getCookies', {});
        return res.cookies || [];
      },
      async import(cookies) {
        if (!Array.isArray(cookies)) {
          throw new Error('cookies.import expects an array of cookie objects.');
        }
        await browserConn.send('Storage.setCookies', { cookies });
        return cookies.length;
      },
    },
    async cdp(method, params = {}) {
      return await browserConn.send(method, params);
    },
  };

  const dispose = async () => {
    for (const p of nativePages) {
      await p.close();
    }
    await browserConn.close();
    if (browser && typeof browser.close === 'function') {
      // Playwright connectOverCDP().close() disconnects without terminating the external browser process.
      await browser.close();
    }
  };

  return { page, context, browser, isles, expect, dispose };
}
