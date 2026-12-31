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
const {chromium} = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE);
const work = process.env.RUNNER_TEMP;
const root = join(work,"install");
const exe = join(root,"keebzy");
const cli = (...args) => JSON.parse(execFileSync(exe,[...args,"--json"]));
const mac = process.platform === "darwin";
const base = join(process.env.HOME,mac?"Library/Application Support":".config");
const host = join(base,mac?"Google/Chrome":"google-chrome","NativeMessagingHosts/keebzy.json");
assert.equal(readlinkSync(host),join(root,"host.json"));
// Chrome for Testing and Chromium have separate product directories.
const aliases = [];
for (const dir of mac ? ["Google/Chrome for Testing","Chromium"] : ["google-chrome-for-testing","chromium"]) {
  const folder = join(base,dir,"NativeMessagingHosts");
  mkdirSync(folder,{recursive:true});
  const alias = join(folder,"keebzy.json");
  symlinkSync(host,alias);
  aliases.push(alias);
}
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
  const ctx=await chromium.launchPersistentContext(join(work,"disposable"),{
    executablePath:chromium.executablePath(),headless:true,ignoreDefaultArgs:["--disable-extensions"],
    args:["--disable-extensions-except="+ext,"--load-extension="+ext]});
  console.log("Browser",ctx.browser()?.version());
  const worker=ctx.serviceWorkers()[0]||await ctx.waitForEvent("serviceworker");
  assert.equal(new URL(worker.url()).host,"igjgglpigbclamfdcgbncbjiifojkbho");
  await until(()=>existsSync(join(root,"state/bridge.json")));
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
  const r=await request("tools/call",{name,arguments:args});
  const text=r.content[0].text;
  assert.equal(r.isError,!!denial,text);
  if (denial) return assert.match(text,denial);
  return JSON.parse(text);
}
agent.on("exit",()=>{});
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
assert.equal(await ctx.pages().find(p=>p.url()===url).locator("input").inputValue(),"Example");
await ctx.close();
await until(()=>!existsSync(join(root,"state/bridge.json")));
agent.stdin.end();
await new Promise(resolve=>agent.once("exit",resolve));
server.close();
for(const alias of aliases) unlinkSync(alias);
cli("upgrade");
cli("verify");
cli("remove");
assert.ok(!existsSync(host)&&!existsSync(root));
console.log("Reconnected, filled loopback form, upgraded and removed");
