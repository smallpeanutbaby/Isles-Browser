using System.Text;

namespace IslesBrowser.Infrastructure.Networking;

/// <summary>
/// 存放离线指纹自检页、Dedicated Worker 探测脚本与同源 Iframe 探测页的嵌入式静态字节载荷。
/// 全程零外链、零第三方 CDN 资源，保证在完全离线环境与严格 CSP 下可稳定运行。
/// </summary>
internal static class CheckupPageAssets
{
    private const string WorkerJsTemplate = """
self.onmessage = async () => {
  const result = {
    userAgent: navigator.userAgent || '',
    platform: navigator.platform || '',
    languages: Array.isArray(navigator.languages) ? navigator.languages.join(', ') : '',
    hardwareConcurrency: navigator.hardwareConcurrency ?? null,
    deviceMemory: navigator.deviceMemory ?? null,
    timezone: '',
    locale: '',
    webglVendor: 'N/A',
    webglRenderer: 'N/A',
  };

  try {
    const resolved = Intl.DateTimeFormat().resolvedOptions();
    result.timezone = resolved.timeZone || '';
    result.locale = resolved.locale || '';
  } catch (_) {}

  try {
    if (typeof OffscreenCanvas !== 'undefined') {
      const oc = new OffscreenCanvas(64, 64);
      const gl = oc.getContext('webgl2') || oc.getContext('webgl');
      if (gl) {
        const ext = gl.getExtension('WEBGL_debug_renderer_info');
        result.webglVendor = ext ? String(gl.getParameter(ext.UNMASKED_VENDOR_WEBGL) || '') : String(gl.getParameter(gl.VENDOR) || '');
        result.webglRenderer = ext ? String(gl.getParameter(ext.UNMASKED_RENDERER_WEBGL) || '') : String(gl.getParameter(gl.RENDERER) || '');
      }
    }
  } catch (_) {}

  self.postMessage(result);
};
""";

    private const string FrameHtmlTemplate = """
<!doctype html>
<html>
<head><meta charset="utf-8"><title>Isles Checkup Frame</title></head>
<body>
<script>
(() => {
  const result = {
    userAgent: navigator.userAgent || '',
    platform: navigator.platform || '',
    languages: Array.isArray(navigator.languages) ? navigator.languages.join(', ') : '',
    hardwareConcurrency: navigator.hardwareConcurrency ?? null,
    deviceMemory: navigator.deviceMemory ?? null,
    timezone: '',
    locale: '',
    webglVendor: 'N/A',
    webglRenderer: 'N/A',
  };

  try {
    const resolved = Intl.DateTimeFormat().resolvedOptions();
    result.timezone = resolved.timeZone || '';
    result.locale = resolved.locale || '';
  } catch (_) {}

  try {
    const canvas = document.createElement('canvas');
    const gl = canvas.getContext('webgl2') || canvas.getContext('webgl');
    if (gl) {
      const ext = gl.getExtension('WEBGL_debug_renderer_info');
      result.webglVendor = ext ? String(gl.getParameter(ext.UNMASKED_VENDOR_WEBGL) || '') : String(gl.getParameter(gl.VENDOR) || '');
      result.webglRenderer = ext ? String(gl.getParameter(ext.UNMASKED_RENDERER_WEBGL) || '') : String(gl.getParameter(gl.RENDERER) || '');
    }
  } catch (_) {}

  window.parent.postMessage({ type: 'isles-frame-probe', payload: result }, window.location.origin);
})();
</script>
</body>
</html>
""";

