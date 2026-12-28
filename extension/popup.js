'use strict';
const $ = (id) => document.getElementById(id);
// Never use a page title or URL as a task identity. Labels are display-only,
// and every control remains bound to its original authenticated peer.
const rowKey=agent=>agent.peer || agent.client;

// Each swatch maps to an available Chrome group color.
const COLORS = {
  blue: { name: 'Blue', hex: '#5ca1ff' },
  purple: { name: 'Purple', hex: '#b689ff' },
  cyan: { name: 'Cyan', hex: '#2bd8ee' },
  green: { name: 'Green', hex: '#3fe0a3' },
  orange: { name: 'Orange', hex: '#ff9855' },
  pink: { name: 'Pink', hex: '#ff78bb' },
  yellow: { name: 'Yellow', hex: '#ffd25c' },
  red: { name: 'Red', hex: '#ff6c72' },
};
const PALETTE = Object.keys(COLORS);
const DOTS = Object.fromEntries(PALETTE.map((color) => [color, COLORS[color].hex]));
let openPicker = null;
let colorBusy = false;
let lastStatus = null;

function ago(ms) {
  const s = Math.round((Date.now() - ms) / 1000);
  return s < 60 ? `${s}s ago` : `${Math.round(s / 60)} min ago`;
}

function colorName(color) {
  return COLORS[color]?.name || String(color || '');
}

function note(text) {
  const el = $('colorError');
  if (!el) return;
  el.textContent = text;
  el.hidden = !text;
}

