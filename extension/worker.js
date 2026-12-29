// Keebzy service worker. A tab is identified by its browser tab ID, never by
// URL or position. Only the paired native channel may supply policy and
// command data. The toolbar and native controller share one pending review.
'use strict';

const VERSION = chrome.runtime.getManifest().version;
const POPUP = chrome.runtime.getURL('popup.html');
const MODES = ['copilot','autopilot','passenger'];
const WORKING_MS = 15000;
const DEFAULT_WAIT_MS = 5000;
const OWNER_TTL_MS = 10 * 60 * 1000;

let config = null;
let port = null;
let link = { connected: false, paired: 'unknown', control: 'unknown', error: '' };
// Peer IDs come from the authenticated host. Display names are never keys.
const peers = new Map();
// tabId -> { session | null, client, expires }. Orphaned tabs can be reclaimed
// by taking a fresh snapshot after a host or agent reconnect.
const owners = new Map();
const busy = new Map();
const approvals = new Map();
const grants = new Map();
// A pending write is independent of a grant. Revoking the latter must never
// erase evidence needed to avoid a second dispatch after reconnection.
const uncertain = new Map();
// The per-tab busy lock cannot protect the same resource in two tabs.
const reserving = new Set();
const checks = new Map();

// One shared color record per agent lives under the install's state/colors.
// The host resolves and persists random defaults and the owner's choices;
// this worker caches the snapshot for the popup, badges and tab groups.
const agentInk = { blue:'#5ca1ff', purple:'#b689ff', cyan:'#2bd8ee', green:'#3fe0a3', orange:'#ff9855', pink:'#ff78bb', yellow:'#ffd25c', red:'#ff6c72' };
const GROUP_COLORS = ['blue', 'purple', 'cyan', 'green', 'orange', 'pink', 'yellow', 'red'];
const capturing = new Set();
const visibleFrames = [];
const CAPTURE_TIMEOUT_MS = 4000;
const MAX_NATIVE_BYTES = 4 * 1024 * 1024;
const colors = new Map();
const colorRequests = new Map();
const colorKey = (name) => String(name ?? '').trim().toLowerCase();

function fallbackColor(name) {
  let h = 0x811c9dc5;
  for (const c of String(name).toLowerCase()) h = Math.imul(h ^ c.codePointAt(0), 0x01000193) >>> 0;
  return GROUP_COLORS[h % GROUP_COLORS.length];
}
function agentColor(name) {
  return colors.get(colorKey(name))?.color || fallbackColor(name);
}
function agentCustom(name) {
  return colors.get(colorKey(name))?.custom === true;
}

function hostColor(message, timeoutMs = 5000) {
  return new Promise((resolve) => {
    if (!port) { resolve(null); return; }
    const channel = port;
    const id = crypto.randomUUID();
    const finish = (reply) => {
      clearTimeout(timer);
      colorRequests.delete(id);
      resolve(reply);
    };
    const timer = setTimeout(() => finish(null), timeoutMs);
    colorRequests.set(id, finish);
    try { channel.postMessage({ op: 'color', id, ...message }); }
    catch { finish(null); }
  });
}

function applyColors(snapshot) {
  for (const session of peers.values()) {
    const key=colorKey(session.preference);
    if (snapshot?.[key]?.color!==colors.get(key)?.color) delete session.colorHex;
  }
  colors.clear();
  for (const [key, value] of Object.entries(snapshot || {})) {
    if (!GROUP_COLORS.includes(value?.color)) continue;
    colors.set(key, { color: value.color, custom: value.custom === true });
  }
  recolorGroups();
  badge();
}

// A name alone does not establish ownership. Leave renamed, handed off,
// mixed and user-created groups alone, even if they use the same title.
async function recolorGroups() {
  if (!link.connected || link.paired !== 'this' || link.control !== 'running') return;
  const updates = [];
  for (const session of peers.values()) {
    const color = colors.get(colorKey(session.preference))?.color;
    if (!color) continue;
    for (const [key, id] of session.groups) {
      updates.push((async () => {
        const group = await chrome.tabGroups.get(id);
        if (group.color === color || key !== group.windowId + '|' + group.title) return;
        const tabs = await chrome.tabs.query({ groupId:id });
        if (session.mode === 'passenger' || link.control !== 'running' || session.groups.get(key) !== id ||
            color !== agentColor(session.preference) || !tabs.length ||
            tabs.some(t => !owns(t.id, session))) return;
        await chrome.tabGroups.update(id, { color });
      })().catch(() => {}));
    }
  }
  await Promise.all(updates);
}

async function ensureSessionColor(session) {
  const key = colorKey(session.preference);
  if (session.colorResolved && colors.has(key)) return;
  const avoid = [];
  for (const other of peers.values()) {
    if (other === session) continue;
    const color = colors.get(colorKey(other.preference))?.color;
    if (color) avoid.push(color);
  }
  const reply = await hostColor({ action: 'resolve', agent: session.preference, avoid });
  if (reply?.ok && GROUP_COLORS.includes(reply.color)) {
    colors.set(key, { color: reply.color, custom: reply.custom === true });
  } else if (!colors.has(key)) {
    colors.set(key, { color: fallbackColor(session.preference), custom: false });
  }
  session.colorResolved = true;
}

function siteBlocked(url) {
  const patterns = config?.blocked_sites;
  if (!Array.isArray(patterns) || !patterns.length) return false;
  let host;
  try { host = new URL(url).hostname.toLowerCase(); } catch { return false; }
  return patterns.some(p => typeof p === 'string' && (host === p || host.endsWith('.' + p)));
}
function owns(tabId, session) {
  const owner = owners.get(tabId);
  return !!(owner && owner.session === session);
}
function purgeOwners() {
  const now = Date.now();
  for (const [id, owner] of owners) if (!owner.session && owner.expires <= now) owners.delete(id);
}

function forgetTab(id) {
  const call = busy.get(id);
  if (call?.session.method === 'screenshot') {
    call.peerError = 'target_changed';
    call.cancelCheck?.();
  }
  if (call && call.session.method !== 'close') {
    for (const [key, entry] of approvals) {
      if (entry.session === call.session) settleApproval(key, 'approval_dismissed');
    }
  }
  owners.delete(id);
  for (const session of peers.values()) {
    session.snapshots.delete(id);
    if (session.pageId===id) session.pageId=null;
    session.catalog?.delete(id);
    clearGrants(session,id);
  }
}
chrome.tabs.onRemoved.addListener(id=>{
  // A filtered listing is never proof of closure. Only Chrome's removal
  // event can retire an externally closed tab for its original connection.
  const session=owners.get(id)?.session;
  if(session){
    const removed=session.closedHere??=new Set();
    removed.add(id);
    if(removed.size>256)removed.delete(removed.values().next().value);
  }
  forgetTab(id);
});
chrome.permissions.onRemoved.addListener(()=>{
  // A tab query may already contain title/URL data. Withhold it on revocation.
  for (const session of peers.values()) {
    resetAuthority(session,'site_permission_required');
    session.snapshots.clear();
    session.refresh=true;
    if(session.call){
      session.call.peerError='site_permission_required';
      session.call.cancelCheck?.();
    }
  }
});
chrome.tabs.onUpdated.addListener((id, change) => {
  if (change.status === 'loading' || change.url) invalidateOthers(id);
});

function revoke(peer, disconnected, reason='stopped') {
  const session = peers.get(peer);
  if (!session) return;
  if (session.call) {
    session.call.cancelled = true;
    if (reason==='control_offline') session.call.peerError=reason;
    session.call.cancelCheck?.();
  }
  if (session.notice) {
    const { tabId, token } = session.notice;
    session.notice = null;
    page(tabId, { kind:'dismiss', token }).catch(() => {});
  }
  resetAuthority(session,reason);
  clearTimeout(session.timer);
  session.snapshots.clear();
  session.at = 0;
  session.taskTitle = '';
  session.finished = true;
  session.pageId = null;
  for (const [id, entry] of approvals) {
    if (entry.session === session) settleApproval(id, reason);
  }
  if (!disconnected) return;
  peers.delete(peer);
  session.groups.clear();
  const expires = Date.now() + OWNER_TTL_MS;
  for (const [id, owner] of owners) {
    if (owner.session === session && owners.has(id)) {
      owners.set(id, { session: null, client: session.client, expires });
    }
  }
}

function reset(disconnected, reason) {
  for (const peer of peers.keys()) revoke(peer, disconnected, reason);
}

function sessionFor(peer, name) {
  if (!peers.has(peer)) {
    const used = new Set([...peers.values()].map(s => s.client));
    let client = name;
    for (let i = 2; used.has(client); i++) client = name + ' #' + i;
    // Number same-name sessions for tab ownership only. Preferences use
    // the same stable label the host, desktop and controller hash.
    peers.set(peer, { peer, catalog:new Map(), client, preference:name, snapshots: new Map(), groups: new Map(), at: 0, taskTitle: '', pageId: null, colorResolved: false });
  }
  return peers.get(peer);
}

