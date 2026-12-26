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
const {DesktopVisual,CuaMotion}=await load('cua-pointer');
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
{
 const bindings=new WindowBindings();
 const tree={...window,snapshot_id:'before',elements:[button]};
 const image={...window,display_only:true};
 const request={...window,include_accessibility_tree:false};
 const resolve=()=>bindings.resolve('click',{element_token:button.element_token},window);
 bindings.remember(tree,window);
 const entry=[...bindings.windows.values()][0];
 bindings.remember(image,request);
 assert.equal(resolve().pid,window.pid);
 assert.equal([...bindings.windows.values()][0],entry);
 entry.at-=120001;
 bindings.remember(image,request);
 assert.throws(resolve,/expired/);
 bindings.remember(tree,window);
 bindings.remember({...image,invalidated_snapshot_ids:['before']},request);
 assert.throws(resolve,/expired/);
 bindings.remember(tree,window);
 bindings.remember({...image,snapshot_id:'replacement',elements:[]},window);
 assert.throws(resolve,/expired/);
}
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
const {permitted,driverCommand,publicTools,matchingWindows,vaultSection,selectVaultSection,renameVaultItem,ownerForm}=await load('driver');
const rename={pid:1,window_id:2,vault:'Sandbox',item:'Test entry',newTitle:'Updated entry'};
assert(permitted('vault_rename',rename));
for(const other of [{approved:true},{chat:'approve'},{item:'*'},{item:'a|b'},{item:'  name'},{newTitle:'Test entry'},{value:'test'},{x:1}])
 assert(!permitted('vault_rename',{...rename,...other}));
