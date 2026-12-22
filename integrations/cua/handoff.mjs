// Session ownership, expiry and revocation live in the shared controller.
// Only pass along the opaque capability. Do not expose the browser contents.
const allowed=new Set(['list_windows','get_window_state','get_desktop_state','get_screen_size',
  'click','double_click','right_click','move_cursor','drag','scroll','set_value','type_text',
  'press_key','hotkey','run_steps','end_session']);
export function handoff(name,args) {
  if(args.session==null)return false;
  if(typeof args.session!=='string')throw Error('Invalid session.');
  if(!args.session.startsWith('tc-'))return false;
  if(!/^tc-[a-f0-9]{32}$/.test(args.session)||!allowed.has(name)||args.observe_title!==undefined||args.observe_window_id!==undefined)
    throw Error('Invalid handoff operation. Stop. No action sent.');
  return true;
}
