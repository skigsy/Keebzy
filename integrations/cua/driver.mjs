// Optional Windows driver for an enrolled controller. Selection belongs to
// the installer. MCP arguments never choose a binary or an execution mode.
import {createHash,randomUUID} from 'node:crypto';
import {readFileSync} from 'node:fs';

export const pinned = Object.freeze({
  '0.73.7':'343d6e7667e2851e3c914c43bbdc9589220c9369e686665595c49f868e185042',
  '0.82.1':'ce5be93497ad92237f498353d86e055f5b4ffe8e19e0f61d85c25346d644b743'
});
// Keep all matches for disambiguation, but never echo an unfiltered driver list.
export function matchingWindows(windows,title,pid,id){
  if(id!==undefined&&(!Number.isSafeInteger(id)||id<=0||!Number.isSafeInteger(pid)||pid<=0))
    throw Error('Use the observed PID and window ID together.');
  return windows.filter(w=>w.title===title&&(pid==null||w.pid===pid)&&(id===undefined||w.window_id===id));
}
export function checkedDriver(path,version) {
  const digest=createHash('sha256').update(readFileSync(path)).digest('hex');
  if(digest!==pinned[version])throw Error('Unrecognized driver build. No session started.');
  return [path,'mcp',...(version==='0.82.1'?['--legacy-mcp']:[])];
}
export function driverCommand(profile){
  if(profile.version!=='0.73.7'||Object.hasOwn(profile,'trial'))throw Error('Unqualified driver version.');
  return checkedDriver(profile.driver,profile.version);
}

const actions=new Set(['click','double_click','right_click','move_cursor','drag','scroll','press_key','hotkey','type_text','set_value']);
const allowed=new Set([...actions,'list_windows','get_window_state','get_desktop_state','get_screen_size','bring_to_front',
  'clipboard_read','clipboard_write','start_session','end_session','get_session','run_steps',
  'get_agent_cursor_state','set_agent_cursor_enabled','set_agent_cursor_motion','set_agent_cursor_theme','set_agent_cursor_badge']);
export const vaultSections=Object.freeze({favorites:'Favorites',all_items:'All Items',watchtower:'Watchtower'});
export const vaultTool={name:'vault_navigate',
 description:'Select a standard 1Password sidebar section. Autopilot proceeds without a prompt. Copilot requires one owner decision. Use a window from list_windows. No screenshots, secrets, editing, unlock or item enumeration. Do not retry denied access.',
 inputSchema:{type:'object',additionalProperties:false,required:['pid','window_id','section'],properties:{
  pid:{type:'integer',minimum:1},window_id:{type:'integer',minimum:1},section:{type:'string',enum:Object.keys(vaultSections)},session:{type:'string',maxLength:256}}}};
export function vaultSection(state,args){
 const name=vaultSections[args.section];
 if(!name||state?.pid!==args.pid||Number(state.window_id)!==args.window_id||state.truncated||state.degraded||
    !Array.isArray(state.elements)||state.elements_complete!==true)return;
 const hits=state.elements.filter(e=>e.label===name);
 if(hits.length!==1)return;
 const item=hits[0];
 if(!['TabItem','ListItem','TreeItem','RadioButton'].includes(item.role)||item.enabled!==true||item.is_password!==false||
    typeof item.selected!=='boolean'||!item.element_token)return;
 return {token:item.element_token,selected:item.selected};
}
export async function selectVaultSection(args,local){
 const {pid,window_id,section,session}=args;
 const inspect=async()=>vaultSection(await local('get_window_state',{pid,window_id,session,
   query:vaultSections[section],tree_format:'elements',include_accessibility_tree:true,include_screenshot:false}),args);
 const target=await inspect();
 if(!target)throw Error('The requested sidebar section could not be uniquely verified. No click sent.');
 if(!target.selected){
  const result=await local('run_steps',{pid,window_id,session,foreground_fallback:false,
    steps:[{tool:'click',args:{element_token:target.token,delivery_mode:'background'}}]});
  if(!result?.ok||result.executed!==1||!(await inspect())?.selected)
   throw Error('Vault navigation unverified. Never repeat automatically.');
 }
 return vaultSections[section];
}
// Only explicitly named, non-secret titles are accepted. Keep the UIA
// projection local. This tool never lists, unlocks, copies or returns a value.
const titleField={type:'string',minLength:1,maxLength:80};
export const renameTool={name:'vault_rename',
 description:'Rename the selected item in an unlocked 1Password window. Autopilot proceeds without a prompt. Copilot requires one owner decision. Pass non-secret titles only. Verify the window with list_windows. No item lookup, reveal, unlock or other edits. Never repeat a possible save.',
 inputSchema:{type:'object',additionalProperties:false,required:['pid','window_id','vault','item','newTitle'],properties:{
  pid:{type:'integer',minimum:1},window_id:{type:'integer',minimum:1},vault:titleField,item:titleField,newTitle:titleField,
  session:{type:'string',maxLength:256}}}};
