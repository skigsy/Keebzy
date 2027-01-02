// Verify and benchmark parallel background Windows UI Automation across separate windows.
// Usage: node tests/e2e/parallel-windows.mjs <keebzy.exe> <empty work folder>
import { guardFixture } from './fixture-lifetime.mjs';
import assert from 'node:assert/strict';
import { spawn, spawnSync } from 'node:child_process';
import { existsSync, mkdirSync, readdirSync, readFileSync, writeFileSync } from 'node:fs';
import { join, resolve } from 'node:path';
import { createInterface } from 'node:readline';
import { once } from 'node:events';
import { setTimeout as sleep } from 'node:timers/promises';

const exe = resolve(process.argv[2]);
const work = resolve(process.argv[3]);
mkdirSync(work, { recursive: true });
await guardFixture(work);
assert.deepEqual(readdirSync(work), [], 'Work folder must be empty.');

const root = join(work, 'install');
const run = (app, args) => spawnSync(app, args, { encoding: 'utf8', windowsHide: true });
function cli(...args) {
  const r = run(exe, [...args, '--root', root, '--json']);
  assert.equal(r.status, 0, r.stderr);
  return JSON.parse(r.stdout);
}

// Standalone WinForms fixture with configurable button delay and focus tracking.
const fixtureCs = `
using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
class ParallelWindow : Form {
  [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
  static void Main(string[] args) {
    string title = args[0];
    string logFile = args[1];
    string readyFile = args[2];
    int delayMs = int.Parse(args[3]);
    int x = int.Parse(args[4]);
    int y = int.Parse(args[5]);
    Application.EnableVisualStyles();
    var form = new Form {
      Text = title, Width = 360, Height = 220,
      StartPosition = FormStartPosition.Manual, Location = new Point(x, y)
    };
    int count = 0;
    int activatedAfterArm = 0;
    string armFile = args[6];
    var nameBox = new TextBox { AccessibleName = "Name", Left = 16, Top = 16, Width = 280 };
    var notesBox = new TextBox { AccessibleName = "Notes", Left = 16, Top = 50, Width = 280 };
    var status = new Label { Text = "Count: 0", Left = 16, Top = 132, Width = 280 };
    var apply = new Button { Text = "Apply", Left = 16, Top = 86, Width = 120, Height = 32 };
    form.Activated += (s, e) => { if (File.Exists(armFile)) activatedAfterArm++; };
    apply.Click += (s, e) => {
      long t0 = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
      bool wasFg = GetForegroundWindow() == form.Handle;
      if (delayMs > 0) Thread.Sleep(delayMs);
      count++;
      status.Text = "Count: " + count;
      long t1 = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
      File.AppendAllText(logFile, t0 + "," + t1 + "," + nameBox.Text + "|" + notesBox.Text + "," + count + "," + (wasFg ? "1" : "0") + "," + activatedAfterArm + "\\n");
    };
    form.Controls.AddRange(new Control[] { nameBox, notesBox, apply, status });
    form.Shown += (s, e) => File.WriteAllText(readyFile, form.Handle.ToInt64().ToString());
    var timeout = new System.Windows.Forms.Timer { Interval = 180000 };
    timeout.Tick += (s, e) => form.Close();
    timeout.Start();
    Application.Run(form);
  }
}
`;

const fixturePath = join(work, 'ParallelFixture.exe');
const csPath = join(work, 'ParallelFixture.cs');
writeFileSync(csPath, fixtureCs);
const csc = join(process.env.SystemRoot, 'Microsoft.NET', 'Framework64', 'v4.0.30319', 'csc.exe');
const compile = run(csc, ['/nologo', '/target:winexe', '/optimize+', '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll', `/out:${fixturePath}`, csPath]);
assert.equal(compile.status, 0, compile.stdout + compile.stderr);

const armFile = join(work, 'focus-armed');
const children = [];
async function spawnWindow(title, logFile, delayMs, x, y) {
  const ready = join(work, `ready-${title.replace(/\W+/g, '_')}`);
  const child = spawn(fixturePath, [title, logFile, ready, String(delayMs), String(x), String(y), armFile], { cwd: work, windowsHide: false });
  children.push(child);
  for (let i = 0; i < 80 && !existsSync(ready); i++) await sleep(50);
  assert.ok(existsSync(ready), `Window ${title} did not open`);
  return { child, title, logFile, hwnd: readFileSync(ready, 'utf8').trim() };
}

