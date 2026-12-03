// ADR-0049：app 发布规格更新工具与 PackageIdentity.props 的 versionCode 规则必须完全一致。
// 这些测试同时钉住纯函数、防降级、非法参数与 CLI 写回格式。
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';
import { buildManifest } from '../../tooling/release-manifest-build.mjs';
import {
  deriveVersionCode,
  parseCliArgs,
  serializeSpec,
  SpecError,
  updateAppReleaseSpec,
} from '../../tooling/update-app-release-spec.mjs';

const repo = resolve(dirname(fileURLToPath(import.meta.url)), '..', '..');
const appApk = 'dshmobile-app-universal-0.1.1-preview.1.apk';
const appOptions = {
  version: '0.1.1-preview.1',
  versionCode: 10101,
  file: appApk,
  releaseTag: 'app-0.1.1-preview.1',
};

function spec() {
  return {
    repository: 'maiji1990/dsh_mobile',
    artifacts: [
      {
        kind: 'runtime',
        version: '0.2.2',
        abi: 'arm64',
        file: 'dshmobile-runtime-debian-arm64-0.2.2.zip',
        releaseTag: 'runtime-0.2.2',
        minAppVersion: '0.1.0',
        providesNode: '26.14.0',
      },
      {
        kind: 'dsh',
        version: '0.2.3-alpha.3',
        abi: 'arm64',
        file: '0.2.3-alpha.3.tar.zst',
        releaseTag: 'dsh-0.2.3-alpha.3',
        requiresNode: '26.x',
        sourceRepo: 'deepseek-ai/deepseek-harness',
        sourceTag: 'dsh-v0.2.3-alpha.3',
        sourceCommit: '841f76d3c51966375ebed9b25512ebce4ac02079',
      },
      {
        kind: 'app',
        version: '0.1.0',
        abi: 'universal',
        file: 'dshmobile-app-universal-0.1.0.apk',
        releaseTag: 'app-0.1.0',
        versionCode: 10090,
      },
    ],
  };
}

function tool(args) {
  return spawnSync(process.execPath, [join(repo, 'tooling', 'update-app-release-spec.mjs'), ...args], { encoding: 'utf8' });
}

test('deriveVersionCode mirrors every PackageIdentity.props slot', () => {
  // stable: slot = 90 + DshVersionBuild (0..9)
  for (let build = 0; build <= 9; build += 1) {
    assert.equal(deriveVersionCode('0.1.0', build), 10090 + build, `0.1.0 build ${build}`);
    assert.equal(deriveVersionCode('0.1.0', String(build)), 10090 + build, `0.1.0 build '${build}'`);
  }
  // preview: slot = N (1..79)
  for (let n = 1; n <= 79; n += 1) {
    assert.equal(deriveVersionCode(`0.1.1-preview.${n}`, 0), 10100 + n, `preview.${n}`);
  }
  // rc: slot = 79 + N (1..10)
  for (let n = 1; n <= 10; n += 1) {
    assert.equal(deriveVersionCode(`0.1.1-rc.${n}`, 0), 10100 + 79 + n, `rc.${n}`);
  }
  assert.equal(deriveVersionCode('0.1.1', 0), 10190);
  assert.equal(deriveVersionCode('0.1.1', 1), 10191);
  assert.equal(deriveVersionCode('0.1.2-preview.1', 0), 10201);
  assert.equal(deriveVersionCode('999.99.99', 9), 999999999);
  // Omitted / undefined build defaults to the stable slot 0, exactly like MSBuild's default property.
  assert.equal(deriveVersionCode('0.1.0'), 10090);
  assert.equal(deriveVersionCode('0.1.0', undefined), 10090);
});

test('deriveVersionCode rejects malformed versions and build values', () => {
  for (const version of [
    '', '0.1', '1.2.3.4', 'latest', 'v0.1.0', '0.1.1-preview', '0.1.1-preview.0', '0.1.1-preview.80',
    '0.1.1-preview.01', '0.1.1-preview.+1', '0.1.1-preview. 1', '0.1.1-preview.1 ', '0.1.1-preview.1-junk',
    '0.1.1-rc.0', '0.1.1-rc.11', '0.1.1-rc.01', '0.1.1-beta.1', '0.1.1-PREVIEW.1', '0.1.1-rc.10.0',
  ]) {
    assert.throws(() => deriveVersionCode(version, 0), SpecError, version);
  }
  for (const build of [10, -1, 1.5, '01', ' 0', '0 ', 'x', null, true]) {
    assert.throws(() => deriveVersionCode('0.1.0', build), SpecError, String(build));
  }
  assert.throws(() => deriveVersionCode('0.1.0', 10), /0\.\.9/);
  assert.throws(() => deriveVersionCode('0.1.1-preview.1', 1), /requires DshVersionBuild 0/);
  assert.throws(() => deriveVersionCode('0.1.1-rc.1', 1), /requires DshVersionBuild 0/);
});

