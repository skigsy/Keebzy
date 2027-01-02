// Fresh GitHub-hosted user only. Exercise the installed host with a disposable profile.
import assert from "node:assert/strict";
import {createRequire} from "node:module";
import {execFileSync, spawn} from "node:child_process";
import {existsSync, readlinkSync, mkdirSync, symlinkSync, unlinkSync} from "node:fs";
import {join} from "node:path";
import {createInterface} from "node:readline";
import {setTimeout as delay} from "node:timers/promises";
import {createServer} from "node:http";
import {grantedFixture} from "./fixture-extension.mjs";

assert.equal(process.env.GITHUB_ACTIONS, "true");
assert.equal(process.env.RUNNER_ENVIRONMENT,"github-hosted");
const {chromium} = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE);
const work = process.env.RUNNER_TEMP;
const root = join(work,"install");
const exe = join(root,"keebzy");
const cli = (...args) => JSON.parse(execFileSync(exe,[...args,"--json"]));
const mac = process.platform === "darwin";
const base = join(process.env.HOME,mac?"Library/Application Support":".config");
const host = join(base,mac?"Google/Chrome":"google-chrome","NativeMessagingHosts/keebzy.json");
assert.equal(readlinkSync(host),join(root,"host.json"));
// Chrome discovers per-user manifests under --user-data-dir. Point the
// disposable profile at the exact directory created by the installer.
const profile=join(work,"disposable");
mkdirSync(profile);
const alias=join(profile,"NativeMessagingHosts");
symlinkSync(join(base,mac?"Google/Chrome":"google-chrome","NativeMessagingHosts"),alias);
const server = createServer((_,r)=>{
  r.setHeader("Content-Type","text/html");
  r.end('<title>Fixture</title><label>Name<input></label><button>Save</button>');
});
await new Promise(resolve=>server.listen(0,"127.0.0.1",resolve));
const url = "http://127.0.0.1:"+server.address().port+"/";
async function until(check) {
  for (let i=0;i<150;i++) {
    if (await check()) return;
    await delay(150);
  }
  throw Error("Timed out waiting for native messaging");
}
async function launch(ext) {
  const extra=mac&&process.arch==="arm64"
    ? ["--disable-backgrounding-occluded-windows","--disable-renderer-backgrounding","--disable-background-timer-throttling"]
    : [];
  const ctx=await chromium.launchPersistentContext(profile,{
    executablePath:chromium.executablePath(),headless:false,ignoreDefaultArgs:["--disable-extensions"],
    args:["--disable-extensions-except="+ext,"--load-extension="+ext,...extra]});
  console.log("Browser",ctx.browser()?.version(),"headed");
  const worker=ctx.serviceWorkers()[0]||await ctx.waitForEvent("serviceworker");
  assert.equal(new URL(worker.url()).host,"igjgglpigbclamfdcgbncbjiifojkbho");
  try { await until(()=>existsSync(join(root,"state/bridge.json"))); }
  catch(error) {
    console.error(await worker.evaluate(()=>new Promise(resolve=>{
      const port=chrome.runtime.connectNative("keebzy");
      port.onDisconnect.addListener(()=>resolve(chrome.runtime.lastError?.message));
      setTimeout(()=>{port.disconnect();resolve("Native process started");},2000);
    })));
    throw error;
  }
  assert.equal(cli("verify").status.browser_connected,true);
  return ctx;
}
const agent=spawn(exe,["mcp"],{stdio:["pipe","pipe","inherit"]});
const lines=createInterface({input:agent.stdout})[Symbol.asyncIterator]();
let id=0;
async function request(method,params) {
  agent.stdin.write(JSON.stringify({jsonrpc:"2.0",id:++id,method,params})+"\n");
  const response=JSON.parse((await lines.next()).value);
  assert.equal(response.id,id);
  assert.ok(response.result,JSON.stringify(response.error));
  return response.result;
}
async function call(name,args={},denial=null){
  const start=Date.now();
  const r=await request("tools/call",{name,arguments:args});
  console.log("MCP", name, Date.now()-start, "ms");
  const text=r.content[0].text;
  if (r.isError !== !!denial) {
    console.error("DIAG pages:", ctx?.pages?.().map(p => p.url()), "status:", JSON.stringify(cli("verify").status));
  }
  assert.equal(r.isError,!!denial,text);
  if (denial) return assert.match(text,denial);
  return JSON.parse(text);
}
await request("initialize",{protocolVersion:"2025-06-18",clientInfo:{name:"Fixture",version:"1"},capabilities:{}});
let ctx=await launch(join(root,"extension"));
await call("list_pages");
await call("new_page",{url},/site_permission_required|No site access/);
await ctx.close();
await until(()=>!existsSync(join(root,"state/bridge.json")));
console.log("Installed extension paired, site access refused, host retired");
ctx=await launch(grantedFixture(work,root));
await call("list_pages");
const {pageId}=await call("new_page",{url});
const snapshot=await call("take_snapshot",{pageId});
assert.ok(snapshot.controls.length);
const input=snapshot.controls.find(c=>c.name==="Name");
assert.ok(input);
await call("fill",{pageId,uid:input.uid,value:"Example"});
const form=ctx.pages().find(p=>p.url()===url);
assert.ok(await form.evaluate(()=>window.outerWidth>0 && window.outerHeight>0));
assert.equal(await form.locator("input").inputValue(),"Example");
await ctx.close();
await until(()=>!existsSync(join(root,"state/bridge.json")));
ctx=await launch(join(root,"extension"));
await call("list_pages");
// Chrome retains a required permission converted to optional on reload.
// Exercise actual owner revocation on the isolated extension popup.
const popup=await ctx.newPage();
await popup.goto("chrome-extension://igjgglpigbclamfdcgbncbjiifojkbho/popup.html");
await popup.locator("#access summary").click();
await popup.locator("#clearAccess").click();
await until(()=>popup.evaluate(async()=>!(await chrome.permissions.getAll()).origins?.length));
await popup.close();
// Revocation invalidates prior observations. Observe again before testing site access.
await call("list_pages");
await call("new_page",{url},/site_permission_required|No site access/);
await ctx.close();
await until(()=>!existsSync(join(root,"state/bridge.json")));
console.log("Removing the loopback grant blocked input after reconnect");
agent.stdin.end();
await new Promise(resolve=>agent.once("exit",resolve));
server.close();
unlinkSync(alias);
cli("upgrade");
cli("verify");
cli("remove");
assert.ok(!existsSync(host)&&!existsSync(root));
console.log("Reconnected, filled loopback form, upgraded and removed");
