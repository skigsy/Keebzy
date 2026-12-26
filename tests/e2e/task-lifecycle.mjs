import test from 'node:test';
import assert from 'node:assert/strict';
import { WorkInterval, bindThread, displayTitle, launcherThread } from '../../integrations/cua/desk.mjs';
import { CuaMotion } from '../../integrations/cua/cua-pointer.mjs';

test('T3 launcher accepts a qualified project without widening tool identity', () => {
  const id='11111111-1111-4111-8111-111111111111';
  const thread='thread:project:mcp%3A'+id+':'+id;
  assert.ok(launcherThread(thread));
  assert.ok(launcherThread('thread:project:'+id+':'+id));
  for(const invalid of [thread+':extra', thread.replace('%3A','%20'),thread+' "',thread.replace('mcp','unknown')])
    assert.equal(launcherThread(invalid),false);
});

test('launcher IDs need no tool argument', () => {
  const launch='mcp:launch:'+'a'.repeat(64);
  assert.ok(launcherThread(launch));
  assert.ok(launcherThread('thread:delegated-task:command%3Amcp%3Achild'));
  assert.ok(!launcherThread(launch+' &'));
  bindThread();
  assert.throws(()=>bindThread(launch+'|Desktop'),/mismatch/);
});

const settle = () => new Promise(resolve => setImmediate(resolve));

test('task labels stay inside the renderer protocol', () => {
  const motion = new CuaMotion();
  const render = taskTitle => motion.visual('list_windows', {}, {source:'codex',taskTitle})[6];
  const label = 'Update 账单 · January';
  const fields = render(label).split(':');
  assert.equal(fields.length,4);
  assert.equal(Buffer.from(fields[3],'base64').toString(),label);
  for (const bad of ['x\ny','token=abc','https://example.org','a\u202eb',{},null]) {
    assert.equal(render(bad),'Gold:codex');
  }
  assert.equal(displayTitle(' draft   project  notes '),'draft project notes');
});

test('idle ticks cannot extend input authority or revive ended work', async () => {
  let now=0, run='first';
  const sent=[];
  const work=new WorkInterval('Windows',{now:()=>now,read:async()=>run,
    send:async msg=>{sent.push(msg.op);return {result:'ok'}}});
  work.start(); work.wait('one'); await settle();
  for(now=7000;now<=63000;now+=7000){await work.tick();await settle()}
  assert.deepEqual(sent,Array(9).fill('thinking'));
  run='other';
  await work.tick(); await settle(); await work.tick();
  assert.equal(sent.at(-1),'finish');
  const count=sent.length;
  await work.tick();
  assert.equal(sent.length,count);
  work.start(); work.wait('two'); await settle();
  await work.disconnect(); await work.tick();
  assert.equal(sent.at(-1),'disconnect');
});

test('stale or missing launcher samples expire without a renewal', async () => {
  let now=0;
  const sent=[];
  const work=new WorkInterval('Windows',{now:()=>now,read:async()=>undefined,
    send:async msg=>{sent.push(msg.op);return {result:'ok'}}});
  work.start();work.wait('one');await settle();
  now=15000;await work.tick();
  now=20500;await work.tick();
  assert.deepEqual(sent,['status']);
  assert.equal(work.waiting,null);
});
