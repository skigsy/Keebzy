// Controller lease, target identity, attribution and session lifecycle.
import {connect} from 'node:net';
import {randomUUID,createHmac,randomBytes} from 'node:crypto';
import {readFileSync,existsSync} from 'node:fs';
import path from 'node:path';
import {homedir} from 'node:os';
import {execFile} from 'node:child_process';
import {profile,currentProfile} from './profile.mjs';
import {promisify} from 'node:util';
const root=profile?.controller;
const config=root&&path.join(root,'desk','pipe');
const sleep=ms=>new Promise(resolve=>setTimeout(resolve,ms));
const run=promisify(execFile);
const checkName=s=>/^[a-zA-Z0-9_-]{1,90}$/.test(s||'');
const stops=new Set(['permission_revoked','stale_adapter','passenger','mode_changed','withdrawn','approval_timeout','approval_dismissed','stopped','input_busy','unattributed_source','approval_pending','expired','control_offline','blocked_target','sensitive_desktop','observe_first','owner_declined','approval_required','target_changed','identity_unavailable','interrupted','peer_control']);
export const client=randomUUID();
const scopeKey=randomBytes(32);
const scopeDigest=fields=>createHmac('sha256',scopeKey).update(JSON.stringify(fields)).digest('hex').slice(0,32);
export function taskScope(run,target){
 // No verified task or target means no reusable permission. Inputs and
 // labels never leave this process. A different recipient changes the digest.
 if(!runId(run)||!target?.subject||!target.operation||!Number.isSafeInteger(target.hwnd)||target.hwnd<=0||
    !Number.isSafeInteger(target.pid)||target.pid<=0)return;
 return scopeDigest([client,run,target.hwnd,target.pid,target.subject,target.operation]);
}
// Some Codex stdio launches filter T3's environment. A UUID can identify
// a thread's session but authorizes nothing. Bind once per transport.
export const threadField={type:'string',minLength:36,maxLength:36,pattern:'^[a-fA-F0-9]{8}-(?:[a-fA-F0-9]{4}-){3}[a-fA-F0-9]{12}$',description:'Optional session label. Use only the current T3CODE_THREAD_ID from this task shell. Omit when unavailable.'};
export function bindThread(id){
 if(id===undefined)return;
 if(typeof id!=='string'||!new RegExp(threadField.pattern).test(id)||
    id!==process.env.T3CODE_THREAD_ID)throw Error('Thread identity mismatch. No action sent.');
 // Only the launcher binds delivery. A tool argument can corroborate it.
}
// A pooled MCP process can have the thread ID without T3's shell environment.
// Use the same per-user launcher for both explicit and inherited bindings.
export function launcherPath(home=homedir()){
 return path.join(home,'.t3','bin','t3.cmd');
}
export const installed=!!config&&existsSync(config);

