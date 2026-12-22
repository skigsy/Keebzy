// End-to-end task and recovery checks. The only sites are loopback fixtures.
// Native messaging uses a throwaway HKCU entry and a new Chromium profile.
import { guardFixture } from './fixture-lifetime.mjs';
import {createServer} from 'node:http';
import {join,resolve} from 'node:path';
import {once} from 'node:events';
import {spawn,spawnSync} from 'node:child_process';
import {createInterface} from 'node:readline';
import {createRequire} from 'node:module';
import {mkdirSync,readFileSync,writeFileSync,existsSync,readdirSync,renameSync,watch} from 'node:fs';
import {randomUUID,createHash} from 'node:crypto';
import {setTimeout as sleep} from 'node:timers/promises';
import assert from 'node:assert/strict';
import {grantedFixture} from './fixture-extension.mjs';
const {chromium}=createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE);
const [binary,base,selection='all']=process.argv.slice(2);
const work=resolve(base,'trials-'+randomUUID().slice(0,8)),root=join(work,'install'),state=join(root,'state'),queue=join(state,'reviews');
const host='keebzy_trials_'+randomUUID().replaceAll('-',''),agents=new Set(),controller=null,label='Case';
const digest=data=>createHash('sha256').update(data).digest('hex');
const report={build:digest(readFileSync(binary)),rows:[]};
mkdirSync(work); console.log(work);
await guardFixture(work);
const save=()=>writeFileSync(join(work,'report.json'),JSON.stringify(report,null,2));
const cli=(...args)=>{
 const r=spawnSync(binary,[...args,'--root',root,'--json'],{encoding:'utf8',windowsHide:true});
 if(r.status!==0)throw Error(args[0]+' '+r.stderr+' '+r.stdout);
 return JSON.parse(r.stdout);
};
const atomic=(name,obj)=>{
 const path=join(state,name);
 writeFileSync(path+'.tmp',JSON.stringify(obj));
 renameSync(path+'.tmp',path);
};
const read=path=>JSON.parse(readFileSync(path,'utf8').replace(/^\uFEFF/,''));
async function until(predicate,reason,ms=6000){
 const start=Date.now();
 while(Date.now()-start<ms){if(await predicate())return;await sleep(30)}
 throw Error(reason);
}
class Agent {
  constructor(name = label) {
    this.name = name;
    // Hermetic labels: a host app's environment (T3 Code, KEEBZY_CLIENT) would rename the agent.
    const env = { ...process.env };
    if(controller)env.T3CODE_THREAD_ID=crypto.randomUUID();else delete env.T3CODE_THREAD_ID;
    delete env.KEEBZY_CLIENT;
    this.proc = spawn(join(root, 'keebzy.exe'), ['mcp'], { stdio: ['pipe', 'pipe', 'inherit'], env });
    agents.add(this);
    this.proc.once('exit', () => agents.delete(this));
    this.next = 0;
    this.waiting = new Map();
    createInterface({ input: this.proc.stdout }).on('line', (line) => {
      const msg = JSON.parse(line);
      this.waiting.get(msg.id)?.(msg);
      this.waiting.delete(msg.id);
    });
  }
  request(method, params = {}) {
    const id = ++this.next;
    this.lastId = id;
    return new Promise((done) => {
      this.waiting.set(id, done);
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
const pdfs=new Map(),sink=[],exports=new Map();
const server=createServer(async (req,res)=>{
 res.setHeader('Cache-Control','no-store');
 const [,op,id,sheet]=req.url.split('/');
 if(op==='export'){
  const name=decodeURIComponent(sheet),pdf=pdfs.get(name);
  if(!pdf){res.writeHead(404);res.end();return}
  const key=id+'/'+name;
  assert.ok(!exports.has(key),'duplicate export');
  exports.set(key,digest(pdf));res.setHeader('Content-Type','application/pdf');res.end(pdf);
 }else if(op==='finance'){
  const chunks=[];for await(const chunk of req)chunks.push(chunk);
  const {to,files}=JSON.parse(Buffer.concat(chunks));
  sink.push({id,to,files:files.map(([name,b64])=>[name,digest(Buffer.from(b64,'base64'))])});
  res.end('received');
 }else{
  res.setHeader('Content-Type','text/html');
  res.end('<!doctype html><title>Disposable case '+id+'</title><main data-profile="Fixture" data-collection="Records"><ul></ul><dialog></dialog></main>');
 }
});
server.listen(0,'127.0.0.1');await once(server,'listening');
const origin='http://127.0.0.1:'+server.address().port;
const names={delete:Array.from({length:38},(_,i)=>'Skill '+(i+1)),archive:Array.from({length:8},(_,i)=>'Draft '+(i+1)),export:['North','East','West']};
const destination={archive:'Archive A',export:'Finance folders',send:'finance@reports.test'};
function populate({id,op,items,dest,missing,condition}){
 const main=document.querySelector('main'),list=document.querySelector('ul'),box=document.querySelector('dialog');
 const archive=document.createElement('section'); archive.dataset.archive=dest.archive;
 if(op==='archive'){archive.innerHTML='<h2>Archive A</h2>';main.append(archive);}
 window.events=[];window.files=[];window.archived=[];window.originals=['Original'];
 const send=()=>{
  const form=document.createElement('form');form.dataset.itemId='mail-'+id;
  form.innerHTML='<input type=email value="'+dest.send+'">'+files.map(([name])=>'<span data-attachment>'+name+'</span>').join('')+'<button type=button>Send</button>';
  form.querySelector('button').onclick=async()=>{
   events.push('send');const to=form.querySelector('input').value;
   const receipt=await fetch('/finance/'+id,{method:'POST',body:JSON.stringify({to,files})});
   if(receipt.ok)form.dataset.sent='true';
  };main.append(form);
 };
 window.addRow=(name,i)=>{
  const row=document.createElement('li');row.dataset.itemId=id+'-'+i;
  if(dest[op])row.dataset.destination=dest[op];
  const title=op==='delete'?'Delete skill':op==='archive'?'Archive draft':'Export PDF';
  row.innerHTML='<span data-item-name>'+name+'</span><button>'+title+'</button>';
  row.querySelector('button').onclick=async()=>{
   events.push('start '+name);
   if(op==='delete'){
    box.dataset.itemId=row.dataset.itemId;
    box.innerHTML='<span data-item-name>'+name+'</span><button>Delete</button>';
    box.querySelector('button').onclick=()=>{
     events.push('remove '+name);
     const finish=()=>{
      const proof=document.createElement('div');proof.setAttribute('role','status');proof.dataset.deletedId=row.dataset.itemId;
      proof.append('Deleted ',row.querySelector('span'));main.append(proof);
      row.remove();box.close();list.prepend(list.lastElementChild);
     };
     if(condition==='delayed-proof'&&!i)setTimeout(finish,1300);else finish();
    };box.showModal();
   }else if(op==='archive'){
    const move=()=>{const kept=document.createElement('div');kept.dataset.itemId=row.dataset.itemId;
      kept.append(row.querySelector('span'));archive.append(kept);row.remove();archived.push(name)};
    if(condition==='delayed-proof'&&!i)setTimeout(move,1300);else move();
   }else{
    const r=await fetch('/export/'+id+'/'+encodeURIComponent(name));
    const bytes=new Uint8Array(await r.arrayBuffer());
    files.push([name+'.pdf',btoa(String.fromCharCode(...bytes))]);
    if(condition==='delayed-proof'&&!i)setTimeout(()=>{row.dataset.exported='true'},1300);else row.dataset.exported='true';
    if(files.length===items.length)send();
   }
  };list.append(row);
 };
 items.forEach((name,i)=>{if(!missing||i)addRow(name,i)});
 addRow('Retain',items.length);
}
let browser,watcher,seen;
const scenarios=['ordinary','lost-reply','changed-destination','reconnect','stop','revocation','extra-item','delayed-proof'];
const cards=()=>readdirSync(queue).filter(n=>n.endsWith('.json')).map(n=>{try{return read(join(queue,n))}catch{return null}}).filter(Boolean);
async function run(mode,operation,condition){
 const id=randomUUID(),items=names[operation],started=Date.now();
 const row={mode,operation,condition,calls:0,decisions:0,bytes:0};report.rows.push(row);seen=new Set();
 const page=await browser.newPage();
 const missing=condition==='absent';
 await page.goto(origin+'/fixture/'+id);
 await page.evaluate(populate,{id,op:operation,items,dest:destination,missing,condition});
 let agent,pageId,view;
 async function connect(){
  if(agent){agent.stop();await once(agent.proc,'exit')}
  agent=new Agent();const init=await agent.start();
  assert.match(init.instructions,new RegExp(mode));
  const pages=(await agent.ok('list_pages',{query:id})).pages;
  assert.equal(pages.length,1);pageId=pages[0].pageId;
  await until(()=>existsSync(join(state,'overlay.json'))&&read(join(state,'overlay.json')).visible,'missing overlay');
  view=await agent.ok('take_snapshot',{pageId});
 }
 async function click(name,title,task,expect=false){
  const uid=view.controls.find(c=>c.name===title&&(!name||c.item===name))?.uid;
  assert.ok(uid,JSON.stringify({title,name,controls:view.controls.slice(0,2)}));
  const promise=agent.call('click',{pageId,uid,...(task?{task}:{})});
  if(expect){
   assert.equal(mode,'copilot');
   // The simulated owner is installed for Copilot cases only.
   await Promise.race([until(()=>cards().some(c=>!c.granted),'review missing'),promise.then(r=>{throw Error('no review '+r.text.slice(0,170))})]);
   const pending=cards().filter(c=>!c.granted);assert.equal(pending.length,1);
   const card=pending[0];assert.deepEqual([...card.items].sort(),[...task.items.filter((_,i)=>!missing||i>0)].sort());
   const choice=join(queue,randomUUID()+'.tmp');
   writeFileSync(choice,task.operation==='send'?'once':'all',{flag:'wx'});
   renameSync(choice,join(queue,card.id+'.decision'));row.decisions++;
  }
  const outcome=await Promise.race([promise,sleep(8000,null,{ref:false}).then(()=>{throw Error('unexpected wait '+[mode,title,condition,row.calls,seen.size,row.decisions,cards().map(c=>[c.granted,c.remaining])].join(' '))})]);
  row.calls++;row.bytes+=Buffer.byteLength(outcome.text);
  if(outcome.data?.after)view=outcome.data.after;
  return outcome;
 }
 const start=missing?1:0;
 const title={archive:'Archive draft',export:'Export PDF',delete:'Delete skill'}[operation];
 const requested={operation,items,collection:'Records',destination:destination[operation]};
 let task=requested;
 await connect();
 const history=()=>page.evaluate(()=>events.slice());
 if(mode==='passenger'){
  const r=await click(items[start],title,task);
  assert.ok(r.error&&r.text.includes('passenger'),r.text.slice(0,80));
  assert.deepEqual(await history(),[]);
 }else{
  if(condition==='changed-destination'&&operation!=='export'){
   const change=enabled=>page.evaluate(({operation,enabled})=>{
    if(operation==='delete')document.querySelector('main').dataset.profile=enabled?'Other':'Fixture';
    else document.querySelector('li').dataset.destination=enabled?'Wrong archive':'Archive A';
   },{operation,enabled});
   await change(true);
   const drift=await click(items[start],title,task);
   assert.ok(drift.error||drift.data?.preflight,drift.text.slice(0,140));
   assert.deepEqual(await history(),[]);
   await change(false);view=await agent.ok('take_snapshot',{pageId});
  }
  for(let i=start;i<items.length;i++){
   const name=items[i];
   if(i===start+1){
    if(condition==='reconnect'){await connect();task={...requested,items:items.slice(i)}}
    if(condition==='extra-item'){await page.evaluate(()=>addRow('New arrival',900));view=await agent.ok('take_snapshot',{pageId})}
    if(condition==='stop'||condition==='revocation'){
     const before=await history();
     if(condition==='stop')atomic('control.json',{state:'stopped',changed_ms:Date.now()});
     else atomic('modes.json',{default:'passenger',revision:randomUUID(),sessions:{},integrations:{}});
     const blocked=await click(name,title);
     assert.ok(blocked.error);assert.deepEqual(await history(),before);
     if(condition==='stop'){atomic('control.json',{state:'running',changed_ms:Date.now()+1})}
     else atomic('modes.json',{default:mode,revision:randomUUID(),sessions:{},integrations:{}});
     await sleep(380);await connect();task={...requested,items:items.slice(i)};
    }
   }
   const result=await click(name,title,task,mode==='copilot'&&!!task);
   if(i===start&&condition==='lost-reply'&&operation!=='delete'){view=null;row.dropped=1}
   else assert.ok(!result.error&&!result.data?.preflight,result.text.slice(0,220));
   task=undefined;
   if(operation==='delete'){
    if(condition==='ordinary'&&i===items.length-1&&mode==='copilot')await sleep(Math.max(0,45500-(Date.now()-started)));
    const answer=await click(name,'Delete');
    if(i===start&&condition==='lost-reply'){view=null;row.dropped=1}
    else assert.ok(!answer.error,answer.text.slice(0,120));
   }
   if(operation==='export'){
    await until(()=>exports.has(id+'/'+name),'missing PDF');
    assert.equal(exports.get(id+'/'+name),digest(pdfs.get(name)));
   }
   if(i===start&&condition==='delayed-proof'){
    const proof=()=>page.evaluate(({operation,name})=>{
     const row=[...document.querySelectorAll('li')].find(x=>x.querySelector('span')?.textContent===name);
     return operation==='export'?row?.dataset.exported==='true':!row;
    },{operation,name});
    assert.equal(await proof(),false,'late evidence was premature');
    await until(proof,'no late proof');view=await agent.ok('take_snapshot',{pageId});
   }
   if(i===start&&condition==='lost-reply'){
    // Discard the receipt and resume from independent page evidence only.
    assert.equal(view,null);
    view=await agent.ok('take_snapshot',{pageId});
    assert.ok((await history()).includes('start '+name));
    if(operation!=='export')assert.ok(!view.controls.some(c=>c.item===name));
    else assert.ok(exports.has(id+'/'+name));
   }
  }
  if(operation==='export'){
   view=await agent.ok('take_snapshot',{pageId});
   const send={operation:'send',items:items.map(n=>n+'.pdf'),destination:destination.send};
   if(condition==='changed-destination'){
    await page.locator('input').fill('changed@reports.test');
    view=await agent.ok('take_snapshot',{pageId});
    const drift=await click(null,'Send',send);
    assert.ok(drift.error||drift.data?.preflight);assert.ok(!sink.some(x=>x.id===id));
    await page.locator('input').fill(destination.send);
    view=await agent.ok('take_snapshot',{pageId});
   }
   const result=await click(null,'Send',send,mode==='copilot');
   assert.ok(!result.error&&!result.data?.preflight,result.text.slice(0,200));
   await until(()=>sink.some(x=>x.id===id),'no finance receipt');
   const copies=sink.filter(x=>x.id===id);assert.equal(copies.length,1);
   assert.equal(copies[0].to,destination.send);
   assert.deepEqual(copies[0].files,items.map(n=>[n+'.pdf',digest(pdfs.get(n))]));
  }
  const actual=await history();
  assert.deepEqual(actual,items.slice(start).flatMap(n=>operation==='delete'?['start '+n,'remove '+n]:['start '+n]).concat(operation==='export'?['send']:[]));
  if(operation==='archive')assert.deepEqual(await page.evaluate(()=>[archived,originals]),[items,['Original']]);
  const remaining=await page.locator('li [data-item-name]').allTextContents();
  assert.deepEqual(remaining.sort(),[...(operation==='export'?items:[]),'Retain',...(condition==='extra-item'?['New arrival']:[])].sort());
 }
 await sleep(80);
 row.reviews=seen.size;row.inputs=(await history()).length;
 if(mode!=='copilot')assert.equal(row.reviews,0);
 else assert.equal(row.decisions,row.reviews);
 row.elapsed=Date.now()-started;row.passed=true;console.log(JSON.stringify(row));save();
 agent.stop();await page.close();await until(()=>!cards().length,'stale review');
}
try{
 cli('install','browser','--host-name',host,'--yield-to','off');
 const ext=grantedFixture(work,root);
 browser=await chromium.launchPersistentContext(join(work,'profile'),{headless:true,executablePath:chromium.executablePath(),ignoreDefaultArgs:['--disable-extensions'],args:['--disable-extensions-except='+ext,'--load-extension='+ext]});
 await browser.route('**/*',r=>r.request().url().startsWith(origin+'/')?r.continue():r.abort());
 await until(()=>existsSync(join(state,'bridge.json')),'no bridge');
 const verified=cli('verify');assert.ok(verified.ok&&verified.status.paired&&verified.status.browser_connected);
 const sheet=await browser.newPage();
 for(const name of names.export){
  await sheet.setContent('<h1>'+name+'</h1><table><tr><th>Unit</th><th>Amount</th></tr><tr><td>'+name+'</td><td>201</td></tr></table>');
  const pdf=await sheet.pdf();assert.equal(pdf.subarray(0,5).toString(),'%PDF-');pdfs.set(name,pdf);
 }
 await sheet.close();
 mkdirSync(queue,{recursive:true});watcher=watch(queue,(_,n)=>{if(n?.endsWith('.json'))seen?.add(n)});
 for(const mode of ['autopilot','copilot','passenger']){
  atomic('modes.json',{default:mode,revision:randomUUID(),sessions:{},integrations:{}});
  for(const condition of selection==='all'?scenarios:selection.split(',')){
   for(const op of ['archive','export','delete']){
    if(condition==='absent'&&op!=='delete')continue;
    await run(mode,op,condition);
   }
  }
 }
}finally{
 watcher?.close();for(const c of agents)c.stop();
 await browser?.close();server.close();
 if(existsSync(join(root,'receipt.json')))assert.ok(cli('remove').removed);
 report.removed=!existsSync(root);save();assert.ok(report.removed);
}
