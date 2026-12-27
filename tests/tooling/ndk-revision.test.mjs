import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { copyFileSync, existsSync, mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import test from 'node:test';

const fixture = JSON.parse(readFileSync(new URL('../TestVectors/native-ndk.json', import.meta.url), 'utf8'));
const { revision, cases } = fixture;
const windows = process.platform === 'win32';
const bash = windows ? join(process.env.ProgramFiles ?? 'C:/Program Files', 'Git', 'bin', 'bash.exe') : 'bash';
const shells = windows ? [['pwsh', ['-NoProfile', '-File', './resolve-ndk.ps1'], 'ps1']] : [];
if (!windows || existsSync(bash)) shells.push([bash, ['./resolve-ndk.sh'], 'sh']);

for (const [command, args, extension] of shells) {
  test('native/resolve-ndk.' + extension + ' enforces Pkg.Revision before invoking a compiler', (t) => {
    const dir = mkdtempSync(join(tmpdir(), 'dsh-ndk-'));
    t.after(() => rmSync(dir, { recursive: true, force: true }));
    const name = 'resolve-ndk.' + extension;
    copyFileSync(new URL('../../native/' + name, import.meta.url), join(dir, name));
    const pin = 'Pkg.Revision = ' + revision + '\r\n';
    const other = 'Pkg.Revision = 27.3.13750724\r\n';
    for (const [path, metadata] of [
      ['sdk/ndk/' + revision, pin], ['standalone', pin], ['custom ndk', pin], ['runner', other],
      ['empty', null], ['duplicate', pin + pin], ['stale/ndk/' + revision, other]
    ]) {
      mkdirSync(join(dir, path), { recursive: true });
      if (metadata) writeFileSync(join(dir, path, 'source.properties'), 'Pkg.Desc = Android NDK\r\n' + metadata);
    }
    assert.ok(cases.length > 0);
    for (const row of cases) {
      const props = ['sdk.dir=' + (row.sdkDir ?? ''), 'ndk.dir=' + (row.ndkDir ?? '')];
      writeFileSync(join(dir, 'local.properties'), props.join('\r\n') + '\r\n');
      const output = spawnSync(command, [...args, revision], {
        cwd: dir, encoding: 'utf8', windowsHide: true, timeout: 20000,
        env: { ...process.env, ANDROID_HOME: row.androidHome ?? '', ANDROID_NDK_HOME: row.ndkHome ?? '' }
      });
      assert.ifError(output.error);
      if (row.expected === null) {
        assert.notEqual(output.status, 0, row.name);
        assert.ok(output.stderr.includes(revision), row.name + ': ' + output.stderr);
      } else {
        assert.equal(output.status, 0, row.name + ': ' + output.stderr);
        assert.equal(output.stdout.trim().replaceAll('\\', '/'), row.expected, row.name);
      }
    }
  });
}
