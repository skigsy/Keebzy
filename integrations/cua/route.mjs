// Transparent newline JSON-RPC transport. Only the tool kind, origin, and optional target identity go to the desk.
import {handoff} from './handoff.mjs';
import {renameTool,renameVaultItem,ownerForm,vaultTool,selectVaultSection,driverCommand,permitted,publicTools,matchingWindows} from './driver.mjs';
import {desktopTool,valid,executeVerified,signature,view,readWindow,windowState,protectedLabel} from './verified.mjs';
import {DatabaseSync} from 'node:sqlite';
import {spawn} from 'node:child_process';
import {randomUUID} from 'node:crypto';
import {CuaMotion,DesktopVisual,chromeNotice} from './cua-pointer.mjs';
import {createInterface} from 'node:readline';
import {profile} from './profile.mjs';
import path from 'node:path';
import {driverFailure,recordFailure,dispatch,currentTurn,taskScope,installed,bindThread,threadField,begin,windowImage,pause as pauseDesk,resume as resumeDesk,WorkInterval,WindowBindings,unpackStep} from './desk.mjs';
const pauseTool={name:'pause_control',description:'Pause this thread\'s desktop and Chrome control in Keebzy when the owner asks in chat to pause or stop. Pass all:true only when the owner asks to pause or stop everyone. Sets the same hold as the Keebzy desk Pause button.',inputSchema:{type:'object',properties:{all:{type:'boolean'},t3ThreadId:threadField},additionalProperties:false}};
const resumeTool={name:'resume_control',description:'Clear an active Keebzy Pause/Stop/Esc hold ONLY when the owner explicitly directs you in a new chat message to resume or take back control. Never call on your own in the same turn as a Pause or Stop. Follow with a fresh list_windows before acting.',inputSchema:{type:'object',properties:{t3ThreadId:threadField},additionalProperties:false}};
let audit;
function record(c,outcome,reason){
 if(route!=='Cua')return;
 if(!audit){
  audit=new DatabaseSync(path.join(profile.state,'desktop-audit.sqlite'),{timeout:3000});
  audit.exec('PRAGMA journal_mode=WAL; CREATE TABLE IF NOT EXISTS desktop_calls(id TEXT PRIMARY KEY,started TEXT,thread TEXT,tool TEXT,outcome TEXT)');
 }
 if(!c.auditId){
  c.auditId=randomUUID();
  audit.prepare("INSERT INTO desktop_calls VALUES(?,datetime('now'),?,?,?)").run(c.auditId,process.env.T3CODE_THREAD_ID??null,/^[a-z_]{1,64}$/.test(c.name)?c.name:'unknown',outcome);
 }else if(c.auditId)audit.prepare("UPDATE desktop_calls SET outcome=? WHERE id=?").run(outcome,c.auditId);
 if(outcome==='failed'||outcome==='refused'){
  // Supplemental diagnostics must never change delivery or cancellation.
  try{recordFailure(audit,c.auditId,reason)}catch{}
 }
}
const root=profile?.controller;
if(process.argv[2]!=='Cua')throw Error('Select Cua explicitly');
const route='Cua';
if(!profile||!installed)throw Error('An enrolled owner controller is required.');
const args=driverCommand(profile);
const child=spawn(args[0],args.slice(1),{stdio:['pipe','pipe','inherit'],windowsHide:true});
const outstanding=new Map();
let plan,witness,generation,lastWindow;
const observations=new Map(),listedWindows=new Map();
const wire=new Map(),active=new Map();
function invalidate(){lastWindow=witness=undefined;bindings.clear();motion.clear();observations.clear();listedWindows.clear();generation=undefined;}
function releaseId(id){
 if(!wire.has(id))return;
 const original=wire.get(id);wire.delete(id);active.delete(original);return original;
}
function toAgent(msg){
 if(plan?.pending&&msg.id===plan.pending.id&&!msg.method){
  const {resolve,reject}=plan.pending;
  plan.pending=null;
  if(msg.error||msg.result?.isError)reject(Error(msg.error?.message||msg.result?.content?.[0]?.text||'Driver refused action.'));
  else resolve(msg.result?.structuredContent);
  return;
 }
 if(msg.id!=null){const id=releaseId(msg.id);if(id===undefined)return;msg.id=id;}
 process.stdout.write(JSON.stringify(msg)+'\n');
}
const toDriver=msg=>child.stdin.write(JSON.stringify(msg)+'\n');