test('updateAppReleaseSpec replaces the same abi app entry and preserves every other entry', () => {
  const original = spec();
  const updated = updateAppReleaseSpec(original, appOptions);

  assert.notEqual(updated, original);
  assert.equal(original.artifacts.length, 3);
  assert.equal(original.artifacts[2].version, '0.1.0');
  assert.equal(updated.artifacts.length, 3);
  assert.deepEqual(updated.artifacts[0], original.artifacts[0]);
  assert.deepEqual(updated.artifacts[1], original.artifacts[1]);
  assert.deepEqual(updated.artifacts[2], {
    kind: 'app',
    version: '0.1.1-preview.1',
    abi: 'universal',
    file: appApk,
    releaseTag: 'app-0.1.1-preview.1',
    versionCode: 10101,
  });
});

test('updateAppReleaseSpec inserts an app entry and leaves a different abi entry alone', () => {
  const noApp = spec();
  noApp.artifacts = noApp.artifacts.filter((a) => a.kind !== 'app');
  const inserted = updateAppReleaseSpec(noApp, appOptions);
  assert.equal(inserted.artifacts.length, 3);
  assert.deepEqual(inserted.artifacts[0], noApp.artifacts[0]);
  assert.deepEqual(inserted.artifacts[1], noApp.artifacts[1]);
  assert.equal(inserted.artifacts[2].kind, 'app');
  assert.equal(inserted.artifacts[2].abi, 'universal');
  assert.equal(noApp.artifacts.length, 2);

  const withArm64App = spec();
  withArm64App.artifacts.push({
    kind: 'app',
    version: '0.1.1',
    abi: 'arm64',
    file: 'dshmobile-app-arm64-0.1.1.apk',
    releaseTag: 'app-0.1.1',
    versionCode: 10190,
  });
  const updated = updateAppReleaseSpec(withArm64App, appOptions);
  assert.equal(updated.artifacts.length, 4);
  assert.deepEqual(updated.artifacts[3], withArm64App.artifacts[3]);
  assert.equal(updated.artifacts[2].version, '0.1.1-preview.1');
});

test('updateAppReleaseSpec refuses equal or lower versionCode for the same abi', () => {
  assert.throws(() => updateAppReleaseSpec(spec(), { ...appOptions, version: '0.1.0', versionCode: 10090 }), /refusing to downgrade/);

  const newer = spec();
  newer.artifacts[2] = {
    kind: 'app',
    version: '0.1.1',
    abi: 'universal',
    file: 'dshmobile-app-universal-0.1.1.apk',
    releaseTag: 'app-0.1.1',
    versionCode: 10190,
  };
  assert.throws(() => updateAppReleaseSpec(newer, appOptions), /refusing to downgrade/);
});

test('updateAppReleaseSpec rejects mismatched or malformed arguments', () => {
  const cases = [
    [{ ...appOptions, versionCode: 10090 }, /does not match/],
    [{ ...appOptions, versionCode: 0 }, /versionCode must be an integer/],
    [{ ...appOptions, versionCode: 1.5 }, /versionCode must be an integer/],
    [{ ...appOptions, versionCode: 2147483648 }, /versionCode must be an integer/],
    [{ ...appOptions, abi: 'Universal' }, /abi is malformed/],
    [{ ...appOptions, file: 'dshmobile-app.apk' }, null],
    [{ ...appOptions, file: 'dshmobile-app.zip' }, /\.apk file name/],
    [{ ...appOptions, file: '../dshmobile-app.apk' }, /\.apk file name/],
    [{ ...appOptions, releaseTag: 'app 0.1.1' }, /releaseTag is malformed/],
    [{ ...appOptions, minAppVersion: 'latest' }, /minAppVersion is malformed/],
  ];
  for (const [options, message] of cases) {
    if (message === null) {
      assert.equal(updateAppReleaseSpec(spec(), options).artifacts[2].file, 'dshmobile-app.apk');
      continue;
    }
    assert.throws(() => updateAppReleaseSpec(spec(), options), (e) => e instanceof SpecError && message.test(e.message), message.source);
  }
  assert.throws(() => updateAppReleaseSpec({ repository: 'x/y', artifacts: 'nope' }, appOptions), /must be an array/);
  assert.throws(() => updateAppReleaseSpec(null, appOptions), /must be a JSON object/);
});

