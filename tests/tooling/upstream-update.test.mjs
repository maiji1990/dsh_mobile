import { test } from 'node:test';
import assert from 'node:assert/strict';
import { parseVersions, updateKey, nextBundleVersion, selectDshTag, lsRemoteTagNames, sha, appVersionFromProps, mergePreviewSpec } from '../../tooling/update-upstream.mjs';
import { buildManifest } from '../../tooling/release-manifest-build.mjs';
import { readFileSync } from 'node:fs';

test('version precedence is numeric and stable > prerelease', () => {
  assert.equal(parseVersions('0.2.2-rc.3','0.2.2-rc.1'),1);
  assert.equal(parseVersions('0.2.10','0.2.9'),1);
  assert.equal(parseVersions('0.2.2','0.2.2-rc.4'),1);
  assert.equal(parseVersions('0.2.2-rc.10','0.2.2-rc.9'),1);
  assert.equal(parseVersions('0.2.2-rc.1','0.2.2-rc.1'),0);
  assert.equal(parseVersions('0.2.1-rc.5','0.2.2-rc.1'),-1);
});
test('source tags are filtered and ordered before npm validation', () => {
  assert.deepEqual(selectDshTag(
    ['unrelated','dsh-v0.2.2-rc.3','dsh-v0.2.2-rc.1','dsh-v0.2.1-rc.5','dsh-v0.2.10'],
    'dsh-v','0.2.1-rc.5'),['0.2.10','0.2.2-rc.3','0.2.2-rc.1']);
});
test('ls-remote output yields tag names without peeled duplicates', () => {
  // Shape of `git ls-remote --tags`: "<sha>\trefs/tags/<name>", plus a "^{}" line for annotated tags.
  const out = [
    'aaaa\trefs/tags/dsh-v0.2.2-rc.3',
    'bbbb\trefs/tags/dsh-v0.2.2-rc.3^{}',
    'cccc\trefs/tags/dsh-v0.2.2-rc.4',
    '',
    'malformed line without a tab',
  ].join('\n');
  assert.deepEqual(lsRemoteTagNames(out), ['dsh-v0.2.2-rc.3', 'dsh-v0.2.2-rc.4']);
  assert.deepEqual(lsRemoteTagNames(''), []);
  assert.deepEqual(selectDshTag(lsRemoteTagNames(out), 'dsh-v', '0.2.2-rc.3'), ['0.2.2-rc.4']);
});
test('lock mutations preserve all unrelated pinned values', () => {
  const original='NODE_VERSION=24.19.0\nDSH_VERSION=0.2.1-rc.5\n';
  assert.equal(updateKey(original,'NODE_VERSION','26.0.1'),
    'NODE_VERSION=26.0.1\nDSH_VERSION=0.2.1-rc.5\n');
  assert.throws(()=>updateKey(original,'UNKNOWN','x'),/missing lock key/);
  assert.equal(nextBundleVersion('0.2.0'),'0.2.1');
  assert.match(sha(Buffer.from('abc')),/^[a-f0-9]{64}$/);
});
test('app version is read from PackageIdentity.props with or without attributes', () => {
  assert.equal(appVersionFromProps('<ApplicationDisplayVersion>0.1.0</ApplicationDisplayVersion>'), '0.1.0');
  // ADR-0049 gives the element a Condition so a release build can override it via -p:.
  assert.equal(
    appVersionFromProps('<ApplicationDisplayVersion Condition="\'$(ApplicationDisplayVersion)\' == \'\'">0.1.1</ApplicationDisplayVersion>'),
    '0.1.1');
  assert.throws(
    () => appVersionFromProps('<ApplicationDisplayVersion Condition="x"></ApplicationDisplayVersion>'),
    /cannot be read/u);
  assert.throws(() => appVersionFromProps('<Project />'), /cannot be read/u);
});

test('asset reconciliation keeps the app entries the preview spec PR maintains', () => {
  const base = {
    repository: 'maiji1990/dsh_mobile',
    artifacts: [{ kind: 'runtime', version: '0.2.2' }, { kind: 'dsh', version: '0.2.3-alpha.3' }],
  };
  const app = { kind: 'app', version: '0.1.1-preview.5', versionCode: 10105 };
  const merged = mergePreviewSpec(base, JSON.stringify({ artifacts: [...base.artifacts, app] }));
  assert.deepEqual(merged.artifacts.map((a) => a.kind), ['runtime', 'dsh', 'app']);
  assert.deepEqual(merged.artifacts[2], app);

  // 没有 app 条目、或规格文件还不存在时，仍然只写 runtime / dsh。
  assert.deepEqual(mergePreviewSpec(base, JSON.stringify({ artifacts: base.artifacts })), base);
  assert.equal(mergePreviewSpec(base, ''), base);
});

test('reviewed preview spec matches the App parser input schema', () => {
  const p=JSON.parse(readFileSync(new URL('../../release/preview.json',import.meta.url),'utf8'));
  const manifest=buildManifest(p,{channel:'preview',generatedAt:'2026-11-16T00:00:00Z',
    expiresDays:30,describe:()=>({sha256:'a'.repeat(64),size:100})});
  // 预览规格会随新制品类型增长（ADR-0049 把 app APK 加进 preview 通道），
  // 因此按清单逐条校验，而不是把条数钉死成 runtime + dsh 两项。
  assert.equal(manifest.artifacts.length,p.artifacts.length);
  assert.ok(manifest.artifacts.length>=2);
  // The preview spec intentionally lags a proposed runtime/DSH upgrade:
  // assets reconciliation happens only AFTER the corresponding Releases exist.
  // Validate internal consistency without requiring the spec to match build locks.
  // The built manifest carries no releaseTag field: the tag lives in each artifact's download URL
  // (…/releases/download/<tag>/<file>), so check the spec's releaseTag and the URL built from it.
  for (const [i,a] of manifest.artifacts.entries()) {
    const tag=a.kind+'-'+a.version;
    assert.equal(p.artifacts[i].releaseTag,tag);
    assert.equal(a.url,'https://github.com/'+p.repository+'/releases/download/'+tag+'/'+a.archive);
  }
  // providesNode 随 runtime 升级变化（26.13.1 -> 26.14.0 ...），而自动化上游升级 PR 只改 release/preview.json，
  // 因此这里校验 schema 与联合安装前提（ADR-0029），不钉死具体补丁号——钉死会让每个 runtime 升级提案必然报红。
  const runtime=manifest.artifacts.find((a)=>a.kind==='runtime');
  const dsh=manifest.artifacts.find((a)=>a.kind==='dsh');
  assert.ok(runtime,'preview 通道必须保留 runtime 制品');
  assert.ok(dsh,'preview 通道必须保留 dsh 制品');
  // app 制品（ADR-0049）：通用 ABI，且必须带由包身份规则推导的 versionCode。
  for (const app of manifest.artifacts.filter((a)=>a.kind==='app')) {
    assert.equal(app.abi,'universal');
    assert.ok(Number.isInteger(app.versionCode)&&app.versionCode>0,'app 制品必须带 versionCode');
  }
  assert.match(runtime.providesNode,/^\d+\.\d+\.\d+$/);
  assert.equal(dsh.providesNode,undefined);
  assert.match(dsh.requiresNode,/^\d+\.x$/);
  assert.equal(dsh.requiresNode,runtime.providesNode.split('.')[0]+'.x','runtime 提供的 Node 必须满足 dsh 的 requiresNode');
  assert.equal(dsh.sourceTag,'dsh-v'+dsh.version);
  assert.match(dsh.sourceCommit,/^[a-f0-9]{40,64}$/);
});
