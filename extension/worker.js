// Keebzy service worker. A tab is identified by its browser tab ID, never by
// URL or position. Page text goes back to the agent as data and never becomes
// a command here. Owner surfaces (popup, page notice, Esc) can only stop or
// resume. Agents reach this worker only through the paired native host.
'use strict';

const VERSION = chrome.runtime.getManifest().version;
const POPUP = chrome.runtime.getURL('popup.html');
const APPROVE = chrome.runtime.getURL('approve.html');
const WORKING_MS = 15000;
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
const checks = new Map();

// One shared color record per agent lives under the install's state/colors.
// The host resolves and persists random defaults and the owner's choices;
// this worker caches the snapshot for the popup, badges and tab groups.
const GROUP_COLORS = ['blue', 'purple', 'cyan', 'green', 'orange', 'pink', 'yellow', 'red'];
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
  colors.clear();
  for (const [key, value] of Object.entries(snapshot || {})) {
    if (!GROUP_COLORS.includes(value?.color)) continue;
    colors.set(key, { color: value.color, custom: value.custom === true });
  }
  recolorGroups();
  badge();
}

async function recolorGroups() {
  try {
    const groups = await chrome.tabGroups.query({});
    const updates = [];
    for (const group of groups) {
      if (typeof group.title !== 'string' || !group.title.startsWith('Keebzy · ')) continue;
      const label = group.title.slice('Keebzy · '.length);
      const color = colors.get(colorKey(label))?.color;
      if (color && color !== group.color) updates.push(chrome.tabGroups.update(group.id, { color }).catch(() => {}));
    }
    await Promise.all(updates);
  } catch {}
}