function validRename(args){
 const names=[args.vault,args.item,args.newTitle];
 return names.every(s=>typeof s==='string'&&s.length<=80&&s.trim()===s&&/^[\p{L}\p{N}][\p{L}\p{M}\p{N} ._@()+-]*$/u.test(s))&&
   new Set(names.map(s=>s.normalize('NFKC').toLowerCase())).size===3;
}
export async function renameVaultItem(args,local){
 if(!permitted('vault_rename',args))throw Error('Invalid title request.');
 const {pid,window_id,session,vault,item,newTitle}=args,base={pid,window_id,session};
 const query=[vault,item,newTitle,'Title','Edit','Save','Unlock','Sign in','Dialog'].join('|');
 let sent=false,identity;
 const uncertain='Title change unverified. Inspect the item before any further action. Never replay.';
 function requireMatch(ok){
  if(!ok)throw Error(sent?uncertain:'Select the exact item in its vault. A unique editable title could not be verified. No input sent.');
 }
 async function view(stage){
  const state=await local('get_window_state',{...base,tree_format:'elements',query,
   max_elements:500,include_accessibility_tree:true,include_screenshot:false});
  requireMatch(state?.pid===pid&&state.window_id===window_id&&state.elements_complete===true&&!state.degraded&&
    !state.truncated&&Array.isArray(state.elements)&&!state.screenshot);
  const rows=state.elements,byId=new Map(rows.map(r=>[r.element_index,r]));
  requireMatch(byId.size===rows.length&&rows.every(r=>Number.isSafeInteger(r.element_index))&&
    !rows.some(r=>r.role==='Dialog'||/^(Unlock|Sign in)$/i.test(r.label)));
  function under(row,name,role){
   for(let i=0;i<25;i++){
    row=byId.get(row.parent_index);
    if(!row)return false;
    if(row.label===name&&row.role===role)return true;
   }
   return false;
  }
  function one(match){
   const hits=rows.filter(match);
   requireMatch(hits.length===1&&hits[0].enabled===true&&hits[0].is_password!==true);
   return hits[0];
  }
  const selected=(name,group)=>{
   const row=one(r=>r.role==='ListItem'&&under(r,group,'List')&&r.label===name);
   requireMatch(row.selected===true);
   return row;
  };
  const saved=stage==='saved',editing=stage==='edit'||stage==='save';
  const owner=selected(vault,'Vaults'),record=selected(saved?newTitle:item,'Items');
  requireMatch(!rows.some(r=>r.role==='ListItem'&&under(r,'Items','List')&&r!==record&&
   (r.selected||r.label===newTitle||r.label===item)));
  // An index can be recycled as the user switches items. Require a stable
  // UI Automation identity for the item before any edit.
  const runtime=record.runtime_id;
  const runtimeKey=Array.isArray(runtime)&&runtime.length&&runtime.every(Number.isSafeInteger)||
    typeof runtime==='string'&&runtime.trim();
  const automation=record.automation_id;
  requireMatch(runtimeKey||typeof automation==='string'&&automation.trim()&&
    rows.filter(r=>r.automation_id===automation).length===1);
  const pair=JSON.stringify([owner.runtime_id??owner.element_index,runtimeKey?['runtime',runtime]:['automation',automation]]);
  identity??=pair;
  requireMatch(identity===pair);
  const scope=editing?'Edit item':'Item details';
  const panel=one(r=>r.role==='Group'&&r.label===scope);
  const inside=r=>under(r,panel.label,'Group');
  if(editing){
   const title=one(r=>inside(r)&&r.role==='Edit'&&/^(Item title|Title)$/.test(r.label));
   requireMatch(title.is_password===false&&title.value===(stage==='save'?newTitle:item));
   if(stage==='edit')return title.element_token;
  }else one(r=>inside(r)&&r.role==='Text'&&r.label===(saved?newTitle:item));
  if(!saved)return one(r=>inside(r)&&r.role==='Button'&&r.label===(editing?'Save':'Edit')).element_token;
 }
 async function click(stage){
  const token=await view(stage);
  requireMatch(typeof token==='string'&&!!token);
  sent=true;
  const r=await local('run_steps',{...base,foreground_fallback:false,
    steps:[{tool:'click',args:{element_token:token,delivery_mode:'background'}}]});
  requireMatch(r?.ok&&r.executed===1);
 }
 await click('before');
 const token=await view('edit');
 requireMatch(typeof token==='string'&&!!token);
 const r=await local('set_value',{...base,element_token:token,delivery_mode:'background',value:newTitle});
 requireMatch(r?.ok===true&&r.committed!=='not_committed');
 await click('save');
 await view('saved');
 return {verified:true};
}

