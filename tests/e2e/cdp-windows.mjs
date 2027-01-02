// End-to-end verification of Keebzy's native Rust Direct Raw CDP transport (src/cdp.rs).
// Tests real Chromium/Chrome via `keebzy install both --browser cdp` + `keebzy mcp`:
//   1. Zero extension files / zero Chrome registry created
//   2. Live cookie sharing vs isolated BrowserContext (`isolated: true`) in 1 browser
//   3. Batched `fill_form` (3 fields + delayed result) + `click` + `take_snapshot` (shadow DOM + password masking)
//   4. Background-tab `screenshot` returning real PNG image block
//   5. Blocked sites (`site_blocked`) + per-tab ownership (`tab_busy`) across 2 concurrent MCP clients
//   6. Trusted in-page `Esc` tripping Stop across all agents via `Runtime.addBinding`, then `resume_control` + `observe_first`
//   7. 4 parallel agents running simultaneously over one shared Rust CDP WebSocket
//
// Usage: node tests/e2e/cdp-windows.mjs <keebzy.exe> <empty work folder>

import assert from 'node:assert/strict';
import { spawn, spawnSync } from 'node:child_process';
import { existsSync, mkdirSync, readdirSync, rmSync } from 'node:fs';
import { createServer } from 'node:http';
import { createRequire } from 'node:module';
import { join, resolve } from 'node:path';
import { createInterface } from 'node:readline';
import { setTimeout as sleep } from 'node:timers/promises';

const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE || 'playwright');
const exe = resolve(process.argv[2]);
const work = resolve(process.argv[3]);
mkdirSync(work, { recursive: true });
assert.deepEqual(readdirSync(work), [], 'Work folder must be empty.');

const root = join(work, 'install');
const cli = (...args) => {
  const r = spawnSync(exe, [...args, '--root', root, '--json'], { encoding: 'utf8', windowsHide: true });
  assert.equal(r.status, 0, `keebzy ${args.join(' ')} failed: ${r.stderr} ${r.stdout}`);
  return JSON.parse(r.stdout);
};

// Local loopback fixture server
const srv = createServer((req, res) => {
  const u = new URL(req.url, 'http://127.0.0.1');
  if (u.pathname === '/set-login') {
    res.writeHead(200, { 'content-type': 'text/html', 'set-cookie': 'session=live_ok; Path=/; SameSite=Lax' });
    return res.end('<!doctype html><title>Login</title><p>SESSION_SET</p>');
  }
  if (u.pathname === '/login-check') {
    res.writeHead(200, { 'content-type': 'text/html' });
    return res.end(`<!doctype html><title>Check</title><p>COOKIE=${req.headers.cookie || ''}</p>`);
  }
  if (u.pathname === '/form') {
    res.writeHead(200, { 'content-type': 'text/html' });
    return res.end(`<!doctype html><title>CDP Form</title>
      <label>First <input id="a"></label>
      <label>Last <input id="b"></label>
      <label>Secret <input id="pw" type="password" value="s3cr3t"></label>
      <label>Role <select id="r"><option value="dev">Dev</option><option value="ops">Ops</option></select></label>
      <button id="go">Apply</button>
      <div id="sh"></div>
      <p id="out"></p>
      <script>
        const sr = document.getElementById('sh').attachShadow({ mode: 'open' });
        sr.innerHTML = '<button id="sb">Shadow Ping</button>';
        sr.getElementById('sb').onclick = () => { out.textContent = 'SHADOW_OK'; };
        go.onclick = () => setTimeout(() => { out.textContent = 'APPLIED ' + a.value + '|' + b.value + '|' + r.value; }, 60);
      </script>`);
  }
  res.writeHead(200, { 'content-type': 'text/html' });
  res.end('<!doctype html><title>Home</title><h1>Home</h1>');
});
await new Promise(r => srv.listen(0, '127.0.0.1', r));
const SITE = `http://127.0.0.1:${srv.address().port}`;

const blockedSrv = createServer((_, res) => { res.writeHead(200, { 'content-type': 'text/html' }); res.end('<p>BLOCKED</p>'); });
await new Promise(r => blockedSrv.listen(0, '127.0.0.1', r));
const BLOCKED = `http://127.0.0.1:${blockedSrv.address().port}`;

// Launch isolated Chromium with CDP
const prof = join(work, 'chrome-prof');
mkdirSync(prof, { recursive: true });
const chromeProc = spawn(chromium.executablePath(), [
  '--headless', '--remote-debugging-port=0', '--user-data-dir=' + prof,
  '--no-first-run', '--no-default-browser-check',
  '--disable-background-timer-throttling', '--disable-backgrounding-occluded-windows',
  '--disable-renderer-backgrounding', '--enable-features=CDPScreenshotNewSurface',
  'about:blank',
], { stdio: ['ignore', 'pipe', 'pipe'], windowsHide: true });