function selectMode(select,scope,agent,value) {
  select.replaceChildren();
  const choices=['Copilot','Autopilot','Passenger'];
  if (scope!=='default') choices.unshift('Use default');
  for (const choice of choices) select.add(new Option(choice,choice==='Use default'?'inherit':choice.toLowerCase()));
  select.value=value;
  select.onchange=async event=>{
    if (!event.isTrusted) return;
    const res=await chrome.runtime.sendMessage({type:'ownerMode',scope,peer:agent?.peer,modeKey:agent?.modeKey,mode:select.value});
    if (!res?.ok) note('Mode unchanged. Reconnect to the controller.');
    setTimeout(refresh,200);
  };
}
function render() {
  const s = lastStatus;
  if (!s) return;
  const missing = /not found|not set up/i.test(s.error || '');
  $('link').textContent = !s.connected
    ? (missing ? 'The Keebzy app is not installed for this browser. Run keebzy install browser.' : 'Connecting to the Keebzy app…')
    : s.paired === 'this' ? 'Connected to this profile'
    : 'Another browser profile is paired with Keebzy.';
  const ready = s.connected && s.paired === 'this';
  const stopped = s.control === 'stopped';
  const offline = s.control === 'offline';
  const mixed = s.managed && s.scopedPause;
  const restrictions = [];
  if (ready) {
    if (offline) restrictions.push('Controller unavailable. Work is blocked until Keebzy reconnects.');
    else if (stopped) restrictions.push(s.managed ? 'Stopped. Resume at the Keebzy desk.' : 'Stopped. Resume to allow new work.');
    else {
      if (mixed) restrictions.push('Some agents are paused. Only resumed agents can work.');
      if (s.peerBlock) restrictions.push(s.peerBlock === 'peer_control'
        ? 'Another app is controlling this PC. Agents can only read.' : 'Controller status unavailable. Agents can only read.');
    }
  }
  $('control').textContent = restrictions.join(' ');
  $('link').parentElement.dataset.state = !ready || offline ? 'waiting' : stopped ? 'stopped' :
    mixed || s.peerBlock ? 'limited' : 'running';
  renderReviews(ready && s.control === 'running' ? s.reviews : []);
  $('default').hidden=!ready || !s.defaultMode;
  if (s.defaultMode && document.activeElement!==$('mode')) selectMode($('mode'),'default',null,s.defaultMode);
  const recent = ready && s.control === 'running' ? s.active : [];
  $('count').textContent=recent.length;
  const icon = !ready || offline ? 'review' : s.control === 'stopped' ? 'paused' : recent.length ? 'solid' : 'idle';
  if ($('orb').getAttribute('src') !== icon + '.png') $('orb').src = icon + '.png';
  if (openPicker && !recent.some((a) => rowKey(a) === openPicker)) openPicker = null;
  const prior = document.activeElement;
  const focus = prior && prior !== document.body && $('last').contains(prior)
    ? { peer: prior.closest('.agent')?.dataset.peer, kind: prior.dataset.kind || '', color: prior.dataset.color || '' }
    : null;
  if (!recent.length) {
    $('last').replaceChildren();
    openPicker = null;
  } else {
    $('last').replaceChildren(...recent.map((a, index) => {
      const row = document.createElement('div');
      row.className = 'agent';
      row.dataset.client = a.client;
      row.dataset.peer = rowKey(a);
      row.dataset.pending = String(a.pending);
      row.dataset.open = String(openPicker === rowKey(a));
      if (DOTS[a.color]) row.style.setProperty('--dot', a.colorHex || DOTS[a.color]);

      const line = document.createElement('div');
      line.className = 'agent-row';
      const dot = document.createElement('button');
      dot.type = 'button';
      dot.className = 'dot';
      dot.dataset.client = a.client;
      dot.dataset.kind = 'dot';
      const name = colorName(a.color);
      const source = a.custom === true ? 'custom' : 'automatic';
      dot.title = `Change color for ${a.client} (${name}, ${source})`;
      dot.setAttribute('aria-label', `Change color for ${a.client}. Current color: ${name}, ${source}.`);
      dot.setAttribute('aria-expanded', String(openPicker === rowKey(a)));
      if (openPicker === rowKey(a)) dot.setAttribute('aria-controls', 'color-' + index);
      dot.addEventListener('click', () => {
        openPicker = openPicker === rowKey(a) ? null : rowKey(a);
        render();
      });

      const info = document.createElement(a.pageId ? 'button' : 'div');
      info.className = 'agent-info';
      if (a.pageId) {
        info.type = 'button';
        info.dataset.client = a.client;
        info.dataset.kind = 'tab';
        info.title = 'Show this tab';
        info.addEventListener('click', () => chrome.runtime.sendMessage({ type: 'focusTab', pageId: a.pageId }));
      }
      const label = document.createElement('b');
      const title=a.taskTitle || a.activity || a.client;
      const chars=Array.from(title);
      label.textContent=chars.length>68 && openPicker!==rowKey(a) ? chars.slice(0,67).join('')+'…' : title;
      label.title=title;
      const meta = document.createElement('em');
      meta.textContent = a.mode ? a.mode+' · '+a.modeSource : a.pending ? 'In progress' : ago(a.at);
      const detail = document.createElement('small');
      const state=a.state && a.state!=='In progress' ? a.state :
        a.pending ? (a.taskTitle && a.activity || 'In progress') : 'Recent';
      detail.textContent = [a.client,'Chrome',state].filter(Boolean).join(' · ');
      detail.title = detail.textContent;
      info.append(label, meta, detail);
      line.append(dot, info);
      row.append(line);

      if (openPicker === rowKey(a)) {
        const palette = document.createElement('div');
        palette.className = 'palette';
        palette.id = 'color-' + index;
        palette.setAttribute('role', 'group');
        palette.setAttribute('aria-label', `Color for ${a.client}`);
        for (const color of PALETTE) {
          const swatch = document.createElement('button');
          swatch.type = 'button';
          swatch.className = 'swatch';
          swatch.dataset.kind = 'swatch';
          swatch.dataset.client = a.client;
          swatch.dataset.color = color;
          swatch.style.setProperty('--swatch', COLORS[color].hex);
          swatch.title = COLORS[color].name;
          swatch.setAttribute('aria-label', COLORS[color].name);
          swatch.setAttribute('aria-pressed', String(a.custom === true && a.color === color));
          swatch.addEventListener('click', () => chooseColor(a, color));
          palette.append(swatch);
        }
        const auto = document.createElement('button');
        auto.type = 'button';
        auto.className = 'auto';
        auto.dataset.kind = 'auto';
        auto.dataset.client = a.client;
        auto.textContent = 'Auto';
        auto.title = 'Use this agent\'s automatic random color';
        auto.setAttribute('aria-label', 'Automatic color');
        auto.setAttribute('aria-pressed', String(a.custom !== true));
        auto.addEventListener('click', () => chooseColor(a, null));
        palette.append(auto);
        row.append(palette);
        if (a.mode && a.peer) {
          for (const scope of ['session','integration']) {
            if (scope==='integration' && !a.modeIntegration) continue;
            const field=node('label',scope==='session'?'This session':a.modeIntegration,'mode-row');
            const select=node('select');
            select.dataset.kind=scope;
            selectMode(select,scope,a,a.modeSource===scope?a.mode:'inherit');
            field.append(select);
            row.append(field);
          }
        }
      }
      return row;
    }));
    if (focus) {
      const target = [...$('last').querySelectorAll('button,select')].find((button) =>
        button.closest('.agent')?.dataset.peer === focus.peer && button.dataset.kind === focus.kind &&
        (button.dataset.color || '') === focus.color);
      if (target) target.focus({ preventScroll: true });
    }
  }
  $('stop').hidden = !ready || s.control !== 'running';
  $('resume').hidden = !ready || s.managed || s.control !== 'stopped';
  $('pair').hidden = !s.connected || s.paired === 'this';
  $('version').textContent = s.version ? 'v' + s.version : '';
}

