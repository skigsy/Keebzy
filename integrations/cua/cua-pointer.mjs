// Screen geometry comes only from the matching successful Cua capture. No image cache.
import {createHash} from 'node:crypto';
import {spawn,spawnSync} from 'node:child_process';
import {existsSync,readFileSync} from 'node:fs';
import {createInterface} from 'node:readline';
import path from 'node:path';
import {unpackStep,displayTitle} from './desk.mjs';

// A page snapshot cannot show Chrome's own notice. This is a diagnostic only.
// Never turn arbitrary web text, an OK label or a partial tree into authorization.
export function chromeNotice(state,args){
 if(state?.app_name!=='chrome.exe'||typeof state.window_title!=='string'||!state.window_title.endsWith(' - Google Chrome')||
    !Number.isSafeInteger(state.pid)||!Number.isSafeInteger(state.window_id)||
    !args||state.pid!==args.pid||state.window_id!==args.window_id||
    args.query||args.since||args.tree_format!=='elements'||state.tree_format!=='elements'||
    state.truncated!==false||state.elements_complete!==true||state.total_element_count!==2||state.returned_element_count!==2||!Array.isArray(state.elements)||state.elements.length!==2)return;
 const [text,button]=state.elements;
 if(!text||!button||text.role!=='Text'||text.is_password||button.is_password||button.role!=='Button'||
    !button.enabled||button.label!=='OK'||typeof button.element_token!=='string'||!button.element_token||!Array.isArray(button.actions)||!button.actions.includes('invoke')||
    text.label!=='The password you just used was found in a data breach. Google Password Manager recommends changing your password now.')return;
 return 'Chrome shows a password exposure notice above the page. The only control is OK. Check the actual native window and task authorization. For a known public demo with explicit authorization to acknowledge this notice, use one normal background click on that OK and verify the window and original page. Never change protections, handle other prompts, or replay a page action based on this hint.';
}

