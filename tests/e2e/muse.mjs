// Local fixture only. Point child processes at an empty per-test application
// data directory. Never append to an installed app's real diagnostic log.
import { spawn, spawnSync } from 'node:child_process';
import { appendFileSync, mkdirSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import assert from 'node:assert/strict';

export function museFixture(work) {
  const local = join(work, 'fixture-local');
  mkdirSync(local);
  process.env.LOCALAPPDATA = local;
  if (process.env.KEEBZY_TEST_MUSE !== '1') return null;
  const folder = join(local, 'Packages', 'Facebook.Muse_8xx8rvfyw5nnt', 'LocalState', 'logs');
  mkdirSync(folder, {recursive: true});
  const log = join(folder, 'debug.jsonl');
  writeFileSync(log, '', {flag:'wx'});
  // A disposable process with the expected basename exercises the real
  // Windows PID check. Exits on parent disconnect, has no windows or input.
  const src = join(work, 'PeerFixture.cs');
  const exe = join(work, 'Muse.Root.exe');
  writeFileSync(src, 'class PeerFixture { static void Main() { System.Console.ReadLine(); } }');
  const built = spawnSync(join(process.env.SystemRoot, 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'),
    ['/nologo', '/out:' + exe, src], {encoding:'utf8', windowsHide:true});
  assert.equal(built.status, 0, built.stdout);
  const peer = spawn(exe, [], {windowsHide:true, stdio:['pipe','ignore','ignore']});
  assert.ok(peer.pid);
  const emit = message => appendFileSync(log, JSON.stringify({message,pid:peer.pid}) + '\n');
  return {
    start: () => emit('[Event] node/computer_session_started session_id=cc-fixture'),
    end: (session_id='cc-fixture') => emit('[hatch_node_operations] ' +
      JSON.stringify({event_type:'computer_session_ended', session_id})),
    close: () => peer.stdin.end(),
  };
}