export function origin(url){
 try{const u=new URL(url);if(['http:','https:'].includes(u.protocol))return u.origin}catch{}
 return '';
}
// Consume only local hints. Do not forward UI text or typed values to the owner desk.
export function clickRisk(label,context={}){
 const text=String(label??'').normalize('NFKC').replace(/\s+/g,' ').trim();
 if(context.sensitiveForm||context.submit&&!text||context.dialog&&/^(yes|ok|confirm)$/i.test(text))return 'possible_submit';
 // Exact navigational names only. Do not let a safe prefix mask a commitment.
 if(/^(?:(?:go to|open|view|show|see) )?(?:order (?:history|details|status)|purchase history|sort order|payment methods|billing settings|transfer history)$/i.test(text))return '';
 if(!context.dialog&&!context.priced&&!context.submit&&
    (/^(?:go to|open|view|proceed to|continue to) checkout$/i.test(text)||
     (text.toLowerCase()==='buy a number'&&context.inventory)))return '';
 return /\b(submit|send|pay|buy|order|checkout|publish|delete|purchase|transfer|confirm payment|post now|remove permanently|place bid|subscribe now)\b/i.test(text)?'possible_submit':'';
}
export function unpackStep(step){
 if(!step||typeof step!=='object')return {};
 const tool=step.tool||Object.keys(step).find(k=>/^(click|double_click|right_click|press_key|hotkey|type_text|set_value|scroll|drag|move_cursor)$/.test(k));
 return {tool,args:{...step,...(step[tool]||{}),...(step.args||{})}};
}
// Keep only opaque tokens, identity, geometry and decision hints. Never match by title.
export class WindowBindings{
 constructor(){this.windows=new Map()}
 // Activation can be delivered successfully while Windows keeps another
 // window foreground. The driver reports both identities in its receipt.
 confirmActivation(request,value){
  const actual=Number(value?.now_fg_hwnd),chosen=Number(value?.target_hwnd);
  if(value?.landed_on_target!==true||!Number.isSafeInteger(actual)||actual<=0||
     actual!==chosen||request.window_id!=null&&actual!==Number(request.window_id))
   throw Error('Windows foreground did not match the requested window after activation. Check the current window before input. Do not repeat automatically.');
 }
 forget(request){
  this.windows.delete(JSON.stringify([request.session??'',Number(request.pid),Number(request.window_id)]));
 }
 remember(state,request){
  const hwnd=Number(state?.window_id),pid=Number(state?.pid),session=request.session??'';
  if(!Number.isSafeInteger(hwnd)||!Number.isSafeInteger(pid)||hwnd<=0||pid<=0||
     hwnd!==Number(request.window_id)||pid!==Number(request.pid))
   throw Error('Window identity changed during observation. Re-observe the requested PID and HWND.');
  for(const [id,v] of this.windows)if(v.session===session&&state.invalidated_snapshot_ids?.includes(v.snapshot))this.windows.delete(id);
  // A screenshot-only read leaves the driver's UIA tree intact. Do not
  // replace or extend an existing token's lifetime with an image timestamp.
  if(request.include_accessibility_tree===false&&!state.snapshot_id&&!state.elements&&!state.tree_markdown&&state.ok!==false)return;
  const tokens=new Map(),snapshot=state.snapshot_id;
  // Partial or ambiguous trees still carry risk hints, never a reusable
  // permission. Omit volatile snapshot tokens from the keyed comparison.
  const complete=state.elements_complete===true&&!state.truncated&&!request.query&&!request.since&&
   typeof snapshot==='string'&&!!snapshot&&Array.isArray(state.elements);
  const labels=new Map(),tokensSeen=new Set();
  const canonical=label=>String(label??'').normalize('NFKC').trim().replace(/\s+/g,' ').toLowerCase();
  const context=complete&&scopeDigest([session,state.app_name,state.window_title,state.elements.map(e=>{
   const name=canonical(e.label);
   labels.set(name,(labels.get(name)??0)+1);
   return [e.element_index,e.role,e.depth,e.frame,e.label,e.value,e.checked,e.selected,e.expanded,e.enabled,e.automation_id,e.runtime_id];
  })]);
  if(typeof snapshot==='string'&&snapshot.length<=500&&typeof state.tree_markdown==='string'){
   for(const line of state.tree_markdown.split('\n')){
    const match=/^\s*(?:[+~-]\s*)?\[(\d+)\]\s+(.+)/.exec(line);
    if(match)tokens.set(snapshot+':'+match[1],{risk:clickRisk(match[2].split(' [')[0])});
   }
  }
  for(const entry of state.elements??[]){
   const key=entry.element_token;
   if(typeof key!=='string'||!key.length||key.length>512)continue;
   if(tokensSeen.has(key))throw Error('Ambiguous window observation. Re-observe the exact control before input.');
   tokensSeen.add(key);
   const name=canonical(entry.label);
   const unique=context&&entry.role==='Button'&&entry.enabled===true&&name&&labels.get(name)===1&&
    Number.isSafeInteger(entry.element_index)&&entry.frame;
   const subject=unique?scopeDigest([context,entry.element_index,entry.frame,entry.label]):undefined;
   tokens.set(key,{risk:clickRisk(entry.label),frame:entry.frame,subject});
  }
  const key=JSON.stringify([session,pid,hwnd]);
  this.windows.delete(key);
  if(tokens.size)this.windows.set(key,{hwnd,pid,tokens,session,snapshot,bounds:state.window_bounds,at:performance.now(),revision:state.ui_tree_revision});
  if(this.windows.size>64)this.windows.delete(this.windows.keys().next().value);
 }
 resolve(name,args,defaults={}){
  const token=args?.element_token,session=args.session??defaults.session??'';
  const mismatch=()=>{throw Error('Window reference mismatch. No action sent. Re-observe the exact PID and HWND.')};
  const scopes=[defaults,defaults.target,args,args.target].filter(Boolean);
  if(scopes.some(x=>x.session!=null&&x.session!==session))mismatch();
  const field=k=>{const ids=new Set(scopes.filter(x=>x[k]!=null).map(x=>Number(x[k])));
   if(ids.size>1)mismatch();return ids.values().next().value};
  const hwnd=field('window_id'),pid=field('pid');
  if(scopes.some(x=>x.kind==='desktop'||x.scope==='desktop')&&(token!=null||hwnd||pid))mismatch();
  if(token==null){
   if(hwnd!=null&&pid!=null)return {hwnd,pid,risk:''};
   return;
  }
  let binding;
  for(const item of this.windows.values()){
   if(item.session!==session||!item.tokens.has(token))continue;
   if(binding||(hwnd!=null&&hwnd!==item.hwnd)||(pid!=null&&pid!==item.pid)||
      (args.ui_tree_revision!=null&&item.revision!=null&&item.revision!==args.ui_tree_revision))mismatch();
   if(performance.now()-item.at>120000)continue;
   const {risk,frame,subject}=item.tokens.get(token);
   const activation=/click/.test(name)||name==='press_key'&&/^(enter|return)$/i.test(args.key);
   const exact=activation&&risk&&subject&&[args,defaults].every(a=>a.x==null&&a.y==null&&a.capture_id==null);
   const operation=exact?scopeDigest([name,args.key,args.modifiers,args.button,args.click_count,args.delivery_mode??defaults.delivery_mode]):undefined;
   binding={hwnd:item.hwnd,pid:item.pid,risk:activation?risk:'',bounds:item.bounds,frame,subject,operation};
  }
  if(!binding)throw Error('Missing or expired window observation. No input sent. Read get_window_state for this session again.');
  return binding;
 }
 clear(session){if(session===undefined)this.windows.clear();else for(const [id,v]of this.windows)if(v.session===session)this.windows.delete(id)}
}
export function classify(name,args={},route=''){
 const observe=/^(list_pages|take_snapshot|take_screenshot|browser_snapshot|browser_take_screenshot|browser_tabs|get_window_state|get_desktop_state|get_browser_state|list_windows|get_accessibility_tree|get_screen_size|presence_use_tab)$/.test(name)&&(!args.action||args.action==='list');
 const input=/^vault_(all_items|favorites|watchtower|rename)$/.test(name)||new Set(['click','double_click','right_click','drag','hover','fill','type_text','set_value','bring_to_front','press_key','move_cursor','hotkey','scroll','clipboard_write','invoke','select_option','navigate_page','upload','run_steps']).has(name);
 let risk='';
 if(/upload|set_input_files|file_upload/.test(name))risk='upload';
 else if(/download|save_as/.test(name))risk='download';
 // Only the direct Cua text overload qualifies. Keep the payload inside the
 // adapter and fail closed for mixed, unknown or future clipboard formats.
 else if(route==='Cua'&&name==='clipboard_write'&&typeof args.text==='string'&&
         Object.keys(args).every(k=>['text','session','physicalPointer'].includes(k)))risk='clipboard_text';
 else if(/clipboard/.test(name))risk='clipboard';
 else if(/kill_app|run_script|run_code/.test(name))risk='advanced_control';
 else if(name==='run_steps'&&Array.isArray(args.steps)){
  for(const step of args.steps){const sub=unpackStep(step);if(sub.tool==='run_steps'){risk='advanced_control';break}
   const nested=classify(String(sub.tool),sub.args);
   // A shortcut early in the batch must never mask a concrete transfer later.
   if(nested.risk){risk=nested.risk;if(risk!=='possible_submit')break}
  }
 }
 else if(['press_key','hotkey'].includes(name)&&/(?:ctrl|control|meta)\+v|shift\+insert/i.test([...(args.modifiers||[]),...(args.keys||[]),args.key].filter(Boolean).join('+').replace(/\s/g,'')))risk='paste';
 else if(/history/.test(name))risk='history';
 else if(name==='press_key'&&/^(enter|return)$/i.test(args.key)&&!args.modifiers?.length)
  risk=[args.element,args.label,args.name].map(x=>clickRisk(x)).find(Boolean)||'';
 else if(/press|hotkey/.test(name)&&/^(?:(?:ctrl|control|meta|alt|shift|win)\+)*(?:enter|return)$/i.test(args.key||args.keys?.join?.('+')||''))risk='possible_submit';
 else if(/click/.test(name))risk=[args.element,args.label,args.name].map(clickRisk).find(Boolean)||'';
 else if(/type|fill/.test(name)&&(args.submit===true||args.press_enter===true))risk='possible_submit';
 return {observe,input,risk,site:origin(args.url)};
}
function transact(pipe,data,ask){
 return new Promise((resolve,reject)=>{
  const socket=connect('\\\\.\\pipe\\'+pipe);
  socket.setEncoding('utf8');
  const timer=setTimeout(()=>finish(Error('Timed out')),27500);
  let done=false,sent=false,buf='',closeForm;
  function finish(err,msg){
   if(done)return;done=true;clearTimeout(timer);socket.destroy();closeForm?.();
   if(err)reject(err);else resolve(msg);
  }
  socket.on('error',e=>{if(!sent&&(e.code==='ENOENT'||e.code==='EBUSY'))e.unopened=true;finish(e)});
  socket.on('close',()=>finish(Error('Connection closed')));
  socket.on('connect',()=>{if(done)return;sent=true;socket.write(JSON.stringify(data)+'\n')});
  socket.on('data',chunk=>{
   buf+=chunk;
   if(buf.length>4096)return finish(Error('Oversize reply'));
   while(buf.includes('\n')){
    const end=buf.indexOf('\n'),line=buf.slice(0,end);buf=buf.slice(end+1);
    try{
     const reply=JSON.parse(line);
     if(reply.reviewPending===true){
      timer.refresh();
      if(ask&&!closeForm&&/^[0-9a-f]{32}$/.test(reply.formId)&&typeof reply.ownerForm==='string'&&reply.ownerForm.length<=512){
       closeForm=ask(reply.ownerForm,approved=>{
        if(!done&&!socket.destroyed)socket.write(reply.formId+(approved?'Y':'N'));
       });
      }
      continue;
     }
     return finish(null,reply);
    }catch(e){return finish(e)}
   }
  });
 });
}
export async function dispatch(data,ask){
 if(!currentProfile())return {result:'stale_adapter'};
 if(!installed||existsSync(path.join(root,'desk','recovery.blocked')))return {result:'control_offline'};
 try{
  const pipe=readFileSync(config,'utf8').trim();
  if(!/^T3Presence-[0-9a-f]{32}$/.test(pipe))throw Error();
  const wire={...data,client,thread:process.env.T3CODE_THREAD_ID};
  // Recovery belongs to the supervisor. Never retry an uncertain decision.
  // Windows may briefly have no listening pipe instance. A request that
  // reached a socket, even without a reply, is never safe to repeat.
  const deadline=performance.now()+160;
  for(;;){
   try{return await transact(pipe,wire,ask)}
   catch(e){
    if(!e.unopened||performance.now()>=deadline||existsSync(path.join(root,'desk','recovery.blocked'))||readFileSync(config,'utf8').trim()!==pipe)throw e;
    await sleep(8);
   }
  }
 }catch{}
 return {result:'control_offline'};
}
// Persist only a fixed label. The driver can return arbitrary strings, including
// UI text. Never use the caller's message or a parsed prefix as the category.
export function driverFailure(msg){
 const data=msg.result?.structuredContent;
 if(!msg.error&&!msg.result?.isError&&data?.ok!==false)return null;
 const error=data?.error??msg.error;
 const code=error?.code??data?.reason;
 if(typeof code==='string')return code;
 if(typeof error==='string')return error;
 return msg.result?.content?.[0]?.text??'other';
}
function failureCategory(reason){
 const code=typeof reason==='string' ? /^(?:Keebzy )?([a-z_]+)[.:] /.exec(reason)?.[1]??reason : '';
 switch(code){
  case 'sensitive_desktop':case 'protected_window':case 'blocked_target':return 'privacy';
  case 'input_busy':case 'peer_control':return 'busy';
  case 'stopped':case 'mode_changed':case 'withdrawn':return 'stopped';
  case 'approval_required':case 'approval_dismissed':case 'approval_pending':case 'approval_timeout':case 'owner_declined':return 'approval';
  case 'access_denied':case 'permission_revoked':case 'identity_unavailable':case 'unattributed_source':
  case 'Keebzy Passenger is read-only. Inspect existing windows, report findings, and do not attempt input.':return 'access';
  case 'target_changed':case 'foreground_changed':return 'target_changed';
  case 'stale_element':case 'observe_first':case 'stale_window_observation':
  case 'Observe the target in this session first. Nothing sent.':return 'observation';
  case 'control_offline':case 'control_unavailable':case 'Driver exited. Never replay.':
  case 'Controller upgrade required. No input sent.':
  case 'Keebzy adapter changed. Reconnect and verify previous effects before any input.':return 'connection';
  case 'background_unavailable':return 'delivery';
  case 'expired':case 'timeout':case 'Plan expired. Never replay.':return 'timeout';
  case 'request_cancelled':case 'Caller cancelled. Do not retry.':case 'Client closed. Never replay.':return 'cancelled';
  case 'interrupted':case 'Interrupted. Never replay.':return 'interrupted';
  default:return 'other';
 }
}