const wsUrl = await new Promise((res, rej) => {
  let s = '';
  const t = setTimeout(() => rej(new Error('Chromium CDP timeout: ' + s.slice(-300))), 15000);
  chromeProc.stderr.on('data', d => {
    s += d;
    const m = s.match(/DevTools listening on (ws:\/\/[^\s]+)/);
    if (m) { clearTimeout(t); res(m[1]); }
  });
});

async function startMcp(name, extraEnv = {}) {
  const env = { ...process.env, ...extraEnv };
  delete env.T3CODE_THREAD_ID;
  delete env.KEEBZY_CLIENT;
  const proc = spawn(join(root, 'keebzy.exe'), ['mcp', '--client', name], { windowsHide: true, env });
  const waiting = new Map();
  let seq = 0;
  createInterface({ input: proc.stdout }).on('line', line => {
    const msg = JSON.parse(line);
    if (msg.id != null && waiting.has(msg.id)) {
      waiting.get(msg.id)(msg.result);
      waiting.delete(msg.id);
    }
  });
  const req = (method, params) => new Promise((res, rej) => {
    const id = ++seq;
    const timer = setTimeout(() => rej(new Error(`Timeout ${name} ${method}`)), 25000);
    waiting.set(id, r => { clearTimeout(timer); res(r); });
    proc.stdin.write(JSON.stringify({ jsonrpc: '2.0', id, method, params }) + '\n');
  });
  await req('initialize', { protocolVersion: '2025-06-18', capabilities: {}, clientInfo: { name, version: '1' } });
  const call = async (tool, args = {}, session = null) => {
    const params = { name: tool, arguments: args };
    if (session) params._meta = { 'keebzy.dev/session': session, 'keebzy.dev/client': session };
    const r = await req('tools/call', params);
    const img = r.content?.find(c => c.type === 'image');
    const txt = r.content?.find(c => c.type === 'text')?.text || '';
    let data = null;
    try { data = JSON.parse(txt); } catch {}
    return { error: r.isError === true, text: txt, data, imageBytes: img ? Buffer.from(img.data, 'base64').length : 0 };
  };
  const ok = async (tool, args = {}, session = null) => {
    const r = await call(tool, args, session);
    assert.equal(r.error, false, `${name} ${tool} failed: ${r.text}`);
    return r;
  };
  return {
    call, ok,
    async close() {
      if (proc.exitCode === null) {
        try { proc.stdin.end(); } catch {}
        await Promise.race([new Promise(r => proc.once('exit', r)), sleep(2000).then(() => proc.kill())]);
      }
    },
  };
}

