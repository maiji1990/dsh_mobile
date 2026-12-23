// W18 Preview 试用与默认入口决策的纯逻辑发布门禁模块
// 复用 W15 性能预算门禁与 W17 升级候选审计，不执行外部进程，不在模块加载时产生副作用

import { evaluateW15Budgets } from './w15-perf-gate.mjs';
import { evaluateUpgradeCandidate } from './w17-upgrade-audit.mjs';

// T 验收矩阵编号；T10 显式拆为原生 SSH、远程浏览器、远程内嵌三个独立子项
export const T_GATE_IDS = Object.freeze([
  'T01',
  'T02',
  'T03',
  'T04',
  'T05',
  'T06',
  'T07',
  'T08',
  'T09',
  'T10_SSH_NATIVE',
  'T10_REMOTE_BROWSER',
  'T10_REMOTE_EMBEDDED',
  'T11',
  'T12',
  'T13'
]);

// 本机默认入口切换必须全部通过的 T 验收项；T10_REMOTE_EMBEDDED 独立评估，不阻断本机已验证路径
export const REQUIRED_LOCAL_DEFAULT_T_GATES = Object.freeze([
  'T01',
  'T02',
  'T03',
  'T04',
  'T05',
  'T06',
  'T07',
  'T08',
  'T09',
  'T10_SSH_NATIVE',
  'T10_REMOTE_BROWSER',
  'T11',
  'T12',
  'T13'
]);

// W18 门禁决策与专项结果码
export const W18_GATE_CODES = Object.freeze({
  HOLD_DEFAULT: 'HOLD_DEFAULT',
  NEW_INSTALL_DEFAULT_READY: 'NEW_INSTALL_DEFAULT_READY',
  LEGACY_COMPAT_DOES_NOT_AUTHORIZE_EMBEDDED: 'LEGACY_COMPAT_DOES_NOT_AUTHORIZE_EMBEDDED',
  OPT_OUT_RESPECTED: 'OPT_OUT_RESPECTED',
  ROLLBACK_SAFETY_VERIFIED: 'ROLLBACK_SAFETY_VERIFIED',
  ROLLBACK_SAFETY_VIOLATED: 'ROLLBACK_SAFETY_VIOLATED'
});

// 允许的验收状态取值
const ALLOWED_T_STATUSES = new Set(['PASS', 'FAIL', 'PARTIAL', 'PENDING']);

// 安全与恢复否决项的字段列表
const SAFETY_FLAG_KEYS = Object.freeze([
  'noSecretLeak',
  'noIsolationFailure',
  'noPrivilegeEscalation',
  'noDuplicateWrite',
  'noDataLoss',
  'noFalseStop',
  'nativeRecoveryReachable',
  'zeroBusinessWebViewGatePassed'
]);

// W18-03：旧完整兼容开关绝不能授权内嵌
export function evaluateLegacyCompatSwitch(legacyFullCompatEnabled) {
  const enabled = Boolean(legacyFullCompatEnabled);
  return {
    legacyFullCompatEnabled: enabled,
    mappedMode: enabled ? 'compatible' : 'native',
    authorizesEmbedded: false,
    code: W18_GATE_CODES.LEGACY_COMPAT_DOES_NOT_AUTHORIZE_EMBEDDED
  };
}

// W18-A2：用户退出试用后重启不得反复强制开启
export function evaluateOptOutPersistence({ optedOut, restartCount = 1, forcedReenable = false } = {}) {
  const isOptedOut = optedOut === true;
  const forced = forcedReenable === true;
  return {
    optedOut: isOptedOut,
    restartCount,
    forcedReenable: forced,
    respected: !isOptedOut || !forced,
    effectiveTrialActive: isOptedOut ? forced : true,
    code: W18_GATE_CODES.OPT_OUT_RESPECTED
  };
}

// W18-A3：撤回试用不得依赖卸载、清空用户数据或降低校验
export function evaluateTrialRollbackSafety({
  requiresUninstall = false,
  wipesUserData = false,
  lowersSecurityChecks = false,
  keepsNativeRecovery = true,
  remoteEmbeddedStaysDisabled = true
} = {}) {
  const passed =
    requiresUninstall === false &&
    wipesUserData === false &&
    lowersSecurityChecks === false &&
    keepsNativeRecovery === true &&
    remoteEmbeddedStaysDisabled === true;
  return {
    passed,
    requiresUninstall: requiresUninstall === true,
    wipesUserData: wipesUserData === true,
    lowersSecurityChecks: lowersSecurityChecks === true,
    keepsNativeRecovery: keepsNativeRecovery === true,
    remoteEmbeddedStaysDisabled: remoteEmbeddedStaysDisabled === true,
    code: passed ? W18_GATE_CODES.ROLLBACK_SAFETY_VERIFIED : W18_GATE_CODES.ROLLBACK_SAFETY_VIOLATED
  };
}