export function recordFailure(db,id,reason){
 // Older adapters insert five positional values into desktop_calls. Leave that
 // table intact so old sessions and rollback keep working.
 db.exec('CREATE TABLE IF NOT EXISTS desktop_failures(call_id TEXT PRIMARY KEY REFERENCES desktop_calls(id) ON DELETE CASCADE,category TEXT NOT NULL)');
 db.prepare('INSERT INTO desktop_failures(call_id,category) VALUES(?,?)').run(id,failureCategory(reason));
}

export function check(reply){
 if(!reply||!['show','ok'].includes(reply.result)){
  const reason=stops.has(reply?.result)?reply.result:'control_unavailable';
  if(reason==='approval_timeout'||reason==='approval_dismissed')
   throw Error('Keebzy '+reason+'. Approval '+(reason==='approval_timeout'?'timed out':'was dismissed')+'. No action sent for this request. Check state and ask before repeating the pending action.');
  if(reason==='passenger')throw Error('Keebzy Passenger is read-only. Inspect existing windows, report findings, and do not attempt input.');
  if(reason==='stale_adapter')throw Error('Keebzy adapter changed. Reconnect and verify previous effects before any input.');
  if(reason==='sensitive_desktop')
   throw Error('Keebzy sensitive_desktop. Full desktop image withheld because a protected or unidentified window may be visible. Stop this capture. Do not retry or change drivers.');
  if(reason==='identity_unavailable')
   throw Error('Keebzy identity_unavailable. Windows could not verify the executable for this window. No input sent. Stop this control session and report the access failure.');
  if(reason==='input_busy')
   throw Error('Keebzy input_busy. Another session holds the mouse and keyboard. No input was sent. Re-observe, then retry this step.');
  if(reason==='peer_control')
   throw Error('Keebzy peer_control. Another controller is active or its status is unavailable. No input was sent. Wait for control to return and observe again. Do not switch drivers or replay an uncertain action.');
  if(reason==='unattributed_source')
   throw Error('Keebzy unattributed_source. This client could not be verified as a supported AI source. No input was sent. Reconnect through a supported route.');
  if(reason==='interrupted')
   throw Error('Keebzy interrupted. This step was interrupted before completion (not a Pause/Stop hold). Re-observe the current state before acting; never replay an uncertain submission.');
  throw Error('Keebzy '+reason+'. '+(reason==='observe_first'?'Re-observe the target before any action.':reason==='stopped'?'The owner paused control (Pause button, Esc, or chat pause). Stop this turn and report the last confirmed action and any uncertain effects. Never resume on your own; call resume_control only after the owner explicitly directs you in chat to resume or take back control. When the owner presses Play in Keebzy, the pause is already cleared: re-observe before acting.':'Stop this control session. Do not retry or change drivers. Report the last confirmed action and any uncertain effects.'));
 }
 return reply;
}
export async function resume(route){
 return check(await dispatch({op:'resume',route,id:randomUUID(),action:'resume_control'}));
}
export async function pause(route,all=false){
 const reply=await dispatch({op:'pause_control',route,scope:all?'all':'self',id:randomUUID(),action:'pause_control'});
 if(!reply||!['stopped','ok'].includes(reply.result))return check(reply);
 return reply;
}
// Descriptive only. A title must never select a thread or widen an approval.
export function displayTitle(value){
 if(typeof value!=='string'||value.length>512||/[\p{Cc}\u202a-\u202e\u2066-\u2069]/u.test(value)||
    /:\/\/|\b(?:password|passcode|token|secret|api[_ -]?key)\s*[:=]|\bbearer\s+\S+|(?:sk-|ghp_|github_pat_)[\w-]{12,}|[\w-]{36,}/i.test(value))return '';
 return Array.from(value.replace(/\s+/gu,' ').trim()).slice(0,120).join('');
}
// Only the immediately preceding successful window observation can offer an
// alternative. Never infer a window from focus or a caller-supplied desktop ID.
export function previewFor(previous,args,now=performance.now()){
 if(!previous||!previous.epoch||previous.session!==args.session||now-previous.at>60000||
    ![previous.pid,previous.window_id].every(n=>Number.isSafeInteger(n)&&n>0))return;
 return {pid:previous.pid,window_id:previous.window_id,session:args.session,
  include_screenshot:true,include_accessibility_tree:false,display_only:true,
  max_image_dimension:args.max_image_dimension};
}
export function windowImage(expected,result){
 const value=result?.structuredContent;
 const images=result?.content?.filter(item=>item.type==='image');
 if(!value||value.pid!==expected.pid||![expected.window_id,String(expected.window_id)].includes(value.window_id)||
    value.display_only!==true||value.ok===false||images?.length!==1||!images[0].data)
  throw Error('Window preview unavailable or changed. Check the target again. No desktop image taken.');
 const {pid,window_id}=expected;
 const text='Window-only preview of the last verified window (PID '+pid+', window '+window_id+'). Other windows excluded. No desktop capture ID. Use window controls, never desktop coordinates from this image.';
 return {content:[{type:'text',text},images[0]],structuredContent:{scope:'window',pid,window_id,display_only:true}};
}
export async function begin(name,args,route,onStop,onShow,riskHint='',id=randomUUID(),task,title,ask,previous){
 const info=classify(name,args,route);
 // Chrome checks the actual focused document immediately before Enter.
 if(route==='Chrome'&&name==='press_key'&&/(^|[+])enter$/i.test(args.key))info.risk='';
 if(!info.risk&&riskHint)info.risk=riskHint;
 const base={route,id,task,title:displayTitle(title)||displayTitle(process.env.KEEBZY_TASK_TITLE),action:checkName(name)?name:'tool',...info};
 if(route==='Cua'&&args.physicalPointer===true)base.physicalPointer=true;
 if(route==='Cua'&&Number.isSafeInteger(args.hwnd)&&Number.isSafeInteger(args.pid)&&args.hwnd>0&&args.pid>0){base.hwnd=args.hwnd;base.pid=args.pid}
 if(route==='Cua'&&args.session?.startsWith?.('tc-'))base.transfer=args.session;
 const request={...base,op:'enter'};
 const preview=route==='Cua'&&name==='get_desktop_state'&&previewFor(previous,args);
 if(preview)request.windowAlternative=true;
 if(name==='vault_rename')request.rename=[args.vault,args.item,args.newTitle];
 if(ask)request.ownerForm=true;
 const reply=await dispatch(request,ask);
 // Scope selection is not a lease. Authorize the exact window independently
 // before the driver sees a single request. A refusal never takes this path.
 if(preview&&reply?.result==='window_only'){
  if(reply.authorizationEpoch!==previous.epoch||!previewFor(previous,args))
   throw Error('Window observation expired. Observe the target again.');
  const lease=await begin('get_window_state',{...preview,hwnd:preview.window_id},route,onStop,onShow,'',id,undefined,title);
  if(lease.options.authorizationEpoch!==previous.epoch||!previewFor(previous,args)){
   await lease.end(false);
   throw Error('Window observation changed. Observe the target again.');
  }
  return {...lease,preview,async verify(){
   await lease.verify();
   if(!previewFor(previous,args))throw Error('Window observation expired. Observe the target again.');
  }};
 }
 if(route==='Cua'&&name==='get_window_state'&&base.hwnd&&reply?.result==='target_changed'){
  const error=Error('Keebzy target_changed. No input sent. Call list_windows in the same session, then verify the intended window before continuing.');
  error.code='stale_window_observation';
  throw error;
 }
 const options=check(reply);
 if(!['passenger','copilot','autopilot'].includes(options.mode)||!options.modeKey||!options.modeIntegration||!options.authorizationEpoch){
  await dispatch({op:'cancel',id,route});throw Error('Controller upgrade required. No input sent.');
 }
 if(options.mode==='passenger'&&(!info.observe||info.input)&&name!=='end_session'){
  await dispatch({op:'cancel',id,route});check({result:'passenger'});
 }
 let closed=false,polling=false,timer,subject=info.site;
 const verify=async()=>{
  if(closed)return;
  const reply=check(await dispatch({op:'poll',id,route}));
  if(reply.authorizationEpoch!==options.authorizationEpoch||reply.generation!==options.generation||reply.mode!==options.mode||reply.modeKey!==options.modeKey||reply.modeSource!==options.modeSource)throw Error('Controller changed during dispatch. Stop and observe again.');
  if(reply.result==='show')onShow?.();
 };
 if(installed){
  timer=setInterval(async()=>{
   if(polling||closed)return;
   polling=true;
   try{await verify()}catch(e){if(!closed){clearInterval(timer);onStop(e)}}finally{polling=false}
  },175);timer.unref();
 }
 return {options,id,verify,input:info.input,
  async window(hwnd,pid,risk=''){
   if(!Number.isSafeInteger(hwnd)||!Number.isSafeInteger(pid)||hwnd<=0||pid<=0)throw Error('Window identity unavailable. Re-observe before acting.');
   if(hwnd===base.hwnd&&pid===base.pid&&risk===info.risk)return;
   check(await dispatch({...base,op:'target',hwnd,pid,site:'',risk}));
  },
  async confirm(risk){
   if(!risk||info.risk===risk)return;
   check(await dispatch({...base,op:'target',site:subject,risk}));
  },
  async target(url,risk=''){
   const site=origin(url);
   if((!site||site===subject)&&!risk)return;
   check(await dispatch({...base,op:'target',site,risk,hwnd:0,pid:0}));
   subject=site;
  },
  async end(ok){
   closed=true;clearInterval(timer);
   const r=await dispatch({op:ok?'leave':'failed',id,route,observe:info.observe});
   if(ok&&(check(r).generation!==options.generation||r.authorizationEpoch!==options.authorizationEpoch))throw Error('Controller changed. Result withheld. Never replay.');
  }};
}
// Run IDs are opaque and may contain colons. They are only compared in memory.
const runId=id=>typeof id==='string'&&id.length>0&&id.length<=512;
// Display facts from the same lookup: the thread title, its T3 environment for the
// open-thread link, and whether it is waiting on the owner's answer. Never authorization.
export let turnMeta={};
export function threadMeta(thread){
 const t=thread&&typeof thread==='object'?thread:{};
 const link=typeof t.link==='string'?t.link:'';
 const env=/^https:\/\/app\.t3\.codes\/threads\/([A-Za-z0-9_-]{1,64})\//.exec(link)?.[1];
 const meta={title:displayTitle(t.title),question:Number.isSafeInteger(t.pendingRequestCount)&&t.pendingRequestCount>0};
 if(env)meta.environment=env;
 return meta;
}
// The launcher can supply a scoped thread ID. Validate each UUID before
// interpolating the ID into the CLI command. Never accept this via bindThread.
const launcherUuid=new RegExp(threadField.pattern);
export function launcherThread(id){
 if(typeof id!=='string')return false;
 if(checkName(id))return true;
 const parts=id.split(':');
 return parts.length===4&&parts[0]==='thread'&&parts[1]==='project'&&
  launcherUuid.test(parts[2].replace(/^mcp%3A/i,''))&&launcherUuid.test(parts[3]);
}
// Query only the launcher-provided thread. Never derive an owner from foreground focus.
export async function currentTurn(){
 const thread=process.env.T3CODE_THREAD_ID;
 const cli=launcherPath();
 if(!launcherThread(thread)||!cli||!existsSync(cli)||!installed)return;
 try{
  const env={...process.env,KEEBZY_T3_LAUNCHER:cli,KEEBZY_T3_THREAD:thread};
  const command='""%KEEBZY_T3_LAUNCHER%" thread show "%KEEBZY_T3_THREAD%" --messages 0 --json"';
  const {stdout}=await run(process.env.ComSpec||'cmd.exe',['/d','/v:off','/s','/c',command],{windowsHide:true,windowsVerbatimArguments:true,timeout:4000,maxBuffer:65536,env,cwd:root});
  const r=JSON.parse(stdout);
  if(r.thread?.threadId===thread&&r.messages?.length===0){
   turnMeta=threadMeta(r.thread);
   const id=r.thread.activeRunId;
   if(id===null||runId(id))return id;
  }
 }catch{}
}