// Only a response to this connection's outstanding server request can win.
// Tool arguments, conversation messages and transcript text are never decisions.
export function ownerForm(send){
 let pending;
 return {
  ask(message,decide){
   if(pending)throw Error('An owner decision is pending.');
   const id=randomUUID();
   pending={id,decide};
   send({jsonrpc:'2.0',id,method:'elicitation/create',params:{mode:'form',message,
    requestedSchema:{type:'object',properties:{approve:{type:'string',title:'Approve once',enum:['once']}},required:['approve']}}});
   return ()=>{
    if(pending?.id!==id)return;
    pending=undefined;
    send({jsonrpc:'2.0',method:'notifications/cancelled',params:{requestId:id,reason:'Owner review closed'}});
   };
  },
  answer(msg){
   if(!pending||msg.jsonrpc!=='2.0'||msg.id!==pending.id||msg.method!==undefined)return;
   const {decide}=pending;pending=undefined;
   const {action,content}=msg.result??{};
   decide(!Object.hasOwn(msg,'error')&&action==='accept'&&content?.approve==='once'&&
     Object.keys(content).length===1&&!Object.hasOwn(msg.result,'_meta'));
  }
 };
}
const local=new Set(['vault_rename','vault_navigate','run_verified','pause_control','resume_control']);
const removed=new Set(['capture_mode','max_dimension','capture_scope','screenshot_out_file']);
const plain=o=>o!==null&&typeof o==='object'&&!Array.isArray(o);
function supported(args){
  return plain(args)&&args.foreground_fallback!==true&&!Object.keys(args).some(k=>removed.has(k));
}
export function permitted(name,args){
  if(!supported(args)||(!allowed.has(name)&&!local.has(name)))return false;
  if(name==='get_desktop_state')return Object.keys(args).every(k=>k==='session'||k==='max_image_dimension');
  if(name==='vault_navigate'||name==='vault_rename')return (name==='vault_rename'?validRename(args):Object.hasOwn(vaultSections,args.section))&&
    [args.pid,args.window_id].every(n=>Number.isSafeInteger(n)&&n>0)&&
    (args.session==null||typeof args.session==='string'&&args.session.length<=256)&&
    Object.keys(args).every(k=>Object.hasOwn((name==='vault_rename'?renameTool:vaultTool).inputSchema.properties,k));
  if(name==='get_window_state'&&(!Number.isSafeInteger(args.pid)||args.pid<=0||!Number.isSafeInteger(args.window_id)||args.window_id<=0))return false;
  if(name==='run_steps'){
    // Raw batches have no conditions. Do not speculate about later inputs.
    if(Object.hasOwn(args,'observe')||!Array.isArray(args.steps)||args.steps.length!==1||args.foreground_fallback!==false)return false;
    const s=args.steps[0];
    return plain(s)&&Object.keys(s).every(k=>k==='tool'||k==='args')&&actions.has(s.tool)&&
      supported(s.args)&&!Object.hasOwn(s.args,'observe')&&!Object.hasOwn(s.args,'steps')&&(!s.args.session||s.args.session===args.session);
  }
  if(name==='clipboard_write'){
    const formats=['text','file_path','image_path'].filter(k=>Object.hasOwn(args,k));
    if(formats.length!==1||typeof args[formats[0]]!=='string'||args[formats[0]].includes('\0'))return false;
    return Object.keys(args).every(k=>k==='session'||k===formats[0]);
  }
  return !Object.hasOwn(args,'steps')||name==='run_verified';
}

export function publicTools(tools){
  return tools.filter(t=>allowed.has(t.name)).map(item=>{
    const tool=structuredClone(item);
    const props=tool.inputSchema.properties;
    for(const field of removed)delete props[field];
    if(tool.name==='get_desktop_state'){
      tool.description+=' If another window prevents a primary capture, a just-observed window in this session can be returned as a window-only preview. Never use it for desktop coordinates.';
      if(tool.outputSchema)tool.outputSchema={anyOf:[tool.outputSchema,{
        type:'object',additionalProperties:false,required:['scope','pid','window_id','display_only'],
        properties:{scope:{const:'window'},pid:{type:'integer',minimum:1},
          window_id:{type:'integer',minimum:1},display_only:{const:true}}
      }]};
    }
    if(tool.name==='run_steps'){
      delete props.observe;
      props.steps.maxItems=1;
      props.foreground_fallback={type:'boolean',enum:[false]};
      tool.inputSchema.required=[...new Set([...(tool.inputSchema.required||[]),'foreground_fallback'])];
      tool.description='One observed input only, using steps:[{tool,args}] and foreground_fallback:false. Verify the effect. Never replay uncertain input.';
    }
    if(tool.name==='clipboard_write')tool.description='Supply exactly one format. Agent-supplied plain text needs no prompt. File and image transfers require separate review. Pasting is a separate action.';
    return tool;
  });
}