assert(classify('vault_rename',rename,'Cua').input);
for(const scenario of ['ok','locked','ambiguous','different','swapped','stopped','lost','stale','wrong vault','hidden','incomplete','unchanged label','unidentified']){
 let editing=false,title=rename.item,saves=0,reads=0,changes=0,finished=false;
 const local=async(name,args)=>{
  assert.equal(args.pid,1);assert.equal(args.window_id,2);
  if(name==='get_window_state'){
   reads++;
   assert.equal(args.include_screenshot,false);
   if(scenario==='stopped'&&changes)throw Error('stopped');
   const row=(i,role,label,parent_index,extra={})=>({element_index:i,role,label,parent_index,
    enabled:true,element_token:reads+':'+i,...extra});
   const elements=[row(1,'List','Vaults'),row(2,'ListItem',scenario==='wrong vault'?'Other':rename.vault,1,{selected:true}),
    row(3,'List','Items'),row(4,'ListItem',scenario==='swapped'&&changes?'Other':finished?title:rename.item,3,{selected:true,runtime_id:scenario==='unidentified'?undefined:scenario==='unchanged label'&&changes?[1,3]:[1,2]}),
    row(5,'Group',editing?'Edit item':'Item details'),row(6,'Button',editing?'Save':'Edit',5),
    editing?row(7,'Edit','Title',5,{is_password:scenario==='hidden',value:title}):row(7,'Text',title,5),
    row(8,'Edit','Password',5,{is_password:true,value:'SYNTHETIC_PRIVATE'})];
   if(scenario==='ambiguous')elements.push(row(9,'ListItem',rename.item,3));
   if(scenario==='locked')elements.push(row(10,'Button','Unlock'));
   return {pid:1,window_id:scenario==='different'?3:2,elements_complete:scenario!=='incomplete',elements};
  }
  if(name==='set_value'){
   assert(editing);assert.equal(args.element_token,reads+':7');assert.equal(args.value,rename.newTitle);
   assert.equal(args.delivery_mode,'background');changes++;if(scenario!=='stale')title=args.value;return {ok:true};
  }
  assert.equal(name,'run_steps');assert.equal(args.foreground_fallback,false);
  assert.deepEqual(args.steps,[{tool:'click',args:{element_token:reads+':6',delivery_mode:'background'}}]);
  if(editing){saves++;finished=true;editing=false;if(scenario==='lost')throw Error('lost')}
  else editing=true;
  return {ok:true,executed:1};
 };
 if(scenario==='ok')assert.deepEqual(await renameVaultItem(rename,local),{verified:true});
 else await assert.rejects(renameVaultItem(rename,local));
 assert.equal(saves,['ok','lost'].includes(scenario)?1:0,scenario);
 assert(changes<=1);
}
 for(const outcome of ['accept','decline','cancel','invalid','close','persist','extra','empty']){
 const sent=[],answers=[],form=ownerForm(m=>sent.push(m));
 const close=form.ask('Rename test item',x=>answers.push(x));
 const request=sent[0];assert.equal(request.method,'elicitation/create');
  assert.deepEqual(request.params.requestedSchema.properties.approve.enum,['once']);
  const result={action:['decline','cancel'].includes(outcome)?outcome:'accept',content:{approve:'once'}};
  if(outcome==='invalid')result.content.approve=true;
  if(outcome==='persist')result._meta={persist:'session'};
  if(outcome==='extra')result.content.extra=true;
  if(outcome==='empty')delete result.content;
 form.answer({jsonrpc:'2.0',id:'other',result});assert.equal(answers.length,0);
 if(outcome==='close')close();
 for(let i=0;i<2;i++)form.answer({jsonrpc:'2.0',id:request.id,result});
 assert.deepEqual(answers,outcome==='close'?[]:[outcome==='accept']);
 close();
}
// Exercise the real bidirectional adapter transport against an isolated peer.
// Nothing here can answer a real review or attach to a live vault.
{
 const {createServer}=await import('node:net');
 const formId=randomUUID().replaceAll('-','');
 const server=createServer(socket=>{
  let buffer='',waiting=false;
  socket.on('data',chunk=>{
   buffer+=chunk;
   if(!waiting){
    if(!buffer.endsWith('\n'))return;
    const request=JSON.parse(buffer);
    assert.equal(request.ownerForm,true);
    assert.equal(request.action,'vault_rename');
    assert.deepEqual(request.rename,[rename.vault,rename.item,rename.newTitle]);
    assert.equal(request.thread,process.env.T3CODE_THREAD_ID);
    waiting=true;buffer='';
    const pulse=JSON.stringify({reviewPending:true,formId,ownerForm:'Approve one selected title change?'})+'\n';
    socket.write(pulse+pulse);
   }else if(buffer.length>=33){
    assert.equal(buffer,formId+'N');
    socket.end('{"result":"owner_declined"}\n');
   }
  });
 });
 await new Promise(resolve=>server.listen('\\\\.\\pipe\\'+pipe,resolve));
 try{
  const messages=[];
  const form=ownerForm(m=>{
   messages.push(m);
   queueMicrotask(()=>form.answer({jsonrpc:'2.0',id:m.id,result:{action:'decline'}}));
  });
  await assert.rejects(begin('vault_rename',{...rename,hwnd:rename.window_id},'Cua',()=>{},
    undefined,'',randomUUID(),undefined,undefined,form.ask),/declin/i);
  assert.equal(messages.length,1);
 }finally{await new Promise(resolve=>server.close(resolve))}
}
const nav={pid:1,window_id:2,section:'favorites'};
assert(permitted('vault_navigate',nav));
assert(classify('vault_favorites').input);
for(const extra of [{section:'Reveal'},{x:100},{include_screenshot:true},{pid:0}])assert(!permitted('vault_navigate',{...nav,...extra}));
const sidebar={pid:1,window_id:2,elements_complete:true,elements:[{label:'Favorites',role:'TreeItem',is_password:false,selected:false,enabled:true,element_token:'only',value:'DO_NOT_RETURN'}]};
assert.deepEqual(vaultSection(sidebar,nav),{token:'only',selected:false});
for(const extra of [{pid:2},{window_id:3},{truncated:true},{elements:[...sidebar.elements,...sidebar.elements]},
 {elements:[{...sidebar.elements[0],is_password:true}]}])assert.equal(vaultSection({...sidebar,...extra},nav),undefined);
{
  for(const outcome of ['selected','current','locked','revoked','unverified']){
    let clicks=0,reads=0;
    const run=selectVaultSection(nav,async(name,args)=>{
      assert.equal(args.pid,nav.pid);
      assert.equal(args.window_id,nav.window_id);
      if(name==='get_window_state'){
        assert.equal(args.include_screenshot,false);
        assert.equal(args.query,'Favorites');
        reads++;
        if(outcome==='locked')return {...sidebar,elements:[]};
        return {...sidebar,elements:[{...sidebar.elements[0],selected:outcome==='current'||(clicks===1&&outcome==='selected')}]};
      }
      if(outcome==='revoked')throw Error('stopped');
      assert.equal(name,'run_steps');
      assert.equal(args.foreground_fallback,false);
      assert.deepEqual(args.steps,[{tool:'click',args:{element_token:'only',delivery_mode:'background'}}]);
      clicks++;
      return {ok:true,executed:1};
    });
    if(['selected','current'].includes(outcome))assert.equal(await run,'Favorites');
    else await assert.rejects(run,/stopped|unverified|uniquely verified/);
    assert.equal(clicks,['selected','unverified'].includes(outcome)?1:0);
    assert.equal(reads,clicks+1);
  }
}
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
assert.equal(classify('run_steps',{steps:[{tool:'hotkey',args:{keys:['Ctrl','V']}}]}).risk,'paste');
const motion=new CuaMotion();
const drag={scope:'desktop',capture_id:'frame',from_x:10,from_y:5,to_x:40,to_y:20};
motion.observe('get_desktop_state',{}, {capture_id:'frame',display:'primary',screen_width:200,screen_height:100,screenshot_width:100,screenshot_height:50});
assert.deepEqual(motion.checkPoints('run_steps',{steps:[{tool:'drag',args:drag}]}),[200,100,20,10,80,40]);
assert.throws(()=>motion.checkPoints('drag',{...drag,to_x:100}),/outside/);
assert.throws(()=>motion.checkPoints('drag',{...drag,capture_id:'old'}),/Fresh primary/);
assert.ok(motion.approach('drag',drag)([0,0]).params.steps.every(s=>s.tool==='move_cursor'));
assert.ok(permitted('run_steps',{steps:[step]}));
const [batch]=publicTools([{name:'run_steps',inputSchema:{properties:{steps:{}},required:['steps']}}]);
assert.deepEqual(batch.inputSchema.required,['steps']);
for(const patch of [{observe:{}},{steps:[step,step]},{foreground_fallback:true},{foreground_fallback:null},{steps:[{...step,args:{observe:{}}}]}])
  assert.ok(!permitted('run_steps',{...one,...patch}));
