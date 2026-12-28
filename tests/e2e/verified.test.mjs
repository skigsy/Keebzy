import test from 'node:test';
import assert from 'node:assert/strict';
import {executeVerified,view,readWindow} from '../../integrations/cua/verified.mjs';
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
test('a known large window needs one complete read on each verification',async()=>{
 const calls=[];
 const state=await readWindow(async(_,args)=>{
  calls.push(args.max_elements);
  return {...raw(),truncated:args.max_elements<900};
 },target,900);
 assert.deepEqual(calls,[1500]);
 assert.equal(state.truncated,false);
});
test('window reads accept only the same canonical HWND across partial and full reads',async()=>{
 for(const id of [9,'9','09','9.0','0x9','9 ',10,null]){
  for(const partial of [false,true]){
   const request=readWindow(async(_,args)=>({...raw(),truncated:partial&&!args.full_output,
     window_id:partial&&!args.full_output?'9':id}),target);
   if(id===9||id==='9')assert.deepEqual((await request).window_id,9);
   else await assert.rejects(request,/changed/);
  }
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
test('expand a truncated observation once on the same window, never accept a partial proof',async()=>{
 for(const size of [500,501,1500,1501]){
  const reads=[];
  const result=await readWindow(async(name,args)=>{
   assert.equal(name,'get_window_state');assert.equal(args.pid,target.pid);assert.equal(args.window_id,target.window_id);
   reads.push(args.max_elements);
   const data=raw(Array(Math.min(size,args.max_elements)).fill(button('Row')));
   data.truncated=size>args.max_elements;data.elements_complete=!data.truncated;
   return data;
  },target);
  assert.deepEqual(reads,size<=500?[500]:[500,1500]);
  assert.equal(view(result)?.items.length,size<=1500?size:undefined);
 }
 let calls=0;
 await assert.rejects(readWindow(async()=>{calls++;return {...raw(),pid:17,truncated:true}},target),/changed/);
 assert.equal(calls,1);
});
