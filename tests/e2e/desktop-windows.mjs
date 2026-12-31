// Run on an interactive, non-elevated Windows desktop. No real input or approvals.
// node tests/e2e/desktop-windows.mjs <keebzy.exe> <empty work folder>
import { guardFixture } from './fixture-lifetime.mjs';
import assert from 'node:assert/strict';
import { spawn, spawnSync } from 'node:child_process';
import { existsSync, mkdirSync, readdirSync, readFileSync, writeFileSync, renameSync, watch, appendFileSync, rmSync } from 'node:fs';
import { resolve, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { randomUUID } from 'node:crypto';
import { createInterface } from 'node:readline';
import { setTimeout as sleep } from 'node:timers/promises';
import { once } from 'node:events';
import { museFixture } from './muse.mjs';

const exe = resolve(process.argv[2]), work = resolve(process.argv[3]);
mkdirSync(work, { recursive: true });
await guardFixture(work);
assert.deepEqual(readdirSync(work), []);
const root = join(work, 'install');
const run = (app, args) => spawnSync(app, args, { encoding: 'utf8', windowsHide: true });
function cli(...args) {
  const r = run(exe, [...args, '--root', root, '--json']);
  assert.equal(r.status, 0, r.stderr);
  return JSON.parse(r.stdout);
}
const target = join(work, 'WindowFixture.exe');
// Exercise mode withdrawal synchronously between two UIA field mutations.
// This fault is confined to the disposable child and its isolated installation.
const source = join(work, 'ModeFixture.cs');
const stateDir = join(root, 'state'), modeFile = join(stateDir, 'modes.json');
const reviewsDir = join(stateDir, 'reviews');
const policy = (mode, sessions = {}) => JSON.stringify({default:mode, integrations:{}, sessions, revision:randomUUID()});
function setMode(mode, sessions) {
  writeFileSync(modeFile + '.new', policy(mode, sessions));
  renameSync(modeFile + '.new', modeFile);
}
function pendingCards() {
  if (!existsSync(reviewsDir)) return [];
  return readdirSync(reviewsDir).filter(f => f.endsWith('.json')).flatMap(f => {
    try { return [JSON.parse(readFileSync(join(reviewsDir, f), 'utf8'))]; } catch { return []; }
  });
}
async function waitForCard(predicate) {
  for (let i=0;i<80;i++) {
    const card = pendingCards().find(predicate);
    if(card)return card;
    await sleep(50);
  }
  throw new Error('Expected one Windows review');
}
const decision = (id, value) => writeFileSync(join(reviewsDir, id + '.decision'), value, {flag:'wx'});
writeFileSync(join(work, 'passenger.json'), policy('passenger'));
const fixtureSource = readFileSync(fileURLToPath(new URL('WindowFixture.cs', import.meta.url)), 'utf8')
  .replace('Interval=60000','Interval=180000')
  .replace('class WindowFixture : Form', `class ProbeButton : Button {
        [DllImport("user32.dll")]static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]static extern IntPtr GetFocus();
        protected override void WndProc(ref Message m){
            if(m.Msg!=0xF5){base.WndProc(ref m);return;}
            var foreground=GetForegroundWindow();var focus=GetFocus();
            base.WndProc(ref m);
            File.AppendAllText(Text=="Test only"?"reviewed-messages":"button-messages",foreground==GetForegroundWindow()&&focus==GetFocus()?"1":"!");
        }
    }
    class WindowFixture : Form`)
  .replace('var increment=new Button','var increment=new ProbeButton')
  .replace('var b=new Button','var b=new ProbeButton')
  .replace('    static int SampleEdges', `    delegate bool Visit(IntPtr h, IntPtr state);
    [DllImport("user32.dll")]static extern bool EnumWindows(Visit visit,IntPtr state);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern int GetWindowText(IntPtr h,System.Text.StringBuilder text,int length);
    static int SampleEdges`)
  .replace('if(args.Length==2)', `if(args.Length==3&&args[1]=="overlay"){
            IntPtr first=IntPtr.Zero;
            int frames=0;
            var start=Stopwatch.StartNew();
            // Cache only the image identity. Still enumerate every visible window
            // and verify its PID on every frame, including other installations.
            var images=new System.Collections.Generic.Dictionary<Tuple<IntPtr,int>,bool>();
            do {
                // Snapshot handles once. Repeated FindWindowEx walks can visit
                // the same HWND twice when separate installations change z-order.
                var visible=new System.Collections.Generic.HashSet<IntPtr>();
                EnumWindows((h,_)=>{
                    if(!IsWindowVisible(h))return true;
                    var title=new System.Text.StringBuilder(32);
                    if(GetWindowText(h,title,32)!=13||title.ToString()!="Keebzy agents")return true;
                    int pid;GetWindowThreadProcessId(h,out pid);
                    try{
                        var key=Tuple.Create(h,pid);bool ours;
                        if(!images.TryGetValue(key,out ours)){
                            using(var p=Process.GetProcessById(pid))
                                images[key]=ours=String.Equals(p.MainModule.FileName,args[0],StringComparison.OrdinalIgnoreCase);
                        }
                        if(ours)visible.Add(h);
                    }catch(ArgumentException){}
                    return true;
                },IntPtr.Zero);
                if(visible.Count!=1){
                    File.WriteAllText("continuity-failure.txt",frames+" "+String.Join(",",visible));
                    Environment.ExitCode=visible.Count>1?2:3;return;
                }
                IntPtr match=System.Linq.Enumerable.Single(visible);
                if(first==IntPtr.Zero)first=match;
                if(match!=first){Environment.ExitCode=4;return;}
                frames++;
                System.Threading.Thread.Sleep(50);
            }while(start.ElapsedMilliseconds<Int32.Parse(args[2]));
            File.WriteAllText("continuity.txt",first+" "+frames+" "+start.ElapsedMilliseconds);
            return;
        }
        if(args.Length==2)`)
  .replace('f.Controls.Add(flow);', `var export=new Button{Text="Export Budget.pdf",Left=115,Top=105,Width=140};
        export.Click+=(s,e)=>File.AppendAllText("exported","1");
        f.Controls.Add(export);
        if(args.Length==1&&args[0]=="cache"){
            for(int i=0;i<6;i++)
                new WindowFixture{Text="Cache "+i,ShowInTaskbar=false,Width=120,Height=70,
                    StartPosition=FormStartPosition.Manual,Left=30,Top=80}.Show();
            var rename=new Timer{Interval=40};
            rename.Tick+=(s,e)=>{
                if(!File.Exists("rename"))return;
                rename.Stop();f.Text="Renamed target";File.WriteAllText("renamed","ok");
            };
            rename.Start();
        }
        pub.TextChanged+=(s,e)=>{
            if(pub.Text=="drop-access"){
                File.WriteAllText("before-downgrade",notes.Text);
                File.Replace("passenger.json",Path.Combine("install","state","modes.json"),null);
            }
        };
        f.Controls.Add(flow);`);
writeFileSync(source, fixtureSource);
const built = run(join(process.env.SystemRoot, 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'),
  ['/nologo', '/target:winexe', '/out:' + target, source]);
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
async function openFixture(args = []) {
  const ready = join(work, 'ready');
  rmSync(ready, { force: true });
  fixture = spawn(target, args, { cwd: work, stdio: 'ignore' });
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
desktopSuite: try {
  const info = cli('install', 'desktop');
  assert.equal(info.yield_to, 'auto');
  assert.equal(info.host, null);
  assert.equal(info.extension_dir, null);
  assert.ok(cli('verify').ok);
  const statusPath=join(stateDir,'overlay.json');
  const readOverlay=()=>{try{return JSON.parse(readFileSync(statusPath,'utf8'));}catch{return null;}};
  const readyOverlay=async old=>{
    for(let i=0;i<100;i++){
      const now=readOverlay();
      if(now?.visible&&now.hwnd&&now.pid!==old&&Math.abs(Date.now()-now.heartbeat_ms)<4000)return now;
      await sleep(50);
    }
    throw new Error('Visible owner surface did not start');
  };
  const waitOverlay=async (condition,description)=>{
    for(let i=0;i<120;i++){
      const state=readOverlay();
      if(state?.hwnd&&Math.abs(Date.now()-state.heartbeat_ms)<4000&&condition(state))return state;
      await sleep(40);
    }
    throw Error('Missing controller state: '+description+' ('+readOverlay()?.phase+')');
  };
  const closeLane=session=>mcp.stdin.write(JSON.stringify({jsonrpc:'2.0',method:'notifications/keebzy/session_closed',
    params:{_meta:{'keebzy.dev/session':session}}})+'\n');
  const idle=await waitOverlay(o=>o.hidden&&!o.visible&&!o.agents,'tray only');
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
  assert.ok(readOverlay().hidden,'negotiating a transport must not wake activity');
  await call('wake','list_windows');
  const live=await waitOverlay(o=>o.visible&&o.agents===1,'first lane');
  assert.equal(live.hwnd,idle.hwnd);
  if(process.env.KEEBZY_CONTINUITY==='1'){
    const sample=spawnSync(target,[join(root,'KeebzyDesktop.exe'),'overlay','60500'],{cwd:work,windowsHide:true,timeout:70000});
    assert.equal(sample.status,0,'thinking controller changed or disappeared');
    const [hwnd,frames,ms]=readFileSync(join(work,'continuity.txt'),'utf8').split(' ').map(Number);
    const later=readOverlay();
    assert.ok(hwnd===idle.hwnd&&hwnd===later.hwnd&&frames>500&&later.agents===1&&later.heartbeat_ms>live.heartbeat_ms);
    console.log('ok  one visible thinking HWND across 1, 15 and 60 seconds', {hwnd,frames,ms});
  }
  await call('parallel','list_windows');
  await waitOverlay(o=>o.visible&&o.agents===2,'two lanes');
  closeLane('parallel');
  await waitOverlay(o=>o.visible&&o.agents===1&&o.hwnd===idle.hwnd,'remaining lane');
  closeLane('wake');
  await waitOverlay(o=>o.phase==='All done'&&o.visible,'confirmed completion');
  await call('interrupt-fade','list_windows');
  await sleep(1250);
  assert.ok(readOverlay().visible&&readOverlay().hwnd===idle.hwnd&&readOverlay().agents===1);
  closeLane('interrupt-fade');
  await waitOverlay(o=>o.phase==='All done'&&o.visible,'final completion');
  await waitOverlay(o=>o.hidden&&!o.visible&&!o.agents&&o.hwnd===idle.hwnd,'same controller back in tray');
  console.log('ok  sleeping adapter, overlapping tasks, cancelled dismissal and return to tray');
  await openFixture(['cache']);
  {
    const lane = 'window-cache';
    const { windows } = await call(lane, 'list_windows');
    const ours = windows.filter(w => w.pid === fixture.pid);
    if (process.argv[4] === '--expect-elevated') {
      // Hosted Windows workers can run elevated. Never make an exception
      // for fixture windows in the production driver.
      assert.ok(ours.length > 0, 'the fixture must be visible');
      for (const w of ours) {
        assert.equal(w.denied, 'elevated_window');
        assert.equal(w.title, null);
      }
      await call(lane, 'get_window_state', {window: ours[0].window}, /elevated_window/);
      console.log('ok  elevated fixture hidden and refused. Interactive action suite requires a standard desktop.');
      break desktopSuite;
    }
    const first = ours.find(w => w.title === 'Keebzy test target').window;
    const others = ours.filter(w => /^Cache [0-5]$/.test(w.title)).map(w => w.window);
    assert.equal(others.length, 6);
    const { element } = await button(lane, first);
    const read = window => call(lane, 'get_window_state', { window });
    for (const window of others.slice(0, 5)) await read(window);
    await read(others[4]);
    // A button cannot be filled. Field validation proves the token survived without sending input.
    const probe = { window: first, fields: [{ element, value: 'unused' }] };
    await call(lane, 'desktop_action', { window: first, element, action: 'set_value', value: 'unused' }, /unsupported_field/);
    await call(lane, 'desktop_fill', probe, /unsupported_field/);
    const refresh = await call(lane, 'list_windows');
    assert.equal(refresh.windows.find(w => w.pid === fixture.pid && w.title === 'Keebzy test target').window, first);
    await call(lane, 'desktop_fill', probe, /unsupported_field/);
    await read(others[5]);
    await call(lane, 'desktop_fill', probe, /stale_element/);
    await read(first);
    writeFileSync(join(work, 'rename'), '1');
    for (let i = 0; i < 80 && !existsSync(join(work, 'renamed')); i++) await sleep(50);
    const changed = await call(lane, 'list_windows');
    const renamed = changed.windows.find(w => w.pid === fixture.pid && w.title === 'Renamed target');
    assert.ok(renamed && renamed.window !== first);
    await call(lane, 'get_window_state', { window: first }, /observe_windows_first/);
    await read(renamed.window);
    assert.ok(!existsSync(join(work, 'acted')));
    closeLane(lane);
  }
  await closeFixture();
  console.log('ok  window lists and invalid edits keep current controls, renames and a seventh observation retire them');
  await openFixture();
  await call('a', 'list_pages', {}, /Unknown tool/);
  const [a, b] = await Promise.all([find('a'), find('b')]);
  assert.match(run(exe, ['remove', '--root', root]).stderr, /still in use/);
  assert.ok(cli('verify').ok);
  assert.notEqual(a, b);
  await call('b', 'get_window_state', { window: a }, /observe_windows_first/);
  assert.equal(readOverlay().hwnd,idle.hwnd,'startup created another overlay');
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
  // Clients without an approval responder exercise the real review, invoke and readback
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
      return { data, content: r.content, mode:r._meta?.["keebzy.dev/mode"], source:r._meta?.["keebzy.dev/source"] };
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
  const approveClient = await startActionClient('');
  const routineClient = await startActionClient('');
  try {
    const list = await approveClient.call('list_windows');
    const w = list.data.windows.find(x => x.pid === fixture.pid);
    assert.ok(w);
    const state = await approveClient.call('get_window_state', { window: w.window });
    let els = state.data.elements;
    const publicField = els.find(e => e.name === 'Public' && e.edit);
    const increment = els.find(e => e.name === 'Increment' && e.invoke);
    assert.ok(publicField && increment, JSON.stringify(els));
    assert.equal(publicField.value, '');
    assert.ok(!els.some(e => e.name === 'Private'));
    // Chain synchronous edits from their own readbacks, with no compensating sleep or extra read.
    const edited = await approveClient.call('desktop_action', { window: w.window, element: publicField.element, action: 'set_value', value: 'hello' });
    els = edited.data.after.elements;
    assert.equal(els.find(e => e.name === 'Public').value, 'hello');
    const withoutButton = await approveClient.call('desktop_fill', {window:w.window,
      fields:[{element:els.find(e=>e.name==='Notes').element,value:'draft'}]});
    assert.equal(withoutButton.data.invoked,false);
    els = withoutButton.data.after.elements;
    assert.equal(els.find(e=>e.name==='Notes').value,'draft');
    const invoked = await approveClient.call('desktop_action', { window: w.window, element: els.find(e => e.name === 'Increment').element, action: 'invoke' });
    assert.ok(invoked.data.after.elements.some(e=>e.name==='Count: 1'));
    assert.equal(readFileSync(join(work, 'fields'), 'utf8'), 'hello|draft');
    assert.equal(readFileSync(join(work, 'count'), 'utf8'), '1');
    const shot = await approveClient.call('screenshot', { window: w.window });
    assert.equal(shot.content[0].type, 'text');
    assert.equal(shot.content[1].type, 'image');
    assert.ok(shot.content[1].data.startsWith('iVBORw0KGgo'), 'PNG screenshot');
    const focused = await approveClient.call('focus_window', { window: w.window });
    assert.equal(typeof focused.data.foreground, 'boolean');
    await approveClient.call('press_key', { window: w.window, key: 'NotAKey' }, /invalid_key/);
    // Routine Copilot actions must work with no responder.
    const leaseList = await routineClient.call('list_windows');
    const lw = leaseList.data.windows.find(x => x.pid === fixture.pid);
    let ls = await routineClient.call('get_window_state', { window: lw.window });
    let le = ls.data.elements.find(e => e.name === 'Increment');
    const firstStart = Date.now();
    await routineClient.call('desktop_action', { window: lw.window, element: le.element, action: 'invoke' });
    const firstMs = Date.now() - firstStart;
    ls = await routineClient.call('get_window_state', { window: lw.window });
    le = ls.data.elements.find(e => e.name === 'Increment');
    const secondStart = Date.now();
    await routineClient.call('desktop_action', { window: lw.window, element: le.element, action: 'invoke' });
    const secondMs = Date.now() - secondStart;
    assert.equal(readFileSync(join(work, 'count'), 'utf8'), '3');
    assert.equal(readFileSync(join(work, 'button-messages'), 'utf8'), '111', 'one direct activation per routine invoke, unchanged focus');
    assert.deepEqual(pendingCards(), []);
    console.log('ok  desktop readback, routine Copilot without responder, screenshot, focus and invalid key guard', {firstMs,secondMs});
    // One routine call fills several fields, activates a control and returns
    // the window afterwards with fresh tokens.
    ls = await routineClient.call('get_window_state', { window: lw.window });
    const pick = (els, name) => els.find(e => e.name === name).element;
    const filled = await routineClient.call('desktop_fill', { window: lw.window,
      fields: [{ element: pick(ls.data.elements, 'Public'), value: 'alpha' }, { element: pick(ls.data.elements, 'Notes'), value: 'beta' }],
      invoke: pick(ls.data.elements, 'Increment') });
    assert.equal(filled.data.filled, 2);
    assert.equal(filled.data.invoked, true);
    assert.equal(readFileSync(join(work, 'fields'), 'utf8'), 'alpha|beta');
    assert.equal(readFileSync(join(work, 'count'), 'utf8'), '4');
    const after = filled.data.after.elements;
    assert.equal(after.find(e => e.name === 'Notes').value, 'beta');
    assert.ok(after.some(e=>e.name==='Count: 4'));
    // Tokens from the earlier observation are spent; the returned ones work.
    await routineClient.call('desktop_action', { window: lw.window, element: pick(ls.data.elements, 'Increment'), action: 'invoke' }, /stale_element/);
    const acted = await routineClient.call('desktop_action', { window: lw.window, element: pick(after, 'Increment'), action: 'invoke' });
    assert.equal(readFileSync(join(work, 'count'), 'utf8'), '5');
    assert.ok(acted.data.after.elements.some(e => e.name === 'Increment'));
    await routineClient.call('desktop_fill', { window: lw.window, fields: [{ element: pick(acted.data.after.elements, 'Public'), value: 'x' }], invoke: pick(ls.data.elements, 'Increment') }, /stale_element/);
    assert.equal(readFileSync(join(work, 'count'), 'utf8'), '5');
    console.log('ok  desktop_fill fills and activates without review, actions return fresh tokens, stale tokens refused');
    const ready = await routineClient.call('get_window_state', { window:lw.window });
    const firstIncrement=pick(ready.data.elements,'Increment');
    await routineClient.call('desktop_action',{window:lw.window,element:firstIncrement,action:'invoke',deadlineMs:1},/deadline_before_input/);
    assert.equal(readFileSync(join(work,'count'),'utf8'),'5');
    const skipReadback=join(stateDir,'skip-verified-readback');
    writeFileSync(skipReadback,'1',{flag:'wx'});
    const verified = await routineClient.call('run_verified',{window:lw.window,first:firstIncrement,
      steps:[{action:'click',name:'Increment',expectText:'Count: 6'}]});
    assert.ok(!existsSync(skipReadback),'fixture must withhold the first readback');
    assert.equal(verified.data.completed,1);
    assert.equal(readFileSync(join(work,'count'),'utf8'),'6');
    assert.equal(readFileSync(join(work,'button-messages'),'utf8'),'111111','fill and verified steps share the single button dispatch');
    await routineClient.call('run_verified',{window:lw.window,first:firstIncrement,
      steps:[{action:'click',name:'Increment',expectText:'Count: 7'}]},/stale_element|observe_windows_first/);
    assert.equal(readFileSync(join(work,'count'),'utf8'),'6');
    console.log('ok  verified desktop invoke recovers a missing readback without replay, stale tokens refused');
    const flow=async expected=>{
      const current=await routineClient.call('get_window_state',{window:lw.window});
      return routineClient.call('run_verified',{window:lw.window,first:pick(current.data.elements,'Start'),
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
    await Promise.all([approveClient.call('list_windows'), routineClient.call('list_windows')]);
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
    const inspect = async client => {
      const window = (await client.call('list_windows')).data.windows.find(x => x.pid === fixture.pid).window;
      const elements = (await client.call('get_window_state',{window})).data.elements;
      return {window, elements, invoke: name => ({window,element:pick(elements,name),action:'invoke'})};
    };
    const reviewAction = async (name, answer, refusal) => {
      const current = await inspect(routineClient);
      const action = routineClient.call('desktop_action', current.invoke(name), refusal);
      action.catch(()=>{});
      const card = await waitForCard(x => !x.granted && x.destination.includes(name));
      decision(card.id,answer);
      await action;
      return card;
    };
    const one = await reviewAction('Test only','deny',/owner_declined/);
    assert.ok(!one.task && !existsSync(join(work,'acted')));
    assert.ok(!existsSync(join(work,'reviewed-messages')));
    await reviewAction('Test only','once');
    assert.equal(readFileSync(join(work,'reviewed-messages'),'utf8'),'1','approved activation preserves focus');
    assert.ok(existsSync(join(work,'acted')));rmSync(join(work,'acted'));
    const task = await reviewAction('Export Budget.pdf','all');
    assert.ok(task.task);
    const granted = await waitForCard(x=>x.id===task.id&&x.granted);
    setMode('copilot',{[randomUUID()]:'passenger'});
    const sameControl=(await inspect(routineClient)).invoke('Export Budget.pdf');
    assert.ok(pendingCards().some(c=>c.id===granted.id&&c.granted),'unrelated mode revision revoked the export');
    await routineClient.call('desktop_action',sameControl);
    assert.equal(readFileSync(join(work,'exported'),'utf8'),'11');
    decision(granted.id,'revoke');
    await routineClient.call('desktop_action',(await inspect(routineClient)).invoke('Export Budget.pdf'),/permission_revoked/);
    assert.equal(readFileSync(join(work,'exported'),'utf8'),'11');
    console.log('ok  Copilot decline, once, exact control grant, revoke and independent readback');
    // Three active clients have exactly the same display name. Changes must
    // follow the owner-assigned lane, never the label or the foreground app.
    const passengerClient=await startActionClient('');
    try {
      const passengers=await inspect(passengerClient);
      const actorKey=client=>JSON.parse(readFileSync(join(activityDir,client.proc.pid+'.json'),'utf8')).agents[0].modeKey;
      const rider=actorKey(passengerClient),pilot=actorKey(routineClient),auto=actorKey(approveClient);
      assert.equal(new Set([rider,pilot,auto]).size,3);
      setMode('copilot',{[rider]:'passenger',[auto]:'autopilot'});
      const copilot=await inspect(routineClient);
      const waiting=routineClient.call('desktop_action',copilot.invoke('Test only'),/owner_declined/);
      waiting.catch(()=>{});
      const card=await waitForCard(c=>c.modeKey===pilot);
      await passengerClient.call('desktop_action',passengers.invoke('Test only'),/passenger_read_only/);
      assert.ok(!existsSync(join(work,'acted')));
      const automatic=await inspect(approveClient);
      const output=await approveClient.call('desktop_action',automatic.invoke('Test only'));
      assert.equal(output.mode,'autopilot');assert.equal(output.source,'session');
      assert.ok(existsSync(join(work,'acted')));rmSync(join(work,'acted'));
      const stillWaiting=pendingCards();
      if(!stillWaiting.some(c=>c.id===card.id))await waiting; // Report the actual cancellation reason.
      assert.deepEqual(stillWaiting.map(c=>c.id),[card.id]);
      decision(card.id,'deny');await waiting;
      assert.equal(readFileSync(join(work,'reviewed-messages'),'utf8'),'11','only the authorized client activated the button');
      const paused=join(stateDir,'paused');mkdirSync(paused,{recursive:true});
      writeFileSync(join(paused,pilot),'1');
      await routineClient.call('list_windows',{},/session_suspended/);
      assert.equal((await passengerClient.call('list_windows')).mode,'passenger');
      assert.equal((await approveClient.call('list_windows')).mode,'autopilot');
      rmSync(join(paused,pilot));
      assert.equal((await routineClient.call('list_windows')).mode,'copilot');
      const ended=join(stateDir,'ended');mkdirSync(ended,{recursive:true});
      writeFileSync(join(ended,rider),'1');
      await passengerClient.call('list_windows',{},/session_suspended/);
      assert.equal((await routineClient.call('list_windows')).mode,'copilot');
      console.log('ok  same-name mixed modes, independent approvals, session pause and end isolated');
    } finally {await passengerClient.close();}
    setMode('autopilot');
    const prompts=[];
    const observer=watch(reviewsDir,(_event,name)=>{if(name?.endsWith('.json'))prompts.push(name);});
    try {
      for (let restart=0;restart<2;restart++){
        const unattended=await startActionClient('');
        try{
          const observed=await inspect(unattended);
          await unattended.call('desktop_action',observed.invoke('Test only'));
          assert.ok(existsSync(join(work,'acted')));rmSync(join(work,'acted'));
          const next=await inspect(unattended);
          const completed=await unattended.call('desktop_fill',{window:next.window,
            fields:[{element:pick(next.elements,'Public'),value:'autopilot'+restart},{element:pick(next.elements,'Notes'),value:'ok'}],
            invoke:pick(next.elements,'Test only')});
          assert.ok(completed.data.invoked && existsSync(join(work,'acted')));rmSync(join(work,'acted'));
          assert.equal((await inspect(unattended)).elements.find(e=>e.name==='Public').value,'autopilot'+restart);
        } finally {await unattended.close();}
      }
      await sleep(150);
      assert.deepEqual(prompts,[]);assert.deepEqual(pendingCards(),[]);
      console.log('ok  Autopilot consequential invoke and desktop_fill after restart, zero approvals and no responder');
      const ready=await inspect(routineClient);
      await routineClient.call('desktop_fill',{window:ready.window,
        fields:[{element:pick(ready.elements,'Public'),value:'drop-access'},{element:pick(ready.elements,'Notes'),value:'must-not-run'}],
        invoke:pick(ready.elements,'Test only')},/mode_changed|passenger_read_only/);
      assert.equal(readFileSync(join(work,'before-downgrade'),'utf8'),'ok');
      assert.equal(readFileSync(join(work,'note'),'utf8'),'ok');
      assert.ok(!existsSync(join(work,'acted')));
      const passenger=await inspect(routineClient);
      assert.equal(passenger.elements.find(e=>e.name==='Public').value,'drop-access');
      for(const [name,args] of [['desktop_action',passenger.invoke('Test only')],['focus_window',{window:passenger.window}],
        ['clipboard_write',{text:'abc'}],['press_key',{key:'Enter',window:passenger.window}],
        ['desktop_fill',{window:passenger.window,fields:[{element:pick(passenger.elements,'Notes'),value:'forbidden'}]}]]){
        await routineClient.call(name,args,/passenger_read_only/);
      }
      await routineClient.call('desktop_action',{...passenger.invoke('Test only'),mode:'autopilot'},/passenger_read_only|invalid_arguments/);
      assert.ok(!existsSync(join(work,'acted')));assert.equal(readFileSync(join(work,'note'),'utf8'),'ok');
      assert.deepEqual(prompts,[]);
      console.log('ok  downgrade mid-batch, Passenger inspection and blocked actions, no mode spoofing');
    } finally { observer.close();setMode('copilot'); }
    await sleep(1100);
    const current=JSON.parse(readFileSync(join(stateDir,'overlay.json'),'utf8'));
    assert.ok(current.visible&&current.hwnd===overlay.hwnd&&current.pid===overlay.pid);
    assert.ok(current.heartbeat_ms>overlay.heartbeat_ms);
  } finally {
    await approveClient.close();
    await routineClient.close();
  }
  // Simulate a lost surface while a consequential operation is pending.
  const recoveryClient=await startActionClient('');
  try{
    const window=(await recoveryClient.call('list_windows')).data.windows.find(w=>w.pid===fixture.pid).window;
    const element=(await recoveryClient.call('get_window_state',{window})).data.elements.find(e=>e.name==='Test only').element;
    const interrupted=recoveryClient.call('desktop_action',{window,element,action:'invoke'},/owner_surface_unavailable|controller_unavailable|desktop_interrupted/);
    interrupted.catch(()=>{});await waitForCard(c=>c.destination.includes('Test only'));
    const beforeLoss=readOverlay();
    const shutdown=join(stateDir,'overlay.shutdown');
    writeFileSync(shutdown,'1');
    try{
      await interrupted;
      assert.ok(!existsSync(join(work,'acted'))&&!readOverlay()?.visible);
    }finally{rmSync(shutdown,{force:true});}
    await sleep(2100);
    await recoveryClient.call('list_windows');
    const restored=await readyOverlay(beforeLoss.pid);
    assert.ok(restored.hwnd!==beforeLoss.hwnd&&!existsSync(join(work,'acted')));
    console.log('ok  controller loss withheld pending input, fresh read restored one visible controller');
  }finally{await recoveryClient.close();}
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