async function startAgent(name) {
  const env = { ...process.env };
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
  const req = (method, params) => new Promise((resolve, reject) => {
    const id = ++seq;
    const timer = setTimeout(() => reject(new Error(`Timeout: ${name} ${method}`)), 25000);
    waiting.set(id, result => { clearTimeout(timer); resolve(result); });
    proc.stdin.write(JSON.stringify({ jsonrpc: '2.0', id, method, params }) + '\n');
  });
  await req('initialize', { protocolVersion: '2025-06-18', capabilities: {}, clientInfo: { name, version: '1' } });
  const call = async (tool, args = {}) => {
    const r = await req('tools/call', { name: tool, arguments: args });
    const text = r.content[0].text;
    let data = null;
    try { data = JSON.parse(text); } catch {}
    return { error: r.isError === true, text, data };
  };
  const ok = async (tool, args = {}) => {
    const res = await call(tool, args);
    assert.equal(res.error, false, `${name} ${tool} failed: ${res.text}`);
    return res.data;
  };
  return {
    proc, call, ok,
    async close() {
      if (proc.exitCode === null) {
        const done = once(proc, 'exit');
        proc.stdin.end();
        await done;
      }
    },
  };
}

let agentA, agentB;
try {
  cli('install', 'desktop');
  cli('mode', 'set', 'autopilot', 'default');

  const logA = join(work, 'log-a.csv');
  const logB = join(work, 'log-b.csv');
  const logUser = join(work, 'log-user.csv');
  const DELAY = 250;
  const winA = await spawnWindow('Keebzy Parallel A', logA, DELAY, 80, 80);
  const winB = await spawnWindow('Keebzy Parallel B', logB, DELAY, 480, 80);
  const winUser = await spawnWindow('Keebzy User Active', logUser, 0, 260, 340);

  agentA = await startAgent('Agent A');
  agentB = await startAgent('Agent B');

  const findToken = async (agent, pid) => {
    const { windows } = await agent.ok('list_windows');
    const hit = windows.find(w => w.pid === pid);
    assert.ok(hit, `Window pid=${pid} not found`);
    return hit.window;
  };

  // Focus the user window if allowed, then arm focus-steal detection on A and B.
  const userToken = await findToken(agentA, winUser.child.pid);
  const focusRes = await agentA.ok('focus_window', { window: userToken });
  await sleep(100);
  writeFileSync(armFile, '1');

  const tokA = await findToken(agentA, winA.child.pid);
  const tokB = await findToken(agentB, winB.child.pid);

  // 1. Cross-window isolation: mutating A must NOT invalidate B's observation.
  const obsA = await agentA.ok('get_window_state', { window: tokA });
  const obsB = await agentB.ok('get_window_state', { window: tokB });
  const pick = (els, name) => els.find(e => e.name === name).element;

  await agentA.ok('desktop_fill', {
    window: tokA,
    fields: [{ element: pick(obsA.elements, 'Name'), value: 'iso-a' }],
    invoke: pick(obsA.elements, 'Apply'),
  });
  // B's pre-existing observation of Window B MUST still work without re-observing!
  const bAfterIso = await agentB.ok('desktop_fill', {
    window: tokB,
    fields: [{ element: pick(obsB.elements, 'Name'), value: 'iso-b' }],
    invoke: pick(obsB.elements, 'Apply'),
  });
  assert.equal(bAfterIso.invoked, true);
  console.log('ok  cross-window observation isolation (Window A edit preserved Window B tokens)');

  // 2. Benchmark: 4 serial rounds vs 4 parallel rounds with 250ms simulated work per window.
  const doFill = async (agent, tok, state, tag) => {
    const els = state.elements;
    const res = await agent.ok('desktop_fill', {
      window: tok,
      fields: [
        { element: pick(els, 'Name'), value: tag },
        { element: pick(els, 'Notes'), value: 'note-' + tag },
      ],
      invoke: pick(els, 'Apply'),
    });
    return res.after;
  };

  let stateA = await agentA.ok('get_window_state', { window: tokA });
  let stateB = await agentB.ok('get_window_state', { window: tokB });

  const ROUNDS = 4;
  const serialStart = performance.now();
  for (let i = 0; i < ROUNDS; i++) {
    stateA = await doFill(agentA, tokA, stateA, `ser-a-${i}`);
    stateB = await doFill(agentB, tokB, stateB, `ser-b-${i}`);
  }
  const serialMs = Math.round(performance.now() - serialStart);

  const preParallelLinesA = readFileSync(logA, 'utf8').trim().split('\n').length;
  const preParallelLinesB = readFileSync(logB, 'utf8').trim().split('\n').length;

  const parallelStart = performance.now();
  for (let i = 0; i < ROUNDS; i++) {
    [stateA, stateB] = await Promise.all([
      doFill(agentA, tokA, stateA, `par-a-${i}`),
      doFill(agentB, tokB, stateB, `par-b-${i}`),
    ]);
  }
  const parallelMs = Math.round(performance.now() - parallelStart);

  // Verify genuine timestamp overlap between A and B during parallel rounds!
  const parseLog = (file, skip) => readFileSync(file, 'utf8').trim().split('\n').slice(skip).map(line => {
    const [t0, t1] = line.split(',');
    return { t0: Number(t0), t1: Number(t1) };
  });
  const parA = parseLog(logA, preParallelLinesA);
  const parB = parseLog(logB, preParallelLinesB);
  assert.equal(parA.length, ROUNDS);
  assert.equal(parB.length, ROUNDS);
  let overlaps = 0;
  for (let i = 0; i < ROUNDS; i++) {
    if (Math.max(parA[i].t0, parB[i].t0) < Math.min(parA[i].t1, parB[i].t1)) overlaps++;
  }
  assert.ok(overlaps >= ROUNDS - 1, `Expected concurrent overlap in parallel rounds, got ${overlaps}/${ROUNDS}`);
  assert.ok(parallelMs < serialMs * 0.78, `Expected parallel (${parallelMs}ms) to beat serial (${serialMs}ms) cleanly`);
  console.log(`ok  true parallel background UIA: serial=${serialMs}ms parallel=${parallelMs}ms speedup=${(serialMs / parallelMs).toFixed(2)}x overlaps=${overlaps}/${ROUNDS}`);

  // 3. Verify background UIA never stole foreground focus to Window A or Window B.
  const checkNoFocusSteal = (file, label) => {
    const rows = readFileSync(file, 'utf8').trim().split('\n').map(l => l.split(','));
    for (const r of rows) {
      assert.equal(r[4], '0', `${label} became foreground during background UIA`);
      assert.equal(r[5], '0', `${label} received WM_ACTIVATE during background UIA`);
    }
  };
  checkNoFocusSteal(logA, 'Window A');
  checkNoFocusSteal(logB, 'Window B');
  const listedAfter = await agentA.ok('list_windows');
  const afterFg = listedAfter.windows.find(w => w.foreground);
  assert.notEqual(afterFg?.pid, winA.child.pid, 'Window A must not be foreground after background UIA');
  assert.notEqual(afterFg?.pid, winB.child.pid, 'Window B must not be foreground after background UIA');
  console.log(`ok  background UIA never stole focus (0 activations on A and B, fg=${afterFg?.title || 'other'}, userFocused=${focusRes.foreground})`);

  // 4. Same-window conflict protection: two agents racing on Target A must serialize,
  //    with exactly one winner and stale_element on the loser (zero double-click).
  const tokAForB = await findToken(agentB, winA.child.pid);
  const [raceA, raceB] = await Promise.all([
    agentA.ok('get_window_state', { window: tokA }),
    agentB.ok('get_window_state', { window: tokAForB }),
  ]);
  const beforeCount = readFileSync(logA, 'utf8').trim().split('\n').length;
  const [r1, r2] = await Promise.all([
    agentA.call('desktop_action', { window: tokA, element: pick(raceA.elements, 'Apply'), action: 'invoke' }),
    agentB.call('desktop_action', { window: tokAForB, element: pick(raceB.elements, 'Apply'), action: 'invoke' }),
  ]);
  const afterCount = readFileSync(logA, 'utf8').trim().split('\n').length;
  assert.equal(afterCount - beforeCount, 1, 'Exactly one action must fire on same-window race');
  assert.equal([r1.error, r2.error].filter(Boolean).length, 1, 'One contender must be rejected');
  const loser = r1.error ? r1 : r2;
  assert.match(loser.text, /stale_element/, `Expected stale_element on loser, got: ${loser.text}`);
  console.log('ok  same-window race serialized cleanly: 1 applied, 1 stale_element, zero double-input');

  // 5. Instant Stop blocks both concurrent agents immediately.
  writeFileSync(join(root, 'state', 'control.json'), JSON.stringify({ state: 'stopped', changed_ms: Date.now(), by: 'owner' }));
  const [s1, s2] = await Promise.all([
    agentA.call('list_windows'),
    agentB.call('list_windows'),
  ]);
  assert.ok(s1.error && /stopped/i.test(s1.text));
  assert.ok(s2.error && /stopped/i.test(s2.text));
  console.log('ok  Stop immediately blocked both parallel agents');

  writeFileSync(join(work, 'parallel-benchmark.json'), JSON.stringify({
    rounds: ROUNDS, delayMs: DELAY, serialMs, parallelMs,
    speedup: Number((serialMs / parallelMs).toFixed(2)),
    overlaps, focusPreserved: true, sameWindowSerialized: true, stopEnforced: true,
  }, null, 2));
} finally {
  if (agentA) await agentA.close().catch(() => {});
  if (agentB) await agentB.close().catch(() => {});
  for (const child of children) {
    if (child.exitCode === null) {
      const done = once(child, 'exit');
      child.kill();
      await done.catch(() => {});
    }
  }
  if (existsSync(join(root, 'receipt.json'))) {
    assert.ok(cli('remove').removed);
    assert.ok(!existsSync(root));
  }
}