test('parseCliArgs maps options, applies defaults and rejects missing or unknown values', () => {
  assert.deepEqual(
    parseCliArgs(['--spec', 'release/preview.json', '--version', '0.1.1-preview.1', '--version-code', '10101', '--file', appApk, '--release-tag', 'app-0.1.1-preview.1']),
    {
      abi: 'universal',
      versionBuild: 0,
      spec: 'release/preview.json',
      version: '0.1.1-preview.1',
      versionCode: 10101,
      file: appApk,
      releaseTag: 'app-0.1.1-preview.1',
    }
  );
  assert.equal(parseCliArgs(['--spec', 's', '--version', '0.1.0', '--version-code', '10090', '--file', 'a.apk', '--release-tag', 'app-0.1.0', '--version-build', '3', '--abi', 'arm64']).versionBuild, 3);

  assert.throws(() => parseCliArgs(['--bogus', 'x']), /unknown argument/);
  assert.throws(() => parseCliArgs(['--spec']), /requires a value/);
  assert.throws(() => parseCliArgs(['--spec', 's', '--version', '0.1.0', '--version-code', '10090', '--file', 'a.apk']), /--release-tag is required/);
  assert.throws(() => parseCliArgs(['--spec', 's', '--version', '0.1.0', '--version-code', 'abc', '--file', 'a.apk', '--release-tag', 'app-0.1.0']), /must be an integer/);
});

test('the CLI rewrites the spec with stable formatting and refuses a second equal version', () => {
  const dir = mkdtempSync(join(tmpdir(), 'dshm-app-spec-'));
  try {
    const specPath = join(dir, 'preview.json');
    writeFileSync(specPath, serializeSpec(spec()));
    const args = [
      '--spec', specPath,
      '--version', appOptions.version,
      '--version-code', String(appOptions.versionCode),
      '--file', appOptions.file,
      '--release-tag', appOptions.releaseTag,
    ];

    const first = tool(args);
    assert.equal(first.status, 0, first.stderr);
    const text = readFileSync(specPath, 'utf8');
    assert.ok(text.endsWith('\n'));
    const parsed = JSON.parse(text);
    assert.equal(text, serializeSpec(parsed));
    const app = parsed.artifacts.find((a) => a.kind === 'app' && a.abi === 'universal');
    assert.equal(app.version, appOptions.version);
    assert.equal(app.versionCode, appOptions.versionCode);
    assert.equal(app.file, appApk);
    assert.equal(app.releaseTag, appOptions.releaseTag);
    assert.equal(parsed.artifacts.filter((a) => a.kind === 'app').length, 1);

    // The rewritten spec must be consumable as-is by the manifest builder that signs channel-preview.
    const manifest = buildManifest(parsed, {
      channel: 'preview',
      generatedAt: '2026-12-03T00:00:00Z',
      expiresDays: 30,
      describe: () => ({ sha256: 'a'.repeat(64), size: 4096 }),
    });
    assert.equal(manifest.channel, 'preview');
    assert.equal(manifest.artifacts.filter((a) => a.kind === 'app').length, 1);
    const manifestApp = manifest.artifacts.find((a) => a.kind === 'app');
    assert.equal(manifestApp.version, appOptions.version);
    assert.equal(manifestApp.versionCode, appOptions.versionCode);
    assert.equal(manifestApp.abi, 'universal');
    assert.equal(manifestApp.archive, appApk);
    assert.equal(manifestApp.url, `https://github.com/maiji1990/dsh_mobile/releases/download/${appOptions.releaseTag}/${appApk}`);

    const second = tool(args);
    assert.notEqual(second.status, 0);
    assert.match(second.stderr, /refusing to downgrade/);
    assert.equal(readFileSync(specPath, 'utf8'), text);
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
});