const bounded=(n,fallback,min,max)=>Number.isInteger(n)?Math.min(max,Math.max(min,n)):fallback;
const session=p=>p.session??'';
// Symmetric acceleration and braking over the first and last tenth.
// A constant-speed middle limits displacement between desktop frames.
function glide(t){
 const ramp=.1,q=Math.min(t,1-t);
 const eased=(q<ramp?q*q/(2*ramp):q-ramp/2)/(1-ramp);
 return t<=.5?eased:1-eased;
}
export class CuaMotion {
 #captures=new Map();
 #desktops=new Set();
 #manual=new Set();
 #settings=new Map();
 clear(){this.#desktops.clear();this.#manual.clear();this.#captures.clear();this.#settings.clear()}
 observe(name,p,result){
  const key=session(p);
  if(name==='set_agent_cursor_enabled'){
   if(this.#manual.size>=32&&!this.#manual.has(key))this.#manual.delete(this.#manual.values().next().value);
   this.#manual.add(key);
  }
  if(name==='end_session'||name==='start_session'){
   this.#desktops.delete(key);this.#manual.delete(key);this.#captures.delete(key);this.#settings.delete(key);
  }
  if(name==='end_session')return;
  if(name==='get_desktop_state'){
   this.#captures.clear(); // One shared Windows desktop, even across Cua sessions.
   const {capture_id,screen_width:w,screen_height:h,screenshot_width:sw,screenshot_height:sh,display}=result??{};
   this.#captures.delete(key);
   if(display!=='primary'||!capture_id||![w,h,sw,sh].every(v=>Number.isInteger(v)&&v>0&&v<=65536))return;
   if(this.#captures.size>=32)this.#captures.delete(this.#captures.keys().next().value);
   if(this.#desktops.size>=32)this.#desktops.delete(this.#desktops.values().next().value);
   this.#desktops.add(key);
   this.#captures.set(key,{capture_id,w,h,sw,sh,at:performance.now()});
  }
  if(!['start_session','set_agent_cursor_motion','set_agent_cursor_enabled'].includes(name))return;
  const prev=this.#settings.get(key)??{};
  const m=name==='start_session'?p.cursor_motion:name==='set_agent_cursor_motion'?p:null;
  if(this.#settings.size>=32&&!this.#settings.has(key))this.#settings.delete(this.#settings.keys().next().value);
  this.#settings.set(key,{
   duration:m?.glide_duration_ms??prev.duration,dwell:m?.dwell_after_click_ms??prev.dwell,
   ripple:m?.effects?.ripple??prev.ripple,enabled:p.enabled??p.cursor_enabled??prev.enabled
  });
 }
 // Visual eligibility is never authorization. Check every physical step before
 // dispatch, including later steps and desktop operations with no visible marker.
 validate(name,p){
  const steps=name==='run_steps'?(p.steps??[]).map(unpackStep):[{tool:name,args:p}];
  const f=this.#captures.get(session(p));
  let physical=false,unverifiedSelection=false;
  for(const {tool,args:a} of steps){
   // A posted Ctrl+A may type a literal "a" in a Win32 editor. Never let
   // a later write depend on that selection in an unobservable batch.
   if(unverifiedSelection&&tool==='type_text')
    throw Error('Verify the selection before typing or use set_value on the exact field. No input sent.');
   if(tool==='press_key'||tool==='hotkey'){
    const keys=tool==='hotkey'?a.keys:[...(Array.isArray(a.modifiers)?a.modifiers:[]),a.key];
    if((a.target?.kind??p.target?.kind??a.scope??p.scope)!=='desktop'&&
       (a.delivery_mode??p.delivery_mode)!=='foreground'&&Array.isArray(keys)&&
       /^(?:ctrl|control)\+a$/i.test(keys.join('+')))unverifiedSelection=true;
   }
   if(!/^(click|double_click|right_click|scroll|drag|move_cursor|type_text|hotkey|press_key|set_value)$/.test(tool))continue;
   const ref=a.target??p.target;
   if(a.session!=null&&a.session!==session(p))throw Error('Conflicting step session. No input sent.');
   if((ref?.kind??a.scope??p.scope)!=='desktop'){
    // Window capture IDs are bound & consumed by Cua itself.
    if((a.capture_id!=null||p.capture_id!=null)&&!(a.window_id??ref?.window_id??p.window_id))
     throw Error('Capture reference needs an exact window or desktop target. No input sent.');
    if(!a.element_token&&!(a.window_id??ref?.window_id??p.window_id)&&
       (a.x!=null||a.y!=null||tool==='drag'||/^(type_text|press_key|hotkey|scroll)$/.test(tool)))
     throw Error('Choose a verified window ID or an explicit desktop target. No input sent.');
    continue;
   }
   const id=a.capture_id??p.capture_id;
   if(!f||performance.now()-f.at>60000||(ref?.display_id??'primary')!=='primary'||id!=null&&id!==f.capture_id||a.from_zoom)
    throw Error('Fresh primary desktop capture required for this session. No input sent.');
   // Native move_cursor binds to the current session image and rejects a
   // capture_id field. Catch that before any intermediate moves can run.
   if(tool==='move_cursor'&&('capture_id' in a||'capture_id' in p))
    throw Error('move_cursor uses the current primary desktop capture. Omit capture_id for this tool. No input sent.');
   if(a.element_token||a.pid!=null||a.window_id!=null||ref&&(a.scope!=null||ref.pid!=null||ref.window_id!=null))
    throw Error('Conflicting desktop target. No input sent.');
   const point=(x,y)=>{
    if(!Number.isInteger(x)||x<0||x>=f.sw||!Number.isInteger(y)||y<0||y>=f.sh)
     throw Error('Point outside the current desktop capture. No input sent.');
   };
   if(tool==='drag'){point(a.from_x,a.from_y);point(a.to_x,a.to_y)}
   else if(a.x!=null||a.y!=null||/click|move_cursor/.test(tool))point(a.x,a.y);
   physical=true;
  }
  return physical;
 }
 // Keep the complete physical target list separate from visual waypoints.
 // A hidden cursor, keyboard-first batch or disabled movement must not skip it.
 checkPoints(name,p){
  const f=this.#captures.get(session(p));
  if(!f)throw Error('Missing desktop capture. No input sent.');
  const result=[f.w,f.h];
  const add=(x,y)=>{
   if(!Number.isInteger(x)||!Number.isInteger(y)||x<0||y<0||x>=f.sw||y>=f.sh)
    throw Error('Invalid physical target. No input sent.');
   result.push(Math.min(f.w-1,Math.round(x*f.w/f.sw)),Math.min(f.h-1,Math.round(y*f.h/f.sh)));
  };
  const steps=name==='run_steps'?p.steps.map(unpackStep):[{tool:name,args:p}];
  for(const {tool,args:a} of steps){
   if((a.target?.kind??p.target?.kind??a.scope??p.scope)!=='desktop')continue;
   if(tool==='drag'){add(a.from_x,a.from_y);add(a.to_x,a.to_y)}
   else if(a.x!=null||a.y!=null)add(a.x,a.y);
   if(result.length>258)throw Error('Split desktop work at 128 points and reobserve. No input sent.');
  }
  return result;
 }
 consume(p){this.#captures.delete(session(p))}
 desktop(p){return this.#desktops.has(session(p))}
 manual(p){return this.#manual.has(session(p))}
 // Approach ordinary physical targets with real Cua move-only steps. Preserve
 // the original action and its capture token for the verified endpoint.
 approach(name,p){
  const f=this.#captures.get(session(p));
  if(!f||this.manual(p)||name==='run_steps'&&p.steps?.length!==1)return;
  const {tool,args:a}=name==='run_steps'?unpackStep(p.steps[0]):{tool:name,args:p};
  if(!['click','right_click','double_click','move_cursor','drag','scroll'].includes(tool))return;
  const x=tool==='drag'?a.from_x:a.x,y=tool==='drag'?a.from_y:a.y;
  if(!Number.isInteger(x)||!Number.isInteger(y))return;
  return ([px,py])=>{
   const sx=px*f.sw/f.w,sy=py*f.sh/f.h;
   const dist=Math.hypot(x-sx,y-sy);
   if(dist<4||sx<0||sy<0||sx>=f.sw||sy>=f.sh)return;
   // Plan in display pixels, since screenshot scale changes the apparent
   // jump size. Limit to one move-only driver batch. Short eased ramps at
   // each end keep the peak velocity below a full smoothstep's midpoint.
   const pixels=Math.hypot(x*f.w/f.sw-px,y*f.h/f.sh-py);
   const count=Math.min(54,Math.max(24,Math.ceil(pixels/4.5)));
   const gap=Math.min(10,Math.max(4,Math.round(262/count)));
   const steps=[],points=[];
   for(let i=1;i<=count;i++){
    const u=glide(i/count);
    const ax=Math.min(f.sw-1,Math.round(sx+(x-sx)*u)),ay=Math.min(f.sh-1,Math.round(sy+(y-sy)*u));
    steps.push({tool:'move_cursor',args:{target:{kind:'desktop',display_id:'primary'},x:ax,y:ay}});
    points.push(Math.min(f.w-1,Math.round(ax*f.w/f.sw)),Math.min(f.h-1,Math.round(ay*f.h/f.sh)));
   }
   return {approach:true,params:{session:p.session,steps,delay_ms:gap},points};
  };
 }
 // Keep a final ordinary click separate until the move-only path has landed.
 // Never split checks, explicit waits, tokens or batches with other effects.
 sequence(p,start){
  const last=p.steps?.at(-1);
  if(last?.tool!=='click')return this.sweep(p,start);
  if(p.steps.length<2||p.steps.length>5)return;
  const moves=p.steps.slice(0,-1);
  const path=this.sweep({...p,steps:[...moves,{...last,tool:'move_cursor'}]},start);
  if(!path)return;
  path.approach=true;
  path.final={...p,steps:[last]};
  return path;
 }
 sweep(p,start){
  const f=this.#captures.get(session(p));
  if(!f||this.manual(p)||!Array.isArray(p.steps)||p.steps.length<2||p.steps.length>5||
     !Number.isInteger(p.delay_ms??260)||(p.delay_ms??260)<150||p.delay_ms>500||
     Object.keys(p).some(k=>!['steps','delay_ms','session'].includes(k))||
     !start.every(Number.isInteger)||start[0]<0||start[1]<0||start[0]>=f.w||start[1]>=f.h)return;
  const n=Math.min(Math.floor(60/p.steps.length),Math.round((p.delay_ms??260)/8));
  let sx=start[0]*f.sw/f.w,sy=start[1]*f.sh/f.h;
  const steps=[],points=[];
  for(const step of p.steps){
   if(step?.tool!=='move_cursor'||Object.keys(step).some(k=>k!=='tool'&&k!=='args'))return;
   const a=step.args;
   if(a?.target?.kind!=='desktop'||a.target.display_id!=='primary'||
      Object.keys(a.target).length!==2||Object.keys(a).some(k=>!['x','y','target'].includes(k))||
      !Number.isInteger(a.x)||!Number.isInteger(a.y)||a.x<0||a.y<0||a.x>=f.sw||a.y>=f.sh)return;
   for(let i=1;i<=n;i++){
    const u=glide(i/n);
    const x=Math.min(f.sw-1,Math.round(sx+(a.x-sx)*u)),y=Math.min(f.sh-1,Math.round(sy+(a.y-sy)*u));
    steps.push({tool:'move_cursor',args:{target:a.target,x,y}});
    points.push(Math.round(x*f.w/f.sw),Math.round(y*f.h/f.sh));
   }
   sx=a.x;sy=a.y;
  }
  return {params:{...p,steps,delay_ms:Math.max(6,Math.round((p.delay_ms??260)/n)-2)},points};
 }
 visual(name,p,options={}){
  const color=['Blue','Teal','Violet'].includes(options.edgeColor)?options.edgeColor:'Gold';
  let mode=color;
  if(typeof options.source==='string'&&/^[a-z0-9-]{1,24}$/.test(options.source)){
   const hex=/^#[0-9a-f]{6}$/i.test(options.colorHex)?options.colorHex:'';
   const title=displayTitle(options.taskTitle);
   mode+=':'+options.source+(hex||title?':'+hex:'');
   // Renderer stdin is space-delimited. Keep display metadata out of argv and logs.
   if(title)mode+=':'+Buffer.from(title,'utf8').toString('base64');
  }
  // Observation can start the frame. UIA work never requires a screenshot.
  if(['list_windows','get_window_state','get_desktop_state'].includes(name))
   return [name==='get_desktop_state'||options.compact?-1:-2,-1,0,0,options.reduced?0:1,240,mode,0];
  // Let the native driver reject incompatible legacy fields without
  // consuming a valid capture in the renderer or showing a false action.
  const candidate=name==='run_steps'?unpackStep(p.steps?.[0]).args:p;
  if(candidate?.target&&(candidate.scope!=null||candidate.pid!=null||candidate.window_id!=null))return;
  const plan=this.plan(name,p,options);
  if(plan&&!this.manual(p)){
   plan[6]=mode;
   // The old visual duration is irrelevant to a native pointer. Send zero for
   // reduced motion, otherwise one plus the driver's minimum inter-step gap.
   plan[4]=options.reduced?0:1+(name==='run_steps'?bounded(p.delay_ms,0,0,2000):0);
   return plan;
  }
  const steps=name==='run_steps'&&Array.isArray(p.steps)?p.steps.map(unpackStep):[{tool:name,args:p}];
  if(!steps.some(s=>/^(click|double_click|right_click|move_cursor|scroll|drag|type_text|set_value|press_key|hotkey)$/.test(s.tool)))return;
  // Keyboard, accessibility and unknown geometry must not invent pointer motion.
  const detached=!this.manual(p)&&steps.every(({args:a})=>
   (a.target?.kind??a.scope??p.scope)!=='desktop'&&(a.delivery_mode??p.delivery_mode)!=='foreground'&&!p.foreground_fallback);
  const click=detached&&steps.length===1&&/click/.test(steps[0].tool);
  return [detached?-2:-1,-1,0,0,options.reduced?0:1,detached?600:230,mode,click?1:0];
 }
 plan(name,p,options={}){
  // Keep the original batch intact. Only its first action gets a preflight.
  // The renderer can follow later points only when Windows actually arrives there.
  const {tool,args}=name==='run_steps'?unpackStep(p.steps?.[0]):{tool:name,args:p};
  if(!['click','double_click','right_click','move_cursor','scroll','drag'].includes(tool))return;
  const target=args.target??p.target;
  if((target?.kind??args.scope??p.scope)!=='desktop'||(target?.display_id??'primary')!=='primary')return;
  const key=session(p),s=this.#settings.get(key)??{},f=this.#captures.get(key);
  if(s.enabled===false||!f||args.element_token)return;
  const id=args.capture_id??p.capture_id;
  if(id!=null&&id!==f.capture_id)return;
  const {x,y}=tool==='drag'?{x:args.from_x,y:args.from_y}:args;
  if(!Number.isFinite(x)||!Number.isFinite(y)||x<0||x>=f.sw||y<0||y>=f.sh)return;
  const px=Math.min(f.w-1,Math.round(x*f.w/f.sw)),py=Math.min(f.h-1,Math.round(y*f.h/f.sh));
  const path=[];
  let consume=tool!=='move_cursor'&&id!=null,click=/click$/.test(tool);
  if(name==='run_steps'){
   for(const raw of p.steps.slice(1,65)){
    const {tool:kind,args:step}=unpackStep(raw);
    const dest=step?.target??p.target;
    if(!['move_cursor','click','double_click','right_click'].includes(kind)||
       (dest?.kind??step.scope??p.scope)!=='desktop'||(dest?.display_id??'primary')!=='primary'||
       step.element_token||(step.session!=null&&step.session!==key)||
       (step.capture_id!=null&&step.capture_id!==f.capture_id))break;
    if(!Number.isFinite(step.x)||!Number.isFinite(step.y)||step.x<0||step.x>=f.sw||step.y<0||step.y>=f.sh)break;
    const nx=Math.min(f.w-1,Math.round(step.x*f.w/f.sw)),ny=Math.min(f.h-1,Math.round(step.y*f.h/f.sh));
    path.push(nx,ny);
    click=kind!=='move_cursor';
    if(click&&step.capture_id!=null)consume=true;
   }
  }
  if(consume)this.#captures.delete(key);
  return [px,py,f.w,f.h,options.reduced?0:bounded(s.duration||undefined,680,150,2500),
   bounded(s.dwell,550,0,900),['Blue','Teal','Violet'].includes(options.edgeColor)?options.edgeColor:'Gold',
   click&&s.ripple!=='off'&&s.ripple!==false?1:0,...path];
 }
}

// A verified delivery coordinate is stronger than a guessed midpoint. Only
// driver-generated position fields are accepted. Never pass UI text to the renderer.
export function reportedPoint(first,binding){
 if(!binding||!first?.ok||!first.message||!binding.bounds)return;
 const {pid,hwnd,frame,bounds:b}=binding;
 const win=first.target?.window;
 if(!win||win.pid!==pid||win.window_id!==hwnd)return;
 const match=/^Sent, effect not verified: (?:Performed UIA Invoke on \[\d+\] \(screen \((-?\d+),(-?\d+)\)\)\.|Posted click on Chromium element \[\d+\] at screen \((-?\d+),(-?\d+)\) \(background,)/.exec(first.message);
 if(!match)return;
 const x=Number(match[1]??match[3]),y=Number(match[2]??match[4]);
 const fields=[pid,hwnd,x,y,b.x,b.y,b.width,b.height];
 if(!fields.every(Number.isSafeInteger)||x<b.x||y<b.y||x>=b.x+b.width||y>=b.y+b.height)return;
 if(frame&&(x<frame.x||y<frame.y||x>=frame.x+frame.w||y>=frame.y+frame.h))return;
 if(frame&&[frame.x,frame.y,frame.w,frame.h].every(Number.isSafeInteger)&&
    frame.w>=6&&frame.h>=6&&frame.w<=b.width*0.78&&frame.h<=b.height*0.78&&
    frame.w*frame.h<=b.width*b.height*0.5&&
    frame.x>=b.x-4&&frame.y>=b.y-4&&frame.x+frame.w<=b.x+b.width+4&&frame.y+frame.h<=b.y+b.height+4){
  fields.push(frame.x,frame.y,frame.w,frame.h);
 }
 return fields;
}

// A warm renderer spans the same verified work interval as the controller.
// Only one action may own the real cursor. Never queue an input for later replay.
export class DesktopVisual {
 constructor(root,recovery){
  this.root=root;
  if(recovery){
   this.recovery=recovery.executable;this.blocked=recovery.blocked;this.pin=recovery.sha256;
  }
 }
 record(event,pid,code){
  if(!this.recovery)return;
  if(createHash('sha256').update(readFileSync(this.recovery)).digest('hex')!==this.pin)throw Error('Recovery pin changed');
  const args=['presence-event','cua-renderer',event];
  if(Number.isInteger(pid))args.push('--pid',String(pid));
  if(Number.isInteger(code))args.push('--exit-code',String(code>>>0));
  spawnSync(this.recovery,args,{windowsHide:true,stdio:'ignore',timeout:4000});
 }
 stop(){
  const child=this.child;
  this.child=null;this.busy=false;
  clearInterval(this.timer);
  clearTimeout(this.recover);
  if(child&&child.exitCode===null)child.kill();
 }
 // Overlap cold .NET startup with the driver handshake. Until start() sends a
 // command, the renderer only receives heartbeats and draws nothing.
 warm(gate){
  if(this.child||this.recover||this.recovery||gate?.result!=='ok'||gate.busy||gate.scopedPause!==false||
     !gate.modeKey||!gate.modeIntegration||!['autopilot','copilot'].includes(gate.mode))return;
  this.until=Date.now()+2000;
  this.startRenderer();
 }
 startRenderer(){
  if(this.blocked&&existsSync(this.blocked))throw Error('Desktop presence is down after repeated renderer failures. Check the configured recovery service.');
  const child=this.child=spawn(path.join(this.root,'T3CuaDesktop.exe'),[],{windowsHide:true,stdio:['pipe','pipe','ignore']});
  this.lines=createInterface({input:child.stdout})[Symbol.asyncIterator]();
  const failed=(event,code)=>{
   if(this.child!==child)return;
   const active=this.until>Date.now();
   this.stop();this.record(event,child.pid,code);
   if(!active||!this.recovery||(this.blocked&&existsSync(this.blocked)))return;
   // Replace only the renderer. A fresh observation owns any new visible work.
   this.recover=setTimeout(()=>{
    if(this.child||existsSync(path.join(this.root,'desk','hold')))return;
    this.until=Date.now()+7000;
    try{this.startRenderer()}catch{}
   },1000);
   this.recover.unref();
  };
  child.once('spawn',()=>this.record('started',child.pid));
  child.once('error',()=>failed('launch-failed'));
  child.once('close',code=>{
   if(code===0||code===2){if(this.child===child)this.stop();return}
   failed('exited',code);
  });
  child.stdin.on('error',()=>{});
  this.timer=setInterval(()=>{
   if(this.child!==child)return;
   if(Date.now()>this.until)this.stop();
   else child.stdin.write('beat\n');
  },300);
  this.timer.unref();
  this.rendererHung=()=>failed('unresponsive');
 }
 wait(){
  // A successful poll must never shorten the post-action display window.
  if(this.child&&!this.busy)this.until=Math.max(this.until,Date.now()+7000);
 }
 startWindow(plan,{pid,hwnd}){
  if(!Number.isSafeInteger(pid)||pid<=0||!Number.isSafeInteger(hwnd)||hwnd<=0)
   throw Error('Read an exact window ID and PID from list_windows first.');
  return this.start(plan,'window',[pid,hwnd]);
 }
 start(plan,kind='begin',checks){
  if(this.busy)throw Error('Desktop control is already active. No input sent. Re-observe after the current action.');
  if(!this.child){
   clearTimeout(this.recover);
   this.startRenderer();
  }
  const child=this.child,lines=this.lines;
  this.busy=true;this.until=Date.now()+62000;
  const stop=()=>{if(this.child===child)this.stop()};
  const expect=async value=>{
   const timer=setTimeout(()=>{if(this.child===child)this.rendererHung()},2500);
   try{
    const [status,...fields]=String((await lines.next()).value).split(' ');
    if((kind==='window'||kind==='observe')&&(status!==value||this.child!==child)){
     if(status==='stale')throw Error('Window changed during capture. Discard the old state and read this window again.');
     throw Error('Desktop observation interrupted. No fresh state returned. Earlier input may have succeeded. Re-observe the exact target. Never replay uncertain input.');
    }
    if(status==='changed')throw Error('Desktop changed since capture. No input sent. Take a fresh primary capture and verify the target.');
    if(status!==value||this.child!==child)
     throw Error('Desktop interrupted or changed. No input sent. Re-observe before acting.');
    if(value==='ready'&&this.readyPid!==child.pid){this.readyPid=child.pid;this.record('ready',child.pid)}
    return fields.map(Number);
   }finally{clearTimeout(timer)}
  };
  child.stdin.write(kind+' '+plan.join(' ')+(checks?' | '+checks.join(' '):'')+'\n');
  return {
   prepare:async (lease,interpolate,travel)=>{
    const [x,y,allow]=await expect('ready');
    const path=allow===1?interpolate?.([x,y]):undefined;
    await lease.verify();
    if(this.child!==child)throw Error('Control interrupted before dispatch.');
    child.stdin.write((path?'go '+path.points.join(' '):'go')+'\n');
    await expect('go');
    if(path?.approach){
     await travel(path.params);
     await lease.verify();
     if(this.child!==child)throw Error('Control interrupted during movement. No click sent.');
     child.stdin.write('land\n');
     const timer=setTimeout(stop,2500);
     try{
      if((await lines.next()).value!=='landed'||this.child!==child)
       throw Error('Desktop target or focus changed during movement. Original action withheld. Reobserve.');
     }finally{clearTimeout(timer)}
     return path.final;
    }
    return path?.params;
   },
   finish:async (result,binding)=>{
    if(kind==='window'){
     if(this.child!==child)throw Error('Window verification interrupted. Reobserve the target.');
     child.stdin.write('seen\n');
     await expect('stable');
    }
    if(this.child!==child)return;
    const first=result?.steps?.[0]??result;
    if(first?.ok===false||result?.ok===false||result?.executed===0||result?.isError||first?.effect==='refused'||first?.committed==='not_committed')return stop();
    this.busy=false;this.until=Date.now()+7000;
    const pin=plan[0]===-2&&plan[7]?reportedPoint(first,binding):null;
    child.stdin.write((pin?'hit '+pin.join(' '):'hit')+'\n');
   },
   stop
  };
 }
}
