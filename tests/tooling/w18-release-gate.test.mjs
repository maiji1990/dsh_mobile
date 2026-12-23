// W18 发布门禁单元测试：锁定当前仓库真实基线为 HOLD_DEFAULT，并验证专项守卫与合成全通过路径
// 仅使用纯逻辑函数与本地锁文件/审计文件读取，不启动子进程

import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { dirname, resolve } from 'node:path';

import {
  T_GATE_IDS,
  REQUIRED_LOCAL_DEFAULT_T_GATES,
  W18_GATE_CODES,
  evaluateLegacyCompatSwitch,
  evaluateOptOutPersistence,
  evaluateTrialRollbackSafety,
  evaluateW18ReleaseGate
} from '../../tooling/w18-release-gate.mjs';
import {
  buildRepoUpgradeComparison,
  W17_AUDIT_CODES
} from '../../tooling/w17-upgrade-audit.mjs';

// 以测试文件位置解析仓库根，读取构建锁、资产锁与审计文件
const __dirname = dirname(fileURLToPath(import.meta.url));
const repoRoot = resolve(__dirname, '..', '..');
const buildLockText = readFileSync(resolve(repoRoot, 'runtime-bundle', 'runtime-build.lock'), 'utf8');
const assetsLockText = readFileSync(resolve(repoRoot, 'runtime-bundle', 'runtime-assets.lock'), 'utf8');
const freeAudit = JSON.parse(
  readFileSync(resolve(repoRoot, 'docs', 'migration', 'parity', '2026-12-21-webui-free-audit.json'), 'utf8')
);

// 构造当前仓库真实基线对应的升级评估结果
const { comparison: _unusedComparison, ...repoUpgrade } = buildRepoUpgradeComparison({
  buildLockText,
  assetsLockText,
  freeAudit
});

// 构造 P1–P7 全部达标的性能输入
function createAllPassPerf() {
  return {
    P1: { p50Ms: 280 },
    P2: { p50Ms: 11000 },
    P3: { p50Ms: 1400 },
    P4: { p50Ms: 180, maxNavigations: 0, recycledCount: 0 },
    P5: { imeFeedbackP95Ms: 90, scrollOverBudgetRate: 0.04 },
    P6: {
      baselineC: { interactiveP95: 1000, steadyPssKiB: 200000 },
      candidateD: { interactiveP95: 1050, steadyPssKiB: 210000 }
    },
    P7: {
      durationMinutes: 30,
      bgFgSwitches: 20,
      zeroCrash: true,
      zeroAnr: true,
      zeroDuplicateSend: true,
      zeroFalseStop: true,
      zeroLeak: true
    }
  };
}

// 构造安全与恢复 8 项全部满足的标志
function createAllPassSafety() {
  return {
    noSecretLeak: true,
    noIsolationFailure: true,
    noPrivilegeEscalation: true,
    noDuplicateWrite: true,
    noDataLoss: true,
    noFalseStop: true,
    nativeRecoveryReachable: true,
    zeroBusinessWebViewGatePassed: true
  };
}

// 构造本机默认路径全项达标的合成基准输入
function createFullPassInput(overrides = {}) {
  const tGates = {};
  for (const id of REQUIRED_LOCAL_DEFAULT_T_GATES) {
    tGates[id] = id === 'T03' ? { automationPassed: true, realModelPassed: true } : { status: 'PASS' };
  }
  tGates.T10_REMOTE_EMBEDDED = { status: 'PENDING' };

  return {
    tGates,
    perf: createAllPassPerf(),
    upgrade: { eligible: true, blockers: [] },
    minSupportedApi: true,
    android17Device: true,
    vendorRom: true,
    multiEngine: true,
    browserDualPaths: true,
    ...createAllPassSafety(),
    optOut: { optedOut: false, restartCount: 1, forcedReenable: false },
    rollbackSafety: {},
    previewTrialObserved: true,
    explicitUserMigrationEvaluated: true,
    approvedDeviceScope: ['M2007J1SC'],
    productionEmbeddedApproved: false,
    remoteEmbeddedDeviceIsolated: false,
    ...overrides
  };
}