assert.equal(publicTools([{name:'run_script'}]).length,0);
const {handoff,handoffOperations}=await load('handoff');
const offerSource=readFileSync(new URL('../../src/mcp.rs',import.meta.url),'utf8');
const ops=offerSource.match(/"validForMs":120000,"operations":(\[[^\]]+\])/);
assert(ops);assert.deepEqual(JSON.parse(ops[1]),handoffOperations);
const session='tc-'+randomUUID().replaceAll('-','');
// A verified read immediately followed by a desktop request. The controller
// chooses the narrower scope before any image exists, never after a refusal.
{
  const {previewFor,windowImage}=await load('desk');
  const prior={pid:123,window_id:321,at:performance.now(),session,epoch:'epoch'};
  const args={session,max_image_dimension:720};
  assert(permitted('get_desktop_state',args));
  for(const extra of [{display:'other'},{windowAlternative:true},{window_id:321},{hwnd:321,pid:123}])
    assert(!permitted('get_desktop_state',{...args,...extra}));
  assert.equal(previewFor(prior,{}),undefined);
  assert.equal(previewFor(prior,args,prior.at+60001),undefined);
  assert.equal(previewFor({...prior,pid:0},args),undefined);
  const preview=previewFor(prior,args);
  assert.deepEqual(preview,{pid:123,window_id:321,session,max_image_dimension:720,
    include_accessibility_tree:false,include_screenshot:true,display_only:true});
  assert(handoff('get_window_state',preview)&&permitted('get_window_state',preview));
  const png={type:'image',data:'fixture',mimeType:'image/png'};
  const value={pid:123,window_id:321,display_only:true,display:'primary',capture_id:'stale',window_title:'PRIVATE'};
  const response={content:[{type:'text',text:'PRIVATE'},png],structuredContent:value};
  const image=windowImage(preview,response);
  assert.equal(image.structuredContent.scope,'window');
  assert.match(image.content[0].text,/Window-only/);
  assert.equal(image.content[1],png);
  assert.doesNotMatch(JSON.stringify(image),/capture_id|PRIVATE|primary/);
  const [tool]=publicTools([{name:'get_desktop_state',inputSchema:{properties:{}},description:'Primary',outputSchema:{type:'object',required:['display']}}]);
  const [original,alternative]=tool.outputSchema.anyOf;
  assert.deepEqual(original.required,['display']);
  assert.deepEqual(alternative.required.sort(),Object.keys(image.structuredContent).sort());
  assert.equal(alternative.properties.scope.const,image.structuredContent.scope);
  assert.deepEqual(windowImage(preview,{...response,structuredContent:{...value,window_id:'321'}}),image);
  for(const patch of [{pid:1},{window_id:2},{window_id:'0321'},{ok:false},{display_only:false}])
    assert.throws(()=>windowImage(preview,{...response,structuredContent:{...value,...patch}}));
  assert.throws(()=>windowImage(preview,{...response,content:[]}));
  const {createServer}=await import('node:net');
  const calls=[];
  let scope='window_only',target='ok';
  const server=createServer(socket=>{
    let data='';
    socket.on('data',chunk=>{
      data+=chunk;
      if(!data.endsWith('\n'))return;
      const q=JSON.parse(data);calls.push(q);
      const result=q.op!=='enter'?'ok':q.action==='get_desktop_state'?scope:target;
      socket.end(JSON.stringify({...gate,result,generation:'test',authorizationEpoch:'epoch'})+'\n');
    });
  });
  await new Promise(resolve=>server.listen('\\\\.\\pipe\\'+pipe,resolve));
  try{
    const start=previous=>begin('get_desktop_state',args,'Cua',err=>{throw err},
      undefined,'',randomUUID(),undefined,undefined,undefined,previous);
    const narrow=await start(prior);
    assert.deepEqual(narrow.preview,preview);
    assert.equal(calls[0].windowAlternative,true);
    assert.deepEqual(calls.map(c=>c.action),['get_desktop_state','get_window_state']);
    assert.equal(calls[1].pid,123);assert.equal(calls[1].hwnd,321);
    assert(calls.every(c=>c.transfer===session&&c.observe&&!c.input));
    await narrow.verify();
    prior.at-=60001;
    await assert.rejects(narrow.verify(),/expired/);
    prior.at=performance.now();
    await narrow.end(false);
    calls.length=0;
    await assert.rejects(start({...prior,epoch:'old'}),/expired/);
    assert.equal(calls.length,1);
    target='blocked_target';
    await assert.rejects(start(prior),/blocked_target/);
    assert.equal(calls.length,3);
    for(scope of ['stopped','withdrawn','sensitive_desktop','permission_revoked']){
      calls.length=0;
      await assert.rejects(start(prior));
      assert.equal(calls.length,1);
    }
    scope='ok';calls.length=0;
    const full=await start(prior);
    assert.equal(full.preview,undefined);assert.equal(calls.length,1);
    await full.end(true);
  }finally{await new Promise(resolve=>server.close(resolve))}
}
assert.ok(handoff('list_windows',{session}));
assert.throws(()=>handoff('bring_to_front',{session}),/focusWindow/);
assert.throws(()=>handoff('list_windows',{session,observe_title:'other'}));
assert.throws(()=>handoff('list_windows',{session,observe_window_id:7}));
assert(handoff('clipboard_write',{session,text:'fixture'}));
assert(!permitted('clipboard_write',{session}));
assert.throws(()=>handoff('clipboard_read',{session}));
assert.throws(()=>handoff('vault_navigate',{session,...nav}));
assert.throws(()=>handoff('vault_rename',{session,...rename}));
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
