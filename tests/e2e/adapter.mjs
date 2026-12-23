// Isolated contract checks using an actual Windows pipe and a read-only test server.
import assert from 'node:assert/strict';
import {join} from 'node:path';
import {mkdirSync,copyFileSync,writeFileSync,readFileSync} from 'node:fs';
import {randomUUID,createHash} from 'node:crypto';
import {pathToFileURL} from 'node:url';
import {spawn} from 'node:child_process';
import {once} from 'node:events';

const [root,js,catalog]=process.argv.slice(2);
const sources=JSON.parse(readFileSync(catalog));
sources.sources.push({id:'test-node',name:'Adapter',accent:'#6070ff',
  match:{kind:'image',image:process.execPath,client:'uuid'}});
writeFileSync(join(root,'sources.json'),JSON.stringify(sources));
const hash=file=>createHash('sha256').update(readFileSync(file)).digest('hex');
const pins={'sources.json':hash(join(root,'sources.json'))};
for(const name of ['driver','desk','verified','cua-pointer','route','profile','handoff']){
  const filename=name+'.mjs',file=join(root,filename);
  copyFileSync(join(js,filename),file);
  pins[filename]=hash(file);
}
for(const name of ['T3PresenceOverlay.exe','T3CuaDesktop.exe']){
  const file=join(root,name);
  writeFileSync(file,'fixture');
  pins[name]=hash(file);
}
const pipe='T3Presence-'+randomUUID().replaceAll('-','');
mkdirSync(join(root,'desk'));
writeFileSync(join(root,'desk','pipe'),pipe);
const config=join(root,'fixture.json');
const profile={controller:root,state:root,driver:join(root,'never-run.exe'),version:'0.73.7',pins};
const save=patch=>writeFileSync(config,JSON.stringify({...profile,...patch}));
save({});
process.env.KEEBZY_CUA_PROFILE=config;
process.env.T3CODE_THREAD_ID=randomUUID();
const load=name=>import(pathToFileURL(join(root,name+'.mjs')));
// A cold connection may prepare an idle renderer only after an attributed
// controller gate. No frame or input commands are part of this optimization.
const {DesktopVisual}=await load('cua-pointer');
const visual=new DesktopVisual(root);
let launches=0;
visual.startRenderer=()=>{launches++;visual.child={exitCode:0}};
for(const gate of [{result:'stopped'},{result:'ok',mode:'autopilot',scopedPause:true},
    {result:'ok',mode:'passenger'},{result:'ok',mode:'copilot'}])visual.warm(gate);
