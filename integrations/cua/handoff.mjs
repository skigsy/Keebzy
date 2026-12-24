// Session ownership, expiry and revocation live in the shared controller.
// Only pass along the opaque capability. Do not expose the browser contents.
export const handoffOperations=Object.freeze(['list_windows','get_window_state','get_desktop_state','get_screen_size',
  'click','double_click','right_click','move_cursor','drag','scroll','set_value','type_text',
  'press_key','hotkey','clipboard_write','run_steps','end_session']);
const allowed=new Set(handoffOperations);
export function handoff(name,args) {
  if(args.session==null)return false;
  if(typeof args.session!=='string')throw Error('Invalid session.');
  if(!args.session.startsWith('tc-'))return false;
  if(!/^tc-[a-f0-9]{32}$/.test(args.session))throw Error('Invalid handoff session. No action sent.');
  if(!allowed.has(name))throw Error('Unsupported handoff operation. No action sent. '+(name==='bring_to_front'?
    'Request focusWindow on a fresh browser handoff after verifying the tab.':'Read the operations on the handoff offer.'));
  if(args.observe_title!==undefined||args.observe_window_id!==undefined)
    throw Error('Use list_windows without combined observation, then get_window_state in this handoff. No action sent.');
  return true;
}