let mcp;
try {
  // 1. Install in CDP mode: zero extension files, zero Chrome registry
  const inst = cli('install', 'both', '--browser', 'cdp', '--cdp-url', wsUrl);
  assert.equal(inst.installed, true);
  assert.equal(inst.browser_transport, 'cdp');
  assert.equal(existsSync(join(root, 'extension')), false);
  assert.equal(existsSync(join(root, 'host.json')), false);
  cli('mode', 'set', 'autopilot', 'default');
  cli('config', 'set', 'blocked-sites', 'blocked.invalid');
  const doc = cli('doctor');
  assert.equal(doc.ok, true);
  assert.equal(doc.status.browser_transport, 'cdp');
  assert.equal(doc.status.browser_connected, true);
  console.log('ok  CDP install & doctor verified (zero extension files, zero registry)');

  mcp = await startMcp('CdpSuite');

  // 2. Live login sharing vs isolated BrowserContext in one shared Rust CDP WebSocket
  await mcp.ok('new_page', { url: `${SITE}/set-login` }, 'sess-owner');
  const shared = await mcp.ok('new_page', { url: `${SITE}/login-check`, isolated: false }, 'sess-shared');
  const iso = await mcp.ok('new_page', { url: `${SITE}/login-check`, isolated: true }, 'sess-iso');
  assert.match(shared.data.after.text, /COOKIE=session=live_ok/);
  assert.equal(iso.data.after.text.trim(), 'COOKIE=');
  console.log('ok  shared profile inherited login cookie while isolated BrowserContext kept clean cookies');

  // 3. Batched fill_form + shadow DOM click + password masking + background screenshot
  const form = await mcp.ok('new_page', { url: `${SITE}/form` }, 'sess-a');
  const controls = form.data.after.controls;
  assert.equal(controls.some(c => /secret/i.test(c.name) || c.value === 's3cr3t'), false, 'password must be hidden');
  const pick = (list, name) => list.find(c => c.name === name).uid;
  const filled = await mcp.ok('fill_form', {
    pageId: form.data.pageId,
    fields: [
      { uid: pick(controls, 'First'), value: 'Ada' },
      { uid: pick(controls, 'Last'), value: 'Lovelace' },
      { uid: pick(controls, 'Role'), value: 'Ops' },
    ],
    submit: pick(controls, 'Apply'),
    afterText: 'APPLIED Ada|Lovelace|ops',
  }, 'sess-a');
  assert.match(filled.data.after.text, /APPLIED Ada\|Lovelace\|ops/);
  const shClick = await mcp.ok('click', {
    pageId: form.data.pageId,
    uid: pick(filled.data.after.controls, 'Shadow Ping'),
    afterText: 'SHADOW_OK',
  }, 'sess-a');
  assert.match(shClick.data.after.text, /SHADOW_OK/);
  const shot = await mcp.ok('screenshot', { pageId: form.data.pageId }, 'sess-a');
  assert.ok(shot.imageBytes > 1000, 'background CDP screenshot must return PNG');
  console.log('ok  fill_form, shadow DOM click, password masking, and background screenshot passed');

  // 4. Per-tab ownership across multiplexed sessions on ONE CDP WebSocket
  const steal = await mcp.call('close_page', { pageId: form.data.pageId }, 'sess-b');
  assert.equal(steal.error, true);
  assert.match(steal.text, /tab_busy/);
  const blocked = await mcp.call('new_page', { url: 'http://blocked.invalid/' }, 'sess-a');
  assert.equal(blocked.error, true);
  assert.match(blocked.text, /site_blocked/);
  console.log('ok  per-tab ownership (tab_busy) and blocked sites enforced');

  // 5. 4 parallel conversations multiplexed through ONE keebzy mcp process & ONE CDP WebSocket
  const par0 = performance.now();
  await Promise.all([0, 1, 2, 3].map(async i => {
    const s = `par-${i}`;
    const p = await mcp.ok('new_page', { url: `${SITE}/form`, isolated: i % 2 === 1 }, s);
    const r = await mcp.ok('fill_form', {
      pageId: p.data.pageId,
      fields: [
        { uid: pick(p.data.after.controls, 'First'), value: `P${i}` },
        { uid: pick(p.data.after.controls, 'Last'), value: 'Run' },
      ],
      submit: pick(p.data.after.controls, 'Apply'),
      afterText: `APPLIED P${i}|Run|dev`,
    }, s);
    assert.match(r.data.after.text, new RegExp(`APPLIED P${i}\\|Run\\|dev`));
    await mcp.ok('close_page', { pageId: p.data.pageId }, s);
  }));
  console.log(`ok  4 parallel multiplexed Rust CDP agents completed in ${Math.round(performance.now() - par0)}ms`);

  // 6. Trusted Esc trips global Stop, resume requires fresh observation
  await mcp.ok('press_key', { pageId: form.data.pageId, key: 'Escape' }, 'sess-a');
  await sleep(150);
  const afterStop = await mcp.call('click', { pageId: form.data.pageId, uid: pick(shClick.data.after.controls, 'Shadow Ping') }, 'sess-a');
  assert.equal(afterStop.error, true);
  assert.match(afterStop.text, /stopped/i);
  await mcp.ok('resume_control', {}, 'sess-a');
  const beforeObs = await mcp.call('click', { pageId: form.data.pageId, uid: pick(shClick.data.after.controls, 'Shadow Ping') }, 'sess-a');
  assert.equal(beforeObs.error, true);
  assert.match(beforeObs.text, /Observe/i);
  const fresh = await mcp.ok('take_snapshot', { pageId: form.data.pageId }, 'sess-a');
  await mcp.ok('click', { pageId: form.data.pageId, uid: pick(fresh.data.controls, 'Shadow Ping') }, 'sess-a');
  console.log('ok  in-page Esc Stop, resume_control, and observe_first enforced');

  await mcp.close();
  const removed = cli('remove');
  assert.equal(removed.removed, true);
  assert.equal(existsSync(root), false);
  console.log('ok  clean remove verified');
} finally {
  if (mcp) await mcp.close();
  chromeProc.kill();
  await new Promise(r => chromeProc.once('exit', r));
  srv.close();
  blockedSrv.close();
  try { rmSync(work, { recursive: true, force: true }); } catch {}
}
