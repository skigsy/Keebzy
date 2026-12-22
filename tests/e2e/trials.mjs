// Synthetic loopback-only MCP trials. Output contains timings and checks, never UI data.
import { guardFixture } from './fixture-lifetime.mjs';
import {editorAssets,editorTrial} from './editors.mjs';
import {grantedFixture} from './fixture-extension.mjs';
import assert from 'node:assert/strict';
import {spawn,spawnSync} from 'node:child_process';
import {createRequire} from 'node:module';
import {createServer} from 'node:http';
import {createInterface} from 'node:readline';
import {randomBytes,createHash} from 'node:crypto';
import {existsSync,readFileSync,mkdirSync,readdirSync,writeFileSync} from 'node:fs';
import {join,resolve} from 'node:path';
import {fileURLToPath} from 'node:url';
import {once} from 'node:events';
import {setTimeout as sleep} from 'node:timers/promises';

const [binary,folder,variant='single',rounds='3']=process.argv.slice(2);
assert.ok(binary&&folder&&['single','verified'].includes(variant));
assert.ok(Number.isInteger(+rounds)&&+rounds>0&&+rounds<=30);
const exe=resolve(binary),work=resolve(folder),root=join(work,'install');
mkdirSync(work,{recursive:true});
await guardFixture(work);
assert.deepEqual(readdirSync(work),[]);
const {chromium}=createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE||'playwright');
const host='keebzy_trials_'+randomBytes(6).toString('hex');
const env={...process.env,LOCALAPPDATA:join(work,'local'),KEEBZY_TEST_DESKTOP_MODE:'lease'};
mkdirSync(env.LOCALAPPDATA);
delete env.T3CODE_THREAD_ID;
delete env.KEEBZY_CLIENT;
const run=(app,args)=>spawnSync(app,args,{encoding:'utf8',windowsHide:true,env});
function cli(...args){
  const r=run(exe,[...args,'--root',root,'--json']);
  assert.equal(r.status,0,r.stderr);
  return JSON.parse(r.stdout);
}
const editor=process.argv[6]?await editorAssets(resolve(process.argv[6])):null;
const server=createServer((req,res)=>{
  if(editor)return editor(req,res);
  res.writeHead(200,{'Content-Type':'text/html; charset=utf-8'});
  res.end(`<!doctype html><title>Fixture</title>
  <input aria-label="A1" id="a"><input aria-label="B1" id="b">
  <button id="sum">Compute</button><output id="out"></output>
  <button id="start">Start</button><div id="box"></div>
  <script>
    window.writes=0;
    sum.onclick=()=>{writes++;out.textContent='Total '+(Number(a.value)+Number(b.value))};
    start.onclick=()=>{writes++;start.disabled=true;
      setTimeout(()=>{box.innerHTML='<button disabled>Ready later</button>'},110);
      setTimeout(()=>{box.innerHTML='<button id="complete">Ready</button>';
        complete.onclick=()=>{writes++;box.innerHTML='<dialog open><button id="ok">Close</button></dialog>';
          ok.onclick=()=>{writes++;box.textContent='Complete'}};
      },520)
    }
  </script>`);
});
server.listen(0,'127.0.0.1');await once(server,'listening');
const site='http://127.0.0.1:'+server.address().port;
let context,fixture,proc,id=0,metric;
const rows=[],inflight=new Map();
function rpc(method,params){
  return new Promise((resolve,reject)=>{
    const key=++id;
    const timer=setTimeout(()=>reject(Error('timeout '+method)),20000);
    inflight.set(key,r=>{clearTimeout(timer);resolve(r)});
    proc.stdin.write(JSON.stringify({jsonrpc:'2.0',id:key,method,params})+'\n');
  });
}
async function tool(name,args={},lane='a'){
  const started=performance.now();
  const r=await rpc('tools/call',{name,arguments:args,_meta:{'keebzy.dev/session':lane}});
  if(metric){metric.calls++;metric.mcpMs+=performance.now()-started;metric.bytes+=Buffer.byteLength(JSON.stringify(r));}
  if(!r.result||r.result.isError)throw Error(name+' '+String(r.result?.content?.[0]?.text||'failed').slice(0,100));
  return JSON.parse(r.result.content[0].text);
}
async function trial(name,run){
  const start=performance.now();
  metric={name,calls:0,mcpMs:0,bytes:0,ok:false};
  try{await run();metric.ok=true;}
  finally{metric.elapsedMs=performance.now()-start;rows.push(metric);console.log(JSON.stringify(metric));metric=null}
}
async function open(name,lane='a'){
  const url=site+'/'+name;
  const result=await tool('new_page',{url},lane);
  const tab=context.pages().find(p=>p.url()===url);assert.ok(tab);
  return {tab,pageId:result.pageId,controls:result.after.controls};
}
const pick=(controls,name)=>{const matches=controls.filter(c=>c.name===name);assert.equal(matches.length,1,name);return matches[0]};
const target=join(work,'WindowFixture.exe');
try{
  const build=run(join(process.env.SystemRoot,'Microsoft.NET/Framework64/v4.0.30319/csc.exe'),
    ['/nologo','/target:winexe','/out:'+target,fileURLToPath(new URL('WindowFixture.cs',import.meta.url))]);
  assert.equal(build.status,0,build.stdout);
  cli('install','both','--host-name',host);
  const ext=grantedFixture(work,root);
  context=await chromium.launchPersistentContext(join(work,'chromium'),{
    headless:true,executablePath:chromium.executablePath(),ignoreDefaultArgs:['--disable-extensions'],
    args:['--disable-extensions-except='+ext,'--load-extension='+ext]});
  if(editor)await context.route('**/*', r=>r.request().url().startsWith(site+'/')?r.continue():r.abort());
  for(let i=0;i<150&&!existsSync(join(root,'state/bridge.json'));i++)await sleep(100);
  assert.ok(cli('verify').ok);
  proc=spawn(join(root,'keebzy.exe'),['mcp','--client','Trial'],{env,windowsHide:true});
  createInterface({input:proc.stdout}).on('line',line=>{const r=JSON.parse(line);inflight.get(r.id)?.(r);inflight.delete(r.id)});
  await rpc('initialize',{protocolVersion:'2025-06-18',capabilities:{},clientInfo:{name:'Trial',version:'1'}});
  await tool('list_pages');
  const tools=(await rpc('tools/list',{})).result.tools.map(t=>t.name);
  if(variant==='verified')assert.ok(tools.includes('run_verified'));
  for(let n=1;n<=+rounds;n++){
    if(editor){await editorTrial({open,tool,pick,trial,n});continue;}
    const sheet=await open('sheet'+n);
    await trial('grid',async()=>{
      const uid=k=>pick(sheet.controls,k).uid;
      const x=await tool('fill_form',{pageId:sheet.pageId,fields:[{uid:uid('A1'),value:String(n)},{uid:uid('B1'),value:'17'}],submit:uid('Compute')});
      assert.match(x.after.text,new RegExp('Total '+(n+17)));
      assert.equal(await sheet.tab.locator('#out').textContent(),'Total '+(n+17));assert.equal(await sheet.tab.evaluate(()=>writes),1);
    });
    const dyn=await open('dynamic'+n);
    await trial('delayed-dialog',async()=>{
      const pageId=dyn.pageId;
      if(variant==='verified'){
        const r=await tool('run_verified',{pageId,first:pick(dyn.controls,'Start').uid,steps:[{action:'click',name:'Start',expect:'Ready'},{action:'click',name:'Ready',expect:'Close'},{action:'click',name:'Close',expectText:'Complete'}]});
        assert.equal(r.completed,3);assert.equal(r.ok,true);
      }else{
        let controls=dyn.controls;
        for(const name of ['Start','Ready','Close']){
          for(let j=0;j<12&&!controls.some(c=>c.name===name);j++){
            await sleep(80);controls=(await tool('take_snapshot',{pageId})).controls;
          }
          controls=(await tool('click',{pageId,uid:pick(controls,name).uid})).after.controls;
        }
      }
      assert.equal(await dyn.tab.locator('#box').textContent(),'Complete');assert.equal(await dyn.tab.evaluate(()=>writes),3);
    });
    const peer=await open('peer'+n,'b');
    await trial('parallel',async()=>{await Promise.all([[sheet,'a'],[peer,'b']].map(async([p,lane])=>{
      const r=await tool('take_snapshot',{pageId:p.pageId},lane);
      await tool('fill',{pageId:p.pageId,uid:pick(r.controls,'A1').uid,value:lane+n},lane);
      assert.equal(await p.tab.locator('#a').inputValue(),lane+n);
    }))});
    for(const p of [sheet,dyn,peer])await tool('close_page',{pageId:p.pageId},p===peer?'b':'a');
  }
  if(!editor){
  fixture=spawn(target,[],{cwd:work,stdio:'ignore'});
  for(let i=0;i<80&&!existsSync(join(work,'ready'));i++)await sleep(100);
  let {window}= (await tool('list_windows')).windows.find(w=>w.pid===fixture.pid);
  for(let n=1;n<=+rounds;n++){
    await trial('native-form',async()=>{
      const obs=await tool('get_window_state',{window});
      const element=k=>pick(obs.elements,k).element;
      await tool('desktop_fill',{window,fields:[{element:element('Public'),value:'row'+n},{element:element('Notes'),value:'fixture'}],invoke:element('Increment')});
      assert.equal(readFileSync(join(work,'fields'),'utf8'),'row'+n+'|fixture');
      assert.equal(Number(readFileSync(join(work,'count'),'utf8')),n);
    });
    await trial('native-chain',async()=>{
      const obs=await tool('get_window_state',{window});
      const first=pick(obs.elements,'Start').element;
      if(variant==='verified'){
        const r=await tool('run_verified',{window,first,steps:[
          {action:'click',name:'Start',expect:'Ready'},
          {action:'click',name:'Ready',expectText:'Start'}]});
        assert.deepEqual([r.completed,r.uncertain],[2,false]);
      }else{
        const next=await tool('desktop_action',{window,action:'invoke',element:first});
        const last=await tool('desktop_action',{window,action:'invoke',element:pick(next.after.elements,'Ready').element});
        assert.ok(pick(last.after.elements,'Start'));
      }
      assert.equal(Number(readFileSync(join(work,'transitions'),'utf8')),n*2);
    });
    await trial('cross-app',async()=>{
      await tool('list_pages');
      const grid=await open('cross'+n);
      const r=await tool('fill_form',{pageId:grid.pageId,fields:[
        {uid:pick(grid.controls,'A1').uid,value:String(n)},
        {uid:pick(grid.controls,'B1').uid,value:'29'}],submit:pick(grid.controls,'Compute').uid});
      const answer=r.after.text.match(/Total (\d+)/)[1];
      assert.equal(await grid.tab.locator('#out').textContent(),'Total '+(n+29));
      assert.equal(await grid.tab.evaluate(()=>writes),1);
      await tool('close_page',{pageId:grid.pageId});
      window=(await tool('list_windows')).windows.find(w=>w.pid===fixture.pid).window;
      const obs=await tool('get_window_state',{window});
      const result=await tool('desktop_action',{window,element:pick(obs.elements,'Notes').element,action:'set_value',value:answer});
      assert.equal(pick(result.after.elements,'Notes').value,String(n+29));
      assert.equal(readFileSync(join(work,'note'),'utf8'),String(n+29));
    });
  }
  }
}finally{
  server.close();
  if(fixture?.exitCode===null)fixture.kill();
  if(proc?.exitCode===null){const exited=once(proc,'exit');proc.stdin.end();await exited;}
  await context?.close();
  const result={variant,sha256:createHash('sha256').update(readFileSync(exe)).digest('hex'),rows,removed:false};
  try{
    if(existsSync(join(root,'receipt.json')))assert.ok(cli('remove').removed);
    result.removed=!existsSync(root);
    assert.ok(result.removed);
  }finally{writeFileSync(join(work,'metrics.json'),JSON.stringify(result,null,2));}
}
