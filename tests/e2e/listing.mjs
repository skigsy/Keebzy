// Disposable Chrome API fixture. Run with node --test tests/e2e/listing.mjs.
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import vm from 'node:vm';

const source = readFileSync(new URL('../../extension/worker.js', import.meta.url), 'utf8');
function fixture(behavior, count = 20) {
  const tabs = Array.from({ length: count * 2 }, (_, id) => ({
    id, url: 'https://site' + (id % count) + '.test/page', title: 'tab ' + id, groupId: id % 3,
  }));
  tabs.push({ pendingUrl:'https://pending.test', url:'https://stale.test' },
            { incognito:true, url:'https://private.test' }, { url:'chrome://settings' });
  const event = { addListener() {} };
  const sent = [], groups = [];
  const chrome = {
    runtime:{getManifest:()=>({}),getURL:path=>path,onMessage:event,onStartup:event,onInstalled:event},
    permissions:{onRemoved:{addListener(fn){chrome.revoke=fn}}},
    alarms:{create(){}, onAlarm:event}, windows:{onRemoved:event},
    tabs:{onRemoved:event,onUpdated:event, query:async()=>tabs},
    tabGroups:{get:async id=>{ groups.push(id); return {title:'group '+id}; }},
  };
  const env = vm.createContext({ chrome, URL, crypto, setTimeout, clearTimeout, fetch:async()=>null });
  vm.runInContext(source.replace(/^connect\(\);$/m, ''), env);
  const session = env.sessionFor('peer', 'Fixture');
  env.channel = { postMessage:msg=>{
    sent.push(msg);
    if (msg.op !== 'check_sites') return void env.fromHost({checked:msg.id, authorized:false});
    behavior(msg, reply=>env.fromHost({checked:msg.id,...reply}), env);
  }};
  const list = vm.runInContext(`
    port=channel;
    link={control:'running',managed:true,paired:'this'};
    (call)=>methods.pages({},call)
  `, env);
  session.call = {peer:'peer',id:'one',port:env.channel,session};
  return {list:()=>list(session.call), sent, groups, env, session};
}
test('one managed check per listing across 40 tabs and 20 origins, no cross-call grant cache', async()=>{
  let block='https://site5.test';
  const f=fixture(({sites},reply)=>reply({authorized:true,allowed:sites.filter(site=>site!==block)}));
  for (const site of ['https://site5.test','https://site8.test']) {
    block=site;
    const {pages}=await f.list();
    assert.equal(pages.length,38);
    assert.ok(pages.every(page=>new URL(page.url).origin!==block));
    assert.equal(f.sent.at(-1).sites.length,20);
    assert.equal(f.sent.at(-1).peer,'peer');
    assert.equal(f.sent.at(-1).call,'one');
  }
  assert.equal(f.sent.length,2);
  assert.equal(f.groups.length,6);
});
test('large profiles are bounded',async()=>{
  const f=fixture(({sites},reply)=>reply({authorized:true,allowed:sites}),260);
  assert.equal((await f.list()).pages.length,520);
  assert.deepEqual(f.sent.map(m=>m.sites.length),[128,128,4]);
});
test('fail closed on missing, malformed or denied decisions',async()=>{
  for (const response of [{authorized:true},{authorized:true,allowed:['https://alien.invalid']},{authorized:false,allowed:[]}]){
    const f=fixture((msg,reply)=>reply(response));
    await assert.rejects(f.list());
    assert.equal(f.groups.length,0);
  }
});
test('cancellation interrupts a pending batch before it returns tab data',async()=>{
  const f=fixture((msg,reply,env)=>env.revoke('peer',true));
  await assert.rejects(f.list(),/stopped/);
  assert.equal(f.groups.length,0);
});
test('only active, entirely owned, unrenamed project groups follow an agent color',async()=>{
  const {env, session}=fixture(()=>{});
  const updates=[];
  const titles=['Project','Renamed','Shared','Keebzy · Fixture','Finished'];
  env.chrome.tabGroups.get=async id=>({id,title:titles[id],windowId:1,color:'blue'});
  env.chrome.tabGroups.update=async(id,{color})=>{updates.push([id,color]);};
  env.chrome.tabs.query=async({groupId:id})=>id===2?[{id},{id:999}]:[{id}];
  for(const id of [0,1,2,4])session.groups.set('1|'+(id===1?'Old name':titles[id]),id);
  vm.runInContext(`
    link.connected=true;
    colors.set('fixture',{color:'purple'});
    for(const id of [0,1,2]) owners.set(id,{session:peers.get('peer')});
  `,env);
  await env.recolorGroups();
  assert.deepEqual(updates,[[0,'purple']]);
  vm.runInContext("link.control='stopped'",env);
  await env.recolorGroups();
  assert.equal(updates.length,1);
});

test('withdrawn Chrome permissions invalidate an in-flight tab inventory',async()=>{
  const f=fixture(({sites},reply,env)=>{
    reply({authorized:true,allowed:sites});
    env.chrome.revoke();
  });
  await assert.rejects(f.list());
  assert.equal(f.session.refresh,true);
});

test('popup retains connected idle tabs without a busy badge, and owner swatches win over stale automatic hues',()=>{
  const {env,session}=fixture(()=>{});
  session.at=Date.now()-60000;
  session.call=null;
  session.colorHex='#5ca1ff';
  vm.runInContext("link.managed=false;owners.set(12,{session:peers.get('peer')});colors.set('fixture',{color:'green',custom:true})",env);
  assert.equal(env.activity().length,0);
  assert.equal(env.activity(true).length,1);
  assert.equal(env.activity(true)[0].pageId,12);
  assert.equal(env.activity(true)[0].colorHex,'#3fe0a3');
  env.forgetTab(12);
  assert.equal(env.activity(true).length,0);
});
test('managed review heartbeats extend a check only while the host keeps answering',async()=>{
  const {env,session}=fixture(()=>{});
  env.channel.postMessage=({id})=>{
    setTimeout(()=>env.fromHost({checking:id}),45);
    setTimeout(()=>env.fromHost({checked:id,authorized:true}),100);
  };
  const reply=await env.hostCheck(session.call,{op:'check_peer'},80);
  assert.equal(reply.authorized,true);
  env.channel.postMessage=()=>{};
  await assert.rejects(env.hostCheck(session.call,{op:'check_peer'},35),/peer_unavailable/);
});