function updatePolicy(session, data) {
  if (!MODES.includes(data.mode)) return false;
  const {mode, modeKey, modeRevision, modeSource, modeIntegration, colorHex} = data;
  if (session.mode && (mode !== session.mode || modeKey !== session.modeKey || modeSource !== session.modeSource)) {
    const call = session.call;
    if (call) {
      call.peerError = 'policy_changed';
      call.cancelCheck?.();
    }
    session.refresh = true;
    session.snapshots.clear();
    resetAuthority(session,'policy_changed');
  }
  Object.assign(session, {mode, modeKey, modeRevision, modeSource, modeIntegration});
  if (/^#[0-9a-f]{6}$/i.test(colorHex)) session.colorHex = colorHex;
  return true;
}
function ink(session) {
  const palette=agentInk[agentColor(session.preference)];
  // A toolbar edit reaches the native palette before its next face refresh.
  // Never show the old automatic hue in place of a newly selected swatch.
  if (agentCustom(session.preference) && !link.managed) return palette;
  return session.colorHex || palette;
}

function current(call) {
  if (link.control === 'offline' || call.peerError === 'control_offline') throw fail('control_offline');
  if (call.cancelled || port !== call.port || link.control !== 'running' || link.paired !== 'this') throw fail('stopped');
  if (call.peerError) throw fail(call.peerError);
}

// The host sends any changed status first, on the same ordered port.
async function hostCheck(call, request, timeoutMs) {
  current(call);
  const id = crypto.randomUUID();
  let timer;
  try {
    const reply = await new Promise((resolve, reject) => {
      const refresh=()=>{
        clearTimeout(timer);
        timer=setTimeout(()=>reject(fail('peer_unavailable')),timeoutMs);
      };
      refresh();
      call.cancelCheck = () => reject(fail(call.peerError || 'stopped'));
      checks.set(id, {resolve,refresh});
      call.port.postMessage({ ...request, id, peer:call.peer, call:call.id });
    });
    current(call);
    if (reply.authorized !== true) throw fail(reply.reason || 'stopped');
    return reply;
  } finally {
    clearTimeout(timer);
    checks.delete(id);
    delete call.cancelCheck;
  }
}

function recheck(call, site = call.site) {
  return hostCheck(call, { op:'check_peer', site }, site ? 32000 : 3000);
}

// Scope every decision to this call. A listing never requests a new grant.
async function listedTabs(call, tabs) {
  const ready = tabs.filter(tab => !tab.pendingUrl);
  const origins = [...new Set(ready.map(tab => new URL(tab.url).origin))];
  const visible = new Set();
  for (let i = 0; i < origins.length; i += 128) {
    const sites = origins.slice(i, i + 128);
    const { allowed } = await hostCheck(call, { op:'check_sites', sites }, 5000);
    if (!Array.isArray(allowed) || allowed.length > sites.length ||
        !allowed.every(site => sites.includes(site))) throw fail('peer_unavailable');
    for (const site of allowed) visible.add(site);
  }
  return ready.filter(tab => visible.has(new URL(tab.url).origin));
}

function fail(code, message) {
  const error = new Error(message || code);
  error.code = code;
  return error;
}

async function loadConfig() {
  if (!config) config = await (await fetch(chrome.runtime.getURL('config.json'))).json();
  return config;
}

async function secret() {
  let { pairingSecret } = await chrome.storage.local.get('pairingSecret');
  if (typeof pairingSecret !== 'string' || !/^[0-9a-f]{64}$/.test(pairingSecret)) {
    pairingSecret = [...crypto.getRandomValues(new Uint8Array(32))]
      .map((b) => b.toString(16).padStart(2, '0')).join('');
    await chrome.storage.local.set({ pairingSecret });
  }
  return pairingSecret;
}

// Recover promptly from a native host crash. The alarm remains the fallback
// if Chrome suspends the worker, and persistent failures back off.
let reconnectTimer, reconnectDelay = 400;
async function connect() {
  if (port) return;
  let host;
  try {
    host = (await loadConfig()).host;
  } catch {
    link = { ...link, connected: false, error: 'This extension folder was not set up by keebzy install.' };
    return badge();
  }
  if (port) return;
  clearTimeout(reconnectTimer);
  const channel = chrome.runtime.connectNative(host);
  port = channel;
  channel.onMessage.addListener(msg => {
    if (port !== channel) return;
    if (msg.status && msg.status.paired !== 'unknown') reconnectDelay = 400;
    return fromHost(msg);
  });
  channel.onDisconnect.addListener(() => {
    if (port !== channel) return;
    port = null;
    for (const finish of [...colorRequests.values()]) finish(null);
    colors.clear();
    link = { connected: false, paired: 'unknown', control: link.control, error: chrome.runtime.lastError?.message || 'disconnected' };
    reset(true);
    badge();
    reconnectTimer = setTimeout(connect, reconnectDelay);
    reconnectDelay = Math.min(30000, reconnectDelay * 2);
  });
  // A Stop pressed while the app was unreachable applies before anything is served.
  const { stopRequested } = await chrome.storage.local.get('stopRequested');
  if (port !== channel) return;
  if (stopRequested) channel.postMessage({ op: 'stop', via: stopRequested });
  const identity = await secret();
  if (port === channel) channel.postMessage({ op: 'hello', secret: identity, version: VERSION });
}

async function fromHost(msg) {
  if (msg.reviewReply) {
    const {id,decision} = msg.reviewReply;
    if (decision === 'revoke') return revokeReview(id);
    return settleApproval(id,decision);
  }
  if (msg.checking) return checks.get(msg.checking)?.refresh();
  if (msg.checked) return checks.get(msg.checked)?.resolve(msg);
  if (msg.colorReply) {
    const finish = colorRequests.get(msg.colorReply.id);
    if (finish) { colorRequests.delete(msg.colorReply.id); finish(msg.colorReply); }
    return;
  }
  if (msg.colors && typeof msg.colors === 'object') {
    applyColors(msg.colors);
    return;
  }
  if (msg.status) {
    const changed = link.peerRevision !== msg.status.peerRevision;
    link = { connected: true, error: '', ...msg.status };
    if (link.paired !== 'this') { reset(true); colors.clear(); }
    if (link.control === 'stopped') {
      reset(false);
      await chrome.storage.local.remove('stopRequested');
    } else if (link.control === 'offline') {
      // A controller outage invalidates observations but never confirms Stop.
      reset(false, 'control_offline');
    } else if (changed) {
      const reason = link.peerBlock || 'observe_first';
      for (const session of peers.values()) {
        session.snapshots.clear();
        session.refresh = true;
        if (session.call && !['pages', 'snapshot', 'screenshot','wait'].includes(session.method)) session.call.peerError ||= reason;
      }
      for (const id of approvals.keys()) settleApproval(id, reason);
    }
    return badge();
  }
  if (typeof msg.peer !== 'string') return;
  if (msg.policy) {
    const session = peers.get(msg.peer);
    if (session) updatePolicy(session,msg.policy);
    return badge();
  }
  if (msg.op === 'disconnect') {
    revoke(msg.peer, true);
    return badge();
  }
  if (msg.data?.op === 'command') handle(msg.peer, msg.data);
}

async function stop(via) {
  link.control = 'stopped';
  reset(false);
  await chrome.storage.local.set({ stopRequested: via });
  port?.postMessage({ op: 'stop', via });
  badge();
}

// These labels are our own strings. A page can inspect injected markup, so
// never copy a private task title, URL or site-supplied text into a cursor.
const activityNames = {
  pages:'Listing tabs', open:'Opening a tab', navigate:'Navigating', snapshot:'Reading', wait:'Waiting',
  click:'Clicking', fill:'Filling', fill_form:'Filling', append:'Typing', close:'Closing a tab', hover:'Hovering',
  scroll:'Scrolling', back:'Going back', reload:'Reloading', screenshot:'Capturing', key:'Typing',
  handoff:'Switching to desktop', verified:'Checking progress', finish:'Finishing',
};
function taskTitle(value) {
  // Only the authenticated host command envelope supplies display metadata.
  // Reject suspicious material wholesale instead of showing a partial secret.
  if (typeof value!=='string' || value.length>512 ||
      /[\u0000-\u001f\u007f-\u009f\u202a-\u202e\u2066-\u2069]/.test(value) ||
      /(?:\b(?:password|passcode|token|secret|api[_ -]?key)\s*[:=]|\bbearer\s+\S+|https?:\/\/\S+|(?:sk-|ghp_|github_pat_)[\w-]{12,})/i.test(value)) return '';
  return value.replace(/\s+/g,' ').trim();
}
function hasUnresolved(session) {
  return [...uncertain.values()].some(g=>g.session===session && g.pending?.uncertain);
}
function activity(includeIdle=false) {
  const open=new Map();
  if (includeIdle) for (const [id,owner] of owners)
    if (owner.session) open.set(owner.session,id);
  const waiting=new Set([...approvals.values()].map(entry=>entry.session));
  return [...peers.values()].filter(s=>!s.finished && (s.call || Date.now()-s.at<WORKING_MS ||
    includeIdle && (open.has(s) || s.snapshots.size || hasUnresolved(s))))
    .map(session=>{
      const {client,preference,method,at,call,pageId,peer,mode,modeKey,modeSource,modeIntegration,taskTitle}=session;
      const state=waiting.has(session)?'Waiting for review':hasUnresolved(session)?'Check result':
        call?'In progress':session.outcome||'';
      return {client,peer,mode,modeKey,modeSource,modeIntegration,colorHex:ink(session),
        color:agentColor(preference),custom:agentCustom(preference),method,at,pending:!!call,
        taskTitle,activity:activityNames[method]||'',state,pageId:pageId||open.get(session)||null};
    });
}

function badge() {
  const active = activity();
  let text = '!', color = '#5f6368', title = 'Keebzy · ' + (link.error || 'connecting');
  if (link.connected && link.paired !== 'this') title = 'Keebzy · another browser profile is paired';
  else if (link.connected && link.control === 'offline') title = 'Keebzy · controller unavailable';
  else if (link.connected && link.control === 'stopped') [text, color, title] = ['STOP', '#c5221f', 'Keebzy · stopped'];
  else if (link.connected && active.length) [text, color, title] = [active.length === 1 ? '' : String(active.length), '#1a73e8', 'Keebzy · ' + active.map(a => (a.taskTitle || a.activity) ? (a.taskTitle || a.activity)+' · '+a.client : a.client).join(', ')];
  else if (link.connected) [text, title] = ['', 'Keebzy · ready'];
  const icon = !link.connected || link.paired !== 'this' || link.control === 'offline' ? 'review' :
    link.control === 'stopped' ? 'paused' : active.length ? 'solid' : 'idle';
  if (badge.icon !== icon) {
    badge.icon = icon;
    chrome.action.setIcon({ path: icon + '.png' }).catch(() => { badge.icon = null; });
  }
  chrome.action.setBadgeText({ text });
  chrome.action.setBadgeBackgroundColor({ color: active.length && link.control === 'running' ? '#715223' : color });
  if (link.scopedPause && link.paired === 'this' && link.control === 'running')
    title = active.length ? title + ' · Some agents paused' : 'Keebzy · Only resumed agents can work';
  chrome.action.setTitle({ title });
}

// ---- Commands from the agent, relayed by the host ----

async function handle(peer, data) {
  const channel = port;
  const reply = (body) => { if (channel === port) channel?.postMessage({ peer, data: { id: data.id, ...body } }); };
  if (link.control !== 'running') return reply({ error: { code: link.control==='offline'?'control_offline':'stopped' } });
  if (link.paired !== 'this') return reply({ error: { code: 'not_paired' } });
  const method = methods[data.method];
  if (!method) return reply({ error: { code: 'unknown_method' } });
  const session = sessionFor(peer, data.client || 'AI agent');
  purgeOwners();
  const read = ['pages', 'snapshot', 'screenshot','wait'].includes(data.method);
  const validPolicy = updatePolicy(session,data);
  if (!validPolicy && (!read || data.params?.allowDebugger))
    return reply({error:{code:'stale_host',message:'Reconnect the matching Keebzy host. Nothing sent.'}});
  if (session.mode === 'passenger' && (!read || data.params?.allowDebugger))
    return reply({error:{code:'passenger',message:'Read only. Inspect existing tabs and report findings without input.'}});
  const revision = link.peerRevision;
  if (!read && (link.peerBlock || session.refresh)) {
    return reply({ error: { code: link.peerBlock || 'observe_first' } });
  }
  const params = data.params || {};
  const tab = !['open', 'pages','finish'].includes(data.method);
  const id = params.pageId;
  if (session.call) return reply({ error: { code: 'client_busy' } });
  if (data.reset_observations) {
    session.snapshots.clear();
    resetAuthority(session,'observe_first');
  }
  if (tab && (!Number.isSafeInteger(id) || id < 1)) return reply({ error: { code: 'no_page' } });
  const owner = tab ? owners.get(id) : null;
  if (tab && (busy.has(id) || (owner && owner.session && owner.session !== session))) {
    return reply({ error: { code: 'tab_busy', message: 'Another agent is using this tab. No action sent. Choose another tab.' } });
  }
  if(!read&&data.method!=='click')session.dialog=null;
  const call = { session, peer, id:data.id, port: channel, client: session.client, progress: p=>reply({progress:p}) };
  if(data.method!=='click'||!params.visual)session.visual=null;
  if (tab) busy.set(id, call);
  session.call = call;
  session.finished = false;
  session.taskTitle = taskTitle(data.taskTitle);
  session.outcome = '';
  session.method = data.method;
  session.pageId = tab ? id : null;
  session.at = Date.now();
  try {
    await ensureSessionColor(session);
    current(call);
    badge();
    const result = await method(params, call);
    if (call.timingMs) result.timingMs = call.timingMs;
    if (call.taskProgress) {
      result.progress=call.taskProgress;
      if (result.progress.uncertain) {
        result.ok=false;
        result.uncertain=true;
        result.next='Verify the latest state. Do not repeat the action.';
      }
    }
    if (result.match&&result.match!=='unique')session.outcome='Control '+result.match;
    if (result.ok===false) session.outcome=result.uncertain?'Check result':'Not completed';
    if(data.method==='verified' && result.ok===false) return reply({result});
    if(link.managed && call.site)await recheck(call);
    current(call);
    if (data.method==='finish' && result.ok!==false && !hasUnresolved(session)) {
      session.finished=true;
      session.taskTitle='';
    }
    // An action that returns the page afterwards has also observed it.
    if (read || (result && typeof result.after === 'object' && result.after)) {
      if (!link.peerBlock && revision === link.peerRevision) session.refresh = false;
      else { session.snapshots.clear(); session.refresh = true; }
    }
    // Avoid disconnecting the entire native host over one oversized PNG.
    if (data.method === 'screenshot' && new TextEncoder().encode(
      JSON.stringify({peer,data:{id:data.id,result}})).length > MAX_NATIVE_BYTES)
      throw fail('capture_too_large','Frame exceeds the native message limit. Use take_snapshot. No input sent.');
    reply({ result });
  } catch (error) {
    session.outcome=error.code==='uncertain_input'?'Check result':'Interrupted';
    reply({ error: { code: error.code || 'failed', message: String(error.message || error) } });
  } finally {
    if (tab && busy.get(id) === call) busy.delete(id);
    if (call.created && busy.get(call.created)===call) busy.delete(call.created);
    session.call = null;
    clearTimeout(session.timer);
    if (!call.cancelled && !session.finished) {
      session.at = Date.now();
      session.timer = setTimeout(badge, WORKING_MS + 100);
    }
    badge();
  }
}

function web(url) {
  let parsed;
  try { parsed = new URL(url); } catch { throw fail('bad_url', 'Use a full http or https URL.'); }
  if (!['http:', 'https:'].includes(parsed.protocol) || parsed.username || parsed.password) {
    throw fail('bad_url', 'Only regular http and https pages are supported.');
  }
  if (siteBlocked(parsed.href)) throw fail('site_blocked', 'That site is blocked in Keebzy config. Nothing sent.');
  return parsed.href;
}

async function requireSite(href) {
  const url=new URL(href);
  const permission=url.protocol+'//'+url.hostname+'/*';
  if(!await chrome.permissions.contains({origins:[permission]}))
    throw fail('site_permission_required','No site access. Ask the owner to use Site access in the Keebzy popup.');
}
async function checkSite(call,url) {
  call.site=new URL(url).origin;
  if(link.checkPeer || link.managed)await recheck(call);
}
async function target(pageId,call) {
  const tab = await chrome.tabs.get(pageId).catch(() => null);
  if (!tab) throw fail('no_page', 'No tab has that pageId. Call list_pages.');
  const win = await chrome.windows.get(tab.windowId);
  if (tab.incognito || !['normal','popup'].includes(win.type) || !/^https?:/.test(tab.url || tab.pendingUrl || '')) {
    throw fail('unsupported_page', 'Keebzy works only in regular http and https tabs.');
  }
  if (siteBlocked(tab.url || tab.pendingUrl)) throw fail('site_blocked', 'That site is blocked in Keebzy config. Nothing sent.');
  await requireSite(tab.url||tab.pendingUrl);
  if(tab.pendingUrl||!tab.url) throw fail('target_changed');
  await checkSite(call,tab.url);
  if (link.managed) {
    const now=await chrome.tabs.get(pageId);
    current(call);
    if(now.pendingUrl||now.url!==tab.url||now.windowId!==tab.windowId) throw fail('target_changed');
  }
  return tab;
}

async function info(tab, session, groups = new Map()) {
  if (tab.groupId >= 0 && !groups.has(tab.groupId))
    groups.set(tab.groupId, chrome.tabGroups.get(tab.groupId).catch(() => null));
  const group = await groups.get(tab.groupId);
  const owner = owners.get(tab.id);
  return {
    pageId: tab.id, windowId: tab.windowId, url: tab.url, title: tab.title, status: tab.status,
    active: tab.active, group: group?.title, openedHere: !!(owner && owner.session === session),
    inUseByAnotherAgent: !!(owner && owner.session && owner.session !== session) ||
      (busy.has(tab.id) && busy.get(tab.id).session !== session),
  };
}

// Worker time only, including Chrome IPC. No URL, text or page timestamps.
async function measure(call, phase, work) {
  const started = performance.now();
  try { return await work(); }
  finally {
    const times = call.timingMs ??= {};
    times[phase] = (times[phase] || 0) + Math.round(performance.now() - started);
  }
}

// A lost tabs.onUpdated event must not cost the entire load budget.
// Dispatch once, then race browser events with infrequent status reads.
// Reload needs evidence of loading before a complete tab can be trusted.
async function load(call, start, {id, timeout=20000, reload=false}={}) {
  let finish, poll, deadline, ended=false, started=!reload, delay=180;
  const done=new Promise(resolve=>{
    finish=value=>{ended=true;resolve(value)};
    deadline=setTimeout(finish,timeout,false);
  });
  const updated=(tabId,change)=>{
    if(tabId!==id)return;
    if(change.status==='loading')started=true;
    if(started && change.status==='complete')finish(true);
  };
  async function check(){
    const canFinish=started;
    const tab=await chrome.tabs.get(id).catch(()=>null);
    if(ended)return;
    if(!tab)return finish(false);
    if(tab.status==='loading')started=true;
    if(canFinish && tab.status==='complete' && !tab.pendingUrl && /^https?:/.test(tab.url))
      return finish(true);
    poll=setTimeout(check,delay);
    delay=Math.min(delay*2,1000);
  }
  chrome.tabs.onUpdated.addListener(updated);
  call.cancelCheck=()=>finish(false);
  try {
    if(start){
      const tab=await start();
      id ??= tab.id;
    }
    current(call);
    if(!ended)void check();
    const complete=await done;
    current(call);
    if(reload&&!complete)throw fail('reload_timeout','Reload sent. Check the tab before continuing. Never repeat automatically.');
    return {id,complete};
  } finally {
    ended=true;
    delete call.cancelCheck;
    clearTimeout(deadline);
    clearTimeout(poll);
    chrome.tabs.onUpdated.removeListener(updated);
  }
}

// Grouping is a convenience. Every window keeps its own group per session.
function projectName(project,call){
  if(project===undefined)return 'Keebzy · '+call.client;
  if(!project.trim()||project.trim()!==project||/[\x00-\x1f\x7f\u202a-\u202e\u2066-\u2069]/.test(project))throw fail('invalid_project');
  return project;
}
async function group(tab, call, title) {
  try {
    const tabId = tab.id;
    const key=tab.windowId+'|'+title;
    const known = call.session.groups.get(key);
    const existing = known != null ? await chrome.tabGroups.get(known).catch(() => null) : null;
    current(call);
    if (existing && existing.windowId === tab.windowId && existing.title===title &&
        (await chrome.tabs.query({groupId:existing.id})).every(t=>owns(t.id,call.session))) {
      current(call);
      await chrome.tabs.group({ groupId: existing.id, tabIds: [tabId] });
      await chrome.tabGroups.update(existing.id, { title, color: agentColor(call.session.preference) }).catch(() => {});
      return;
    }
    const groupId = await chrome.tabs.group({ tabIds: [tabId], createProperties: { windowId: tab.windowId } });
    current(call);
    call.session.groups.set(key, groupId);
    await chrome.tabGroups.update(groupId, { title, color: agentColor(call.session.preference) });
  } catch {}
}

// A notice installs the code in Chrome's isolated world. Later steps in
// this call send only the arguments. Never retain an observation or grant.
function inDocument(action, token) {
  const state = globalThis.__keebzy;
  if (!state?.run || state.token !== token) return {missingRunner:true};
  return state.run(action);
}

async function page(tabId, action) {
  const call = busy.get(tabId);
  const approvedOrigin = call?.site;
  if(action.kind!=='dismiss') {
    if(!approvedOrigin)throw fail('observe_first');
    action={...action,approvedOrigin};
  }
  let frame;
  const mayClick = action.kind === 'click' && !action.trusted && !action.inspect;
  try {
    const inject = (func, args) => chrome.scripting.executeScript({
      target: { tabId }, injectImmediately:true, world:'ISOLATED', func, args
    });
    const mark = call?.notice;
    if (mark?.tabId === tabId && action.kind !== 'dismiss') {
      [frame] = await inject(inDocument, [action, mark.token]);
      // A redirect can replace the document. Only passive reads can start
      // afresh. A missing reply is never a cache miss.
      if (frame?.result?.missingRunner && ['snapshot','settle','notice','wake'].includes(action.kind)) {
        current(call);
        [frame] = await inject(pageAction, [action]);
      }
    } else [frame] = await inject(pageAction, [action]);
    if (mayClick && frame?.result == null) throw fail('page_unavailable');
  } catch (error) {
    if (!mayClick) throw error;
    current(call);
    call.session.snapshots.delete(tabId);
    throw fail('uncertain_input','Click response lost. Check the result without repeating input.');
  }
  if (frame?.result?.originChanged || frame?.result?.missingRunner) throw Object.assign(fail('target_changed'),{beforeInput:true});
  if (!frame || frame.result == null) throw fail('page_unavailable', 'The page did not answer. Observe it again.');
  if (action.kind === 'snapshot' && frame.result.controls) {
    // Keep page-local witness revisions private to this session's observation.
    const revisions = new Map();
    for (const control of frame.result.controls) {
      revisions.set(control.uid,control.revision);
      delete control.revision;
    }
    Object.defineProperty(frame.result,'revisions',{value:revisions});
  }
  if (["notice","snapshot","capture","confirmation","point"].includes(action.kind) || action.trusted) Object.defineProperty(frame.result,"documentId",{value:frame.documentId});
  return frame.result;
}

async function notice(tabId, call, method = call.session.method) {
  current(call);
  const previous = call.session.notice;
  if (previous && previous.tabId !== tabId) {
    page(previous.tabId, {kind:'dismiss',token:previous.token}).catch(() => {});
  }
  const token = crypto.randomUUID();
  const mark = call.session.notice = {tabId, token};
  const activity=activityNames[method];
  const label=activity?activity+' · '+call.client:call.client;
  const result=await page(tabId, { kind: 'notice', label, actor:call.client, color:ink(call.session), state:link.control, token });
  mark.documentId=result.documentId;
  call.notice=mark;
  current(call);
}

// Only observations can be repeated. A lost reply after a click never
// causes another dispatch, even when a later observation also fails.
function lostRead(error) {
  return error?.code==='page_unavailable' ||
    error?.message==='The message port closed before a response was received.';
}
async function readSnapshot(pageId,call,tab,options,deadline=Infinity) {
  const mark=call.session.notice;
  for (let attempt=0;;attempt++) {
    current(call);
    const recovering=attempt>0 || call.lostWake;
    if (recovering && (mark?.tabId!==pageId || !mark.documentId || call.session.notice!==mark))
      throw fail('target_changed');
    try {
      const view=await measure(call,'snapshot',()=>page(pageId,{
        ...options,kind:'snapshot',recovery:recovering?{token:mark.token,url:tab.url}:undefined
      }));
      current(call);
      if (recovering && (view.documentId!==mark.documentId || view.interrupted)) {
        call.session.snapshots.delete(pageId);
        throw fail(view.interrupted==='owner_input'?'owner_input':'target_changed');
      }
      return view;
    } catch(error) {
      current(call);
      const delay=attempt===0?40:100;
      if (!lostRead(error) || attempt>=2 || !mark?.documentId || performance.now()+delay>=deadline) throw error;
      await sleep(delay);
      current(call);
      const now=await target(pageId,call);
      if(now.url!==tab.url || now.windowId!==tab.windowId)throw fail('target_changed');
      if(performance.now()>=deadline)throw error;
    }
  }
}

function invalidateOthers(pageId, session) {
  for (const other of peers.values()) if (other !== session) other.snapshots.delete(pageId);
}

// Chrome limits visible captures across windows. Wait before dispatch,
// recheck the target after waiting and never retry a frame request.
async function visibleFrame(tab,call,verify) {
  const limit=chrome.tabs.MAX_CAPTURE_VISIBLE_TAB_CALLS_PER_SECOND;
  const start=performance.now();
  for(;;){
    await verify();
    current(call);
    if(!Number.isSafeInteger(limit)||limit<1)break;
    const now=performance.now();
    while(visibleFrames.length&&visibleFrames[0]<=now-1010)visibleFrames.shift();
    if(visibleFrames.length<limit){visibleFrames.push(now);break}
    const delay=visibleFrames[0]+1010-now;
    if(now+delay-start>1500)throw fail('capture_busy','Visible capture quota busy. No frame requested.');
    await sleep(delay);
    current(call);
  }
  return readFrame(call,()=>chrome.tabs.captureVisibleTab(tab.windowId,{format:'png'}));
}

// Chrome can leave a frame request pending while the display is asleep or
// the window is occluded. Only race pixel reads, never input. A late frame
// has no continuation that can publish it or release another call's lock.
async function readFrame(call, capture) {
  current(call);
  let timer;
  try {
    const cancelled = new Promise((_, reject) => {
      call.cancelCheck = () => reject(fail(call.peerError || 'stopped'));
      timer = setTimeout(() => reject(fail('capture_timeout',
        'Chrome did not paint a frame. No input sent. Use take_snapshot for page content.')), CAPTURE_TIMEOUT_MS);
    });
    const frame = await Promise.race([capture(), cancelled]);
    current(call);
    return frame;
  } finally {
    clearTimeout(timer);
    delete call.cancelCheck;
  }
}

// A fallback owns one explicitly observed tab for one operation. No raw CDP interface.
async function scopedFallback(tab, call, action, expected) {
  const tabId = tab.id;
  const scope = { tabId };
  const seen = call.session.snapshots.get(tabId);
  if (!seen?.documentId) throw fail('observe_first');
  const guard = async () => {
    const now = await target(tabId,call);
    if (now.pendingUrl || now.url !== tab.url || now.windowId !== tab.windowId ||
        seen !== call.session.snapshots.get(tabId)) throw fail('target_changed');
    if (action.kind!=='capture' && link.checkPeer) await recheck(call);
    current(call);
  };
  await guard();
  await chrome.debugger.attach(scope, '1.3');
  try {
    await guard();
    const capture = action.kind === 'capture';
    const checked = await page(tabId, action);
    current(call);
    if (checked.documentId !== seen.documentId || checked.error || checked.approval ||
        (!capture && (!expected || JSON.stringify(checked.intent) !== JSON.stringify(expected))))
      throw fail('target_changed');
    if (capture && !await chrome.permissions.contains({origins:['<all_urls>']}))
      throw fail('site_permission_required');
    current(call);
    if(action.visual){
      const witness=action.visual;
      if(!await chrome.permissions.contains({origins:['<all_urls>']}))throw fail('site_permission_required');
      const {data}=await readFrame(call,()=>chrome.debugger.sendCommand(scope,'Page.captureScreenshot',
        {format:'png',fromSurface:true,captureBeyondViewport:false}));
      if(await imageDigest(data)!==witness.digest)throw fail('target_changed','Capture changed. No click sent.');
      await guard();
      const final=await page(tabId,action);
      if(Date.now()>witness.until||final.documentId!==seen.documentId||JSON.stringify(final.intent)!==JSON.stringify(expected)||
        !await chrome.permissions.contains({origins:['<all_urls>']}))throw fail('target_changed');
      current(call);
    }
    if (capture) {
      const {data} = await readFrame(call, () => chrome.debugger.sendCommand(scope, 'Page.captureScreenshot',
        {format:'png',fromSurface:true,captureBeyondViewport:false}));
      await guard();
      const after = await page(tabId, action);
      if (after.documentId !== seen.documentId || after.error ||
          !await chrome.permissions.contains({origins:['<all_urls>']})) throw fail('target_changed');
      current(call);
      if(seen.surfaces?.length&&checked.viewport&&JSON.stringify(checked.viewport)===JSON.stringify(after.viewport)){
        const captureId=approvalId();
        call.session.visual={captureId,seen,tabId,windowId:tab.windowId,url:tab.url,
          digest:await imageDigest(data),viewport:after.viewport,until:Date.now()+30000};
        return {pageId:tabId,url:tab.url,title:tab.title,image:data,captureId,viewport:after.viewport,surfaces:seen.surfaces};
      }
      return { pageId:tabId, url:tab.url, title:tab.title, image:data };
    }
    const mouse = action.kind === 'click';
    const method = mouse ? 'Input.dispatchMouseEvent' : 'Input.dispatchKeyEvent';
    const params = expected.params;
    // Always finish the single press with its matching release, never retry it.
    try {
      await chrome.debugger.sendCommand(scope, method, {...params,type:mouse?'mousePressed':'rawKeyDown'});
      await chrome.debugger.sendCommand(scope, method, {...params,type:mouse?'mouseReleased':'keyUp'});
    } catch {
      throw fail('uncertain_input','Trusted action may have run. Observe the result. Never repeat it automatically.');
    }
    return {ok:true,trusted:true};
  } finally {
    await chrome.debugger.detach(scope).catch(() => {});
  }
}

async function imageDigest(data){
  const bytes=await crypto.subtle.digest('SHA-256',new TextEncoder().encode(data));
  return [...new Uint8Array(bytes)].join('.');
}
async function canvasClick(pageId,uid,point,call){
  const witness=call.session.visual;
  call.session.visual=null;
  if(!witness||witness.tabId!==pageId||witness.captureId!==point.captureId||Date.now()>witness.until||
     witness.seen!==call.session.snapshots.get(pageId)||call.task||hasUnresolved(call.session))throw fail('observe_first');
  const surface=witness.seen.surfaces.find(c=>c.uid===uid);
  if(!surface||![point.x,point.y].every(Number.isSafeInteger))throw fail('target_changed');
  const tab=await target(pageId,call);
  if(witness.url!==tab.url||witness.windowId!==tab.windowId)throw fail('target_changed');
  const {viewport,digest,until}=witness;
  const action={kind:'click',uid,trusted:true,visual:{viewport,digest,until,bounds:surface.bounds,x:point.x,y:point.y}};
  const first=await page(pageId,action);
  if(first.documentId!==witness.seen.documentId||!first.intent)throw fail('target_changed',first.message||'Canvas changed. No click sent.');
  current(call);
  if(call.session.mode!=='autopilot')await approve({session:call.session,port,id:approvalId(),pageId,show:true,
    details:{client:call.client,color:ink(call.session),origin:new URL(tab.url).origin,kind:'commitment',
      action:'Click observed canvas at '+point.x+', '+point.y,items:[],completed:0,remaining:1}});
  current(call);
  invalidateOthers(pageId,call.session);
  const sent=await scopedFallback(tab,call,action,first.intent);
  return after(pageId,call,{...sent,effect:'unverified',next:'Verify the visible result. Never repeat uncertain input.'});
}

function remember(view) {
  const seen = new Set(view.controls.map(c => c.uid));
  seen.documentId = view.documentId;
  seen.revisions = view.revisions;
  seen.surfaces = view.controls.filter(c=>c.role==='canvas'&&c.bounds&&!c.disabled&&!c.sensitive).map(c=>({uid:c.uid,bounds:c.bounds}));
  seen.focus = view.focus?.key ?? null;
  return seen;
}

async function act(pageId, call, action, glide = 160) {
  const snapshots = call.session.snapshots.get(pageId);
  call.uid=action.uid;
  if (action.uid ? !snapshots?.has(action.uid) : !snapshots) throw fail('stale_uid', 'Take a fresh snapshot of this tab before acting.');
  if (action.kind==="key") action.focus=snapshots.focus||null;
  if (action.kind==='click') action.revision=snapshots.revisions?.get(action.uid);
  const tab = await target(pageId,call);
  await notice(pageId, call, action.append ? 'append' : action.kind);
  if (link.checkPeer) await recheck(call);
  invalidateOthers(pageId, call.session);
  if (!call.task && (action.kind === 'click' || action.kind === 'fill')) {
    // Glide the owner-visible pointer to the target before dispatching.
    const probe = action.kind === 'click' && !action.trusted;
    const pointRequest = { kind:'point', uid:action.uid, probe, revision:action.revision,
      waitForEnable:!!action.fieldProofs?.length };
    let point = await page(pageId, pointRequest);
    if (probe && point.documentId !== snapshots.documentId) throw fail('target_changed');
    if (probe && point.waitForOriginal) {
      // Only repeat the passive hit test. Never repeat a dispatch or look up a
      // replacement by name. A new document, witness or route ends this wait.
      const until = performance.now() + 750;
      do {
        await sleep(75);
        current(call);
        if (performance.now() >= until) break;
        const probeResult = await page(pageId, { ...pointRequest, checkOnly:!!point.positioned });
        if (probeResult.documentId !== snapshots.documentId)
          throw fail('target_changed','Document changed before click. Nothing sent.');
        if (performance.now() >= until) break;
        point = { ...probeResult, positioned:point.positioned || probeResult.positioned };
      } while (point.waitForOriginal);
      if (!point.error) {
        const now = await target(pageId,call);
        if (now.url !== tab.url || now.windowId !== tab.windowId ||
            call.session.snapshots.get(pageId) !== snapshots)
          throw fail('target_changed','Tab changed before click. Nothing sent.');
      }
    }
    if (point.error) throw fail(point.error, point.message);
    if (action.expectedName) action.box=point.box;
    // A background document can report itself visible. Only wait for motion
    // in a selected tab or a visible split pane. Keep every dispatch check.
    if (point.animate && (tab.active || tab.splitViewId >= 0)) await sleep(glide);
    if (link.checkPeer) await recheck(call);
  }
  current(call);
  if(action.expectedName) {
    if(Date.now()>=action.until)throw fail('deadline');
    call.dispatching=true;
    call.progress({completed:call.done,uncertain:true});
  }
  let result = await page(pageId, call.task ? {...action,inspect:true} : action);
  if(action.expectedName && result.error && result.beforeInput)call.dispatching=false;
  if (result.approval) {
    const opener = result.opener;
    if(opener)call.session.dialog=null;
    current(call);
    if (result.origin !== new URL(tab.url).origin) throw fail('target_changed');
    const pending=await authorize(call,pageId,result,call.task);
    if (pending) return pending;
    let reservation;
    let attempted=false;
    try {
      if (call.grant) reservation=await reserve(call,call.grant,call.subject);
      const latest=await target(pageId,call);
      if (latest.url!==tab.url || latest.windowId!==tab.windowId) throw fail('target_changed');
      if (link.checkPeer) await recheck(call);
      current(call);
      action = { ...action, approved: result.review };
      if(opener&&!action.trusted)action.opening=crypto.randomUUID();
      if(call.single){
        // Consume a standalone decision before sending. A lost reply must not reopen it.
        action.confirming=call.single.d.token;
        await consumeConfirmation(call, pageId);
        current(call);
      }
      attempted=true;
      result = await page(pageId, action);
      if(opener && !result.error && !action.trusted && result.ok)
        call.opened={action:opener,token:action.opening,documentId:snapshots.documentId,windowId:tab.windowId,url:tab.url};
      // Only the click handler's explicit pre-input failures can relinquish
      // a receipt. A missing reply or a failed release is always uncertain.
      if (reservation && result.error && result.beforeInput) await releaseUnsent(reservation);
      if (call.single && result.error && result.beforeInput) await chrome.storage.local.remove(call.single.key);
    } catch(error) {
      if (reservation && (!attempted || error.beforeInput)) await releaseUnsent(reservation);
      throw error;
    }
  }
  if (result.error) throw fail(result.error, result.message);
  if(action.kind==='click'&&!call.opened)call.session.dialog=null;
  if (action.trusted) return scopedFallback(tab,call,action,result.intent);
  if(action.kind==='fill'&&result.ok&&result.value!=='(hidden)'&&!action.expectedName){
    const proof={kind:'readback',uid:action.uid,value:result.selection!=null?result.value:(action.append?result.value:action.value),selection:result.selection};
    if(result.selection!=null)await page(pageId,{kind:'settle',quiet:200,max:1200});
    current(call);
    if(!action.append&&!(await page(pageId,proof)).ok)throw fail('value_mismatch','Field changed after input. Verify the result. Never replay.');
    if(call.proofs)call.proofs.push(proof);
  }
  if (result.watchText) {
    call.afterText = action.afterText;
    delete result.watchText;
  }
  return result;
}

const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

// Preserve the action receipt but never treat an unfinished document as proof.
function loadingReceipt(pageId,call,result) {
  call.session.snapshots.delete(pageId);
  return {...result,pageId,after:null,note:'Page still loading. Use wait_for to verify the result. Do not repeat the action.'};
}

// Reuse a freshly checked tab only within this call. The snapshot still checks
// the live route, window and permissions again after reading the document.
async function loaded(pageId, call, options, complete=true, title) {
  const tab = await target(pageId,call);
  if (!complete && tab.status==='loading') {
    if(title)await group(tab,call,title);
    return loadingReceipt(pageId,call,await info(tab,call.session));
  }
  // Grouping and passive observation can run together. Read back final tab
  // details after grouping, even for early, explicitly partial observations.
  if(title)call.grouping=group(tab,call,title);
  try {
    const early=options.controlQuery || options.atLoad;
    if(!early)await notice(pageId,call);
    const reply=await after(pageId,call,{pageId},early?{tab,options}:undefined);
    return {...(call.loadDetails ?? await info(tab,call.session)),...reply};
  } finally {
    if(call.grouping)await call.grouping;
  }
}

// Return the page as the action left it, so the agent needs no extra round
// trip to verify. Wait for navigation or for the DOM to go quiet first.
// Observe only the approved opener's document, independently of the returned controls page.
async function observeConfirmation(pageId,call){
  const opened=call.opened;
  const deadline=performance.now()+2000;
  let shell;
  do {
    current(call);
    const tab=await target(pageId,call);
    if(tab.windowId!==opened.windowId||tab.url!==opened.url||tab.pendingUrl)return;
    const proof=await page(pageId,{kind:'confirmation',token:opened.token,shell});
    current(call);
    if(proof.documentId!==opened.documentId||proof.url!==opened.url)return;
    if(proof.uid&&proof.dialogId){
      call.confirmation={...opened,pageId,uid:proof.uid,proof:proof.dialogId,until:Date.now()+120000};
      return;
    }
    if(!proof.wait)return;
    shell=proof.shell;
    await sleep(100);
  }while(performance.now()<deadline);
}
const AFTER = { limit: 150, textLimit: 4000 };
async function after(pageId, call, result, arrival) {
  try {
    current(call);
    if (arrival) {
      const view = await methods.snapshot({pageId, ...AFTER, ...arrival.options, atLoad:true}, call, arrival);
      return { ...result, after: view };
    }
    const complete=await measure(call, 'settle', async () => {
      // A late navigation shares the same load budget as an immediate one.
      const deadline=performance.now()+10000;
      let tab = await chrome.tabs.get(pageId);
      if (tab.status !== 'loading' && !tab.pendingUrl) {
        // A navigation can freeze the old document, including its quiet timer.
        // Bound only this passive wait in the worker. Never race or repeat input.
        let timer,updated;
        try {
          await Promise.race([
            new Promise(resolve=>{
              updated=(id,change)=>{if(id===pageId && change.status==='loading')resolve()};
              chrome.tabs.onUpdated.addListener(updated);
            }),
            page(pageId, { kind: 'settle', quiet: 200, max: 2500, afterText:call.afterText }).catch(() => sleep(250)),
            new Promise(resolve => { timer = setTimeout(resolve, 2750); }),
          ]);
        } finally { clearTimeout(timer); chrome.tabs.onUpdated.removeListener(updated); }
        current(call);
        tab=await chrome.tabs.get(pageId);
      }
      return tab.status !== 'loading' && !tab.pendingUrl ||
        (await load(call,null,{id:pageId,timeout:Math.max(0,deadline-performance.now())})).complete;
    });
    current(call);
    if (!complete && (await target(pageId,call)).status==='loading') return loadingReceipt(pageId,call,result);
    if(call.opened)await observeConfirmation(pageId,call);
    current(call);
    const reply={ ...result, after: await methods.snapshot({ pageId, ...AFTER }, call) };
    if(call.confirmation&&reply.after){
      const seen=call.session.catalog.get(pageId);
      if(seen?.documentId===call.opened.documentId&&seen.route===call.opened.url)
        call.session.dialog=call.confirmation;
    }
    return reply;
  } catch (error) {
    const clicked = result.ok && (call.session.method==='click' || result.submitted);
    if (clicked) {
      call.session.snapshots.delete(pageId);
      if (['target_changed','site_blocked','site_permission_required'].includes(error?.code))
        throw fail(error.code,'Click sent. Readback unavailable. Do not repeat input.');
    }
    if (link.managed || ['stopped','target_changed','site_blocked','site_permission_required'].includes(error?.code)) throw error;
    return { ...result, after: null, note: 'The page could not be read after this action. Take a snapshot before continuing.' };
  }
}

// A frozen document may never run its timer. Race only the passive hint,
// then poll from the worker without accumulating more observers in that tab.
async function waitForChange(pageId,call,remaining) {
  const ms=Math.min(remaining,250);
  if(call.observerStalled)return sleep(ms);
  let timer;
  try {
    const woke=await Promise.race([
      page(pageId,{kind:'wake',ms}).then(()=>true,error=>{
        current(call);
        if(!lostRead(error))throw error;
        call.lostWake=true;
        return sleep(ms).then(()=>false);
      }),
      new Promise(resolve=>{timer=setTimeout(()=>resolve(false),Math.min(remaining,ms+75))})
    ]);
    if(!woke)call.observerStalled=true;
  } finally { clearTimeout(timer); }
}

// Limit the sequence to a single document and hold the ordinary tab lock.
// An observer can wake the verifier. Only an exact, unambiguous read can advance it.
async function verified({pageId,first,steps},call) {
  let completed=0,uncertain=false,uid=first;
  const deadline=performance.now()+12000;
  const until=Date.now()+12000;
  call.done=0;
  const stop = reason => ({ok:false,pageId,completed,stoppedAt:completed+1,uncertain,reason,
    next:'Stop. Never replay. Observe only if still permitted.'});
  if (!Array.isArray(steps)||!steps.length||steps.length>6||
      !call.session.snapshots.get(pageId)?.has(first)) return stop('observe_first');
  const origin=await target(pageId,call);
  const doc=first.split('-')[0];
  // Check every matching control across the document, including duplicates
  // beyond the first page. Only the terminal step can expect a text line.
  const verified={names:steps.flatMap(s=>[s.name,s.expect]).filter(Boolean),line:steps.at(-1).expectText};
  async function read(end,tab) {
    current(call);
    if (performance.now()>deadline) throw fail('deadline');
    tab ??= await target(pageId,call);
    if(tab.pendingUrl||tab.url!==origin.url||tab.windowId!==origin.windowId) throw fail('navigation');
    const view=await readSnapshot(pageId,call,tab,{verified},end);
    current(call);
    if(view.doc!==doc||view.controlsTruncated||view.incomplete) throw fail('incomplete_or_changed_document');
    call.session.snapshots.set(pageId,remember(view));
    return view;
  }
  function exact(view,name) {
    const hits=view.controls.filter(c=>c.name===name);
    if(hits.length>1) throw fail('ambiguous_target');
    return hits[0];
  }
  try {
    let view=await read(deadline,origin);
    for(const step of steps){
      let control=exact(view,step.name);
      // A form can briefly lock a previously observed field during validation.
      // Wait only on that exact control before dispatching any input.
      const unlockBy=Math.min(deadline,performance.now()+1000);
      const next=step.expect && exact(view,step.expect);
      while(control?.uid===uid && control.disabled && !control.sensitive){
        if(next ? !next.disabled || next.sensitive : view.linePresent)break;
        const left=unlockBy-performance.now();
        if(left<=0)break;
        await waitForChange(pageId,call,left);
        view=await read(unlockBy);
        if(step.expect && exact(view,step.expect)?.uid!==next?.uid)return stop('target_changed');
        control=exact(view,step.name);
      }
      if(!control||control.uid!==uid||control.disabled||control.sensitive) return stop('stale_target');
      // An existing disabled result can become ready. Bind that transition
      // to the same element rather than accepting a replacement by label.
      const pending=step.expect&&exact(view,step.expect);
      if(pending?.sensitive)return stop('single_action_required');
      if(step.expect ? pending&&!pending.disabled : view.linePresent)return stop('condition_already_true');
      if(!['click','fill'].includes(step.action)) return stop('unsupported_action');
      if(step.action==='click'&&!/^(?:start|next|back|continue|open|close|expand|collapse|show|hide|ready|increment|compute|calculate|preview|refresh|filter|sort|search)$/i.test(step.name))
         return stop('single_action_required');
      const action={kind:step.action,uid,expectedName:step.name,expectedUrl:origin.url,value:step.value,
        absent:step.expect,disabledUid:pending?.uid,absentText:step.expectText,until};
      current(call);
      await act(pageId,call,action,95);
      uncertain=true;
      const end=Math.min(performance.now()+DEFAULT_WAIT_MS,deadline);
      for(;;){
        view=await read(end);
        const hit=step.expect && exact(view,step.expect);
        if(pending&&hit&&hit.uid!==pending.uid)return stop('target_changed');
        if(step.expect ? hit&&!hit.disabled&&!hit.sensitive : view.linePresent){
          uid=hit?.uid;
          break;
        }
        const remaining=end-performance.now();
        if(remaining<=0)return stop('condition_timeout');
        await waitForChange(pageId,call,remaining);
      }
      completed++;uncertain=false;call.done=completed;call.dispatching=false;
      call.progress({completed,uncertain:false});
    }
    return {ok:true,pageId,completed,uncertain:false};
  }catch(error){uncertain=uncertain||!!call.dispatching;return stop(error.code||'interrupted');}
}
const methods = {
  verified,
  async handoff({pageId,focusWindow=false},call){
    const tab=await target(pageId,call);
    if(!link.managed)throw fail('observe_first');
    if(!call.session.snapshots.has(pageId))await methods.snapshot({pageId},call,{tab});
    const seen=call.session.snapshots.get(pageId);
    if(!seen?.documentId)throw fail('observe_first');
    if(!tab.active||tab.pendingUrl)throw fail('target_changed');
    await recheck(call);
    if(focusWindow===true){
      const view=await page(pageId,{kind:'capture'});
      if(view.documentId!==seen.documentId)throw fail('target_changed');
      if(call.session.mode!=='autopilot')await approve({session:call.session,port,id:approvalId(),pageId,show:true,
        details:{client:call.client,color:ink(call.session),origin:new URL(tab.url).origin,kind:'commitment',
          action:'Focus the observed Chrome window for desktop handoff',items:[],completed:0,remaining:1}});
      const latest=await target(pageId,call);
      if(!latest.active||latest.windowId!==tab.windowId||latest.url!==tab.url||
         (await page(pageId,{kind:'capture'})).documentId!==seen.documentId)throw fail('target_changed');
      current(call);
      await chrome.windows.update(tab.windowId,{focused:true});
      const focused=(await chrome.windows.getAll()).filter(w=>w.focused);
      if(focused.length!==1||focused[0].id!==tab.windowId||
         (await chrome.windows.getLastFocused()).id!==tab.windowId||
         (await page(pageId,{kind:'capture'})).documentId!==seen.documentId)
        throw fail('target_changed','Chrome focus unverified. No desktop session issued. Reobserve before input.');
    }
    const currentTab=await target(pageId,call);
    current(call);
    if(!currentTab.active||currentTab.pendingUrl||currentTab.windowId!==tab.windowId||currentTab.url!==tab.url)
      throw fail('target_changed');
    if (call.session.notice) {
      const {tabId,token}=call.session.notice;
      await page(tabId,{kind:'dismiss',token}).catch(()=>{});
      call.session.notice=null;
    }
    return {ready:true};
  },
  async pages({query,windowId,observeTitle}, call) {
    const words = String(query || '').toLowerCase().split(/\s+/).filter(Boolean);
    const tabs = await chrome.tabs.query({windowType:'normal',...(windowId?{windowId}:{})});
    let visible=tabs.filter(t=>!t.incognito&&/^https?:/.test(t.url||'')&&!siteBlocked(t.url));
    if (link.managed) visible = await listedTabs(call, visible);
    const groups = new Map();
    const all = await Promise.all(visible.map(tab => info(tab, call.session, groups)));
    current(call);
    const pages=all.filter(t=>words.every(w=>[t.title,t.url,t.group].join(' ').toLowerCase().includes(w)));
    const out={pages};
    if(call.session.closedHere?.size)out.closedHere=[...call.session.closedHere];
    if(observeTitle){
      const hits=pages.filter(t=>t.title===observeTitle);
      if(hits.length===1&&!hits[0].inUseByAnotherAgent&&hits[0].status==='complete'){
        const {pageId,url}=hits[0];
        if(busy.has(pageId))return out;
        busy.set(pageId,call);
        try{
          const tab=await target(pageId,call);
          if(tab.title!==observeTitle||tab.url!==url||tab.pendingUrl||tab.discarded)return out;
          const snap=await methods.snapshot({pageId},call,{tab});
          const final=await target(pageId,call);
          if(final.title===observeTitle&&final.url===url&&!final.pendingUrl)out.snapshot=snap;
          else call.session.snapshots.delete(pageId);
        }finally{busy.delete(pageId)}
      }
    }
    return out;
  },
  async wait({pageId,text,control,role,timeout=DEFAULT_WAIT_MS},call){
    if(!!text===!!control||role&&!control)throw fail('invalid_arguments');
    const start=performance.now();
    const initial=await target(pageId,call);
    await notice(pageId,call);
    for(;;){
      current(call);
      const tab=await target(pageId,call);
      if(tab.url!==initial.url||tab.windowId!==initial.windowId||tab.pendingUrl)throw fail('target_changed');
      const view=await readSnapshot(pageId,call,tab,{
        waitControl:control,controlRole:role,waitText:text,limit:300,textLimit:20000
      },start+timeout);
      current(call);
      const now=await target(pageId,call);
      current(call);
      if(now.url!==initial.url||now.windowId!==initial.windowId||now.pendingUrl||view.route!==initial.url)
        throw fail('target_changed');
      if(view.match==='ambiguous')throw fail('ambiguous_target');
      if(view.match==='incomplete')throw fail('incomplete_observation','Cannot verify a unique control in this document.');
      if(view.controls){
        catalogView(view,call.session,pageId);
        if(!view.match)await reconcile(call,pageId);
        call.session.snapshots.set(pageId,remember(view));
        return {...await info(now,call.session),...view};
      }
      const left=timeout-(performance.now()-start);
      if(left<=0)throw fail('condition_timeout');
      await waitForChange(pageId,call,left);
    }
  },
  async append({pageId,uid,text},call){
    return after(pageId,call,await act(pageId,call,{kind:'fill',uid,append:true,value:text}));
  },
  async finish({project,resultPages=[],handoffPages=[],temporaryPages=[]},call){
    resetAuthority(call.session,'task_finished');
    const keep=[...resultPages,...handoffPages],all=[...keep,...temporaryPages];
    if(all.length!==new Set(all).size)throw fail('duplicate_page');
    const groups=new Set(),closed=[],collapsed=[];
    const title=projectName(project,call);
    for(const id of all){
      if(!owns(id,call.session)||busy.has(id))throw fail('not_owned');
      const tab=await target(id,call);
      if(tab.pendingUrl)throw fail('target_changed');
      if(keep.includes(id)&&tab.groupId>=0&&call.session.groups.get(tab.windowId+'|'+title)===tab.groupId)groups.add(tab.groupId);
    }
    try{
      for(const id of temporaryPages){
        current(call);
        if(!owns(id,call.session)||busy.has(id))throw fail('target_changed');
        busy.set(id,call);
        try{await methods.close({pageId:id},call);closed.push(id)}finally{busy.delete(id)}
      }
      for(const id of groups){
        const tabs=await chrome.tabs.query({groupId:id});
        if(!tabs.length||tabs.some(t=>!owns(t.id,call.session)||t.active))continue;
        if(link.checkPeer)await recheck(call);
        const group=await chrome.tabGroups.get(id);
        current(call);
        if(group.title!==title)continue;
        await chrome.tabGroups.update(id,{collapsed:true});
        if((await chrome.tabGroups.get(id)).collapsed)collapsed.push(id);
      }
      current(call);
      for(const id of keep){
        if(owns(id,call.session))owners.delete(id);
        call.session.snapshots.delete(id);
      }
      if(call.session.notice){
        const {tabId,token}=call.session.notice;
        await page(tabId,{kind:'dismiss',token}).catch(()=>{});
        call.session.notice=null;
      }
      return {project:title,resultPages,handoffPages,closed,collapsed,
        ...(call.session.closedHere?.size?{closedHere:[...call.session.closedHere]}:{}),uncollapsed:[...groups].filter(id=>!collapsed.includes(id))};
    }catch(e){
      return {ok:false,closed,collapsed,reason:e.code||'interrupted',uncertain:true,next:'Stop. Verify prior effects. Never replay.'};
    }
  },
  async open({url,project,visualWindow=false,controlQuery,controlExact,controlRole,atLoad},call){
    const title=projectName(project,call);
    const href = web(url);
    await requireSite(href);
    await checkSite(call,href);
    current(call);
    const {id,complete} = await measure(call, 'load', () => load(call,async () => {
      const tab = visualWindow?(await chrome.windows.create({url:href,focused:false,type:'normal'})).tabs?.[0]:await chrome.tabs.create({url:href,active:false});
      if(!tab?.id)throw fail('open_uncertain','Check list_pages. Never reopen an uncertain tab.');
      try {
        current(call);
        if(busy.has(tab.id))throw fail("tab_busy");
        call.created=tab.id;busy.set(tab.id,call);
        call.session.closedHere?.delete(tab.id);
        owners.set(tab.id, { session: call.session, client: call.client, expires: 0 });
        return tab;
      } catch (error) {
        chrome.tabs.remove(tab.id).catch(() => {});
        throw error;
      }
    }));
    current(call);
    return loaded(id, call, {controlQuery, controlExact, controlRole, atLoad},complete,title);
  },
  async navigate({ pageId, url, controlQuery, controlExact, controlRole, atLoad }, call) {
    const href = web(url);
    await requireSite(href);
    current(call);
    const tab = await target(pageId,call);
    current(call);
    if (!owns(pageId, call.session) && (!call.session.snapshots.has(pageId) || tab.pendingUrl)) {
      throw fail('observe_first', 'Take a fresh snapshot before navigating a shared tab.');
    }
    invalidateOthers(pageId, call.session);
    call.session.snapshots.delete(pageId);
    await checkSite(call,href);
    current(call);
    const {complete}=await measure(call, 'load', () => load(call,() => chrome.tabs.update(pageId, { url: href })));
    return loaded(pageId, call, {controlQuery, controlExact, controlRole, atLoad},complete);
  },
  async snapshot({ pageId, offset, limit, textOffset, textLimit, controlQuery, controlExact, controlRole, atLoad }, call, arrival) {
    const tab = arrival?.tab ?? await target(pageId,call);
    const read = noticeToken => readSnapshot(pageId,call,tab,{
      noticeToken, controlQuery, controlExact, controlRole,
      offset:offset||0, limit:limit||300, textOffset:textOffset||0, textLimit:textLimit||6000
    });
    if (call.notice?.tabId !== pageId) await notice(pageId,call);
    let snapshot = await read(call.notice.token);
    current(call);
    if (snapshot.noticeMissing) {
      await notice(pageId,call);
      snapshot = await read(call.notice.token);
      current(call);
    }
    if(call.grouping)await call.grouping;
    current(call);
    const early = controlQuery || atLoad || call.afterText;
    const now = early ? await target(pageId,call) : await chrome.tabs.get(pageId);
    current(call);
    if (snapshot.noticeMissing || now.pendingUrl || now.windowId !== tab.windowId ||
        now.url !== tab.url || snapshot.route !== tab.url ||
        (early && (tab.status !== 'complete' || now.status !== 'complete'))) {
      call.session.snapshots.delete(pageId);
      throw fail('target_changed');
    }
    // Neither a filtered list nor an early read proves an action or a missing item.
    if (atLoad || call.afterText) snapshot.partial = true;
    catalogView(snapshot,call.session,pageId);
    if (!controlQuery && !atLoad && !call.afterText) await reconcile(call,pageId);
    if (controlQuery && snapshot.match !== 'unique') call.session.snapshots.delete(pageId);
    else call.session.snapshots.set(pageId, remember(snapshot));
    const details = await info(now,call.session);
    call.loadDetails = details;
    return { ...details, ...snapshot };
  },
  async click({ pageId, uid, trusted, task, afterText, visual }, call) {
    call.task=task;
    if(visual!=null){
      if(trusted!==true||task||afterText)throw fail('invalid_arguments');
      return canvasClick(pageId,String(uid),visual,call);
    }
    const result=await act(pageId,call,{kind:'click',uid:String(uid),trusted:trusted===true,afterText:task?undefined:afterText});
    if (result.preflight) return result;
    const reply=await after(pageId,call,result);
    if(call.single){
      reply.effect='unverified';
      reply.next='Check the external result. A sent confirmation does not prove completion. Never replay.';
    }
    return reply;
  },
  async fill({ pageId, uid, value }, call) {
    return after(pageId, call, await act(pageId, call, { kind: 'fill', uid: String(uid), value: String(value ?? '') }));
  },
  // Fields in order, each with the same checks as fill. Never replay: on a
  // failure, say exactly what already happened and stop.
  async fill_form({ pageId, fields, submit, afterText }, call) {
    const filled = [];
    call.proofs=[];
    const list = Array.isArray(fields) ? fields : [];
    for (const [i, f] of list.entries()) {
      try {
        const r = await act(pageId, call, { kind: 'fill', uid: String(f.uid), value: String(f.value ?? '') }, 60);
        filled.push({ uid: String(f.uid), value: r.value });
      } catch (error) {
        const done = filled.length ? `Fields 1-${filled.length} (${filled.map(x => x.uid).join(', ')}) were filled; do not refill them. ` : 'The current field may have changed. Do not replay. ';
        throw fail(error.code || 'failed', `fill_form stopped at field ${i + 1} (${f.uid}): ${error.message || error.code}. ${done}${submit != null ? 'Submit was not clicked. ' : ''}Observe the page before continuing.`);
      }
    }
    let submitted = false;
    if (submit != null) {
      try {
        current(call);
        if(call.proofs.length && !(await page(pageId,{kind:'readback',proofs:call.proofs})).ok)
          throw fail('value_mismatch','A field changed. Submit withheld. Do not replay.');
        await act(pageId, call, { kind:'click', uid:String(submit), afterText, fieldProofs:call.proofs }, 60);
        submitted = true;
      } catch (error) {
        throw fail(error.code || 'failed', `All ${filled.length} fields were filled, but submit (${submit}) failed: ${error.message || error.code}. Observe the page before continuing.`);
      }
    }
    return after(pageId, call, { ok: true, filled, submitted });
  },
  async hover({ pageId, uid }, call) {
    return after(pageId, call, await act(pageId, call, { kind: 'hover', uid: String(uid) }));
  },
  scroll({ pageId, direction, amount, uid }, call) {
    const action = { kind: 'scroll', direction: direction || 'down', amount: Math.max(1, Math.min(4000, Number(amount) || 600)) };
    if (uid != null) action.uid = String(uid);
    return act(pageId, call, action);
  },
  async key({ pageId, key, trusted }, call) {
    return after(pageId, call, await act(pageId, call, { kind: 'key', key: String(key), trusted:trusted===true }));
  },
  async back({ pageId }, call) {
    const tab = await target(pageId,call);
    if (link.checkPeer) await recheck(call);
    current(call);
    if (!owns(pageId, call.session) && !call.session.snapshots.has(pageId)) {
      throw fail('observe_first', 'Take a fresh snapshot before using a shared tab.');
    }
    invalidateOthers(pageId, call.session);
    call.session.snapshots.delete(pageId);
    await page(pageId, { kind: 'history' });
    const complete=await measure(call, 'load', async () => {
      await sleep(80);
      return (await load(call,null,{id:pageId,timeout:8000})).complete;
    });
    return loaded(pageId, call, {},complete);
  },
  async reload({ pageId, atLoad }, call) {
    const tab = await target(pageId,call);
    if (link.checkPeer) await recheck(call);
    current(call);
    if (!owns(pageId, call.session) && !call.session.snapshots.has(pageId)) {
      throw fail('observe_first', 'Take a fresh snapshot before using a shared tab.');
    }
    invalidateOthers(pageId, call.session);
    call.session.snapshots.delete(pageId);
    await measure(call,'load',()=>load(call,()=>chrome.tabs.reload(pageId),{id:pageId,timeout:8000,reload:true}));
    current(call);
    return loaded(pageId, call, {atLoad});
  },
  async screenshot({ pageId, allowDebugger }, call) {
    const tab = await target(pageId,call);
    await notice(pageId, call);
    current(call);
    // captureVisibleTab accepts a window, never a tab. Do not change user focus.
    if (!await chrome.permissions.contains({origins:['<all_urls>']}))
      throw fail('site_permission_required','Tab screenshots need all-sites permission. No capture taken.');
    if (allowDebugger===true) return scopedFallback(tab,call,{kind:'capture'});
    // Notice and permission checks can outlive a tab activation. Use the
    // pre-capture read below, keeping the original URL and window pinned.
    let active = tab.active;
    if (capturing.has(tab.windowId)) throw fail('capture_busy');
    capturing.add(tab.windowId);
    let changed = false;
    const switchTab = event => { if (event.windowId === tab.windowId) changed = true; };
    const navigate = (id, delta) => { if (id === pageId && (delta.url || delta.status === 'loading')) changed = true; };
    const verify = async () => {
      const now = await target(pageId,call);
      current(call);
      if (changed || (active && !now.active) || now.windowId !== tab.windowId || now.url !== tab.url || now.pendingUrl)
        throw fail('target_changed', 'Discarded capture. Observe the intended tab again.');
      if (!now.active) throw fail('background_tab', 'Use take_snapshot for an inactive tab.');
      active = true;
    };
    chrome.tabs.onActivated.addListener(switchTab);
    chrome.tabs.onUpdated.addListener(navigate);
    try {
      const data = await visibleFrame(tab,call,verify);
      await verify();
      if (changed) throw fail('target_changed');
      return { pageId, url: tab.url, title: tab.title, image: data.slice(data.indexOf(',') + 1) };
    } finally {
      chrome.tabs.onUpdated.removeListener(navigate);
      chrome.tabs.onActivated.removeListener(switchTab);
      capturing.delete(tab.windowId);
    }
  },
  async close({ pageId, expectedTitle }, call) {
    const owner = owners.get(pageId);
    const mine = owner && owner.session === call.session;
    const reclaim = owner && !owner.session && call.session.snapshots.has(pageId);
    const shared=!mine&&!reclaim;
    const seen=call.session.snapshots.get(pageId);
    if(shared&&(owner||!seen?.documentId||typeof expectedTitle!=='string'||!expectedTitle.trim()))
      throw fail('not_owned','Closing a pre-existing tab requires a fresh observation, exact title and one owner decision.');
    const tab=await target(pageId,call);
    if(shared){
      if(tab.title!==expectedTitle||tab.pinned||tab.audible||tab.active||tab.groupId>=0||
        (await page(pageId,{kind:'capture'})).documentId!==seen.documentId)throw fail('target_changed');
      current(call);
      await approve({session:call.session,port,id:approvalId(),pageId,show:true,
        details:{client:call.client,color:ink(call.session),origin:new URL(tab.url).origin,kind:'commitment',
          action:'Close existing tab',item:tab.title,items:[],completed:0,remaining:1}});
    }
    if(tab.pendingUrl)throw fail('target_changed');
    if(link.checkPeer)await recheck(call);
    const latest=await target(pageId,call);
    current(call);
    if(latest.pendingUrl||latest.url!==tab.url||latest.windowId!==tab.windowId||owners.get(pageId)!==owner)
      throw fail('target_changed');
    if(shared&&(latest.active||latest.pinned||latest.audible||latest.groupId>=0||latest.title!==expectedTitle||
        call.session.snapshots.get(pageId)!==seen||(await page(pageId,{kind:'capture'})).documentId!==seen.documentId))
      throw fail('target_changed');
    current(call);
    await chrome.tabs.remove(pageId);
    forgetTab(pageId);
    return { closed: pageId };
  },
};

// The native desk and toolbar review the same request. Closing a view does
// not decide it. Only a user decision or a change of authority settles it.
function postReview(entry, op, args={}) {
  if (entry.port === port) port?.postMessage({op,id:entry.id,peer:entry.session.peer,...args});
}
function approvalId() {
  return crypto.randomUUID().replaceAll('-','');
}
function reviewList() {
  return [...approvals.values(),...grants.values()].filter(e=>e.show).map(e=>({
    id:e.id,...e.details,active:grants.has(e.id),...counts(e)
  }));
}
function counts(entry) {
  return {
    completed:entry.completed || 0,missing:entry.missing || 0,
    remaining:entry.items?.size ?? entry.details.remaining,
    uncertain:entry.pending?.uncertain ? 1 : 0,
  };
}
function withdraw(entry) {
  grants.delete(entry.id);
  postReview(entry,'withdrawReview');
}
function clearGrants(session,pageId) {
  for (const entry of grants.values()) if (entry.session===session &&
    (pageId==null || entry.pageId===pageId)) withdraw(entry);
}
function resetAuthority(session,reason) {
  session.catalog.clear();
  session.dialog=null;
  session.visual=null;
  clearGrants(session);
  for (const entry of approvals.values()) if (entry.session===session) settleApproval(entry.id,reason);
}
function revokeReview(id) {
  const entry=grants.get(id);
  if (!entry) return;
  const call=entry.session.call;
  if (call?.grant===entry) {
    call.peerError='permission_revoked';
    call.cancelCheck?.();
  }
  withdraw(entry);
}
function settleApproval(id,decision) {
  const entry=approvals.get(id);
  if (!entry) return;
  approvals.delete(id);
  clearTimeout(entry.timer);
  if (decision==='once' || decision==='all' && entry.items?.size) {
    if (entry.items?.size) {
      if (decision==='once') {
        entry.items=new Map([[entry.first.id,entry.first]]);
        if (entry.first.operation!=='send') entry.details.items=[entry.first.name];
      }
      grants.set(id,entry);
      postReview(entry,'reviewProgress',{...counts(entry),items:entry.details.items});
    } else withdraw(entry);
    entry.resolve();
  } else {
    withdraw(entry);
    if (decision==='deny' && entry.items) entry.session.declined=entry.signature;
    entry.reject(fail(decision==='deny'?'owner_declined':decision || 'approval_dismissed'));
  }
  badge();
}
function approve(entry) {
  if (entry.items && entry.session.declined===entry.signature) throw fail('owner_declined','This request was declined. Nothing sent.');
  return new Promise((resolve,reject)=>{
    Object.assign(entry,{resolve,reject});
    approvals.set(entry.id,entry);
    postReview(entry,'review',{call:entry.session.call.id,details:entry.details});
    // Production reviews have no countdown. An isolated failure fixture may
    // deliberately configure an early expiry to exercise cancellation.
    if (config?.approvalTimeoutMs>0) entry.timer=setTimeout(()=>settleApproval(entry.id,'approval_timeout'),config.approvalTimeoutMs);
    badge();
  });
}

function catalogView(view,session,pageId) {
  const {inventory=[],context,partial,proofs=[],total,notices=[],route}=view;
  delete view.notices;
  delete view.route;
  delete view.proofs;
  delete view.total;
  delete view.inventory;
  delete view.context;
  delete view.partial;
  if (!context) return;
  const last=session.catalog.get(pageId);
  const records=(partial || last?.partial) && last?.scope===context.scope ? last.records : new Map();
  for (const item of inventory) {
    if (!item.confirm && item.id && item.name)
      records.set(JSON.stringify([item.scope,item.operation,item.id]),item);
  }
  session.catalog.set(pageId,{...context,records,inventory,partial,proofs,total,notices,route,documentId:view.documentId});
}
const identityOf=({scope,operation,id,name,destination,receiver,attachments})=>
  JSON.stringify([scope,operation,id,name,destination,receiver,attachments]);
function matchItem(item,subject) {
  if (!item || !subject) return false;
  const actual=subject.operation==='confirm' && subject.confirm ? {...subject,operation:item.operation} : subject;
  return identityOf(item)===identityOf(actual);
}
function progress(grant) {
  if (!grant) return;
  const info=counts(grant);
  if (!info.remaining) withdraw(grant);
  else if (grant.show) postReview(grant,'reviewProgress',info);
  return info;
}
function observedGrant(session,pageId,subject) {
  if (!subject) return null;
  return [...grants.values()].find(g=>g.session===session && g.pageId===pageId &&
    matchItem(g.items.get(subject.id),subject));
}

// Persist only opaque, installation-local receipts for possibly sent input.
// A new session can prove an effect from fresh observations but can never
// inherit an unconsumed grant, even when its display name is identical.
async function operationKey(pageId,subject) {
  const raw=new TextEncoder().encode(JSON.stringify([await secret(),identityOf(subject)]));
  const digest=await crypto.subtle.digest('SHA-256',raw);
  return 'action-'+[...new Uint8Array(digest)].map(b=>b.toString(16).padStart(2,'0')).join('');
}
async function reserve(call,grant,subject) {
  const identity=identityOf(subject);
  if (reserving.has(identity)) throw fail('item_busy','Another tab is verifying this item. Nothing sent.');
  reserving.add(identity);
  try {
    const key=await operationKey(grant.pageId,subject);
    const prior=(await chrome.storage.local.get(key))[key];
    current(call);
    if (!grants.has(grant.id)) throw fail('permission_revoked');
    const previous=grant.pending;
    const confirm=subject.confirm && previous?.key===key && previous.confirm &&
      prior==='confirm' && uncertain.get(key)===grant;
    if ((prior || uncertain.has(key)) && !confirm)
      throw fail('uncertain_input','An earlier action may have been sent. Verify its effect. Never repeat it.');
    const before=call.session.catalog.get(grant.pageId);
    const token={key,subject,uncertain:true,before:previous?.before||before};
    if (effect(before,subject) || subject.proof)
      throw fail('already_complete','A matching receipt already exists. Verify it without replay.');
    await chrome.storage.local.set({[key]:'pending'});
    grant.pending=token;
    uncertain.set(key,grant);
    return {grant,token,previous};
  } finally {
    reserving.delete(identity);
  }
}
async function releaseUnsent({grant,token,previous}) {
  if (grant.pending!==token || uncertain.get(token.key)!==grant) return;
  if (previous) await chrome.storage.local.set({[token.key]:'confirm'});
  else await chrome.storage.local.remove(token.key);
  grant.pending=previous;
  if (!previous) uncertain.delete(token.key);
}
// A filtered, collapsed or virtualized row is not a deletion receipt.
// Only a positive identity-bound receipt or an explicit count decrement
// with an otherwise unchanged complete collection can prove removal.
function effect(view,item,before) {
  if (!view || view.scope!==item.scope) return false;
  const row=view.inventory.find(i=>!i.confirm && matchItem(i,item));
  if (item.operation==='export' || item.operation==='send') return row?.proof===true;
  if (item.operation==='delete' && (row || view.inventory.some(i=>i.id===item.id || i.name===item.name))) return false;
  if (view.proofs.some(proof=>proof.scope===item.scope && proof.operation===item.operation &&
      proof.id===item.id && proof.name===item.name &&
      (item.operation==='delete' || proof.destination===item.destination))) return true;
  if (!before || !item.name) return false;
  const messages=view.notices.filter(n=>!before.notices.includes(n));
  const exact=name=>messages.includes(name.toLowerCase());
  const labels=[item.name,'"'+item.name+'"','“'+item.name+'”'];
  if (item.operation==='archive') return labels.some(name=>
    exact(name+' archived to '+item.destination) || exact('Moved '+name+' to '+item.destination) ||
    exact(name+' was moved to '+item.destination));
  if (item.operation!=='delete') return false;
  if (labels.some(name=>['removed','deleted'].some(verb=>
    exact(verb+' '+name) || exact(name+' '+verb) || exact(name+' was '+verb) ||
    exact(name+' has been '+verb) || exact('Successfully '+verb+' '+name)))) return true;
  // For a generic success message the item must be the only difference
  // between two complete reads of this exact document and collection.
  if (before.partial || view.partial || before.documentId!==view.documentId || before.route!==view.route) return false;
  const entries=catalog=>catalog.inventory.filter(i=>i.operation==='delete' && !i.confirm && i.scope===item.scope);
  const old=entries(before),now=entries(view);
  const count=Number.isSafeInteger(before.total) && view.total===before.total-1 &&
    old.length===before.total && now.length===view.total;
  const acknowledged=messages.some(n=>/^(?:successfully )?(?:(?:item|skill|entry) )?(?:deleted|removed)(?: successfully)?$/.test(n));
  return (count || acknowledged && now.length>0) && old.length===now.length+1 &&
    old.some(i=>matchItem(item,i)) && old.filter(i=>i.id!==item.id).every(i=>now.some(j=>matchItem(i,j)));
}
async function reconcile(call,pageId) {
  const view=call.session.catalog.get(pageId);
  if (!view) return;
  for (const [key,g] of uncertain) {
    if (g.pageId!==pageId || !g.pending || g.pending.key!==key) continue;
    const {subject}=g.pending;
    if (view.scope!==subject.scope) continue;
    const row=view.inventory.find(i=>!i.confirm && matchItem(i,subject));
    const confirm=view.inventory.find(i=>i.confirm && matchItem(i,subject));
    if (confirm && !subject.confirm && row && g.session===call.session && grants.has(g.id)) {
      g.pending.confirm=true;
      g.pending.uncertain=false;
      await chrome.storage.local.set({[key]:'confirm'});
    } else if (!confirm && effect(view,subject,g.pending.before)) {
      g.items.delete(subject.id);
      g.completed++;
      g.pending=null;
      uncertain.delete(key);
      await chrome.storage.local.remove(key);
    }
    if (g.session===call.session && grants.has(g.id)) call.taskProgress=progress(g);
  }
}
function preflight(total,missing,reason) {
  return {ok:false,preflight:true,dispatched:false,reason,progress:{completed:0,missing,remaining:total-missing,uncertain:0},
    next:'Observe unresolved pages and supply exact remaining item names. Recheck the target before dispatch.'};
}
function resolveTask(task,subject,view) {
  if (!task || !Array.isArray(task.items) || !task.items.length || task.items.length>200 ||
      task.items.some(n=>typeof n!=='string' || !n.trim() || n.length>300) ||
      new Set(task.items).size!==task.items.length)
    return preflight(0,0,'exact_items_required');
  const total=task.items.length;
  if (!view || !subject?.id || !subject.profile || subject.confirm || !subject.collection ||
      subject.scope!==view.scope || task.operation!==subject.operation ||
      task.collection && task.collection!==subject.collection ||
      task.destination && task.destination!==subject.destination)
    return preflight(total,0,'scope_changed');
  if (subject.operation==='send') {
    if (!task.destination || !subject.destination || subject.attachments.length!==total ||
        new Set(subject.attachments).size!==total || !task.items.every(n=>subject.attachments.includes(n)))
      return preflight(total,0,'recipient_or_attachments_changed');
    return {items:new Map([[subject.id,subject]]),names:subject.attachments,missing:0};
  }
  if (!task.items.includes(subject.name) || subject.operation==='archive' && !task.destination)
    return preflight(total,0,'wrong_item_or_destination');
  const items=new Map();
  let missing=0;
  for (const name of task.items) {
    const matches=[...view.records.values()].filter(i=>i.operation===subject.operation && i.scope===subject.scope && i.name===name);
    if (!matches.length) {
      if (view.partial) return preflight(total,missing,'more_observations_required');
      missing++;
      continue;
    }
    const [item]=matches;
    if (matches.length!==1 || items.has(item.id) || item.destination!==subject.destination || item.receiver!==subject.receiver ||
        view.inventory.filter(i=>!i.confirm && i.id===item.id && i.operation===item.operation).length>1)
      return preflight(total,missing,'ambiguous_item_or_destination');
    if (item.proof) missing++;
    else items.set(item.id,item);
  }
  if (!matchItem(items.get(subject.id),subject)) return preflight(total,missing,'unresolved_target');
  return {items,names:[...items.values()].map(i=>i.name),missing};
}
// A standalone dialog needs its own fresh decision. Never borrow a named-task approval.
async function standalone(call,pageId,result,task) {
  const {session}=call, d=session.dialog, subject=result.subject;
  session.dialog=null;
  const tab=await target(pageId,call);
  const seen=session.snapshots.get(pageId);
  const conflict=[...grants.values(),...uncertain.values()].some(g=>g.pageId===pageId&&g.pending);
  if(task||conflict||!d||result.openingToken!==d.token||d.pageId!==pageId||d.uid!==call.uid||Date.now()>d.until||
     tab.url!==d.url||tab.windowId!==d.windowId||seen?.documentId!==d.documentId||
     !subject.name||!subject.dialogId||subject.dialogId!==d.proof)
    throw fail('target_changed','No matching observed confirmation. Nothing sent. Check the originating action and dialog.');
  const item={...subject,id:d.action,operation:'standalone',scope:JSON.stringify([d.url,subject.scope,subject.profile,subject.collection,JSON.parse(d.proof)[1]])};
  const key=await operationKey(pageId,item);
  if((await chrome.storage.local.get(key))[key])throw fail('uncertain_input','Prior confirmation requires verification. Never repeat.');
  current(call);
  if(session.mode!=='autopilot')await approve({session,port,id:approvalId(),pageId,show:true,signature:result.review,
    details:{client:call.client,color:ink(session),origin:result.origin,destination:subject.destination,
      kind:'commitment',action:d.action+' / '+result.action,operation:'',profile:subject.profile,
      collection:subject.collection,item:subject.name,items:[],completed:0,remaining:1}});
  current(call);
  call.single={key,d};
}
async function consumeConfirmation(call,pageId){
  const {key,d}=call.single;
  if(reserving.has(key))throw fail('item_busy');
  reserving.add(key);
  try{
    if((await chrome.storage.local.get(key))[key])throw fail('uncertain_input');
    const tab=await target(pageId,call);
    current(call);
    if(tab.windowId!==d.windowId||tab.url!==d.url||Date.now()>d.until||
       call.session.snapshots.get(pageId)?.documentId!==d.documentId)throw fail('target_changed');
    await chrome.storage.local.set({[key]:'pending'});
  }finally{reserving.delete(key)}
}
async function authorize(call,pageId,result,task) {
  current(call);
  const {session}=call;
  let {subject}=result;
  const view=session.catalog.get(pageId);
  const existing=observedGrant(session,pageId,subject);
  if (subject?.operation==='confirm') {
    if (!existing?.pending?.confirm) return standalone(call,pageId,result,task);
    subject={...subject,operation:existing.pending.subject.operation};
  }
  const related=[...grants.values()].filter(g=>g.session===session && g.pageId===pageId);
  if (subject?.id && subject.profile && subject.collection) {
    // A bare follow-up or a second client must not bypass a pending receipt.
    // Check before showing a review, including after a worker restart.
    const key=await operationKey(pageId,subject);
    const receipt=(await chrome.storage.local.get(key))[key];
    current(call);
    if (receipt && !(subject.confirm && existing?.pending?.key===key && existing.pending.confirm && receipt==='confirm'))
      throw fail('uncertain_input','An earlier action is unresolved. Verify the result without repeating it.');
    // The first bare click cannot tell us which rows the owner asked for.
    // Resolve the full task before opening a review, even for a single agent.
    if (!task && !related.length && !subject.confirm && subject.name &&
        ['delete','archive','export'].includes(subject.operation) &&
        (view?.partial || view?.inventory.some(i=>!i.confirm && i.scope===subject.scope &&
          i.operation===subject.operation && i.id && i.id!==subject.id))) {
      return {...preflight(0,0,'exact_items_required'),
        next:'No input sent. Use the same click uid with task.operation = '+subject.operation+
          ' and task.items = the exact names requested for this task, even for one item.'+
          (subject.destination?' Include the exact requested task.destination.':'')+
          ' Never add other visible names. Review progress before continuing.'};
    }
    if (!task && !related.length && !subject.confirm && subject.operation==='delete' && subject.name)
      task={operation:'delete',items:[subject.name]};
  }
  if (subject?.confirm && !existing && [...uncertain.values()].some(g=>g.pageId===pageId && g.pending))
    throw fail('target_changed','The confirmation does not match an active grant. Nothing sent.');
  let grant=existing, plan;
  if (subject && (task || existing || related.length)) {
    const seen=view?.inventory.find(i=>i.uid===call.uid);
    if (!matchItem(subject,seen) || seen.confirm!==subject.confirm) throw fail('target_changed');
    if (subject.confirm && (!grant?.pending?.confirm || grant.pending.subject.id!==subject.id))
      throw fail('target_changed','Confirmation does not match the reserved item. Nothing sent.');
    if (grant?.pending && !subject.confirm) throw fail('uncertain_input','Reconcile the previous action before continuing. Never repeat it.');
    if (!grant && !task && related.length)
      throw fail('scope_changed','This item is outside the reviewed set. Observe and propose the changed scope. Nothing sent.');
    if (task?.preflight && subject.confirm) return preflight(0,0,'confirmation_required');
    if (task && !subject.confirm) {
      plan=resolveTask(task,subject,view);
      if (plan.preflight) return plan;
      if (task.preflight===true) return {...preflight(task.items.length,plan.missing,'ready'),ok:true};
      if (!existing) {
        for (const [id,item] of plan.items) if (observedGrant(session,pageId,item)) plan.items.delete(id);
        if (subject.operation!=='send') plan.names=[...plan.items.values()].map(i=>i.name);
      }
    }
  } else if (task) return preflight(task.items?.length||0,0,'unresolved_target');
  if (!grant) {
    const details={client:call.client,color:ink(session),origin:result.origin,
      destination:subject?.destination || result.destination,kind:result.approval,operation:subject?.operation||'',
      action:result.action,profile:subject?.profile||'',collection:subject?.collection||'',
      item:subject?.name||'',items:plan?.names||[],completed:0,remaining:plan?.items.size||1};
    if (subject?.receiver && subject.receiver!==result.origin && subject.receiver!==details.destination)
      details.destination+=' · '+subject.receiver;
    const auto=session.mode==='autopilot';
    grant={session,port:port,id:approvalId(),pageId,details,show:!auto,signature:result.review,
      items:plan?.items,first:subject,missing:plan?.missing||0,completed:0};
    if (!auto) await approve(grant);
    else if (grant.items) grants.set(grant.id,grant);
    current(call);
  }
  if (grant.items) {
    call.grant=grant;
    if (!grants.has(grant.id)) throw fail('permission_revoked');
    call.subject=subject;
  }
}

// ---- Owner surfaces ----

chrome.runtime.onMessage.addListener((msg, sender, respond) => {
  if (sender.id !== chrome.runtime.id) return;
  const url = sender.url || '';
  const fromPopup = url === POPUP && (!sender.frameId || sender.frameId === 0);
  const fromPage = !!sender.tab && /^https?:/.test(url);
  switch (msg?.type) {
    case 'stop':
      if (!fromPopup && !fromPage) return;
      stop(fromPopup ? 'popup' : msg.via === 'esc' ? 'esc' : 'page').then(() => respond({ ok: true }));
      return true;
    case 'resume':
      if (fromPopup && !link.managed && link.connected && link.paired === 'this') {
        chrome.storage.local.remove('stopRequested').then(() => {
          port?.postMessage({ op: 'resume', via: 'popup' });
          respond({ ok: true });
        });
        return true;
      }
      return;
    case 'pair':
      if (!fromPopup || !port) return;
      secret().then((s) => { port?.postMessage({ op: 'pair', secret: s }); respond({ ok: true }); });
      return true;
    case 'noticeFont':
      if (!fromPage) return;
      // Serve only the bundled typeface, once per document. No web-accessible URLs.
      fetch(chrome.runtime.getURL('inter.woff2')).then(r => r.arrayBuffer())
        .then(bytes => {
          let data = '';
          for (let i = 0; i < bytes.byteLength; i += 8192)
            data += String.fromCharCode(...new Uint8Array(bytes, i, Math.min(8192, bytes.byteLength - i)));
          respond(btoa(data));
        }).catch(() => respond(null));
      return true;
    case 'status':
      if (!fromPopup) return;
      connect().then(() => respond({ ...link, active: activity(true), reviews:reviewList(), version: VERSION }));
      return true;
    case 'focusTab':
      if (!fromPopup || !Number.isSafeInteger(msg.pageId)) return;
      chrome.tabs.update(msg.pageId, { active: true })
        .then(tab => chrome.windows.update(tab.windowId, { focused: true }))
        .catch(() => {});
      respond({ ok: true });
      return true;
    case 'setColor':
    case 'resetColor': {
      if (!fromPopup) return;
      const client = typeof msg.client === 'string' ? msg.client : '';
      const action = msg.type === 'setColor' ? 'set' : 'reset';
      if (!client || client.length > 80 || (action === 'set' && !GROUP_COLORS.includes(msg.color))) {
        respond({ ok: false, code: 'bad_color' });
        return true;
      }
      (async () => {
        const session=peers.get(msg.peer);
        const agent=session?.client===client ? session.preference : null;
        if (!agent) return respond({ok:false,code:'unavailable'});
        const payload = { action, agent };
        if (action === 'set') payload.color = msg.color;
        const reply = await hostColor(payload);
        if (!reply?.ok || !GROUP_COLORS.includes(reply.color)) {
          respond({ ok: false, code: reply?.code || 'unavailable' });
          return;
        }
        for (const peer of peers.values()) if (peer.preference===agent) delete peer.colorHex;
        colors.set(colorKey(agent), { color: reply.color, custom: reply.custom === true });
        await recolorGroups();
        badge();
        respond({ ok: true, color: reply.color, custom: reply.custom === true });
      })();
      return true;
    }
    case 'ownerMode': {
      if (!fromPopup || link.paired !== 'this' || !port || !['default','integration','session'].includes(msg.scope)) return;
      if (!MODES.includes(msg.mode) && !(msg.scope !== 'default' && msg.mode === 'inherit')) return;
      const target = msg.scope === 'default' ? null : peers.get(msg.peer);
      if (msg.scope !== 'default' && (!target || msg.modeKey !== target.modeKey)) return;
      port.postMessage({op:'ownerMode',mode:msg.mode,scope:msg.scope,peer:target?.peer});
      respond({ok:true});
      return;
    }
    case 'decide': {
      if (!fromPopup || !Array.isArray(msg.ids) || !['once','all','deny','revoke'].includes(msg.decision)) return;
      if (msg.ids.length !== 1 && msg.decision !== 'once') return;
      for (const id of msg.ids) {
        if (msg.decision === 'revoke') revokeReview(id);
        else settleApproval(id,msg.decision);
      }
      respond({ok:true});
      return;
    }
  }
});

chrome.runtime.onStartup.addListener(connect);
chrome.runtime.onInstalled.addListener(connect);
chrome.alarms.create('connect', { periodInMinutes: 0.5 });
chrome.alarms.onAlarm.addListener((alarm) => { if (alarm.name === 'connect') connect(); });
connect();

// ---- Runs inside the page's isolated world. Must be self-contained. ----

function pageAction(a) {
  if(a.approvedOrigin && a.approvedOrigin!==location.origin)return {originChanged:true};
  const S = globalThis.__keebzy || (globalThis.__keebzy = {
    doc: Math.random().toString(36).slice(2, 8), n: 0, ids: new Map(), uids: new WeakMap(), host: null, timer: 0,
  });
  const viewport=()=>({width:innerWidth,height:innerHeight,scale:devicePixelRatio,
    zoom:visualViewport?.scale,left:visualViewport?.offsetLeft,top:visualViewport?.offsetTop,
    scrollX,scrollY,focused:document.hasFocus(),visibility:document.visibilityState});
  if (a.kind==='capture') return {ok:true,viewport:viewport()};
  const clean = (s) => String(s ?? '').replace(/\s+/g, ' ').trim().slice(0, 300);
  const autocomplete = el => el.getAttribute('autocomplete') || '';
  const field = el => el.matches('input,textarea,select,[role=textbox],[role=combobox]') || el.isContentEditable;
  const view = (node) => (node && node.ownerDocument && node.ownerDocument.defaultView) || window;
  // Collect text without falling back to the contents of nested editors or
  // option lists. A value can otherwise leak through a label or page text.
  const safeText = (root, limit=300, option=false) => {
    // A ShadowRoot has neither closest() nor innerText. Check its host chain
    // for enclosing editors and walk only the fragment's filtered children.
    const shadow=root?.nodeType===Node.DOCUMENT_FRAGMENT_NODE;
    const anchor=shadow?root.host:root;
    if (!anchor || anchor.closest('textarea,select,[contenteditable],[role=textbox]')) return '';
    const combo=anchor.closest('[role=combobox]');
    if(combo&&(!option||!anchor.matches('[role=option]')||!anchor.closest('[role=listbox]')||hidden(combo)))return '';
    if(shadow){
      for(let host=anchor.getRootNode().host;host;host=host.getRootNode().host)
        if(host.closest('textarea,select,[contenteditable],[role=textbox],[role=combobox]'))return '';
    }else if (!root.querySelector('textarea,select,[contenteditable],[role=textbox],[role=combobox]')) return root.innerText || '';
    const owner = root.ownerDocument || root;
    const walker = owner.createTreeWalker(root, NodeFilter.SHOW_ELEMENT | NodeFilter.SHOW_TEXT, {
      acceptNode(node) {
        if (node.nodeType === Node.TEXT_NODE) return NodeFilter.FILTER_ACCEPT;
        if (field(node) || node.matches('script,style,template,noscript,[hidden],[inert],[aria-hidden=true]') ||
            view(node).getComputedStyle(node).display === 'none') return NodeFilter.FILTER_REJECT;
        return NodeFilter.FILTER_ACCEPT;
      }
    });
    let value = '', node, boundary=false, previous;
    const blockOf=el=>{
      while(el&&el!==root&&/^(inline|contents)/.test(view(el).getComputedStyle(el).display))el=el.parentElement;
      return el;
    };
    while (value.length <= limit && (node = walker.nextNode())) {
      if(node.nodeType===Node.ELEMENT_NODE){
        if(node.tagName==='BR')boundary=true;
        continue;
      }
      const parent = node.parentElement || anchor;
      if (view(parent).getComputedStyle(parent).visibility === 'visible') {
        const part = node.textContent.replace(/\s+/g, ' ').trim();
        if (part) {
          const block=blockOf(parent);
          value += (value ? (boundary||previous!==block?'\n':' ') : '') + part.slice(0, limit + 1);
          boundary=false;previous=block;
        }
      }
    }
    return value;
  };
  // Never use typed text as a field's name.
  // Snapshot analysis is synchronous. Share a computed label only within
  // that read, never across observations, focus changes or input.
  const labels = a.kind==='snapshot' ? new Map() : null;
  function label(el) {
    if (!labels) return readLabel(el);
    if (!labels.has(el)) labels.set(el,readLabel(el));
    return labels.get(el);
  }
  const readLabel = (el) => {
    const scope = el.getRootNode ? el.getRootNode() : null;
    const byId = (id) => (scope && scope.getElementById ? scope.getElementById(id) : el.ownerDocument.getElementById(id));
    const ids = el.getAttribute('aria-labelledby');
    if (ids) {
      const text = clean(ids.split(/\s+/).map((id) => safeText(byId(id))).join(' '));
      if (text) return text;
    }
    const named = clean(el.getAttribute('aria-label')) || clean(safeText(el.labels?.[0]));
    if (named) return named;
    if (el instanceof view(el).HTMLInputElement && ['submit', 'reset', 'button'].includes(el.type) && el.value) return clean(el.value);
    if (!field(el)) {
      const text = clean(safeText(el,300,true));
      if (text) return text;
    }
    return clean(el.placeholder || el.title || el.alt || el.getAttribute('name') || el.querySelector?.('img[alt]')?.alt);
  };
  const hints = el => [el.id, el.getAttribute('name'), el.placeholder, el.title, label(el)]
    .join(' ').replace(/([a-z])([A-Z])/g, '$1 $2').replace(/[_-]+/g, ' ').toLowerCase();
  const payment = el => /(?:^|\s)cc-/i.test(autocomplete(el)) ||
    (field(el) && /\b(?:card ?(?:number|no|expiry|expiration)|cc ?(?:num(?:ber)?|exp|csc)|cvv2?|cvc2?|credit card|debit card|iban|routing number|bank account|name on card|cardholder)\b/.test(hints(el))) ||
    (field(el) && /\b(?:expir(?:y|ation) date|security code)\b/.test(hints(el)) && /\b(?:card|cc|payment|billing|checkout)\b/.test(hints(el)));
  const secret = el => el.type === 'password' ||
    /(?:^|\s)(?:one-time-code|current-password|new-password)(?:\s|$)/i.test(autocomplete(el)) ||
    (field(el) && /\b(?:pass ?(?:word|code|phrase)|otp|two factor code|one time (?:code|pin)|(?:verification|authentication|login|2fa|mfa|sms|security|backup|recovery) code|api ?key|access token|secret key|recovery phrase|seed phrase|private key|security answer|security question|social security|ssn|pin)\b/.test(hints(el)));
  const hidden = el => secret(el) || payment(el);
  // Extract reviewable identities independently of the caller. Never use
  // array position, a generic button caption or an agent-provided selector.
  const operation = button => {
    const text = label(button).normalize('NFKC');
    if (/\b(delete|remove)\b/i.test(text)) return 'delete';
    if (/\barchive\b/i.test(text)) return 'archive';
    if (/\bexport\b/i.test(text)) return 'export';
    if (/\bsend\b/i.test(text)) return 'send';
    if (button.closest(dialogSelector) && /^(yes|ok|okay|confirm|proceed|agree|accept|continue)\b/i.test(text)) return 'confirm';
    return '';
  };
  const rowSelector='[data-item-id],[data-urn],[data-id],li,tr,article,[role=row],[role=listitem]';
  const dialogSelector='dialog[open],[role=dialog],[role=alertdialog]';
  const buttons='button,[role=button],input[type=button],input[type=submit]';
  const named=node=>node && visible(node) ? clean(safeText(node)) : '';
  const contextFor=node=>{
    const owner=node.closest('[data-profile],[data-account]') || document.querySelector('[data-profile],[data-account]');
    const group=node.closest('[data-collection]') || document.querySelector('[data-collection]');
    const profile=clean(owner?.dataset.profile || owner?.dataset.account || named(document.querySelector('main h1,h1')));
    const collection=clean(group?.dataset.collection || node.closest('table,ul,ol,[role=list]')?.getAttribute('aria-label') ||
      named(document.querySelector('main h2,h2,caption')));
    const route=location.pathname.match(/^\/in\/[^/]+\//)?.[0] || location.pathname;
    const name=collection.replace(/\s+\(\d+\)$/,'');
    return {profile,collection:name,scope:JSON.stringify([location.origin,route,profile,name])};
  };
  function subjectFor(button) {
    const op=operation(button);
    if (!op || button.ownerDocument!==document) return null;
    const dialog=button.closest(dialogSelector);
    const row=dialog || (op==='send' ? button.closest('form,[data-item-id]') : button.closest(rowSelector));
    const root=row||button;
    const ctx=contextFor(root);
    const link=row?.querySelector('a[href]:not([role=button])');
    const id=clean(row?.dataset.itemId || row?.dataset.urn || row?.dataset.id || row?.id || link?.href);
    const heading=row?.querySelector('[data-item-name],[role=heading],h1,h2,h3,h4,th,td,strong');
    const name=named(heading) || clean(row?.getAttribute('aria-label')) || named(link) ||
      (row && !dialog ? clean([...row.childNodes].filter(n=>n.nodeType===3).map(n=>n.textContent).join(' ')) : '');
    const href=button.href || (button.hasAttribute('formaction') ? button.formAction : button.form?.action);
    const receiver=href ? new URL(href,location.href).origin : location.origin;
    let destination=clean(button.dataset.destination || row?.dataset.destination || row?.closest('[data-destination]')?.dataset.destination || receiver);
    const attachments=[];
    if (op==='send') {
      const targets=[...(row||document).querySelectorAll('[data-recipient],input[type=email],input[name=to],input[name=cc],input[name=bcc]')];
      destination=targets.map(el=>clean(el.value || named(el))).filter(Boolean).join(', ');
      for (const el of (row||document).querySelectorAll('[data-attachment]')) {
        if (named(el)) attachments.push(named(el));
      }
    }
    let dialogId;
    if(op==='confirm'&&dialog&&name&&[...document.querySelectorAll(dialogSelector)].filter(visible).length===1&&
      [...dialog.querySelectorAll(buttons)].filter(b=>visible(b)&&operation(b)==='confirm').length===1&&
      !dialog.querySelector('input,select,textarea,[contenteditable],[role=textbox]')){
      const summary=safeText(dialog,2001);
      if(summary&&summary.length<=2000)dialogId=JSON.stringify([issued(dialog),summary,document.title,location.href,ctx,receiver,destination]);
    }
    return {...ctx,operation:op,id,name,destination,receiver,attachments,confirm:!!dialog,...(dialogId?{dialogId}:{}),
      proof:row?.dataset.exported==='true' && op==='export' || row?.dataset.sent==='true' && op==='send'};
  }
  const review = (el, kind) => {
    const subject=kind==='commitment'?subjectFor(el):null;
    const identity = JSON.stringify([location.href, subject, kind, el.localName, el.type, label(el), el.form?.action, el.formAction, el.href, el.target, el.form?.method, el.formMethod, el.formTarget]);
    if (!a.approved) {
      // Show the receiving origin separately for cross-site links and forms.
      // Keep paths, queries and field contents out of the review.
      const href = el.href || (el.hasAttribute('formaction') ? el.formAction : el.form?.action);
      const destination = href ? new URL(href, location.href).origin : location.origin;
      const opener=kind==='commitment'&&el.ownerDocument===document&&!subject&&!el.closest(dialogSelector)&&
        ![...document.querySelectorAll(dialogSelector)].some(visible)&&
        /\b(publish|submit|install|authorize|approve|subscribe)\b/i.test(label(el)) ? label(el) : undefined;
      return { approval:kind, action:label(el), opener,openingToken:S.opening,subject, review:identity, origin:location.origin, destination };
    }
    if (a.approved !== identity) return { error: 'target_changed', message: 'The reviewed control changed. Observe again.' };
  };
  const role = (el) => {
    const explicit = el.getAttribute('role');
    if (explicit) return explicit;
    if(el.localName==='canvas')return 'canvas';
    if (el.localName === 'a') return 'link';
    if(el.hasAttribute('aria-haspopup')&&!el.matches('button,input,select'))return 'popup';
    if (el.localName === 'button' || el.localName === 'summary') return 'button';
    if (el.localName === 'select') return 'combobox';
    if (el.localName === 'input') {
      return { checkbox: 'checkbox', radio: 'radio', submit: 'button', button: 'button', reset: 'button', image: 'button', search: 'searchbox', range: 'slider' }[el.type] || 'textbox';
    }
    return 'textbox';
  };
  const visible = (el) => el.isConnected && el.getClientRects().length > 0 &&
    !el.closest('[hidden],[inert],[aria-hidden=true]') && view(el).getComputedStyle(el).visibility === 'visible' && view(el).getComputedStyle(el).display !== 'none';

  const disabled = el=>!!el.closest('[aria-disabled=true],[inert]')||el.matches(':disabled');
  const keyOf = el => JSON.stringify([el.getAttribute('role'),role(el),label(el),el.getAttribute('aria-controls'), el.form?.action, el.getAttribute('href'),el.closest('[role=listbox]')?.id,hidden(el),el.ownerDocument.URL]);
  const deep = ()=>{let n=document.activeElement,prev;
    while(n&&prev!==n){prev=n;n=n.shadowRoot?.activeElement||n.contentDocument?.activeElement||n}return n};
  const issued = el => {let uid=S.uids.get(el);if(!uid){uid=S.doc+'-'+ ++S.n;S.ids.set(uid,new WeakRef(el));S.uids.set(el,uid)}return uid};
  const witnesses=S.witnesses??=new WeakMap();
  // The same node may be reused for a different record or action. Bind the
  // activation and its containing elements without exporting any page data.
  const parentOf=Object.getOwnPropertyDescriptor(Node.prototype,'parentNode').get;
  function clickIdentity(el) {
    const nodes=[];
    const row=el.closest(rowSelector);
    // Named form controls can shadow DOM properties such as parentNode.
    for(let n=el;n;n=parentOf.call(n) || (n.nodeType===11?n.host:n.defaultView?.frameElement))
      nodes.push(n);
    const key=JSON.stringify([el.type,el.href,el.target,el.formAction,el.formMethod,el.formTarget,
      el.form?.method,el.form?.target,el.checked,el.selected,el.getAttribute('aria-checked'),
      el.getAttribute('aria-pressed'),el.getAttribute('aria-selected'),el.getAttribute('aria-expanded'),
      row?.id,row?.dataset.itemId,row?.dataset.id,row?.dataset.urn,row?.getAttribute('aria-rowindex')]);
    return {nodes,key,form:el.form,id:keyOf(el)};
  }
  function matchesClick(seen,el,target=clickIdentity(el)) {
    return seen && seen.id===target.id && seen.form===target.form && seen.key===target.key &&
      seen.nodes.length===target.nodes.length && seen.nodes.every((node,i)=>node===target.nodes[i]);
  }
  const sameClick=(seen,el)=>seen && seen.revision===a.revision && matchesClick(seen,el);
  // display:contents hosts have no box of their own, even when their
  // shadow children render. Check visibility at the nearest box instead.
  const renderedHost = node => {
    while(node && view(node).getComputedStyle(node).display==='contents'){
      if(node.matches('[hidden],[inert],[aria-hidden=true]'))return false;
      node=node.parentElement||node.getRootNode().host;
    }
    return node&&visible(node);
  };
  const visibleThrough = el=>{
    if(!visible(el)||disabled(el))return false;
    for(;;){
      const host=el.getRootNode().host;
      el=host||el.ownerDocument.defaultView?.frameElement;
      if(!el)return true;
      if(disabled(el)||!(host?renderedHost(el):visible(el)))return false;
    }
  };
  const find = (uid) => {
    const el = S.ids.get(uid)?.deref();
    return el?.isConnected ? el : null;
  };
  const stale = { beforeInput:true,error: 'stale_uid', message: 'That control is gone or the page changed. Take a new snapshot.' };
  const stopNow = (via) => chrome.runtime.sendMessage({ type: 'stop', via }).catch(() => {});

  function clearMark() {
    S.host?.shadowRoot?.querySelector('svg.pointer')?.style.setProperty('display','none');
    S.host?.shadowRoot?.querySelector('.agent-tag')?.style.setProperty('display','none');
    S.target = null;
  }
  // Translate viewport coordinates inside same-origin frames to the top viewport.
  const frameOffset = (doc) => {
    let x = 0, y = 0;
    try {
      let win = doc.defaultView;
      while (win && win !== window.top) {
        const frame = win.frameElement;
        if (!frame) break;
        const r = frame.getBoundingClientRect();
        x += r.left; y += r.top;
        win = win.parent;
      }
    } catch {}
    return { x, y };
  };
  // Reading a page needs the Escape listener, but only a visible pointer
  // needs the bundled font. Avoid decoding a font for every background tab.
  function pointerFont(){
    if(S.requestedFont || document.hidden)return;
    S.requestedFont=true;
    chrome.runtime.sendMessage({type:'noticeFont'}).then(async encoded => {
      if (!encoded) return;
      const bytes = Uint8Array.from(atob(encoded), c => c.charCodeAt(0));
      const face = new FontFace('Keebzy Inter', bytes, {weight:'100 900'});
      document.fonts.add(await face.load());
    }).catch(() => {});
  }
  const pointAt = (uid) => {
    const root = S.host?.shadowRoot;
    if (!root) return null;
    const pointer = root.querySelector('svg.pointer');
    if (!pointer) return null;
    const el = find(uid);
    S.target=uid;
    const r = el?.getBoundingClientRect();
    const offset = el ? frameOffset(el.ownerDocument) : { x: 0, y: 0 };
    const left = (r?.left ?? 0) + offset.x, top = (r?.top ?? 0) + offset.y;
    if (r && visible(el) && top+r.height>0 && top<innerHeight && left+r.width>0 && left<innerWidth) {
      const x = Math.max(0, Math.min(innerWidth - 25, left + r.width / 2));
      const y = Math.max(0, Math.min(innerHeight - 28, top + r.height / 2));
      const tag = root.querySelector('.agent-tag');
      if (tag) {
        pointerFont();
        tag.style.display = 'block';
        const width = tag.offsetWidth;
        tag.style.left = Math.max(4, x + width + 21 > innerWidth ? x - width - 5 : x + 16) + 'px';
        tag.style.top = Math.max(4, y + 50 > innerHeight ? y - 28 : y + 21) + 'px';
      }
      pointer.style.display = 'block';
      pointer.style.transform = 'translate(' + x + 'px,' + y + 'px)';
      return { x, y };
    }
    pointer.style.display = 'none';
    root.querySelector('.agent-tag')?.style.setProperty('display','none');
    return null;
  };
  const ripple = (pt) => {
    const root = S.host?.shadowRoot;
    if (!root || !pt) return;
    const d = document.createElement('div');
    d.className = 'ripple';
    d.style.left = Math.max(0, Math.min(innerWidth, pt.x)) + 'px';
    d.style.top = Math.max(0, Math.min(innerHeight, pt.y)) + 'px';
    root.append(d);
    setTimeout(() => d.remove(), 520);
  };
  if (a.kind === 'dismiss') {
    if (S.token === a.token) {
      clearMark();
      S.host?.hidePopover?.();
      S.token=null;
    }
    return {ok:true};
  }
  if (a.kind === 'notice') {
    if (S.agent !== (a.actor||a.label)) clearMark();
    S.agent=a.actor||a.label;
    S.token=a.token;
    S.run=pageAction;
    if (!S.host) {
      // A zero-area manual popover joins the tab's top layer without closing
      // an automatic popover, taking focus, or intercepting pointer events.
      const host=document.createElement('keebzy-cursor');
      host.popover='manual';
      host.inert=true;
      host.setAttribute('aria-hidden','true');
      host.style.cssText='all:initial!important;position:fixed!important;inset:0 auto auto 0!important;width:0!important;height:0!important;margin:0!important;padding:0!important;border:none!important;overflow:visible!important;pointer-events:none!important;background:transparent!important;';
      const root=host.attachShadow({mode:'open'});
      const style = document.createElement('style');
      style.textContent = `
        :host::backdrop { background:transparent!important; pointer-events:none!important; }
        * { pointer-events:none!important; }
        svg.pointer { position:fixed; left:0; top:0; overflow:visible; display:none;
          filter:drop-shadow(0 1px 2px #0006) drop-shadow(0 0 6px color-mix(in srgb,var(--ink) 75%,transparent)); }
        .agent-tag { position:fixed; display:none; max-width:min(160px,43vw); pointer-events:none;
          padding:4px 11px; border-radius:14px; font:650 12px/1.3 "Keebzy Inter",Inter,"Segoe UI",system-ui;
          color:#090e1a; background:var(--ink); white-space:nowrap; unicode-bidi:isolate; text-overflow:ellipsis; overflow:hidden;
          box-shadow:0 2px 5px #0003,0 0 11px color-mix(in srgb,var(--ink) 38%,transparent); }
        .ripple { position:fixed; box-sizing:border-box; width:28px; height:28px; margin:-14px 0 0 -14px; border-radius:50%;
          border:2px solid var(--ink); box-shadow:0 0 9px var(--ink); pointer-events:none; }
        @media(prefers-reduced-motion:no-preference) {
          .ripple { animation:ripple .48s cubic-bezier(.2,.7,.3,1) forwards; }
          svg.pointer { transition:transform .1s ease-out; }
          .agent-tag { transition:left .1s ease-out,top .1s ease-out; }
        }
        @keyframes ripple { from { transform:scale(.35); opacity:.95 } to { transform:scale(2.1); opacity:0 } }
        @media print { :host{display:none!important} }`;
      const pointer = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
      pointer.setAttribute('class', 'pointer');
      pointer.setAttribute('viewBox', '0 0 20 22');
      pointer.setAttribute('width', '25');
      pointer.setAttribute('height', '28');
      pointer.setAttribute('aria-hidden', 'true');
      pointer.innerHTML = '<path fill="var(--ink)" stroke="white" stroke-linejoin="round" stroke-width="1.45" d="M1 1 L18.8 10.9 L10.2 12.6 L5.2 20.8 Z"/>';
      const tag=document.createElement('span');
      tag.className='agent-tag';
      root.append(style,pointer,tag);
      S.host=host;
      const redraw=()=>{
        if (!S.token || !S.target) return;
        if (document.visibilityState === 'hidden') {
          pointer.style.display=tag.style.display='none';
          return;
        }
        pointAt(S.target);
      };
      // A later dialog, nested popover or fullscreen change wins top-layer
      // order. Re-promote only our own manual popover, never touch the site's.
      const lift=()=>{
        if (!host.isConnected || !S.token) return;
        if (host.matches(':popover-open')) host.hidePopover();
        if (host.isConnected && S.token) host.showPopover();
        redraw();
      };
      S.lift=lift;
      addEventListener('beforetoggle',event=>{
        if (event.target!==host && event.newState==='open') queueMicrotask(lift);
      },true);
      const dialogs=new MutationObserver(records=>{
        if (records.some(({target})=>target.localName==='dialog' && target.open)) lift();
      });
      dialogs.observe(document,{subtree:true,attributes:true,attributeFilter:['open']});
      for (const event of ['scroll','resize','visibilitychange']) addEventListener(event,redraw,true);
      document.addEventListener('fullscreenchange',lift);
      const interrupt=event=>{if(event.isTrusted)S.interrupted=S.token};
      for(const type of ['pointerdown','keydown','input','wheel'])addEventListener(type,interrupt,true);
      addEventListener('keydown',event=>{
        if (event.isTrusted && event.key==='Escape' && S.token && !S.stopped) stopNow('esc');
      },true);
    }
    if (!S.host.isConnected) document.documentElement.append(S.host);
    S.stopped=a.state==='stopped';
    if (S.stopped) clearMark();
    S.host.style.setProperty('--ink',a.color||'#ffd25c','important');
    const tag=S.host.shadowRoot.querySelector('.agent-tag');
    const renamed=tag.textContent!==a.label;
    if (renamed) tag.textContent=a.label;
    if (!S.host.matches(':popover-open')) S.lift();
    else if (renamed && S.target && document.visibilityState!=='hidden') pointAt(S.target);
    return {ok:true};
  }

  // Decorative animation must not hold a load open or wake every wait.
  // Changes to visibility itself still count, as do changes outside the subtree.
  function decorative({target,attributeName}){
    if(target===S.host || target.localName==='keebzy-cursor')return true;
    if(attributeName==='hidden'||attributeName==='aria-hidden')return false;
    const el=target.nodeType===Node.ELEMENT_NODE?target:target.parentElement;
    return !!el?.closest('[hidden],[aria-hidden="true"]');
  }
  if (a.kind === 'wake') {
    return new Promise(resolve=>{
      const done=()=>{observer.disconnect();clearTimeout(timer);resolve({ok:true});};
      const observer=new MutationObserver(records=>{if(!records.every(decorative))done()});
      const timer=setTimeout(done,Math.min(250,a.ms));
      observer.observe(document,{subtree:true,childList:true,attributes:true,characterData:true});
    });
  }
  if(a.kind==='confirmation'){
    if(S.opening!==a.token)return {};
    const dialogs=[...document.querySelectorAll(dialogSelector)].filter(visible);
    if(!dialogs.length&&!a.shell)return {url:location.href,wait:true};
    if(dialogs.length!==1)return {};
    const shell=issued(dialogs[0]);
    if(a.shell&&a.shell!==shell)return {};
    const candidates=[...dialogs[0].querySelectorAll(buttons)].filter(b=>visible(b)&&operation(b)==='confirm');
    if(!candidates.length)return {url:location.href,wait:true,shell};
    if(candidates.length!==1)return {};
    const subject=subjectFor(candidates[0]);
    return subject?.dialogId?{url:location.href,uid:issued(candidates[0]),dialogId:subject.dialogId}:{};
  }
  if (a.kind === 'snapshot') {
    if (a.recovery) {
      if (location.href!==a.recovery.url || S.token!==a.recovery.token) return {interrupted:'target_changed'};
      if (S.interrupted===a.recovery.token) return {interrupted:'owner_input'};
    }
    if (a.noticeToken && (S.token !== a.noticeToken || !S.host?.isConnected)) return {noticeMissing:true};
    const selector = 'canvas,[role=treeitem],[role=menuitemcheckbox],[role=menuitemradio],[contenteditable=plaintext-only],[role=combobox],[role=listbox],[aria-haspopup]:not([aria-haspopup=false]),[role=searchbox],[role=textbox],a[href],button,input:not([type=hidden]),select,textarea,summary,[role=button],[role=link],[role=checkbox],[role=radio],[role=tab],[role=menuitem],[role=switch],[role=option],[contenteditable=""],[contenteditable=true]';
    // Open shadow roots and same-origin frames are visible to the page itself,
    // so include them. Cross-origin frames remain outside this isolated world.
    let incomplete=false;
    // One synchronous traversal budget across all scopes, including large sparse pages.
    let remaining=20000;
    const scopes = [document];
    for (let i = 0; i < scopes.length && scopes.length < 200; i++) {
      const scope = scopes[i];
      const walker=(scope.ownerDocument||scope).createTreeWalker(scope,NodeFilter.SHOW_ELEMENT);
      for(let node=walker.nextNode();node;node=walker.nextNode()){
        if(--remaining<0||scopes.length>=200){incomplete=true;break;}
        // A hidden host can still have descendants with nonempty DOM rects.
        // Disabled controls remain discoverable, with their disabled state.
        if (node.shadowRoot && node.localName !== 'keebzy-cursor' && renderedHost(node)) scopes.push(node.shadowRoot);
        if (node.localName === 'iframe' && visible(node)) {
          try { if (node.contentDocument) scopes.push(node.contentDocument); } catch {}
        }
      }
    }
    if(a.waitControl&&(incomplete||scopes.length>=200))
      return {match:'incomplete',route:location.href};
    const offset = Math.max(0, Number(a.offset) || 0);
    const limit = Math.max(1, Math.min(300, Number(a.limit) || 300));

    // Resolve the wait in the same document as the returned controls. Avoid
    // building witnesses and action inventories on every unsuccessful poll.
    const query = a.controlQuery?.trim().toLowerCase();
    const requiredRole = a.controlRole?.trim().toLowerCase();
    const candidates=[];
    let index=0, more=false, inspected=0, hit;
    outer: for (const scope of scopes) {
      let matches;
      try { matches = scope.querySelectorAll(selector); } catch { incomplete = true; continue; }
      for (const el of matches) {
        if (++inspected > 4000 && (query || a.verified || (a.waitControl && more))) { incomplete=true; break outer; }
        if (query && requiredRole && role(el).toLowerCase() !== requiredRole) continue;
        if (!visible(el)) continue;
        if (a.verified && !a.verified.names.includes(label(el))) continue;
        if (a.waitControl && (!a.controlRole || role(el)===a.controlRole) && label(el)===a.waitControl) {
          if (hit) return {match:'ambiguous',route:location.href};
          hit=el;
        }
        if (query) {
          const name = label(el).toLowerCase();
          if (a.controlExact ? name !== query : !name.includes(query)) continue;
          if (candidates.length) { more = true; break outer; }
        }
        if (index++ < offset) continue;
        if (candidates.length < limit) candidates.push(el);
        else {
          more=true;
          if (!a.waitControl) break outer;
        }
      }
    }
    if (a.waitControl) {
      if (incomplete || (more && inspected>4000)) return {match:'incomplete',route:location.href};
      if (!hit || disabled(hit)) return {match:'missing',route:location.href};
    }
    // Keep a full small-page observation. On a paginated page only the
    // unique match is useful, even when it was on the first page.
    const single = a.waitControl && more;
    let textOffset = Math.max(0, Number(a.textOffset) || 0);
    const textLimit = Math.max(100, Math.min(20000, Number(a.textLimit) || 6000));
    const wanted = a.waitText || a.verified?.line ? 200000 : textOffset + textLimit + 1;
    let combined = '';
    if (!query && !single && (!a.verified || a.verified.line)) for (const scope of scopes) {
      const root = scope === document ? document.body : (scope.body || scope.documentElement || scope);
      if (!root) continue;
      try { combined += (combined ? '\n' : '') + safeText(root, wanted); } catch { if(a.verified)incomplete=true; }
      if (combined.length > wanted) break;
    }
    const searchClipped=!!a.waitText && combined.length>wanted;
    if (searchClipped) combined=combined.slice(0,wanted);
    const text = a.verified ? '' : combined.replace(/\s+/g, ' ').trim();
    if (a.waitText) {
      const start=text.indexOf(a.waitText);
      if (start<0) return {match:'missing',route:location.href};
      // A late match needs context without sending the entire document.
      if (start+a.waitText.length>textLimit) textOffset=start-Math.floor(textLimit/2);
    }

    const controls = [], inventory=[], hints=[];
    const active=deep();
    const focus=active===document.body&&active ? {key:issued(active),kind:"document",top:true} : active && visibleThrough(active) && !hidden(active)
      ? {key:issued(active),kind:active.matches(selector)?role(active):'generic',top:active.ownerDocument===document&&active===document.activeElement,
         current:(()=>{const id=active.getAttribute('aria-activedescendant');
           const item=id&&active.getRootNode().getElementById(id);
           return item&&visibleThrough(item)&&!hidden(item)?issued(item):null})()} : null;
    S.lastFocus=focus ? {key:focus.key,identity:keyOf(active)} : null;
    if(!a.verified) hintsLoop: for(const root of scopes)for(const node of root.querySelectorAll('[tabindex]')){
      if(hints.length===8)break hintsLoop;
      if(node.tabIndex>=0&&!node.matches(selector)&&visibleThrough(node)&&!hidden(node)){
        const {x,y,width,height}=node.getBoundingClientRect();
        hints.push({kind:'generic',focused:active===node,bounds:[x,y,width,height]});
      }
    }
    for (const el of single ? [hit] : candidates) {
      const uid=issued(el);
      const control = { uid, role: role(el), name: label(el) };

      if(el.localName==='canvas'&&control.role==='canvas'&&el.getRootNode()===document){
        const r=el.getBoundingClientRect();
        control.bounds=[r.x,r.y,r.width,r.height];
      }
      if(active===el)control.focused=true;
      const enabled=!disabled(el);
      const prior=witnesses.get(el),target=clickIdentity(el);
      const revision=matchesClick(prior,el,target)?prior.revision:(S.revision=(S.revision||0)+1);
      control.revision=revision;
      witnesses.set(el,{root:el.getRootNode(),enabled,revision,...target});
      if(!enabled)control.disabled=true;
      if(el.hasAttribute('aria-expanded'))control.expanded=el.getAttribute('aria-expanded')==='true';
      if(el.hasAttribute('aria-selected'))control.selected=el.getAttribute('aria-selected')==='true';
      const owner=el.getAttribute('aria-controls') || el.getAttribute('aria-owns');
      const popup=owner&&el.getRootNode().getElementById(owner);
      if(popup && popup.matches('[role=listbox],[role=menu],[role=tree],[role=grid]'))control.popup=issued(popup);
      const parent=el.closest('[role=listbox],[role=menu],[role=tree],[role=grid]');
      if(parent && parent!==el)control.parent=issued(parent);

      if (el instanceof view(el).HTMLInputElement && ['checkbox', 'radio'].includes(el.type)) control.checked = el.checked;
      else if (el instanceof view(el).HTMLSelectElement) control.value = hidden(el) ? '(hidden)' : clean(el.selectedOptions[0]?.label);
      else if (el.matches('input,textarea')) control.value = hidden(el) ? (el.value ? '(hidden)' : '') : clean(el.value);
      if (payment(el)) control.sensitive = 'payment';
      else if (secret(el)) control.sensitive = 'private';
      if (!a.verified && el.matches(buttons)) {
        const subject=subjectFor(el);
        if (subject) {
          inventory.push({uid,...subject});
          if (subject.name) control.item=subject.name;
          if (subject.operation==='send' && subject.destination) control.destination=subject.destination;
        }
      }
      controls.push(control);
    }
    if (query || single) {
      const match = query && more ? 'ambiguous' : incomplete || scopes.length >= 200 ? 'incomplete' :
        controls.length ? 'unique' : 'missing';
      const unique = match === 'unique';
      return { focus,hints,match, ...(!unique?{next:'Refresh the full snapshot before acting or requesting handoff. Previous controls are stale.'}:{}), controls: unique ? controls : [], inventory: unique ? inventory : [],
        partial: true, route: location.href, context: contextFor(document.body || document.documentElement) };
    }
    if (a.verified) {
      // A clipped line cannot prove either absence before input or success
      // afterward. Keep the document text in the isolated world.
      const complete=!incomplete && scopes.length<200 && combined.length<=wanted;
      const linePresent=complete && !!a.verified.line && combined.split(/\r?\n/).some(s=>s.trim()===a.verified.line);
      return {doc:S.doc,focus,controls,controlsTruncated:more,incomplete:!complete,linePresent};
    }
    const slice = text.slice(textOffset, textOffset + textLimit);
    const textTruncated = searchClipped || text.length > textOffset + textLimit;
    const context=contextFor(document.body || document.documentElement);
    const proofs=[],notices=[];
    for (const el of document.querySelectorAll('[role=status],[role=alert],[aria-live=polite],[aria-live=assertive]')) {
      if (contextFor(el).scope!==context.scope || !visible(el)) continue;
      const text=named(el).replace(/[.!]$/,'').trim().toLowerCase();
      if (text && text.length<300) notices.push(text);
      if (notices.length>=40) break;
    }
    const count=document.querySelector('[data-collection-count]');
    let total=count && visible(count) && /^\d+$/.test(count.dataset.collectionCount) &&
      contextFor(count).scope===context.scope ? Number(count.dataset.collectionCount) : null;
    if (total===null) {
      const title=named(document.querySelector('main h2,h2,caption'));
      const match=title.match(/\s*\((\d+)\)$/);
      if (match) total=Number(match[1]);
    }
    for (const node of document.querySelectorAll('[data-deleted-id],[data-archive] [data-item-id]')) {
      if (!visible(node)) continue;
      const archived=node.closest('[data-archive]');
      const id=clean(node.dataset.deletedId || node.dataset.itemId);
      const name=named(node.querySelector('[data-item-name]'));
      if (id && name) proofs.push({scope:contextFor(node).scope,id,name,
        operation:archived?'archive':'delete',destination:clean(archived?.dataset.archive)});
    }
    const partial=!!offset || more || incomplete || !!document.querySelector('[aria-busy=true],a[rel=next],[aria-label="Next page"]:not([disabled]),[aria-rowcount],[data-virtualized=true],[role=searchbox]:not(:placeholder-shown),input[type=search]:not(:placeholder-shown)');
    return {
      inventory,context,partial,proofs,total,notices,route:location.href,incomplete:incomplete||scopes.length>=200,
      focus,hints,...(a.waitText&&textOffset?{textOffset}:{}),
      text:slice, textTruncated, nextTextOffset:textTruncated ? textOffset + slice.length : null,
      controls, controlsTruncated:more, nextOffset:more ? offset + controls.length : null
    };
  }

  function obstruction(t) {
    const r=t.getBoundingClientRect();
    let x=r.x+r.width/2,y=r.y+r.height/2;
    for(let n=t;n;){
      const scope=n.getRootNode(),hit=scope.elementFromPoint(x,y);
      if(!hit||!n.contains(hit))return {error:'obstructed',beforeInput:true,message:'Control is covered. No click or fill sent.'};
      if(scope.host){ n=scope.host; continue }
      n=scope.defaultView.frameElement;
      if(n){
        const box=n.getBoundingClientRect();
        if(n.ownerDocument.defaultView.getComputedStyle(n).transform!=='none'||Math.abs(box.width-n.offsetWidth)>1||Math.abs(box.height-n.offsetHeight)>1)return {error:'geometry',beforeInput:true};
        x+=box.left+n.clientLeft;y+=box.top+n.clientTop;
      }
    }
  }

  if (a.kind === 'point') {
    const el = S.ids.get(a.uid)?.deref();
    if (!el) return stale;
    if (a.probe) {
      const seen=witnesses.get(el);
      if(!seen)return stale;
      // Wait only for the exact node we observed. A replacement, even one
      // with identical markup, cannot inherit its uid or approval.
      if(!el.isConnected)return {...stale,waitForOriginal:seen.enabled};
      if(!sameClick(seen,el))return stale;
      if(disabled(el))return {error:'disabled',beforeInput:true,waitForOriginal:seen.enabled||a.waitForEnable};
      if(!visibleThrough(el))return {error:'not_visible',beforeInput:true,waitForOriginal:seen.enabled};
    }
    if (!el.isConnected) return stale;
    if (!visible(el)) return { error: 'not_visible', message: 'That control is not visible. Take a new snapshot.' };
    if (!a.checkOnly) el.scrollIntoView({ block: 'center', inline: 'center' });
    if (a.probe) {
      const blocked=obstruction(el);
      if(blocked)return {...blocked,positioned:true,waitForOriginal:blocked.error==='obstructed'};
    }
    pointAt(a.uid);
    let animate = true;
    try { animate = !window.matchMedia('(prefers-reduced-motion: reduce)').matches; } catch {}
    const {x,y,width,height}=el.getBoundingClientRect();
    return { ok: true, animate: animate && !document.hidden, box:[x,y,width,height] };
  }

  // A hint only wakes the ordinary readback. Never treat page text as an action receipt.
  const hasResultText = () => safeText(document.body,4001).replace(/\s+/g,' ').trim().slice(0,4000).includes(a.afterText);
  if (a.kind === 'settle') {
    // Resolve once the page has been quiet for `quiet` ms, or after `max` ms.
    // Keebzy's own notice and pointer do not count as page changes.
    return new Promise((resolve) => {
      const started = Date.now();
      let timer = 0, deadline, finished = false, checks = 0;
      const done = () => { if (finished) return; finished = true; clearTimeout(timer); clearTimeout(deadline); observer.disconnect(); resolve({ ok: true, ms: Date.now() - started }); };
      const ready = () => a.afterText && checks++ < 16 && hasResultText();
      const observer = new MutationObserver((records) => {
        if (records.every(decorative)) return;
        if (ready()) return done();
        clearTimeout(timer);
        timer = setTimeout(done, a.quiet || 200);
      });
      observer.observe(document.documentElement || document, { subtree: true, childList: true, characterData: true, attributes: true });
      timer = setTimeout(done, a.quiet || 200);
      deadline = setTimeout(done, a.max || 2500);
      if (ready()) done();
    });
  }

  if (a.kind === 'history') {
    history.back();
    return { ok: true };
  }


  if(a.visual){
    const el=find(a.uid),v=a.visual;
    const observed=el&&witnesses.get(el);
    if(!observed||observed.id!==keyOf(el)||observed.root!==el.getRootNode()||el.localName!=='canvas'||el.getRootNode()!==document||!visibleThrough(el)||hidden(el)||
       el.closest('form,dialog,[role=dialog],[role=alertdialog],a,button,[role=button],[contenteditable]'))return stale;
    if(document.elementFromPoint(v.x,v.y)!==el)return {...stale,message:'Point is obscured. No click sent.'};
    if(Object.entries(viewport()).some(([k,value])=>v.viewport[k]!==value))
      return {...stale,message:'Viewport or focus changed. No click sent.'};
    const r=el.getBoundingClientRect();
    if(![r.x,r.y,r.width,r.height].every((n,i)=>n===v.bounds[i])||v.x<r.left||v.x>=r.right||v.y<r.top||v.y>=r.bottom)return stale;
    return {intent:{uid:a.uid,params:{x:v.x,y:v.y,button:'left',clickCount:1}}};
  }
  if(['click','fill'].includes(a.kind)){
    const t=find(a.uid),o=t&&witnesses.get(t);
    if(t?.localName==='canvas'&&role(t)==='canvas')return {error:'capture_required',beforeInput:true};
    if(!o||o.root!==t.getRootNode()||!visibleThrough(t))return stale;
    if(a.kind==='click' ? !sameClick(o,t) : o.id!==keyOf(t))return stale;
    if(t.disabled||t.getAttribute('aria-disabled')==='true')return {error:'disabled',beforeInput:true};
    t.scrollIntoView({block:'center',inline:'center'});
    const blocked=obstruction(t);
    if(blocked)return blocked;
    if(a.append && t.localName==='select')return {error:'unsupported_append',beforeInput:true};
  }
  // Read all fields in one document turn, then check again at the actual click.
  function matchesProof({uid,selection,value}) {
    const el=find(uid), prior=el&&witnesses.get(el);
    if(!prior||prior.root!==el.getRootNode()||prior.id!==keyOf(el)||hidden(el))return false;
    if(selection==null)return (el.isContentEditable?el.textContent:el.value)===value;
    const saved=S.choices?.get(el);
    return !!saved&&el.selectedIndex===selection&&el.selectedOptions[0]===saved.option&&
      !disabled(saved.option)&&saved.option.value===saved.original&&saved.option.label===saved.expected;
  }
  if(a.kind==='readback')return {ok:a.proofs?a.proofs.every(matchesProof):matchesProof(a)};
  const verifiedTarget = () => {
    const check=pageAction({kind:'snapshot',verified:{names:[a.expectedName,a.absent],line:a.absentText}});
    const matches=check.controls.filter(c=>c.name===a.expectedName);
    const expected=a.absent&&check.controls.filter(c=>c.name===a.absent);
    if(a.disabledUid){
      if(expected.length!==1||expected[0].uid!==a.disabledUid||!expected[0].disabled||expected[0].sensitive)return false;
    }else if(a.absent?expected.length:check.linePresent)return false;
    if(check.incomplete||check.controlsTruncated||matches.length!==1||matches[0].uid!==a.uid||
        matches[0].sensitive||matches[0].disabled||location.href!==a.expectedUrl)return false;
    const el=find(a.uid);
    if(!el||!visible(el)||el.ownerDocument!==document||hidden(el)||el.disabled||el.readOnly)return false;
    if(a.kind==='click'&&(el.localName!=='button'||(el.form&&el.type!=='button')))return false;
    const box=el.getBoundingClientRect();
    return !!a.box && a.box.every((v,i)=>Math.abs(v-[box.x,box.y,box.width,box.height][i])<=1)&&Date.now()<a.until;
  };
  const refused={...stale,beforeInput:true};
  if (a.expectedName) {
    if(!verifiedTarget())return refused;
    const el=find(a.uid);
    if(!el||!visible(el)||location.href!==a.expectedUrl||label(el)!==a.expectedName||
       hidden(el)||el.ownerDocument!==document||el.disabled||el.getAttribute('aria-disabled')==='true')
      return stale;
    if(a.kind==='click'&&(operation(el)==='confirm'||el.localName!=='button'||(el.form&&el.type!=='button')||
       /\b(pay|purchase|confirm|transfer|delete|archive|export|submit|send|buy|publish|authorize|approve|install|order|remove)\b/i.test(a.expectedName)))
      return {error:'single_action_required',beforeInput:true};
    if(a.kind==='fill'&&!el.matches('textarea,input[type=text],input:not([type])'))return {error:'single_action_required',beforeInput:true};
    const box=el.getBoundingClientRect();
    if(a.box&&a.box.some((v,i)=>Math.abs(v-[box.x,box.y,box.width,box.height][i])>1))return stale;
  }
  if (a.kind === 'click') {
    const el = find(a.uid);
    if (!el) return stale;
    if (!visible(el)) return { beforeInput:true,error: 'not_visible', message: 'That control is not visible. Take a new snapshot.' };
    if (el.disabled || el.getAttribute('aria-disabled') === 'true') return { beforeInput:true,error: 'disabled', message: 'That control is disabled.' };
    const button = el.closest('button,input,[role=button]') || el;
    const anchor=el.closest('a[href],area[href]');
    if(anchor && anchor!==button)return {error:'ambiguous_activation',message:'Use the enclosing link from a fresh snapshot.',beforeInput:true};
    const form = button.form || button.closest('form');
    const commitment = node => operation(node)==='confirm' || /\b(?:pay|checkout|place (?:order|bid)|buy|purchase|transfer|subscribe|publish|delete|remove|archive|export|send|submit|approve|authorize|(?:confirm|complete) (?:payment|purchase|order))\b/i.test(
      label(node).normalize('NFKC').replace(/[^\p{L}\p{N}]+/gu,' ').trim());
    const checkout = commitment(button);
    const identity = node => JSON.stringify([location.href,label(node),node.localName,node.type,node.form?.action,node.formAction,node.href]);
    const observed=identity(button);
    const submit = ['submit', 'image'].includes(button.type) && form &&
      ([...form.elements].some(payment) || [...form.querySelectorAll('[contenteditable],[role=textbox]')].some(payment));
    const reviewKind=submit||/\b(pay|payment|checkout|purchase|buy|order)\b/i.test(label(button))?'payment_submit':'commitment';
    if (a.inspect && !submit && !checkout) return {error:'unresolved_target',beforeInput:true};
    if (submit || checkout) {
      const pending = review(button,reviewKind);
      if (pending) return pending.error ? {...pending,beforeInput:true} : pending;
    } else if (a.approved) return stale;
    el.scrollIntoView({ block: 'center', inline: 'center' });
    if (!a.expectedName) el.focus?.({ preventScroll: true });
    const pt = pointAt(a.uid);
    if(a.expectedName&&!verifiedTarget())return refused;
    if(find(a.uid)!==el||!visible(el)||el.disabled||el.getAttribute('aria-disabled')==='true'||
       (el.closest('button,input,[role=button]')||el)!==button||identity(button)!==observed||
       (button.form||button.closest('form'))!==form||el.closest('a[href],area[href]')!==anchor||commitment(button)!==checkout||
       (!!form && ['submit','image'].includes(button.type) &&
         ([...form.elements].some(payment)||[...form.querySelectorAll('[contenteditable],[role=textbox]')].some(payment)))!==!!submit||
       ((submit||checkout)&&review(button,reviewKind)))return refused;
    // Focus handlers can synchronously cover or change the original control.
    const prior=witnesses.get(el);
    if(!sameClick(prior,el)||!visibleThrough(el))return refused;
    const blocked=obstruction(el);
    if(blocked)return blocked;
    if (a.trusted) {
      const rect=el.getBoundingClientRect();
      const x=rect.x+rect.width/2, y=rect.y+rect.height/2;
      const hit=document.elementFromPoint(x,y);
      if(el.ownerDocument!==document || !hit || !(hit===el || el.contains(hit)) ||
          (hit.closest('button,input,a,[role=button]') && hit.closest('button,input,a,[role=button]')!==button) ||
          hidden(el) || hidden(hit)) return refused;
      return {intent:{uid:a.uid,observed,params:{x,y,button:'left',clickCount:1}}};
    }
    if (pt && el.ownerDocument===document) {
      const hit=document.elementFromPoint(pt.x,pt.y);
      if (hit && (hit===el || el.contains(hit))) ripple(pt);
    }
    const watchText = !checkout && !submit && !a.approved && a.afterText?.trim() && !hasResultText();
    if(a.opening&&(!a.approved||button.ownerDocument!==document||button.closest(dialogSelector)||
       [...document.querySelectorAll(dialogSelector)].some(visible)))return refused;
    if(a.confirming&&S.opening!==a.confirming)return refused;
    if(a.opening&&!S.watchingInput){
      S.watchingInput=true;
      const invalidate=event=>{if(event.isTrusted)S.opening=null};
      for(const type of ['pointerdown','keydown','click'])window.addEventListener(type,invalidate,true);
    }
    if(a.fieldProofs && !a.fieldProofs.every(matchesProof))
      return {beforeInput:true,error:'value_mismatch',message:'A field changed. Submit withheld. Do not replay.'};
    S.opening=a.opening;
    el.click();
    return watchText ? { ok: true, watchText:true } : { ok: true };
  }

  if (a.kind === 'fill') {
    const el = find(a.uid);
    if (!el) return stale;
    if (el.disabled || el.readOnly) return { error: 'read_only', message: 'That field cannot be edited.' };
    const notify = () => {
      el.dispatchEvent(new Event('input', { bubbles: true }));
      el.dispatchEvent(new Event('change', { bubbles: true }));
    };
    const fieldId=()=>JSON.stringify([location.href,label(el),el.localName,el.type,el.form?.action,el.isContentEditable]);
    const observed=fieldId();
    const isPayment = payment(el);
    if (!isPayment && secret(el)) return { error: 'owner_input_required', message: 'Ask the owner to enter this private value directly.' };
    if (isPayment) {
      const pending = review(el, 'payment_field');
      if (pending) return pending;
    } else if (a.approved) return stale;
    el.scrollIntoView({ block: 'center', inline: 'center' });
    if (el instanceof view(el).HTMLSelectElement) {

      const options=[...el.options].filter(o=>o.label===a.value||o.value===a.value);
      if(!options.length)return {error:'no_option',beforeInput:true};
      if(options.length!==1||disabled(options[0])||el.multiple)return {error:'ambiguous_or_disabled',beforeInput:true};
      const option=options[0];

      const expected=option.label,original=option.value;
      (S.choices??=new WeakMap()).set(el,{option,original,expected});
      el.selectedIndex=option.index;
      notify();
      if(!el.isConnected||el.selectedOptions[0]!==option||option.label!==expected)return {error:'value_mismatch'};
      return { ok:true,value:isPayment?'(hidden)':clean(expected),selection:option.index };
    }
    const text = el instanceof view(el).HTMLTextAreaElement || (el instanceof view(el).HTMLInputElement &&
      !['checkbox', 'radio', 'file', 'submit', 'button', 'reset', 'image', 'range', 'color', 'hidden'].includes(el.type));
    if (!text && !el.isContentEditable) return { error: 'not_editable', message: 'That control does not take text.' };
    if(!a.expectedName)el.focus({ preventScroll: false });
    pointAt(a.uid);
    if(a.expectedName&&!verifiedTarget())return refused;
    if(find(a.uid)!==el||!visible(el)||fieldId()!==observed||el.readOnly||el.disabled||
       payment(el)!==isPayment||secret(el)||(isPayment&&review(el,'payment_field')))return refused;
    if(a.append){
      if(isPayment||!text||typeof el.value!=='string'||el.value.length+a.value.length>10000)
        return {error:'unsupported_append'};
      a.value=el.value+a.value;
    }
    if (el.isContentEditable) el.textContent = a.value;
    else Object.getOwnPropertyDescriptor((el instanceof view(el).HTMLTextAreaElement ? view(el).HTMLTextAreaElement : view(el).HTMLInputElement).prototype, 'value').set.call(el, a.value);
    notify();
    const now = el.isContentEditable ? el.textContent : el.value;
    if (now !== a.value) return { error: 'value_mismatch', message: 'The field did not keep the value. Observe before doing anything else.' };
    return { ok: true, value: isPayment ? '(hidden)' : clean(now) };
  }

  if (a.kind === 'hover') {
    const el = find(a.uid);
    if (!el) return stale;
    if (!visible(el)) return { error: 'not_visible', message: 'That control is not visible. Take a new snapshot.' };
    el.scrollIntoView({ block: 'center', inline: 'center' });
    const pt = pointAt(a.uid);
    const r = el.getBoundingClientRect();
    const offset = frameOffset(el.ownerDocument);
    const x = r.left + offset.x + r.width / 2, y = r.top + offset.y + r.height / 2;
    for (const type of ['pointerover', 'pointerenter', 'mouseover', 'mouseenter', 'mousemove']) {
      el.dispatchEvent(new MouseEvent(type, { bubbles: type !== 'pointerenter' && type !== 'mouseenter', cancelable: true, view: view(el), clientX: x, clientY: y }));
    }
    return { ok: true, point: pt };
  }

  if (a.kind === 'scroll') {
    const direction = a.direction || 'down';
    const amount = Math.max(1, Math.min(4000, Number(a.amount) || 600));
    if (a.uid) {
      const el = find(a.uid);
      if (!el) return stale;
      el.scrollIntoView({ block: 'center', inline: 'center' });
      pointAt(a.uid);
      return { ok: true };
    }
    const dx = direction === 'left' ? -amount : direction === 'right' ? amount : 0;
    const dy = direction === 'up' ? -amount : direction === 'down' ? amount : 0;
    window.scrollBy({ left: dx, top: dy, behavior: 'auto' });
    return { ok: true, scrollX: window.scrollX, scrollY: window.scrollY };
  }

  if (a.kind === 'key') {
    const target=deep() || document.body;
    if(!a.focus || a.focus!==S.lastFocus?.key || target!==find(a.focus) || keyOf(target)!==S.lastFocus.identity ||
       (target!==document.body&&(!visibleThrough(target)||hidden(target))))
      return {error:'focus_changed',beforeInput:true,message:'Focus changed or was not observable. Refresh the tab before sending keys.'};
    const parts = String(a.key || '').split('+').map((s) => s.trim()).filter(Boolean);
    const main = parts.pop() || '';
    const mods = new Set(parts.map((p) => p.toLowerCase()));
    const named = {
      enter: { key: 'Enter', code: 'Enter', keyCode: 13 }, tab: { key: 'Tab', code: 'Tab', keyCode: 9 },
      escape: { key: 'Escape', code: 'Escape', keyCode: 27 }, esc: { key: 'Escape', code: 'Escape', keyCode: 27 },
      space: { key: ' ', code: 'Space', keyCode: 32 }, backspace: { key: 'Backspace', code: 'Backspace', keyCode: 8 },
      delete: { key: 'Delete', code: 'Delete', keyCode: 46 }, arrowup: { key: 'ArrowUp', code: 'ArrowUp', keyCode: 38 },
      up: { key: 'ArrowUp', code: 'ArrowUp', keyCode: 38 }, arrowdown: { key: 'ArrowDown', code: 'ArrowDown', keyCode: 40 },
      down: { key: 'ArrowDown', code: 'ArrowDown', keyCode: 40 }, arrowleft: { key: 'ArrowLeft', code: 'ArrowLeft', keyCode: 37 },
      left: { key: 'ArrowLeft', code: 'ArrowLeft', keyCode: 37 }, arrowright: { key: 'ArrowRight', code: 'ArrowRight', keyCode: 39 },
      right: { key: 'ArrowRight', code: 'ArrowRight', keyCode: 39 }, home: { key: 'Home', code: 'Home', keyCode: 36 },
      end: { key: 'End', code: 'End', keyCode: 35 }, pageup: { key: 'PageUp', code: 'PageUp', keyCode: 33 },
      pagedown: { key: 'PageDown', code: 'PageDown', keyCode: 34 },
    };
    let spec = named[main.toLowerCase()];
    if (!spec && main.length === 1) {
      const upper = main.toUpperCase();
      const letter = /[a-z]/i.test(main);
      spec = { key: letter ? (mods.has('shift') ? upper : main.toLowerCase()) : main, code: letter ? 'Key' + upper : /[0-9]/.test(main) ? 'Digit' + main : main, keyCode: upper.charCodeAt(0) };
    }
    if (!spec) return { error: 'invalid_key', message: 'Use a letter, digit or named key such as Enter, Tab, Escape or ArrowDown.' };
    const init = {
      key: spec.key, code: spec.code, keyCode: spec.keyCode, which: spec.keyCode, bubbles: true, cancelable: true, composed: true,
      ctrlKey: mods.has('ctrl') || mods.has('control'), shiftKey: mods.has('shift'), altKey: mods.has('alt'),
      metaKey: mods.has('meta') || mods.has('win'),
    };
    if (a.trusted) {
      if (target===document.body || !a.focus || target !== find(a.focus) || target.ownerDocument !== document ||
          target !== document.activeElement || !visible(target) || hidden(target) ||
          target.disabled || target.shadowRoot || target.closest('iframe') ||
          mods.size || !Object.hasOwn(named,main.toLowerCase()) ||
          !['ArrowUp','ArrowDown','ArrowLeft','ArrowRight','Home','End','PageUp','PageDown','Tab','Enter',' '].includes(spec.key))
        return {error:'unsafe_key',message:'Observe a focused ordinary control. Use a named navigation key without modifiers.'};
      if (['Enter',' '].includes(spec.key) && (target.form || target.closest('form') ||
          !target.matches('textarea,input[type=text]') || target.closest('button,a,[role=button]')))
        return {error:'use_click',message:'Use the exact button uid so its approval checks run.'};
      return {intent:{uid:a.focus,params:{key:spec.key,code:spec.code,windowsVirtualKeyCode:spec.keyCode}}};
    }
    if (['Enter',' ','Delete'].includes(spec.key) && (target.closest?.('button,[role=button],form,dialog,[role=dialog],[role=alertdialog]') || spec.key==='Delete' && !field(target)))
      return {error:'use_click',message:'Use an observed control so its approval and target checks run.'};
    const down = new KeyboardEvent('keydown', init);
    const allowed = target.dispatchEvent(down);
    if (allowed && spec.key.length === 1) target.dispatchEvent(new KeyboardEvent('keypress', init));
    target.dispatchEvent(new KeyboardEvent('keyup', init));
    return { ok: true, key: spec.key };
  }

  return { error: 'unknown_action' };
}
