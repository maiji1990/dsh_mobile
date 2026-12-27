// W17 升级审计测试：覆盖真实仓库三基线对照、放行正例、阻断反例、插件规则跳过与回滚格式保护。
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import {
  EXPECTED_DEVICE_TOOLS,
  W17_AUDIT_CODES,
  buildRepoUpgradeComparison,
  evaluateUpgradeCandidate,
  evaluateDeviceToolUniqueness,
  evaluateRollbackFormatGuard,
  filterCompatiblePluginRules
} from '../../tooling/w17-upgrade-audit.mjs';

// 读取仓库内文件并转为 UTF-8 文本（仅读取，不写入）
function readRepoFile(relativePath) {
  return readFileSync(fileURLToPath(new URL('../../' + relativePath, import.meta.url)), 'utf8');
}

// 构造一组完整的设备工具名清单（默认使用期望的 10 个 ui_* 工具）
function makeExpectedTools() {
  return [...EXPECTED_DEVICE_TOOLS];
}

// 构造一份全验签、全项达标的候选输入，用于放行正例及各阻断用例的基准
function makeValidCandidateInput(overrides = {}) {
  const base = {
    previous: {
      version: '0.2.2-rc.5',
      sourceCommit: '1111111111111111111111111111111111111111',
      signature: 'verified'
    },
    candidate: {
      version: '0.3.0-rc.3',
      sourceCommit: '2222222222222222222222222222222222222222',
      signature: 'verified',
      signatureVerified: true,
      sha256: 'a'.repeat(64),
      node: '26.15.0'
    },
    deviceTools: makeExpectedTools(),
    pluginRules: [{ id: 'conversation', matched: true }],
    rollbackCheck: { layerRollbackCapable: true, formatDowngradeSupported: true },
    verifiedHistoricalReleasePair: true,
    authContract: { version: 'v2', tools: makeExpectedTools() },
    modulePaths: ['conversation', 'sidebar', 'plugin-manager', 'primitives', 'connectors', 'cordis'],
    slots: ['header', 'sidebar', 'content', 'footer'],
    styleIsolation: { scoped: true, prefix: 'dsh-' },
    buildLock: { NODE_VERSION: '26.15.0' }
  };
  // 合并覆盖项，便于各用例只改写关注字段
  return { ...base, ...overrides };
}

// 用例一：真实仓库三基线对照，未验签且非已验签历史发布对时暂缓
test('真实仓库三基线对照应识别固定资产、版本并因未验签暂缓候选', () => {
  const buildLockText = readRepoFile('runtime-bundle/runtime-build.lock');
  const assetsLockText = readRepoFile('runtime-bundle/runtime-assets.lock');
  const freeAudit = JSON.parse(
    readRepoFile('docs/migration/parity/2026-12-21-webui-free-audit.json')
  );

  const result = buildRepoUpgradeComparison({ buildLockText, assetsLockText, freeAudit });
  const { comparison } = result;

  // 构建锁中的版本号应为非空且符合版本号格式的字符串
  const versionPattern = /^\d+\.\d+\.\d+(?:[-+][0-9A-Za-z.-]+)?$/;
  for (const key of ['BUNDLE_VERSION', 'DSH_VERSION', 'NODE_VERSION']) {
    const value = comparison.buildLock[key];
    assert.equal(typeof value, 'string', `buildLock.${key} 应为字符串`);
    assert.ok(value.length > 0, `buildLock.${key} 不应为空`);
    assert.match(value, versionPattern, `buildLock.${key} 应匹配版本号格式`);
  }

  // 资产锁中的两个固定发布资产应非空且带合法 SHA-256 哈希
  for (const key of ['webUiLayer', 'runtimeZip']) {
    const asset = comparison.assetsLock[key];
    assert.ok(asset && typeof asset === 'object', `assetsLock.${key} 应存在`);
    assert.equal(typeof asset.sha256, 'string', `assetsLock.${key}.sha256 应为字符串`);
    assert.match(asset.sha256, /^[0-9a-f]{64}$/i, `assetsLock.${key}.sha256 应为 64 位十六进制`);
  }

  // 构建候选先入库，双重构建发布后再单独对账资产。下载锁必须与实际预览规格严格一致。
  const preview = JSON.parse(readRepoFile('release/preview.json'));
  assert.equal(preview.repository, 'maiji1990/dsh_mobile');
  for (const [kind, asset] of [['dsh', comparison.assetsLock.webUiLayer], ['runtime', comparison.assetsLock.runtimeZip]]) {
    const specs = preview.artifacts.filter(item => item.kind === kind);
    assert.equal(specs.length, 1);
    const [spec] = specs;
    assert.match(spec.version, versionPattern);
    const file = kind === 'dsh' ? `${spec.version}.tar.zst` : `dshmobile-runtime-debian-arm64-${spec.version}.zip`;
    assert.equal(spec.file, file);
    assert.equal(spec.releaseTag, `${kind}-${spec.version}`);
    assert.equal(asset.file, file);
    assert.equal(asset.url, `https://github.com/${preview.repository}/releases/download/${spec.releaseTag}/${file}`);
  }

  // 免费审计对象前后版本应保持一致
  assert.equal(comparison.freeAudit.before.version, '0.2.2-rc.5');
  assert.equal(comparison.freeAudit.after.version, '0.3.0-rc.3');

  // 因审计对象未验签且非已验签历史发布组合，候选应暂缓并携带对应阻断码
  assert.equal(result.eligible, false);
  assert.equal(result.decision, W17_AUDIT_CODES.HOLD_CANDIDATE);
  assert.ok(result.blockers.includes(W17_AUDIT_CODES.SIGNATURE_OR_COMMIT_UNVERIFIED));
  assert.ok(result.blockers.includes(W17_AUDIT_CODES.HISTORICAL_RELEASE_PAIR_UNVERIFIED));
  // 设备工具默认采用期望清单，应为唯一且完整
  assert.equal(comparison.deviceTools.uniqueAndComplete, true);
});

