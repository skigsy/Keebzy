// Backstop for a test runner that dies before its normal "remove" in finally.
// An IPC disconnect also covers a killed parent. Never discover installs by PID
// or name, and never recreate a removed state directory.
import { fork } from 'node:child_process';
import { once } from 'node:events';
import { lstatSync, readdirSync, writeFileSync } from 'node:fs';
import { join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

function directoryId(path) {
  const s = lstatSync(path, { bigint: true });
  if (!s.isDirectory() || s.isSymbolicLink()) throw Error('Expected a plain fixture directory');
  return [s.dev, s.ino, s.birthtimeNs].join('-');
}

export async function guardFixture(work) {
  const id = directoryId(work);
  if (readdirSync(work).length) throw Error('Expected a new empty fixture folder');
  const child = fork(fileURLToPath(import.meta.url), ['--watch-fixture', resolve(work), id],
    { execArgv: [], detached: true, windowsHide: true, stdio: ['ignore', 'ignore', 'inherit', 'ipc'] });
  const ready = await Promise.race([once(child, 'message'), once(child, 'exit')]);
  if (ready[0] !== 'ready') throw Error('Fixture guard did not start');
  child.unref();
  child.channel.unref();
}

if (process.argv[2] === '--watch-fixture' && process.send && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  const [, , , work, id] = process.argv;
  process.once('disconnect', () => {
    try {
      if (directoryId(work) !== id) return;
      const root = join(work, 'install'), state = join(root, 'state');
      directoryId(root);
      directoryId(state);
      writeFileSync(join(state, 'overlay.shutdown'), '1', { flag: 'wx' });
    } catch (error) {
      if (!['ENOENT', 'EEXIST'].includes(error.code)) throw error;
    }
  });
  process.send('ready');
}