assert.equal(launches,0);
const gate={result:'ok',mode:'copilot',modeKey:'client:fixture',modeIntegration:'fixture-node',scopedPause:false};
for(const patch of [{mode:'passenger'},{scopedPause:true},{result:'stopped'},{busy:true}])visual.warm({...gate,...patch});
assert.equal(launches,0);
visual.warm(gate);
assert.equal(launches,1);
assert.ok(visual.until>Date.now()&&visual.until<=Date.now()+2000);
visual.warm(gate);
assert.equal(launches,1);
visual.stop();
assert.equal(visual.child,null);
const {readProfile}=await load('profile');
for(const change of [{trial:true},{version:'0.82.1'},{controller:js},
    ...Object.keys(pins).map(k=>({pins:{...pins,[k]:'0'.repeat(64)}}))]){
  save(change);
  assert.throws(()=>readProfile(config));
}
save({});
const {classify,bindThread,begin,taskScope,dispatch,WindowBindings,check}=await load('desk');
// Keep the existing five-column layout readable and writable across rollback.
{
  const {DatabaseSync}=await import('node:sqlite');
  const {recordFailure,driverFailure}=await load('desk');
  const db=new DatabaseSync(':memory:');
  db.exec('CREATE TABLE desktop_calls(id TEXT PRIMARY KEY,started TEXT,thread TEXT,tool TEXT,outcome TEXT)');
  const add=db.prepare("INSERT INTO desktop_calls VALUES(?,datetime('now'),NULL,'list_windows','failed')");
  add.run('prior');
  const secret='PRIVATE_WINDOW https://private.invalid';
  assert.equal(driverFailure({result:{structuredContent:{ok:true},content:[{text:secret}]}}),null);
  let n=0;
  for(const [message,expected] of [
    [driverFailure({result:{structuredContent:{ok:false,error:{code:'target_changed',message:secret}}}}),'target_changed'],
    [driverFailure({result:{isError:true,content:[{text:'background_unavailable: '+secret}]}}),'delivery'],
    [driverFailure({error:{code:-32600,message:secret}}),'other'],
    ['Keebzy sensitive_desktop. '+secret,'privacy'],['Keebzy target_changed. '+secret,'target_changed'],
    ['Keebzy stopped. '+secret,'stopped'],['Keebzy approval_dismissed. '+secret,'approval'],
    ['Keebzy input_busy. '+secret,'busy'],['Keebzy unattributed_source. '+secret,'access'],
    ['background_unavailable','delivery'],['request_cancelled','cancelled'],
    [secret+' sensitive_desktop','other'],['Keebzy sensitive_desktop_extra. '+secret,'other'],[null,'other']
  ]){
    const id=String(++n);add.run(id);
    recordFailure(db,id,message);
    const row=db.prepare('SELECT * FROM desktop_failures WHERE call_id=?').get(id);
    assert.deepEqual({...row},{call_id:id,category:expected});
  }
  add.run('older-writer');
  assert.equal(db.prepare('SELECT count(*) n FROM desktop_failures').get().n,n);
  db.exec("DELETE FROM desktop_calls WHERE id='1'");
  assert.equal(db.prepare('SELECT count(*) n FROM desktop_failures').get().n,n-1);
  db.close();
}
assert.throws(()=>check({result:'sensitive_desktop'}),error=>{
  assert.match(error.message,/sensitive_desktop.*protected or unidentified window.*Do not retry or change drivers/);
  assert.doesNotMatch(error.message,/1Password/i);
  return true;
});
const window={window_id:1,pid:8,session:'verified',tree_format:'elements'};
const button={role:'Button',element_index:2,label:'Send',frame:{x:30,y:40,width:40,height:22},enabled:true,element_token:'control'};
const recipient={role:'Edit',element_index:1,label:'To',value:'one',element_token:'address'};
const bind=(fields={},entry={},request={},args={},name='click')=>{
 const bindings=new WindowBindings(),observed={...window,...request};
 bindings.remember({...observed,snapshot_id:'fixture',elements_complete:true,window_title:'Compose',
   elements:[recipient,{...button,...entry}],...fields},observed);
 return bindings.resolve(name,{element_token:entry.element_token??button.element_token,delivery_mode:'background',...args},observed);
};
const target=bind(),scope=taskScope('one',target);
assert.match(scope,/^[a-f0-9]{32}$/);
assert.equal(taskScope('one',bind({snapshot_id:'fresh'},{element_token:'new'})),scope);
for(const run of [null,undefined,'',123])assert.equal(taskScope(run,target),undefined);
assert.notEqual(taskScope('two',target),scope);
for(const other of [bind({window_title:'Changed'}),bind({elements:[{...recipient,value:'two'},button]}),
  bind({},{element_index:3}),bind({},{frame:{...button.frame,x:66}}),bind({},{},{session:'second'}),
  bind({},{},{pid:9}),bind({},{},{window_id:2}),bind({},{},{},{},'double_click')])
 assert.notEqual(taskScope('one',other),scope);