// 用例 1：当前仓库真实基线必须锁定 HOLD_DEFAULT 并精准命中阻断项
test('当前仓库真实基线评审锁定 HOLD_DEFAULT 且命中关键阻断项', () => {
  const tGates = {
    T01: { status: 'PASS' },
    T02: { status: 'PASS' },
    T03: { automationPassed: true, realModelPassed: false },
    T04: { status: 'PASS' },
    T05: { status: 'PASS' },
    T06: { status: 'PASS' },
    T07: { status: 'PASS' },
    T08: { status: 'PARTIAL' },
    T09: { status: 'PARTIAL' },
    T10_SSH_NATIVE: { status: 'PASS' },
    T10_REMOTE_BROWSER: { status: 'PASS' },
    T10_REMOTE_EMBEDDED: { status: 'PENDING' },
    T11: { status: 'PARTIAL' },
    T12: { status: 'PARTIAL' },
    T13: { status: 'PASS' }
  };

  // P3 取仓库当前热重载中位数，P1/P2/P4–P7 作为待测项传入
  const perf = {
    P3: { p50Ms: 2245.5 },
    P1: {},
    P2: {},
    P4: {},
    P5: {},
    P6: {},
    P7: {}
  };

  const result = evaluateW18ReleaseGate({
    tGates,
    perf,
    upgrade: repoUpgrade,
    minSupportedApi: false,
    android17Device: true,
    vendorRom: false,
    multiEngine: false,
    browserDualPaths: true
  });

  // 决策与开关全部保持关闭
  assert.equal(result.decision, W18_GATE_CODES.HOLD_DEFAULT);
  assert.equal(result.allowPreviewTrial, false);
  assert.equal(result.allowNewInstallDefaultFlip, false);
  assert.equal(result.allowLegacyUserMigration, false);
  assert.equal(result.allowProductionEmbedded, false);
  assert.equal(result.allowRemoteEmbedded, false);
  assert.equal(result.legacyCompatAuthorizesEmbedded, false);

  // T03 只完成自动化时必须是部分通过
  assert.equal(result.tGates.T03.status, 'PARTIAL');
  // P3 超过 1500ms 预算必须失败
  assert.equal(result.perf.items.P3.status, 'FAIL');

  // 精准命中关键阻断项
  assert.ok(result.blockers.includes('T03_REAL_MODEL_PENDING'));
  assert.ok(result.blockers.some(item => item?.id === 'P3'));
  assert.ok(result.blockers.includes(W17_AUDIT_CODES.SIGNATURE_OR_COMMIT_UNVERIFIED));
  assert.ok(result.blockers.includes(W17_AUDIT_CODES.HISTORICAL_RELEASE_PAIR_UNVERIFIED));
  assert.ok(result.blockers.includes('PLATFORM_VENDOR_ROM_PENDING'));
  assert.ok(result.blockers.includes('PLATFORM_MULTI_ENGINE_PENDING'));

  // 远程内嵌未通过进入独立阻断列表
  assert.ok(result.remoteEmbeddedBlockers.includes('T10_REMOTE_EMBEDDED_NOT_PASS'));
});

// 用例 2：旧完整兼容开关双向均不得授权内嵌
test('旧兼容开关绝不授权内嵌（W18-03）', () => {
  for (const enabled of [true, false]) {
    const result = evaluateLegacyCompatSwitch(enabled);
    assert.equal(result.legacyFullCompatEnabled, enabled);
    assert.equal(result.authorizesEmbedded, false);
    assert.equal(result.code, W18_GATE_CODES.LEGACY_COMPAT_DOES_NOT_AUTHORIZE_EMBEDDED);
  }

  // 全通过基准中打开旧兼容开关但未批准生产内嵌，仍不得开启内嵌
  const fullPassWithLegacyCompat = evaluateW18ReleaseGate(
    createFullPassInput({ legacyFullCompatEnabled: true, productionEmbeddedApproved: false })
  );
  assert.equal(fullPassWithLegacyCompat.legacyCompatAuthorizesEmbedded, false);
  assert.equal(fullPassWithLegacyCompat.allowProductionEmbedded, false);
});

// 用例 3：退出试用偏好持久化与撤回安全守卫
test('退出试用后重启不被强制重新开启（W18-A2）', () => {
  const respected = evaluateOptOutPersistence({ optedOut: true, restartCount: 3, forcedReenable: false });
  assert.equal(respected.respected, true);
  assert.equal(respected.effectiveTrialActive, false);

  // 被强制重新开启时在聚合门禁中触发阻断并关闭 Preview 试用
  const forced = evaluateW18ReleaseGate(
    createFullPassInput({ optOut: { optedOut: true, restartCount: 3, forcedReenable: true } })
  );
  assert.ok(forced.blockers.includes('OPT_OUT_NOT_RESPECTED'));
  assert.equal(forced.allowPreviewTrial, false);
});

// 用例 3（续）：撤回安全任一违例即阻断
test('撤回安全守卫各项违例均阻断发布门禁（W18-A3）', () => {
  const violatingCases = [
    { requiresUninstall: true },
    { wipesUserData: true },
    { lowersSecurityChecks: true },
    { keepsNativeRecovery: false },
    { remoteEmbeddedStaysDisabled: false }
  ];

  for (const violating of violatingCases) {
    const direct = evaluateTrialRollbackSafety(violating);
    assert.equal(direct.passed, false);
    assert.equal(direct.code, W18_GATE_CODES.ROLLBACK_SAFETY_VIOLATED);

    const gated = evaluateW18ReleaseGate(createFullPassInput({ rollbackSafety: violating }));
    assert.ok(gated.blockers.includes(W18_GATE_CODES.ROLLBACK_SAFETY_VIOLATED));
  }
});

