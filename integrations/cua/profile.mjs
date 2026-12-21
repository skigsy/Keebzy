import {join,isAbsolute,dirname,resolve} from 'node:path';
import {readFileSync,existsSync} from 'node:fs';
import {fileURLToPath} from 'node:url';
import {createHash} from 'node:crypto';

// The launcher selects a machine-local profile. No MCP method selects paths.
export function readProfile(file){
  if(!file)return null;
  if(!isAbsolute(file))throw Error('Use an absolute controller profile path.');
  const p=JSON.parse(readFileSync(file,'utf8'));
  if(!isAbsolute(p.controller)||!isAbsolute(p.driver)||!isAbsolute(p.state)||
     p.version!=='0.73.7'||Object.hasOwn(p,'trial'))throw Error('Invalid or experimental controller profile.');
  const here=dirname(fileURLToPath(import.meta.url));
  if(resolve(p.controller)!==here)throw Error('Controller and adapter must share the selected release.');
  for(const name of ['T3PresenceOverlay.exe','T3CuaDesktop.exe','sources.json',
    'cua-pointer.mjs','desk.mjs','driver.mjs','handoff.mjs','profile.mjs','route.mjs','verified.mjs']){
    if(createHash('sha256').update(readFileSync(join(here,name))).digest('hex')!==p.pins?.[name]?.toLowerCase())
      throw Error('Controller component changed.');
  }
  if(p.recovery){
    const {executable,blocked,sha256}=p.recovery;
    if(!isAbsolute(executable)||!isAbsolute(blocked)||existsSync(blocked)||
       createHash('sha256').update(readFileSync(executable)).digest('hex')!==sha256)
      throw Error('Recovery unavailable.');
  }
  return Object.freeze(p);
}
const file=process.env.KEEBZY_CUA_PROFILE;
const fingerprint=()=>createHash('sha256').update(readFileSync(file)).digest('hex');
const original=file&&fingerprint();
export const profile=readProfile(file);
// In-memory code must not continue dispatching after replacement on disk.
export function currentProfile(){
  try{return !!original&&original===fingerprint()}catch{return false}
}