for(const unsafe of [bind({truncated:true}),bind({elements_complete:false}),bind({},{},{query:'Send'}),
  bind({},{},{},{x:3}),bind({},{role:'Text'}),bind({},{frame:null}),
  bind({elements:[button,{...button,element_index:3,label:' SEND ',element_token:'other'}]})]){
 assert.equal(unsafe.risk,'possible_submit');
 assert.equal(taskScope('one',unsafe),undefined);
}
assert.throws(()=>bind({elements:[button,{...button,label:'Other'}]}),/Ambiguous/);
save({version:'0.82.1'});
assert.equal((await dispatch({op:'enter'})).result,'stale_adapter');
save({});
const {permitted,driverCommand,publicTools,matchingWindows}=await load('driver');
{
  const a={pid:7,window_id:4,title:'Report'},b={...a,window_id:5};
  const windows=[a,b,{...a,pid:8,window_id:6},{...a,title:'Other',window_id:9}];
  assert.deepEqual(matchingWindows(windows,'Report',7),[a,b]);
  assert.deepEqual(matchingWindows(windows,'Report',7,5),[b]);
  assert.deepEqual(matchingWindows(windows,'Report',8,5),[]);
  assert.deepEqual(matchingWindows(windows,'Report',7,9),[]);
  assert.throws(()=>matchingWindows(windows,'Report',undefined,4));
}
assert.throws(()=>driverCommand({...profile,version:'0.82.1'}),/Unqualified/);
assert.throws(()=>bindThread(randomUUID()),/mismatch/);
bindThread(process.env.T3CODE_THREAD_ID);
for(const name of ['set_value','bring_to_front','clipboard_write'])assert.ok(classify(name).input);
for(const [args,risk] of [[{text:'dummy'},'clipboard_text'],[{image_path:'image'},'clipboard'],[{file_path:'file'},'clipboard']]){
  assert.ok(permitted('clipboard_write',args));
  assert.equal(classify('clipboard_write',args,'Cua').risk,risk);
}
assert.equal(classify('hotkey',{keys:['Ctrl','V']}).risk,'paste');
assert.equal(classify('clipboard_read').risk,'clipboard');
assert.ok(!permitted('clipboard_write',{text:'dummy',file_path:'file'}));
assert.ok(!permitted('get_window_state',{pid:1,window_id:2,capture_mode:'x'}));
const step={tool:'click',args:{delivery_mode:'background'}};
const one={steps:[step],foreground_fallback:false};
assert.ok(permitted('run_steps',one));
for(const patch of [{observe:{}},{steps:[step,step]},{foreground_fallback:true},{steps:[{...step,args:{observe:{}}}]}])
  assert.ok(!permitted('run_steps',{...one,...patch}));
assert.equal(publicTools([{name:'run_script'}]).length,0);
const {handoff}=await load('handoff');
const session='tc-'+randomUUID().replaceAll('-','');
assert.ok(handoff('list_windows',{session}));
assert.throws(()=>handoff('list_windows',{session,observe_title:'other'}));
assert.throws(()=>handoff('list_windows',{session,observe_window_id:7}));
assert.throws(()=>handoff('clipboard_write',{session}));
assert.throws(()=>handoff('run_verified',{session}));
assert.throws(()=>handoff('click',{session:'tc-'}));
const proc=spawn(join(root,'checks.exe'),[pipe],{windowsHide:true,stdio:['ignore','pipe','inherit']});
const exit=once(proc,'exit');
try{
  const {createInterface}=await import('node:readline');
  const lines=createInterface({input:proc.stdout})[Symbol.asyncIterator]();
  async function ready(){assert.equal((await lines.next()).value,'ready')}
  await ready();
  const start=()=>begin('list_windows',{},'Cua',err=>{throw err});
  const lease=await start();
  assert.equal(lease.options.source,'test-node');
  await ready();await lease.verify();
  await ready();await lease.end(true);
  await ready();
  const interrupted=await start();
  await ready();await assert.rejects(interrupted.verify(),/stopped/);
  await ready();await interrupted.end(false);
  assert.equal((await exit)[0],0);
  console.log('Adapter checks passed including catalog, tool restrictions, thread withdrawal, enrollment and Stop.');
}finally{if(proc.exitCode===null)proc.kill()}
