'use strict';
const id = location.hash.slice(1);
const actions = {
  payment_field: 'enter payment details',
  payment_submit: 'submit a payment form',
  commitment: 'perform a potentially consequential action',
};
const $ = id => document.getElementById(id);
const actionsEl = document.querySelector('.actions');
let expiresAt = 0;

function decide(allow) {
  if (actionsEl.hidden) return;
  actionsEl.hidden = true;
  chrome.runtime.sendMessage({ type:'decide', id, allow:allow && Date.now() < expiresAt });
}

function countdown() {
  if (actionsEl.hidden) return;
  const left = Math.max(0, Math.ceil((expiresAt - Date.now()) / 1000));
  $('expires').textContent = left ? `Denied in ${left}s if you wait, or immediately if you close this window.` : 'Request expired.';
  if (!left) actionsEl.hidden = true;
}

chrome.runtime.sendMessage({ type:'approval', id }).then(details => {
  if (!details || !details.origin || !Number.isFinite(details.expiresAt) || details.expiresAt <= Date.now()) {
    $('what').textContent = 'This request has already ended.';
    return;
  }
  const agent = document.createElement('bdi');
  agent.textContent = details.client;
  agent.style.setProperty('--dot', details.color);
  $('what').replaceChildren(agent, ' wants to ' + (actions[details.kind] || 'take a sensitive action') + '.');
  $('source').textContent = details.origin;
  $('destination').textContent = details.destination || details.origin;
  $('sourceLabel').hidden = $('source').hidden = $('source').textContent === $('destination').textContent;
  $('sites').hidden = false;
  expiresAt = details.expiresAt;
  actionsEl.hidden = false;
  countdown();
});

for (const [button, allow] of [['allow',true], ['deny',false]]) {
  $(button).addEventListener('click', event => {
    if (event.isTrusted) decide(allow);
  });
}
document.addEventListener('keydown', event => {
  if (!event.isTrusted || actionsEl.hidden || event.repeat || event.ctrlKey || event.altKey || event.metaKey) return;
  if (event.key === 'y' || event.key === 'Y') decide(true);
  else if (event.key === 'n' || event.key === 'N') decide(false);
});
setInterval(countdown, 250);
