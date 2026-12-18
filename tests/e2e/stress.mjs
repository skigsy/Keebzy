import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { join } from 'node:path';
import { setTimeout as sleep } from 'node:timers/promises';

// Never stop by name or trust a pid alone. Only the unique disposable install is eligible.
function crashHost(root, pid) {
  assert.ok(Number.isSafeInteger(pid) && pid > 0);
  const result = spawnSync('powershell.exe', ['-NoProfile', '-NonInteractive', '-Command',
    "$ErrorActionPreference='Stop'; $p=Get-Process -Id $env:FIXTURE_PID; " +
    "if($p.Path -ne $env:FIXTURE_EXE){throw 'Wrong fixture process'}; $p.Kill(); $p.WaitForExit(3000)"],
    { encoding: 'utf8', windowsHide: true, env: { ...process.env, FIXTURE_PID: String(pid), FIXTURE_EXE: join(root,'keebzy.exe') } });
  assert.equal(result.status, 0, result.stderr);
}

export async function stress({ Agent, a, agent, site, state, step, until, root }) {
  const rounds = Number(process.env.KEEBZY_STRESS);
  assert.ok(Number.isInteger(rounds) && rounds > 0 && rounds <= 100);
  const hostPid = () => JSON.parse(state('bridge.json') || '{}').pid;
  let seed = Number(process.env.KEEBZY_SEED || 1729);
  const random = () => (seed = (Math.imul(seed, 1664525) + 1013904223) >>> 0) / 4294967296;
  console.log('stress seed', seed);
  await step('host crash cancels approval and reconnects without reopening the popup', async () => {
    const c = new Agent('Crash test');
    await c.start();
    await c.ok('list_pages');
    const { pageId } = await c.ok('new_page', { url: site + '/pay?crash' });
    const tab = await a.tab('/pay?crash');
    const { controls } = await c.ok('take_snapshot', { pageId });
    const uid = controls.find(t => t.sensitive).uid;
    const prompt = a.context.waitForEvent('page', { predicate: p => p.url().includes('/approve.html'), timeout: 10000 });
    const pending = c.call('fill', { pageId, uid, value: '123' });
    const approval = await prompt;
    await approval.locator('#allow').waitFor();
    const old = hostPid();
    crashHost(root, old);
    const started = Date.now();
    assert.equal((await pending).error, true);
    await until('closed prompt', () => approval.isClosed(), 4000);
    // The next observation waits for Chrome to relaunch the native host.
    await c.ok('list_pages');
    const recoverMs = Date.now() - started;
    console.log('reconnected in', recoverMs, 'ms');
    assert.ok(recoverMs < 5000, 'host reconnect should be automatic: ' + recoverMs);
    await until('host replaced', () => hostPid() && hostPid() !== old, 6000);
    const snap = await c.ok('take_snapshot', { pageId });
    assert.equal(snap.openedHere, false);
    assert.equal(await tab.locator('input').inputValue(), '');
    assert.equal((await c.ok('close_page', { pageId })).closed, pageId);
    c.stop();
    await agent.ok('list_pages');
  });

  await step(rounds + ' rounds of concurrent reads, writes, conflicts and random exits', async () => {
    const pool = Array.from({length: 10}, () => new Agent('Same name'));
    await Promise.all(pool.map(c => c.start()));
    const times = [];
    let exits = 0;
    for (let round = 0; round < rounds; round++) {
      const start = Date.now();
      await Promise.all(pool.map(c => c.ok('list_pages')));
      const paths = pool.map((_, i) => '/form?round=' + round + '&client=' + i);
      const tabs = await Promise.all(pool.map((c,i) => c.ok('new_page', {url: site + paths[i]})));
      assert.equal(new Set(tabs.map(t => t.pageId)).size, pool.length);
      await Promise.all(pool.map(async (c,i) => {
        const pageId = tabs[i].pageId;
        const rival = tabs[(i+1) % pool.length].pageId;
        await c.refused('navigate_page', {pageId:rival, url:site+'/wrong'}, /tab_busy/);
        const {controls,url} = await c.ok('take_snapshot', { pageId });
        assert.equal(url, site + paths[i]);
        const uid = controls.find(t => t.name === 'Name').uid;
        await c.ok('fill', {pageId, uid, value: paths[i]});
        assert.equal((await c.ok('take_snapshot', {pageId})).controls.find(t=>t.uid===uid).value, paths[i]);
      }));
      await Promise.all(pool.map(async (c,i) => {
        const pageId = tabs[i].pageId;
        if (random() > .28) return c.ok('close_page', {pageId});
        exits++;
        await sleep(Math.floor(random()*90));
        if (random()<.5) c.proc.stdin.end(); else c.stop();
        await until('reservation released on disconnect', async () => {
          const {pages} = await agent.ok('list_pages', {query:paths[i]});
          return pages.some(t => t.pageId === pageId && !t.inUseByAnotherAgent);
        }, 5000);
        await agent.refused('close_page', {pageId}, /not_owned/);
        const tab = await a.tab(paths[i]);
        assert.equal(await tab.locator('input').inputValue(), paths[i]);
        await tab.close();
        pool[i] = new Agent('Same name');
        await pool[i].start();
      }));
      times.push(Date.now()-start);
    }
    for (const c of pool) c.stop();
    console.log(JSON.stringify({rounds, tabs:rounds*pool.length, exits, roundMs:times}));
  });
}
