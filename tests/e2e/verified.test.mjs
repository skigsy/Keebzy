import test from 'node:test';
import assert from 'node:assert/strict';
import {executeVerified,view,readWindow,signature} from '../../integrations/cua/verified.mjs';
const target={pid:8,window_id:9};
const raw=(elements=[])=>({...target,snapshot_id:'s',elements_complete:true,window_title:'Work',app_name:'app',elements});
const button=label=>({role:'Button',label,enabled:true});
const step={action:'click',role:'Button',name:'Next',expect:{role:'Button',name:'Ready'}};
const fill={action:'fill',role:'Edit',name:'City',value:'Paris'};
const city=value=>({role:'Edit',label:'City',enabled:true,is_password:false,value});
test('a fill without a click waits for the value without resending it',async()=>{
 let reads=0,sent=0;
 const result=await executeVerified([fill],{
  async act(){sent++},
  async read(){return view(raw([city(++reads===3?'Paris':'')]))}
 });
 assert.deepEqual([result.verified,reads,sent],[1,3,1]);
});
test('one edit can enable the observed final button, even after a delayed readback',async()=>{
 for(const scenario of ['immediate','late','button first','replaced','unrelated','duplicate','wrong value','cancelled']){
  let reads=0;
  const sent=[],cancel=new AbortController();
  const result=executeVerified([fill,step],{
   async act(target,s){sent.push([s.action,target.token])},
   async read(){
    const edited=sent.length>0;
    if(edited)reads++;
    const enabled=edited&&(scenario!=='late'||reads>=3);
    const value=edited&&(!['late','button first'].includes(scenario)||reads>=2)?(scenario==='wrong value'?'London':'Paris'):'';
    const next={...button('Next'),enabled,element_index:edited&&scenario==='replaced'?7:2,element_token:'next'+reads};
    const fields=[{...city(value),element_token:'city'},next,button('Help')];
    if(edited&&scenario==='unrelated')fields[2].enabled=false;
    if(edited&&scenario==='duplicate')fields.push(next);
    if(edited&&scenario==='cancelled')cancel.abort(Error('stopped'));
    if(sent.length===2)fields.push(button('Ready'));
    return view(raw(fields));
   }
  },cancel.signal);
  const expected={immediate:'next1',late:'next3','button first':'next2'}[scenario];
  if(expected){
   assert.equal((await result).verified,2);
   assert.deepEqual(sent,[['fill','city'],['click',expected]]);
  }else{
   await assert.rejects(result);
   assert.deepEqual(sent,[['fill','city']]);
   assert.equal(reads,1);
  }
 }
});
test('a disabled button alone or an unchanged fill cannot trigger input',async()=>{
 for(const steps of [[step],[fill,step]]){
  let sent=0;
  await assert.rejects(executeVerified(steps,{
   async read(){return view(raw([city('Paris'),{...button('Next'),enabled:false}]))},
   async act(){sent++}
  }),/disabled/i);
  assert.equal(sent,0);
 }
});
test('readback ignores renewed tokens but catches unrelated changes before the next action',async()=>{
 const other={...city('One'),label:'Street',element_token:'old'};
 for(const change of [{checked:true},{selected:true},{expanded:true},{value:'Two'},{enabled:false},
    {is_password:true},{label:'Region'},{role:'Button'},{depth:2},{frame:[0,0,42,10]}]){
  const fresh={...other,element_token:'new'};
  const digest=x=>signature(view(raw([x])));
  assert.equal(digest(other),digest(fresh));
  assert.notEqual(digest(other),digest({...fresh,...change}));
  const sent=[];
  await assert.rejects(executeVerified([fill,step],{
   async read(){return view(raw([city(sent.length?'Paris':''),button('Next'),sent.length?{...fresh,...change}:other]))},
   async act(_,s){sent.push(s.action)}
  }),/Step 1 effect uncertain.*Unexpected form change/);
  assert.deepEqual(sent,['fill']);
 }
});
test('a large order form can revalidate Next between edits without losing the selected window',async()=>{
 const edits=['Company','Contact','Street','City','Region','Postcode','Notes'].map((name,i)=>({...fill,name,value:'entry '+i}));
 for(const fault of [null,'sibling','replaced','overwritten','duplicate','unrelated','stopped']){
  const sent=[],limits=[],cancel=new AbortController();
  let checks=0;
  const plan=executeVerified([...edits,step],{
   async act(item,s){
    assert.equal(item.token,s.name+limits.length,'each dispatch uses its latest token');
    sent.push(s.name);
   },
   async read(){
    const state=await readWindow(async(_,args)=>{
     limits.push(args.max_elements);
     assert.equal(args.query,undefined);
     const last=sent.length===edits.length;
     if(last)checks++;
     // Next briefly disables after Street. Notes appears one read before Next is ready.
     const applied=last&&checks===1?sent.length-1:sent.length;
     const fields=edits.map(({name,value},i)=>({...city(i<applied?value:''),label:name}));
     const next={...button('Next'),enabled:sent.at(-1)!=='Street'&&(!last||checks>=3)};
     const help=button('Help');
     const elements=[...fields,next,help,...Array(1200-fields.length-2).fill({role:'Text',label:'Line'})];
     if(last){
      if(fault==='replaced')next.frame='different';
      if(fault==='overwritten')fields[0].value='';
      if(fault==='duplicate')elements.push(next);
      if(fault==='unrelated')help.enabled=false;
      if(fault==='stopped')cancel.abort(Error('stopped'));
     }
     if(sent.at(-1)==='Next')elements.push(button('Ready'));
     const slice=elements.slice(0,args.max_elements).map((el,i)=>({...el,element_index:i,element_token:el.label+limits.length}));
     return {...raw(slice),window_id:last&&fault==='sibling'?10:'9',truncated:slice.length<elements.length};
    },target);
    return view(state);
   }
  },cancel.signal);
  if(!fault){
   assert.equal((await plan).verified,8);
   assert.equal(checks,3);
   assert.deepEqual(sent,[...edits.map(s=>s.name),'Next']);
  }else{
   await assert.rejects(plan,/6 verified\. Step 7 effect uncertain/);
   assert.deepEqual(sent,edits.map(s=>s.name));
   assert.equal(checks,1);
  }
  assert.ok(limits.every(limit=>limit===1500));
 }
});
test('seven slow validations use only fresh enabled fields and dispatch each action once',async t=>{
 let now=0;
 t.mock.method(performance,'now',()=>now);
 const edits=Array.from({length:7},(_,i)=>({...fill,name:'Field '+i,value:String(i)}));
 for(const lock of [false,true]){
  const sent=[];
  let reads=0,polls=0;
  const result=await executeVerified([...edits,step],{
   async act(item,s){
    assert.equal(item.token,s.name+reads);
    assert.equal(item.disabled,false);
    sent.push(s.name);
    polls=0;
   },
   async read(){
    reads++;
    now+=900;
    if(sent.length)polls++;
    const pending=sent.length>0&&sent.length<=edits.length&&polls<3;
    const fields=edits.map(({name,value},i)=>({
     ...city(i<sent.length-(pending&&!lock?1:0)?value:''),label:name,
     enabled:!(lock&&pending&&(polls===1||i===sent.length%edits.length))
    }));
    const items=[...fields,{...button('Next'),enabled:sent.length>=edits.length&&!pending}];
    if(sent.length>edits.length)items.push(button('Ready'));
    return view(raw(items.map((item,i)=>({...item,element_index:i,element_token:item.label+reads}))));
   }
  });
  assert.deepEqual(sent,[...edits.map(s=>s.name),'Next']);
  assert.deepEqual([result.verified,reads],[8,23]);
 }
});
test('slow validation locks and delayed results use fresh reads without resending input',async t=>{
 let now=0;
 t.mock.method(performance,'now',()=>now);
 const sent=[];
 let polls=0;
 const result=await executeVerified([fill,step],{
  async act(item,s){
   sent.push([s.name,item.token]);
   polls=0;
  },
  async read(){
   if(sent.length){now+=1500;polls++}
   const pending=sent.length&&polls<3;
   const elements=[
    {...city(sent.length?'Paris':''),enabled:!pending,element_token:'city'},
    {...button('Next'),enabled:!pending,element_token:'next'+polls}
   ];
   if(sent.length===2)elements.push({...button('Ready'),enabled:!pending});
   return view(raw(elements));
  }
 });
 assert.deepEqual(sent,[['City','city'],['Next','next3']]);
 assert.deepEqual([result.verified,now],[2,9000]);
});
test('a temporary edit lock cannot conceal drift, Stop or a lost acknowledgement',async t=>{
 let now=0;
 t.mock.method(performance,'now',()=>now);
 for(const fault of ['locked','drift','other','ambiguous','window','partial','stop','lost']){
  const cancel=new AbortController(),sent=[];
  let polls=0;
  const plan=executeVerified([fill,step],{
   async act(_,s){
    sent.push(s.name);
    if(fault==='lost')throw Error('lost acknowledgement');
   },
   async read(){
    now+=2600;
    if(sent.length)polls++;
    const field={...city(polls?'Paris':''),enabled:!polls||polls>1&&fault!=='locked'};
    const other={...city(''),label:'Other'};
    const data=raw([field,other,button('Next')]);
    if(polls===2){
     if(fault==='drift')field.frame=[2,4,20,10];
     if(fault==='other')other.enabled=false;
     if(fault==='ambiguous')data.elements.push(field);
     if(fault==='window')data.window_id++;
     if(fault==='partial')data.elements_complete=false;
     if(fault==='stop')cancel.abort(Error('stopped'));
    }
    return view(data);
   }
  },cancel.signal);
  await assert.rejects(plan,/0 verified\. Step 1 effect uncertain/);
  assert.deepEqual(sent,['City']);
  assert.equal(polls,fault==='lost'?0:2);
 }
});
test('every result requires a complete, unfiltered, same-window read',async()=>{
 for(const fault of [null,'duplicate','partial','sibling','degraded']){
  let sent=0;
  const limits=[];
  const plan=executeVerified([fill,step],{
   async act(item,s){assert.equal(item.token,s.name+sent);sent++},
   async read(){
    return view(await readWindow(async(_,args)=>{
     assert.equal(args.query,undefined);
     limits.push(args.max_elements);
     const elements=sent<2?[{...city(sent?'Paris':''),element_token:'City0'},
       {...button('Next'),element_token:'Next'+sent}]:[button('Already Ready'),button('Ready')];
     const data=raw(elements);
     if(sent===2){
      if(fault==='duplicate')elements.push(button('Ready'));
      if(fault==='partial')data.elements_complete=false;
      if(fault==='degraded')data.degraded=true;
      if(fault==='sibling')data.window_id=10;
     }
     return data;
    },target));
   }
  });
  if(fault)await assert.rejects(plan,/1 verified\. Step 2 effect uncertain/);
  else assert.equal((await plan).verified,2);
  assert.deepEqual(limits,[1500,1500,1500]);
  assert.equal(sent,2);
 }
});
test('a slow initial snapshot gets one fresh check, never another click',async t=>{
 let now=0;
 t.mock.method(performance,'now',()=>now);
 for(const scenario of ['late','missing','changed','stop']){
  const cancel=new AbortController();
  let sent=0,reads=0;
  const plan=executeVerified([step],{
   async act(){sent++},
   async read(){
    const data=raw([button('Next')]);
    if(sent){
     now+=5100;
     reads++;
     if(scenario==='late'&&reads===2)data.elements.push(button('Ready'));
     if(scenario==='changed')data.window_id++;
     if(scenario==='stop')cancel.abort(Error('stopped'));
    }
    return view(data);
   }
  },cancel.signal);
  if(scenario==='late')assert.equal((await plan).verified,1);
  else await assert.rejects(plan,/effect uncertain/);
  assert.equal(sent,1);
  assert.equal(reads,['changed','stop'].includes(scenario)?1:2);
 }
});
test('an empty post-action UIA walk can recover once, never a partial tree or a refusal',async t=>{
 let now=0;
 t.mock.method(performance,'now',()=>now);
 for(const fault of ['recover','empty again','changed','partial','truncated','degraded','denied','refused','stop','late','duplicate']){
  const cancel=new AbortController(),sent=[],timeouts=[];
  const plan=executeVerified([fill,step],{
   async act(item,s){sent.push([s.name,item.token])},
   async read(readback){
    const state=await readWindow(async(_,args)=>{
     timeouts.push(args.timeout_ms);
     const n=timeouts.length;
     if(n===2||n===3&&fault==='empty again'){
      now+=fault==='late'?5100:400;
      const empty={...raw(),elements_complete:false};
      if(fault==='changed')empty.window_title='Other';
      if(fault==='partial')empty.elements.push(city('Paris'));
      if(fault==='truncated')empty.truncated=true;
      if(fault==='degraded')empty.degraded=true;
      if(fault==='denied')throw Error('permission_revoked');
      if(fault==='stop')cancel.abort(Error('stopped'));
      return empty;
     }
     const items=[{...city(sent.length?'Paris':''),element_token:'field'},
      {...button('Next'),element_token:'next'+n}];
     if(fault==='refused'&&n===3)return {...raw(items),ok:false};
     if(fault==='duplicate'&&n===3)items.push(button('Next'));
     if(sent.length===2)items.push(button('Ready'));
     return raw(items);
    },target,readback);
    return view(state);
   }
  },cancel.signal);
  if(fault==='recover'){
   assert.equal((await plan).verified,2);
   assert.deepEqual(sent,[['City','field'],['Next','next3']]);
   assert.equal(timeouts.length,4);
   assert.ok(timeouts[2]>0&&timeouts[2]<=4600);
  }else{
   await assert.rejects(plan,fault==='stop'?/Step 1 effect uncertain.*stopped/:/Step 1 effect uncertain/);
   assert.deepEqual(sent,[['City','field']]);
   assert.equal(timeouts.length,['empty again','refused','duplicate'].includes(fault)?3:2,fault);
  }
 }
});
test('window reads accept only the same canonical HWND',async()=>{
 for(const id of [9,'9','09','9.0','0x9','9 ',10,null]){
  const request=readWindow(async()=>({...raw(),window_id:id}),target);
  if(id===9||id==='9')assert.deepEqual((await request).window_id,9);
  else await assert.rejects(request,/changed/);
 }
});
test('late effects, ambiguity, cancellation, timeout and window changes dispatch once',async()=>{
 for(const scenario of [1,2,4,'duplicate','window','stop','timeout','disabled','enables']){
  let clicks=0,reads=0;
  const abort=new AbortController();
  const result=executeVerified([step],{
   async act(){clicks++},
   async read(){
    const data=raw([button('Next')]);
    if(clicks){
     reads++;
     if(reads===scenario)data.elements.push(button('Ready'));
     if(['disabled','enables'].includes(scenario))data.elements.push({...button('Ready'),enabled:scenario==='enables'&&reads>1});
     if(scenario==='duplicate')data.elements.push(button('Ready'),button('Ready'));
     if(scenario==='window')data.pid++;
     if(scenario==='stop')abort.abort(Error('stopped'));
    }
    return view(data);
   }
  },abort.signal);
  if(scenario==='enables'){assert.equal((await result).verified,1);assert.equal(reads,2)}
  else if(typeof scenario==='number')assert.equal((await result).verified,1);
  else await assert.rejects(result,/effect uncertain/);
  assert.equal(clicks,1);
  if(['stop','duplicate','window'].includes(scenario))assert.equal(reads,1);
  if(scenario==='timeout')assert.ok(reads>1&&reads<50);
 }
});
test('ordinary shipping labels are editable, credential fields are excluded',()=>{
 for(const label of ['Shipping address','Shopping list','Grouping','Billing address','Spinning']){
  const [item]=view(raw([{label,role:'Edit',is_password:false,value:'ok'}])).items;
  assert.equal(item.editable,true,label);
 }
 for(const label of ['ATMPINCode','UPIPINCode','enterpincode','PIN','Pin2','mPIN','Enter PIN','PIN code','PIN-Code','pinCode','AccountPIN','Password','Verification','OTP','Secret','Token','Recovery','Backup','Card number','NIP / PIN']){
  const [item]=view(raw([{label,role:'Edit',is_password:false,value:'blocked'}])).items;
  assert.equal(item.editable,false,label);assert.equal(item.value,undefined);
 }
 for(const is_password of [true,undefined])assert.equal(view(raw([{label:'Shipping',role:'Edit',is_password}])).items[0].editable,false);
});
test('one bounded elements-only walk for every window size, never accept partial proof',async()=>{
 for(const size of [8,500,501,1500,1501]){
  const reads=[];
  const result=await readWindow(async(name,args)=>{
   assert.equal(name,'get_window_state');assert.equal(args.pid,target.pid);assert.equal(args.window_id,target.window_id);
   assert.equal(args.tree_format,'elements');assert.equal(args.include_accessibility_tree,true);
   assert.equal(args.include_screenshot,false);
   assert.ok(!args.full_output);assert.equal(args.max_depth,25);assert.equal(args.timeout_ms,12000);
   reads.push(args.max_elements);
   const data=raw(Array(Math.min(size,args.max_elements)).fill(button('Row')));
   data.truncated=size>args.max_elements;data.elements_complete=!data.truncated;
   return data;
  },target);
  assert.deepEqual(reads,[1500]);
  assert.equal(view(result)?.items.length,size<=1500?size:undefined);
 }
 let calls=0;
 await assert.rejects(readWindow(async()=>{calls++;return {...raw(),pid:17,truncated:true}},target),/changed/);
 assert.equal(calls,1);
});
