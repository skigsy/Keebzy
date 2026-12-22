// Render production UI with disposable, synthetic status messages. No installed host or profile.
import { createRequire } from 'node:module';
import { readFileSync, mkdirSync } from 'node:fs';
import { join, resolve } from 'node:path';
import assert from 'node:assert/strict';

const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE || 'playwright');
const dir = resolve(process.argv[2]);
mkdirSync(dir, {recursive:true});
const asset = file => readFileSync(new URL('../../extension/' + file, import.meta.url));
const font = asset('inter.woff2').toString('base64');
const worker = asset('worker.js').toString();
const source = worker.slice(worker.indexOf('function pageAction('));
const version = JSON.parse(asset('manifest.json')).version;
const browser = await chromium.launch({headless:true, executablePath:chromium.executablePath()});
try {
  for (const scale of [1,1.25,1.5,2]) {
    const context = await browser.newContext({viewport:{width:382,height:600}, deviceScaleFactor:scale});
    await context.addInitScript(({font,version})=>{
      const status = window.testStatus = {version, managed:true, connected:true, paired:'this',control:'running',defaultMode:'copilot',reviews:[],active:[
        {client:'Claude', peer:'a', mode:'copilot',modeSource:'default', modeIntegration:'Example',method:'fill_form', taskTitle:'Prepare the project brief', activity:'Filling', pending:true, color:'purple', custom:true},
        {client:'Codex', peer:'b', mode:'passenger',modeSource:'session', method:'snapshot', taskTitle:'Review the budget', activity:'Reading', pending:true, color:'green'},
        {client:'Orca', peer:'c', mode:'copilot',modeSource:'default', method:'snapshot', activity:'Reading', pending:true, color:'cyan'}
      ]};
      window.chrome.runtime = {sendMessage:async msg=>{
        if (msg.type==='status') return structuredClone(status);
        if (msg.type==='noticeFont') return font;
        if (msg.type==='decide') {
          window.lastDecision=msg;
          status.reviews=status.reviews.filter(r=>!msg.ids.includes(r.id));
          return {ok:true};
        }
        throw Error(msg.type);
      }};
      window.chrome.tabs={query:async()=>[{url:'https://example.org'}]};
      window.chrome.permissions = {contains:async()=>true,getAll:async()=>({origins:['https://example.org/*']})};
    }, {font,version});
    const p = await context.newPage();
    const failures = [];
    p.on('pageerror',err=>failures.push(err));
    const save = async (name,selector='main')=>{
      await p.evaluate(()=>document.fonts.ready);
      await p.locator(selector).screenshot({path:join(dir,name+'-'+scale*100+'.png'),animations:'disabled'});
      assert.ok(await p.evaluate(()=>document.documentElement.scrollWidth <= innerWidth),name+' horizontal overflow');
    };
    const url = file=>new URL('../../extension/'+file,import.meta.url).href;
    await p.goto(url('popup.html'));
    await p.locator('.dot').first().click();
    assert.equal(await p.locator('.swatch').count(),8);
    assert.equal(await p.locator('.swatch[aria-pressed=true]').getAttribute('data-color'),'purple');
    assert.equal(await p.locator('.palette').evaluate(el=>el.offsetHeight<55),true,'palette on one row');
    await save('popup');
    assert.deepEqual(await p.locator('.agent-info b').allTextContents(),
      ['Prepare the project brief','Review the budget','Reading']);
    assert.deepEqual(await p.locator('.agent-info small').allTextContents(),
      ['Claude · Chrome · Filling','Codex · Chrome · Reading','Orca · Chrome · In progress']);
    const original=await p.evaluate(()=>structuredClone(testStatus.active));
    const long='Check the quarterly budget and finalize the spending plan for the engineering team · '+ 'Q4'.repeat(32);
    await p.evaluate(title=>{
      testStatus.active[1].taskTitle=title;
      testStatus.active[2].activity='';
      return refresh();
    },long);
    const row=p.locator('.agent[data-peer=b]');
    assert.ok((await row.locator('b').textContent()).endsWith('…'));
    assert.equal(await row.locator('b').getAttribute('title'),long);
    assert.equal(await p.locator('.agent[data-peer=c] b').textContent(),'Orca');
    await row.locator('.dot').click();
    assert.equal(await row.locator('b').textContent(),long);
    assert.ok(await row.locator('b').evaluate(el=>el.scrollWidth<=el.clientWidth && el.scrollHeight<=el.clientHeight));
    await save('long-title');
    await row.locator('select').focus();
    await p.evaluate(()=>{
      testStatus.active[0].taskTitle=testStatus.active[1].taskTitle;
      testStatus.active.unshift(testStatus.active.pop());
      return refresh();
    });
    assert.equal(await p.evaluate(()=>document.activeElement.closest('.agent')?.dataset.peer),'b');
    assert.equal(await row.locator('.swatch').count(),8);
    await p.evaluate(active=>{testStatus.active=active;return refresh()},original);
    await p.locator('.dot').first().click();
    await p.evaluate(()=>{testStatus.scopedPause=true;return refresh()});
    assert.ok(await p.locator('#stop').isVisible());
    await save('mixed');
    await p.evaluate(()=>{testStatus.control='stopped';return refresh()});
    assert.ok(await p.locator('#stop').isHidden() && await p.locator('#resume').isHidden());
    await save('stopped');
    await p.evaluate(()=>{testStatus.managed=false;return refresh()});
    assert.ok(await p.locator('#resume').isVisible());
    await p.locator('#access summary').click();
    await save('access');
    await p.evaluate(()=>{
      testStatus.control='running';
      testStatus.reviews=[{id:'a',client:'Claude',kind:'commitment',action:'Delete skill',
        profile:'Personal account',item:'Writing',items:['Writing','Design','Research'],remaining:3,collection:'skills',
        color:'#b689ff',origin:'https://profile.example.org',
        destination:'https://payments.north-america.secure-checkout.example.org:8443'}];
      return refresh();
    });
    await p.locator('.request details summary').click();
    assert.ok(await p.locator('.destination').evaluate(el=>el.scrollWidth<=el.clientWidth && el.scrollHeight<=el.clientHeight));
    await save('approval');
    await p.keyboard.press('y');
    await p.waitForFunction(()=>window.lastDecision?.decision==='once');
    await p.evaluate(()=>{
      testStatus.reviews=Array.from({length:5},(_,i)=>({id:String(i),client:'Session '+i,action:'Archive',origin:'https://example.org'}));
      return refresh();
    });
    await p.evaluate(()=>{testStatus.reviews.push({id:'late',client:'Late',action:'Send'});return refresh()});
    await p.getByText('Allow all pending · 5 requests').click();
    assert.deepEqual(await p.evaluate(()=>lastDecision.ids),['0','1','2','3','4']);
    assert.equal(await p.evaluate(()=>testStatus.reviews[0].id),'late');

    await p.setViewportSize({width:720,height:260});
    await p.goto('about:blank');
    await p.setContent('<body style="margin:0;height:260px;background:#e5ecf6"><input aria-label="Name" style="margin:122px 220px 0;font:16px system-ui;padding:10px 18px;border:1px solid #a5b4cc;border-radius:8px;width:280px" value="New project"></body>');
    await p.addScriptTag({content:source});
    await p.evaluate(()=>{
      pageAction({kind:'notice', token:'fixture', label:'Filling · Claude', actor:'Claude', color:'#b689ff', state:'running'});
      const uid = pageAction({kind:'snapshot'}).controls[0].uid;
      pageAction({kind:'point',uid});
    });
    await p.waitForFunction(()=>[...document.fonts].some(f=>f.family==='Keebzy Inter'&&f.status==='loaded'));
    await save('notice','body');
    assert.equal(await p.locator('keebzy-cursor :is(.bar,.edge,button)').count(),0);
    await p.evaluate(()=>{
      const modal=document.createElement('dialog');
      modal.innerHTML='<button autofocus>Choices</button><div popover>Menu</div>';
      document.body.append(modal);
      modal.showModal();
      modal.querySelector('[popover]').showPopover();
    });
    await p.waitForTimeout(120);
    assert.equal(await p.evaluate(()=>document.activeElement.textContent),'Choices');
    assert.equal(await p.locator('[popover]:popover-open').count(),2);
    await save('layer','body');
    await p.emulateMedia({reducedMotion:'reduce'});
    assert.ok(await p.locator('keebzy-cursor .pointer').evaluate(el=>getComputedStyle(el).transitionDuration==='0s'));
    assert.deepEqual(failures,[]);
    await context.close();
    console.log('passed',scale*100+'%');
  }
} finally {
  await browser.close();
}
