'use strict';
// One frozen selection per view. A late request never joins a bulk decision.
// Both views address the worker by opaque request ID. No page can choose it.
const reviewPanel=document.getElementById('reviews');
let shown=[], priorReview='';
const node=(type,text,cls='')=>{
  const el=document.createElement(type);
  if (text) el.textContent=text;
  if (cls) el.className=cls;
  return el;
};
async function sendDecision(ids,decision) {
  await chrome.runtime.sendMessage({type:'decide',ids,decision});
  await refresh();
}
function choice(text,ids,decision,cls='') {
  const b=node('button',text,cls);
  b.type='button';
  b.dataset.choice=decision;
  b.onclick=event=>{if (event.isTrusted) sendDecision(ids,decision)};
  return b;
}
function renderReviews(reviews=[]) {
  const stamp=JSON.stringify(reviews);
  if (stamp===priorReview) return;
  priorReview=stamp;
  const ids=reviews.filter(r=>!r.active).map(r=>r.id);
  shown=shown.filter(id=>ids.includes(id));
  if (!shown.length) shown=ids;
  const frozen=shown.slice();
  const expanded=new Set([...reviewPanel.querySelectorAll('details[open]')].map(el=>el.dataset.id));
  const scroll=reviewPanel.scrollTop;
  reviewPanel.replaceChildren();
  reviewPanel.hidden=!reviews.length;
  if (!reviews.length) return;
  const head=node('div',null,'section-title');
  head.append(node('b','Permissions'),node('small',ids.length+' waiting'));
  reviewPanel.append(head);
  if (frozen.length>1)
    reviewPanel.append(choice('Allow all pending · '+frozen.length+' requests',frozen,'once','primary bulk'));
  if (ids.length>frozen.length) {
    const more=node('button','Refresh · '+(ids.length-frozen.length)+' new','bulk');
    more.onclick=()=>{shown=ids;priorReview='';renderReviews(reviews)};
    reviewPanel.append(more);
  }
  for (const id of [...frozen,...reviews.filter(r=>r.active).map(r=>r.id)]) {
    const item=reviews.find(r=>r.id===id);
    const box=node('article',null,'request');
    box.dataset.id=id;
    const names=item.items||[];
    const action={payment_field:'enter payment details',payment_submit:'submit a payment form'}[item.kind] ||
      (item.action ? item.action.slice(0,1).toLowerCase()+item.action.slice(1) : 'perform a consequential action');
    const title=node('p');
    const agent=node('bdi',item.client);
    agent.style.setProperty('--dot',item.color);
    title.append(agent,item.active?' · '+action:' wants to '+action+'.');
    if (names.length>1 && item.remaining>1) {
      const operation=action.match(/delete|archive|export/i)?.[0];
      if (operation) title.replaceChildren(agent,' · '+operation[0].toUpperCase()+operation.slice(1)+' '+names.length+' '+(item.collection||'items')+'?');
    }
    const target=node('div',null,'destination');
    for (const value of new Set([item.origin,item.destination,item.profile,item.item])) {
      if (value) target.append(node('bdi',value));
    }
    box.append(title,target);
    if (names.length) {
      const details=node('details');
      details.dataset.id=id;
      details.open=expanded.has(id);
      details.append(node('summary',names.length+' '+(item.collection||'items')));
      const list=node('ol');
      for (const name of names) list.append(node('li',name));
      details.append(list);
      box.append(details);
    }
    const actions=node('div',null,'actions');
    if (item.active) {
      actions.append(node('span',item.completed+' done · '+item.remaining+' left'+(item.uncertain?' · Verify result':'')),
        choice('Revoke',[id],'revoke'));
    } else {
      actions.append(choice('Decline',[id],'deny'),choice('Allow once',[id],'once','primary'));
      if (names.length>1 && item.remaining>1)
        box.append(choice('Allow all · '+names.length+' '+(item.collection||'items'),[id],'all','primary bulk'));
    }
    box.append(actions);
    reviewPanel.append(box);
  }
  reviewPanel.scrollTop=scroll;
}
document.addEventListener('keydown',event=>{
  if (!event.isTrusted || event.repeat || event.altKey || event.ctrlKey || event.metaKey || event.target.closest('input,select,textarea')) return;
  if (event.key==='Escape') chrome.runtime.sendMessage({type:'stop'});
  if (shown.length===1 && /^(y|n)$/i.test(event.key)) sendDecision([shown[0]],event.key.toLowerCase()==='y'?'once':'deny');
});
