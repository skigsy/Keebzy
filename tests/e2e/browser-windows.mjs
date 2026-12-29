import { guardFixture } from './fixture-lifetime.mjs';
import {copyFileSync} from 'node:fs';
// End-to-end check of browser and combined setup on Windows in throwaway browser profiles.
// Usage: node tests/e2e/browser-windows.mjs <keebzy.exe> <empty work folder> [both]
// Needs Playwright and its Chromium. Set PLAYWRIGHT_MODULE to the package folder
// if it is not resolvable from here. The test registers a uniquely named native
// host for the current Windows user through keebzy install and removes it with
// keebzy remove. It never touches an existing browser profile.
import {grantedFixture} from './fixture-extension.mjs';
import assert from 'node:assert/strict';
import { execFile, spawn, spawnSync } from 'node:child_process';
import { promisify } from 'node:util';
import { createServer } from 'node:http';
import { createRequire } from 'node:module';
import { randomBytes } from 'node:crypto';
import { existsSync, mkdirSync, readFileSync, readdirSync, renameSync, unlinkSync, writeFileSync } from 'node:fs';
import { join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { createInterface } from 'node:readline';
import { setTimeout as sleep } from 'node:timers/promises';
import { museFixture } from './muse.mjs';

const require = createRequire(import.meta.url);
const { chromium } = require(process.env.PLAYWRIGHT_MODULE || 'playwright');
const [exeArg, workArg, mode = 'browser'] = process.argv.slice(2);
assert.ok(exeArg && workArg, 'usage: browser-windows.mjs <keebzy.exe> <work folder>');
const exe = resolve(exeArg), work = resolve(workArg);
mkdirSync(work, { recursive: true });
await guardFixture(work);
assert.equal(readdirSync(work).length, 0, 'The work folder must be empty.');

const ID = 'igjgglpigbclamfdcgbncbjiifojkbho';
const TOOLS = ['wait_for','type_text','presence_finish','list_pages', 'new_page', 'navigate_page', 'take_snapshot', 'click', 'fill', 'fill_form', 'close_page', 'hover', 'scroll', 'go_back', 'reload_page', 'take_screenshot', 'screenshot', 'press_key', 'resume_control'];
TOOLS.push('run_verified');
const both = mode === 'both';
assert.ok(both || mode === 'browser');
if(process.argv[5])TOOLS.push('desktop_handoff');
if (both) TOOLS.splice(TOOLS.indexOf('run_verified'), 0, 'list_windows', 'get_window_state', 'desktop_action', 'desktop_fill', 'clipboard_write', 'focus_window', 'desktop_handoff');
const host = 'keebzy_e2e_' + randomBytes(4).toString('hex');
const root = join(work, 'install');
const label = 'Keebzy e2e';
const regKey = 'HKCU\\Software\\Google\\Chrome\\NativeMessagingHosts\\' + host;
const passed = [];
const open = new Set();
const agents = new Set();

const run = (file, args) => spawnSync(file, args, { encoding: 'utf8' });
function cli(args) {
  // Managed verification asks the controller directly. Use its enrolled image.
  const r = run(args[0]==='verify' && existsSync(join(root,'keebzy.exe')) ? join(root,'keebzy.exe') : exe, args);
  assert.equal(r.status, 0, `keebzy ${args.join(' ')} failed: ${r.stderr}`);
  return JSON.parse(r.stdout);
}
const registration = () => run('reg', ['query', regKey, '/ve']);
const read = (p) => (existsSync(p) ? readFileSync(p, 'utf8') : null);
const state = (name) => read(join(root, 'state', name));
const control = () => JSON.parse(state('control.json') || '{"state":"running"}');
async function until(what, check, ms = 15000) {
  const end = Date.now() + ms;
  for (;;) {
    const value = await check();
    if (value) return value;
    if (Date.now() > end) throw new Error('Timed out waiting for ' + what);
    await sleep(100);
  }
}
async function step(name, fn) {
  const started = Date.now();
  await fn();
  passed.push({ name, ms: Date.now() - started });
  console.log('ok  ' + name);
}

const fixtures = {
  '/form': '<!doctype html><title>Form</title><label for=who>Name</label><input id=who><button id=save>Save</button><button id=menu>Menu</button><p id=out></p><p id=hoverout></p><script>save.onclick=()=>out.textContent="Saved "+who.value;menu.onmouseover=()=>hoverout.textContent="Hover works"</script>',
  '/pay': '<!doctype html><title>Pay</title><form id=f><label>Card number <input autocomplete="cc-number"></label><button>Pay</button></form><p id=out></p><script>f.onsubmit=e=>{e.preventDefault();out.textContent="Paid"}</script>',
  '/keys': '<!doctype html><title>Keys</title><input aria-label="Key target"><p id=out></p><script>document.addEventListener("keydown",e=>{out.textContent=e.key+(e.ctrlKey?"+ctrl":"")})</script>',
  '/long': '<!doctype html><title>Long</title>' + Array.from({length: 340}, (_, i) => `<button>Item ${i}</button>`).join('') + '<p>long page text</p>',
  '/parts': '<!doctype html><title>Parts</title><div id=host></div><iframe id=frame srcdoc="<button id=inner>Frame action</button>"></iframe><script>const r=host.attachShadow({mode:"open"});r.innerHTML="<button id=s>Shadow action</button><input aria-label=Shadow value=sv>";r.getElementById("s").onclick=()=>{r.getElementById("s").textContent="Shadow clicked"};frame.onload=()=>{const d=frame.contentDocument;d.getElementById("inner").onclick=()=>{d.getElementById("inner").textContent="Frame clicked"}}</script>',
  '/tall': '<!doctype html><title>Tall</title><div style="height:5000px">Tall page</div>',
  '/links': '<!doctype html><title>Links</title><a href="/form">Go form</a> <a href="/tall">Go tall</a>',
  '/multi': '<!doctype html><title>Multi</title><label>First <input id=a></label><label>Last <input id=b></label><label>City <input id=c></label><button id=go>Apply</button><p id=out></p><script>go.onclick=()=>setTimeout(()=>{out.textContent="Applied "+[a.value,b.value,c.value].join(" ")},120)</script>',
};
const server = createServer((req, res) => {
  const body = fixtures[new URL(req.url, 'http://local').pathname];
  res.writeHead(body ? 200 : 404, { 'content-type': 'text/html' });
  res.end(body || 'missing');
});
await new Promise((ready) => server.listen(0, '127.0.0.1', ready));
const site = `http://127.0.0.1:${server.address().port}`;
const denied=createServer((req,res)=>{res.setHeader('Content-Type','text/html');res.end('<body>BLOCKED_SENTINEL</body>')});
await new Promise(ready=>denied.listen(0,'127.0.0.1',ready));
const deniedSite='http://127.0.0.1:'+denied.address().port;

class Agent {
  constructor(name = label, taskTitle = '') {
    this.name = name;
    // Hermetic labels: a host app's environment (T3 Code, KEEBZY_CLIENT) would rename the agent.
    const env = { ...process.env };
    if(controller)env.T3CODE_THREAD_ID=`thread:project:mcp%3A${crypto.randomUUID()}:${crypto.randomUUID()}`;else delete env.T3CODE_THREAD_ID;
    delete env.KEEBZY_CLIENT;
    if (taskTitle) env.KEEBZY_TASK_TITLE = taskTitle;
    else delete env.KEEBZY_TASK_TITLE;
    this.proc = spawn(join(root, 'keebzy.exe'), ['mcp'], { stdio: ['pipe', 'pipe', 'inherit'], env });
    agents.add(this);
    const disconnected = error => {
      this.failure = error;
      for (const request of this.waiting.values()) request.reject(error);
      this.waiting.clear();
    };
    this.proc.stdin.on('error', disconnected);
    this.proc.once('close', () => {
      agents.delete(this);
      disconnected(new Error('Fixture adapter closed'));
    });
    this.next = 0;
    this.waiting = new Map();
    createInterface({ input: this.proc.stdout }).on('line', (line) => {
      const msg = JSON.parse(line);
      this.waiting.get(msg.id)?.done(msg);
      this.waiting.delete(msg.id);
    });
  }
  request(method, params = {}) {
    const id = ++this.next;
    this.lastId = id;
    return new Promise((done, reject) => {
      if (this.failure) return reject(this.failure);
      this.waiting.set(id, { done, reject });
      this.proc.stdin.write(JSON.stringify({ jsonrpc: '2.0', id, method, params }) + '\n');
    });
  }
  cancel(id) {
    this.proc.stdin.write(JSON.stringify({ jsonrpc: '2.0', method: 'notifications/cancelled', params: { requestId: id } }) + '\n');
  }
  async start() {
    const init = await this.request('initialize', { protocolVersion: '2025-06-18', capabilities: {}, clientInfo: { name: this.name, version: '1' } });
    this.proc.stdin.write(JSON.stringify({ jsonrpc: '2.0', method: 'notifications/initialized' }) + '\n');
    return init.result;
  }
  async call(name, args = {}, _meta) {
    const r = (await this.request('tools/call', { name, arguments: args, _meta })).result;
    let data;
    try { data = JSON.parse(r.content[0].text); } catch {}
    return { error: r.isError, text: r.content[0].text, data, content: r.content };
  }
  async ok(name, args) {
    const r = await this.call(name, args);
    assert.equal(r.error, false, `${name}: ${r.text}`);
    return r.data;
  }
  async refused(name, args, pattern) {
    const r = await this.call(name, args);
    assert.equal(r.error, true, `${name} should have been refused`);
    assert.match(r.text, pattern);
  }
  stop() { this.proc.kill(); }
}

let granted=false;
async function launch(profile) {
  const ext = granted?grantedFixture(work,root,true):join(root,'extension');
  const context = await chromium.launchPersistentContext(join(work, profile), {
    headless: true,
    executablePath: chromium.executablePath(),
    ignoreDefaultArgs: ['--disable-extensions'],
    args: ['--disable-extensions-except=' + ext, '--load-extension=' + ext],
  });
  open.add(context);
  const worker = context.serviceWorkers()[0] || (await context.waitForEvent('serviceworker', { timeout: 10000 }));
  return {
    context, worker,
    badge: () => worker.evaluate(() => chrome.action.getBadgeText({})),
    async popup() {
      const page = await context.newPage();
      await page.goto(`chrome-extension://${ID}/popup.html`);
      return page;
    },
    tab: (path) => until('tab ' + path, () => context.pages().find((p) => p.url().startsWith(site + path))),
    async close() { open.delete(context); await context.close(); },
  };
}
// Allow and Deny close the approval window, so a click may outlive its page.
const tap = (page, selector) => page.click(selector).catch((e) => { if (!/closed/i.test(e.message)) throw e; });
const linkText = (popup, pattern) => until('popup ' + pattern, async () => pattern.test(await popup.locator('#link').textContent()));

let failure,desk,deskLog='';
const controller=process.argv[5]&&join(work,'managed');
if(controller)assert.equal(mode,'browser');
const muse = museFixture(work);
try {
  await step('plan supports the requested mode and invalid scope writes nothing', () => {
    assert.equal(cli(['plan', mode, '--json']).installable, true);
    assert.notEqual(run(exe, ['install', 'invalid', '--root', root]).status, 0);
    assert.equal(existsSync(root), false);
  });

  await step('install registers one uniquely named host', () => {
    const done = cli(['install', mode, ...(controller?['--profile','managed']:[]), '--root', root, '--host-name', host, '--label', label,
      '--json']);
    assert.equal(done.yield_to, 'auto');
    assert.equal(done.extension_id, ID);
    assert.match(registration().stdout, /host\.json/);
  });

  await step('a stale bridge record is not a live connection', () => {
    const path = join(root, 'state', 'bridge.json');
    writeFileSync(path, '{}', {flag:'wx'});
    try { assert.equal(cli(['verify','--root',root,'--json']).status.browser_connected, false); }
    finally { unlinkSync(path); }
  });
  await step('verify passes: files, host, registration, private state, requested tools only', () => {
    const report = cli(['verify', '--root', root, '--json']);
    assert.equal(report.ok, true, JSON.stringify(report.checks));
    assert.deepEqual(report.checks.map((c) => c.name),
      [...(!controller ? ['desktop_adapter'] : []), 'extension_files', 'host_manifest', 'browser_registration', 'state_private', 'extension_version', 'client_tools', both ? 'desktop_tools' : 'desktop_tools_absent', 'peer_detection']);
    assert.equal(report.status.paired, false);
    assert.ok(existsSync(join(root, 'extension', 'keebzy-wordmark.svg')), 'wordmark SVG packaged');
    assert.ok(existsSync(join(root, 'extension', 'keebzy-wordmark.png')), 'wordmark PNG packaged');
  });
  await step('verify accepts both Windows slash styles and rejects a different host manifest', () => {
    const forwardSlashes = root.replaceAll('\\', '/');
    assert.notEqual(forwardSlashes, root);
    assert.equal(cli(['verify', '--root', forwardSlashes, '--json']).ok, true);

    const manifest = join(root, 'host.json');
    const otherManifest = join(work, 'host.json');
    const register = path => run('reg', ['add', regKey, '/ve', '/t', 'REG_SZ', '/d', path, '/f']);
    writeFileSync(otherManifest, readFileSync(manifest), { flag: 'wx' });
    try {
      assert.equal(register(otherManifest).status, 0);
      const refused = run(exe, ['verify', '--root', forwardSlashes, '--json']);
      assert.equal(refused.status, 2, refused.stderr);
      const { checks } = JSON.parse(refused.stdout);
      assert.equal(checks.find(check => check.name === 'host_manifest').ok, true);
      assert.equal(checks.find(check => check.name === 'browser_registration').ok, false);
    } finally {
      assert.equal(register(manifest).status, 0);
      unlinkSync(otherManifest);
    }
  });

  if(controller){
    mkdirSync(controller);
    const catalog=JSON.parse(readFileSync(new URL('../../integrations/controller/defaults.json',import.meta.url)));
    catalog.sources.push({id:'t3',name:'Browser',accent:'#6da8ff',match:{kind:'image',image:join(root,'keebzy.exe')}});
    writeFileSync(join(controller,'sources.json'),JSON.stringify(catalog));
    const file=join(controller,'checks.exe');
    copyFileSync(resolve(process.argv[5]),file);
    desk=spawn(file,['browser'],{env:{...process.env,KEEBZY_TEST_DENIED:deniedSite},windowsHide:true,stdio:['ignore','pipe','inherit']});
    desk.stdout.on('data',chunk=>deskLog+=chunk);
    await until('controller ready',()=>existsSync(join(controller,'desk','pipe')));
    const enroll=run(join(root,'keebzy.exe'),['config','set','controller',controller,'--root',root,'--json']);
    assert.equal(enroll.status,0,enroll.stderr);
  }
  let a = await launch('profile-a');
  // Explicitly open the toolbar. The worker never creates a second modal.
  const showReview=async (expected=1)=>{
    const p=await a.popup();
    const next=p.locator('.request [data-choice=once]').nth(expected-1);
    if(expected>1){
      const refresh=p.getByRole('button',{name:/^Refresh ·/});
      await next.or(refresh).first().waitFor({timeout:10000});
      if(await refresh.isVisible())await refresh.click();
    }
    await next.waitFor({timeout:10000});
    return p;
  };
  const dismissReview=async p=>{
    await p.locator('.request').first().waitFor({state:'hidden',timeout:7000});
    await p.close();
  };
  const chooseReview=async (p,choice)=>{
    await tap(p,'.request [data-choice='+choice+']');
    await dismissReview(p);
  };
  await step('the extension ID matches and the first profile pairs itself', async () => {
    assert.equal(new URL(a.worker.url()).host, ID);
    await until('bridge', () => state('bridge.json'));
    const popup = await a.popup();
    await linkText(popup, /^Connected to this profile$/);
    const wordmark = popup.locator('header .wordmark');
    assert.equal(await wordmark.getAttribute('alt'), 'Keebzy');
    await until('popup wordmark loaded', () => wordmark.evaluate(img => img.complete && img.naturalWidth > 0));
    assert.equal(await popup.getByRole('heading', { name: 'Keebzy' }).count(), 1);
    assert.ok(await wordmark.evaluate(img => img.getBoundingClientRect().height >= 26), 'wordmark visible in popup');
    await popup.close();
    const status = cli(['verify', '--root', root, '--json']).status;
    assert.equal(status.paired, true);
    assert.equal(status.browser_connected, true);
  });

  let agent = new Agent();
  await step('the client gets exactly the selected tools and the instructions', async () => {
    assert.match((await agent.start()).instructions, /resume_control/);
    assert.deepEqual((await agent.request('tools/list')).result.tools.map((t) => t.name), TOOLS);
  });

  await step('site access is opt-in and rejected opens leave no background tab',async()=>{
    const before=a.context.pages().length;
    if(controller)await agent.ok('list_pages');
    await agent.refused('new_page',{url:site+'/form?denied'},/site_permission_required|No site access/);
    await agent.refused('new_page',{url:site+'/form?denied',controlQuery:'Name'},/site_permission_required|No site access/);
    assert.equal(a.context.pages().length,before);
    const popup=await a.popup();
    await popup.locator('#access summary').click();
    await popup.locator('#origin').fill('file:///never');
    await popup.locator('#allowSite').click();
    await until('invalid origin rejected',async()=>/unchanged/.test(await popup.locator('#grants').textContent()));
    assert.deepEqual(await a.worker.evaluate(async()=>(await chrome.permissions.getAll()).origins||[]),[]);
    await popup.close();
    agent.stop();
    await a.close();
    await until('ungranted test host retired',()=>!state('bridge.json'));
    if(!controller)cli(['config','set','blocked-sites','localhost','--root',root,'--json']);
    granted=true;
    a=await launch('profile-a');
    await until('granted fixture connected',()=>state('bridge.json'));
    agent=new Agent();
    await agent.start();
    // Reconnecting the paired profile invalidates this client's observations.
    await agent.ok('list_pages');
    console.log('remaining cases use a pre-granted, disposable fixture manifest');
  });

  if (!controller) await step('a terminal agent can keep its tab across separate shell commands', async () => {
    const script = fileURLToPath(new URL('../../scripts/terminal.ps1', import.meta.url));
    // The fixture HTTP server must keep serving pages while the shell waits.
    async function terminal(...args) {
      const pending = promisify(execFile)('pwsh', ['-NoProfile', '-NonInteractive', '-File', script, ...args],
        { encoding: 'utf8', windowsHide: true, timeout: 30000 });
      pending.child.stdin.end();
      const result = await pending;
      return JSON.parse(result.stdout);
    }
    const { session } = await terminal('start', '-Root', root, '-Client', 'Terminal test');
    async function call(tool, args = {}) {
      const result = await terminal('call', '-Session', session, '-Tool', tool, '-Arguments', JSON.stringify(args));
      assert.ok(!result.isError, tool);
      return JSON.parse(result.content[0].text);
    }
    try {
      assert.ok(Array.isArray((await call('list_pages')).pages));
      const { pageId } = await call('new_page', { url: site + '/form?terminal' });
      if (both) assert.ok(Array.isArray((await call('list_windows')).windows));
      assert.ok((await call('list_pages')).pages.some(page => page.pageId === pageId));
      assert.ok((await call('take_snapshot', { pageId })).controls.length);
      await call('close_page', { pageId });
    } finally {
      assert.equal((await terminal('stop', '-Session', session)).closed, true);
    }
  });

  await step('page reads expose bounded phase timings and issue one notice per load',async()=>{
    await a.worker.evaluate(()=>{
      const execute=chrome.scripting.executeScript.bind(chrome.scripting);
      const counts={notice:0,snapshot:0,settle:0,fonts:0};
      const fetchFile=globalThis.fetch;
      globalThis.fetch=(url,...rest)=>{
        if(url===chrome.runtime.getURL('inter.woff2'))counts.fonts++;
        return fetchFile(url,...rest);
      };
      chrome.scripting.executeScript=options=>{
        const kind=options.args[0]?.kind;
        if(Object.hasOwn(counts,kind))counts[kind]++;
        return execute(options);
      };
      globalThis.endCounts=()=>{
        globalThis.fetch=fetchFile;
        chrome.scripting.executeScript=execute;
        delete globalThis.endCounts;
        return counts;
      };
    });
    const opened=await agent.ok('new_page',{url:site+'/form?phases'});
    const {pageId}=opened;
    const nav=await agent.ok('navigate_page',{pageId,url:site+'/form?phases2'});
    const reload=await agent.ok('reload_page',{pageId,atLoad:true});
    const snap=await agent.ok('take_snapshot',{pageId});
    const counts=await a.worker.evaluate(()=>endCounts());
    console.log('Phase counts',JSON.stringify(counts));
    assert.deepEqual(counts,{notice:4,snapshot:4,settle:2,fonts:0});
    for(const value of [opened,nav,reload,snap]){
      const phases=value===snap?['snapshot']:value===reload?['load','snapshot']:['load','settle','snapshot'];
      assert.deepEqual(Object.keys(value.timingMs).sort(),phases);
      for(const key of phases)assert.ok(Number.isSafeInteger(value.timingMs[key])&&value.timingMs[key]>=0);
    }
    await agent.ok('close_page',{pageId});
  });

  await step('a lost isolated-world handler can recover a read but cannot repeat a click',async()=>{
    const {pageId}=await agent.ok('new_page',{url:site+'/multi?handler'});
    const tab=await a.tab('/multi?handler');
    await tab.evaluate(()=>{window.clicks=0;document.addEventListener('click',()=>clicks++)});
    await a.worker.evaluate(id=>{
      const execute=chrome.scripting.executeScript.bind(chrome.scripting);
      const misses=new Set(['snapshot','click']);
      chrome.scripting.executeScript=async options=>{
        if(options.target.tabId===id && misses.delete(options.args[0]?.kind))
          await execute({target:options.target,world:'ISOLATED',func:()=>{delete globalThis.__keebzy.run}});
        return execute(options);
      };
      globalThis.restoreHandler=()=>{chrome.scripting.executeScript=execute;delete globalThis.restoreHandler;return misses.size};
    },pageId);
    try {
      const snap=await agent.ok('take_snapshot',{pageId});
      const uid=snap.controls.find(c=>c.name==='Apply').uid;
      const result=await agent.call('click',{pageId,uid});
      assert.equal(result.error,true);
      assert.match(result.text,/target_changed/);
      assert.equal(await tab.evaluate(()=>window.clicks),0);
    } finally {assert.equal(await a.worker.evaluate(()=>restoreHandler()),0)}
    await agent.ok('take_snapshot',{pageId});
    await agent.ok('close_page',{pageId});
  });

  await step('six verified actions survive lost observations without replaying input',async()=>{
    const {pageId}=await agent.ok('new_page',{url:site+'/form?read-loss'});
    const tab=await a.tab('/form?read-loss');
    const labels=['Start','Next','Preview','Continue','Refresh','Close'];
    await tab.evaluate(labels=>{
      window.events=[];
      document.body.innerHTML='<button>Start</button>';
      document.querySelector('button').onclick=e=>{
        events.push(e.target.textContent);
        e.target.textContent=labels[events.length]||'Done';
      };
    },labels);
    const first=(await agent.ok('take_snapshot',{pageId})).controls[0].uid;
    const steps=labels.map((name,i)=>({action:'click',name,
      ...(i+1<labels.length?{expect:labels[i+1]}:{expectText:'Done'})}));
    await a.worker.evaluate(id=>{
      const execute=chrome.scripting.executeScript.bind(chrome.scripting);
      const counts={clicks:0,dropped:0,wakes:0};
      chrome.scripting.executeScript=async options=>{
        if(options.target.tabId!==id)return execute(options);
        const action=options.args[0];
        if(action.kind==='wake'){
          counts.wakes++;
          await execute({target:options.target,func:()=>document.querySelector('button').textContent='Available'});
          return [];
        }
        const frames=await execute(options);
        if(action.kind==='click')counts.clicks++;
        if(action.kind==='snapshot'&&action.verified&&counts.dropped<counts.clicks*2){
          counts.dropped++;
          if(counts.dropped%2===0)throw Error('The message port closed before a response was received.');
          return [];
        }
        return frames;
      };
      globalThis.restoreReads=()=>{chrome.scripting.executeScript=execute;delete globalThis.restoreReads;return counts};
    },pageId);
    let counts;
    try{
      const result=await agent.ok('run_verified',{pageId,first,steps});
      assert.equal(result.completed,steps.length);
      assert.equal(result.uncertain,false);
      const ready=await agent.ok('wait_for',{pageId,control:'Available',role:'button'});
      assert.equal(ready.controls[0].name,'Available');
    }finally{counts=await a.worker.evaluate(()=>globalThis.restoreReads())}
    assert.deepEqual(counts,{clicks:6,dropped:12,wakes:1});
    assert.deepEqual(await tab.evaluate(()=>window.events),labels);
    await agent.ok('close_page',{pageId});
  });

  await step('a lost read cannot cross documents or retry indefinitely',async()=>{
    const {pageId}=await agent.ok('new_page',{url:site+'/form?read-limit'});
    for(const mode of ['document','persistent','denied']){
      await a.worker.evaluate(({pageId,mode})=>{
        let attempts=0;
        const execute=chrome.scripting.executeScript.bind(chrome.scripting);
        chrome.scripting.executeScript=async options=>{
          if(options.target.tabId!==pageId||options.args[0].kind!=='snapshot')return execute(options);
          attempts++;
          if(mode==='denied')throw Error('Access denied');
          if(mode==='persistent'||attempts===1)return [];
          const [frame]=await execute(options);
          return [{...frame,documentId:'changed'}];
        };
        globalThis.restoreReads=()=>{chrome.scripting.executeScript=execute;delete globalThis.restoreReads;return attempts};
      },{pageId,mode});
      const result=await agent.call('take_snapshot',{pageId});
      const attempts=await a.worker.evaluate(()=>globalThis.restoreReads());
      assert.equal(result.error,true,mode);
      assert.equal(attempts,{document:2,persistent:3,denied:1}[mode],mode);
    }
    await agent.ok('take_snapshot',{pageId});
    await agent.ok('close_page',{pageId});
  });

  await step('ordinary clicks wait for a clear path but never retarget or replay', async()=>{
    const {pageId}=await agent.ok('new_page',{url:site+'/form?cover'});
    const tab=await a.tab('/form?cover');
    await tab.evaluate(()=>{
      window.hits=0;
      document.addEventListener('click',()=>window.hits++);
    });
    // Change the fixture after Chrome actually observes the obstruction, without
    // relying on headless timer scheduling or the speed of this machine.
    for(const mode of ['clear','replace','rename','disable','persist']){
      await tab.evaluate(()=>{
        document.body.innerHTML='<button id="choice">Next</button><div id="cover" style="position:fixed;inset:0;z-index:100"></div>';
      });
      const {controls}=await agent.ok('take_snapshot',{pageId});
      await a.worker.evaluate(mode=>{
        const execute=chrome.scripting.executeScript.bind(chrome.scripting);
        chrome.scripting.executeScript=async options=>{
          const frames=await execute(options);
          if(frames[0]?.result?.error==='obstructed'){
            chrome.scripting.executeScript=execute;
            await execute({target:options.target,args:[mode],func:mode=>{
              const choice=document.querySelector('#choice');
              if(mode==='replace')choice.replaceWith(choice.cloneNode(true));
              if(mode==='rename')choice.textContent='Something else';
              if(mode==='disable')choice.disabled=true;
              if(mode!=='persist')document.querySelector('#cover').remove();
            }});
          }
          return frames;
        };
      },mode);
      const args={pageId,uid:controls[0].uid};
      if(mode==='clear')await agent.ok('click',args);
      else await agent.refused('click',args,mode==='persist'?/obstructed|covered/:/stale_uid|changed|disabled|gone/);
      assert.equal(await tab.evaluate(()=>window.hits),1,mode);
    }
    await agent.ok('close_page',{pageId});
  });

  await step('compact observations return just one fresh control and never search private values',async()=>{
    const opened=await agent.ok('new_page',{url:site+'/form?compact',controlQuery:'nam'});
    const {pageId,after}=opened;
    assert.equal(after.match,'unique');
    assert.deepEqual(after.controls.map(c=>c.name),['Name']);
    assert.ok(!('text' in after));
    const query=controlQuery=>agent.ok('take_snapshot',{pageId,controlQuery});
    const save=await query('Save');
    assert.equal(save.controls[0].name,'Save');
    await agent.refused('fill',{pageId,uid:after.controls[0].uid,value:'stale'},/stale_uid|fresh snapshot/i);
    const tab=await a.tab('/form?compact');
    await tab.evaluate(()=>{
      document.body.insertAdjacentHTML('beforeend','<input aria-label="Code" autocomplete="one-time-code" value="fixture-private-code"><button>Save as</button><button hidden>Code</button>');
    });
    const code=await query('Code');
    assert.equal(code.controls[0].value,'(hidden)');
    assert.ok(!JSON.stringify(code).includes('fixture-private-code'));
    for(const [needle,reason] of [['Save','ambiguous'],['fixture-private-code','missing']]){
      const view=await query(needle);
      assert.equal(view.match,reason);
      assert.deepEqual(view.controls,[]);
    }
    await agent.refused('click',{pageId,uid:save.controls[0].uid},/stale_uid|fresh snapshot/i);
    await tab.evaluate(()=>document.body.insertAdjacentHTML('beforeend','<button>Row</button>'.repeat(310)+'<button>Last row</button><button>Name</button>'));
    assert.equal((await query('Last row')).match,'unique');
    assert.equal((await query('Name')).match,'ambiguous');
    assert.ok(Array.isArray((await agent.ok('take_snapshot',{pageId,controlExact:false})).controls));
    const compact=(controlQuery,filters)=>agent.ok('take_snapshot',{pageId,controlQuery,...filters});
    assert.equal((await compact(' Save ',{controlExact:true})).controls[0].name,'Save');
    assert.equal((await compact('Name',{controlExact:true})).match,'ambiguous');
    assert.equal((await compact('NAME',{controlRole:'textbox',controlExact:true})).match,'unique');
    assert.equal((await compact('Name',{controlRole:'link'})).match,'missing');
    assert.equal((await compact('Row',{controlRole:'button',controlExact:true})).match,'ambiguous');
    await agent.refused('take_snapshot',{pageId,controlRole:'button'},/invalid_arguments/);
    await agent.refused('navigate_page',{pageId,url:site+'/pay',controlExact:true},/invalid_arguments/);
    await agent.refused('new_page',{url:site+'/form',controlQuery:'Code',controlRole:' '},/invalid_arguments/);
    await tab.evaluate(()=>document.body.insertAdjacentHTML('beforeend','<span></span>'.repeat(4001)));
    assert.equal((await query('Last row')).match,'unique');
    await tab.evaluate(()=>document.body.insertAdjacentHTML('beforeend','<span></span>'.repeat(20000)));
    const limited=await query('Last row');
    assert.equal(limited.match,'incomplete');
    assert.deepEqual(limited.controls,[]);
    await agent.refused('take_snapshot',{pageId,controlQuery:'Code',offset:1},/invalid_arguments/);
    await agent.refused('navigate_page',{pageId,url:site+'/pay',controlQuery:'   '},/invalid_arguments/);
    await agent.refused('navigate_page',{pageId,url:site+'/pay',controlQuery:'\ufeff'},/invalid_arguments/);
    assert.equal(tab.url(),site+'/form?compact');
    const nav=await agent.ok('navigate_page',{pageId,url:site+'/form?next',controlQuery:'Name',controlExact:true,controlRole:'textbox'});
    assert.equal(nav.after.match,'unique');
    const filled=await agent.ok('fill',{pageId,uid:nav.after.controls[0].uid,value:'Ada'});
    assert.equal(filled.value,'Ada');
    assert.equal((await query('Name')).controls[0].value,'Ada');
    await agent.ok('close_page',{pageId});
  });

  await step('Chrome closure receipts survive a filtered list without inferring absent tabs',async()=>{
    const {pageId}=await agent.ok('new_page',{url:site+'/form?external-close'});
    const filtered=()=>agent.ok('list_pages',{query:'not-this-fixture'});
    assert.ok(!(await filtered()).closedHere?.includes(pageId));
    await (await a.tab('/form?external-close')).close();
    let receipt=false;
    for(let i=0;i<10&&!receipt;i++){
      receipt=(await filtered()).closedHere?.includes(pageId);
      if(!receipt)await sleep(50);
    }
    assert.ok(receipt);
  });

  await step('load observations use the new document and early readback waits for a new result',async()=>{
    const {pageId,after}=await agent.ok('new_page',{url:site+'/long',atLoad:true});
    assert.equal(after.controls.length,150);
    assert.equal(after.controlsTruncated,true);
    const late=await agent.ok('wait_for',{pageId,control:'Item 332',role:'button'});
    assert.equal(late.match,'unique');
    assert.deepEqual(late.controls.map(c=>c.name),['Item 332']);
    const nav=await agent.ok('navigate_page',{pageId,url:site+'/multi?load',atLoad:true});
    const uid=(view,name)=>view.controls.find(c=>c.name===name).uid;
    const stale=uid(nav.after,'Apply');
    const fresh=await agent.ok('reload_page',{pageId,atLoad:true});
    const submit=uid(fresh.after,'Apply');
    assert.notEqual(submit,stale);
    await agent.refused('click',{pageId,uid:stale,afterText:'Applied'},/stale_uid|fresh snapshot/i);
    const tab=await a.tab('/multi?load');
    await tab.evaluate(()=>{
      window.hits=0;
      document.querySelector('#go').addEventListener('click',()=>window.hits++);
    });
    // Observe the motion timers directly. Wall-clock thresholds flake under load.
    assert.equal(fresh.after.active,false);
    await a.worker.evaluate(()=>{
      const schedule=globalThis.setTimeout;
      const delays=[];
      globalThis.setTimeout=(fn,ms,...args)=>{
        if(ms===60 || ms===160) delays.push(ms);
        return schedule(fn,ms,...args);
      };
      globalThis.restoreTimers=()=>{
        globalThis.setTimeout=schedule;
        delete globalThis.restoreTimers;
        return delays;
      };
    });
    const result=await agent.ok('fill_form',{pageId,submit,afterText:'Applied Ada',
      fields:[{uid:uid(fresh.after,'First'),value:'Ada'}]});
    assert.deepEqual(await a.worker.evaluate(()=>globalThis.restoreTimers()),[]);
    assert.match(result.after.text,/Applied Ada/);
    assert.equal(await tab.evaluate(()=>window.hits),1);
    await tab.evaluate(()=>{
      document.querySelector('#go').onclick=()=>setTimeout(()=>document.querySelector('#out').textContent='Second result',100);
    });
    // Text that was already there cannot short-circuit the normal quiet period.
    const again=await agent.ok('click',{pageId,uid:submit,afterText:'Applied Ada'});
    assert.match(again.after.text,/Second result/);
    const missing=await agent.ok('click',{pageId,uid:submit,afterText:'Never appears'});
    assert.match(missing.after.text,/Second result/);
    assert.equal(await tab.evaluate(()=>window.hits),3);
    await agent.ok('close_page',{pageId});
  });

  async function redirectGuard(destination,controlQuery){
      // Change origin after the final tab lookup, before injecting the first snapshot.
      await a.worker.evaluate(url=>{
        const execute=chrome.scripting.executeScript.bind(chrome.scripting);
        chrome.scripting.executeScript=async options=>{
          if(options.args[0]?.kind==='snapshot'){
            chrome.scripting.executeScript=execute;
            const id=options.target.tabId;
            await chrome.tabs.update(id,{url});
            for(let i=0;i<80;i++){
              const current=await chrome.tabs.get(id);
              if(current.url===url&&current.status==='complete')break;
              await new Promise(resolve=>setTimeout(resolve,25));
            }
            if((await chrome.tabs.get(id)).url!==url)throw Error('fixture navigation failed');
          }
          return execute(options);
        };
      },destination+'/late');
      const changed=await agent.call('new_page',{url:site+'/form?late',controlQuery,atLoad:!controlQuery});
      assert.ok(changed.error&&!changed.text.includes('BLOCKED_SENTINEL'),changed.text);
      assert.match(changed.text,/target_changed|blocked_target|changed/);
      const hidden=await agent.ok('list_pages');
      assert.ok(!hidden.pages.some(p=>p.url.includes(destination)));
  }
  if(process.env.KEEBZY_OVERLAY_STRESS==='1'){
    assert.ok(!controller && !both,'use a standalone browser fixture');
    const {checkContention}=await import('./overlay-contention.mjs');
    await step('ten clients retain a visible controller under contention',()=>
      checkContention({Agent,agent,root,work,state,site,browser:a,control,until}));
    await a.close();
  }else if(controller){
    await step('managed host restarts under the same attributed MCP client',async()=>{
      await agent.ok('list_pages');
      const before=state('bridge.json');
      await a.close();
      await until('managed host exit',()=>!state('bridge.json'));
      a=await launch('profile-a');
      await until('new managed host',()=>state('bridge.json')&&state('bridge.json')!==before);
      const status=cli(['verify','--root',root,'--json']).status;
      assert.equal(status.browser_connected,true);
      assert.equal(status.control,'running');
      await agent.ok('list_pages');
    });
    await step('managed native host checks the same lease as the controller and honors Stop',async()=>{
      await agent.ok('list_pages');
      await agent.refused('new_page',{url:'http://127.0.0.1:9/blocked'},/blocked_target/);
      assert.equal(a.context.pages().some(p=>p.url().includes(':9/blocked')),false);
      await redirectGuard(deniedSite);
      await redirectGuard(deniedSite,'Name');
      const {pageId}=await agent.ok('new_page',{url:site+'/form?controller'});
      const listing = await agent.ok('list_pages');
      assert.ok(listing.pages.some(p=>p.pageId===pageId));
      assert.ok(!listing.pages.some(p=>p.url.startsWith(deniedSite+'/')));
      await agent.refused('navigate_page',{pageId,url:'http://127.0.0.1:9/blocked'},/blocked_target/);
      const snap=await agent.ok('take_snapshot',{pageId});
      const active=await a.tab('/form?controller');
      await active.bringToFront();
      const miss=await agent.ok('take_snapshot',{pageId,controlQuery:'unavailable-fixture-control'});
      assert.equal(miss.match,'missing');
      const link=await agent.ok('desktop_handoff',{pageId});
      assert(link.operations.includes('click')&&!link.operations.includes('bring_to_front'));
      assert.equal(link.validForMs,120000);
      assert.match(link.session,/^tc-[0-9a-f]{32}$/);
      const fresh=await agent.ok('take_snapshot',{pageId});
      await until('offer withdrawn',()=>deskLog.includes('withdraw ok'));
      const uid=fresh.controls.find(v=>v.name==='Name').uid;
      await agent.ok('fill',{pageId,uid,value:'managed'});
      const tab=await a.tab('/form?controller');
      assert.equal(await tab.locator('#who').inputValue(),'managed');
      await until('per-step lease',()=>deskLog.includes('witness ok'));
      const existingPanel=await a.popup();
      await active.bringToFront();
      await agent.ok('take_snapshot',{pageId});
      const focusOne=agent.call('desktop_handoff',{pageId,reason:'native_dialog',focusWindow:true});
      const button=existingPanel.locator('.request [data-choice=once]').first();
      await Promise.race([button.waitFor({timeout:7000}),focusOne.then(r=>{throw Error('Expected focus decision, got '+r.text)})]);
      await chooseReview(existingPanel,'once');
      const single=await focusOne;
      assert.equal(single.error,false,single.text);
      assert.equal(single.data.pageId,pageId);
      await agent.ok('take_snapshot',{pageId});
      const separate=await agent.ok('new_page',{url:site+'/form?focus-target',visualWindow:true});
      const second=await a.tab('/form?focus-target');
      const windowFor=id=>a.worker.evaluate(async id=>(await chrome.tabs.get(id)).windowId,id);
      const before=await windowFor(pageId),target=await windowFor(separate.pageId);
      assert.notEqual(before,target);
      await a.worker.evaluate(id=>chrome.windows.update(id,{focused:true}),before);
      const isFocused=id=>a.worker.evaluate(async id=>(await chrome.windows.get(id)).focused,id);
      assert.equal(await isFocused(target),false);
      const pending=agent.call('desktop_handoff',{pageId:separate.pageId,reason:'native_dialog',focusWindow:true});
      const review=await Promise.race([showReview(),pending.then(r=>{throw Error('Expected focus decision, got '+r.text)})]);
      await chooseReview(review,'once');
      const offer=await pending;
      const focused=await a.worker.evaluate(async()=> (await chrome.windows.getAll()).filter(w=>w.focused).map(w=>w.id));
      if(focused.length===1&&focused[0]===target){
        assert.equal(offer.error,false,offer.text);
        assert.equal(offer.data.pageId,separate.pageId);
        assert.equal(await isFocused(before),false);
        console.log('ok  unique Chrome focus and handoff');
      }else{
        assert.equal(offer.error,true);
        assert.match(offer.text,/Chrome focus unverified/);
        assert(!offer.data?.session);
        console.log('ok  ambiguous Chrome focus withheld the handoff');
      }
      assert.equal(await second.evaluate(()=>location.search),'?focus-target');
      await agent.ok('close_page',{pageId:separate.pageId});
      const popup=await a.popup();
      await tap(popup,'#stop');
      await until('shared Stop file',()=>existsSync(join(controller,'desk','hold')));
      const inventory=cli(['holds','--root',root,'--json']);
      assert.equal(inventory.globalStop,true);
      assert.equal(inventory.globalOrigin.app,'Chrome');
      assert.equal(inventory.globalOrigin.control,'Popup Stop');
      assert.ok(Date.parse(inventory.globalOrigin.utc));
      await agent.refused('list_pages',{},/stopped/i);
      await agent.refused('take_snapshot',{pageId,controlQuery:'Name'},/stopped/i);
      await agent.refused('reload_page',{pageId,atLoad:true},/stopped/i);
      // A stale first frame can still show Stop before the popup has ever
      // rendered the fixture hold. Observe both edges, not the initial state.
      await until('extension observes managed Stop',async()=>await popup.locator('#stop').isHidden());
      assert.ok(await popup.locator('#resume').isHidden());
      await agent.ok('resume_control');
      await until('resumed from chat',()=>!existsSync(join(controller,'desk','hold')));
      await until('extension observes resume',async()=>await popup.locator('#stop').isVisible());
      await agent.refused('fill',{pageId,uid,value:'forbidden'},/observe/i);
      await agent.ok('list_pages');
      desk.kill();
      await until('controller exited',()=>desk.exitCode!==null||desk.signalCode);
      await agent.refused('take_snapshot',{pageId},/control_offline/i);
      await until('offline controller is distinct from Stop', async () =>
        /controller unavailable/i.test(await popup.locator('#control').textContent()));
      assert.ok(await popup.locator('#resume').isHidden());
      assert(!existsSync(join(controller,'desk','hold')));
      assert.equal(await tab.locator('#who').inputValue(),'managed');
      await a.close();
    });
  }else{
  await step('public origin binding refuses a late redirect to a blocked site',async()=>{
    const blocked=deniedSite.replace('127.0.0.1','localhost');
    await agent.refused('new_page',{url:blocked+'/direct'},/site_blocked/);
    await redirectGuard(blocked);
    const late=await until('tab /late',()=>a.context.pages().find(p=>p.url().startsWith(blocked+'/late')));
    assert.equal(await late.locator('body').textContent(),'BLOCKED_SENTINEL');
    await late.close();
  });
  if (muse) await step('Muse cancels a pending payment review, preserves reads and requires fresh observations', async () => {
    const {pageId} = await agent.ok('new_page', {url:site+'/pay?peer'});
    const snap = await agent.ok('take_snapshot', {pageId});
    const prompt = showReview();
    const pending = agent.call('fill',{pageId,uid:snap.controls.find(c=>c.sensitive).uid,value:'123'});
    const approval = await prompt;
    await approval.locator('.request [data-choice=once]').first().waitFor();
    muse.start();
    assert.match((await pending).text,/peer_control/);
    await dismissReview(approval);
    await agent.ok('list_pages',{});
    await agent.refused('close_page',{pageId},/peer_control/);
    const other = new Agent('Second client');
    await other.start();
    await other.ok('list_pages',{});
    await other.refused('new_page',{url:site+'/form?blocked'},/peer_control/);
    other.stop();
    const popup = await a.popup();
    await popup.locator('#control', {hasText:/Another app is controlling/}).waitFor({timeout:4000});
    await popup.close();
    muse.end();
    await agent.refused('close_page',{pageId},/Observe/);
    await agent.ok('list_pages',{});
    await agent.ok('close_page',{pageId});
  });

  if (both) await step('reading the other route switches to it and invalidates observations without losing the tab', async () => {
    const { pageId } = await agent.ok('new_page', { url: site + '/form?switch' });
    const { controls } = await agent.ok('take_snapshot', { pageId });
    // list_windows switches to the desktop; browser writes then need a switch back.
    assert.ok(Array.isArray((await agent.ok('list_windows')).windows));
    await agent.refused('close_page', { pageId }, /handoff_required/);
    await agent.refused('click', { pageId, uid: controls[0].uid }, /handoff_required/);
    const window='0'.repeat(32); // No matching token, so no real desktop input.
    await agent.refused('screenshot',{window,allowDebugger:false},/observe_windows_first/i);
    await agent.refused('press_key',{window,key:'Escape',trusted:false},/observe_windows_first/i);
    await agent.refused('screenshot',{window,allowDebugger:true},/debugger fallback is browser-only/);
    await agent.refused('press_key',{window,key:'Escape',trusted:true},/debugger fallback is browser-only/);
    // list_pages switches back, but old page observations stay invalid.
    await agent.ok('list_pages', {});
    await agent.refused('click', { pageId, uid: controls.find(t => t.name === 'Save').uid }, /stale_uid/);
    await agent.ok('desktop_handoff', { to: 'desktop' });
    await agent.refused('close_page', { pageId }, /handoff_required/);
    await agent.ok('desktop_handoff', { to: 'browser' });
    await agent.refused('close_page', { pageId }, /Observe/);
    // A browser wait is itself a fresh observation, even from the desktop route.
    await agent.ok('list_windows');
    const ready = await agent.ok('wait_for', { pageId, control: 'Save', role: 'button' });
    assert.equal(ready.pageId, pageId);
    const save = ready.controls.find(c => c.name === 'Save');
    await agent.ok('click', { pageId, uid: save.uid });
    await agent.ok('close_page', { pageId });
  });

  for (const name of JSON.parse(process.env.KEEBZY_TEST_CLIENTS || '[]')) {
    await step('MCP clientInfo attribution for ' + name, async () => {
      const client = new Agent(name);
      await client.start();
      const opened = await client.ok('new_page', { url: site + '/form?client' });
      assert.equal(opened.group, 'Keebzy · ' + name);
      await client.ok('close_page', { pageId: opened.pageId });
      client.stop();
    });
  }

  let pageId;
  await step('open, read, fill and click, with visible attribution', async () => {
    const opened = await agent.ok('new_page', { url: site + '/form' });
    pageId = opened.pageId;
    assert.equal(opened.group, 'Keebzy · ' + label);
    assert.equal(opened.openedHere, true);
    if (process.env.KEEBZY_VISUAL) {
      const noticeTab = await a.tab('/form');
      await noticeTab.screenshot({ path: join(work, 'notice-brand.png'), clip: { x: 0, y: 0, width: 880, height: 120 } });
    }
    const groups = await a.worker.evaluate(() => chrome.tabGroups.query({}));
    const color = groups.find((g) => g.title === 'Keebzy · ' + label)?.color;
    assert.ok(['blue', 'purple', 'cyan', 'green', 'orange', 'pink', 'yellow', 'red'].includes(color), 'usable agent color: ' + color);
    const snap = await agent.ok('take_snapshot', { pageId });
    const name = snap.controls.find((c) => c.role === 'textbox' && c.name === 'Name');
    const save = snap.controls.find((c) => c.role === 'button' && c.name === 'Save');
    assert.ok(name && save, JSON.stringify(snap.controls));
    const filled = await agent.ok('fill', { pageId, uid: name.uid, value: 'Ada' });
    assert.deepEqual([filled.ok, filled.value], [true, 'Ada']);
    assert.equal(filled.after.controls.find((c) => c.uid === name.uid)?.value, 'Ada', 'fill returns the page afterwards');
    const clicked = await agent.ok('click', { pageId, uid: save.uid });
    assert.match(clicked.after.text, /Saved Ada/, 'click returns the page afterwards');
    assert.match((await agent.ok('take_snapshot', { pageId })).text, /Saved Ada/);
    const tab = await a.tab('/form');
    await tab.evaluate(() => {
      const input = document.createElement('input');
      input.autocomplete = 'one-time-code';
      input.value = 'fixture-private-code';
      document.body.append(input);
    });
    const redacted = await agent.ok('take_snapshot', {pageId});
    assert.equal(redacted.controls.at(-1).value, '(hidden)');
    assert.ok(!JSON.stringify(redacted).includes('fixture-private-code'));
    assert.equal(await tab.locator('keebzy-cursor :is(.bar,.edge,button)').count(),0);
    assert.equal(await tab.locator('keebzy-cursor').evaluate(el=>el.matches(':popover-open')),true);
    const [ink, stroke, tagColor, badgeInk] = await tab.locator('keebzy-cursor').evaluate(host => {
      const arrow = getComputedStyle(host.shadowRoot.querySelector('svg.pointer path'));
      const tag = getComputedStyle(host.shadowRoot.querySelector('.agent-tag'));
      return [arrow.fill, arrow.stroke, tag.backgroundColor, tag.color];
    });
    assert.equal(ink,tagColor);
    assert.equal(stroke,'rgb(255, 255, 255)');
    assert.equal(badgeInk,'rgb(9, 14, 26)');
    assert.equal(await tab.locator('keebzy-cursor .agent-tag').textContent(), 'Reading · Keebzy e2e');
    const first=await tab.locator('keebzy-cursor').elementHandle();
    await agent.ok('take_snapshot', {pageId});
    assert.equal(await first.evaluate(el=>el.isConnected && el.matches(':popover-open')),true);
    if (process.env.KEEBZY_VISUAL) await tab.screenshot({path:join(work,'notice.png'),clip:{x:0,y:0,width:880,height:210}});
    assert.equal(await a.badge(), '');
  });

  await step('random colors stay distinct while active, honor owner choices, reset and persist across reconnects', async () => {
    const palette = ['blue', 'purple', 'cyan', 'green', 'orange', 'pink', 'yellow', 'red'];
    const hex = { blue:'#5ca1ff', purple:'#b689ff', cyan:'#2bd8ee', green:'#3fe0a3', orange:'#ff9855', pink:'#ff78bb', yellow:'#ffd25c', red:'#ff6c72' };
    const colorDir = join(root, 'state', 'colors');
    const records = () => new Map(readdirSync(colorDir).filter(f => /^[0-9a-f]{64}\.json$/.test(f)).map(f => {
      const rec = JSON.parse(readFileSync(join(colorDir, f), 'utf8'));
      return [rec.label, rec];
    }));
    const recordFor = (name) => records().get(name);
    const groupColor = async (name) => {
      const groups = await a.worker.evaluate(() => chrome.tabGroups.query({}));
      return groups.find(g => g.title === 'Keebzy · ' + name)?.color;
    };
    const rowFor = (popup, name) => popup.locator('#last .agent').filter({ hasText: name }).first();
    const mainRec = recordFor(label);
    assert.ok(mainRec && palette.includes(mainRec.auto) && mainRec.chosen === null, 'random automatic record for the main agent');
    assert.equal(await groupColor(label), mainRec.auto, 'tab group uses the stored automatic color');
    const peers = ['Color test agent', 'Mystery app', 'Another app'].map(name => new Agent(name));
    try {
      await Promise.all(peers.map(async c => { await c.start(); await c.ok('list_pages'); }));
      const opened = await Promise.all(peers.map((c, i) => c.ok('new_page', { url: site + '/form?color=' + i })));
      const active = [mainRec.auto];
      for (const c of peers) {
        const rec = recordFor(c.name);
        assert.ok(rec && palette.includes(rec.auto) && rec.chosen === null, 'persisted random color for ' + c.name);
        assert.equal(await groupColor(c.name), rec.auto, 'tab group matches record for ' + c.name);
        active.push(rec.auto);
      }
      assert.equal(new Set(active).size, active.length, 'simultaneous automatic colors differ: ' + active.join(','));
      for (let i = 1; i < peers.length; i++) {
        await peers[i].ok('close_page', { pageId: opened[i].pageId });
        peers[i].stop();
      }
      const target = peers[0], targetName = target.name;
      const targetAuto = recordFor(targetName).auto;
      const chosen = palette.find(c => c !== targetAuto);
      const popup = await a.popup();
      await until('agent color row visible', async () => (await rowFor(popup, targetName).count()) === 1);
      let row = rowFor(popup, targetName);
      assert.equal(await row.evaluate(el => el.style.getPropertyValue('--dot')), hex[targetAuto]);
      await row.locator('button.dot').click();
      assert.equal(await row.locator('.palette').isVisible(), true);
      await row.locator(`.swatch[data-color="${chosen}"]`).click();
      await until('owner choice saved', () => recordFor(targetName)?.chosen === chosen);
      assert.equal(recordFor(targetName).auto, targetAuto, 'automatic color stays unchanged');
      await until('tab group recolored', async () => (await groupColor(targetName)) === chosen);
      row = rowFor(popup, targetName);
      await until('popup dot recolored', async () => (await row.evaluate(el => el.style.getPropertyValue('--dot'))) === hex[chosen]);
      await popup.close();
      await target.ok('close_page', { pageId: opened[0].pageId });
      target.stop();
      const again = new Agent(targetName);
      try {
        await again.start();
        const reopened = await again.ok('new_page', { url: site + '/form?color=again' });
        assert.equal(await groupColor(targetName), chosen, 'reconnected tab group keeps the chosen color');
        assert.equal(recordFor(targetName).chosen, chosen);
        const popup2 = await a.popup();
        await until('reconnected agent row visible', async () => (await rowFor(popup2, targetName).count()) === 1);
        let row2 = rowFor(popup2, targetName);
        await row2.locator('button.dot').click();
        assert.equal(await row2.locator('.auto').getAttribute('aria-pressed'), 'false');
        assert.equal(await row2.locator(`.swatch[data-color="${chosen}"]`).getAttribute('aria-pressed'), 'true');
        await row2.locator('.auto').click();
        await until('owner choice cleared', () => recordFor(targetName)?.chosen === null);
        await until('tab group back to automatic color', async () => (await groupColor(targetName)) === targetAuto);
        row2 = rowFor(popup2, targetName);
        await until('popup dot back to automatic color', async () => (await row2.evaluate(el => el.style.getPropertyValue('--dot'))) === hex[targetAuto]);
        // A record written outside the popup (the desktop overlay does this) reaches tabs and popup via the host.
        const overlayPick = palette.find(c => c !== targetAuto && c !== chosen) || palette.find(c => c !== targetAuto);
        const file = readdirSync(colorDir).find(f => /^[0-9a-f]{64}\.json$/.test(f) &&
          JSON.parse(readFileSync(join(colorDir, f), 'utf8')).label === targetName);
        assert.ok(file, 'color record file');
        const rec = JSON.parse(readFileSync(join(colorDir, file), 'utf8'));
        rec.chosen = overlayPick;
        rec.updated_ms = Date.now();
        const temp = join(colorDir, 'overlay-write.tmp');
        writeFileSync(temp, JSON.stringify(rec));
        renameSync(temp, join(colorDir, file));
        await until('host snapshot recolors tab group', async () => (await groupColor(targetName)) === overlayPick, 4000);
        await until('popup shows outside choice', async () => (await rowFor(popup2, targetName).evaluate(el => el.style.getPropertyValue('--dot'))) === hex[overlayPick], 4000);
        await popup2.close();
        await again.ok('close_page', { pageId: reopened.pageId });
      } finally { again.stop(); }
    } finally { for (const p of peers) p.stop(); }
  });

  await step('exact query, event wait, append, project grouping and finish',async()=>{
    await agent.ok('list_pages');
    const project='Synthetic fixture';
    const {pageId}=await agent.ok('new_page',{url:site+'/form?match',project});
    const tab=await a.tab('/form?match');
    await tab.evaluate(()=>{document.title='Unique fixture name'});
    const found=await agent.ok('list_pages',{query:'synthetic',observeTitle:'Unique fixture name'});
    assert.equal(found.snapshot.pageId,pageId);
    const uid=found.snapshot.controls.find(c=>c.name==='Name').uid;
    await agent.ok('fill',{pageId,uid,value:'first'});
    const current=await agent.ok('take_snapshot',{pageId});
    await agent.ok('type_text',{pageId,uid:current.controls.find(c=>c.name==='Name').uid,text:' second'});
    assert.equal(await tab.locator('#who').inputValue(),'first second');
    await tab.evaluate(()=>setTimeout(()=>{document.querySelector('#save').textContent='Ready'},300));
    const ready=await agent.ok('wait_for',{pageId,role:'button',control:'Ready'});
    assert.ok(ready.controls.some(c=>c.name==='Ready'));
    const other=await agent.ok('new_page',{url:site+'/form?temporary',project});
    await agent.refused('presence_finish',{project,resultPages:[pageId],temporaryPages:[pageId]},/duplicate_page/);
    const done=await agent.ok('presence_finish',{project,resultPages:[pageId],temporaryPages:[other.pageId]});
    assert.deepEqual(done.closed,[other.pageId]);
    assert.equal(done.collapsed.length,1);
    assert.ok(!tab.isClosed());
    assert.equal((await a.worker.evaluate(async id=>(await chrome.tabGroups.get(id)).collapsed,done.collapsed[0])),true);
    await agent.refused('close_page',{pageId},/not_owned|Only the connection/);
    await tab.close();
  });
  await step('charge and checkout controls need approval, focus handlers cannot redirect writes', async()=>{
    await agent.ok('list_pages');
    const {pageId}=await agent.ok('new_page',{url:site+'/form?guards'});
    const tab=await a.tab('/form?guards');
    await tab.evaluate(()=>{
      document.body.innerHTML='<button>Checkout</button><button>💳 Pay</button><button id="next">Next</button><input aria-label="Public">';
      window.writes=0;
      for(const b of document.querySelectorAll('button'))b.onclick=()=>window.writes++;
      document.querySelector('#next').onfocus=e=>e.target.textContent='Pay';
      document.querySelector('input').onfocus=e=>e.target.type='password';
    });
    const snap=await agent.ok('take_snapshot',{pageId});
    const args=name=>({pageId,uid:snap.controls.find(c=>c.name===name).uid});
    for(const name of ['Checkout','💳 Pay']){
      const dialog=showReview();
      const action=agent.call('click',args(name));
      await chooseReview(await dialog,'deny');
      assert.match((await action).text,/owner declined/);
    }
    await tab.evaluate(()=>{
      const link=document.createElement('a');
      link.href='/first';link.textContent='Pay';
      link.onclick=e=>{e.preventDefault();window.writes++};
      document.body.append(link);
    });
    const pay=(await agent.ok('take_snapshot',{pageId})).controls.find(c=>c.role==='link');
    const dialog=showReview();
    const pending=agent.call('click',{pageId,uid:pay.uid,trusted:true});
    const approval=await dialog;
    await approval.locator('.request [data-choice=once]').first().waitFor();
    await tab.locator('a').evaluate(el=>el.href='/changed');
    await chooseReview(approval,'once');
    assert.match((await pending).text,/changed/);
    await tab.locator('a').evaluate(el=>el.innerHTML='<span role="button">Pay</span>');
    const nested=(await agent.ok('take_snapshot',{pageId})).controls.find(c=>c.role==='button'&&c.name==='Pay');
    await agent.refused('click',{pageId,uid:nested.uid,trusted:true},/ambiguous_activation|enclosing link/);
    await agent.refused('click',args('Next'),/gone|changed/);
    await agent.refused('fill',{...args('Public'),value:'fixture'},/gone|changed/);
    assert.equal(await tab.evaluate(()=>window.writes),0);
    assert.equal(await tab.locator('input').inputValue(),'');
    await agent.ok('close_page',{pageId});
  });

  await step('verified plans reject stale, ambiguous and already true conditions without dispatch', async()=>{
    const opened=await agent.ok('new_page',{url:site+'/form?verified'});
    const tab=await a.tab('/form?verified');
    const pageId=opened.pageId, first=opened.after.controls.find(c=>c.name==='Save').uid;
    const run=(expect)=>agent.call('run_verified',{pageId,first,steps:[{action:'click',name:'Save',expect}]});
    assert.match((await run('Menu')).text,/condition_already_true/);
    await tab.evaluate(()=>document.body.append(document.querySelector('#save').cloneNode(true)));
    assert.match((await run('Anything')).text,/ambiguous_target/);
    await tab.evaluate(()=>document.querySelector('#save').remove());
    assert.match((await run('Anything')).text,/stale_target/);
    assert.equal(await tab.locator('#out').textContent(),'');
    await agent.ok('close_page',{pageId});
  });

  await step('new_page returns the page and fill_form fills and submits in one call', async () => {
    const opened = await agent.ok('new_page', { url: site + '/multi' });
    assert.ok(opened.after?.controls?.length, 'new_page returns the loaded page');
    const uid = (n) => opened.after.controls.find((c) => c.name === n).uid;
    await a.worker.evaluate(id=>{
      const execute=chrome.scripting.executeScript.bind(chrome.scripting);
      const counts={full:0,batches:[],clicks:0};
      chrome.scripting.executeScript=options=>{
        if(options.target.tabId===id){
          if(options.func.name==='pageAction')counts.full++;
          const action=options.args[0];
          if(action.proofs)counts.batches.push(action.proofs.length);
          if(action.kind==='click')counts.clicks++;
        }
        return execute(options);
      };
      globalThis.endCounts=()=>{chrome.scripting.executeScript=execute;delete globalThis.endCounts;return counts};
    },opened.pageId);
    const r = await agent.ok('fill_form', { pageId: opened.pageId, submit: uid('Apply'),
      fields: [{ uid: uid('First'), value: 'Ada' }, { uid: uid('Last'), value: 'Lovelace' }, { uid: uid('City'), value: 'London' }] });
    assert.deepEqual(await a.worker.evaluate(()=>endCounts()),{full:1,batches:[3],clicks:1});
    assert.deepEqual([r.filled.length, r.submitted], [3, true]);
    assert.match(r.after.text, /Applied Ada Lovelace London/, 'the page afterwards includes the delayed update');
    const bad = await agent.call('fill_form', { pageId: opened.pageId, fields: [{ uid: uid('First'), value: 'Grace' }, { uid: 'zz-999', value: 'x' }] });
    assert.equal(bad.error, true);
    assert.match(bad.text, /stopped at field 2/);
    assert.match(bad.text, /do not refill/);
    await agent.ok('close_page', { pageId: opened.pageId });
  });

  await step('a fresh canvas capture authorizes one reviewed point and rejects stale image data',async()=>{
    const {pageId}=await agent.ok('new_page',{url:site+'/form?canvas'});
    const tab=await a.tab('/form?canvas');
    await tab.evaluate(()=>{
      document.body.innerHTML='<canvas width="260" height="130" aria-label="Choice"></canvas>';
      const surface=document.querySelector('canvas');
      window.events=[];
      surface.getContext('2d').fillRect(0,0,100,100);
      surface.onclick=e=>events.push([e.offsetX,e.offsetY,e.isTrusted]);
    });
    async function point(){
      const view=await agent.ok('take_snapshot',{pageId});
      const c=view.controls.find(c=>c.role==='canvas');
      const shot=await agent.ok('take_screenshot',{pageId,allowDebugger:true});
      assert(shot.captureId);
      const [x,y]=c.bounds;
      return {pageId,uid:c.uid,trusted:true,visual:{captureId:shot.captureId,x:Math.round(x)+30,y:Math.round(y)+40}};
    }
    const click=await point();
    const review=showReview(),send=agent.call('click',click);
    await chooseReview(await Promise.race([review,send.then(r=>{throw Error('Expected canvas review, got '+r.text)})]),'once');
    const r=await send;
    assert.equal(r.error,false,r.text);
    assert.deepEqual(await tab.evaluate(()=>events),[[30,40,true]]);
    await agent.refused('click',click,/observe_first|observe|fresh/i);
    const stale=await point();
    await tab.evaluate(()=>document.querySelector('canvas').getContext('2d').clearRect(0,0,100,100));
    const changed=showReview(),attempt=agent.call('click',stale);
    await chooseReview(await Promise.race([changed,attempt.then(r=>{throw Error('Expected stale review, got '+r.text)})]),'once');
    assert.match((await attempt).text,/target_changed|Capture changed/);
    assert.equal(await tab.evaluate(()=>events.length),1);
    await agent.ok('close_page',{pageId});
  });

  await step('explicit debugger fallback stays on one observed tab and detaches', async () => {
    const {pageId} = await agent.ok('new_page', {url:site+'/form?fallback'});
    const tab = await a.tab('/form?fallback');
    await tab.evaluate(() => {
      document.body.innerHTML='<button>Probe</button><input aria-label="Probe input">';
      window.events=[];
      for(const type of ['click','keydown']) document.addEventListener(type,e=>window.events.push([type,e.isTrusted]));
    });
    await a.worker.evaluate(()=>{
      globalThis.attachments=[];
      for (const method of ['attach','detach']) {
        const original=chrome.debugger[method].bind(chrome.debugger);
        chrome.debugger[method]=async (scope,...args)=>{
          const result=await original(scope,...args);
          globalThis.attachments.push([method,scope.tabId]);
          return result;
        };
      }
    });
    const attachments=()=>a.worker.evaluate(()=>globalThis.attachments);
    const uid=(await agent.ok('take_snapshot',{pageId})).controls[0].uid;
    await agent.ok('click',{pageId,uid});
    await agent.refused('click',{pageId,uid:'stale-22',trusted:true},/stale_uid/);
    assert.deepEqual(await attachments(),[]);
    await agent.ok('click',{pageId,uid,trusted:true});
    await tab.locator('input').focus();
    await agent.ok('take_snapshot',{pageId});
    await agent.refused('press_key',{pageId,key:'Ctrl+V',trusted:true},/unsafe_key/);
    await agent.refused('press_key',{pageId,key:'Escape',trusted:true},/unsafe_key/);
    await agent.ok('press_key',{pageId,key:'ArrowLeft',trusted:true});
    await tab.getByRole('button',{name:'Probe',exact:true}).evaluate(el=>{el.setAttribute('role','textbox');el.setAttribute('aria-label','Delete');el.focus()});
    await agent.ok('take_snapshot',{pageId});
    for(const key of ['Enter','Space'])await agent.refused('press_key',{pageId,key,trusted:true},/use_click|unsafe_key/);
    assert.deepEqual(await tab.evaluate(()=>window.events),[['click',false],['click',true],['keydown',true]]);
    // Simulate an occluded renderer in the disposable extension. Keep the
    // actual debugger, native bridge, MCP timeouts and tab locks in the path.
    await tab.bringToFront();
    for (const allowDebugger of [false,true]) {
      await a.worker.evaluate(debuggerShot=>{
        const api=debuggerShot?chrome.debugger:chrome.tabs;
        const key=debuggerShot?'sendCommand':'captureVisibleTab';
        const original=api[key];
        api[key]=function(...args){
          if(debuggerShot && args[1]!=='Page.captureScreenshot') return original.apply(api,args);
          api[key]=original;
          return new Promise(resolve=>{globalThis.deliverLateFrame=()=>resolve(debuggerShot?{data:'old'}:'data:image/png;base64,old')});
        };
      },allowDebugger);
      const start=Date.now();
      await agent.refused('take_screenshot',{pageId,allowDebugger},/capture_timeout/);
      assert.ok(Date.now()-start<10000,'capture must finish before the native read deadline');
      await agent.ok('take_snapshot',{pageId});
      await a.worker.evaluate(()=>{globalThis.deliverLateFrame();delete globalThis.deliverLateFrame});
      assert.deepEqual(await tab.evaluate(()=>window.events),[['click',false],['click',true],['keydown',true]]);
    }
    // A text-only fixture compresses below the old 256 KiB command limit.
    await tab.evaluate(()=>{
      const canvas=document.createElement('canvas');
      canvas.width=canvas.height=400;
      canvas.style.cssText='position:fixed;left:0;top:0';
      const ctx=canvas.getContext('2d'),pixels=ctx.createImageData(400,400);
      for(let i=0;i<pixels.data.length;i+=1600) crypto.getRandomValues(pixels.data.subarray(i,i+1600));
      for(let i=3;i<pixels.data.length;i+=4) pixels.data[i]=255;
      ctx.putImageData(pixels,0,0);
      document.body.append(canvas);
    });
    const shot=await agent.call('take_screenshot',{pageId,allowDebugger:true});
    assert.equal(shot.error,false,shot.text);
    assert.ok(shot.content[1].data.length>256*1024,'large image reaches the agent');
    await agent.ok('take_snapshot',{pageId});
    const visible=await agent.call('take_screenshot',{pageId});
    assert.equal(visible.error,false,visible.text);
    assert.ok(visible.content[1].data.length>256*1024);
    await agent.ok('take_snapshot',{pageId});
    assert.ok(shot.content[1].data.startsWith('iVBORw0KGgo'));
    assert.deepEqual(await attachments(),Array(4).fill([['attach',pageId],['detach',pageId]]).flat());
    await agent.ok('close_page',{pageId});
  });

  await step('extended browser tools: keys, hover, scroll, pagination, shadow DOM, frames, history and screenshots', async () => {
    const keys = await agent.ok('new_page', { url: site + '/keys' });
    const keysTab = await a.tab('/keys');
    await agent.ok('take_snapshot', { pageId: keys.pageId });
    await agent.ok('press_key', { pageId: keys.pageId, key: 'a' });
    assert.equal(await keysTab.locator('#out').textContent(), 'a');
    await agent.ok('press_key', { pageId: keys.pageId, key: 'Ctrl+A' });
    assert.equal(await keysTab.locator('#out').textContent(), 'a+ctrl');
    await agent.ok('close_page', { pageId: keys.pageId });

    const form = await agent.ok('new_page', { url: site + '/form?tools' });
    const formSnap = await agent.ok('take_snapshot', { pageId: form.pageId });
    const menu = formSnap.controls.find(c => c.name === 'Menu');
    assert.ok(menu);
    await agent.ok('hover', { pageId: form.pageId, uid: menu.uid });
    assert.equal(await (await a.tab('/form?tools')).locator('#hoverout').textContent(), 'Hover works');
    await agent.ok('close_page', { pageId: form.pageId });

    const tall = await agent.ok('new_page', { url: site + '/tall' });
    const tallTab = await a.tab('/tall');
    await agent.ok('take_snapshot', { pageId: tall.pageId });
    await agent.ok('scroll', { pageId: tall.pageId, direction: 'down', amount: 800 });
    assert.ok(await tallTab.evaluate(() => window.scrollY) > 0);
    const inactive = await agent.call('screenshot', { pageId: tall.pageId });
    assert.equal(inactive.error, true);
    assert.match(inactive.text, /background_tab/);
    await tallTab.bringToFront();
    const shot = await agent.call('screenshot', { pageId: tall.pageId });
    assert.equal(shot.error, false, shot.text);
    assert.equal(shot.content[0].type, 'text');
    assert.equal(shot.content[1].type, 'image');
    assert.ok(shot.content[1].data.startsWith('iVBORw0KGgo'), 'PNG image');
    await agent.ok('close_page', { pageId: tall.pageId });

    const long = await agent.ok('new_page', { url: site + '/long' });
    const first = await agent.ok('take_snapshot', { pageId: long.pageId, limit: 50 });
    assert.equal(first.controls.length, 50);
    assert.equal(first.controls[0].name, 'Item 0');
    assert.equal(first.controlsTruncated, true);
    assert.equal(first.nextOffset, 50);
    const second = await agent.ok('take_snapshot', { pageId: long.pageId, offset: 50, limit: 50 });
    assert.equal(second.controls.length, 50);
    assert.equal(second.controls[0].name, 'Item 50');
    await agent.ok('close_page', { pageId: long.pageId });

    const parts = await agent.ok('new_page', { url: site + '/parts' });
    await until('parts frame ready', async () => {
      const tab = await a.tab('/parts');
      return tab && await tab.evaluate(() => {
        const frame = document.getElementById('frame');
        return !!(frame && frame.contentDocument && frame.contentDocument.getElementById('inner'));
      });
    }, 5000);
    const partSnap = await agent.ok('take_snapshot', { pageId: parts.pageId });
    const shadow = partSnap.controls.find(c => c.name === 'Shadow action');
    const frame = partSnap.controls.find(c => c.name === 'Frame action');
    assert.ok(shadow && frame, JSON.stringify(partSnap.controls.map(c => c.name)));
    await agent.ok('click', { pageId: parts.pageId, uid: shadow.uid });
    await agent.ok('click', { pageId: parts.pageId, uid: frame.uid });
    const afterParts = await agent.ok('take_snapshot', { pageId: parts.pageId });
    assert.ok(afterParts.controls.some(c => c.name === 'Shadow clicked'));
    assert.ok(afterParts.controls.some(c => c.name === 'Frame clicked'));
    await agent.ok('close_page', { pageId: parts.pageId });

    const links = await agent.ok('new_page', { url: site + '/links' });
    const linksTab = await a.tab('/links');
    const linkSnap = await agent.ok('take_snapshot', { pageId: links.pageId });
    await agent.ok('click', { pageId: links.pageId, uid: linkSnap.controls.find(c => c.name === 'Go form').uid });
    await until('link navigates', async () => linksTab.url().endsWith('/form') && await linksTab.evaluate(() => document.readyState === 'complete'));
    await agent.ok('go_back', { pageId: links.pageId });
    await until('history back', async () => linksTab.url().endsWith('/links') && await linksTab.evaluate(() => document.readyState === 'complete'));
    await agent.ok('reload_page', { pageId: links.pageId });
    await until('reload stays', async () => linksTab.url().endsWith('/links') && await linksTab.evaluate(() => document.readyState === 'complete'));
    await agent.ok('close_page', { pageId: links.pageId });
  });

  await step('cancelling an in-flight request closes its approval and releases the tab', async () => {
    const client = new Agent('Cancel test');
    await client.start();
    const opened = await client.ok('new_page', { url: site + '/pay?cancel' });
    const args = { pageId: opened.pageId };
    const card = (await client.ok('take_snapshot', args)).controls.find(c => c.sensitive);
    const prompt = showReview();
    const pending = client.call('fill', { ...args, uid: card.uid, value: '999' }).catch(error => error);
    const approval = await prompt;
    await approval.locator('.request [data-choice=once]').first().waitFor();
    client.cancel(client.lastId);
    await dismissReview(approval);
    const tab = await a.tab('/pay?cancel');
    await sleep(300);
    assert.equal(await tab.locator('input').inputValue(), '');
    const recovered = await agent.ok('take_snapshot', args);
    assert.equal(recovered.openedHere, false);
    assert.equal((await agent.ok('close_page', args)).closed, args.pageId);
    client.stop();
    // MCP may suppress the cancelled reply. In that case closing stdio
    // settles the pending promise. Neither outcome can report a write.
    const cancelled = await pending;
    if (cancelled instanceof Error) assert.match(cancelled.message, /Fixture adapter closed|EPIPE/);
    else assert.equal(cancelled.error, true);
  });

  await step('unmarked private fields stay hidden and custom payment controls require review', async () => {
    const {pageId} = await agent.ok('new_page', {url:site+'/form?private'});
    const tab = await a.tab('/form?private');
    await tab.evaluate(() => {
      document.body.innerHTML = '<form><label>Verification code <input value="private-otp"></label>' +
        '<textarea name="api_key">private-secret</textarea>' +
        '<div role="textbox" aria-label="Card number" contenteditable>private-number</div>' +
        '<input name="cardNumber" value="private-card"><button type="button">Pay now</button></form>' +
        '<label>Postal code <input value="12345"></label>';
    });
    const snapshot = await agent.ok('take_snapshot',{pageId});
    assert.doesNotMatch(JSON.stringify(snapshot),/private-(otp|card|secret|number)/);
    assert.equal(snapshot.controls.at(-1).value,'12345');
    const byName = name => snapshot.controls.find(c => c.name === name).uid;
    await agent.refused('fill',{pageId,uid:byName('Verification code'),value:'111111'},/owner_input_required/);
    for (const [method, name] of [['fill','cardNumber'],['click','Pay now']]) {
      const prompt = showReview();
      const pending = agent.call(method,{pageId,uid:byName(name),...(method==='fill'?{value:'1111'}:{})});
      const review = await prompt;
      await review.locator('.request [data-choice=deny]').first().waitFor();
      await chooseReview(review,'deny');
      assert.match((await pending).text,/owner declined/);
    }
    assert.equal(await tab.locator('[name=cardNumber]').inputValue(),'private-card');
    const cardUid = byName('cardNumber');
    await tab.locator('[name=cardNumber]').evaluate(el => { el.setAttribute('aria-label','Card number'); });
    await agent.refused('fill',{pageId,uid:cardUid,value:'1111'},/stale_uid|page changed/);
    const current=await agent.ok('take_snapshot',{pageId});
    const dialog = showReview();
    const changed = agent.call('fill',{pageId,uid:current.controls.find(c=>c.name==='Card number'&&c.uid===cardUid).uid,value:'1111'});
    const panel = await dialog;
    await panel.locator('.request [data-choice=once]').first().waitFor();
    await tab.locator('[name=cardNumber]').evaluate(el => { el.setAttribute('aria-label','Card security code'); });
    await chooseReview(panel,'once');
    assert.match((await changed).text,/reviewed control changed|stale_uid|page changed/);
    assert.equal(await tab.locator('[name=cardNumber]').inputValue(),'private-card');
    await agent.ok('close_page',{pageId});
  });

  await step('shared MCP transport separates conversations and allows concurrent work during approval', async () => {
    const shared = new Agent('Shared host');
    await shared.start();
    const a1 = { 'keebzy.dev/session': 'thread-a', 'keebzy.dev/client': 'Client A' };
    const b1 = { 'keebzy.dev/session': 'thread-b', 'keebzy.dev/client': 'Client B' };
    const first = await shared.call('new_page', { url: site + '/pay?multiplex' }, a1);
    assert.equal(first.error, false, first.text);
    const args = { pageId: first.data.pageId };
    const foreign = await shared.call('close_page', args, b1);
    assert.match(foreign.text, /tab_busy/);
    const snap = await shared.call('take_snapshot', args, a1);
    const prompt = showReview();
    const pending = shared.call('fill', { ...args, uid: snap.data.controls.find(c => c.sensitive).uid, value: '123' }, a1);
    const approval = await prompt;
    await approval.getByText('Client A wants to enter payment details').waitFor();
    const opened = await shared.call('new_page', { url: site + '/form?multiplex' }, b1);
    assert.equal(opened.data?.group, 'Keebzy · Client B');
    assert.equal(approval.isClosed(), false);
    await chooseReview(approval,'deny');
    assert.match((await pending).text, /declined/);
    assert.equal((await shared.call('close_page', args, a1)).error, false);
    assert.equal((await shared.call('close_page', { pageId: opened.data.pageId }, b1)).error, false);
    assert.match((await shared.call('list_pages', {}, { 'keebzy.dev/session': '' })).text, /invalid_session/);
    shared.proc.stdin.write(JSON.stringify({ jsonrpc: '2.0', method: 'notifications/keebzy/session_closed', params: { _meta: b1 } }) + '\n');
    const next = await shared.call('new_page', { url: site + '/form?again' }, { ...b1, 'keebzy.dev/client': 'New client' });
    assert.equal(next.data?.group, 'Keebzy · New client');
    assert.equal((await shared.call('close_page', {pageId: next.data.pageId}, b1)).error, false);
    shared.stop();
  });

  await step('same-name clients cannot claim, change or close each other’s tabs', async () => {
    const twin = new Agent();
    await twin.start();
    const other = (await twin.ok('list_pages')).pages.find(p => p.pageId === pageId);
    assert.equal(other.openedHere, false);
    assert.equal(other.inUseByAnotherAgent, true);
    const currentUrl = id => a.worker.evaluate(async target => (await chrome.tabs.get(target)).url, id);
    const original = await currentUrl(pageId);
    assert.ok(original);
    await twin.refused('navigate_page', { pageId, url: site + '/pay' }, /tab_busy/);
    await twin.refused('close_page', { pageId }, /tab_busy|not_owned/);
    await twin.refused('take_snapshot', { pageId }, /tab_busy/);
    await twin.refused('take_snapshot', { pageId, controlQuery:'Name' }, /tab_busy/);
    await twin.refused('reload_page', { pageId, atLoad:true }, /tab_busy/);
    const mine = await twin.ok('new_page', { url: site + '/form?twin' });
    assert.notEqual(mine.group, other.group);
    assert.equal(await currentUrl(mine.pageId), site + '/form?twin');
    assert.equal(await currentUrl(pageId), original, 'refused navigation must leave the original tab alone');
    const twinGroups=await a.worker.evaluate(()=>chrome.tabGroups.query({}));
    const colorOf=title=>twinGroups.find(g=>g.title===title).color;
    assert.equal(colorOf(mine.group),colorOf(other.group),'session suffix must not fork a shared color');
    await twin.ok('close_page', { pageId: mine.pageId });
    twin.stop();
  });

  await step('shared tabs reject stale controls and require an individual close decision', async () => {
    const tab = await a.context.newPage();
    await tab.goto(site + '/form?shared');
    const second = new Agent('Other client');
    await second.start();
    const id = (await agent.ok('list_pages', { query: '?shared' })).pages[0].pageId;
    const args = { pageId: id };
    const snap = await agent.ok('take_snapshot', args);
    const fill = { ...args, uid: snap.controls[0].uid, value: 'first' };
    await second.refused('fill', fill, /stale_uid/);
    await second.ok('take_snapshot', args);
    await agent.ok('fill', fill);
    await second.refused('fill', { ...fill, value: 'stale' }, /stale_uid/);
    await second.refused('navigate_page', { ...args, url: site + '/pay' }, /observe_first/);
    assert.equal(await tab.locator('input').inputValue(), 'first');
    await second.refused('close_page', args, /not_owned/);
    await second.ok('take_snapshot', args);
    await second.ok('navigate_page', { ...args, url: site + '/form?observed' });
    assert.equal(tab.url(), site + '/form?observed');
    second.stop();
    await tab.bringToFront();
    const existing=await agent.ok('take_snapshot',args);
    assert(existing.controls.length);
    const expectedTitle=await tab.title();
    await agent.refused('close_page',{...args,expectedTitle},/target_changed/);
    const other=await a.context.newPage();
    await other.bringToFront();
    await agent.ok('take_snapshot',args);
    await agent.refused('close_page',{...args,expectedTitle:expectedTitle+' changed'},/target_changed/);
    for(const choice of ['deny','once']){
      await agent.ok('take_snapshot',args);
      const prompt=showReview(),close=agent.call('close_page',{...args,expectedTitle});
      await chooseReview(await Promise.race([prompt,close.then(r=>{throw Error('Expected close review, got '+r.text)})]),choice);
      const reply=await close;
      assert.equal(reply.error,choice==='deny',reply.text);
      if(choice==='deny')assert(!tab.isClosed());
    }
    await until('owner-approved tab closure',()=>tab.isClosed());
    await other.close();
  });

  await step('ten clients work in parallel while an approval waits, then its client disconnects', async () => {
    const taskTitle = 'Prepare the project brief';
    const clients = Array.from({ length: 9 }, (_, i) => new Agent('Browser client ' + i, i === 1 ? taskTitle : ''));
    await Promise.all(clients.map(c => c.start()));
    const [waiting, ...others] = clients;
    const held = await waiting.ok('new_page', { url: site + '/pay?pending' });
    const args = { pageId: held.pageId };
    const card = (await waiting.ok('take_snapshot', args)).controls.find(c => c.sensitive);
    const prompt = showReview();
    const pending = waiting.call('fill', { ...args, uid: card.uid, value: '123' }).catch(error => error);
    const approval = await prompt;
    await approval.locator('.request [data-choice=once]').first().waitFor();
    await agent.refused('take_snapshot', args, /tab_busy/);
    await Promise.all(others.map(c => c.ok('list_pages')));
    const tabs = await Promise.all(others.map((c, i) => c.ok('new_page', { url: site + '/form?parallel=' + i })));
    assert.equal(new Set(tabs.map(t => t.pageId)).size, others.length);
    await Promise.all(others.map(async (c, i) => {
      const pageId = tabs[i].pageId;
      const snap = await c.ok('take_snapshot', { pageId });
      assert.ok(snap.openedHere);
      assert.equal(snap.url, site + '/form?parallel=' + i);
      await c.ok('fill', { pageId, uid: snap.controls[0].uid, value: String(i) });
      assert.equal((await c.ok('take_snapshot', { pageId })).controls[0].value, String(i));
      await c.ok('close_page', { pageId });
    }));
    assert.equal(approval.isClosed(), false);
    await until('all ten clients visible', async () => await a.badge() === '10');
    const roster = await a.popup();
    await until('all clients listed', async () => (await roster.locator('#last b').count()) === 10);
    const waitingRow = roster.locator('#last .agent[data-client="Browser client 0"]');
    assert.equal(await waitingRow.locator('b').textContent(),'Filling');
    assert.equal(await waitingRow.locator('em').textContent(),'copilot · default');
    assert.equal(await waitingRow.locator('small').textContent(),'Browser client 0 · Chrome · Waiting for review');
    const namedRow = roster.locator('#last .agent[data-client="Browser client 1"]');
    assert.equal(await namedRow.locator('b').textContent(),taskTitle);
    assert.equal(await namedRow.locator('small').textContent(),'Browser client 1 · Chrome · Recent');
    assert.ok(await roster.locator('main').evaluate(el => el.scrollWidth <= el.clientWidth));
    if (process.env.KEEBZY_VISUAL) await roster.locator('main').screenshot({path:join(work,'popup.png')});
    await roster.close();
    waiting.stop();
    const result = await pending;
    if (result instanceof Error) assert.match(result.message, /Fixture adapter closed|EPIPE/);
    else assert.ok(result.error, 'disconnected request must not succeed');
    await dismissReview(approval);
    const tab = await a.tab('/pay?pending');
    assert.equal(await tab.locator('input').inputValue(), '');
    const recovered = await agent.ok('take_snapshot', args);
    assert.equal(recovered.openedHere, false);
    assert.equal((await agent.ok('close_page', args)).closed, args.pageId);
    for (const client of others) client.stop();
    await until('only one client remains', async () => await a.badge() === '');
  });

  await step('closing MCP stdin revokes pending approval on a shared tab and frees the tab', async () => {
    const tab = await a.context.newPage();
    await tab.goto(site + '/pay?shared');
    const client = new Agent('Temporary');
    await client.start();
    const args = { pageId: (await client.ok('list_pages', { query: '?shared' })).pages[0].pageId };
    const card = (await client.ok('take_snapshot', args)).controls.find(c => c.sensitive);
    const prompt = showReview();
    const pending = client.call('fill', { ...args, uid: card.uid, value: '123' }).catch(error => error);
    const approval = await prompt;
    await approval.locator('.request [data-choice=once]').first().waitFor();
    await agent.refused('navigate_page', { ...args, url: site + '/form' }, /tab_busy/);
    client.proc.stdin.end();
    const result = await pending;
    if (result instanceof Error) assert.match(result.message, /Fixture adapter closed|EPIPE/);
    else assert.ok(result.error, 'disconnected request must not succeed');
    await dismissReview(approval);
    await agent.ok('take_snapshot', args);
    assert.equal(await tab.locator('input').inputValue(), '');
    await tab.close();
  });

  await step('capacity is explicit before dispatch and frees up on disconnect', async () => {
    const extra = Array.from({ length: 15 }, () => new Agent('Pool'));
    await Promise.all(extra.map(async c => { await c.start(); await c.ok('list_pages'); }));
    const overflow = new Agent('Overflow');
    await overflow.start();
    await overflow.refused('new_page', { url: site + '/form?overflow' }, /client_limit.*No action was sent/);
    assert.equal(a.context.pages().some(p => p.url().includes('?overflow')), false);
    for (const client of extra) client.stop();
    await until('pool released', async () => await a.badge() === '');
    await overflow.ok('list_pages');
    overflow.stop();
  });

  await step('payment fields need the owner and closing the popup preserves the pending review', async () => {
    await agent.ok('navigate_page', { pageId, url: site + '/pay' });
    const snap = await agent.ok('take_snapshot', { pageId });
    const card = snap.controls.find((c) => c.sensitive === 'payment');
    const pay = snap.controls.find((c) => c.role === 'button' && c.name === 'Pay');
    assert.ok(card && pay, JSON.stringify(snap.controls));
    const tab = await a.tab('/pay');
    const prompt = () => showReview();
    const number = '4242424242424242';

    let window = prompt();
    let pending = agent.call('fill', { pageId, uid: card.uid, value: number });
    let approval = await window;
    await approval.getByText('Keebzy e2e wants to enter payment details').waitFor();
    assert.equal(await approval.locator('.request .destination').textContent(),site);
    assert.equal(await approval.locator('time,[role=timer]').count(),0);
    await approval.setViewportSize({width:440,height:300});
    assert.ok(await approval.locator('.request [data-choice=once]').isVisible());
    if (process.env.KEEBZY_VISUAL) await approval.locator('main').screenshot({path:join(work,'review.png')});
    await chooseReview(approval,'deny');
    let result = await pending;
    assert.equal(result.error, true);
    assert.match(result.text, /declined/);
    assert.equal(await tab.locator('input').inputValue(), '');

    window = prompt();
    pending = agent.call('fill', { pageId, uid: card.uid, value: number });
    await chooseReview(await window,'once');
    result = await pending;
    assert.equal(result.error, false, result.text);
    assert.equal(result.data.value, '(hidden)');
    assert.equal(await tab.locator('input').inputValue(), number);

    window = prompt();
    pending = agent.call('click', { pageId, uid: pay.uid });
    await (await window).close();
    assert.equal(await tab.locator('#out').textContent(), '');
    // Closing the view leaves the same request pending. Decline it once.
    await chooseReview(await showReview(),'deny');
    result = await pending;
    assert.match(result.text, /declined/);
    assert.equal(await tab.locator('#out').textContent(), '');
  });

  await step('one Stop cancels both pending approvals and each client must observe after resume', async () => {
    const other = new Agent('Second');
    await other.start();
    const own = await other.ok('new_page', { url: site + '/pay?second' });
    const popup = await a.popup();
    const pending = [];
    const prompts = [];
    for (const [client, id] of [[agent, pageId], [other, own.pageId]]) {
      const args = { pageId: id };
      const card = (await client.ok('take_snapshot', args)).controls.find(c => c.sensitive);
      const prompt = showReview(prompts.length+1);
      pending.push(client.call('fill', { ...args, uid: card.uid, value: '987' }));
      const approval = await prompt;
      await approval.locator('.request [data-choice=once]').first().waitFor();
      prompts.push(approval);
    }
    await popup.locator('#stop').click();
    await until('stop and both prompts cancelled', () => control().state === 'stopped');
    await Promise.all(prompts.map(dismissReview));
    for (const result of await Promise.all(pending)) {
      assert.equal(result.error, true);
      assert.match(result.text, /stopped/i);
    }
    const second = await a.tab('/pay?second');
    assert.equal(await second.locator('input').inputValue(), '');
    await popup.locator('#resume').click();
    await until('resume', () => control().state === 'running');
    await agent.refused('new_page', { url: site + '/form' }, /Observe/);
    await agent.ok('list_pages');
    await other.refused('new_page', { url: site + '/form' }, /Observe/);
    other.stop();
    await second.close();
    await popup.close();
  });

  await step('Stop during verified readback preserves confirmed steps and never replays',async()=>{
    const {pageId}=await agent.ok('new_page',{url:site+'/form?midstop'});
    const tab=await a.tab('/form?midstop');
    await tab.evaluate(()=>{
      document.body.innerHTML='<button>Start</button>';
      window.writes=0;
      document.querySelector('button').onclick=e=>{window.writes++;e.target.textContent='Ready'};
    });
    const popup=await a.popup();
    const first=(await agent.ok('take_snapshot',{pageId})).controls.find(c=>c.name==='Start').uid;
    const result=agent.call('run_verified',{pageId,first,steps:[
      {action:'click',name:'Start',expect:'Ready'},{action:'click',name:'Ready',expectText:'Never appears'}]});
    await tab.waitForFunction(()=>window.writes===2,null,{timeout:5000});
    await popup.locator('#stop').click();
    const out=await result;
    assert.equal(out.error,true);
    assert.deepEqual([out.data?.completed,out.data?.uncertain],[1,true],out.text);
    assert.equal(await tab.evaluate(()=>window.writes),2);
    await popup.locator('#resume').click();
    await until('resume',()=>control().state==='running');
    await agent.ok('list_pages');
    await tab.close();
    await popup.close();
  });

  await step('Stop on the page holds every agent, including a new client process', async () => {
    const tab = await a.tab('/pay');
    await tab.bringToFront();
    await agent.ok('take_snapshot', { pageId });
    await tab.keyboard.press('Escape');
    await until('page stop', () => control().state === 'stopped');
    assert.equal(control().by, 'esc');
    await agent.refused('list_pages', {}, /owner stopped/);
    await until('stop badge', async () => (await a.badge()) === 'STOP');
    agent.stop();
    agent = new Agent();
    await agent.start();
    await agent.refused('take_snapshot', { pageId }, /owner stopped/);
  });

  await step('Stop survives a browser restart', async () => {
    await a.close();
    await until('host exit', () => !state('bridge.json'));
    a = await launch('profile-a');
    await until('bridge', () => state('bridge.json'));
    await agent.refused('list_pages', {}, /owner stopped/);
    const popup = await a.popup();
    await until('stopped popup', async () => /Stopped/.test(await popup.locator('#control').textContent()));
    assert.equal(await popup.locator('#resume').isVisible(), true);
    await popup.close();
  });

  await step('resume_control works, then the agent must observe before acting', async () => {
    await agent.ok('resume_control');
    assert.equal(control().by, 'agent');
    await agent.refused('new_page', { url: site + '/form' }, /Observe/);
    await agent.ok('list_pages');
    pageId = (await agent.ok('new_page', { url: site + '/form' })).pageId;
    const name = (await agent.ok('take_snapshot', { pageId })).controls.find((c) => c.name === 'Name');
    await agent.ok('fill', { pageId, uid: name.uid, value: 'Grace' });
  });

  await step('Esc on the working page stops; the popup resumes; observe first again', async () => {
    const tab = await a.tab('/form');
    await tab.bringToFront();
    await agent.ok('take_snapshot', { pageId });
    await tab.keyboard.press('Escape');
    await until('esc stop', () => control().state === 'stopped');
    assert.equal(control().by, 'esc');
    await agent.refused('take_snapshot', { pageId }, /owner stopped/);
    const popup = await a.popup();
    await popup.locator('#resume').click();
    await until('popup resume', () => control().state === 'running');
    assert.equal(control().by, 'popup');
    await agent.refused('click', { pageId, uid: 'zz-1' }, /Observe/);
    await agent.ok('take_snapshot', { pageId });
    await popup.locator('#stop').click();
    await until('popup stop', () => control().state === 'stopped');
    assert.equal(control().by, 'popup');
    await popup.locator('#resume').click();
    await until('popup resume again', () => control().state === 'running');
    await popup.close();
    await agent.ok('list_pages');
  });

  if (process.env.KEEBZY_STRESS) {
    const { stress } = await import('./stress.mjs');
    await stress({ Agent, a, agent, site, state, step, until, root, showReview, dismissReview });
  }

  await step('a second profile cannot take over until the owner switches it', async () => {
    const before = state('bridge.json');
    const pairing = state('pairing.json');
    const b = await launch('profile-b');
    const popup = await b.popup();
    await linkText(popup, /Another browser profile/);
    await sleep(1000);
    assert.equal(state('bridge.json'), before);
    assert.equal(state('pairing.json'), pairing);
    // An unpaired profile must never receive persisted agent labels or colors.
    assert.equal(await b.worker.evaluate(() => colors.size), 0, 'unpaired profile received color records');
    assert.ok((await agent.ok('list_pages')).pages.some((p) => p.pageId === pageId));
    await popup.locator('#pair').click();
    await until('switch', () => state('bridge.json') && state('bridge.json') !== before);
    await until('new paired profile receives colors', async () => (await b.worker.evaluate(() => colors.size)) > 0, 4000);
    const first = await a.popup();
    await linkText(first, /Another browser profile/);
    await until('unpaired profile clears stale colors', async () => (await a.worker.evaluate(() => colors.size)) === 0, 4000);
    await first.close();
    const pages = (await agent.ok('list_pages')).pages;
    assert.ok(!pages.some((p) => p.url.startsWith(site)), 'should now see only the second profile');
    await popup.close();
    await b.close();
    await a.close();
  });

  }
  await step('remove from the installed copy leaves nothing behind', async () => {
    agent.stop();
    await until('hosts exit', () => !state('bridge.json'));
    const receipt = join(root, 'receipt.json');
    const original = readFileSync(receipt);
    const changed = JSON.parse(original);
    changed.files.push('unrelated.txt');
    writeFileSync(receipt, JSON.stringify(changed));
    try {
      const refusal = run(exe, ['remove','--root',root,'--json']);
      assert.match(refusal.stderr, /receipt/i);
      assert.equal(registration().status, 0);
    } finally { writeFileSync(receipt, original); }
    let report;
    for (let i = 0; ; i++) {
      const r = run(join(root, 'keebzy.exe'), ['remove', '--root', root, '--json']);
      if (r.status === 0) { report = JSON.parse(r.stdout); break; }
      assert.ok(i < 10 && /still in use/.test(r.stderr), r.stderr);
      await sleep(500);
    }
    assert.equal(report.removed, true);
    assert.equal(report.finishing_after_exit, true);
    assert.notEqual(registration().status, 0, 'registration should be gone');
    await until('install folder removed', () => !existsSync(root), 15000);
  });
} catch (error) {
  failure = error;
  console.error('FAIL', error);
} finally {
  if(desk){desk.kill();writeFileSync(join(work,'controller-log.txt'),deskLog)}
  muse?.close();
  for (const client of agents) client.stop();
  for (const context of open) await context.close().catch(() => {});
  if (failure && existsSync(join(root, 'keebzy.json'))) {
    await until('fixture processes exit', () => !agents.size && !state('bridge.json'), 5000).catch(() => {});
    run(exe, ['remove', '--root', root, '--json']);
  }
  server.close();denied.close();
  const left = registration();
  if (left.status === 0 && left.stdout.includes(join(root, 'host.json'))) run('reg', ['delete', regKey, '/f']);
  const receipt = { host, passed, failed: failure ? String(failure.stack || failure) : null,
    registrationLeft: registration().status === 0, installLeft: existsSync(root) };
  writeFileSync(join(work, 'e2e-receipt.json'), JSON.stringify(receipt, null, 2));
  console.log(`${passed.length} steps passed${failure ? ', 1 failed' : ''}. Receipt: ${join(work, 'e2e-receipt.json')}`);
  process.exit(failure || receipt.registrationLeft ? 1 : 0);
}
