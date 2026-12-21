// Run on an interactive, non-elevated Windows desktop. No real input or approvals.
// node tests/e2e/desktop-windows.mjs <keebzy.exe> <empty work folder>
import assert from 'node:assert/strict';
import { spawn, spawnSync } from 'node:child_process';
import { existsSync, mkdirSync, readdirSync, readFileSync, writeFileSync, appendFileSync, rmSync } from 'node:fs';
import { resolve, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { createInterface } from 'node:readline';
import { setTimeout as sleep } from 'node:timers/promises';
import { once } from 'node:events';
import { museFixture } from './muse.mjs';

const exe = resolve(process.argv[2]), work = resolve(process.argv[3]);
mkdirSync(work, { recursive: true });
assert.deepEqual(readdirSync(work), []);
const root = join(work, 'install');
const run = (app, args) => spawnSync(app, args, { encoding: 'utf8', windowsHide: true });
function cli(...args) {
  const r = run(exe, [...args, '--root', root, '--json']);
  assert.equal(r.status, 0, r.stderr);
  return JSON.parse(r.stdout);
}
const target = join(work, 'WindowFixture.exe');
const built = run(join(process.env.SystemRoot, 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'),
  ['/nologo', '/target:winexe', '/out:' + target, fileURLToPath(new URL('WindowFixture.cs', import.meta.url))]);
assert.equal(built.status, 0, built.stdout);
let fixture, mcp, id = 0;
const pending = new Map();
function request(method, params) {
  return new Promise((done, reject) => {
    const key = ++id;
    const timeout = setTimeout(() => reject(Error('Timeout: ' + method)), 18000);
    pending.set(key, result => { clearTimeout(timeout); done(result); });
    mcp.stdin.write(JSON.stringify({ jsonrpc: '2.0', id: key, method, params }) + '\n');
  });
}
async function call(session, name, args = {}, refusal) {
  const r = await request('tools/call', { name, arguments: args, _meta: { 'keebzy.dev/session': session } });
  const text = r.content[0].text;
  assert.equal(r.isError, !!refusal, name + (r.isError ? ': ' + text : ' unexpectedly succeeded'));
  if (refusal) return assert.match(text, refusal);
  return JSON.parse(text);
}
async function find(session) {
  const r = await call(session, 'list_windows');
  const w = r.windows.find(w => w.pid === fixture.pid);
  assert.ok(w, 'fixture visible');
  assert.equal(w.denied, null);
  assert.equal(w.title, 'Keebzy test target');
  return w.window;
}
async function button(session, window) {
  const { elements } = await call(session, 'get_window_state', { window });
  assert.ok(!elements.some(t => t.name === 'Private'));
  assert.ok(elements.some(t => t.name === 'Public' && t.edit));
  const b = elements.find(t => t.name === 'Test only' && t.invoke);
  assert.ok(b);
  return { window, element: b.element, action: 'invoke' };
}
async function openFixture() {
  const ready = join(work, 'ready');
  rmSync(ready, { force: true });
  fixture = spawn(target, [], { cwd: work, stdio: 'ignore' });
  for (let i = 0; i < 80 && !existsSync(ready); i++) await sleep(100);
  assert.ok(existsSync(ready));
}
async function closeFixture() {
  if (fixture.exitCode === null && fixture.signalCode === null) {
    const finished = once(fixture, 'exit');
    fixture.kill();
    await finished;
  }
}
const muse = museFixture(work);
try {
  const info = cli('install', 'desktop');
  assert.equal(info.yield_to, 'auto');
  assert.equal(info.host, null);
  assert.equal(info.extension_dir, null);
  assert.ok(cli('verify').ok);
  await openFixture();
  mcp = spawn(info.mcp.command, info.mcp.args, { windowsHide: true, env: { ...process.env, KEEBZY_TEST_DESKTOP_MODE: '' } });
  createInterface({ input: mcp.stdout }).on('line', line => {
    const msg = JSON.parse(line);
    pending.get(msg.id)?.(msg.result);
    pending.delete(msg.id);
  });
  const init = await request('initialize', { clientInfo: { name: 'Fixture' } });
  assert.match(init.instructions, /list_windows/);
  assert.deepEqual((await request('tools/list', {})).tools.map(t => t.name),
    ['list_windows', 'get_window_state', 'desktop_action', 'desktop_fill', 'clipboard_write', 'focus_window', 'screenshot', 'press_key', 'resume_control', 'run_verified']);
  await call('a', 'list_pages', {}, /Unknown tool/);
  const [a, b] = await Promise.all([find('a'), find('b')]);
  assert.match(run(exe, ['remove', '--root', root]).stderr, /still in use/);
  assert.ok(cli('verify').ok);
  assert.notEqual(a, b);
  await call('b', 'get_window_state', { window: a }, /observe_windows_first/);
  const old = await button('a', a);
  const other = await button('b', b);
  await call('b', 'desktop_action', { ...old, window: b }, /stale_element/);
  assert.ok(readFileSync(join(root,'KeebzyDesktop.exe')).includes(Buffer.from('--test-auto-approve','utf16le')),
    'clipboard test requires a fixture-only helper');
  const clip=await call('a','clipboard_write',{text:'synthetic text only'});
  assert.deepEqual(clip,{written:true,fixture:true});
  await call('a','clipboard_write',{text:'no observation'},/observe_windows_first/);
  await call('b','clipboard_write',{text:'test',files:[]},/invalid_arguments/);
  assert.ok(!JSON.stringify(clip).includes('synthetic'));
  console.log('ok  isolated clipboard sink, no review, no readback, no approval of mixed types');
  await call('a', 'desktop_action', old, /stale_element/);
  await call('b', 'desktop_action', other, /stale_element/);
  console.log('ok  desktop only, isolated window and element tokens, password exclusion, stale snapshots');
  if (muse) {
    const pendingReview = call('a', 'desktop_action', await button('a', a), /peer_control/);
    pendingReview.catch(() => {});
    await sleep(750);
    muse.start();
    await pendingReview;
    assert.equal(cli('verify').status.peer, 'peer_control');
    muse.end('other');
    await call('b', 'desktop_action', await button('b', b), /peer_control/);
    const observed = await button('a', await find('a'));
    muse.end();
    await call('a','desktop_action', observed, /observe_windows_first/);
    assert.ok(!existsSync(join(work,'acted')));
    console.log('ok  peer cancels review, permits reads and invalidates earlier observations');
  }
  const first = await button('a', muse ? await find('a') : a);
  const second = await button('b', muse ? await find('b') : b);
  await button('c',await find('c'));
  const wait = call('a', 'desktop_action', first, /stopped/i);
  // Surface the original frame assertion even if cleanup disconnects this pending review.
  wait.catch(() => {});
  const sampleFrame = mode => run(target, [join(root,'KeebzyDesktop.exe'),mode]).status;
  const checkFrame = mode => assert.equal(sampleFrame(mode), 0, 'desktop edge ' + mode);
  // A peer transition can move the frame between helpers. Wait for the first
  // visible frame, then require the fixture's full 25-sample stability check.
  const deadline = performance.now() + 5000;
  let frame;
  while ((frame = sampleFrame('visible')) === 4 && performance.now() < deadline) await sleep(90);
  assert.equal(frame, 0, 'stable desktop frame before both pending reviews');
  let peerSettled = false;
  const peerReview = call('b', 'desktop_action', second, /stopped/i);
  peerReview.then(() => { peerSettled = true; }, () => { peerSettled = true; });
  await sleep(600);
  assert.equal(peerSettled, false, 'a second review waits without holding the input lock');
  checkFrame('visible');
  writeFileSync(join(root, 'state', 'control.json'), JSON.stringify({state:'stopped',changed_ms:Date.now()}));
  await wait;
  await peerReview;
  await call('b', 'list_windows', {}, /stopped/i);
  // c stays idle across another agent's Stop and resume.
  await sleep(400);
  checkFrame('hidden');
  await call('b', 'resume_control');
  await call('c','clipboard_write',{text:'stale'},/observe_windows_first/);
  mcp.stdin.write(JSON.stringify({jsonrpc:'2.0',method:'notifications/keebzy/session_closed',
    params:{_meta:{'keebzy.dev/session':'c'}}})+'\n');
  await call('a', 'desktop_action', first, /observe_windows_first/);
  await find('a');
  assert.ok(!existsSync(join(work, 'acted')));
  console.log('ok  concurrent reviews, stop across clients, fresh start');
  // Only the freshly observed 'a' helper remains after Stop and explicit resume.
  const targetAction = await button('a', await find('a'));
  const interrupted = call('a', 'desktop_action', targetAction, /desktop_interrupted/);
  await sleep(750);
  const crash = spawnSync('powershell.exe', ['-NoProfile', '-NonInteractive', '-Command',
    // The conversation's helper, not the agents overlay that runs from the same file.
    "$ErrorActionPreference='Stop'; $helpers=@(Get-CimInstance Win32_Process -Filter \"Name='KeebzyDesktop.exe'\" | " +
    "Where-Object { $_.ExecutablePath -eq $env:TEST_HELPER -and $_.CommandLine -notlike '*--overlay*' }); " +
    "if($helpers.Count -ne 1){throw 'Fixture identity ambiguous'}; $p=Get-Process -Id $helpers[0].ProcessId; $p.Kill(); $p.WaitForExit(3000)"],
    {windowsHide:true, encoding:'utf8', env:{...process.env, TEST_HELPER:join(root,'KeebzyDesktop.exe')}});
  assert.equal(crash.status, 0, crash.stderr);
  await interrupted;
  await call('a', 'desktop_action', targetAction, /observe_windows_first/);
  const replacement = await find('a');
  assert.notEqual(replacement, targetAction.window);
  await call('a', 'desktop_action', targetAction, /observe_windows_first/);
  assert.ok(!existsSync(join(work,'acted')));
  console.log('ok  crash during review retires all tokens without replay, fresh observation recovers');
  const closingAction = await button('a', replacement);
  const peerAction = await button('b', await find('b'));
  const review = call('a', 'desktop_action', closingAction, /window_changed.*list_windows/);
  const peerClosing = call('b', 'desktop_action', peerAction, /window_changed.*list_windows/);
  // If setup fails, the request can settle during teardown.
  review.catch(() => {});
  peerClosing.catch(() => {});
  await sleep(700);
  const closedAt = performance.now();
  await closeFixture();
  await review;
  await peerClosing;
  assert.ok(performance.now() - closedAt < 4000, 'stale approval held the input seat');
  await call('a', 'get_window_state', { window: closingAction.window }, /window_changed.*list_windows/);
  await call('a', 'desktop_action', closingAction, /window_changed.*list_windows/);
  await openFixture();
  const reopened = await find('a');
  assert.notEqual(reopened, closingAction.window);
  await button('a', reopened);
  await call('a', 'desktop_action', { ...closingAction, window: reopened }, /stale_element/);
  assert.ok(!existsSync(join(work, 'acted')));
  console.log('ok  closing the target cancels review, same-client observation recovers after reopening, stale input withheld');
  await call('c','list_pages',{},/Unknown tool/);
  // Only calls to tools reserve a slot. Discovery and closing a lane need none.
  for (let i = 0; i < 13; i++) await call('lane' + i, 'list_pages', {}, /Unknown tool/);
  await call('overflow', 'list_pages', {}, /client_limit/);
  mcp.stdin.write(JSON.stringify({ jsonrpc: '2.0', method: 'notifications/keebzy/session_closed',
    params: { _meta: { 'keebzy.dev/session': 'a' } } }) + '\n');
  await call('overflow', 'list_pages', {}, /Unknown tool/);
  console.log('ok  bounded shared conversations and immediate slot reuse');
  // Feature-harness clients exercise the real approval/lease/invoke/readback
  // paths against the disposable fixture only.
  async function startActionClient(mode) {
    const env = { ...process.env, KEEBZY_TEST_DESKTOP_MODE: mode };
    // Name the client by its clientInfo even when this test runs inside an agent app.
    delete env.T3CODE_THREAD_ID;
    delete env.KEEBZY_CLIENT;
    const proc = spawn(info.mcp.command, info.mcp.args, { windowsHide: true, env });
    const waiting = new Map();
    let seq = 0;
    createInterface({ input: proc.stdout }).on('line', line => {
      const msg = JSON.parse(line);
      if (msg.id != null && waiting.has(msg.id)) { waiting.get(msg.id)(msg); waiting.delete(msg.id); }
    });
    const request = (method, params) => new Promise((done, reject) => {
      const id = ++seq;
      const timer = setTimeout(() => reject(Error('Timeout: ' + method)), 18000);
      waiting.set(id, msg => { clearTimeout(timer); done(msg.result); });
      proc.stdin.write(JSON.stringify({ jsonrpc: '2.0', id, method, params }) + '\n');
    });
    await request('initialize', { clientInfo: { name: 'Action fixture' } });
    const call = async (name, args = {}, refusal) => {
      const r = await request('tools/call', { name, arguments: args, _meta: { 'keebzy.dev/session': 'actions' } });
      const text = r.content[0].text;
      if (refusal) {
        assert.equal(r.isError, true, name + ': ' + text);
        assert.match(text, refusal); return JSON.parse(text.startsWith("{")?text:"null");
      }
      assert.equal(r.isError, false, name + ': ' + text);
      let data = null;
      try { data = JSON.parse(text); } catch {}
      return { data, content: r.content };
    };
    return {
      proc, call,
      async close() {
        if (proc.exitCode === null) {
          const done = once(proc, 'exit');
          proc.stdin.end();
          await done;
        }
      },
    };
  }
  const approveClient = await startActionClient('approve');
  const leaseClient = await startActionClient('lease');
  try {
    const list = await approveClient.call('list_windows');
    const w = list.data.windows.find(x => x.pid === fixture.pid);
    assert.ok(w);
    let state = await approveClient.call('get_window_state', { window: w.window });
    let els = state.data.elements;
    const publicField = els.find(e => e.name === 'Public' && e.edit);
    const increment = els.find(e => e.name === 'Increment' && e.invoke);
    assert.ok(publicField && increment, JSON.stringify(els));
    assert.equal(publicField.value, '');
    assert.ok(!els.some(e => e.name === 'Private'));
    await approveClient.call('desktop_action', { window: w.window, element: publicField.element, action: 'set_value', value: 'hello' });
    state = await approveClient.call('get_window_state', { window: w.window });
    els = state.data.elements;
    assert.equal(els.find(e => e.name === 'Public').value, 'hello');
    await approveClient.call('desktop_action', { window: w.window, element: els.find(e => e.name === 'Increment').element, action: 'invoke' });
    assert.equal(readFileSync(join(work, 'count'), 'utf8'), '1');
    const shot = await approveClient.call('screenshot', { window: w.window });
    assert.equal(shot.content[0].type, 'text');
    assert.equal(shot.content[1].type, 'image');
    assert.ok(shot.content[1].data.startsWith('iVBORw0KGgo'), 'PNG screenshot');
    const focused = await approveClient.call('focus_window', { window: w.window });
    assert.equal(typeof focused.data.foreground, 'boolean');
    await approveClient.call('press_key', { window: w.window, key: 'NotAKey' }, /invalid_key/);
    // One approval can cover a five-minute lease for subsequent ordinary actions.
    const leaseList = await leaseClient.call('list_windows');
    const lw = leaseList.data.windows.find(x => x.pid === fixture.pid);
    let ls = await leaseClient.call('get_window_state', { window: lw.window });
    let le = ls.data.elements.find(e => e.name === 'Increment');
    const firstStart = Date.now();
    await leaseClient.call('desktop_action', { window: lw.window, element: le.element, action: 'invoke' });
    const firstMs = Date.now() - firstStart;
    ls = await leaseClient.call('get_window_state', { window: lw.window });
    le = ls.data.elements.find(e => e.name === 'Increment');
    const secondStart = Date.now();
    await leaseClient.call('desktop_action', { window: lw.window, element: le.element, action: 'invoke' });
    const secondMs = Date.now() - secondStart;
    assert.equal(readFileSync(join(work, 'count'), 'utf8'), '3');
    assert.ok(firstMs >= 150, 'first action waits for review: ' + firstMs);
    assert.ok(secondMs < firstMs, `lease skips the review wait: ${firstMs} vs ${secondMs}`);
    console.log('ok  desktop readback, invoke, lease approval, screenshot, focus and invalid key guard');
    // One reviewed call fills several fields, activates a control and returns
    // the window afterwards with fresh tokens.
    ls = await leaseClient.call('get_window_state', { window: lw.window });
    const pick = (els, name) => els.find(e => e.name === name).element;
    const filled = await leaseClient.call('desktop_fill', { window: lw.window,
      fields: [{ element: pick(ls.data.elements, 'Public'), value: 'alpha' }, { element: pick(ls.data.elements, 'Notes'), value: 'beta' }],
      invoke: pick(ls.data.elements, 'Increment') });
    assert.equal(filled.data.filled, 2);
    assert.equal(filled.data.invoked, true);
    assert.equal(readFileSync(join(work, 'fields'), 'utf8'), 'alpha|beta');
    assert.equal(readFileSync(join(work, 'count'), 'utf8'), '4');
    const after = filled.data.after.elements;
    assert.equal(after.find(e => e.name === 'Notes').value, 'beta');
    // Tokens from the earlier observation are spent; the returned ones work.
    await leaseClient.call('desktop_action', { window: lw.window, element: pick(ls.data.elements, 'Increment'), action: 'invoke' }, /stale_element/);
    const acted = await leaseClient.call('desktop_action', { window: lw.window, element: pick(after, 'Increment'), action: 'invoke' });
    assert.equal(readFileSync(join(work, 'count'), 'utf8'), '5');
    assert.ok(acted.data.after.elements.some(e => e.name === 'Increment'));
    await leaseClient.call('desktop_fill', { window: lw.window, fields: [{ element: pick(acted.data.after.elements, 'Public'), value: 'x' }], invoke: pick(ls.data.elements, 'Increment') }, /stale_element/);
    assert.equal(readFileSync(join(work, 'count'), 'utf8'), '5');
    console.log('ok  desktop_fill fills and activates in one review, actions return fresh tokens, stale tokens refused');
    const ready = await leaseClient.call('get_window_state', { window:lw.window });
    const firstIncrement=pick(ready.data.elements,'Increment');
    await leaseClient.call('desktop_action',{window:lw.window,element:firstIncrement,action:'invoke',deadlineMs:1},/deadline_before_input/);
    assert.equal(readFileSync(join(work,'count'),'utf8'),'5');
    const verified = await leaseClient.call('run_verified',{window:lw.window,first:firstIncrement,
      steps:[{action:'click',name:'Increment',expectText:'Count: 6'}]});
    assert.equal(verified.data.completed,1);
    assert.equal(readFileSync(join(work,'count'),'utf8'),'6');
    await leaseClient.call('run_verified',{window:lw.window,first:firstIncrement,
      steps:[{action:'click',name:'Increment',expectText:'Count: 7'}]},/stale_element|observe_windows_first/);
    assert.equal(readFileSync(join(work,'count'),'utf8'),'6');
    console.log('ok  verified desktop invoke, postcondition and stale token protection');
    const flow=async expected=>{
      const current=await leaseClient.call('get_window_state',{window:lw.window});
      return leaseClient.call('run_verified',{window:lw.window,first:pick(current.data.elements,'Start'),
        steps:[{action:'click',name:'Start',expect:'Ready'},{action:'click',name:'Ready',expectText:expected}]},
        expected==='Start'?undefined:/condition_timeout/);
    };
    assert.equal((await flow('Start')).data.completed,2);
    assert.equal(readFileSync(join(work,'transitions'),'utf8'),'2');
    const partial=await flow('Never appears');
    assert.deepEqual([partial.completed,partial.stoppedAt,partial.uncertain],[1,2,true]);
    assert.equal(readFileSync(join(work,'transitions'),'utf8'),'4');
    console.log('ok  Windows chains from fresh UIA and never repeats an unconfirmed action');
    // Every conversation appears on the one agents overlay: names, actions and
    // titles only, never typed values.
    const activityDir = join(root, 'state', 'activity');
    const published = readdirSync(activityDir).filter(f => /^\d+\.json$/.test(f))
      .map(f => readFileSync(join(activityDir, f), 'utf8')).join('\n');
    assert.match(published, /"label":"Action fixture"/);
    assert.match(published, /"route":"desktop"/);
    assert.ok(!/alpha|beta|hello/.test(published), 'no typed values published');
    const colorDir = join(root, 'state', 'colors');
    const colorFiles = readdirSync(colorDir).filter(f => /^[0-9a-f]{64}\.json$/.test(f));
    const colorRecord = (label) => colorFiles.map(f => ({ file: f, key: f.slice(0, 64),
      ...JSON.parse(readFileSync(join(colorDir, f), 'utf8')) })).find(r => r.label === label);
    const fixtureColor = colorRecord('Action fixture');
    assert.ok(fixtureColor, 'desktop agent has a persisted color record');
    assert.ok(['blue', 'purple', 'cyan', 'green', 'orange', 'pink', 'yellow', 'red'].includes(fixtureColor.auto));
    assert.match(published, new RegExp('"agentKey":"' + fixtureColor.key + '"'));
    assert.match(published, new RegExp('"color":"' + (fixtureColor.chosen || fixtureColor.auto) + '"'));
    const chosen = fixtureColor.auto === 'red' ? 'blue' : 'red';
    writeFileSync(join(colorDir, fixtureColor.file), JSON.stringify({
      agent: fixtureColor.agent, label: fixtureColor.label, auto: fixtureColor.auto,
      chosen, updated_ms: Date.now(),
    }));
    await Promise.all([approveClient.call('list_windows'), leaseClient.call('list_windows')]);
    const activityFor = () => readdirSync(activityDir).filter(f => /^\d+\.json$/.test(f))
      .flatMap(f => JSON.parse(readFileSync(join(activityDir, f), 'utf8')).agents)
      .filter(a => a.label === 'Action fixture');
    assert.ok(activityFor().length > 0 && activityFor().every(a => a.color === chosen), 'chosen color reaches activity');
    let overlay;
    for (let i = 0; i < 40 && !overlay?.visible; i++) {
      await sleep(150);
      try { overlay = JSON.parse(readFileSync(join(root, 'state', 'overlay.json'), 'utf8')); } catch {}
    }
    assert.ok(overlay?.visible && overlay.agents >= 1, JSON.stringify(overlay));
    console.log('ok  agents overlay lists the conversation without values');
  } finally {
    await approveClient.close();
    await leaseClient.close();
  }
  appendFileSync(join(root, 'KeebzyDesktop.exe'), 'tampered');
  assert.notEqual(run(exe, ['verify', '--root', root]).status, 0);
  await call('c', 'list_windows', {}, /desktop_unavailable/);
  console.log('ok  replaced adapter refused');
} finally {
  muse?.close();
  if (fixture) await closeFixture();
  if (mcp && mcp.exitCode === null) {
    const finished = once(mcp, 'exit');
    mcp.stdin.end();
    await finished;
  }
  if (existsSync(join(root, 'receipt.json'))) {
    assert.ok(cli('remove').removed);
    assert.ok(!existsSync(root));
    console.log('ok  removed fixture install');
  }
}