    private const string CheckupHtmlTemplate = """
<!doctype html>
<html lang="zh-CN">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>Isles Browser · Offline Fingerprint Checkup</title>
<style>
  :root {
    --bg: #ffffff;
    --surface: #ffffff;
    --muted: #f7f7f8;
    --fg: #111113;
    --fg-sec: #52525b;
    --fg-muted: #71717a;
    --border: #e4e4e7;
    --pass-bg: #ecfdf5;
    --pass-fg: #047857;
    --pass-bd: #a7f3d0;
    --warn-bg: #fffbeb;
    --warn-fg: #b45309;
    --warn-bd: #fde68a;
    --info-bg: #f4f4f5;
    --info-fg: #3f3f46;
    --info-bd: #e4e4e7;
    --mono: ui-monospace, SFMono-Regular, Menlo, Consolas, monospace;
  }
  [data-theme="dark"] {
    --bg: #111113;
    --surface: #18181b;
    --muted: #202024;
    --fg: #f4f4f5;
    --fg-sec: #d4d4d8;
    --fg-muted: #a1a1aa;
    --border: #27272a;
    --pass-bg: #052e16;
    --pass-fg: #6ee7b7;
    --pass-bd: #065f46;
    --warn-bg: #451a03;
    --warn-fg: #fcd34d;
    --warn-bd: #92400e;
    --info-bg: #27272a;
    --info-fg: #d4d4d8;
    --info-bd: #3f3f46;
  }
  * { box-sizing: border-box; }
  body {
    margin: 0;
    background: var(--bg);
    color: var(--fg);
    font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", "Microsoft YaHei", sans-serif;
    font-size: 13px;
    line-height: 1.5;
  }
  .wrap { max-width: 1080px; margin: 0 auto; padding: 28px 24px 48px; }
  .top {
    display: flex; align-items: flex-start; justify-content: space-between;
    gap: 16px; flex-wrap: wrap; padding-bottom: 18px; border-bottom: 1px solid var(--border);
  }
  .brand { display: flex; align-items: center; gap: 12px; }
  .logo {
    width: 34px; height: 34px; border-radius: 9px; border: 1px solid var(--border);
    background: var(--muted); display: flex; align-items: center; justify-content: center;
    font-weight: 700; font-size: 14px;
  }
  h1 { margin: 0; font-size: 19px; font-weight: 700; letter-spacing: -0.01em; }
  .sub { margin: 2px 0 0; font-size: 12px; color: var(--fg-muted); }
  .controls { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; }
  button {
    height: 32px; padding: 0 12px; border-radius: 8px; border: 1px solid var(--border);
    background: var(--surface); color: var(--fg); font-size: 12px; font-weight: 500;
    cursor: pointer;
  }
  button:hover { background: var(--muted); }
  button.primary { background: var(--fg); color: var(--bg); border-color: var(--fg); }
  button.primary:hover { opacity: 0.9; }
  .summary {
    display: grid; grid-template-columns: repeat(auto-fit, minmax(160px, 1fr));
    gap: 12px; margin: 18px 0 22px;
  }
  .stat {
    min-width: 0; padding: 14px 16px; border-radius: 10px; border: 1px solid var(--border);
    background: var(--surface);
  }
  .stat-k { font-size: 11px; color: var(--fg-muted); text-transform: uppercase; letter-spacing: 0.04em; }
  .stat-v { font-size: 22px; font-weight: 700; margin-top: 4px; overflow-wrap: anywhere; }
  .card {
    border: 1px solid var(--border); border-radius: 12px; background: var(--surface);
    margin-bottom: 16px; overflow: hidden;
  }
  .card-head {
    display: flex; align-items: center; justify-content: space-between; gap: 12px;
    padding: 13px 18px; border-bottom: 1px solid var(--border); background: var(--muted);
  }
  .card-title { font-size: 13px; font-weight: 600; }
  .card-body { padding: 14px 18px; }
  .badge {
    display: inline-flex; align-items: center; padding: 2px 9px; border-radius: 999px;
    font-size: 11px; font-weight: 600; border: 1px solid transparent; white-space: nowrap;
  }
  .badge-pass { background: var(--pass-bg); color: var(--pass-fg); border-color: var(--pass-bd); }
  .badge-warn { background: var(--warn-bg); color: var(--warn-fg); border-color: var(--warn-bd); }
  .badge-info { background: var(--info-bg); color: var(--info-fg); border-color: var(--info-bd); }
  table { width: 100%; border-collapse: collapse; font-size: 12px; }
  th, td { text-align: left; padding: 8px 10px; border-bottom: 1px solid var(--border); vertical-align: top; }
  th { color: var(--fg-muted); font-weight: 500; }
  tr:last-child td { border-bottom: none; }
  .mono { font-family: var(--mono); word-break: break-all; font-size: 11.5px; color: var(--fg-sec); }
  .grid2 { display: grid; grid-template-columns: repeat(auto-fit, minmax(340px, 1fr)); gap: 16px; }
  .kv { display: flex; justify-content: space-between; gap: 12px; padding: 6px 0; border-bottom: 1px solid var(--border); }
  .kv:last-child { border-bottom: none; }
  .kv-k { color: var(--fg-muted); flex-shrink: 0; }
  .kv-v { text-align: right; font-family: var(--mono); font-size: 11.5px; word-break: break-all; }
  #measure-probe {
    position: fixed; left: -9999px; top: -9999px; visibility: hidden;
    font: 16px Arial, sans-serif; white-space: nowrap; display: inline-block;
  }
  #probe-frame { display: none; }
</style>
</head>
<body>
<div class="wrap">
  <div class="top">
    <div class="brand">
      <div class="logo">IB</div>
      <div>
        <h1 id="t-title">Isles Browser 离线指纹自检</h1>
        <p class="sub" id="t-sub">本地回环安全上下文（127.0.0.1）· 零外部请求</p>
      </div>
    </div>
    <div class="controls">
      <button id="btn-lang">EN</button>
      <button id="btn-theme">Dark</button>
      <button id="btn-copy">复制 JSON 报告</button>
      <button id="btn-rerun" class="primary">重新检测</button>
    </div>
  </div>

  <div class="summary">
    <div class="stat"><div class="stat-k" id="t-stat-profile">当前环境</div><div class="stat-v" id="v-profile" style="font-size:15px;margin-top:8px;">—</div></div>
    <div class="stat"><div class="stat-k" id="t-stat-pass">通过项</div><div class="stat-v" id="v-pass">0</div></div>
    <div class="stat"><div class="stat-k" id="t-stat-warn">告警项</div><div class="stat-v" id="v-warn">0</div></div>
    <div class="stat"><div class="stat-k" id="t-stat-info">参考项</div><div class="stat-v" id="v-info">0</div></div>
    <div class="stat"><div class="stat-k" id="t-stat-ctx">安全上下文</div><div class="stat-v" id="v-ctx" style="font-size:15px;margin-top:8px;">—</div></div>
  </div>

  <div class="card">
    <div class="card-head">
      <span class="card-title" id="t-c1">1. 主文档 / Dedicated Worker / 同源 Iframe 一致性矩阵</span>
      <span class="badge badge-info" id="b-c1">...</span>
    </div>
    <div class="card-body">
      <table>
        <thead>
          <tr>
            <th id="t-th-field" style="width:160px;">属性</th>
            <th>Main Frame</th>
            <th>Worker</th>
            <th>Iframe</th>
            <th id="t-th-status" style="width:84px;">结论</th>
          </tr>
        </thead>
        <tbody id="matrix-body"></tbody>
      </table>
    </div>
  </div>

  <div class="grid2">
    <div class="card">
      <div class="card-head">
        <span class="card-title" id="t-c2">2. WebGL 与 WebGPU 适配器对齐（isles-0017）</span>
        <span class="badge badge-info" id="b-c2">...</span>
      </div>
      <div class="card-body" id="body-c2"></div>
    </div>

    <div class="card">
      <div class="card-head">
        <span class="card-title" id="t-c3">3. Canvas 2D 读回确定性</span>
        <span class="badge badge-info" id="b-c3">...</span>
      </div>
      <div class="card-body" id="body-c3"></div>
    </div>

    <div class="card">
      <div class="card-head">
        <span class="card-title" id="t-c4">4. ClientRects 与 measureText 字形宽度对齐（isles-0018）</span>
        <span class="badge badge-info" id="b-c4">...</span>
      </div>
      <div class="card-body" id="body-c4"></div>
    </div>

    <div class="card">
      <div class="card-head">
        <span class="card-title" id="t-c5">5. WebRTC 本地候选与内网 IP 泄露检测</span>
        <span class="badge badge-info" id="b-c5">...</span>
      </div>
      <div class="card-body" id="body-c5"></div>
    </div>
  </div>

  <div class="card">
    <div class="card-head">
      <span class="card-title" id="t-c6">6. 自动化痕迹、Client Hints、屏幕、语音与字体信号</span>
      <span class="badge badge-info" id="b-c6">...</span>
    </div>
    <div class="card-body" id="body-c6"></div>
  </div>
</div>

<span id="measure-probe"></span>
<iframe id="probe-frame" src="/frame"></iframe>

<script>
(() => {
  const params = new URLSearchParams(window.location.search);
  let lang = params.get('lang') === 'en-US' ? 'en-US' : 'zh-CN';
  const profileName = params.get('profile') || '';
  const initialTheme = params.get('theme') || (window.matchMedia('(prefers-color-scheme: dark)').matches ? 'dark' : 'light');
  document.documentElement.setAttribute('data-theme', initialTheme === 'dark' ? 'dark' : 'light');

  const I18N = {
    'zh-CN': {
      title: 'Isles Browser 离线指纹自检',
      sub: '本地回环安全上下文（127.0.0.1）· 零外部网络请求',
      copy: '复制 JSON 报告',
      copied: '已复制 JSON',
      rerun: '重新检测',
      statProfile: '当前环境',
      statPass: '通过项',
      statWarn: '告警项',
      statInfo: '参考项',
      statCtx: '安全上下文',
      defaultProfile: '本地隔离环境',
      c1: '1. 主文档 / Dedicated Worker / 同源 Iframe 一致性矩阵',
      c2: '2. WebGL 与 WebGPU 适配器对齐（isles-0017）',
      c3: '3. Canvas 2D 读回确定性',
      c4: '4. ClientRects 与 measureText 字形宽度对齐（isles-0018）',
      c5: '5. WebRTC 本地候选与内网 IP 泄露检测',
      c6: '6. 自动化痕迹、Client Hints、屏幕、语音与字体信号',
      thField: '属性',
      thStatus: '结论',
      pass: '通过',
      warn: '异常',
      info: '参考',
      themeDark: '深色',
      themeLight: '浅色',
      secure: '安全 (127.0.0.1)',
      insecure: '不安全',
      unavailable: '不可用',
      available: '可用',
      timedOut: '超时',
      missingContext: '超时 / 不可用',
      error: '错误：',
      yes: '是',
      no: '否',
      none: '无 (0)',
      webglVendor: 'WebGL 厂商',
      webglRenderer: 'WebGL 渲染器',
      webgpuSupported: '支持 WebGPU',
      webgpuVendor: 'WebGPU 厂商',
      webgpuDevice: 'WebGPU 架构 / 设备',
      run1: '第 1 次',
      run2: '第 2 次',
      quantized: '1/64px 量化目标',
      delta: '|差值|',
      iceCount: '收集到的 ICE 候选数',
      exposedIps: '暴露的本机地址',
      sampleCandidate: '候选示例',
      markers: '自动化痕迹（window / document）',
      clientHints: 'Client Hints（高熵）',
      display: '屏幕与 DPR',
      voices: '语音数量（speechSynthesis）',
      pdfViewer: '内置 PDF 查看器',
      fonts: '检出的本地字体',
    },
    'en-US': {
      title: 'Isles Browser Offline Fingerprint Checkup',
      sub: 'Local loopback Secure Context (127.0.0.1) · Zero external requests',
      copy: 'Copy JSON Report',
      copied: 'Copied JSON',
      rerun: 'Re-run Checks',
      statProfile: 'Profile',
      statPass: 'Passed',
      statWarn: 'Warnings',
      statInfo: 'Informational',
      statCtx: 'Secure Context',
      defaultProfile: 'Isolated Profile',
      c1: '1. Main Frame / Dedicated Worker / Same-Origin Iframe Consistency',
      c2: '2. WebGL vs WebGPU Adapter Parity (isles-0017)',
      c3: '3. Canvas 2D Readback Determinism',
      c4: '4. ClientRects vs canvas.measureText() Parity (isles-0018)',
      c5: '5. WebRTC Local Candidate & LAN IP Leak Audit',
      c6: '6. Automation Markers, Client Hints, Display, Speech & Fonts',
      thField: 'Signal',
      thStatus: 'Result',
      pass: 'PASS',
      warn: 'WARN',
      info: 'INFO',
      themeDark: 'Dark',
      themeLight: 'Light',
      secure: 'Secure (127.0.0.1)',
      insecure: 'Insecure',
      unavailable: 'Unavailable',
      available: 'Available',
      timedOut: 'Timed out',
      missingContext: 'TIMEOUT / UNAVAILABLE',
      error: 'Error: ',
      yes: 'Yes',
      no: 'No',
      none: 'None (0)',
      webglVendor: 'WebGL Vendor',
      webglRenderer: 'WebGL Renderer',
      webgpuSupported: 'WebGPU Supported',
      webgpuVendor: 'WebGPU Vendor',
      webgpuDevice: 'WebGPU Arch / Device',
      run1: 'Run 1',
      run2: 'Run 2',
      quantized: '1/64px Quantized Target',
      delta: '|Delta|',
      iceCount: 'ICE Candidates Observed',
      exposedIps: 'Exposed Local Addresses',
      sampleCandidate: 'Sample Candidate',
      markers: 'Automation Window/Doc Markers',
      clientHints: 'Client Hints (High Entropy)',
      display: 'Display & DPR',
      voices: 'speechSynthesis Voices',
      pdfViewer: 'PDF Viewer Enabled',
      fonts: 'Checked Local Fonts',
    },
  };

  let lastReport = null;

  function applyLocaleText() {
    const t = I18N[lang];
    document.documentElement.lang = lang;
    document.getElementById('t-title').textContent = t.title;
    document.getElementById('t-sub').textContent = t.sub;
    document.getElementById('btn-lang').textContent = lang === 'zh-CN' ? 'EN' : '中文';
    document.getElementById('btn-theme').textContent = document.documentElement.getAttribute('data-theme') === 'dark' ? t.themeLight : t.themeDark;
    document.getElementById('btn-copy').textContent = t.copy;
    document.getElementById('btn-rerun').textContent = t.rerun;
    document.getElementById('t-stat-profile').textContent = t.statProfile;
    document.getElementById('t-stat-pass').textContent = t.statPass;
    document.getElementById('t-stat-warn').textContent = t.statWarn;
    document.getElementById('t-stat-info').textContent = t.statInfo;
    document.getElementById('t-stat-ctx').textContent = t.statCtx;
    document.getElementById('v-profile').textContent = profileName || t.defaultProfile;
    document.getElementById('t-c1').textContent = t.c1;
    document.getElementById('t-c2').textContent = t.c2;
    document.getElementById('t-c3').textContent = t.c3;
    document.getElementById('t-c4').textContent = t.c4;
    document.getElementById('t-c5').textContent = t.c5;
    document.getElementById('t-c6').textContent = t.c6;
    document.getElementById('t-th-field').textContent = t.thField;
    document.getElementById('t-th-status').textContent = t.thStatus;
  }

  function setBadge(id, status) {
    const el = document.getElementById(id);
    const t = I18N[lang];
    el.className = 'badge badge-' + status;
    el.textContent = status === 'pass' ? t.pass : (status === 'warn' ? t.warn : t.info);
  }

  function renderKvList(containerId, rows) {
    const host = document.getElementById(containerId);
    host.textContent = '';
    for (const [k, v] of rows) {
      const row = document.createElement('div');
      row.className = 'kv';
      const dk = document.createElement('span');
      dk.className = 'kv-k';
      dk.textContent = k;
      const dv = document.createElement('span');
      dv.className = 'kv-v';
      dv.textContent = String(v);
      row.appendChild(dk);
      row.appendChild(dv);
      host.appendChild(row);
    }
  }

  function fnv1aHex(bytes) {
    let hash = 0x811c9dc5;
    for (let i = 0; i < bytes.length; i++) {
      hash ^= bytes[i];
      hash = Math.imul(hash, 0x01000193);
    }
    return (hash >>> 0).toString(16).padStart(8, '0');
  }

  function strHashHex(str) {
    const enc = new TextEncoder().encode(str);
    return fnv1aHex(enc);
  }

  function probeMainFrame() {
    const res = {
      userAgent: navigator.userAgent || '',
      platform: navigator.platform || '',
      languages: Array.isArray(navigator.languages) ? navigator.languages.join(', ') : '',
      hardwareConcurrency: navigator.hardwareConcurrency ?? null,
      deviceMemory: navigator.deviceMemory ?? null,
      timezone: '',
      locale: '',
      webglVendor: 'N/A',
      webglRenderer: 'N/A',
    };
    try {
      const r = Intl.DateTimeFormat().resolvedOptions();
      res.timezone = r.timeZone || '';
      res.locale = r.locale || '';
    } catch (_) {}
    try {
      const canvas = document.createElement('canvas');
      const gl = canvas.getContext('webgl2') || canvas.getContext('webgl');
      if (gl) {
        const ext = gl.getExtension('WEBGL_debug_renderer_info');
        res.webglVendor = ext ? String(gl.getParameter(ext.UNMASKED_VENDOR_WEBGL) || '') : String(gl.getParameter(gl.VENDOR) || '');
        res.webglRenderer = ext ? String(gl.getParameter(ext.UNMASKED_RENDERER_WEBGL) || '') : String(gl.getParameter(gl.RENDERER) || '');
      }
    } catch (_) {}
    return res;
  }

  function probeWorker() {
    return new Promise((resolve) => {
      let settled = false;
      let worker = null;
      let timer = null;
      function finish(val) {
        if (settled) return;
        settled = true;
        if (timer !== null) {
          clearTimeout(timer);
          timer = null;
        }
        if (worker !== null) {
          try { worker.terminate(); } catch (_) {}
          worker = null;
        }
        resolve(val);
      }
      timer = setTimeout(() => finish(null), 2500);
      try {
        worker = new Worker('/worker.js');
        worker.onmessage = (e) => finish(e.data);
        worker.onerror = () => finish(null);
        worker.postMessage('probe');
      } catch (_) {
        finish(null);
      }
    });
  }

  function probeIframe() {
    return new Promise((resolve) => {
      let settled = false;
      const timer = setTimeout(() => {
        if (!settled) { settled = true; window.removeEventListener('message', onMsg); resolve(null); }
      }, 2500);
      function onMsg(evt) {
        if (evt.origin !== window.location.origin) return;
        if (evt.data && evt.data.type === 'isles-frame-probe' && !settled) {
          settled = true;
          clearTimeout(timer);
          window.removeEventListener('message', onMsg);
          resolve(evt.data.payload);
        }
      }
      window.addEventListener('message', onMsg);
      const frame = document.getElementById('probe-frame');
      frame.src = '/frame?t=' + Date.now();
    });
  }

  function drawCanvasProbe() {
    const c = document.createElement('canvas');
    c.width = 280;
    c.height = 68;
    const ctx = c.getContext('2d');
    const grad = ctx.createLinearGradient(0, 0, 280, 0);
    grad.addColorStop(0, '#1f2937');
    grad.addColorStop(0.5, '#0f766e');
    grad.addColorStop(1, '#3b82f6');
    ctx.fillStyle = grad;
    ctx.fillRect(0, 0, 280, 68);
    ctx.beginPath();
    ctx.arc(46, 34, 20, 0, Math.PI * 2);
    ctx.fillStyle = 'rgba(255,255,255,0.28)';
    ctx.fill();
    ctx.font = '15px Arial, sans-serif';
    ctx.fillStyle = '#ffffff';
    ctx.fillText('Isles Browser 0123456789', 76, 30);
    ctx.fillStyle = '#fde68a';
    ctx.fillText('Canvas Readback Audit', 76, 50);
    const img = ctx.getImageData(0, 0, c.width, c.height);
    return {
      imageDataHash: fnv1aHex(img.data),
      dataUrlHash: strHashHex(c.toDataURL('image/png')),
    };
  }

  async function probeWebGpu() {
    if (!navigator.gpu) return { supported: false };
    try {
      const adapter = await navigator.gpu.requestAdapter();
      if (!adapter) return { supported: true, adapter: null };
      const info = adapter.info || (adapter.requestAdapterInfo ? await adapter.requestAdapterInfo() : {});
      return {
        supported: true,
        vendor: info.vendor || '',
        architecture: info.architecture || '',
        device: info.device || '',
        description: info.description || '',
      };
    } catch (err) {
      return { supported: true, error: String(err) };
    }
  }

  function extractVendorFamily(text) {
    const s = String(text || '').toLowerCase();
    if (s.includes('nvidia') || s.includes('geforce') || s.includes('rtx') || s.includes('gtx')) return 'nvidia';
    if (s.includes('amd') || s.includes('radeon') || s.includes('ati')) return 'amd';
    if (s.includes('intel')) return 'intel';
    if (s.includes('apple')) return 'apple';
    if (s.includes('google') || s.includes('swiftshader')) return 'google';
    return s.trim();
  }

  function probeClientRectsParity() {
    const sample = 'Isles Browser 0123456789 WMi@#';
    const span = document.getElementById('measure-probe');
    span.textContent = sample;
    const domWidth = span.getBoundingClientRect().width;
    const canvas = document.createElement('canvas');
    const ctx = canvas.getContext('2d');
    ctx.font = '16px Arial, sans-serif';
    const rawMeasure = ctx.measureText(sample).width;
    const quantized = Math.ceil(rawMeasure * 64) / 64;
    const delta = Math.abs(domWidth - quantized);
    return { sample, domWidth, rawMeasure, quantized, delta };
  }

  function probeWebRtc() {
    return new Promise((resolve) => {
      if (typeof RTCPeerConnection === 'undefined') {
        resolve({ available: false, timedOut: false, candidates: [], exposedIps: [] });
        return;
      }
      const candidates = [];
      const exposed = new Set();
      const privateIpRe = /\b(?:10\.\d{1,3}\.\d{1,3}\.\d{1,3}|192\.168\.\d{1,3}\.\d{1,3}|172\.(?:1[6-9]|2\d|3[01])\.\d{1,3}\.\d{1,3})\b/g;
      let pc = null;
      let finished = false;
      let timer = null;
      function settle(outcome) {
        if (finished) return;
        finished = true;
        if (timer !== null) {
          clearTimeout(timer);
          timer = null;
        }
        try { pc && pc.close(); } catch (_) {}
        resolve(outcome);
      }
      timer = setTimeout(() => settle({ available: true, timedOut: true, candidates, exposedIps: Array.from(exposed) }), 850);
      try {
        pc = new RTCPeerConnection({ iceServers: [] });
        pc.createDataChannel('isles-audit');
        pc.onicecandidate = (evt) => {
          if (!evt.candidate) {
            settle({ available: true, timedOut: false, candidates, exposedIps: Array.from(exposed) });
            return;
          }
          const c = evt.candidate.candidate || '';
          candidates.push(c);
          for (const ip of c.match(privateIpRe) || []) exposed.add(ip);

          // candidate:<foundation> <component> <protocol> <priority> <address> <port> typ <type> [raddr <address> ...]
          // Chrome masks host addresses with an mDNS name, so any literal IP here belongs to this machine.
          const parts = c.split(' ');
          if (parts[7] === 'host' && parts[4] && !parts[4].endsWith('.local')) exposed.add(parts[4]);
          const related = parts.indexOf('raddr') > 0 ? parts[parts.indexOf('raddr') + 1] : '';
          if (related && related !== '0.0.0.0' && related !== '::') exposed.add(related);
        };
        Promise.resolve(pc.createOffer())
          .then((offer) => pc.setLocalDescription(offer))
          .catch((err) => settle({ available: true, timedOut: false, error: String(err), candidates, exposedIps: Array.from(exposed) }));
      } catch (err) {
        settle({ available: true, timedOut: false, error: String(err), candidates: [], exposedIps: [] });
      }
    });
  }

  function countVoices() {
    return new Promise((resolve) => {
      if (typeof speechSynthesis === 'undefined' || !speechSynthesis.getVoices) {
        resolve(0);
        return;
      }
      const initial = speechSynthesis.getVoices().length;
      if (initial > 0) {
        resolve(initial);
        return;
      }
      // The voice list loads asynchronously; the first call often returns nothing.
      const done = () => {
        clearTimeout(timer);
        speechSynthesis.removeEventListener('voiceschanged', done);
        resolve(speechSynthesis.getVoices().length);
      };
      const timer = setTimeout(done, 1000);
      speechSynthesis.addEventListener('voiceschanged', done);
    });
  }

  async function probeAutomationAndEnv() {
    const webdriver = Boolean(navigator.webdriver);
    const markers = [];
    for (const key of Object.keys(window)) {
      if (/^cdc_|__webdriver|__playwright|__puppeteer|domAutomation/i.test(key)) markers.push('window.' + key);
    }
    for (const key of Object.keys(document)) {
      if (/^cdc_|__webdriver/i.test(key)) markers.push('document.' + key);
    }

    let uad = 'N/A';
    try {
      if (navigator.userAgentData && navigator.userAgentData.getHighEntropyValues) {
        const he = await navigator.userAgentData.getHighEntropyValues(['architecture', 'bitness', 'platformVersion', 'uaFullVersion']);
        uad = [he.architecture, he.bitness ? he.bitness + 'bit' : '', he.platformVersion, he.uaFullVersion].filter(Boolean).join(' · ');
      }
    } catch (_) {}

    let voicesCount = 0;
    try {
      voicesCount = await countVoices();
    } catch (_) {}

    const fontsToCheck = ['Segoe UI', 'Arial', 'Consolas', 'Microsoft YaHei', 'PingFang SC'];
    const availableFonts = [];
    try {
      // document.fonts.check() also returns true for fonts that are not installed, so compare rendered widths instead.
      const ctx = document.createElement('canvas').getContext('2d');
      const widthOf = (family) => {
        ctx.font = '48px ' + family;
        return ctx.measureText('mmmmmlli 0123').width;
      };
      for (const f of fontsToCheck) {
        const differs = (fallback) => Math.abs(widthOf('"' + f + '", ' + fallback) - widthOf(fallback)) > 0.5;
        if (differs('monospace') || differs('serif')) availableFonts.push(f);
      }
    } catch (_) {}

    return {
      webdriver,
      markers,
      uad,
      screen: `${screen.width}x${screen.height} (avail ${screen.availWidth}x${screen.availHeight}, dpr=${window.devicePixelRatio})`,
      voicesCount,
      pdfViewer: Boolean(navigator.pdfViewerEnabled),
      fonts: availableFonts.join(', ') || 'N/A',
    };
  }

  async function runAll() {
    applyLocaleText();
    const t = I18N[lang];
    document.getElementById('v-ctx').textContent = window.isSecureContext ? t.secure : t.insecure;

    let passCount = 0;
    let warnCount = 0;
    let infoCount = 0;
    const record = (badgeId, status) => {
      setBadge(badgeId, status);
      if (status === 'pass') passCount++;
      else if (status === 'warn') warnCount++;
      else infoCount++;
    };

    const main = probeMainFrame();
    const [worker, frame, gpu, webrtc, env] = await Promise.all([
      probeWorker(),
      probeIframe(),
      probeWebGpu(),
      probeWebRtc(),
      probeAutomationAndEnv(),
    ]);

    const fields = ['userAgent', 'platform', 'languages', 'hardwareConcurrency', 'deviceMemory', 'timezone', 'locale', 'webglVendor', 'webglRenderer'];
    const tbody = document.getElementById('matrix-body');
    tbody.textContent = '';
    const contextsComplete = Boolean(worker) && Boolean(frame);
    let matrixOk = contextsComplete;
    const readField = (source, name) => {
      const value = source[name] ?? '';
      return value === '' ? 'N/A' : String(value);
    };
    for (const f of fields) {
      const mv = readField(main, f);
      const wv = worker ? readField(worker, f) : t.missingContext;
      const fv = frame ? readField(frame, f) : t.missingContext;
      const aligned = contextsComplete && mv === wv && mv === fv;
      if (!aligned) matrixOk = false;

      const tr = document.createElement('tr');
      const cells = [f, mv, wv, fv];
      cells.forEach((val, idx) => {
        const td = document.createElement('td');
        if (idx > 0) td.className = 'mono';
        td.textContent = val;
        tr.appendChild(td);
      });
      const st = document.createElement('td');
      const b = document.createElement('span');
      b.className = 'badge ' + (aligned ? 'badge-pass' : 'badge-warn');
      b.textContent = aligned ? t.pass : t.warn;
      st.appendChild(b);
      tr.appendChild(st);
      tbody.appendChild(tr);
    }
    record('b-c1', matrixOk ? 'pass' : 'warn');

    const glFamily = extractVendorFamily(main.webglVendor + ' ' + main.webglRenderer);
    const gpuFamily = gpu.supported && gpu.vendor ? extractVendorFamily(gpu.vendor + ' ' + gpu.device + ' ' + gpu.description) : '';
    let gpuStatus = 'info';
    if (gpu.supported && gpuFamily) {
      gpuStatus = glFamily === gpuFamily ? 'pass' : 'warn';
    }
    record('b-c2', gpuStatus);
    renderKvList('body-c2', [
      [t.webglVendor, main.webglVendor],
      [t.webglRenderer, main.webglRenderer],
      [t.webgpuSupported, gpu.supported ? t.yes : t.no],
      [t.webgpuVendor, gpu.vendor || (gpu.error ? gpu.error : 'N/A')],
      [t.webgpuDevice, [gpu.architecture, gpu.device].filter(Boolean).join(' · ') || 'N/A'],
    ]);

    const cRun1 = drawCanvasProbe();
    const cRun2 = drawCanvasProbe();
    const canvasStable = cRun1.imageDataHash === cRun2.imageDataHash && cRun1.dataUrlHash === cRun2.dataUrlHash;
    record('b-c3', canvasStable ? 'pass' : 'warn');
    renderKvList('body-c3', [
      ['getImageData() ' + t.run1, cRun1.imageDataHash],
      ['getImageData() ' + t.run2, cRun2.imageDataHash],
      ['toDataURL() ' + t.run1, cRun1.dataUrlHash],
      ['toDataURL() ' + t.run2, cRun2.dataUrlHash],
    ]);

    const rects = probeClientRectsParity();
    record('b-c4', rects.delta <= 1.0 ? 'pass' : 'warn');
    renderKvList('body-c4', [
      ['DOM getBoundingClientRect().width', rects.domWidth.toFixed(4) + ' px'],
      ['canvas.measureText().width', rects.rawMeasure.toFixed(4) + ' px'],
      [t.quantized, rects.quantized.toFixed(4) + ' px'],
      [t.delta, rects.delta.toFixed(4) + ' px'],
    ]);

    const rtcStatus = webrtc.exposedIps.length > 0
      ? 'warn'
      : ((!webrtc.available || webrtc.error || webrtc.timedOut) ? 'info' : 'pass');
    record('b-c5', rtcStatus);
    renderKvList('body-c5', [
      ['RTCPeerConnection', !webrtc.available ? t.unavailable : (webrtc.error ? t.error + webrtc.error : (webrtc.timedOut ? t.timedOut : t.available))],
      [t.iceCount, String(webrtc.candidates.length)],
      [t.exposedIps, webrtc.exposedIps.length === 0 ? t.none : webrtc.exposedIps.join(', ')],
      [t.sampleCandidate, webrtc.candidates[0] ? webrtc.candidates[0].slice(0, 72) : 'N/A'],
    ]);

    const autoClean = !env.webdriver && env.markers.length === 0;
    record('b-c6', autoClean ? 'pass' : 'warn');
    renderKvList('body-c6', [
      ['navigator.webdriver', String(env.webdriver)],
      [t.markers, env.markers.length === 0 ? t.none : env.markers.join(', ')],
      [t.clientHints, env.uad],
      [t.display, env.screen],
      [t.voices, String(env.voicesCount)],
      [t.pdfViewer, env.pdfViewer ? t.yes : t.no],
      [t.fonts, env.fonts],
    ]);

    document.getElementById('v-pass').textContent = String(passCount);
    document.getElementById('v-warn').textContent = String(warnCount);
    document.getElementById('v-info').textContent = String(infoCount);

    lastReport = {
      generatedAt: new Date().toISOString(),
      profile: profileName || null,
      secureContext: window.isSecureContext,
      passCount,
      warnCount,
      infoCount,
      main,
      worker,
      frame,
      webgpu: gpu,
      canvas: { run1: cRun1, run2: cRun2, stable: canvasStable },
      clientRects: rects,
      webrtc,
      env,
    };
  }

  document.getElementById('btn-lang').addEventListener('click', () => {
    lang = lang === 'zh-CN' ? 'en-US' : 'zh-CN';
    runAll();
  });

  document.getElementById('btn-theme').addEventListener('click', () => {
    const cur = document.documentElement.getAttribute('data-theme');
    document.documentElement.setAttribute('data-theme', cur === 'dark' ? 'light' : 'dark');
    applyLocaleText();
  });

  document.getElementById('btn-rerun').addEventListener('click', () => runAll());

  document.getElementById('btn-copy').addEventListener('click', async () => {
    if (!lastReport) return;
    try {
      await navigator.clipboard.writeText(JSON.stringify(lastReport, null, 2));
      const btn = document.getElementById('btn-copy');
      btn.textContent = I18N[lang].copied;
      setTimeout(() => { btn.textContent = I18N[lang].copy; }, 1600);
    } catch (_) {}
  });

  runAll();
})();
</script>
</body>
</html>
""";

    /// <summary>
    /// 获取离线自检主页面 HTML 的 UTF-8 字节数组。
    /// </summary>
    public static byte[] CheckupHtmlBytes { get; } = Encoding.UTF8.GetBytes(CheckupHtmlTemplate);

    /// <summary>
    /// 获取 Dedicated Worker 探测脚本的 UTF-8 字节数组。
    /// </summary>
    public static byte[] WorkerJsBytes { get; } = Encoding.UTF8.GetBytes(WorkerJsTemplate);

    /// <summary>
    /// 获取同源 Iframe 探测页 HTML 的 UTF-8 字节数组。
    /// </summary>
    public static byte[] FrameHtmlBytes { get; } = Encoding.UTF8.GetBytes(FrameHtmlTemplate);
}