// 将单个 T 验收输入归一为 PASS / FAIL / PARTIAL / PENDING 状态
function normalizeTStatus(id, raw) {
  // T03 必须同时具备自动化通过与真实模型真机操作
  if (id === 'T03') {
    if (typeof raw === 'boolean') {
      return { status: raw ? 'PASS' : 'FAIL', missingRealModel: false };
    }
    if (raw && typeof raw === 'object') {
      const automationPassed = raw.automationPassed === true;
      const realModelPassed = raw.realModelPassed === true;
      if (automationPassed && realModelPassed) {
        return { status: 'PASS', missingRealModel: false };
      }
      if (automationPassed && !realModelPassed) {
        return { status: 'PARTIAL', missingRealModel: true };
      }
      if (raw.status === 'FAIL') {
        return { status: 'FAIL', missingRealModel: false };
      }
      return { status: 'PENDING', missingRealModel: false };
    }
    return { status: 'PENDING', missingRealModel: false };
  }

  if (typeof raw === 'boolean') {
    return { status: raw ? 'PASS' : 'FAIL', missingRealModel: false };
  }
  if (raw && typeof raw === 'object') {
    const status = typeof raw.status === 'string' ? raw.status.toUpperCase() : 'PENDING';
    return {
      status: ALLOWED_T_STATUSES.has(status) ? status : 'PENDING',
      detail: raw.detail ?? null,
      missingRealModel: false
    };
  }
  return { status: 'PENDING', missingRealModel: false };
}

// 判断批准设备范围是否非空
function hasApprovedDeviceScope(input) {
  const scope = input.approvedDeviceScope ?? input.approvedDeviceScopes ?? input.approvedDevices;
  if (typeof scope === 'string') {
    return scope.trim().length > 0;
  }
  if (Array.isArray(scope)) {
    return scope.length > 0;
  }
  return scope != null && typeof scope === 'object' && Object.keys(scope).length > 0;
}