async function refresh() {
  const s = await chrome.runtime.sendMessage({ type: 'status' });
  if (!s) return;
  const previous = lastStatus;
  lastStatus = s;
  // Keep swatches and focused controls stable while the owner is choosing.
  if (previous && JSON.stringify(previous) === JSON.stringify(s)) {
    const ages = $('last').querySelectorAll('.agent em');
    ages.forEach((el, i) => { if (s.active[i] && !s.active[i].mode && !s.active[i].pending) el.textContent = ago(s.active[i].at); });
    return;
  }
  render();
}

async function chooseColor(agent, color) {
  const {client,peer}=agent;
  if (colorBusy) return;
  colorBusy = true;
  note('');
  try {
    const reply = await chrome.runtime.sendMessage(color
      ? { type: 'setColor', peer, client, color }
      : { type: 'resetColor', peer, client });
    if (reply?.ok) {
      openPicker = null;
      lastStatus = null;
      await refresh();
      const dot = [...$('last').querySelectorAll('.dot')].find(b => b.closest('.agent')?.dataset.peer === rowKey(agent));
      dot?.focus({preventScroll:true});
    } else {
      note('Could not save that color. Try again.');
    }
  } catch {
    note('Could not save that color. Try again.');
  } finally {
    colorBusy = false;
  }
}

for (const [id, type] of [['stop', 'stop'], ['resume', 'resume'], ['pair', 'pair']]) {
  $(id).addEventListener('click', async (event) => {
    if (!event.isTrusted) return;
    await chrome.runtime.sendMessage({ type });
    setTimeout(refresh, 300);
  });
}
$('remove').addEventListener('click', () => chrome.management.uninstallSelf({ showConfirmDialog: true }));

refresh();
setInterval(refresh, 1000);

async function grants(){
  await currentSite();
  const origins=(await chrome.permissions.getAll()).origins||[];
  $('grants').textContent=origins.includes('<all_urls>')?'All sites. The site blocklist still applies.':
    origins.length?origins.join(', '):'No sites allowed. Add a site before asking an agent to use it.';
}
for(const name of ['allowSite','allowAll','clearAccess']){
  $(name).addEventListener('click',async event=>{
    if(!event.isTrusted)return;
    try{
      if(name==='clearAccess'){
        const {origins}=await chrome.permissions.getAll();
        if(origins?.length)await chrome.permissions.remove({origins});
      }else{
        let origin='<all_urls>';
        if(name==='allowSite'){
          const url=new URL($('origin').value);
          if(!['http:','https:'].includes(url.protocol)||url.username||url.password||url.hostname.includes('*'))
            throw Error('Invalid site');
          origin=url.protocol+'//'+url.hostname+'/*';
        }
        const ok=await chrome.permissions.request({origins:[origin]});
        if(!ok){$('grants').textContent='Site access was declined.';return}
      }
      await grants();
    }catch{$('grants').textContent='Access unchanged. Enter a full HTTP or HTTPS address and check Chrome permissions.'}
  });
}
grants();

async function currentSite() {
  if (!chrome.tabs?.query) return;
  const [tab]=await chrome.tabs.query({active:true,currentWindow:true});
  if (!/^https?:/.test(tab?.url || '')) return;
  const url=new URL(tab.url);
  const origin=url.protocol+'//'+url.hostname+'/*';
  $('currentSite').hidden=false;
  $('site').textContent=url.hostname;
  const origins=(await chrome.permissions.getAll()).origins||[];
  const on=await chrome.permissions.contains({origins:[origin]});
  const global=on && (!origins.includes(origin) || origins.includes('<all_urls>'));
  $('siteGrant').textContent=global?'Allowed by a broader grant':on?'Site access enabled':'Site access disabled';
  const toggle=$('toggleSite');
  toggle.setAttribute('aria-checked',String(on));
  toggle.disabled=global;
  toggle.onclick=async event=>{
    if (!event.isTrusted || global) return;
    if (on) await chrome.permissions.remove({origins:[origin]});
    else await chrome.permissions.request({origins:[origin]});
    await grants();
  };
}