// 用例 4：全项合成达标时放行新安装默认，但未验收的远程内嵌保持关闭
test('全项合成满足时放行新安装默认并独立保持远程内嵌关闭', () => {
  const result = evaluateW18ReleaseGate(createFullPassInput());
  assert.equal(result.decision, W18_GATE_CODES.NEW_INSTALL_DEFAULT_READY);
  assert.equal(result.allowNewInstallDefaultFlip, true);
  assert.equal(result.allowLegacyUserMigration, true);
  assert.equal(result.allowProductionEmbedded, false);
  assert.equal(result.allowRemoteEmbedded, false);
  assert.equal(result.remoteEmbeddedBlockers.includes('T10_REMOTE_EMBEDDED_NOT_PASS'), true);
});

// 用例 4（续）：任意单阻断项均将决策翻回 HOLD_DEFAULT
test('单个阻断项即翻回 HOLD_DEFAULT 并关闭迁移与默认翻转', () => {
  const perfWithP3OverBudget = createAllPassPerf();
  perfWithP3OverBudget.P3 = { p50Ms: 2000 };

  const tGatesWithRealModelPending = createFullPassInput().tGates;
  tGatesWithRealModelPending.T03 = { automationPassed: true, realModelPassed: false };

  const singleBreakCases = [
    { name: 'P3 超预算', overrides: { perf: perfWithP3OverBudget } },
    { name: 'T03 缺真实模型', overrides: { tGates: tGatesWithRealModelPending } },
    { name: '秘密泄露', overrides: { noSecretLeak: false } },
    { name: '缺厂商 ROM 验证', overrides: { vendorRom: false } },
    { name: '零业务 WebView 门禁未通过', overrides: { zeroBusinessWebViewGatePassed: false } }
  ];

  for (const singleBreak of singleBreakCases) {
    const result = evaluateW18ReleaseGate(createFullPassInput(singleBreak.overrides));
    assert.equal(result.decision, W18_GATE_CODES.HOLD_DEFAULT, singleBreak.name);
    assert.equal(result.allowNewInstallDefaultFlip, false, singleBreak.name);
    assert.equal(result.allowLegacyUserMigration, false, singleBreak.name);
  }
});

// 用例 4（续）：远程内嵌仅在独立证据齐备时放开
test('远程内嵌仅在生产内嵌批准、T10 通过与真机隔离同时满足时开启', () => {
  const pendingProduction = evaluateW18ReleaseGate(
    createFullPassInput({
      productionEmbeddedApproved: false,
      tGates: { ...createFullPassInput().tGates, T10_REMOTE_EMBEDDED: { status: 'PASS' } },
      remoteEmbeddedDeviceIsolated: true
    })
  );
  assert.equal(pendingProduction.allowProductionEmbedded, false);
  assert.equal(pendingProduction.allowRemoteEmbedded, false);

  const notIsolated = evaluateW18ReleaseGate(
    createFullPassInput({
      productionEmbeddedApproved: true,
      tGates: { ...createFullPassInput().tGates, T10_REMOTE_EMBEDDED: { status: 'PASS' } },
      remoteEmbeddedDeviceIsolated: false
    })
  );
  assert.equal(notIsolated.allowProductionEmbedded, true);
  assert.equal(notIsolated.allowRemoteEmbedded, false);

  const approved = evaluateW18ReleaseGate(
    createFullPassInput({
      productionEmbeddedApproved: true,
      tGates: { ...createFullPassInput().tGates, T10_REMOTE_EMBEDDED: { status: 'PASS' } },
      remoteEmbeddedDeviceIsolated: true
    })
  );
  assert.equal(approved.allowProductionEmbedded, true);
  assert.equal(approved.allowRemoteEmbedded, true);
});

// 确认导出的 T 编号集合覆盖 T01–T13 且 T10 已拆分为三个子项
test('T 验收编号常量覆盖完整且 T10 拆分为三个子项', () => {
  assert.equal(T_GATE_IDS.length, 15);
  assert.ok(T_GATE_IDS.includes('T10_SSH_NATIVE'));
  assert.ok(T_GATE_IDS.includes('T10_REMOTE_BROWSER'));
  assert.ok(T_GATE_IDS.includes('T10_REMOTE_EMBEDDED'));
  assert.equal(REQUIRED_LOCAL_DEFAULT_T_GATES.includes('T10_REMOTE_EMBEDDED'), false);
  assert.equal(REQUIRED_LOCAL_DEFAULT_T_GATES.length, 14);
});