const bindings=new WindowBindings();
const motion=new CuaMotion();
const visual=new DesktopVisual(root,profile.recovery);
const suppressed=new Set(),internal=new Map();
// Cua can draw an independent cursor for UIA typing. Explicit user toggles
// win. Otherwise use its supported per-session switch, never the OS cursor.
// Child requests have new RPC IDs but keep the caller's MCP context.
function driverCall(id,name,args,meta){
 return {jsonrpc:'2.0',id,method:'tools/call',params:{name,arguments:args,_meta:meta}};
}
// Do not forward native trees, values, image data or raw errors to the client.
async function navigateVault(c,id){
 const local=async(name,args)=>{
  await c.lease.verify();
  if(c.cancelled||!outstanding.has(id))throw Error('Control interrupted.');
  const key=randomUUID();
  return new Promise((resolve,reject)=>{
   const timer=setTimeout(()=>{void cancel(id,'Vault operation timed out. Never replay.');},6000);
   c.movement=key;
   internal.set(key,r=>{
    clearTimeout(timer);c.movement=null;c.drain?.();
    if(c.cancelled||r?.isError||!r?.structuredContent)reject(Error('Vault operation unavailable. Never replay.'));
    else resolve(r.structuredContent);
   });
   toDriver(driverCall(key,name,args,c.meta));
  });
 };
 let message;
 if(c.name==='vault_rename'){
  await renameVaultItem(c.args,local);
  message='Verified the selected item title change.';
 }else message='Verified sidebar selection: '+await selectVaultSection(c.args,local);
 await c.lease.verify();
 if(!c.cancelled)await response({jsonrpc:'2.0',id,result:{content:[{type:'text',text:message}]}});
}
async function travel(c,params){
 const id=randomUUID();
 const result=await new Promise(resolve=>{
  const timer=setTimeout(()=>{toDriver({jsonrpc:'2.0',method:'notifications/cancelled',params:{requestId:id}});internal.delete(id);resolve()},8000);
  if(c.cancelled){clearTimeout(timer);resolve();return}
  c.movement=id;
  internal.set(id,value=>{clearTimeout(timer);c.movement=null;c.drain?.();resolve(value)});
  toDriver(driverCall(id,'run_steps',params,c.meta));
 });
 const state=result?.structuredContent;
 if(result?.isError||!state?.ok||state.executed!==params.steps.length)
  throw Error('Pointer movement incomplete. Original action withheld. Reobserve.'+(result?.content?.find?.(v=>v.type==='text')?.text?.trim()?' ('+result.content.find(v=>v.type==='text').text.trim().slice(0,200)+')':''));
}
async function singleCursor(params,meta){
 const key=params.session||'*';
 if(motion.manual(params)||suppressed.has(key))return;
 const id=randomUUID();
 const args=params.session?{session:params.session,enabled:false}:{enabled:false};
 const ok=await new Promise(resolve=>{
  const timer=setTimeout(()=>{internal.delete(id);resolve(false)},1500);
  internal.set(id,result=>{clearTimeout(timer);resolve(!result?.isError&&(result?.structuredContent?.enabled===false||/\bdisabled\b/i.test(result?.content?.[0]?.text||'')))});
  toDriver(driverCall(id,'set_agent_cursor_enabled',args,meta));
 });
 if(ok){
  if(suppressed.size>=32)suppressed.delete(suppressed.values().next().value);
  suppressed.add(key);
 }
}
const activity=new WorkInterval(route,{
 onWait:()=>visual.wait(),onClear:()=>visual.stop(),
 onEnd:()=>{lastWindow=undefined;visual.stop();bindings.clear();motion.clear();suppressed.clear()}
});
setInterval(()=>void activity.tick(),1000).unref();
const error=(id,reason)=>toAgent({jsonrpc:'2.0',id,result:{isError:true,content:[{type:'text',text:reason}]}});
async function cancel(id,message){
 const c=outstanding.get(id);
 if(!c||c.cancelled)return;
 c.cancelled=true;
 invalidate();
 try{record(c,'failed',message)}catch{}
 c.pointer?.stop();
 activity.clear();
 const requestId=c.movement||(c.sent&&!c.returned?id:null);
 if(requestId!=null&&child.exitCode===null&&child.signalCode===null){
  // A cancellation notification is not proof the desktop stopped. Retain
  // both the transport slot and desk seat until completion or process exit.
  const drained=new Promise(resolve=>{c.drain=resolve});
  toDriver({jsonrpc:'2.0',method:'notifications/cancelled',params:{requestId,reason:'Owner withdrew control'}});
  const timer=setTimeout(()=>child.kill(),1200);
  await drained;
  clearTimeout(timer);
 }
 if(c.deskId)await dispatch({op:'cancel',route,id:c.deskId});
 if(c.lease&&!c.ended)await c.lease.end(false);
 outstanding.delete(id);
 error(id,message+(requestId!=null?' An action may have completed. Never replay.':''));
}
// Each child uses the ordinary audited controller, cancellation and visual path.
async function verifiedDesktop(msg,args){
 const prior=witness;
 witness=undefined;
 if(!valid(args,desktopTool.inputSchema)||!prior||prior.id!==args.snapshot_id||
    args.pid!==prior.pid||args.window_id!==prior.window_id||args.session!==prior.session||
    performance.now()-prior.at>120000)return error(msg.id,'Snapshot mismatch or invalid plan. No input sent.');
 const {pid,window_id,session,steps}=args;
 return desktopSequence(msg,async (send,signal)=>{
  const call=(name,extra)=>send(name,{pid,window_id,session,...extra});
  let first=true;
  return executeVerified(steps,{
   async read(){
    const state=view(await readWindow(call,{pid,window_id}));
    if(!state||first&&signature(state)!==prior.digest)throw Error('Window changed or incomplete. Re-observe.');
    first=false;
    return state;
   },
   async act(target,step){
    if(!target.token)throw Error('Missing native reference.');
    const args={element_token:target.token,delivery_mode:'background'};
    if(step.action==='fill'){
     const r=await call('set_value',{...args,value:step.value});
     if(r?.ok===false||r?.committed==='not_committed')throw Error('Edit not confirmed.');
    }else{
     const r=await call('run_steps',{foreground_fallback:false,steps:[{tool:'click',args}]});
     if(!r?.ok||r.executed!==1)throw Error('Click not confirmed.');
    }
   }
  },signal);
 },false,prior.epoch);
}
// Keep one cancellation boundary while both child calls retain their normal desk checks.
async function desktopSequence(msg,work,observe=false,epoch){
 const owner=plan={id:msg.id,abort:new AbortController(),observe,epoch};
 const {signal}=owner.abort;
 const timeout=owner.timeout=setTimeout(()=>{owner.abort.abort(Error('Plan expired. Never replay.'));if(owner.pending)void cancel(owner.pending.id,'Plan expired. Never replay.');},30000);
 const call=(name,args)=>new Promise((resolve,reject)=>{
  signal.throwIfAborted();
  const id=randomUUID();
  timeout.refresh();
  owner.pending={id,resolve,reject};
  request(driverCall(id,name,args,msg.params._meta),owner).catch(reject);
 });
 try{
  const value=await work(call,signal);
  signal.throwIfAborted();
  toAgent({jsonrpc:'2.0',id:msg.id,result:{content:[{type:'text',text:JSON.stringify(value)}],structuredContent:value,_meta:{'keebzy.dev/mode':owner.mode,'keebzy.dev/source':owner.modeSource}}});
 }catch(e){witness=undefined;error(msg.id,e.message)}
 finally{clearTimeout(timeout);plan=undefined}
}
async function observeWindow(msg,{observe_title:title,observe_window_id:id,...params}){
 if(typeof title!=='string'||!title.trim()||title.length>300||
    (params.session!==undefined&&(typeof params.session!=='string'||params.session.startsWith('tc-'))))
  return error(msg.id,'Use ordinary list_windows for handoff or unknown titles.');
 return desktopSequence(msg,async call=>{
  const list=await call('list_windows',params);
  const windows=matchingWindows(list.windows,title,params.pid,id);
  const result={windows};
  if(windows.length!==1)return result;
  const [{pid,window_id}]=windows;
  if(!Number.isSafeInteger(pid)||pid<=0||!Number.isSafeInteger(window_id)||window_id<=0)return result;
  if(params.pid!=null&&params.pid!==pid)throw Error('PID mismatch. Inspect again.');
  const state=await readWindow(call,{pid,window_id,session:params.session});
  if(state?.pid!==pid||state.window_id!==window_id||state.window_title!==title){
   witness=undefined;bindings.clear(params.session??'');
   throw Error('Window changed. Inspect again.');
  }
  // Retain every control and the exact target identity. Avoid sending the
  // same tree as markdown, frames and a second unbounded raw response.
  const keep=(obj,keys)=>Object.fromEntries(keys.filter(k=>Object.hasOwn(obj,k)).map(k=>[k,obj[k]]));
  const observation=keep(state,['pid','window_id','window_title','app_name','snapshot_id','ui_tree_revision','elements_complete','truncated']);
  observation.elements=(state.elements??[]).map(el=>keep(el,['role','label','element_token','enabled','is_password','checked','selected','expanded',...(el.is_password===false&&!protectedLabel(el.label||'')?['value']:[])]));
  return {windows:[keep(windows[0],['pid','window_id','title','app_name'])],observation};
 },true);
}
async function request(msg,owner){
 if(plan&&msg.method==='notifications/cancelled'&&msg.params?.requestId===plan.id){
  plan.abort.abort(Error('Caller cancelled. Do not retry.'));
  if(plan.pending)await cancel(plan.pending.id,'Caller cancelled. Do not retry.');
  return;
 }
 if(msg.method!=='tools/call'){
  if(msg.method==='notifications/cancelled'&&outstanding.has(msg.params?.requestId)){
   await cancel(msg.params.requestId,'Caller cancelled. Do not retry.');return;
  }
  if(['initialize','ping','tools/list','notifications/initialized','notifications/cancelled'].includes(msg.method))return toDriver(msg);
  if(msg.id!=null)return error(msg.id,'Unsupported MCP method');
  return;
 }
 const {name,arguments:params={}}=msg.params;
 const previous=lastWindow;
 lastWindow=undefined;
 let guarded;try{guarded=handoff(name,params)}catch(e){
  try{record({name},'refused','handoff_unsupported')}catch{}
  return error(msg.id,e.message)
 }
 if(!permitted(name,params))return error(msg.id,'Unsupported driver request. Nothing sent.');
 const vault=name==='vault_navigate'||name==='vault_rename';
 const c={sent:false,name,args:params,meta:vault?undefined:msg.params._meta};
 // A separate audit row keeps the in-flight lease and its outcome intact.
 if(route==='Cua'&&name!=='pause_control'&&(outstanding.size||plan&&owner!==plan)){
  try{record(c,'refused','input_busy')}catch{return error(msg.id,'Desktop audit unavailable. No input sent.')}
  return error(msg.id,'Desktop operation in progress. No input sent. Wait for the current result.');
 }
 if(route==='Cua'&&name==='pause_control'){
  try{
   bindThread(params.t3ThreadId);
   await pauseDesk('Cua',params.all===true);
   invalidate();visual.stop();activity.clear();
   plan?.abort.abort(Error('Stopped. Never replay.'));
   for(const id of [...outstanding.keys()])await cancel(id,'Keebzy stopped. Inspect effects before any further work.');
   return toAgent({jsonrpc:'2.0',id:msg.id,result:{content:[{type:'text',text:JSON.stringify({paused:true,scope:params.all===true?'all':'self'})}]}});
  }catch(e){return error(msg.id,e.message)}
 }
 if(route==='Cua'&&name==='resume_control'){
  try{
   bindThread(params.t3ThreadId);
   await resumeDesk('Cua');
   invalidate();
   return toAgent({jsonrpc:'2.0',id:msg.id,result:{content:[{type:'text',text:JSON.stringify({resumed:true,observeFirst:true})}]}});
  }catch(e){return error(msg.id,e.message)}
 }
 if(route==='Cua'&&name==='run_verified')return verifiedDesktop(msg,params);
 const imageOnly=name==='get_window_state'&&params.include_accessibility_tree===false;
 // An image of this same window neither replaces the tree nor renews it.
 const imageTarget=imageOnly?params:name==='get_desktop_state'?previous:undefined;
 if(!owner&&witness&&(!imageTarget||witness.pid!==imageTarget.pid||witness.window_id!==imageTarget.window_id||
    witness.session!==imageTarget.session))witness=undefined;
 if(route==='Cua'&&name==='list_windows'){
  try{bindThread(params.t3ThreadId)}catch(e){return error(msg.id,e.message)}
  delete params.t3ThreadId;
  if(!owner&&(Object.hasOwn(params,'observe_title')||Object.hasOwn(params,'observe_window_id')))return observeWindow(msg,params);
 }
 activity.start();outstanding.set(msg.id,c);
 try{
  c.guarded=guarded;
  record(c,'started');
  const attributes={...params};
  let riskHint='';

  if(route==='Cua'){
   if(vault){
    const listed=listedWindows.get(params.session??'');
    if(!listed||performance.now()-listed.at>60000||!listed.ids.has(params.pid+'-'+params.window_id))
     throw Error('Use list_windows in this session first. No vault access attempted.');
    c.listed=listed;
   }
   c.physical=motion.validate(name,params);
   attributes.physicalPointer=!!c.physical;
   if(c.physical)c.checks=motion.checkPoints(name,params);
   if(name==='get_desktop_state'||name==='bring_to_front')motion.consume(params);
   if(params.foreground_fallback===true)throw Error('Automatic foreground fallback is disabled. Verify background effects before choosing explicit foreground input.');
   // run_steps contains exactly one allowed primitive. Resolve its real
   // token before the first desk request, not just its outer window fields.
   const step=name==='run_steps'?unpackStep(params.steps[0]):null;
   const target=c.target=step?bindings.resolve(step.tool,step.args,params):bindings.resolve(name,params);
   if(target||params.window_id&&params.pid){
    attributes.hwnd=target?.hwnd??Number(params.window_id);attributes.pid=target?.pid??Number(params.pid);
    riskHint=target?.risk||'';
   }
  }
  c.deskId=randomUUID();
  // Activity samples are shared and can be five seconds old. Only a
  // fresh launcher lookup can bind an owner decision to the current run.
  const run=c.target?.operation?await currentTurn():undefined;
  const task=taskScope(run,c.target);
  if(c.cancelled||!outstanding.has(msg.id))return;
  const lease=await begin(name==='vault_navigate'?'vault_'+params.section:name,attributes,route,e=>void cancel(msg.id,e.message),undefined,riskHint,c.deskId,task,msg.params?._meta?.['keebzy.dev/taskTitle'],vault&&chatForms?forms.ask:undefined,previous);
  if(c.cancelled||!outstanding.has(msg.id)){await lease.end(false);return}
  c.lease=lease;
  if(name==='get_desktop_state'&&!lease.preview)witness=undefined;
  if(owner){
   owner.mode??=lease.options.mode;
   owner.modeSource??=lease.options.modeSource;
   if(owner.mode!==lease.options.mode||owner.modeSource!==lease.options.modeSource)throw Error('Mode changed during operation. Verify prior effects without replay.');
  }
  const epoch=lease.options.authorizationEpoch;
  if(typeof epoch!=='string'||!epoch)throw Error('Controller upgrade required. No input sent.');
  if(owner){
   owner.epoch??=epoch;
   if(owner.epoch!==epoch)throw Error('Plan invalidated by a control change. Never replay.');
  }
  if(epoch!==generation){invalidate();generation=epoch;}
  const session=params.session??'';
  if(lease.input){
   if(c.listed&&c.listed!==listedWindows.get(session))throw Error('Window list expired. No vault access attempted.');
   if(performance.now()-(c.listed?.at??observations.get(session)??-Infinity)>60000)throw Error('Observe the target in this session first. Nothing sent.');
   observations.clear();listedWindows.clear();
  }
  if(name==='run_steps'&&Array.isArray(params.steps)){
   const seen=new Set();
   if(attributes.hwnd)seen.add(attributes.pid+'-'+attributes.hwnd);
   for(const step of params.steps){
    const {tool,args={}}=unpackStep(step);
    const target=route==='Cua'?bindings.resolve(tool,args,params):undefined;
    if(route==='Cua'&&params.steps.length===1&&target)c.target=target;
    if(route==='Cua'&&(target||args.window_id!=null||args.pid!=null)){
     const hwnd=target?.hwnd??Number(args.window_id??params.window_id),pid=target?.pid??Number(args.pid??params.pid);
     const key=pid+'-'+hwnd;
     if(!seen.has(key)||target?.risk){await lease.window(hwnd,pid,target?.risk);seen.add(key)}
    }
    if(args.url)await lease.target(args.url);
   }
  }
  await lease.verify();
  if(c.cancelled||!outstanding.has(msg.id))return;
  if(route==='Cua'){
   const approach=c.physical&&motion.approach(name,params);
   const plan=motion.visual(name,params,lease.options);
   if(c.physical&&!plan)throw Error('Conflicting desktop targeting. No input sent. Re-observe.');
   if(plan){
    if(!/^(get_|list_)/.test(name))await singleCursor(params,c.meta);
    if(c.cancelled||!outstanding.has(msg.id))return;
    if(lease.preview){
     c.pointer=visual.startWindow(plan,{pid:lease.preview.pid,hwnd:lease.preview.window_id});
    }else if(name==='get_window_state'&&c.target){
     if(!imageOnly)bindings.forget(params);
     c.pointer=visual.startWindow(plan,c.target);
    }else c.pointer=visual.start(plan,name==='get_desktop_state'?'observe':c.physical?'physical':'begin',c.checks);
    const sweep=await c.pointer.prepare(lease,approach||(name==='run_steps'?start=>motion.sequence(params,start):undefined),steps=>travel(c,steps));
    if(sweep){
     c.expanded=params.steps.length;
     c.finalClick=sweep.steps.length===1&&sweep.steps[0].tool==='click';
     msg={...msg,params:{...msg.params,arguments:sweep}};
    }
    if(c.cancelled||!outstanding.has(msg.id))return;
   }
  }
  if(task&&lease.options.mode==='copilot'&&await currentTurn()!==run)
   throw Error('Task ownership changed during review. No input sent. Observe again.');
  await lease.verify();
  if(c.cancelled||!outstanding.has(msg.id))return;
  if(vault)return await navigateVault(c,msg.id);
  if(lease.preview)msg={...msg,params:{...msg.params,name:'get_window_state',arguments:lease.preview}};
  if(c.physical)motion.consume(params);
  c.sent=true;toDriver(msg);
 }catch(e){
  if(e.code==='stale_window_observation'){
   bindings.forget(params);
   motion.consume(params);
  }
  await cancel(msg.id,e.message);
 }
}
async function response(msg){
 if(msg.method)return toAgent(msg);
 const c=outstanding.get(msg.id);
 if(!c)return;
 c.returned=true;
 if(c.cancelled){c.drain?.();return;}
 try{
  if(route==='Cua'&&c.name==='bring_to_front'&&!msg.error&&!msg.result?.isError){
   try{bindings.confirmActivation(c.args,msg.result?.structuredContent)}
   catch(e){
    msg.result={isError:true,content:[{type:'text',text:e.message}]};
   }
  }
  // Validate every preview before forwarding any image, even if the
  // driver only reports failure inside structuredContent.
  if(c.lease.preview&&!msg.error&&!msg.result?.isError){
   const preview=windowImage(c.lease.preview,msg.result);
   bindings.remember(msg.result.structuredContent,c.lease.preview);
   if(witness&&msg.result.structuredContent.invalidated_snapshot_ids?.includes(witness.id))witness=undefined;
   msg.result=preview;
  }
  const ok=driverFailure(msg)===null;
  if(route==='Cua'&&ok&&['start_session','end_session','set_agent_cursor_enabled'].includes(c.name))suppressed.delete(c.args.session);
  if(route==='Cua'&&ok)motion.observe(c.name,c.args,msg.result?.structuredContent);
  if(c.pointer){
   if(ok)await c.pointer.finish(msg.result?.structuredContent??msg.result,c.target);
   else c.pointer.stop();
   if(c.cancelled||!outstanding.has(msg.id))return;
  }
  if(route==='Cua'&&ok){
   if(c.name==='start_session'||c.name==='end_session')bindings.clear(c.args.session??'');
   const value=c.name==='get_window_state'?windowState(msg.result?.structuredContent,c.args):msg.result?.structuredContent;
   if(c.name==='list_windows'){
    const session=c.args.session??'';
    listedWindows.delete(session);
    if(Array.isArray(value?.windows)){
     const ids=new Set(value.windows.filter(w=>Number.isSafeInteger(w.pid)&&Number.isSafeInteger(w.window_id))
      .map(w=>w.pid+'-'+w.window_id));
     if(listedWindows.size>=32)listedWindows.delete(listedWindows.keys().next().value);
     listedWindows.set(session,{ids,at:performance.now()});
    }
   }
   if(c.name==='get_window_state'&&value?.window_id){
    bindings.remember(value,c.args);
    if(witness&&(value.invalidated_snapshot_ids?.includes(witness.id)||value.snapshot_id))witness=undefined;
    if(c.guarded&&Array.isArray(msg.result.content)){
     const note=chromeNotice(value,c.args);
     if(note)msg.result.content.push({type:'text',text:note});
    }
    if((!plan||plan.observe)&&!c.args.query&&!c.args.since&&c.args.tree_format==='elements'){
     const state=view(value);
     if(state)witness={epoch:generation,id:value.snapshot_id,pid:value.pid,window_id:value.window_id,session:c.args.session,
      digest:signature(state),at:performance.now()};
    }
   }
  }
  if(c.cancelled)return;
  await c.lease.end(ok);c.ended=true;
  if(c.cancelled||!outstanding.has(msg.id))return;
  if(ok&&c.name==='get_window_state'&&msg.result?.structuredContent?.window_id&&msg.result.structuredContent.ok!==false){
   const {pid,window_id,session}=c.args;
   lastWindow={pid,window_id,session,epoch:c.lease.options.authorizationEpoch,at:performance.now()};
  }
  if(msg.result)msg.result._meta={...msg.result._meta,'keebzy.dev/mode':c.lease.options.mode,'keebzy.dev/source':c.lease.options.modeSource};
  if(!ok||c.lease.input||c.name==='end_session'||c.name==='start_session')invalidate();
  else if(!c.lease.preview&&['get_window_state','get_desktop_state'].includes(c.name))observations.set(c.args.session??'',performance.now());
  const failure=driverFailure(msg);
  record(c,failure===null?'ok':'failed',failure);
  outstanding.delete(msg.id);
  if(c.expanded&&Array.isArray(msg.result?.content)){
   msg.result.content.push({type:'text',text:c.finalClick?'Keebzy completed the movement path and rechecked the destination. Driver counts describe the final click.':'Keebzy interpolated '+c.expanded+' requested pointer destinations. Driver counts include intermediate moves.'});
  }
  toAgent(msg);
  if(!outstanding.size){
   if(!ok)activity.clear();
   else if(c.name==='end_session')await activity.finish();
   else activity.wait(c.lease.id);
  }
 }catch(e){await cancel(msg.id,e.message)}
}
const upstream=createInterface({input:process.stdin}),downstream=createInterface({input:child.stdout});
const passthrough=new Set();
const startup=new Map();
let closed=false,chatForms=false,initialized=false;
const forms=ownerForm(msg=>{if(!closed)process.stdout.write(JSON.stringify(msg)+'\n')});
upstream.on('line',line=>{
 let msg;try{msg=JSON.parse(line)}catch{return}
 if(!msg||closed)return;
 if(typeof msg.method!=='string'){forms.answer(msg);return;}
 if(msg.method==='notifications/cancelled'){
  const internalId=active.get(msg.params?.requestId);if(!internalId)return;
  msg.params.requestId=internalId;
 }else if(msg.id!=null){
  if(!(typeof msg.id==='string'||Number.isSafeInteger(msg.id))||active.has(msg.id)||active.size>=64){
   process.stdout.write(JSON.stringify({jsonrpc:'2.0',id:null,error:{code:-32600,message:'Invalid, duplicate or excess request ID'}})+'\n');return;
  }
  const id=randomUUID();wire.set(id,msg.id);active.set(msg.id,id);msg.id=id;
  if(['initialize','ping','tools/list'].includes(msg.method))passthrough.add(id);
  if(msg.method==='initialize'&&!initialized){
   initialized=true;
   const offer=msg.params?.capabilities?.elicitation;
   chatForms=!!offer&&typeof offer==='object'&&!Array.isArray(offer)&&
     (Object.keys(offer).length===0||!!offer.form&&typeof offer.form==='object'&&!Array.isArray(offer.form));
   // Advisory only. Every tool still acquires and verifies its own lease.
   startup.set(id,dispatch({op:'gate',route,id:randomUUID()}).then(gate=>{
    if(!closed&&!outstanding.size)visual.warm(gate);
    return gate;
   }).catch(()=>({})));
  }
 }else if(msg.method!=='notifications/initialized')return;
 void request(msg).catch(()=>{if(outstanding.has(msg.id))void cancel(msg.id,'Interrupted. Never replay.');else if(wire.has(msg.id))error(msg.id,'Invalid request.');});
});
downstream.on('line',async line=>{
 let msg;try{msg=JSON.parse(line)}catch{return}
 if(!msg.method&&internal.has(msg.id)){
  const resolve=internal.get(msg.id);internal.delete(msg.id);resolve(msg.result);return;
 }
 if(!msg.method&&passthrough.delete(msg.id)){
  const pending=startup.get(msg.id);
  startup.delete(msg.id);
  if(pending&&msg.result?.serverInfo){
    msg.result.instructions="Use the enrolled Windows tools only. For a known exact title combine list_windows and observation via observe_title except during browser handoff. Verify PID, window_id and title. Reuse fresh elements. Prefer individual background actions for simple buttons. For predictable ordinary multi-field edits use run_verified with unique labels. Verify effects. Never replay uncertain input. On owner Stop end the turn. Resume only on a new explicit request, then observe again. Browser handoff requires its session on every call. Passenger only inspects existing windows. Copilot requests a decision for consequential work. In Autopilot complete authorized tasks unattended, relocate stale controls, recover after verified no-ops, check effects and continue independent work. Never change mode or bypass access restrictions.";
    const gate=await pending;
    if(gate.result==='ok'&&['copilot','autopilot','passenger'].includes(gate.mode))msg.result.instructions+=' Current mode '+gate.mode+' ('+gate.modeSource+').';
  }
  if(Array.isArray(msg.result?.tools))msg.result.tools=publicTools(msg.result.tools);
  const listing=route==='Cua'&&msg.result?.tools?.find(t=>t.name==='list_windows');
  if(listing?.inputSchema?.properties){
    const state=msg.result.tools.find(t=>t.name==='get_window_state');
    if(state)state.description='Always pass both pid and window_id from the same verified window. For a known title outside browser handoff, list_windows with observe_title can already return this state. Reuse a current, complete observation. '+state.description;
   listing.inputSchema.properties.t3ThreadId=threadField;
   listing.description='If you know the exact title and need the window contents, pass observe_title with the title and pid if known. A single match returns observation with fresh elements. Verify title, PID and window_id. Reuse that observation if complete and current. Omit observe_title for browser handoff. '+listing.description+' For multiple authorized edits on a stable form with unique labels, prefer run_verified with that snapshot_id. It checks each value before continuing. Inspect incomplete or ambiguous results separately.';
   listing.inputSchema.properties.observe_window_id={type:'integer',minimum:1,
    description:'For duplicate titles, pass the observed window_id together with pid and observe_title. Never guess an ID.'};
   listing.inputSchema.properties.observe_title={type:'string',minLength:1,maxLength:300,
    description:'Filter by exact title. One match includes observation from get_window_state (elements, no screenshot). Check title, PID and window_id before use. Not for browser handoff.'};
   if(!msg.result.tools.some(t=>t.name===vaultTool.name))msg.result.tools.push(vaultTool);
   if(!msg.result.tools.some(t=>t.name===renameTool.name))msg.result.tools.push(renameTool);
   if(!msg.result.tools.some(t=>t.name===desktopTool.name))msg.result.tools.push(desktopTool);
   if(!msg.result.tools.some(t=>t.name===pauseTool.name))msg.result.tools.push(pauseTool);
   if(!msg.result.tools.some(t=>t.name===resumeTool.name))msg.result.tools.push(resumeTool);
  }
  return toAgent(msg);
 }
 void response(msg);
});
upstream.on('close',()=>{closed=true;plan?.abort.abort();activity.clear();for(const id of outstanding.keys())void cancel(id,'Client closed. Never replay.');child.stdin.end();const t=setTimeout(()=>child.kill(),2500);t.unref()});
child.on('exit',async code=>{
 for(const c of outstanding.values())c.drain?.();
 await Promise.allSettled([...outstanding.keys()].map(id=>cancel(id,'Driver exited. Never replay.')));
 upstream.close();
 await activity.disconnect();
 process.exitCode=code||0;
 process.stdin.unref?.();
});
child.on('error',()=>process.exit(1));
child.stdin.on('error',()=>{if(child.exitCode===null)child.kill()});