test('构建候选领先已发布资产时仍保留真实下载版本，并维持验签门禁', () => {
  const assetsLockText = readRepoFile('runtime-bundle/runtime-assets.lock');
  const buildLockText = readRepoFile('runtime-bundle/runtime-build.lock')
    .replace(/^DSH_VERSION=.*$/m, 'DSH_VERSION=99.0.0-rc.1')
    .replace(/^BUNDLE_VERSION=.*$/m, 'BUNDLE_VERSION=99.0.0');
  const result = buildRepoUpgradeComparison({ buildLockText, assetsLockText, freeAudit: {} });
  assert.equal(result.comparison.buildLock.DSH_VERSION, '99.0.0-rc.1');
  assert.equal(result.comparison.buildLock.BUNDLE_VERSION, '99.0.0');
  const { webUiLayer, runtimeZip } = result.comparison.assetsLock;
  for (const asset of [webUiLayer, runtimeZip]) {
    assert.ok(assetsLockText.includes(`${asset.file} ${asset.sha256} ${asset.url}`));
    assert.doesNotMatch(asset.file, /99\.0\.0/);
  }
  assert.equal(result.eligible, false);
  assert.ok(result.blockers.includes(W17_AUDIT_CODES.SIGNATURE_OR_COMMIT_UNVERIFIED));
});

// 用例二：全验签、历史发布对已核验、工具齐全且规则匹配时应放行
test('全验签且全项达标的候选应放行为 CANDIDATE_READY', () => {
  const result = evaluateUpgradeCandidate(makeValidCandidateInput());
  assert.equal(result.eligible, true);
  assert.equal(result.decision, W17_AUDIT_CODES.CANDIDATE_READY);
  assert.equal(result.blockers.length, 0);
  // 对照清单应保留认证契约、模块路径、Slot 与样式隔离字段
  assert.deepEqual(result.comparison.modulePaths, [
    'conversation',
    'sidebar',
    'plugin-manager',
    'primitives',
    'connectors',
    'cordis'
  ]);
  assert.equal(result.comparison.deviceTools.uniqueAndComplete, true);
});

// 用例三：缺失签名或未验签历史发布对时均应暂缓并给出对应阻断码
test('签名未验签时应输出暂缓与签名阻断码', () => {
  const base = makeValidCandidateInput();
  const result = evaluateUpgradeCandidate({
    ...base,
    candidate: { ...base.candidate, signatureVerified: false }
  });
  assert.equal(result.eligible, false);
  assert.equal(result.decision, W17_AUDIT_CODES.HOLD_CANDIDATE);
  assert.ok(result.blockers.includes(W17_AUDIT_CODES.SIGNATURE_OR_COMMIT_UNVERIFIED));
});

test('历史发布对未验签时应输出暂缓与历史发布对阻断码', () => {
  const result = evaluateUpgradeCandidate(
    makeValidCandidateInput({ verifiedHistoricalReleasePair: false })
  );
  assert.equal(result.eligible, false);
  assert.equal(result.decision, W17_AUDIT_CODES.HOLD_CANDIDATE);
  assert.ok(result.blockers.includes(W17_AUDIT_CODES.HISTORICAL_RELEASE_PAIR_UNVERIFIED));
});

