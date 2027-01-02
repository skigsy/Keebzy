// Disposable Chrome API fixture. Run with node --test tests/e2e/listing.mjs.
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import vm from 'node:vm';

const source = readFileSync(new URL('../../extension/worker.js', import.meta.url), 'utf8');
function fixture(count = 20) {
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
  env.channel = { postMessage:msg=>{ sent.push(msg); } };
  const list = vm.runInContext(`
    port=channel;
    link={control:'running',paired:'this'};
    (call)=>methods.pages({},call)
  `, env);
  session.call = {peer:'peer',id:'one',port:env.channel,session};
  return {list:()=>list(session.call), sent, groups, env, session};
}
test('regular http/https tabs are listed while incognito and internal pages are excluded', async()=>{
  const f=fixture(20);
  const {pages}=await f.list();
  assert.equal(pages.length,41);
  assert.ok(pages.every(p=>/^https?:/.test(p.url)));
  assert.equal(f.groups.length,3);
});
test('only active, entirely owned, unrenamed project groups follow an agent color',async()=>{
  const {env, session}=fixture();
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
  const f=fixture();
  const origQuery=f.env.chrome.tabs.query;
  f.env.chrome.tabs.query=async()=>{
    const res=await origQuery();
    f.env.chrome.revoke();
    return res;
  };
  await assert.rejects(f.list(),/site_permission_required/);
  assert.equal(f.session.refresh,true);
});
test('popup retains connected idle tabs without a busy badge, and owner swatches win over stale automatic hues',()=>{
  const {env,session}=fixture();
  session.at=Date.now()-60000;
  session.call=null;
  session.colorHex='#5ca1ff';
  vm.runInContext("owners.set(12,{session:peers.get('peer')});colors.set('fixture',{color:'green',custom:true})",env);
  assert.equal(env.activity().length,0);
  assert.equal(env.activity(true).length,1);
  assert.equal(env.activity(true)[0].pageId,12);
  assert.equal(env.activity(true)[0].colorHex,'#3fe0a3');
  env.forgetTab(12);
  assert.equal(env.activity(true).length,0);
});