// Share only launcher observations. Wait outside the desk pipe so slow probes
// cannot occupy the connections used for Stop, lease checks and completion.
export async function sampleTurn(route,read=currentTurn,send=dispatch){
 const id=randomUUID(),started=performance.now();
 for(let pause=80;performance.now()-started<5000;pause=Math.min(400,pause*2)){
  let reply=await send({op:'probe',route,id});
  if(reply.result==='pending'){await sleep(pause);continue}
  if(reply.result==='lookup'){
   const turn=await read();
   if(turn!==null&&!runId(turn))return;
   reply=await send({op:'publish',route,id,turn,...(read===currentTurn?turnMeta:{})});
  }
  if(reply.result==='sample'&&(reply.turn===null||runId(reply.turn))&&
     Number.isSafeInteger(reply.age)&&reply.age>=0&&reply.age<5000)
   return {run:reply.turn,age:reply.age};
  return;
 }
}

// A quiet tool stream is not a completion signal. Bind the first observation
// to the call, and keep UI heartbeats independent of a slow T3 CLI lookup.
export class WorkInterval {
 constructor(route,{read,send=dispatch,now=()=>performance.now(),onWait,onEnd,onClear}={}){
  Object.assign(this,{route,read,send,now,onWait,onEnd,onClear});
 }
 async sample(){
  const at=this.now();
  if(this.read)return {run:await this.read(),at};
  const thread=process.env.T3CODE_THREAD_ID,cli=launcherPath();
  if(!installed||!cli||!existsSync(cli)||!launcherThread(thread))return;
  if(!launcherUuid.test(thread))return {run:await currentTurn(),at};
  const sample=await sampleTurn(this.route);
  if(sample)return {run:sample.run,at:Math.min(at,this.now()-sample.age)};
 }
 start(){
  this.waiting=null;
  const at=this.now();
  if(!this.anchor||at-this.anchor.at>=5000){
   const sample={at};
   this.anchor=sample;
   sample.result=this.sample().catch(()=>undefined);
  }
 }
 wait(id,target){
  const item={id,target,since:this.now(),checked:this.now(),busy:false};
  this.waiting=item;
  this.anchor?.result.then(sample=>{
   if(this.waiting===item&&sample?.run){
    item.run=sample.run;item.confirmed=item.checked=sample.at;
   }
  });
 }
 clear(){
  this.waiting=null;this.anchor=null;
  this.onClear?.();
 }
 finish(){
  this.waiting=null;this.anchor=null;
  this.onEnd?.();
  return this.send({op:'finish',id:'task',route:this.route});
 }
 disconnect(){
  this.clear();
  return this.send({op:'disconnect',id:'task',route:this.route});
 }
 async tick(){
  const item=this.waiting;
  if(!item||item.busy)return;
  item.busy=true;
  try{
   const age=this.now()-(item.confirmed??item.since);
   if(age>=20000&&this.now()-item.since>=20000){this.clear();return}
   // Leave the desk's original 20s lease intact when there is no launcher.
   // Once verification goes stale, let the last 8s renewal expire naturally.
   // Post-call liveness is display-only. It cannot renew input authority.
   const op=item.run&&age<=12000?'thinking':'status';
   const r=await this.send({op,id:item.id,route:this.route});
   if(this.waiting!==item)return;
   if(!['ok','show'].includes(r?.result)){this.clear();return}
   if(item.ended){await this.finish();return}
   this.onWait?.(item.target,r.result==='show');
   if(item.run&&!item.probing&&this.now()-item.checked>=7000){
    item.probing=true;item.checked=this.now();
    this.sample().then(sample=>{
     if(this.waiting!==item||sample?.run===undefined)return;
     if(sample.run===item.run)item.confirmed=sample.at;
     else if(sample.run===null||runId(sample.run))item.ended=true;
    }).catch(()=>{}).finally(()=>{item.probing=false});
   }
  }catch{if(this.waiting===item)this.clear()}
  finally{item.busy=false}
 }
}