// W18 聚合评审：合并 T01–T13、P1–P7、W17 升级、平台矩阵与安全恢复否决项
export function evaluateW18ReleaseGate(input = {}) {
  const source = input && typeof input === 'object' ? input : {};
  const rawTGates = source.tGates && typeof source.tGates === 'object' ? source.tGates : {};
  const blockers = [];

  // 逐项归一 T 验收状态
  const tGates = {};
  for (const id of T_GATE_IDS) {
    const normalized = normalizeTStatus(id, rawTGates[id]);
    tGates[id] = {
      status: normalized.status,
      detail: normalized.detail ?? null
    };
  }

  // 本机默认入口必过项：非 PASS 一律进入阻断项
  for (const id of REQUIRED_LOCAL_DEFAULT_T_GATES) {
    const status = tGates[id].status;
    if (status === 'PASS') {
      continue;
    }
    if (id === 'T03' && status === 'PARTIAL') {
      blockers.push('T03_REAL_MODEL_PENDING');
      continue;
    }
    blockers.push(`${id}_NOT_PASS`);
  }

  // 远程内嵌独立评估：未通过时保持关闭，不计入本机默认路径阻断
  const remoteEmbeddedBlockers = [];
  const remoteEmbeddedPassed = tGates.T10_REMOTE_EMBEDDED.status === 'PASS';
  if (!remoteEmbeddedPassed) {
    remoteEmbeddedBlockers.push('T10_REMOTE_EMBEDDED_NOT_PASS');
  }

  // 性能门禁：复用 W15 预算判定并合并其阻断项
  const perf = evaluateW15Budgets(source.perf ?? {});
  for (const item of perf.blockers) {
    blockers.push(item);
  }

  // 升级门禁：允许直接传入已评估结果，否则调用 W17 审计
  const upgrade =
    source.upgrade &&
    typeof source.upgrade === 'object' &&
    typeof source.upgrade.eligible === 'boolean' &&
    Array.isArray(source.upgrade.blockers)
      ? source.upgrade
      : evaluateUpgradeCandidate(source.upgrade ?? {});
  const upgradeReady = upgrade.eligible === true;
  if (!upgradeReady) {
    for (const code of upgrade.blockers) {
      blockers.push(code);
    }
  }

  // 平台矩阵：任一缺失即阻断
  const platformFields = [
    ['minSupportedApi', 'PLATFORM_MIN_SUPPORTED_API_PENDING'],
    ['android17Device', 'PLATFORM_ANDROID17_PENDING'],
    ['vendorRom', 'PLATFORM_VENDOR_ROM_PENDING'],
    ['multiEngine', 'PLATFORM_MULTI_ENGINE_PENDING'],
    ['browserDualPaths', 'PLATFORM_BROWSER_DUAL_PATHS_PENDING']
  ];
  for (const [field, code] of platformFields) {
    if (source[field] !== true) {
      blockers.push(code);
    }
  }

  // 安全与恢复否决项：任一违例即阻断
  const safetyResults = {};
  let safetyAllSatisfied = true;
  for (const key of SAFETY_FLAG_KEYS) {
    const satisfied = source[key] === true;
    safetyResults[key] = satisfied;
    if (!satisfied) {
      safetyAllSatisfied = false;
      blockers.push(`${key.toUpperCase()}_VIOLATED`);
    }
  }

  // 退出偏好与撤回安全专项守卫
  const optOut = evaluateOptOutPersistence(source.optOut ?? {});
  if (source.optOut && !optOut.respected) {
    blockers.push('OPT_OUT_NOT_RESPECTED');
  }
  const rollbackSafety = evaluateTrialRollbackSafety(source.rollbackSafety ?? {});
  if (!rollbackSafety.passed) {
    blockers.push(W18_GATE_CODES.ROLLBACK_SAFETY_VIOLATED);
  }

  // 旧兼容开关语义：始终不授权内嵌
  const legacyCompat = evaluateLegacyCompatSwitch(source.legacyFullCompatEnabled);

  // W18a Preview 试用：核心安全恢复、撤回安全、退出尊重、升级就绪与批准设备范围全部满足才可开放
  const allowPreviewTrial =
    safetyAllSatisfied &&
    rollbackSafety.passed &&
    optOut.respected &&
    upgradeReady &&
    hasApprovedDeviceScope(source);

  // W18b 新安装默认翻转：零阻断且已观察 Preview 试用
  const allowNewInstallDefaultFlip =
    blockers.length === 0 && source.previewTrialObserved === true;

  // W18c 旧用户迁移：独立评估，且不得把旧兼容开关当作内嵌授权
  const allowLegacyUserMigration =
    allowNewInstallDefaultFlip === true && source.explicitUserMigrationEvaluated === true;

  // 生产内嵌开关：需默认翻转与生产内嵌批准同时满足
  const allowProductionEmbedded =
    allowNewInstallDefaultFlip === true && source.productionEmbeddedApproved === true;

  // 远程内嵌开关：需 T10 远程内嵌通过、真机目标隔离与生产内嵌批准同时满足
  const allowRemoteEmbedded =
    tGates.T10_REMOTE_EMBEDDED.status === 'PASS' &&
    source.remoteEmbeddedDeviceIsolated === true &&
    allowProductionEmbedded === true;

  // 最终决策
  const decision =
    blockers.length === 0 && allowNewInstallDefaultFlip
      ? W18_GATE_CODES.NEW_INSTALL_DEFAULT_READY
      : W18_GATE_CODES.HOLD_DEFAULT;

  return {
    tGates,
    perf,
    upgrade,
    platform: {
      minSupportedApi: source.minSupportedApi === true,
      android17Device: source.android17Device === true,
      vendorRom: source.vendorRom === true,
      multiEngine: source.multiEngine === true,
      browserDualPaths: source.browserDualPaths === true
    },
    safety: safetyResults,
    optOut,
    rollbackSafety,
    legacyCompat,
    legacyCompatAuthorizesEmbedded: false,
    remoteEmbeddedBlockers,
    allowRemoteEmbedded,
    allowPreviewTrial,
    allowNewInstallDefaultFlip,
    allowLegacyUserMigration,
    allowProductionEmbedded,
    blockers,
    decision
  };
}
