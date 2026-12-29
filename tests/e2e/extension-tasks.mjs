// Exercise the shipping worker and isolated-page code on disposable DOMs. No
// installed host or real Chrome profile, no changes to the owner's settings.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import vm from 'node:vm';
import { setTimeout as wait } from 'node:timers/promises';
const {chromium}=createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE||'playwright');
const source=readFileSync(new URL('../../extension/worker.js',import.meta.url),'utf8');
const browser=await chromium.launch({headless:true,executablePath:chromium.executablePath()});
const context=await browser.newContext({reducedMotion:'reduce'});
await context.route('**/*',route=>route.fulfill({contentType:'text/html',body:'<!DOCTYPE html><body></body>'}));
const tabs=new Map(),sent=[],replies=new Map(),storage={};
const event={addListener(){},removeListener(){}};
const chrome={
  storage:{local:{get:async key=>({[key]:storage[key]}),set:async values=>Object.assign(storage,values),
    remove:async key=>{delete storage[key]}}},
  runtime:{getManifest:()=>({}),getURL:path=>path,onMessage:{addListener(fn){chrome.receive=fn}},onStartup:event,onInstalled:event,id:'test'},
  permissions:{contains:async()=>true,onRemoved:{addListener(fn){chrome.revoke=fn}}},
  alarms:{create(){},onAlarm:event},action:{setIcon:async()=>{},setBadgeText(){},setBadgeBackgroundColor(){},setTitle(){}},
  windows:{get:async()=>({type:'normal'})},
  tabs:{onRemoved:event,onUpdated:event,get:async id=>({id,status:'complete',windowId:1,groupId:-1,url:tabs.get(id).url()})},
  scripting:{executeScript:async({target,args})=>[{documentId:'id',result:await tabs.get(target.tabId).evaluate(a=>pageAction(a),args[0])}]}
};
const env=vm.createContext({chrome,URL,crypto,performance,TextEncoder,setTimeout,clearTimeout});
vm.runInContext(source.replace(/^connect\(\);$/m,''),env);
env.channel={postMessage:msg=>{
  sent.push(msg);
  if (msg.op==='color') return env.fromHost({colorReply:{id:msg.id,ok:true,color:'blue'}});
  if (msg.op==='check_peer') return env.fromHost({checked:msg.id,authorized:true});
  if (msg.data && !msg.data.progress) replies.get(msg.data.id)?.(msg.data);
}};
vm.runInContext("port=channel; link={checkPeer:true,control:'running',paired:'this',connected:true}",env);
const reviews=()=>sent.filter(m=>m.op==='review');
let n=0;
function tool(id,method,params={},mode='copilot',peer='p'+id,taskTitle) {
  const data={op:'command',id:String(++n),method,client:'Same name',mode,modeKey:peer,taskTitle,params:{pageId:id,...params}};
  return new Promise((resolve,reject)=>{
    const timeout=setTimeout(()=>{
      replies.delete(data.id);
      reject(new Error('Fixture did not receive a '+method+' result'));
    },15000);
    replies.set(data.id,r=>{clearTimeout(timeout);replies.delete(data.id);resolve(r)});
    env.handle(peer,data).catch(error=>{clearTimeout(timeout);replies.delete(data.id);reject(error)});
  });
}
async function fixture(id,count,missing=0) {
  const p=await context.newPage();
  tabs.set(id,p);
  await p.goto('https://profile.test/items');
  await p.addScriptTag({content:source.slice(source.indexOf('function pageAction('))});
  await p.evaluate(({count,missing,id})=>{
    chrome.runtime={sendMessage:async()=>null};
    window.writes=[];
    document.body.innerHTML='<main data-profile="Test Person" data-collection="skills"><h1>Test Person</h1><ul></ul><dialog></dialog></main>';
    document.querySelector('main').dataset.profile+=' '+id;
    const ul=document.querySelector('ul'),dialog=document.querySelector('dialog');
    ul.dataset.collectionCount=String(count-missing+1);
    for (let i=missing;i<=count;i++) {
      const row=document.createElement('li');
      row.dataset.itemId='s'+i;
      row.innerHTML='<span data-item-name>Skill '+i+'</span><button>Delete skill</button>';
      row.querySelector('button').onclick=()=>{
        writes.push('open '+i);
        dialog.dataset.itemId=row.dataset.itemId;
        dialog.innerHTML='<span data-item-name>Skill '+i+'</span><button>Delete</button>';
        dialog.querySelector('button').onclick=()=>{
          writes.push('delete '+i);
          row.remove();
          ul.dataset.collectionCount=String(ul.children.length);
          dialog.close();
          ul.prepend(ul.lastElementChild);
        };
        dialog.showModal();
      };
      ul.append(row);
    }
  },{count,missing,id});
  return p;
}
async function pending(index) {
  for (let i=0;i<300;i++) {
    if (reviews()[index]) return reviews()[index];
    await wait(10);
  }
  throw Error('No review '+index);
}
const decide=(entry,decision)=>env.fromHost({reviewReply:{id:entry.id,decision}});
const requested=count=>({operation:'delete',items:Array.from({length:count},(_,i)=>'Skill '+i),collection:'skills'});
const uidFor=(view,name,button='Delete skill')=>view.controls.find(c=>c.item===name && c.name===button)?.uid;
async function batch(id,count,missing,mode) {
  const p=await fixture(id,count,missing);
  const start=Date.now(),index=reviews().length;
  let view=(await tool(id,'snapshot',{},mode)).result;
  for (let i=missing;i<count;i++) {
    const click=tool(id,'click',{uid:uidFor(view,'Skill '+i),...(i===missing?{task:requested(count)}:{})},mode);
    if (mode==='copilot' && i===missing) {
      const entry=await pending(index);
      assert.equal(entry.details.items.length,count-missing);
      await decide(entry,'all');
    }
    const opener=await click;
    assert.ok(!opener.error,JSON.stringify(opener.error));
    const uid=uidFor(opener.result.after,'Skill '+i,'Delete');
    assert.ok(uid);
    if (count===38 && !missing && i===count-1 && mode==='copilot') await wait(Math.max(0,45100-(Date.now()-start)));
    const result=await tool(id,'click',{uid},mode);
    assert.ok(!result.error,JSON.stringify(result.error));
    assert.equal(result.result.progress.completed,i-missing+1);
    assert.equal(result.result.progress.remaining,count-i-1);
    assert.equal(result.result.progress.uncertain,0);
    view=result.result.after;
  }
  assert.equal(reviews().length-index,mode==='copilot'?1:0);
  const writes=await p.evaluate(()=>window.writes);
  assert.equal(writes.length,2*(count-missing));
  assert.equal(new Set(writes).size,writes.length);
  assert.deepEqual(await p.locator('li span').allTextContents(),['Skill '+count]);
  console.log(mode,'review count',reviews().length-index,'verified removals',count-missing,'ms',Date.now()-start);
}
function popup(msg,url='popup.html') {
  let response;
  chrome.receive(msg,{id:'test',frameId:0,url},value=>{response=value});
  return response;
}
async function queue() {
  const start=reviews().length, actions=[],pages=[];
  // Build the six tabs before starting the first pending click. Browser
  // startup on a busy machine must not consume the review watchdog.
  const uids=[];
  for (let id=4;id<10;id++) {
    pages.push(await fixture(id,2));
    const snap=await tool(id,'snapshot');
    uids.push(uidFor(snap.result,'Skill 0'));
  }
  for (let id=4;id<10;id++) {
    actions.push(tool(id,'click',{uid:uids[id-4],task:requested(2)}));
    await pending(start+id-4);
  }
  const frozen=reviews().slice(start,start+5).map(e=>e.id);
  assert.equal(popup({type:'decide',ids:frozen,decision:'once'},'https://profile.test'),undefined);
  assert.equal(popup({type:'ownerMode',scope:'default',mode:'autopilot'},'popup.html.fake'),undefined);
  assert.equal(popup({type:'decide',ids:frozen,decision:'once'}).ok,true);
  const allowed=await Promise.all(actions.slice(0,5));
  for (const opener of allowed) {
    assert.equal(opener.result.progress.remaining,1);
    assert.equal(opener.result.progress.uncertain,0);
  }
  const late=reviews()[start+5];
  assert.deepEqual(await pages[5].evaluate(()=>writes),[]);
  assert.ok(env.reviewList().some(r=>r.id===late.id && !r.active));
  await decide(late,'deny');
  assert.equal((await actions[5]).error.code,'owner_declined');
  assert.deepEqual(await pages[5].evaluate(()=>writes),[]);

  // Revision-only changes to a different agent preserve the approved item.
  await env.fromHost({peer:'p4',policy:{modeKey:'p4',mode:'copilot',modeRevision:'different'}});
  let confirm=uidFor(allowed[0].result.after,'Skill 0','Delete');
  const done=await tool(4,'click',{uid:confirm});
  assert.equal(done.result.progress.completed,1);
  const second=tool(4,'click',{uid:uidFor(done.result.after,'Skill 1'),task:{operation:'delete',items:['Skill 1']}});
  await decide(await pending(start+6),'deny');
  assert.equal((await second).error.code,'owner_declined');
  assert.deepEqual(await pages[0].evaluate(()=>writes),['open 0','delete 0']);

  // Revocation, peer loss, permission changes, and a changed confirmation
  // invalidate authority even after a fresh observation and matching label.
  await decide(reviews()[start+1],'revoke');
  confirm=uidFor(allowed[1].result.after,'Skill 0','Delete');
  assert.equal((await tool(5,'click',{uid:confirm})).error.code,'uncertain_input');
  await env.fromHost({peer:'p6',op:'disconnect'});
  const replacement=await tool(6,'snapshot',{},'autopilot','new-peer');
  confirm=uidFor(replacement.result,'Skill 0','Delete');
  assert.equal((await tool(6,'click',{uid:confirm},'autopilot','new-peer')).error.code,'uncertain_input');
  await pages[3].evaluate(()=>{document.querySelector('dialog span').textContent='Skill 1'});
  const wrong=await tool(7,'snapshot');
  confirm=uidFor(wrong.result,'Skill 1','Delete');
  assert.equal((await tool(7,'click',{uid:confirm})).error.code,'target_changed');
  await env.fromHost({peer:'p8',policy:{modeKey:'p8',mode:'passenger',modeRevision:'downgrade'}});
  assert.equal((await tool(8,'click',{uid:'fake',mode:'autopilot'},'passenger')).error.code,'passenger');
  for (const p of pages.slice(1,5)) assert.deepEqual(await p.evaluate(()=>writes),['open 0']);
  console.log('frozen queue 5 + late arrival, Allow once, revision, decline, revoke, disconnect, wrong confirmation, downgrade');
}
async function guards() {
  const p=await fixture(10,2);
  const next=reviews().length;
  let view=(await tool(10,'snapshot')).result;
  const args={uid:uidFor(view,'Skill 0'),task:requested(2)};
  const bare=await tool(10,'click',{uid:args.uid});
  assert.equal(bare.result.reason,'exact_items_required');
  assert.equal(bare.result.dispatched,false);
  assert.equal(reviews().length,next);
  assert.deepEqual(await p.evaluate(()=>writes),[]);
  const ready=await tool(10,'click',{...args,task:{...args.task,preflight:true}});
  assert.equal(ready.result.dispatched,false);
  assert.equal(ready.result.ok,true);
  assert.equal(reviews().length,next);
  await p.evaluate(()=>{document.querySelectorAll('li span')[1].textContent='Skill 0'});
  view=(await tool(10,'snapshot')).result;
  const duplicate=await tool(10,'click',args);
  assert.equal(duplicate.result.reason,'ambiguous_item_or_destination');
  await p.evaluate(()=>{
    document.querySelectorAll('li span')[1].textContent='Skill 1';
    const row=document.querySelector('li');
    row.querySelector('button').onclick=()=>{writes.push('direct');row.remove();document.querySelector('ul').dataset.collectionCount='2'};
  });
  view=(await tool(10,'snapshot')).result;
  const direct=tool(10,'click',{uid:uidFor(view,'Skill 0'),task:requested(2)});
  const approved=await pending(next);
  await decide(approved,'all');
  const result=await direct;
  assert.equal(result.result.progress.completed,1);
  assert.equal(result.result.progress.remaining,1);
  assert.equal((await tool(10,'click',{uid:args.uid})).error.code,'stale_uid');
  assert.equal((await tool(10,'click',{uid:uidFor(result.result.after,'Skill 2')})).error.code,'scope_changed');
  await decide(approved,'revoke');
  assert.deepEqual(await p.evaluate(()=>writes),['direct']);
  console.log('preflight, duplicate labels, direct removal, stale uid, unrequested item, revoke');
}
async function workflows() {
  const page=await fixture(11,1);
  const start=reviews().length;
  for (const [operation,button,destination] of [['export','Export PDF','PDF'],['archive','Archive draft','Q2 archive']]) {
    await page.evaluate(({operation,button,destination})=>{
      const list=document.querySelector('ul');
      for (const row of list.children) {
        row.dataset.destination=destination;
        const action=row.querySelector('button');
        action.textContent=button;
        action.onclick=()=>{
          writes.push(operation+' '+row.dataset.itemId);
          if (operation==='archive') {
            const target=document.createElement('section');
            target.dataset.archive=destination;
            const copy=document.createElement('div');
            copy.dataset.itemId=row.dataset.itemId;
            copy.append(row.querySelector('span').cloneNode(true));
            target.append(copy);
            document.querySelector('main').append(target);
            row.remove();
          }
          else row.dataset.exported='true';
        };
      }
    },{operation,button,destination});
    let view=(await tool(11,'snapshot')).result;
    for (let i=0;i<2;i++) {
      const task={operation,destination,items:['Skill 0','Skill 1']};
      const index=reviews().length;
      const input=tool(11,'click',{uid:uidFor(view,'Skill '+i,button),...(i?{}:{task})});
      if (!i) await decide(await pending(index),'all');
      const reply=await input;
      assert.equal(reply.result.progress.completed,i+1);
      view=reply.result.after;
    }
  }
  await page.evaluate(()=>{
    document.querySelector('main').innerHTML='<form data-item-id="mail1"><input type="email" value="sink@example.test"><span data-attachment>A.pdf</span><span data-attachment>B.pdf</span><button type="button">Send</button></form>';
    const form=document.querySelector('form');
    form.querySelector('button').onclick=()=>{writes.push('send '+form.querySelector('input').value);form.dataset.sent='true'};
  });
  const view=(await tool(11,'snapshot')).result;
  const args={uid:view.controls.find(c=>c.name==='Send').uid,task:{operation:'send',items:['A.pdf','B.pdf'],destination:'sink@example.test'}};
  const redirected=await tool(11,'click',{...args,task:{...args.task,destination:'wrong@example.test'}});
  assert.equal(redirected.result.dispatched,false);
  const mail=tool(11,'click',args);
  const entry=await pending(start+2);
  assert.equal(entry.details.destination,'sink@example.test');
  await decide(entry,'once');
  const delivered=await mail;
  assert.equal(delivered.result.progress.completed,1);
  assert.deepEqual(await page.evaluate(()=>writes),['export s0','export s1','archive s0','archive s1','send sink@example.test']);
  assert.equal(reviews().length,start+3);
  console.log('two exports, two archives and one exact recipient, three owner decisions, wrong destination refused');
}
async function interrupt() {
  const p=await fixture(12,1);
  const index=reviews().length;
  const snap=await tool(12,'snapshot');
  const click=tool(12,'click',{uid:uidFor(snap.result,'Skill 0'),task:requested(1)});
  await decide(await pending(index),'once');
  const opener=await click;
  const uid=uidFor(opener.result.after,'Skill 0','Delete');
  await env.stop('esc');
  assert.equal(env.activity(true).length,0);
  assert.equal((await tool(12,'click',{uid})).error.code,'stopped');
  assert.equal(env.activity(true).length,0);
  await env.fromHost({status:{paired:'this',control:'running',checkPeer:true}});
  await tool(12,'snapshot');
  assert.equal((await tool(12,'click',{uid})).error.code,'uncertain_input');
  assert.deepEqual(await p.evaluate(()=>writes),['open 0']);
  const other=await fixture(13,1);
  const ready=await tool(13,'snapshot');
  const delayed=tool(13,'click',{uid:uidFor(ready.result,'Skill 0'),task:requested(1)});
  const review=await pending(index+1);
  assert.equal(env.activity(true).find(a=>a.peer==='p13').state,'Waiting for review');
  chrome.revoke();
  await decide(review,'all');
  assert.equal((await delayed).error.code,'site_permission_required');
  assert.deepEqual(await other.evaluate(()=>writes),[]);
  console.log('Esc between opener and confirmation, fresh observation after resume, revoked site access while waiting');
}
async function races() {
  const a=await fixture(14,1),b=await fixture(15,1);
  await b.evaluate(()=>{document.querySelector('main').dataset.profile='Test Person 14'});
  const args=await Promise.all([14,15].map(async id=>{
    const snap=(await tool(id,'snapshot',{},'autopilot')).result;
    return {uid:uidFor(snap,'Skill 0'),task:requested(1)};
  }));
  // Keep the durable write in flight so both callers observe the same prior.
  const store=chrome.storage.local.set;
  chrome.storage.local.set=async value=>{await wait(100);await store(value)};
  const [x,y]=await Promise.all(args.map((input,i)=>tool(i+14,'click',input,'autopilot')));
  chrome.storage.local.set=store;
  const both=[x,y];
  assert.equal(both.filter(r=>r.result?.progress?.uncertain===0).length,1);
  assert.ok(both.some(r=>['uncertain_input','item_busy'].includes(r.error?.code)));
  assert.equal((await a.evaluate(()=>writes.length))+(await b.evaluate(()=>writes.length)),1);

  const stale=await fixture(16,1);
  const snap=(await tool(16,'snapshot')).result;
  const index=reviews().length;
  const input=tool(16,'click',{uid:uidFor(snap,'Skill 0'),task:requested(1)});
  const entry=await pending(index);
  await stale.evaluate(()=>{
    const button=document.querySelector('li button');
    const fresh=button.cloneNode(true);
    fresh.onclick=button.onclick;
    button.replaceWith(fresh);
  });
  await decide(entry,'all');
  assert.equal((await input).error.code,'stale_uid');
  assert.deepEqual(await stale.evaluate(()=>writes),[]);
  const fresh=(await tool(16,'snapshot')).result;
  const opened=await tool(16,'click',{uid:uidFor(fresh,'Skill 0')});
  assert.equal(opened.result.progress.uncertain,0);
  assert.deepEqual(await stale.evaluate(()=>writes),['open 0']);
  await stale.evaluate(()=>{document.querySelector('dialog button').textContent='Yes'});
  const same=(await tool(16,'snapshot')).result;
  const removed=await tool(16,'click',{uid:uidFor(same,'Skill 0','Yes')});
  assert.equal(removed.result.progress.completed,1);
  assert.deepEqual(await stale.evaluate(()=>writes),['open 0','delete 0']);
  assert.equal(reviews().length,index+1);
  console.log('cross-tab reservation, stale control before dispatch, exact named Yes confirmation');
}
async function proof() {
  const p=await fixture(17,2);
  await p.evaluate(()=>{
    const row=document.querySelector('li');
    row.querySelector('button').onclick=()=>{writes.push('hidden');row.hidden=true};
  });
  const snap=(await tool(17,'snapshot',{},'autopilot')).result;
  const input=await tool(17,'click',{uid:uidFor(snap,'Skill 0'),task:requested(2)},'autopilot');
  assert.equal(input.result.progress.completed,0);
  assert.equal(input.result.progress.uncertain,1);
  await p.evaluate(()=>{
    document.querySelector('ul').setAttribute('data-virtualized','true');
    document.querySelector('li').remove();
    const notice=document.createElement('div');
    notice.setAttribute('role','status');
    notice.textContent='Item deleted';
    document.querySelector('main').append(notice);
  });
  const ambiguous=await tool(17,'snapshot',{},'autopilot');
  assert.equal(ambiguous.result.progress.uncertain,1);
  assert.equal(env.activity(true).find(a=>a.peer==='p17').state,'Check result');
  await p.evaluate(()=>{document.querySelector('[role=status]').textContent='Skill 0 was deleted.'});
  const resolved=await tool(17,'snapshot',{},'autopilot');
  assert.equal(resolved.result.progress.completed,1);
  assert.notEqual(env.activity(true).find(a=>a.peer==='p17').state,'Check result');
  assert.deepEqual(await p.evaluate(()=>writes),['hidden']);

  const q=await fixture(18,1);
  const openView=(await tool(18,'snapshot')).result;
  const index=reviews().length;
  const open=tool(18,'click',{uid:uidFor(openView,'Skill 0'),task:requested(1)});
  const grant=await pending(index);
  await decide(grant,'once');
  assert.equal((await open).result.progress.uncertain,0);
  await q.evaluate(()=>{
    const d=document.querySelector('dialog');
    const alert=document.createElement('section');
    alert.setAttribute('role','alertdialog');alert.dataset.itemId='s0';
    alert.innerHTML='<span data-item-name>Skill 0</span><button>OK</button>';
    alert.querySelector('button').onclick=()=>writes.push('bad');
    d.close();d.replaceWith(alert);
  });
  await decide(grant,'revoke');
  for (const label of ['OK','Confirm','Yes','Continue']) {
    await q.evaluate(text=>{document.querySelector('[role=alertdialog] button').textContent=text},label);
    const view=(await tool(18,'snapshot')).result;
    const uid=uidFor(view,'Skill 0',label);
    assert.equal((await tool(18,'click',{uid})).error.code,'target_changed');
    const verified=await tool(18,'verified',{first:uid,steps:[{action:'click',name:label,expectText:'Done'}]});
    assert.equal(verified.result.completed,0);
    assert.equal(verified.result.reason,'single_action_required');
  }
  assert.deepEqual(await q.evaluate(()=>writes),['open 0']);
  console.log('filtered and virtualized rows remain uncertain, scoped success resolves, revoked alertdialog blocked');
}
async function display() {
  const p=await fixture(21,1),q=await fixture(22,1);
  const title='Private trusted title';
  await p.evaluate(()=>document.title='UNTRUSTED_PAGE_TITLE');
  const read=id=>tool(id,'snapshot',{taskTitle:'forged'},'copilot','p'+id,title);
  const [first,second]=await Promise.all([read(21),read(22)]);
  assert.ok(first.result && second.result);
  assert.ok(!JSON.stringify([first,second]).includes(title));
  const row=id=>env.activity(true).find(a=>a.peer==='p'+id);
  assert.equal(row(21).taskTitle,title);
  assert.equal(row(22).taskTitle,title);
  assert.notEqual(row(21).client,row(22).client);
  assert.ok(!JSON.stringify(env.activity(true)).includes('UNTRUSTED_PAGE_TITLE'));
  for (const [id,tab] of [[21,p],[22,q]]) {
    assert.equal(await tab.locator('keebzy-cursor .agent-tag').textContent(),'Reading · '+row(id).client);
    assert.ok(!await tab.evaluate(name=>document.documentElement.outerHTML.includes(name) ||
      document.querySelector('keebzy-cursor').shadowRoot.innerHTML.includes(name),title));
  }
  assert.equal((await tool(21,'finish',{resultPages:[21]})).error.code,'not_owned');
  assert.equal(row(21).state,'Interrupted');
  assert.ok((await tool(21,'finish')).result);
  assert.equal(row(21),undefined);
  assert.equal(await p.locator('keebzy-cursor:popover-open').count(),0);
  assert.equal(row(22).taskTitle,title);
  assert.equal(await q.locator('keebzy-cursor:popover-open').count(),1);
  await tool(21,'snapshot',{taskTitle:'forged'});
  assert.equal(row(21).taskTitle,'');
  assert.equal(row(21).activity,'Reading');
  for(const unsafe of ['token=secret','https://example.org/private','abc\u202edef','x'.repeat(513)]) {
    assert.equal(env.taskTitle(unsafe),'');
  }
  await env.fromHost({op:'disconnect',peer:'p21'});
  assert.equal(row(21),undefined);
  assert.equal(row(22).taskTitle,title);
  await env.fromHost({op:'disconnect',peer:'p22'});
  assert.equal(row(22),undefined);
  await q.waitForFunction(()=>!document.querySelector('keebzy-cursor:popover-open'));
  console.log('private task display, duplicate titles, failed and successful finish, fallback and disconnect');
}
async function captureRecovery() {
  const p=await fixture(23,1);
  const get=chrome.tabs.get;
  chrome.tabs.get=async id=>({...await get(id),active:true});
  let listeners=0,attached=0;
  const events={addListener(){listeners++},removeListener(){listeners--}};
  chrome.tabs.onActivated=chrome.tabs.onUpdated=events;
  chrome.debugger={attach:async()=>{attached++},detach:async()=>{attached--}};
  // Shorten only the worker's capture deadline. The fixture's watchdog is independent.
  env.setTimeout=(fn,ms,...args)=>setTimeout(fn,ms===4000?150:ms,...args);
  for (const allowDebugger of [false,true]) {
    for (const cause of ['timeout','offline','disconnect','permission','close']) {
      assert.ok((await tool(23,'snapshot')).result);
      let started,release;
      const entered=new Promise(r=>started=r);
      chrome.tabs.captureVisibleTab=chrome.debugger.sendCommand=()=>new Promise(r=>{release=r;started()});
      const pending=tool(23,'screenshot',{allowDebugger});
      const watchdog=wait(1200,undefined,{ref:false}).then(()=>{throw Error('capture stuck: '+cause)});
      await Promise.race([entered,pending.then(r=>assert.fail(JSON.stringify(r.error))),watchdog]);
      assert.equal((await tool(23,'snapshot',{},'copilot','other')).error.code,'tab_busy');
      if(cause==='offline'){
        storage.stopRequested=true;
        await env.fromHost({status:{control:'offline',paired:'this',checkPeer:true}});
        assert.equal((await tool(23,'snapshot')).error?.code,'control_offline');
        assert.equal(storage.stopRequested,true);
        delete storage.stopRequested;
        await env.fromHost({status:{control:'running',paired:'this',checkPeer:true}});
      }
      if(cause==='disconnect') env.revoke('p23',true);
      if(cause==='permission') chrome.revoke();
      if(cause==='close') env.forgetTab(23);
      const response=await Promise.race([pending,watchdog]);
      assert.equal(response.error.code,({timeout:'capture_timeout',offline:'control_offline',disconnect:'stopped',
        permission:'site_permission_required',close:'target_changed'})[cause]);
      assert.equal(listeners+attached,0);
      assert.equal(vm.runInContext('busy.size+capturing.size',env),0);
      assert.ok((await tool(23,'snapshot')).result);
      const count=sent.filter(x=>x.data?.id===response.id).length;
      release(allowDebugger?{data:'old'}:'data:image/png;base64,old');
      await wait(10);
      assert.equal(sent.filter(x=>x.data?.id===response.id).length,count);
      chrome.tabs.captureVisibleTab=async()=>'data:image/png;base64,new';
      chrome.debugger.sendCommand=async()=>({data:'new'});
      const start=sent.length;
      assert.equal((await tool(23,'screenshot',{allowDebugger})).result.image,'new');
      const checks=sent.slice(start).filter(x=>x.op==='check_peer').length;
      assert.equal(checks,allowDebugger?4:3,'initial, pre/post capture and debugger attachment only');
    }
  }
  chrome.tabs.captureVisibleTab=async()=>'data:image/png;base64,'+'A'.repeat(4*1024*1024);
  assert.equal((await tool(23,'screenshot')).error.code,'capture_too_large');
  assert.ok((await tool(23,'snapshot')).result);
  env.setTimeout=setTimeout;
  // The browser shares its visible-frame quota across the whole extension.
  chrome.tabs.MAX_CAPTURE_VISIBLE_TAB_CALLS_PER_SECOND=2;
  const frames=[];
  chrome.tabs.captureVisibleTab=async()=>{
    const now=performance.now();
    assert.ok(frames.filter(t=>now-t<1000).length<2,'visible capture quota exceeded');
    frames.push(now);
    return 'data:image/png;base64,new';
  };
  for(let i=0;i<3;i++){
    const shot=await tool(23,'screenshot');
    assert.equal(shot.result?.image,'new',JSON.stringify(shot.error));
  }
  assert.equal(frames.length,3);
  assert.equal((await tool(23,'screenshot')).result.image,'new');
  const queued=tool(23,'screenshot');
  await wait(100);
  chrome.tabs.get=async id=>({...await get(id),active:false});
  assert.equal((await queued).error?.code,'target_changed');
  assert.equal(frames.length,4);
  assert.equal(listeners+attached,0);
  delete chrome.tabs.MAX_CAPTURE_VISIBLE_TAB_CALLS_PER_SECOND;
  let requested=0,reads=0;
  chrome.tabs.captureVisibleTab=async()=>{requested++;return 'data:image/png;base64,current'};
  assert.equal((await tool(23,'screenshot')).error?.code,'background_tab');
  assert.equal(requested,0);
  chrome.tabs.get=async id=>({...await get(id),active:++reads>1});
  assert.equal((await tool(23,'screenshot')).result?.image,'current');
  assert.equal(requested,1);
  assert.equal(listeners+attached,0);
  chrome.tabs.get=get;
  chrome.tabs.onUpdated=event;
  env.revoke('p23',true);
  assert.deepEqual(await p.evaluate(()=>writes),[]);
  console.log('visible and debugger captures: timeout, controller loss, disconnect, permission, close, late frame and fresh read');
}
async function openingObservation(){
  const id=58,p=await fixture(id,1),url=p.url();
  const original=chrome.tabs;
  let groupReads=0;
  chrome.tabs={...original,onUpdated:{addListener(){},removeListener(){}},
    create:async()=>({id}),group:async()=>7,update:async()=>({id}),
    get:async i=>({...await original.get(i),groupId:7})};
  chrome.tabGroups={get:async()=>{groupReads++;return {title:'Fixture'}},update:async()=>{}};
  try{
    for(const method of ['open','navigate']){
      groupReads=0;
      const start=sent.length;
      const {result,error}=await tool(id,method,{url,project:'Fixture',controlQuery:'Delete skill',controlRole:'button',controlExact:true});
      assert.ok(result,JSON.stringify(error));
      assert.equal(result.pageId,id);
      assert.equal(result.after.pageId,id);
      assert.equal(result.after.group,result.group);
      assert.equal(result.after.url,url);
      assert.equal(result.after.match,'ambiguous');
      const checks=sent.slice(start).filter(x=>x.op==='check_peer').length;
      console.log(method,'peer checks',checks,'group reads',groupReads);
      assert.equal(groupReads,1);
      assert.equal(checks,method==='open'?3:4);
    }
  }finally{
    chrome.tabs=original;
    delete chrome.tabGroups;
    env.revoke('p'+id,true);
  }
}
async function waitCoverage(){
  const id=60,p=await fixture(id,0);
  await p.evaluate(()=>{
    document.body.innerHTML=Array.from({length:340},(_,i)=>'<button>Item '+i+'</button>').join('')+
      '<button>Item 0</button><button>ITEM 332</button><button disabled>Blocked</button>';
  });
  const find=(control,extra={})=>tool(id,'wait',{control,role:'button',timeout:450,...extra},'autopilot');
  const execute=chrome.scripting.executeScript,get=chrome.tabs.get;
  let reads=0;
  try{
    chrome.scripting.executeScript=req=>{
      if(req.args[0].kind==='snapshot')reads++;
      return execute(req);
    };
    const hit=await find('Item 332');
    assert.equal(hit.result?.controls?.[0]?.name,'Item 332',JSON.stringify(hit.error));
    assert.equal(hit.result.controls.length,1);
    assert.equal(reads,1,'a match beyond the first page needs only one snapshot');
  }finally{chrome.scripting.executeScript=execute}
  assert.equal((await find('Item 0')).error?.code,'ambiguous_target');
  assert.equal((await find('Blocked')).error?.code,'condition_timeout');
  assert.equal((await find('Item 332',{role:'link'})).error?.code,'condition_timeout');
  try{
    chrome.scripting.executeScript=async req=>{
      const output=await execute(req);
      if(req.args[0].waitControl)chrome.tabs.get=async tab=>({...await get(tab),windowId:2});
      return output;
    };
    assert.equal((await find('Item 332')).error?.code,'target_changed');
  }finally{chrome.scripting.executeScript=execute;chrome.tabs.get=get}
  await p.evaluate(()=>{
    document.body.innerHTML='<button>Start</button><button>Next</button><textarea>Editor only</textarea>'+
      '<p>'+'x'.repeat(21000)+' Result is ready</p>';
  });
  assert.equal((await find('Start')).result.controls.length,3,'small pages keep their full snapshot');
  const waitText=text=>tool(id,'wait',{text,timeout:450},'autopilot');
  const late=await waitText('Result is ready');
  assert.ok(late.result,JSON.stringify(late.error));
  assert.ok(late.result.textOffset>0 && late.result.text.length<=20000);
  assert.match(late.result.text,/Result is ready/);
  assert.equal((await waitText('Editor only')).error?.code,'condition_timeout');
  await p.evaluate(()=>document.body.innerHTML='<button>Start</button>'+'<i></i>'.repeat(4001));
  assert.ok((await find('Start')).result);
  await p.evaluate(()=>document.body.insertAdjacentHTML('beforeend','<i></i>'.repeat(20000)));
  assert.equal((await find('Start')).error?.code,'incomplete_observation');
  assert.deepEqual(await p.evaluate(()=>writes),[]);
  env.revoke('p'+id,true);
}
async function suspendedWake(){
  const id=59,p=await fixture(id,0),execute=chrome.scripting.executeScript;
  let wakes=0;
  chrome.scripting.executeScript=async req=>{
    if(req.args[0].kind==='wake'){wakes++;return new Promise(()=>{})}
    return execute(req);
  };
  try{
    const result=await Promise.race([tool(id,'wait',{text:'not present',timeout:650},'autopilot'),wait(2000).then(()=>null)]);
    assert.equal(result?.error?.code,'condition_timeout','a frozen observer must not strand the tab');
    assert.equal(wakes,1);
    assert.ok((await tool(id,'snapshot')).result);
    assert.deepEqual(await p.evaluate(()=>writes),[]);
  }finally{
    chrome.scripting.executeScript=execute;
    env.revoke('p'+id,true);
  }
}
async function slowLoad(){
  const id=373,p=await fixture(id,0),url=p.url();
  const original=chrome.tabs,execute=chrome.scripting.executeScript;
  const timers=[],listeners=new Set();
  let loading=true,created=0;
  chrome.tabs={...original,onUpdated:{addListener:f=>listeners.add(f),removeListener:f=>listeners.delete(f)},
    get:async i=>({...await original.get(i),status:loading?'loading':'complete'}),
    create:async()=>{created++;return {id}}};
  // Accelerate only the long page waits, recording the actual budgets.
  env.setTimeout=(fn,ms,...args)=>{
    if(ms===20000||ms>5000&&ms<=10000){timers.push(ms);ms=10}
    return setTimeout(fn,ms,...args);
  };
  try{
    const opened=await tool(id,'open',{url});
    assert.deepEqual(timers.splice(0),[20000]);
    assert.equal(created,1);
    assert.equal(opened.result.pageId,id);
    assert.equal(opened.result.after,null);
    assert.match(opened.result.note,/wait_for/);
    await p.evaluate(()=>{
      document.body.innerHTML='<button>Next</button>';
      document.querySelector('button').onclick=()=>writes.push('next');
    });
    for(const when of ['click','settle']){
      loading=false;
      const {uid}=(await tool(id,'wait',{control:'Next'})).result.controls[0];
      chrome.scripting.executeScript=async req=>{
        const reply=await execute(req);
        if(req.args[0].kind===when)loading=true;
        return reply;
      };
      const clicked=await tool(id,'click',{uid});
      assert.equal(clicked.result?.ok,true,JSON.stringify(clicked.error));
      assert.equal(clicked.result.after,null);
      assert.match(clicked.result.note,/wait_for/);
      assert.equal(timers.length,1);
      assert.ok(timers.pop()<=(when==='settle'?9900:10000));
      assert.equal((await tool(id,'click',{uid})).error.code,'stale_uid');
      assert.equal(listeners.size,0);
    }
    assert.deepEqual(await p.evaluate(()=>writes),['next','next']);
    console.log('slow open, immediate and late navigation share one wait per action, no stale controls or replay');
  }finally{
    chrome.tabs=original;
    chrome.scripting.executeScript=execute;
    env.setTimeout=setTimeout;
    env.revoke('p'+id,true);
    await p.close();
  }
}
async function suspendedReadback(){
  // A submitted document can freeze in the back/forward cache before its
  // quiet timer resolves. Hold only the passive read, never the input.
  const id=57,p=await fixture(id,0);
  await p.evaluate(()=>{
    document.body.innerHTML='<input aria-label="Query"><button>Search</button>';
    document.querySelector('button').onclick=()=>{writes.push('submit');document.title='Results'};
  });
  const {controls}=(await tool(id,'snapshot',{},'autopilot')).result;
  const execute=chrome.scripting.executeScript;
  let waits=0;
  chrome.scripting.executeScript=async req=>{
    if(req.args[0].kind==='settle'){waits++;return new Promise(()=>{})}
    return execute(req);
  };
  try{
    const response=await Promise.race([
      tool(id,'fill_form',{fields:[{uid:controls.find(c=>c.name==='Query').uid,value:'example'}],
        submit:controls.find(c=>c.name==='Search').uid},'autopilot'),
      wait(4500).then(()=>null)
    ]);
    assert.ok(response,'passive document wait stranded the tab');
    assert.equal(response.result?.submitted,true,JSON.stringify(response.error));
    assert.equal(response.result.after.pageId,id);
    assert.equal(waits,1);
    assert.deepEqual(await p.evaluate(()=>writes),['submit']);
    assert.ok((await tool(id,'snapshot')).result);
  }finally{
    chrome.scripting.executeScript=execute;
    env.revoke('p'+id,true);
  }
}
async function controlRecovery(){
  const id=101,p=await fixture(id,0), read=async opts=>(await tool(id,'snapshot',opts)).result;
  await p.evaluate(()=>{
    document.body.innerHTML='<main><label>User support email</label><div role="combobox" tabindex="0" aria-label="User support email" aria-controls="choices" aria-expanded="false">Choose</div><div id="choices" role="listbox" hidden><div role="option" aria-selected="false">Support</div></div><button>Next</button><div tabindex="0">Scrolling pane</div></main>';
    const t=document.querySelector('[role=combobox]'),o=document.querySelector('[role=option]');
    t.onclick=()=>setTimeout(()=>{t.setAttribute('aria-expanded','true');o.parentElement.hidden=false},30);
    o.onclick=()=>{writes.push('Support');o.setAttribute('aria-selected','true')};
  });
  const trigger=(await read({controlQuery:'User support email',controlExact:true})).controls[0];
  assert.equal(trigger.role,'combobox');
  const open=await tool(id,'click',{uid:trigger.uid});
  const options=open.result.after.controls.filter(c=>c.parent===trigger.popup&&c.name==='Support');
  assert.equal(options.length,1);
  const picked=await tool(id,'click',{uid:options[0].uid});
  assert(picked.result.after.controls.find(c=>c.uid===options[0].uid).selected);
  assert.deepEqual(await p.evaluate(()=>writes),['Support']);
  assert.equal(picked.result.after.hints.length,1);
  await p.evaluate(()=>{
    document.body.innerHTML='<select id="choice"><option value="x">East</option><option value="x">West</option><option>North</option><option>North</option></select><button>Next</button>';
    choice.onchange=()=>writes.push(choice.selectedIndex);
  });
  const select=(await read()).controls[0];
  assert.equal((await tool(id,'fill',{uid:select.uid,value:'West'})).result.after.controls[0].value,'West');
  assert.equal((await tool(id,'fill',{uid:select.uid,value:'North'})).error.code,'ambiguous_or_disabled');
  await read();
  assert.equal((await tool(id,'append',{uid:select.uid,text:'East'})).error.code,'unsupported_append');
  assert.deepEqual(await p.evaluate(()=>writes),['Support',1]);
  await p.evaluate(()=>{
    choice.onchange=()=>{choice.selectedOptions[0].value='substituted'};
  });
  const relabeled=(await read()).controls[0];
  assert.equal((await tool(id,'fill',{uid:relabeled.uid,value:'East'})).error.code,'value_mismatch');
  await p.evaluate(()=>{
    document.body.innerHTML='<input aria-label="One"><input aria-label="Two"><button>Next</button>';
    const fields=document.querySelectorAll('input');
    fields[1].onchange=()=>fields[0].value='changed';
    document.querySelector('button').onclick=()=>writes.push('unexpected');
  });
  const form=(await read()).controls;
  const batch=await tool(id,'fill_form',{fields:form.slice(0,2).map(c=>({uid:c.uid,value:'typed'})),submit:form[2].uid});
  assert.equal(batch.error.code,'value_mismatch');
  const next=(await read()).controls[2];await p.evaluate(()=>document.querySelector('button').textContent='Changed');
  assert.equal((await tool(id,'click',{uid:next.uid})).error.code,'stale_uid');
  assert.deepEqual(await p.evaluate(()=>writes),['Support',1]);
  await p.evaluate(()=>{
    document.body.innerHTML='<button>Item</button>'.repeat(150)+'<div tabindex="0" role="combobox" aria-label="Region"></div>';
    const focus=document.querySelector('div');focus.focus();focus.onkeydown=()=>writes.push('key');
  });
  const slice=await read({limit:150});assert.equal(slice.focus.kind,'combobox');
  assert.equal(slice.controls.length,150);
  await p.evaluate(()=>document.querySelector('button').focus());
  assert.equal((await tool(id,'key',{key:'ArrowDown'})).error.code,'focus_changed');
  console.log('popup ownership, focus outside page, selection, append, mid-form rollback and recycled targets');
}
async function delayedConfirmation(){
  const frame=await fixture(210,0);
  await frame.evaluate(()=>{
    document.body.innerHTML='<iframe></iframe>';
    const doc=document.querySelector('iframe').contentDocument;
    doc.body.innerHTML='<button>Submit</button>';
    doc.querySelector('button').onclick=()=>writes.push('submitted');
  });
  const target=(await tool(210,'snapshot')).result.controls.find(c=>c.name==='Submit');
  const index=reviews().length;
  const action=tool(210,'click',{uid:target.uid});
  await decide(await pending(index),'once');
  assert.ok((await action).result?.ok);
  assert.deepEqual(await frame.evaluate(()=>writes),['submitted']);
  for(const [n,variant] of ['late','paged','shell','replaced','batch','intervening','duplicate','route','preexisting','interrupted'].entries()){
    const id=220+n,p=await fixture(id,0);
    await p.evaluate(variant=>{
      document.body.innerHTML='<button>Publish app</button>'+('<button>More</button>'.repeat(variant==='paged'?175:0));
      window.show=()=>{
        const d=document.createElement('dialog');
        d.innerHTML='<h2>Push to production?</h2><p>Project '+variant+'</p><button>Confirm</button>';
        document.body.append(d);d.show();
        d.querySelector('button').onclick=()=>writes.push('confirmed');
      };
      document.querySelector('button').onclick=()=>{
        writes.push('open');
        if(variant==='shell'||variant==='replaced'){
          show();
          const d=document.querySelector('dialog'),b=d.querySelector('button');
          b.remove();
          setTimeout(()=>{
            if(variant==='replaced'){d.remove();show()}
            else d.append(b);
          },650);
          return;
        }
        setTimeout(()=>{
          if(variant==='route')history.pushState({},'', '/changed');
          show();if(variant==='duplicate')show();
        },variant==='paged'?0:550);
      };
      if(variant==='batch')document.body.insertAdjacentHTML('beforeend','<input aria-label="City">');
    },variant);
    const view=(await tool(id,'snapshot')).result;
    const before=reviews().length;
    const open=variant==='batch'?tool(id,'fill_form',{fields:[{uid:view.controls[1].uid,value:'Oak'}],submit:view.controls[0].uid}):tool(id,'click',{uid:view.controls[0].uid});
    const decision=await pending(before);
    if(variant==='preexisting')await p.evaluate(()=>show());
    await decide(decision,'once');
    if(variant==='intervening'){
      await p.waitForFunction(()=>writes.length===1);
      await p.keyboard.press('ArrowDown');
    }
    if(variant==='interrupted'){
      await p.waitForFunction(()=>writes.length===1);
      await wait(300);env.revoke('p'+id,true);
      await open;assert.deepEqual(await p.evaluate(()=>writes),['open']);continue;
    }
    const result=await open;
    if(variant==='preexisting'){
      assert.ok(result.error);assert.deepEqual(await p.evaluate(()=>writes),[]);continue;
    }
    await p.waitForSelector('dialog button');
    if(variant==='duplicate')await p.evaluate(()=>document.querySelectorAll('dialog')[1].remove());
    const controls=(await tool(id,'snapshot',{offset:variant==='paged'?150:0})).result.controls;
    const confirm=controls.find(e=>e.name==='Confirm');
    assert.ok(confirm);
    const i=reviews().length;
    const sent=tool(id,'click',{uid:confirm.uid});
    if(['late','paged','shell','batch'].includes(variant)){
      assert.ok((await Promise.race([pending(i),sent.then(r=>{throw Error(variant+' '+r.error?.code)})])));
      await decide(reviews()[i],'once');
      assert.ok((await sent).result?.ok);
      assert.deepEqual(await p.evaluate(()=>writes),['open','confirmed']);
    }else{
      assert.equal((await sent).error?.code,'target_changed');
      assert.deepEqual(await p.evaluate(()=>writes),['open']);
    }
  }
  console.log('delayed and paginated confirmations, ambiguous dialog, page change, preexisting dialog and interruption');
}
async function nestedChoices(){
  const id=212,p=await fixture(id,0);
  await p.evaluate(()=>{
    document.body.innerHTML='<div role="combobox" aria-label="Choose"><div role="listbox">'+
      '<div role="option">Support <input value="private"></div><div role="option">Billing</div></div></div>'+
      '<div contenteditable><div role="option">private</div></div>'+'<i></i>'.repeat(6000);
    const host=document.createElement('div');document.body.append(host);
    host.attachShadow({mode:'open'}).innerHTML='<button>Deep choice</button>';
  });
  const snapshot=async controlQuery=>(await tool(id,'snapshot',{controlQuery,controlExact:true})).result;
  for(const q of ['Support','Billing','Deep choice'])assert.equal((await snapshot(q)).match,'unique',q);
  assert.equal((await snapshot('private')).match,'missing');
  await p.evaluate(()=>document.body.insertAdjacentHTML('beforeend','<button>Deep choice</button>'));
  assert.equal((await snapshot('Deep choice')).match,'ambiguous');
  console.log('nested option text, protected descendants and large shadow scope');
}
async function reportWizard(){
  const id=375,p=await fixture(id,0);
  try{
    const steps=[
      {action:'click',name:'Search',expect:'Region'},
      {action:'fill',name:'Region',value:'North',expect:'Preview'},
      {action:'click',name:'Preview',expect:'Next'},
      {action:'click',name:'Next',expectText:'Report prepared'}
    ];
    for(const mode of ['long','busy','grid','slow','duplicate','existing','incomplete']){
      await p.evaluate(mode=>{
        writes.length=0;
        const rows=mode==='grid'||mode==='duplicate'?360:0;
        const size=mode==='busy'||mode==='slow'?0:mode==='incomplete'?210000:24000;
        document.body.innerHTML='<button>Search</button><article>'+'x'.repeat(size)+'</article>'+
          Array.from({length:rows},(_,i)=>'<button>Record '+i+'</button>').join('')+
          '<main></main><p>Report prepared yesterday</p>'+
          (mode==='duplicate'?'<button>Search</button>':mode==='existing'?'<p>Report prepared</p>':'');
        const panel=document.querySelector('main');
        document.querySelector('button').onclick=()=>{
          writes.push('search');
          panel.innerHTML='<label>Region<input></label><button disabled>Preview</button>';
          panel.querySelector('input').oninput=e=>{
            writes.push(e.target.value);
            setTimeout(()=>panel.querySelector('button').disabled=false,90);
          };
          panel.querySelector('button').onclick=()=>{
            writes.push('preview');
            panel.innerHTML='<button>Next</button>';
            if(mode==='busy'||mode==='grid'){
              const mask=document.createElement('aside');
              mask.style.cssText='position:fixed;inset:0;z-index:100';
              panel.append(mask);
              setTimeout(()=>mask.remove(),400);
            }
            panel.querySelector('button').onclick=()=>{
              writes.push('next');
              setTimeout(()=>panel.innerHTML='<p>Report prepared</p>',mode==='slow'?2600:80);
            };
          };
        };
      },mode);
      const first=(await tool(id,'snapshot')).result.controls[0].uid;
      const plan=['existing','incomplete'].includes(mode)?[{action:'click',name:'Search',expectText:'Report prepared'}]:steps;
      const {result}=await tool(id,'verified',{first,steps:plan});
      const events=await p.evaluate(()=>writes);
      console.log('report wizard',mode,result.completed,result.reason||'ok',events);
      const reason={duplicate:'ambiguous_target',existing:'condition_already_true',incomplete:'incomplete_or_changed_document'}[mode];
      assert.equal(result.reason,reason,mode);
      assert.equal(result.completed,reason?0:4);
      assert.deepEqual(events,reason?[]:['search','North','preview','next']);
    }
  }finally{env.revoke('p'+id,true);await p.close()}
}
async function validatedForm(){
  const id=376,p=await fixture(id,0),execute=chrome.scripting.executeScript;
  const reads=[];
  chrome.scripting.executeScript=req=>{
    const action=req.args[0];
    if(action.kind==='readback')reads.push(action.proofs?.length??1);
    return execute(req);
  };
  try{
    for(const mode of ['ready','changed','replaced','early']){
      reads.length=0;
      await p.evaluate(mode=>{
        writes.length=0;
        document.body.innerHTML='<form><label>City<input></label><label>Region<input></label>'+
          '<label>Postal code<input></label><button type="button" disabled>Apply</button></form>';
        const form=document.querySelector('form'),button=form.querySelector('button');
        form.onclick=e=>{if(e.target.matches('button'))writes.push('apply')};
        form.oninput=e=>{
          writes.push(e.target.value);
          if(writes.length===3 && mode==='early')form.elements[0].value='Changed';
          if(writes.length===3)setTimeout(()=>{
            if(mode==='changed')form.elements[0].value='Changed';
            button.disabled=false;
            if(mode==='replaced')button.replaceWith(button.cloneNode(true));
          },180);
        };
      },mode);
      const {controls}=(await tool(id,'snapshot')).result;
      const fields=['Portland','OR','97201'].map((value,i)=>({value,uid:controls[i].uid}));
      const reply=await tool(id,'fill_form',{fields,submit:controls[3].uid});
      const events=await p.evaluate(()=>writes);
      console.log('validated form',mode,reply.error?.code||'ok',events);
      if(mode==='ready')assert.equal(reply.result?.submitted,true);
      else assert.equal(reply.error?.code,mode==='replaced'?'stale_uid':'value_mismatch');
      assert.deepEqual(reads,[1,1,1,3],'individual field checks and one batched check before submit');
      assert.deepEqual(events,['Portland','OR','97201',...(mode==='ready'?['apply']:[])]);
    }
    const start=sent.length;
    assert.ok((await tool(id,'scroll')).result);
    assert.equal(sent.slice(start).filter(x=>x.op==='check_peer').length,2,'target and post-notice check');
  }finally{chrome.scripting.executeScript=execute;env.revoke('p'+id,true);await p.close()}
}
async function verifiedEnable(){
  const id=214,p=await fixture(id,0);
  try{
    for(const scenario of ['enable','enabled','duplicate','replace','stays']){
      await p.evaluate(scenario=>{
        document.body.innerHTML='<label>Name<input></label><button disabled>Ready</button>';
        const button=document.querySelector('button');
        if(scenario==='enabled')button.disabled=false;
        if(scenario==='duplicate')button.after(button.cloneNode(true));
        window.writes=[];
        document.querySelector('input').oninput=()=>{
          writes.push('fill');
          if(scenario==='enable')setTimeout(()=>button.disabled=false,60);
          if(scenario==='replace'){
            const copy=button.cloneNode(true);copy.disabled=false;button.replaceWith(copy);
          }
        };
      },scenario);
      const first=(await tool(id,'snapshot')).result.controls.find(c=>c.name==='Name').uid;
      const reply=await tool(id,'verified',{first,steps:[{action:'fill',name:'Name',value:'Test',expect:'Ready'}]});
      const reason={enabled:'condition_already_true',duplicate:'ambiguous_target',replace:'target_changed',stays:'condition_timeout'}[scenario];
      assert.equal(reply.result.reason,reason,scenario+' '+JSON.stringify(reply.result));
      assert.equal(reply.result.completed,scenario==='enable'?1:0);
      assert.deepEqual(await p.evaluate(()=>writes),['enabled','duplicate'].includes(scenario)?[]:['fill']);
    }
    console.log('verified disabled result, delayed enable, duplicate, replacement and timeout without replay');
  }finally{await p.close()}
}
async function shadowObservation(){
  const id=213,p=await fixture(id,0);
  try{
    await p.evaluate(()=>{
      document.body.innerHTML='<main>Profile</main><div id="shown" style="display:contents"></div><div aria-hidden="true" id="copy"></div><iframe inert></iframe>';
      const root=document.querySelector('#shown').attachShadow({mode:'open'});
      root.innerHTML='Ready <span>Saved</span><button>Continue</button><button disabled>Later</button>'+
        '<textarea>private draft</textarea><div contenteditable>private note</div><input type="password" value="private key">';
      root.querySelector('button').onclick=()=>document.body.dataset.clicked='yes';
      const duplicate='<button>Continue</button>private copy';
      document.querySelector('#copy').attachShadow({mode:'open'}).innerHTML=duplicate;
      document.querySelector('iframe').contentDocument.body.innerHTML=duplicate;
    });
    const view=(await tool(id,'snapshot')).result;
    assert.match(view.text,/Ready Saved/);
    assert.doesNotMatch(view.text,/private/);
    assert.equal(view.controls.find(c=>c.name==='Later').disabled,true);
    assert.equal((await tool(id,'snapshot',{controlQuery:'Continue',controlExact:true})).result.match,'unique');
    assert.ok((await tool(id,'wait',{text:'Saved',timeout:500})).result);
    const ready=(await tool(id,'wait',{control:'Continue',timeout:500})).result;
    const clicked=await tool(id,'click',{uid:ready.controls.find(c=>c.name==='Continue').uid});
    assert.ok(clicked.result,JSON.stringify(clicked.error));
    assert.equal(await p.evaluate(()=>document.body.dataset.clicked),'yes');
    await p.evaluate(()=>document.querySelector('iframe').inert=false);
    assert.equal((await tool(id,'wait',{control:'Continue',timeout:500})).error.code,'ambiguous_target');
    console.log('visible shadow text, hidden scopes, disabled controls and duplicate matches');
  }finally{await p.close()}
}
async function singleConfirmation(){
  for(const action of ['accepted','changed','declined','stray']){
    const id=110+['accepted','changed','declined','stray'].indexOf(action),p=await fixture(id,0);
    await p.evaluate(()=>{
      document.body.innerHTML='<main><button>Publish app</button><dialog></dialog></main>';
      document.querySelector('button').onclick=()=>{
        const d=document.querySelector('dialog');
        d.innerHTML='<h2>Push to production?</h2><p>Project A</p><button>Confirm</button>';d.showModal();
        d.querySelector('button').onclick=()=>{writes.push('commit');d.close()};
      };
    });
    await p.evaluate(name=>document.querySelector('main').dataset.profile=name,action);
    const view=(await tool(id,'snapshot')).result;
    if(action==='stray')await p.evaluate(()=>document.querySelector('button').click());
    else{
      const i=reviews().length,open=tool(id,'click',{uid:view.controls[0].uid});
      await decide(await pending(i),'once');assert((await open).result?.ok);
    }
    const uid=(await tool(id,'snapshot')).result.controls.find(c=>c.name==='Confirm').uid;
    const i=reviews().length,confirm=tool(id,'click',{uid});
    if(action!=='stray'){
      const entry=await pending(i);
      if(action==='changed')await p.evaluate(()=>document.querySelector('dialog p').textContent='Project B');
      await decide(entry,action==='declined'?'deny':'once');
    }
    const r=await confirm;
    if(action==='accepted'){
      assert(r.result?.ok);
      assert.equal(r.result.effect,'unverified');
      const before=reviews().length;
      const fresh=await tool(id,'snapshot');
      const reopen=tool(id,'click',{uid:fresh.result.controls[0].uid});
      await decide(await pending(before),'once');assert((await reopen).result?.ok);
      const again=(await tool(id,'snapshot')).result.controls.find(c=>c.name==='Confirm');
      assert.equal((await tool(id,'click',{uid:again.uid})).error.code,'uncertain_input');
    }
    else assert.equal(r.error.code,action==='declined'?'owner_declined':'target_changed');
    assert.deepEqual(await p.evaluate(()=>writes),action==='accepted'?['commit']:[]);
  }
  console.log('standalone confirmation approved once, changed, declined and unrelated');
}
async function clickRecovery(){
  const id=92,p=await fixture(id,0),execute=chrome.scripting.executeScript;
  try{
    for(const mode of ['reattach','enable','reparent','document','focus','lost','throw']){
      await p.evaluate(()=>{
        writes.length=0;
        document.body.innerHTML='<div><button>Next</button></div><aside></aside>';
        window.choice=document.querySelector('button');
        choice.onclick=()=>writes.push('clicked');
      });
      const {uid}=(await tool(id,'snapshot')).result.controls[0];
      await p.evaluate(mode=>{
        if(mode==='reattach'||mode==='reparent'||mode==='document')choice.remove();
        if(mode==='enable')choice.disabled=true;
        if(mode==='focus')choice.onfocus=()=>document.body.insertAdjacentHTML('beforeend','<div style="position:fixed;inset:0;z-index:100"></div>');
      },mode);
      let sends=0,points=0;
      chrome.scripting.executeScript=async req=>{
        const result=await execute(req);
        if(req.args[0].kind==='point'&&++points===1)await p.evaluate(mode=>{
          if(mode==='reattach'||mode==='document')document.querySelector('div').append(choice);
          if(mode==='reparent')document.querySelector('aside').append(choice);
          if(mode==='enable')choice.disabled=false;
        },mode);
        if(mode==='document'&&req.args[0].kind==='point'&&points===2)result[0].documentId='changed';
        if(req.args[0].kind==='click'){
          sends++;
          if(mode==='lost')return [];
          if(mode==='throw')throw Error('lost reply');
        }
        return result;
      };
      const reply=await tool(id,'click',{uid});
      const delivered=!['reparent','focus','document'].includes(mode);
      assert.deepEqual(await p.evaluate(()=>writes),delivered?['clicked']:[],mode);
      assert.ok(sends<=1,mode);
      if(mode==='lost'||mode==='throw'){
        assert.equal(reply.error?.code,'uncertain_input',mode);
        assert.equal((await tool(id,'click',{uid})).error?.code,'stale_uid');
        assert.equal(sends,1);
      }
      else if(delivered)assert.equal(reply.result?.ok,true,mode);
      else assert.equal(reply.error?.code,{document:'target_changed',focus:'obstructed',reparent:'stale_uid'}[mode],mode);
    }
    console.log('same node recovered, changed parent and focus blocker refused, lost replies never replayed');
  }finally{
    chrome.scripting.executeScript=execute;
    env.revoke('p'+id,true);
    await p.close();
  }
}
async function recoveryBoundaries(){
  const id=370,p=await fixture(id,0),execute=chrome.scripting.executeScript;
  const observed={};
  try {
    for(const mode of ['below','item','wrapper','submit','toggle','peer','proof','document']){
      await p.evaluate(mode=>{
        writes.length=0;
        document.body.innerHTML='<form><div data-item-id="old"><span><button type="button">Next</button></span></div><aside></aside></form>';
        if(mode==='proof')document.querySelector('form').insertAdjacentHTML('afterbegin','<input aria-label="Field">');
        const button=window.choice=document.querySelector('button');
        if(mode==='below')document.querySelector('div').style.paddingTop='2800px';
        if(mode==='toggle')button.setAttribute('aria-pressed','false');
        button.onclick=e=>{e.preventDefault();writes.push('click')};
        window.scrollTo(0,0);
      },mode);
      const {controls}=(await tool(id,'snapshot')).result;
      const uid=controls.at(-1).uid;
      await p.evaluate(mode=>{
        if(mode==='peer')choice.textContent='Different';
        else if(mode==='proof')choice.onfocus=()=>document.querySelector('input').value='';
        else choice.disabled=true;
      },mode);
      if(mode==='peer')assert.ok((await tool(id,'snapshot',{},'copilot','other-reader')).result);
      let points=0;
      chrome.scripting.executeScript=async req=>{
        const frames=await execute(req);
        if(req.args[0].kind==='point'&&++points===1){
          if(mode==='document')frames[0].documentId='different';
          await p.evaluate(mode=>{
            choice.disabled=false;
            if(mode==='item')document.querySelector('[data-item-id]').dataset.itemId='new';
            if(mode==='wrapper')document.querySelector('aside').append(choice.parentNode);
            if(mode==='submit')choice.type='submit';
            if(mode==='toggle')choice.setAttribute('aria-pressed','true');
          },mode);
        }
        return frames;
      };
      const reply=mode==='proof'?await tool(id,'fill_form',{fields:[{uid:controls[0].uid,value:'original'}],submit:uid}):await tool(id,'click',{uid});
      chrome.scripting.executeScript=execute;
      observed[mode]=[reply.error?.code||reply.result?.ok,await p.evaluate(()=>writes.length)];
    }
    assert.deepEqual(observed,{below:[true,1],item:['stale_uid',0],wrapper:['stale_uid',0],submit:['stale_uid',0],
      toggle:['stale_uid',0],peer:['stale_uid',0],proof:['value_mismatch',0],document:['target_changed',0]});
    console.log('offscreen recovery, item, ancestry, activation, toggle, peer, final form proof and document binding');
  }finally{
    chrome.scripting.executeScript=execute;
    env.revoke('other-reader',true);
    env.revoke('p'+id,true);
    await p.close();
  }
}
async function loadBoundaries(){
  const id=372,p=await fixture(id,0),execute=chrome.scripting.executeScript,original=chrome.tabs;
  const url=p.url();
  chrome.tabs={...original,onUpdated:{addListener(){},removeListener(){}},create:async()=>({id})};
  try {
    await p.evaluate(()=>{
      window.stops=0;
      chrome.runtime.sendMessage=async msg=>{if(msg.type==='stop')stops++};
    });
    let notices=0;
    chrome.scripting.executeScript=async req=>{
      if(req.args[0].kind==='notice')notices++;
      if(req.args[0].kind==='settle'){
        await p.keyboard.press('Escape');
        await p.evaluate(()=>history.replaceState({},'', '/arrived'));
      }
      return execute(req);
    };
    const nav=await tool(id,'open',{url});
    assert.ok(nav.result,JSON.stringify(nav.error));
    const stops=await p.evaluate(()=>stops);
    chrome.scripting.executeScript=async req=>{
      if(req.args[0].kind==='snapshot')await p.evaluate(()=>history.replaceState({},'', '/moved'));
      return execute(req);
    };
    const read=await tool(id,'snapshot');
    assert.deepEqual([stops,notices,nav.result?.url,nav.result?.after?.url,read.error?.code],
      [1,1,'https://profile.test/arrived','https://profile.test/arrived','target_changed']);
    console.log('Escape armed before settle, one notice, final URL and route mismatch refusal');
  }finally{
    chrome.scripting.executeScript=execute;
    chrome.tabs=original;
    env.revoke('p'+id,true);
    await p.close();
  }
}
async function blockedAfterClick(){
  const id=373,p=await fixture(id,0),execute=chrome.scripting.executeScript;
  const config=vm.runInContext('config',env);
  try{
    await p.evaluate(()=>{
      document.body.innerHTML='<button>Next</button>';
      document.querySelector('button').onclick=()=>writes.push('clicked');
    });
    const {uid}=(await tool(id,'snapshot')).result.controls[0];
    chrome.scripting.executeScript=async req=>{
      const result=await execute(req);
      if(req.args[0].kind==='click')vm.runInContext("config={blocked_sites:['profile.test']}",env);
      return result;
    };
    const response=await tool(id,'click',{uid});
    assert.deepEqual(await p.evaluate(()=>writes),['clicked']);
    assert.equal(response.error?.code,'site_blocked');
    assert.match(response.error.message,/click.*sent.*do not repeat/i);
    console.log('a blocked readback reports prior dispatch without replay');
  }finally{
    chrome.scripting.executeScript=execute;
    env.priorConfig=config;
    vm.runInContext('config=priorConfig',env);
    env.revoke('p'+id,true);
    await p.close();
  }
}
async function frozenNavigation(){
  const id=385,p=await fixture(id,0),original=chrome.tabs,execute=chrome.scripting.executeScript;
  const listeners=new Set();
  chrome.tabs={...original,onUpdated:{addListener:f=>listeners.add(f),removeListener:f=>listeners.delete(f)}};
  let fallback=false;
  env.setTimeout=(fn,ms,...args)=>ms===2750?setTimeout(()=>{fallback=true;fn(...args)},500):setTimeout(fn,ms,...args);
  try{
    await p.evaluate(()=>{
      document.body.innerHTML='<button>Next</button>';
      document.querySelector('button').onclick=()=>writes.push('next');
    });
    const uid=(await tool(id,'snapshot')).result.controls[0].uid;
    chrome.scripting.executeScript=async req=>{
      if(req.args[0].kind!=='settle')return execute(req);
      await p.evaluate(()=>{document.body.innerHTML='<p>New page</p>'});
      for(const f of listeners)f(id,{status:'loading'});
      return new Promise(()=>{}); // old document never answers
    };
    const reply=await tool(id,'click',{uid});
    assert.equal(reply.result?.after?.text,'New page');
    assert.equal(fallback,false);
    assert.equal(listeners.size,0);
    assert.deepEqual(await p.evaluate(()=>writes),['next']);
    console.log('navigation released a frozen quiet wait with one click');
  }finally{env.setTimeout=setTimeout;chrome.tabs=original;chrome.scripting.executeScript=execute;env.revoke('p'+id,true);await p.close()}
}
async function missedLoadEvents(){
  const id=382,p=await fixture(id,0),url=p.url(),original=chrome.tabs;
  const listeners=new Set(),counts={open:0,navigate:0,reload:0};
  let status='complete',scenario,deadlineExpired=false;
  const begin=method=>{
    counts[method]++;
    if(scenario!=='old'){
      status='loading';
      for(const f of listeners)f(id,{status});
      setTimeout(()=>{status='complete'},35); // Chrome drops the completion event
    }
    return {id};
  };
  chrome.tabs={...original,onUpdated:{addListener:f=>listeners.add(f),removeListener:f=>listeners.delete(f)},
    create:async()=>begin('open'),update:async()=>begin('navigate'),reload:async()=>begin('reload'),
    get:async i=>({...await original.get(i),status})};
  env.setTimeout=(fn,ms,...args)=>ms===8000||ms===20000?
    setTimeout(()=>{deadlineExpired=true;fn(...args)},850):setTimeout(fn,ms,...args);
  try{
    for(scenario of ['open','navigate','reload','old']){
      deadlineExpired=false;
      const method=scenario==='old'?'reload':scenario;
      const response=await tool(id,method,{url,atLoad:true});
      assert.equal(listeners.size,0);
      if(scenario==='old')assert.equal(response.error?.code,'reload_timeout','the old complete document cannot satisfy reload');
      else{
        assert.ok(response.result?.after,JSON.stringify(response.error));
        assert.equal(deadlineExpired,false,method+' should recover the missing completion before timeout');
      }
    }
    assert.deepEqual(counts,{open:1,navigate:1,reload:2});
    console.log('missed completion during open, navigate and reload recovered without another dispatch');
  }finally{env.setTimeout=setTimeout;chrome.tabs=original;env.revoke('p'+id,true);await p.close()}
}
async function quietChanges(){
  const id=383,p=await fixture(id,0);
  try {
    const result=await p.evaluate(async()=>{
      document.body.innerHTML='<i aria-hidden="true"><span>0</span></i><p>Starting</p>';
      const spin=document.querySelector('span'),output=document.querySelector('p');
      let ticks=0,updated;
      const timer=setInterval(()=>{spin.textContent=String(++ticks)},20);
      setTimeout(()=>{output.textContent='Loaded';updated=Date.now()},80);
      const settled=await pageAction({kind:'settle',quiet:150,max:1300});
      clearInterval(timer);
      return {text:output.textContent,elapsed:settled.ms,afterVisible:Date.now()-updated,ticks};
    });
    assert.equal(result.text,'Loaded');
    assert.ok(result.ticks>=2 && result.afterVisible>=135 && result.elapsed<1100,JSON.stringify(result));
    console.log('ignored decorative churn, kept the quiet window after visible content',result);
  }finally{await p.close()}
}
async function verifiedTemporaryLock(){
  const id=384,p=await fixture(id,0);
  try{
    for(const change of ['ready','disabledNext','replace','duplicate','sensitive','already']){
      await p.evaluate(()=>{
        writes.length=0;
        document.body.innerHTML='<label>Name<input></label><output style="display:block"></output>';
        document.querySelector('input').addEventListener('input',()=>{
          writes.push('typed');
          document.querySelector('output').textContent='Done';
          const next=document.querySelector('button');
          if(next)next.disabled=false;
        },{once:true});
      });
      const first=(await tool(id,'snapshot')).result.controls[0].uid;
      await p.evaluate(change=>{
        const input=document.querySelector('input');
        if(change==='disabledNext')document.body.insertAdjacentHTML('beforeend','<button disabled>Next</button>');
        input.disabled=true;
        setTimeout(()=>{
          input.disabled=false;
          if(change==='replace')input.replaceWith(input.cloneNode(true));
          if(change==='duplicate')input.parentNode.after(input.parentNode.cloneNode(true));
          if(change==='sensitive')input.type='password';
          if(change==='already')document.querySelector('output').textContent='Done';
        },90);
      },change);
      const expect=change==='disabledNext'?{expect:'Next'}:{expectText:'Done'};
      const r=await tool(id,'verified',{first,steps:[{action:'fill',name:'Name',value:'Test',...expect}]});
      const ready=change==='ready'||change==='disabledNext';
      assert.equal(r.result?.completed,ready?1:0,change+' '+JSON.stringify(r));
      assert.deepEqual(await p.evaluate(()=>writes),ready?['typed']:[]);
    }
    console.log('verified edit outlasts a temporary lock but rejects changed targets and prior effects');
  }finally{env.revoke('p'+id,true);await p.close()}
}
try {
  await frozenNavigation();
  await missedLoadEvents();
  await quietChanges();
  await verifiedTemporaryLock();
  await blockedAfterClick();
  await loadBoundaries();
  await clickRecovery();
  await recoveryBoundaries();
  await delayedConfirmation();
  await nestedChoices();
  await shadowObservation();
  await reportWizard();
  await validatedForm();
  await verifiedEnable();
  await controlRecovery();
  await singleConfirmation();
  await suspendedWake();
  await waitCoverage();
  await openingObservation();
  await slowLoad();
  await suspendedReadback();
  await captureRecovery();
  await display();
  await races();
  await proof();
  await queue();
  await guards();
  await workflows();
  await interrupt();
  if (!process.argv.includes('--fast')) {
    await batch(1,38,0,'copilot');
    await batch(2,38,1,'copilot');
    await batch(3,38,0,'autopilot');
  }
} finally {
  vm.runInContext('reset(true)',env);
  await browser.close();
}
