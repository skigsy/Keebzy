'use strict';
const id = location.hash.slice(1);
const actions = {
  payment_field: 'enter payment details',
  payment_submit: 'submit a payment form',
  commitment: 'perform a potentially consequential action',
};
let expiresAt = 0;
const actionsEl = document.querySelector('.actions');

function decide(allow) {
  if (actionsEl.hidden) return;
  actionsEl.hidden = true;
  chrome.runtime.sendMessage({ type: 'decide', id, allow });
}

chrome.runtime.sendMessage({ type: 'approval', id }).then((details) => {
  if (!details) {
    document.getElementById('what').textContent = 'This request has already ended.';
    actionsEl.hidden = true;
    document.getElementById('expires').textContent = '';
    return;
  }
  const action = actions[details.kind] || 'take a sensitive action';
  actionsEl.hidden = false;
  document.getElementById('what').textContent = `${details.client} wants to ${action} on ${details.origin}.`;
  expiresAt = Date.now() + (details.timeoutMs || 45000);
});

for (const [button, allow] of [['allow', true], ['deny', false]]) {
  document.getElementById(button).addEventListener('click', (event) => {
    if (!event.isTrusted) return;
    decide(allow);
  });
}
document.addEventListener('keydown', (event) => {
  if (!event.isTrusted || actionsEl.hidden) return;
  if (event.key === 'y' || event.key === 'Y') decide(true);
  else if (event.key === 'n' || event.key === 'N') decide(false);
});
setInterval(() => {
  if (!expiresAt || actionsEl.hidden) return;
  const left = Math.max(0, Math.ceil((expiresAt - Date.now()) / 1000));
  document.getElementById('expires').textContent = `Closing this window or waiting ${left}s counts as Deny. Press Y to allow or N to deny.`;
}, 250);
