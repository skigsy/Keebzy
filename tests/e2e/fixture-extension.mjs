// The headless browser has no Chrome-owned permission dialog. A separate
// test-only extension copy declares the granted state for loopback fixtures.
// Never modify the installed extension or launch a persistent user profile.
import {cpSync,existsSync,readFileSync,writeFileSync} from 'node:fs';
import {join} from 'node:path';
export function grantedFixture(work,root,capture=false){
  if(root!==join(work,'install'))throw Error('Expected an isolated installation');
  const out=join(work,'granted-extension');
  if(!existsSync(out)){
    cpSync(join(root,'extension'),out,{recursive:true,errorOnExist:true,force:false});
    const file=join(out,'manifest.json');
    const manifest=JSON.parse(readFileSync(file,'utf8'));
    if(manifest.optional_host_permissions){
      manifest.host_permissions=capture?['<all_urls>']:['http://127.0.0.1/*'];
      delete manifest.optional_host_permissions;
      writeFileSync(file,JSON.stringify(manifest));
    }
  }
  return out;
}