// 用例四：新增非 ui_* / browser_* 工具或缺失工具均应触发设备工具冲突
test('混入 browser_navigate 时应触发设备工具冲突并标记浏览器工具', () => {
  const deviceTools = [...makeExpectedTools(), 'browser_navigate'];
  const result = evaluateUpgradeCandidate(makeValidCandidateInput({ deviceTools }));
  assert.equal(result.eligible, false);
  assert.equal(result.decision, W17_AUDIT_CODES.HOLD_CANDIDATE);
  assert.ok(result.blockers.includes(W17_AUDIT_CODES.DEVICE_TOOL_CONFLICT));
  assert.equal(result.toolReport.hasBrowserTools, true);
  assert.ok(result.toolReport.unexpectedTools.includes('browser_navigate'));
});

test('混入额外新工具 desktop_eval 时应触发设备工具冲突', () => {
  const deviceTools = [...makeExpectedTools(), 'desktop_eval'];
  const result = evaluateUpgradeCandidate(makeValidCandidateInput({ deviceTools }));
  assert.equal(result.eligible, false);
  assert.ok(result.blockers.includes(W17_AUDIT_CODES.DEVICE_TOOL_CONFLICT));
  assert.ok(result.toolReport.unexpectedTools.includes('desktop_eval'));
});

test('缺少 ui_scroll 时应触发设备工具冲突并列出缺失工具', () => {
  const deviceTools = makeExpectedTools().filter((name) => name !== 'ui_scroll');
  const result = evaluateUpgradeCandidate(makeValidCandidateInput({ deviceTools }));
  assert.equal(result.eligible, false);
  assert.ok(result.blockers.includes(W17_AUDIT_CODES.DEVICE_TOOL_CONFLICT));
  assert.ok(result.toolReport.missingTools.includes('ui_scroll'));
  // 独立调用唯一性评估也应得到相同结论
  assert.equal(evaluateDeviceToolUniqueness(deviceTools).uniqueAndComplete, false);
});

// 用例五：未匹配插件规则应跳过且不加载
test('未匹配插件规则在过滤与候选评估中均应跳过且不加载', () => {
  const rule = { id: 'legacy-unknown', matched: false };
  const filtered = filterCompatiblePluginRules([rule]);
  assert.equal(filtered.loaded.length, 0);
  assert.equal(filtered.skipped.length, 1);
  assert.equal(filtered.skipped[0].skipped, true);
  assert.equal(filtered.skipped[0].loaded, false);
  assert.equal(filtered.skipped[0].code, W17_AUDIT_CODES.UNMATCHED_PLUGIN_RULE_SKIPPED);

  const result = evaluateUpgradeCandidate(makeValidCandidateInput({ pluginRules: [rule] }));
  assert.equal(result.rules.loaded.length, 0);
  assert.equal(result.rules.skipped.length, 1);
  assert.equal(result.rules.skipped[0].id, 'legacy-unknown');
  assert.equal(result.rules.skipped[0].skipped, true);
  assert.equal(result.rules.skipped[0].loaded, false);
  assert.equal(result.rules.skipped[0].code, W17_AUDIT_CODES.UNMATCHED_PLUGIN_RULE_SKIPPED);
  // 加载列表和对照清单中均不得出现该未匹配规则
  assert.ok(!result.rules.loaded.some((item) => item.id === 'legacy-unknown'));
  assert.ok(!result.comparison.pluginRules.loaded.includes('legacy-unknown'));
  assert.deepEqual(result.comparison.pluginRules.skipped, [
    { id: 'legacy-unknown', code: W17_AUDIT_CODES.UNMATCHED_PLUGIN_RULE_SKIPPED }
  ]);
});

// 用例六：数据格式不可降级时禁止回滚并保留用户数据
test('格式不可降级时应阻断回滚并保留用户数据', () => {
  const rollbackCheck = { layerRollbackCapable: true, formatDowngradeSupported: false };
  const guard = evaluateRollbackFormatGuard(rollbackCheck);
  assert.equal(guard.rollbackAllowed, false);
  assert.equal(guard.preserveUserData, true);
  assert.equal(guard.action, 'STOP_ROLLBACK_KEEP_USER_DATA');
  assert.equal(guard.reasonCode, W17_AUDIT_CODES.ROLLBACK_BLOCKED_INCOMPATIBLE_FORMAT);

  const result = evaluateUpgradeCandidate(makeValidCandidateInput({ rollbackCheck }));
  assert.equal(result.rollbackGuard.rollbackAllowed, false);
  assert.equal(result.rollbackGuard.preserveUserData, true);
  assert.equal(result.rollbackGuard.action, 'STOP_ROLLBACK_KEEP_USER_DATA');
  assert.equal(
    result.rollbackGuard.reasonCode,
    W17_AUDIT_CODES.ROLLBACK_BLOCKED_INCOMPATIBLE_FORMAT
  );
  // 对照清单中的回滚字段应与独立判定结果一致
  assert.deepEqual(result.comparison.rollback, guard);
});
