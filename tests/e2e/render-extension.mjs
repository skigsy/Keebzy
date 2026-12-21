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
const orb = 'data:image/png;base64,' + asset('solid.png').toString('base64');
const worker = asset('worker.js').toString();
const source = worker.slice(worker.indexOf('function pageAction('));
const version = JSON.parse(asset('manifest.json')).version;
const browser = await chromium.launch({headless:true, executablePath:chromium.executablePath()});
try {
  for (const scale of [1,1.25,1.5,2]) {
    const context = await browser.newContext({viewport:{width:382,height:600}, deviceScaleFactor:scale});
    await context.addInitScript(({font,version})=>{
      const status = window.testStatus = {version, managed:true, connected:true, paired:'this',control:'running',active:[
        {client:'Claude', method:'fill_form', target:'New project', pending:true, color:'purple', custom:true},
        {client:'Codex', method:'snapshot', target:'Solstice budget', pending:true, color:'green'},
        {client:'Orca', method:'snapshot', target:'Schedule', pending:true, color:'cyan'}
      ]};
      window.chrome.runtime = {sendMessage:async msg=>{
        if (msg.type==='status') return structuredClone(status);
        if (msg.type==='noticeFont') return font;
        if (msg.type==='approval') return {
          client:'Claude', kind:'payment_submit', color:'#b689ff', origin:'https://store.example.org',
          destination:'https://payments.north-america.secure-checkout.example.org:8443', expiresAt:Date.now()+45000,
        };
        throw Error(msg.type);
      }};
      window.chrome.permissions = {getAll:async()=>({origins:['https://example.org/*']})};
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
    await p.setViewportSize({width:448,height:350});
    await p.goto(url('approve.html#fixture'));
    await p.locator('#allow').waitFor();
    assert.ok(await p.locator('#destination').evaluate(el=>el.scrollWidth<=el.clientWidth && el.scrollHeight<=el.clientHeight));
    await save('approval');

    await p.setViewportSize({width:720,height:260});
    await p.goto('about:blank');
    await p.setContent('<body style="margin:0;height:260px;background:#e5ecf6"><input aria-label="Name" style="margin:122px 220px 0;font:16px system-ui;padding:10px 18px;border:1px solid #a5b4cc;border-radius:8px;width:280px" value="New project"></body>');
    await p.addScriptTag({content:source});
    await p.evaluate(orb=>{
      pageAction({kind:'notice', label:'Claude', activity:'filling', color:'#b689ff', state:'running',orb});
      const uid = pageAction({kind:'snapshot'}).controls[0].uid;
      pageAction({kind:'point',uid});
    },orb);
    await p.waitForFunction(()=>[...document.fonts].some(f=>f.family==='Keebzy Inter'&&f.status==='loaded'));
    await save('notice','body');
    await p.emulateMedia({reducedMotion:'reduce'});
    assert.ok(await p.locator('keebzy-notice .bar').evaluate(el=>getComputedStyle(el).animationName==='none'));
    assert.ok(await p.locator('keebzy-notice .pointer').evaluate(el=>getComputedStyle(el).transitionDuration==='0s'));
    assert.deepEqual(failures,[]);
    await context.close();
    console.log('passed',scale*100+'%');
  }
} finally {
  await browser.close();
}