async function ensureSessionColor(session) {
  const key = colorKey(session.client);
  if (session.colorResolved && colors.has(key)) return;
  const avoid = [];
  for (const other of peers.values()) {
    if (other === session) continue;
    const color = colors.get(colorKey(other.client))?.color;
    if (color) avoid.push(color);
  }
  const reply = await hostColor({ action: 'resolve', agent: session.client, avoid });
  if (reply?.ok && GROUP_COLORS.includes(reply.color)) {
    colors.set(key, { color: reply.color, custom: reply.custom === true });
  } else if (!colors.has(key)) {
    colors.set(key, { color: fallbackColor(session.client), custom: false });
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
  if (call && call.session.method !== 'close') {
    for (const [key, entry] of approvals) {
      if (entry.session === call.session) settleApproval(key, 'approval_dismissed');
    }
  }
  owners.delete(id);
  for (const session of peers.values()) session.snapshots.delete(id);
}
chrome.tabs.onRemoved.addListener(forgetTab);
chrome.tabs.onUpdated.addListener((id, change) => {
  if (change.status === 'loading' || change.url) invalidateOthers(id);
});

function revoke(peer, disconnected) {
  const session = peers.get(peer);
  if (!session) return;
  if (session.call) session.call.cancelled = true;
  if (session.notice) {
    const { tabId, token } = session.notice;
    session.notice = null;
    page(tabId, { kind:'dismiss', token }).catch(() => {});
  }
  clearTimeout(session.timer);
  session.snapshots.clear();
  session.at = 0;
  session.target = '';
  session.pageId = null;
  for (const [id, entry] of approvals) {
    if (entry.session === session) settleApproval(id, 'stopped');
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

function reset(disconnected) {
  for (const peer of peers.keys()) revoke(peer, disconnected);
}

function sessionFor(peer, name) {
  if (!peers.has(peer)) {
    const used = new Set([...peers.values()].map(s => s.client));
    let client = name;
    for (let i = 2; used.has(client); i++) client = name + ' #' + i;
    peers.set(peer, { client, snapshots: new Map(), groups: new Map(), at: 0, target: '', pageId: null, colorResolved: false });
  }
  return peers.get(peer);
}

function current(call) {
  if (call.cancelled || port !== call.port || link.control !== 'running' || link.paired !== 'this') throw fail('stopped');
  if (call.peerError) throw fail(call.peerError);
}

// The host sends any changed status first, on the same ordered port.
async function recheck(call) {
  current(call);
  const id = crypto.randomUUID();
  try {
    await new Promise((resolve, reject) => {
      const timeout = setTimeout(() => reject(fail('peer_unavailable')), 3000);
      checks.set(id, () => { clearTimeout(timeout); resolve(); });
      call.port.postMessage({ op: 'check_peer', id });
    });
    current(call);
  } finally { checks.delete(id); }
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
  if (msg.checked) return checks.get(msg.checked)?.();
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
    } else if (changed) {
      const reason = link.peerBlock || 'observe_first';
      for (const session of peers.values()) {
        session.snapshots.clear();
        session.refresh = true;
        if (session.call && !['pages', 'snapshot', 'screenshot'].includes(session.method)) session.call.peerError ||= reason;
      }
      for (const id of approvals.keys()) settleApproval(id, reason);
    }
    return badge();
  }
  if (typeof msg.peer !== 'string') return;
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

function activity() {
  return [...peers.values()].filter(s => s.call || Date.now() - s.at < WORKING_MS)
    .map(({ client, method, at, call, target, pageId }) => ({ client, color: agentColor(client), custom: agentCustom(client), method, at, pending: !!call, target: target || '', pageId: pageId || null }));
}

function badge() {
  const active = activity();
  let text = '!', color = '#5f6368', title = 'Keebzy · ' + (link.error || 'connecting');
  if (link.connected && link.paired !== 'this') title = 'Keebzy · another browser profile is paired';
  else if (link.connected && link.control === 'stopped') [text, color, title] = ['STOP', '#c5221f', 'Keebzy · stopped'];
  else if (link.connected && active.length) [text, color, title] = [active.length === 1 ? 'ON' : String(active.length), '#1a73e8', 'Keebzy · ' + active.map(a => a.client).join(', ')];
  else if (link.connected) [text, title] = ['', 'Keebzy · ready'];
  const icon = !link.connected || link.paired !== 'this' ? 'review' :
    link.control === 'stopped' ? 'paused' : active.length ? 'solid' : 'idle';
  if (badge.icon !== icon) {
    badge.icon = icon;
    chrome.action.setIcon({ path: icon + '.png' }).catch(() => { badge.icon = null; });
  }
  chrome.action.setBadgeText({ text });
  chrome.action.setBadgeBackgroundColor({ color: active.length && link.control === 'running' ? '#715223' : color });
  chrome.action.setTitle({ title });
}

// ---- Commands from the agent, relayed by the host ----

async function handle(peer, data) {
  const channel = port;
  const reply = (body) => { if (channel === port) channel?.postMessage({ peer, data: { id: data.id, ...body } }); };
  if (link.control !== 'running') return reply({ error: { code: 'stopped' } });
  if (link.paired !== 'this') return reply({ error: { code: 'not_paired' } });
  const method = methods[data.method];
  if (!method) return reply({ error: { code: 'unknown_method' } });
  const session = sessionFor(peer, data.client || 'AI agent');
  purgeOwners();
  const read = ['pages', 'snapshot', 'screenshot'].includes(data.method);
  const revision = link.peerRevision;
  if (!read && (link.peerBlock || session.refresh)) {
    return reply({ error: { code: link.peerBlock || 'observe_first' } });
  }
  const params = data.params || {};
  const tab = !['open', 'pages'].includes(data.method);
  const id = params.pageId;
  if (session.call) return reply({ error: { code: 'client_busy' } });
  if (data.reset_observations) session.snapshots.clear();
  if (tab && (!Number.isSafeInteger(id) || id < 1)) return reply({ error: { code: 'no_page' } });
  const owner = tab ? owners.get(id) : null;
  if (tab && (busy.has(id) || (owner && owner.session && owner.session !== session))) {
    return reply({ error: { code: 'tab_busy', message: 'Another agent is using this tab. No action sent. Choose another tab.' } });
  }
  const call = { session, port: channel, client: session.client };
  if (tab) busy.set(id, call);
  session.call = call;
  session.method = data.method;
  session.pageId = tab ? id : null;
  session.at = Date.now();
  try {
    await ensureSessionColor(session);
    current(call);
    badge();
    const result = await method(params, call);
    current(call);
    const seen = result && (result.title || result.url ? result : result.after);
    if (seen && (seen.title || seen.url)) session.target = seen.title || seen.url;
    // An action that returns the page afterwards has also observed it.
    if (read || (result && typeof result.after === 'object' && result.after)) {
      if (!link.peerBlock && revision === link.peerRevision) session.refresh = false;
      else { session.snapshots.clear(); session.refresh = true; }
    }
    reply({ result });
  } catch (error) {
    reply({ error: { code: error.code || 'failed', message: String(error.message || error) } });
  } finally {
    if (tab && busy.get(id) === call) busy.delete(id);
    session.call = null;
    if (!call.cancelled) {
      session.at = Date.now();
      clearTimeout(session.timer);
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

async function target(pageId) {
  const tab = await chrome.tabs.get(pageId).catch(() => null);
  if (!tab) throw fail('no_page', 'No tab has that pageId. Call list_pages.');
  const win = await chrome.windows.get(tab.windowId);
  if (tab.incognito || win.type !== 'normal' || !/^https?:/.test(tab.url || tab.pendingUrl || '')) {
    throw fail('unsupported_page', 'Keebzy works only in regular http and https tabs.');
  }
  if (siteBlocked(tab.url || tab.pendingUrl)) throw fail('site_blocked', 'That site is blocked in Keebzy config. Nothing sent.');
  return tab;
}

async function info(tab, session) {
  const group = tab.groupId >= 0 ? await chrome.tabGroups.get(tab.groupId).catch(() => null) : null;
  const owner = owners.get(tab.id);
  return {
    pageId: tab.id, windowId: tab.windowId, url: tab.url, title: tab.title, status: tab.status,
    active: tab.active, group: group?.title, openedHere: !!(owner && owner.session === session),
    inUseByAnotherAgent: !!(owner && owner.session && owner.session !== session) ||
      (busy.has(tab.id) && busy.get(tab.id).session !== session),
  };
}

// Resolve once the tab finishes loading. Listen before starting to avoid a race.
async function load(start) {
  let id, finish, timer;
  const done = new Promise((resolve) => { finish = resolve; timer = setTimeout(resolve, 20000); });
  const onUpdated = (tabId, change) => { if (tabId === id && change.status === 'complete') finish(); };
  chrome.tabs.onUpdated.addListener(onUpdated);
  try {
    id = (await start()).id;
    const now = await chrome.tabs.get(id);
    if (now.status === 'complete' && !now.pendingUrl && /^https?:/.test(now.url)) finish();
    await done;
    return id;
  } finally {
    clearTimeout(timer);
    chrome.tabs.onUpdated.removeListener(onUpdated);
  }
}

// Grouping is a convenience. Every window keeps its own group per session.
async function group(tabId, call) {
  try {
    const tab = await chrome.tabs.get(tabId);
    const title = 'Keebzy · ' + call.client;
    const known = call.session.groups.get(tab.windowId);
    const existing = known != null ? await chrome.tabGroups.get(known).catch(() => null) : null;
    current(call);
    if (existing && existing.windowId === tab.windowId) {
      await chrome.tabs.group({ groupId: existing.id, tabIds: [tabId] });
      await chrome.tabGroups.update(existing.id, { title, color: agentColor(call.client) }).catch(() => {});
      return;
    }
    const groupId = await chrome.tabs.group({ tabIds: [tabId], createProperties: { windowId: tab.windowId } });
    current(call);
    call.session.groups.set(tab.windowId, groupId);
    await chrome.tabGroups.update(groupId, { title, color: agentColor(call.client) });
  } catch {}
}

async function page(tabId, action) {
  const [frame] = await chrome.scripting.executeScript({ target: { tabId }, injectImmediately:true, world: 'ISOLATED', func: pageAction, args: [action] });
  if (!frame || frame.result == null) throw fail('page_unavailable', 'The page did not answer. Observe it again.');
  return frame.result;
}

async function notice(tabId, call) {
  current(call);
  const previous = call.session.notice;
  if (previous && previous.tabId !== tabId) {
    page(previous.tabId, {kind:'dismiss',token:previous.token}).catch(() => {});
  }
  const token = crypto.randomUUID();
  call.session.notice = {tabId, token};
  await page(tabId, { kind: 'notice', label: call.client, state: link.control, token });
  current(call);
}

function invalidateOthers(pageId, session) {
  for (const other of peers.values()) if (other !== session) other.snapshots.delete(pageId);
}

async function act(pageId, call, action, glide = 160) {
  const snapshots = call.session.snapshots.get(pageId);
  if (action.uid ? !snapshots?.has(action.uid) : !snapshots) throw fail('stale_uid', 'Take a fresh snapshot of this tab before acting.');
  const tab = await target(pageId);
  await notice(pageId, call);
  if (link.checkPeer) await recheck(call);
  invalidateOthers(pageId, call.session);
  if (action.kind === 'click' || action.kind === 'fill') {
    // Glide the owner-visible pointer to the target before dispatching.
    const point = await page(pageId, { kind: 'point', uid: action.uid });
    if (point.error) throw fail(point.error, point.message);
    if (point.animate) await sleep(glide);
  }
  let result = await page(pageId, action);
  if (result.approval) {
    current(call);
    // Keep the edge and Escape live for the whole review, even on slow decisions.
    const token = call.session.notice.token;
    const pulse = setInterval(() => page(pageId, {kind:'extend',token}).catch(() => {}), 5000);
    try {
      if (result.origin !== new URL(tab.url).origin) throw fail('target_changed','Observe the page again before approval.');
      await approve(call.session, { client: call.client, origin: result.origin, kind: result.approval });
    } finally { clearInterval(pulse); }
    if (link.checkPeer) await recheck(call);
    current(call);
    result = await page(pageId, { ...action, approved: result.review });
  }
  if (result.error) throw fail(result.error, result.message);
  return result;
}

const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

// Return the page as the action left it, so the agent needs no extra round
// trip to verify. Wait for navigation or for the DOM to go quiet first.
const AFTER = { limit: 150, textLimit: 4000 };
async function after(pageId, call, result) {
  try {
    current(call);
    const tab = await chrome.tabs.get(pageId);
    if (tab.status === 'loading' || tab.pendingUrl) await waitLoad(pageId, 10000);
    else await page(pageId, { kind: 'settle', quiet: 200, max: 2500 }).catch(() => sleep(250));
    const now = await chrome.tabs.get(pageId);
    if (now.status === 'loading') await waitLoad(pageId, 10000);
    current(call);
    return { ...result, after: await methods.snapshot({ pageId, ...AFTER }, call) };
  } catch (error) {
    if (error && error.code === 'stopped') throw error;
    return { ...result, after: null, note: 'The page could not be read after this action. Take a snapshot before continuing.' };
  }
}

async function waitLoad(pageId, timeout = 10000) {
  let finish, timer;
  const done = new Promise((resolve) => { finish = resolve; timer = setTimeout(resolve, timeout); });
  const onUpdated = (id, change) => { if (id === pageId && change.status === 'complete') finish(); };
  chrome.tabs.onUpdated.addListener(onUpdated);
  try {
    const now = await chrome.tabs.get(pageId).catch(() => null);
    if (now && now.status === 'complete') finish();
    await done;
  } finally { clearTimeout(timer); chrome.tabs.onUpdated.removeListener(onUpdated); }
}

const methods = {
  async pages({ query }, call) {
    const words = String(query || '').toLowerCase().split(/\s+/).filter(Boolean);
    const tabs = await chrome.tabs.query({ windowType: 'normal' });
    const matches = tabs.filter(tab => {
      if (tab.incognito || !/^https?:/.test(tab.url || '') || siteBlocked(tab.url)) return false;
      const text = (tab.title + ' ' + tab.url).toLowerCase();
      return words.every(w => text.includes(w));
    });
    return { pages: await Promise.all(matches.map(tab => info(tab, call.session))) };
  },
  async open({ url }, call) {
    const href = web(url);
    const id = await load(async () => {
      const tab = await chrome.tabs.create({ url: href, active: false });
      try {
        current(call);
        owners.set(tab.id, { session: call.session, client: call.client, expires: 0 });
        return tab;
      } catch (error) {
        chrome.tabs.remove(tab.id).catch(() => {});
        throw error;
      }
    });
    current(call);
    await group(id, call);
    await notice(id, call);
    return after(id, call, await info(await target(id), call.session));
  },
  async navigate({ pageId, url }, call) {
    const href = web(url);
    const tab = await target(pageId);
    if (link.checkPeer) await recheck(call);
    current(call);
    if (!owns(pageId, call.session) && (!call.session.snapshots.has(pageId) || tab.pendingUrl)) {
      throw fail('observe_first', 'Take a fresh snapshot before navigating a shared tab.');
    }
    invalidateOthers(pageId, call.session);
    call.session.snapshots.delete(pageId);
    await load(() => chrome.tabs.update(pageId, { url: href }));
    await notice(pageId, call);
    return after(pageId, call, await info(await target(pageId), call.session));
  },
  async snapshot({ pageId, offset, limit, textOffset, textLimit }, call) {
    const tab = await target(pageId);
    await notice(pageId, call);
    const snapshot = await page(pageId, { kind: 'snapshot', offset: offset || 0, limit: limit || 300, textOffset: textOffset || 0, textLimit: textLimit || 6000 });
    current(call);
    call.session.snapshots.set(pageId, new Set(snapshot.controls.map(c => c.uid)));
    return { ...(await info(tab, call.session)), ...snapshot };
  },
  async click({ pageId, uid }, call) {
    return after(pageId, call, await act(pageId, call, { kind: 'click', uid: String(uid) }));
  },
  async fill({ pageId, uid, value }, call) {
    return after(pageId, call, await act(pageId, call, { kind: 'fill', uid: String(uid), value: String(value ?? '') }));
  },
  // Fields in order, each with the same checks as fill. Never replay: on a
  // failure, say exactly what already happened and stop.
  async fill_form({ pageId, fields, submit }, call) {
    const filled = [];
    const list = Array.isArray(fields) ? fields : [];
    for (const [i, f] of list.entries()) {
      try {
        const r = await act(pageId, call, { kind: 'fill', uid: String(f.uid), value: String(f.value ?? '') }, 60);
        filled.push({ uid: String(f.uid), value: r.value });
      } catch (error) {
        const done = filled.length ? `Fields 1-${filled.length} (${filled.map(x => x.uid).join(', ')}) were filled; do not refill them. ` : 'Nothing was filled. ';
        throw fail(error.code || 'failed', `fill_form stopped at field ${i + 1} (${f.uid}): ${error.message || error.code}. ${done}${submit != null ? 'Submit was not clicked. ' : ''}Observe the page before continuing.`);
      }
    }
    let submitted = false;
    if (submit != null) {
      try {
        await act(pageId, call, { kind: 'click', uid: String(submit) }, 60);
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
  async key({ pageId, key }, call) {
    return after(pageId, call, await act(pageId, call, { kind: 'key', key: String(key) }));
  },
  async back({ pageId }, call) {
    const tab = await target(pageId);
    if (link.checkPeer) await recheck(call);
    current(call);
    if (!owns(pageId, call.session) && !call.session.snapshots.has(pageId)) {
      throw fail('observe_first', 'Take a fresh snapshot before using a shared tab.');
    }
    invalidateOthers(pageId, call.session);
    call.session.snapshots.delete(pageId);
    await page(pageId, { kind: 'history' });
    await sleep(80);
    await waitLoad(pageId, 8000);
    await notice(pageId, call);
    return after(pageId, call, await info(await target(pageId), call.session));
  },
  async reload({ pageId }, call) {
    const tab = await target(pageId);
    if (link.checkPeer) await recheck(call);
    current(call);
    if (!owns(pageId, call.session) && !call.session.snapshots.has(pageId)) {
      throw fail('observe_first', 'Take a fresh snapshot before using a shared tab.');
    }
    invalidateOthers(pageId, call.session);
    call.session.snapshots.delete(pageId);
    await chrome.tabs.reload(pageId);
    await sleep(80);
    await waitLoad(pageId, 8000);
    await notice(pageId, call);
    return after(pageId, call, await info(await target(pageId), call.session));
  },
  async screenshot({ pageId }, call) {
    const tab = await target(pageId);
    await notice(pageId, call);
    if (link.checkPeer) await recheck(call);
    current(call);
    const previous = await chrome.tabs.query({ windowId: tab.windowId, active: true })
      .then(list => list.find(t => t.id !== pageId) || null).catch(() => null);
    let data;
    try {
      if (!tab.active) {
        await chrome.tabs.update(pageId, { active: true });
        await sleep(140);
      }
      current(call);
      data = await chrome.tabs.captureVisibleTab(tab.windowId, { format: 'png' });
    } finally {
      if (previous) await chrome.tabs.update(previous.id, { active: true }).catch(() => {});
    }
    current(call);
    const fresh = await chrome.tabs.get(pageId).catch(() => tab);
    return { pageId, url: fresh.url || tab.url, title: fresh.title || tab.title, image: data.slice(data.indexOf(',') + 1) };
  },
  async close({ pageId }, call) {
    const owner = owners.get(pageId);
    const mine = owner && owner.session === call.session;
    const reclaim = owner && !owner.session && call.session.snapshots.has(pageId);
    if (!mine && !reclaim) throw fail('not_owned', 'Only the connection that opened a tab (or observed an orphaned one) can close it.');
    await chrome.tabs.remove(pageId);
    forgetTab(pageId);
    return { closed: pageId };
  },
};

// ---- Owner approval for sensitive actions. Anything but Allow fails closed. ----

function approve(session, details) {
  const id = crypto.randomUUID();
  return new Promise((resolve, reject) => {
    const entry = {
      session, details, windowId: null,
      settle(decision) { decision === 'allow' ? resolve() : reject(fail(decision)); },
    };
    approvals.set(id, entry);
    entry.timer = setTimeout(() => settleApproval(id, 'approval_timeout'), config?.approvalTimeoutMs || 45000);
    chrome.windows.create({ url: APPROVE + '#' + id, type: 'popup', width: 460, height: 360, focused: true })
      .then(async (win) => {
        entry.windowId = win.id;
        if (!approvals.has(id)) { chrome.windows.remove(win.id).catch(() => {}); return; }
        try { await chrome.windows.get(win.id); }
        catch { settleApproval(id, 'approval_dismissed'); }
      })
      .catch(() => settleApproval(id, 'approval_unavailable'));
  });
}

function settleApproval(id, decision) {
  const entry = approvals.get(id);
  if (!entry) return;
  approvals.delete(id);
  clearTimeout(entry.timer);
  if (entry.windowId != null && decision !== 'approval_dismissed') chrome.windows.remove(entry.windowId).catch(() => {});
  entry.settle(decision);
}

chrome.windows.onRemoved.addListener((windowId) => {
  for (const [id, entry] of approvals) if (entry.windowId === windowId) settleApproval(id, 'approval_dismissed');
});

// ---- Owner surfaces ----

chrome.runtime.onMessage.addListener((msg, sender, respond) => {
  if (sender.id !== chrome.runtime.id) return;
  const url = sender.url || '';
  const fromPopup = url.startsWith(POPUP);
  const fromApprove = url.startsWith(APPROVE);
  const fromPage = !!sender.tab && /^https?:/.test(url);
  switch (msg?.type) {
    case 'stop':
      if (!fromPopup && !fromPage) return;
      stop(fromPopup ? 'popup' : msg.via === 'esc' ? 'esc' : 'page').then(() => respond({ ok: true }));
      return true;
    case 'resume':
      if (fromPopup && link.connected && link.paired === 'this') {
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
    case 'status':
      if (!fromPopup) return;
      connect().then(() => respond({ ...link, active: activity(), version: VERSION }));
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
        const payload = { action, agent: client };
        if (action === 'set') payload.color = msg.color;
        const reply = await hostColor(payload);
        if (!reply?.ok || !GROUP_COLORS.includes(reply.color)) {
          respond({ ok: false, code: reply?.code || 'unavailable' });
          return;
        }
        colors.set(colorKey(client), { color: reply.color, custom: reply.custom === true });
        await recolorGroups();
        badge();
        respond({ ok: true, color: reply.color, custom: reply.custom === true });
      })();
      return true;
    }
    case 'approval':
      if (fromApprove) {
        const entry = approvals.get(msg.id);
        respond(entry ? { ...entry.details, timeoutMs: config?.approvalTimeoutMs || 45000 } : null);
      }
      return;
    case 'decide':
      if (fromApprove) settleApproval(msg.id, msg.allow === true ? 'allow' : 'owner_declined');
      respond({ ok: true });
      return;
  }
});

chrome.runtime.onStartup.addListener(connect);
chrome.runtime.onInstalled.addListener(connect);
chrome.alarms.create('connect', { periodInMinutes: 0.5 });
chrome.alarms.onAlarm.addListener((alarm) => { if (alarm.name === 'connect') connect(); });
connect();

// ---- Runs inside the page's isolated world. Must be self-contained. ----

function pageAction(a) {
  const S = globalThis.__keebzy || (globalThis.__keebzy = {
    doc: Math.random().toString(36).slice(2, 8), n: 0, ids: new Map(), uids: new WeakMap(), host: null, timer: 0,
  });
  const clean = (s) => String(s ?? '').replace(/\s+/g, ' ').trim().slice(0, 300);
  const autocomplete = el => el.getAttribute('autocomplete') || '';
  const field = el => el.matches('input,textarea,select,[role=textbox],[role=combobox]') || el.isContentEditable;
  const view = (node) => (node && node.ownerDocument && node.ownerDocument.defaultView) || window;
  // Collect text without falling back to the contents of nested editors or
  // option lists. A value can otherwise leak through a label or page text.
  const safeText = (root, limit=300) => {
    if (!root || root.closest('textarea,select,[contenteditable],[role=textbox],[role=combobox]')) return '';
    if (!root.querySelector('textarea,select,[contenteditable],[role=textbox],[role=combobox]')) return root.innerText || '';
    const owner = root.ownerDocument || root;
    const walker = owner.createTreeWalker(root, NodeFilter.SHOW_ELEMENT | NodeFilter.SHOW_TEXT, {
      acceptNode(node) {
        if (node.nodeType === Node.TEXT_NODE) return NodeFilter.FILTER_ACCEPT;
        if (field(node) || node.matches('script,style,template,noscript,[hidden],[inert]') ||
            view(node).getComputedStyle(node).display === 'none') return NodeFilter.FILTER_REJECT;
        return NodeFilter.FILTER_SKIP;
      }
    });
    let value = '', node;
    while (value.length <= limit && (node = walker.nextNode())) {
      const parent = node.parentElement || root;
      if (view(parent).getComputedStyle(parent).visibility === 'visible') {
        const part = node.textContent.replace(/\s+/g, ' ').trim();
        if (part) value += (value ? ' ' : '') + part.slice(0, limit + 1);
      }
    }
    return value;
  };
  // Never use typed text as a field's name.
  const label = (el) => {
    const scope = el.getRootNode ? el.getRootNode() : null;
    const byId = (id) => (scope && scope.getElementById ? scope.getElementById(id) : el.ownerDocument.getElementById(id));
    const ids = el.getAttribute('aria-labelledby');
    if (ids) {
      const text = clean(ids.split(/\s+/).map((id) => safeText(byId(id))).join(' '));
      if (text) return text;
    }
    const named = clean(el.getAttribute('aria-label')) || clean(safeText(el.labels?.[0]));
    if (named) return named;
    if (el instanceof HTMLInputElement && ['submit', 'reset', 'button'].includes(el.type) && el.value) return clean(el.value);
    if (!field(el)) {
      const text = clean(safeText(el));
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
  const review = (el, kind) => {
    const identity = JSON.stringify([location.href, kind, el.localName, el.type, label(el), el.form?.action, el.formAction]);
    if (!a.approved) return { approval: kind, review: identity, origin: location.origin };
    if (a.approved !== identity) return { error: 'target_changed', message: 'The reviewed control changed. Observe again.' };
  };
  const role = (el) => {
    const explicit = el.getAttribute('role');
    if (explicit) return explicit;
    if (el.localName === 'a') return 'link';
    if (el.localName === 'button' || el.localName === 'summary') return 'button';
    if (el.localName === 'select') return 'combobox';
    if (el.localName === 'input') {
      return { checkbox: 'checkbox', radio: 'radio', submit: 'button', button: 'button', reset: 'button', image: 'button', search: 'searchbox', range: 'slider' }[el.type] || 'textbox';
    }
    return 'textbox';
  };
  const visible = (el) => el.isConnected && el.getClientRects().length > 0 &&
    !el.closest('[hidden],[inert],[aria-hidden=true]') && view(el).getComputedStyle(el).visibility === 'visible' && view(el).getComputedStyle(el).display !== 'none';
  const find = (uid) => {
    const el = S.ids.get(uid)?.deref();
    return el?.isConnected ? el : null;
  };
  const stale = { error: 'stale_uid', message: 'That control is gone or the page changed. Take a new snapshot.' };
  const stopNow = (via) => chrome.runtime.sendMessage({ type: 'stop', via }).catch(() => {});

  const arm = () => {
    clearTimeout(S.timer);
    S.timer = setTimeout(() => { S.host.style.setProperty('display', 'none', 'important'); }, 15000);
  };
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
  const pointAt = (uid) => {
    const root = S.host?.shadowRoot;
    if (!root) return null;
    const pointer = root.querySelector('svg.pointer');
    if (!pointer) return null;
    const el = find(uid);
    const r = el?.getBoundingClientRect();
    const offset = el ? frameOffset(el.ownerDocument) : { x: 0, y: 0 };
    const left = (r?.left ?? 0) + offset.x, top = (r?.top ?? 0) + offset.y;
    if (r && r.bottom > 0 && r.top < innerHeight && r.right > 0 && r.left < innerWidth) {
      const x = Math.max(0, Math.min(innerWidth - 25, left + r.width / 2));
      const y = Math.max(0, Math.min(innerHeight - 28, top + r.height / 2));
      const bar = root.querySelector('.bar');
      bar.style.top = y < 76 ? 'auto' : '12px';
      bar.style.bottom = y < 76 ? '12px' : 'auto';
      pointer.style.display = 'block';
      pointer.style.transform = 'translate(' + x + 'px,' + y + 'px)';
      return { x: x + 12, y: y + 14 };
    }
    pointer.style.display = 'none';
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
  if (a.kind === 'extend' || a.kind === 'dismiss') {
    if (S.host && S.token === a.token) {
      if (a.kind === 'extend') arm();
      else {
        clearTimeout(S.timer);
        S.host.style.setProperty('display', 'none', 'important');
        S.token = null;
      }
    }
    return { ok: true };
  }
  if (a.kind === 'notice') {
    S.token = a.token;
    if (!S.host) {
      const host = document.createElement('keebzy-notice');
      host.style.cssText = 'all:initial!important;position:fixed!important;z-index:2147483647!important;inset:0!important;pointer-events:none!important;';
      const root = host.attachShadow({ mode: 'open' });
      const style = document.createElement('style');
      style.textContent = `
        .edge { position:fixed; inset:0; box-shadow:inset 0 0 0 2px #e3c98f,inset 0 0 18px #e3c98f60; animation:edge .35s ease-out both; }
        .bar { position:fixed; top:12px; left:50%; transform:translateX(-50%); max-width:calc(100vw - 32px);
          display:flex; gap:10px; align-items:center; font:13px/1.3 Inter,"Segoe UI",system-ui,sans-serif; color:#f0f6fc;
          background:linear-gradient(#191e26,#0c1016); border-radius:14px; padding:8px 9px 8px 13px;
          box-shadow:0 8px 26px #01040970,inset 0 0 0 1px #ffffff1c; white-space:nowrap; }
        .bar::before { content:""; border-radius:50%; width:19px; height:19px; flex:none;
          background:radial-gradient(ellipse 2px 4px at 36% 55%,#241b12 90%,transparent),
            radial-gradient(ellipse 2px 4px at 64% 55%,#241b12 90%,transparent),
            radial-gradient(circle at 40% 22%,#fff6de,#e4bd75 62%,#85612c);box-shadow:0 0 11px #e3c98f60; }
        .brand { display:flex; align-items:center; flex:none; }
        .brand svg { display:block; width:auto; height:20px; overflow:visible; }
        .who { border-left:1px solid #ffffff25; padding-left:10px; text-overflow:ellipsis; overflow:hidden; color:#e9d7af; unicode-bidi:isolate; }
        button { pointer-events:auto; font:600 12px/1.25 Inter,"Segoe UI",system-ui; border:0; border-radius:8px; padding:7px 10px; color:#18150f;
          background:linear-gradient(#f9e8c1,#d5b06e); cursor:pointer; }
        kbd { margin-left:6px; font:11px system-ui; opacity:.7 }
        svg.pointer { position:fixed; left:0; top:0; overflow:visible; display:none; filter:drop-shadow(0 1px 3px #100d0980) drop-shadow(0 0 7px #e3c98fa8) }
        .ripple { position:fixed; width:26px; height:26px; margin:-13px 0 0 -13px; border-radius:50%; border:2px solid #f3d391;
          box-shadow:0 0 16px #e3c98fc4; pointer-events:none; animation:ripple .5s cubic-bezier(.2,.7,.3,1) forwards; }
        @media(prefers-reduced-motion:no-preference) {
          .bar { animation:slide .26s cubic-bezier(.2,.8,.3,1) both; }
          svg.pointer { transition:transform .26s cubic-bezier(.2,.8,.3,1) } svg.pointer path { animation:float 2.6s ease-in-out infinite }
        }
        @keyframes slide { from { transform:translate(-50%,-12px); opacity:0 } to { transform:translate(-50%,0); opacity:1 } }
        @keyframes edge { from { opacity:0 } to { opacity:1 } }
        @keyframes ripple { from { transform:scale(.25); opacity:.95 } to { transform:scale(2.2); opacity:0 } }
        @keyframes float { 50% { transform:translate(1px,1px) rotate(2deg) } }
        @media(max-width:380px) { .brand,kbd { display:none } }
        @media print { :host{display:none!important} }`;
      const edge = document.createElement('div');
      edge.className = 'edge';
      const pointer = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
      pointer.setAttribute('class', 'pointer');
      pointer.setAttribute('viewBox', '0 0 20 22');
      pointer.setAttribute('width', '25');
      pointer.setAttribute('height', '28');
      pointer.setAttribute('aria-hidden', 'true');
      pointer.innerHTML = '<defs><linearGradient id="gold" x2=".4" y2="1"><stop stop-color="#fffbed"/><stop offset="1" stop-color="#dbad59"/></linearGradient></defs>' +
        '<path fill="url(#gold)" stroke="#392913" stroke-width="1" d="M.82 3.58C.3 1.28 1.53 .42 3.52 1.69L17.04 9.31C18.87 10.35 18.75 12.63 16.71 13.2C14.19 13.87 11.85 13.68 10.54 14.59C9.23 15.51 8.62 17.77 7.13 19.92C5.89 21.64 3.71 20.96 3.36 18.89Z"/>';
      addEventListener('scroll', () => { pointer.style.display = 'none'; }, true);
      addEventListener('resize', () => { pointer.style.display = 'none'; });
      root.append(edge, pointer);
      const bar = document.createElement('div');
      bar.className = 'bar';
      bar.setAttribute('role', 'status');
      const brand = document.createElement('span');
      brand.className = 'brand';
      brand.setAttribute('role', 'img');
      brand.setAttribute('aria-label', 'Keebzy');
      brand.innerHTML = '<svg xmlns="http://www.w3.org/2000/svg" viewBox="-16 2 700 252" width="700" height="252" aria-hidden="true" focusable="false">' +
        '<defs><linearGradient id="keebzy-gilt" gradientUnits="userSpaceOnUse" x1="10" y1="40" x2="624" y2="205"><stop stop-color="#fbeacb"/><stop offset=".24" stop-color="#f0d19f"/><stop offset=".48" stop-color="#e6c086"/><stop offset=".72" stop-color="#f9e2b5"/><stop offset="1" stop-color="#dcb275"/></linearGradient>' +
        '<filter id="keebzy-glow" x="-15%" y="-25%" width="130%" height="150%"><feGaussianBlur stdDeviation="10"/></filter>' +
        '<g id="keebzy-lettering" transform="translate(38 0) skewX(-11)" fill="url(#keebzy-gilt)">' +
        '<path d="M0 184V35Q0 31 4 30L22 23Q24 22 24 25L23 137L84 79Q86 77 89 77H101Q104 77 102 80L54 124C74 129 76 176 97 176Q102 176 106 174L108 179Q101 187 89 187C60 187 57 136 42 135L23 153V181Q23 184 20 184L2 186Q0 186 0 184Z"/>' +
        '<path fill-rule="evenodd" d="M135 141C135 164 144 176 163 176C181 176 198 165 217 143L220 151C204 172 182 188 157 188C127 188 111 170 111 142C111 105 138 74 174 74C195 74 207 84 207 100C207 124 178 136 135 141Z M135 133C165 129 186 118 186 98C186 88 181 82 172 82C154 82 139 104 135 133Z"/>' +
        '<path fill-rule="evenodd" d="M239 141C239 164 248 176 267 176C283 176 296 168 307 156L312 161C300 177 281 188 261 188C231 188 215 170 215 142C215 105 242 74 278 74C299 74 311 84 311 100C311 124 282 136 239 141Z M239 133C269 129 290 118 290 98C290 88 285 82 276 82C258 82 243 104 239 133Z"/>' +
        '<path fill-rule="evenodd" d="M325 137V35Q325 31 329 30L347 23Q349 22 349 25L348 98C358 82 372 74 389 74C414 74 429 93 429 121C429 162 401 188 367 188C340 188 325 171 325 137Z M348 145C348 166 355 180 371 180C392 180 405 151 405 119C405 98 398 86 383 86C364 86 348 109 348 137Z"/>' +
        '<path d="M449 79Q450 77 453 77H529Q535 77 531 82L460 173C486 170 507 184 524 160L529 163Q519 187 501 187C482 187 463 181 435 186Q429 187 432 181L503 89C479 91 461 81 446 100L441 98Z"/>' +
        '<path d="M544 86Q544 82 548 81L566 75Q568 74 568 77L567 149C567 165 572 175 585 175C605 175 620 152 620 128V86Q620 82 624 81L642 75Q644 74 644 77L643 175C643 216 622 237 583 237C565 237 549 231 541 223L551 209Q564 228 585 228C607 228 620 211 620 182V161C609 179 594 188 576 188C554 188 544 175 544 151Z"/>' +
        '</g></defs><use href="#keebzy-lettering" opacity=".22" filter="url(#keebzy-glow)"/>' +
        '<use href="#keebzy-lettering" style="filter:drop-shadow(0 0 12px rgba(242,199,127,.18))"/></svg>';
      const who = document.createElement('span');
      who.className = 'who';
      const button = document.createElement('button');
      button.type = 'button';
      button.textContent = 'Stop';
      const kbd = document.createElement('kbd');
      kbd.textContent = 'Esc';
      button.append(kbd);
      // Only a real click or key from the owner counts. Page scripts can't fake isTrusted.
      button.addEventListener('click', (e) => { if (e.isTrusted) stopNow('page'); });
      addEventListener('keydown', (e) => {
        if (e.isTrusted && e.key === 'Escape' && S.host?.isConnected && S.host.style.display !== 'none' && !S.stopped) stopNow('esc');
      }, true);
      bar.append(brand, who, button);
      root.append(style, bar);
      S.host = host;
    }
    if (!S.host.isConnected) document.documentElement.append(S.host);
    S.stopped = a.state === 'stopped';
    const root = S.host.shadowRoot;
    root.querySelector('.who').textContent = S.stopped ? 'Stopped' : a.label + ' is working';
    root.querySelector('button').style.display = S.stopped ? 'none' : '';
    S.host.style.setProperty('display', 'block', 'important');
    arm();
    return { ok: true };
  }

  if (a.kind === 'snapshot') {
    const selector = 'a[href],button,input:not([type=hidden]),select,textarea,summary,[role=button],[role=link],[role=checkbox],[role=radio],[role=tab],[role=menuitem],[role=switch],[role=option],[contenteditable=""],[contenteditable=true]';
    // Open shadow roots and same-origin frames are visible to the page itself,
    // so include them. Cross-origin frames remain outside this isolated world.
    const scopes = [document];
    for (let i = 0; i < scopes.length && scopes.length < 200; i++) {
      const scope = scopes[i];
      let nodes = [];
      try { nodes = scope.querySelectorAll('*'); } catch {}
      if (nodes.length > 4000) continue;
      for (const node of nodes) {
        if (node.shadowRoot && node.localName !== 'keebzy-notice') scopes.push(node.shadowRoot);
        if (node.localName === 'iframe') {
          try { if (node.contentDocument) scopes.push(node.contentDocument); } catch {}
        }
      }
    }
    const offset = Math.max(0, Number(a.offset) || 0);
    const limit = Math.max(1, Math.min(300, Number(a.limit) || 300));
    const controls = [];
    let index = 0, more = false;
    outer: for (const scope of scopes) {
      let matches = [];
      try { matches = scope.querySelectorAll(selector); } catch { continue; }
      for (const el of matches) {
        if (!visible(el)) continue;
        if (index >= offset && controls.length >= limit) { more = true; break outer; }
        if (index >= offset) {
          let uid = S.uids.get(el);
          if (!uid) {
            uid = S.doc + '-' + ++S.n;
            S.uids.set(el, uid);
            S.ids.set(uid, new WeakRef(el));
          }
          const control = { uid, role: role(el), name: label(el) };
          if (el.disabled || el.getAttribute('aria-disabled') === 'true') control.disabled = true;
          if (el instanceof HTMLInputElement && ['checkbox', 'radio'].includes(el.type)) control.checked = el.checked;
          else if (el instanceof HTMLSelectElement) control.value = hidden(el) ? '(hidden)' : clean(el.selectedOptions[0]?.label);
          else if (el.matches('input,textarea')) control.value = hidden(el) ? (el.value ? '(hidden)' : '') : clean(el.value);
          if (payment(el)) control.sensitive = 'payment';
          else if (secret(el)) control.sensitive = 'private';
          controls.push(control);
        }
        index++;
      }
    }
    const textOffset = Math.max(0, Number(a.textOffset) || 0);
    const textLimit = Math.max(100, Math.min(20000, Number(a.textLimit) || 6000));
    const wanted = textOffset + textLimit + 1;
    let combined = '';
    for (const scope of scopes) {
      const root = scope === document ? document.body : (scope.body || scope.documentElement || scope);
      if (!root) continue;
      try { combined += (combined ? ' ' : '') + safeText(root, wanted); } catch {}
      if (combined.length > wanted) break;
    }
    const text = combined.replace(/\s+/g, ' ').trim();
    const slice = text.slice(textOffset, textOffset + textLimit);
    const textTruncated = text.length > textOffset + textLimit;
    return { text: slice, textTruncated, nextTextOffset: textTruncated ? textOffset + textLimit : null, controls, controlsTruncated: more, nextOffset: more ? offset + controls.length : null };
  }

  if (a.kind === 'point') {
    const el = find(a.uid);
    if (!el) return stale;
    if (!visible(el)) return { error: 'not_visible', message: 'That control is not visible. Take a new snapshot.' };
    el.scrollIntoView({ block: 'center', inline: 'center' });
    pointAt(a.uid);
    let animate = true;
    try { animate = !window.matchMedia('(prefers-reduced-motion: reduce)').matches; } catch {}
    return { ok: true, animate };
  }

  if (a.kind === 'settle') {
    // Resolve once the page has been quiet for `quiet` ms, or after `max` ms.
    // Keebzy's own notice and pointer do not count as page changes.
    return new Promise((resolve) => {
      const started = Date.now();
      let timer = 0, finished = false;
      const done = () => { if (finished) return; finished = true; clearTimeout(timer); observer.disconnect(); resolve({ ok: true, ms: Date.now() - started }); };
      const observer = new MutationObserver((records) => {
        if (records.every(r => r.target === S.host || r.target?.localName === 'keebzy-notice')) return;
        clearTimeout(timer);
        timer = setTimeout(done, a.quiet || 200);
      });
      observer.observe(document.documentElement || document, { subtree: true, childList: true, characterData: true, attributes: true });
      timer = setTimeout(done, a.quiet || 200);
      setTimeout(done, a.max || 2500);
    });
  }

  if (a.kind === 'history') {
    history.back();
    return { ok: true };
  }

  if (a.kind === 'click') {
    const el = find(a.uid);
    if (!el) return stale;
    if (!visible(el)) return { error: 'not_visible', message: 'That control is not visible. Take a new snapshot.' };
    if (el.disabled || el.getAttribute('aria-disabled') === 'true') return { error: 'disabled', message: 'That control is disabled.' };
    const button = el.closest('button,input,[role=button]') || el;
    const form = button.form || button.closest('form');
    const checkout = /^(?:pay|place order|buy now|(?:confirm|submit|complete) (?:payment|purchase|order))\b/i.test(label(button));
    const submit = ['submit', 'image'].includes(button.type) && form &&
      ([...form.elements].some(payment) || [...form.querySelectorAll('[contenteditable],[role=textbox]')].some(payment));
    if (submit || checkout) {
      const pending = review(button, 'payment_submit');
      if (pending) return pending;
    } else if (a.approved) return stale;
    el.scrollIntoView({ block: 'center', inline: 'center' });
    el.focus?.({ preventScroll: true });
    const pt = pointAt(a.uid);
    ripple(pt);
    el.click();
    return { ok: true };
  }

  if (a.kind === 'fill') {
    const el = find(a.uid);
    if (!el) return stale;
    if (el.disabled || el.readOnly) return { error: 'read_only', message: 'That field cannot be edited.' };
    const notify = () => {
      el.dispatchEvent(new Event('input', { bubbles: true }));
      el.dispatchEvent(new Event('change', { bubbles: true }));
    };
    const isPayment = payment(el);
    if (!isPayment && secret(el)) return { error: 'owner_input_required', message: 'Ask the owner to enter this private value directly.' };
    if (isPayment) {
      const pending = review(el, 'payment_field');
      if (pending) return pending;
    } else if (a.approved) return stale;
    el.scrollIntoView({ block: 'center', inline: 'center' });
    if (el instanceof HTMLSelectElement) {
      const option = [...el.options].find((o) => o.label === a.value || o.value === a.value);
      if (!option) return { error: 'no_option', message: 'No option has that exact label or value.' };
      el.value = option.value;
      notify();
      return { ok: true, value: isPayment ? '(hidden)' : clean(option.label) };
    }
    const text = el instanceof HTMLTextAreaElement || (el instanceof HTMLInputElement &&
      !['checkbox', 'radio', 'file', 'submit', 'button', 'reset', 'image', 'range', 'color', 'hidden'].includes(el.type));
    if (!text && !el.isContentEditable) return { error: 'not_editable', message: 'That control does not take text.' };
    el.focus({ preventScroll: false });
    pointAt(a.uid);
    if (el.isContentEditable) el.textContent = a.value;
    else Object.getOwnPropertyDescriptor((el instanceof HTMLTextAreaElement ? HTMLTextAreaElement : HTMLInputElement).prototype, 'value').set.call(el, a.value);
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
    let target = document.activeElement;
    try { if (target && target.localName === 'iframe' && target.contentDocument?.activeElement) target = target.contentDocument.activeElement; } catch {}
    target = target || document.body;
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
    const down = new KeyboardEvent('keydown', init);
    const allowed = target.dispatchEvent(down);
    if (allowed && spec.key.length === 1) target.dispatchEvent(new KeyboardEvent('keypress', init));
    target.dispatchEvent(new KeyboardEvent('keyup', init));
    return { ok: true, key: spec.key };
  }

  return { error: 'unknown_action' };
}
