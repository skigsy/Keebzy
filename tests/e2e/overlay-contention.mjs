// Opt-in standalone stress case. Only the disposable helper and this short-lived
// load process share one logical processor. Never alter a live installation.
import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { once } from 'node:events';
import { writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { setTimeout as sleep } from 'node:timers/promises';

const pressure = String.raw`
$ErrorActionPreference='Stop'
Add-Type -TypeDefinition '
using System;
using System.Diagnostics;
using System.Threading;
public static class Load {
    public static void Run() {
        var clock=Stopwatch.StartNew();
        for(int i=0;i<12;i++){
            var t=new Thread(()=>{while(clock.ElapsedMilliseconds<16000) Thread.SpinWait(10000);});
            t.IsBackground=true;
            t.Start();
        }
        Console.WriteLine("ready");
        Thread.Sleep(16000);
    }
}'
$fixture=Get-Process -Id $env:FIXTURE_PID
if ($fixture.Path -ne $env:FIXTURE_HELPER) {throw 'Wrong helper'}
$self=Get-Process -Id $PID
$original=$fixture.ProcessorAffinity
$mask=$original.ToInt64() -band $self.ProcessorAffinity.ToInt64()
$core=$mask -band (-$mask)
if (!$core -or $core -eq $mask) {throw 'Requires multiple logical processors'}
$self.ProcessorAffinity=[IntPtr]$core
try {
    $fixture.ProcessorAffinity=[IntPtr]$core
    [Load]::Run()
} finally {
    if (!$fixture.HasExited) {$fixture.ProcessorAffinity=$original}
}
`;

export async function checkContention({Agent,agent,root,work,state,site,browser,control,until}) {
  const report=()=>JSON.parse(state('overlay.json'));
  const {pageId,after}=await agent.ok('new_page',{url:site+'/form?contention'});
  const uid=after.controls.find(c=>c.name==='Name').uid;
  const save=after.controls.find(c=>c.name==='Save').uid;
  const tab=await browser.tab('/form?contention');
  await tab.evaluate(()=>{
    window.saveCount=0;
    document.querySelector('#save').addEventListener('click',()=>window.saveCount++);
  });
  const initial=report();
  assert.ok(initial.visible && initial.pid);
  const peers=Array.from({length:9},(_,i)=>new Agent('Load client '+i));
  const stats={reads:0,failures:[],maxAgeMs:0,updates:0,peakAgents:0};
  let timer,exit,stopAt;
  try {
    await Promise.all(peers.map(p=>p.start()));
    const child=spawn('pwsh',['-NoProfile','-NonInteractive','-Command',pressure],{
      stdio:['ignore','pipe','inherit'],windowsHide:true,
      env:{...process.env,FIXTURE_PID:String(initial.pid),FIXTURE_HELPER:join(root,'KeebzyDesktop.exe')}
    });
    exit=once(child,'exit');
    const ready=await Promise.race([once(child.stdout,'data'),exit]);
    assert.equal(String(ready[0]).trim(),'ready');
    let last=0;
    timer=setInterval(()=>{
      let now;
      try { now=report(); } catch { stats.failures.push('heartbeat unreadable'); return; }
      if (!now?.visible || now.hwnd!==initial.hwnd || now.pid!==initial.pid) {
        stats.failures.push('surface lost');
        return;
      }
      if(stopAt!==undefined && now.stopped) stats.overlayMs ??= Math.round(performance.now()-stopAt);
      stats.maxAgeMs=Math.max(stats.maxAgeMs,Date.now()-now.heartbeat_ms);
      stats.peakAgents=Math.max(stats.peakAgents,now.agents);
      if (now.heartbeat_ms!==last) {last=now.heartbeat_ms;stats.updates++;}
    },50);
    const started=Date.now();
    for(let i=0;i<40 && Date.now()-started<10000;i++){
      const reads=await Promise.all([agent,...peers].map(p=>p.call('list_pages')));
      for(const r of reads){
        if(r.error) stats.failures.push(r.text.slice(0,120));
        else stats.reads++;
      }
      if(stats.failures.length)break;
      if(i===1){
        assert.equal(child.exitCode,null);
        const clicked=await agent.ok('click',{pageId,uid:save});
        assert.match(clicked.after.text,/Saved/);
        stats.clickCount=await tab.evaluate(()=>window.saveCount);
        assert.equal(stats.clickCount,1);
      }
      await sleep(120);
    }
    assert.deepEqual(stats.failures,[]);
    assert.equal(stats.peakAgents,10);
    assert.equal(stats.clickCount,1);
    const popup=await browser.popup();
    assert.equal(child.exitCode,null,'pressure must still be active');
    // Leave four seconds of pressure after the read loop. Measure the overlay
    // independently so a slow RPC or DOM check cannot inflate its latency.
    stopAt=performance.now();
    await popup.locator('#stop').click();
    await until('fixture Stop',()=>control().state==='stopped');
    stats.stopSavedMs=Math.round(performance.now()-stopAt);
    await agent.refused('fill',{pageId,uid,value:'forbidden'},/stopped/i);
    stats.fillRefusedMs=Math.round(performance.now()-stopAt);
    await peers[0].refused('list_pages',{},/stopped/i);
    stats.readRefusedMs=Math.round(performance.now()-stopAt);
    assert.equal(await tab.locator('#who').inputValue(),'');
    await until('owner surface acknowledges Stop',()=>stats.overlayMs!==undefined);
    stats.stoppedUnderLoad=child.exitCode===null;
    assert.ok(stats.stoppedUnderLoad);
    assert.ok(stats.overlayMs<4000,'late owner Stop acknowledgement');
    assert.equal((await exit)[0],0);
    assert.deepEqual(stats.failures,[]);
    assert.ok(stats.maxAgeMs<4000,'stale owner heartbeat');
  } finally {
    clearInterval(timer);
    if(exit)await exit;
    for(const p of peers)p.stop();
    writeFileSync(join(work,'contention.json'),JSON.stringify(stats,null,2));
    console.log(stats);
  }
  // Leave the fixture stopped until teardown. Never resume a live installation.
}
