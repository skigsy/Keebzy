import test from 'node:test';
import assert from 'node:assert/strict';
import {executeVerified,view,readWindow} from '../../integrations/cua/verified.mjs';
const target={pid:8,window_id:9};
const raw=(elements=[])=>({...target,snapshot_id:'s',elements_complete:true,window_title:'Work',app_name:'app',elements});
const button=label=>({role:'Button',label,enabled:true});
const step={action:'click',role:'Button',name:'Next',expect:{role:'Button',name:'Ready'}};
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
