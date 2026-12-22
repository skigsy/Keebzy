// node tests/e2e/fixture-lifetime.test.mjs <scratch parent> [disposable desktop helper]
// The optional real helper must be run on an isolated test desktop.
import assert from 'node:assert/strict';
import { fork, spawn } from 'node:child_process';
import { randomUUID } from 'node:crypto';
import { once } from 'node:events';
import { copyFileSync, existsSync, mkdirSync, mkdtempSync, readFileSync, writeFileSync } from 'node:fs';
import { join, resolve } from 'node:path';
import { setTimeout as delay } from 'node:timers/promises';
import { guardFixture } from './fixture-lifetime.mjs';

const [, , base, helper] = process.argv;
if (process.send) {
  await guardFixture(base);
  process.send('armed');
  process.on('message', how => {
    if (how === 'throw') throw Error('fixture crash');
    if (how === 'reject') return Promise.reject(Error('fixture rejection'));
    if (how === 'pipe') process.stdin.emit('error', Object.assign(Error('broken pipe'), {code:'EPIPE'}));
    process.exit(0);
  });
} else {
  const scratch = mkdtempSync(join(resolve(base), 'overlay-check-'));
  const wait = async (test, what) => {
    for (let i = 0; i < 120; ++i) {
      if (test()) return;
      await delay(50);
    }
    throw Error('Timed out: ' + what);
  };
  if (helper) assert.match(process.env.FIXTURE_DESKTOP || '', /^KeebzyTest-[a-f0-9]+$/);
  for (const how of ['throw', 'reject', 'pipe', 'kill', 'removed', 'existing']) {
    const work = join(scratch, how), state = join(work, 'install', 'state');
    const signal = join(state, 'overlay.shutdown'), status = join(state, 'overlay.json');
    mkdirSync(work);
    const child = fork(new URL(import.meta.url), [work], {silent:true, windowsHide:true});
    let errors = '';
    child.stderr.on('data', chunk => {errors += chunk});
    const closed = once(child, 'close');
    const [ready] = await Promise.race([once(child,'message'), closed]);
    assert.equal(ready, 'armed', errors);
    let overlay;
    try {
      if (how !== 'removed') mkdirSync(state, {recursive:true});
      if (how === 'existing') writeFileSync(signal, 'already closing');
      else if (helper && how !== 'removed') {
        const exe = join(work, 'install', 'KeebzyDesktop.exe');
        copyFileSync(helper, exe);
        overlay = spawn(exe, ['--overlay', 'test-' + randomUUID()], {stdio:'ignore',windowsHide:true});
        await wait(() => existsSync(status), 'native heartbeat');
        assert.equal(JSON.parse(readFileSync(status, 'utf8').replace(/^\uFEFF/, '')).pid, overlay.pid);
        assert.equal(existsSync(signal), false);
      }
      if (how === 'kill') child.kill();
      else child.send(how);
      const [code, reason] = await closed;
      if (how === 'kill') assert.ok(reason || code);
      else if (how === 'removed' || how === 'existing') assert.equal(code, 0, errors);
      else {assert.notEqual(code, 0);assert.match(errors, /fixture crash|fixture rejection|broken pipe/)}
      if (how === 'removed') assert.equal(existsSync(state), false);
      else {
        await wait(() => existsSync(signal), 'shutdown');
        assert.equal(readFileSync(signal, 'utf8'), how === 'existing' ? 'already closing' : '1');
      }
      if (overlay) {
        await wait(() => overlay.exitCode !== null, 'native shutdown');
        assert.equal(overlay.exitCode, 0);
        assert.equal(existsSync(status), false);
      }
      console.log('ok', how, overlay ? 'native exit verified' : '');
    } finally {
      if (child.exitCode === null && !child.killed) child.kill();
      if (overlay && overlay.exitCode === null) overlay.kill();
    }
  }
  await assert.rejects(guardFixture(scratch), /empty fixture/);
  console.log('ok refused existing work folder');
}
