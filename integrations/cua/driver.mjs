// Optional Windows driver for an enrolled controller. Selection belongs to
// the installer. MCP arguments never choose a binary or an execution mode.
import {createHash} from 'node:crypto';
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
const local=new Set(['run_verified','pause_control','resume_control']);
const removed=new Set(['capture_mode','max_dimension','capture_scope','screenshot_out_file']);
const plain=o=>o!==null&&typeof o==='object'&&!Array.isArray(o);
function supported(args){
  return plain(args)&&args.foreground_fallback!==true&&!Object.keys(args).some(k=>removed.has(k));
}
export function permitted(name,args){
  if(!supported(args)||(!allowed.has(name)&&!local.has(name)))return false;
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
