// W19 退役/清理门禁纯逻辑模块
// 复用 W18 发布门禁结论，校验仓库保留边界、观察期与逐项清理准入条件；
// 不启动外部进程，不在模块加载时执行任何副作用。

import { existsSync } from 'node:fs';
import { evaluateW18ReleaseGate, W18_GATE_CODES } from './w18-release-gate.mjs';

// W19 门禁决策与专项阻断码
export const W19_GATE_CODES = Object.freeze({
  HOLD_RETIREMENT: 'HOLD_RETIREMENT',
  SINGLE_ITEM_RETIREMENT_ALLOWED: 'SINGLE_ITEM_RETIREMENT_ALLOWED',
  W18_DEFAULT_NOT_FLIPPED: 'W18_DEFAULT_NOT_FLIPPED',
  OBSERVATION_PERIOD_NOT_COMPLETE: 'OBSERVATION_PERIOD_NOT_COMPLETE',
  FORBIDDEN_BULK_OR_CORE_DELETION: 'FORBIDDEN_BULK_OR_CORE_DELETION',
  UNRESOLVED_INCIDENT_BLOCKERS: 'UNRESOLVED_INCIDENT_BLOCKERS',
  REMAINING_CONSUMERS_EXIST: 'REMAINING_CONSUMERS_EXIST',
  MISSING_ALTERNATIVE_PATH_EVIDENCE: 'MISSING_ALTERNATIVE_PATH_EVIDENCE',
  MISSING_REVERT_PLAN: 'MISSING_REVERT_PLAN',
  UNRESOLVED_FALLBACK_DEPENDENCY: 'UNRESOLVED_FALLBACK_DEPENDENCY',
  RETENTION_BOUNDARY_MISSING: 'RETENTION_BOUNDARY_MISSING'
});

// ADR-0055 架构下永久保留的核心边界文件清单（与仓库真实路径保持一致）
export const RETENTION_BOUNDARIES = Object.freeze({
  restrictedWebViewPortal: Object.freeze([
    'src/DshMobile.Android/Portal/PortalSurface.cs',
    'src/DshMobile.Android/Portal/PortalFiles.cs',
    'src/DshMobile.Runtime/Hosting/PortalHostBridge.cs',
    'src/DshMobile.Runtime/Plugins/HostBridge/client.js'
  ]),
  workspaceFiles: Object.freeze([
    'src/DshMobile.Core/Files/WorkspaceFileSystem.cs',
    'src/DshMobile.Android/Files/DocumentPicker.cs',
    'src/DshMobile.Android/Files/DiffReviewActivity.cs'
  ]),
  terminal: Object.freeze([
    'src/DshMobile.Android/Terminal/TerminalActivity.cs',
    'src/DshMobile.Core/Terminal/TerminalEmulator.cs',
    'src/DshMobile.Native/NativePty.cs'
  ]),
  sshRemote: Object.freeze([
    'src/DshMobile.Android/Remote/AndroidSshKeySource.cs',
    'src/DshMobile.Android/Remote/CsRemoteConnection.cs',
    'src/DshMobile.Runtime/Remote/RemoteSshConnector.cs'
  ]),
  relayApproval: Object.freeze([
    'src/DshMobile.Android/Automation/Relay/CsRelay.cs',
    'src/DshMobile.Runtime/Automation/Relay/RelayCoordinator.cs',
    'src/DshMobile.Runtime/Automation/Relay/RelayGate.cs'
  ]),
  runtimeAndRecovery: Object.freeze([
    'src/DshMobile.Android/MainActivity.cs',
    'src/DshMobile.Android/MainActivity.Launch.cs',
    'src/DshMobile.Android/Bridge/BridgeHost.cs',
    'src/DshMobile.Android/Bridge/AndroidPortalHostBridge.cs',
    'src/DshMobile.Application/Runtime/RuntimeCoordinator.cs'
  ]),
  historicalFixture: Object.freeze([
    'tests/fixtures/webui/mobile-panel.html'
  ])
});

// 观察期必须全部为 true 的关键问题复核字段
const OBSERVATION_CLEAR_KEYS = Object.freeze([
  'blankScreen',
  'crashExit',
  'degradation',
  'approval',
  'upgrade',
  'offline'
]);

// 核心能力与批量删除保护关键字（统一转为小写后匹配）
const FORBIDDEN_DELETION_PATTERNS = Object.freeze([
  'dshmobile.agent',
  'files/',
  'terminal/',
  'remote/',
  'automation/',
  'relay/',
  'user-data',
  'morefragment',
  'runtimecoordinator',
  'fullwebuicompatkey',
  'mobile-panel.html',
  'portalsurface',
  'portalhostbridge',
  'androidportalhostbridge'
]);

// 将路径统一为小写正斜杠形式，便于匹配保护关键字
function normalizeTargetPath(targetPath) {
  return String(targetPath ?? '')
    .replace(/\\/g, '/')
    .toLowerCase();
}

// 判断路径是否命中核心能力或批量删除保护
function matchesForbiddenDeletionPattern(targetPath) {
  const normalized = normalizeTargetPath(targetPath);
  if (normalized.length === 0) {
    return false;
  }
  return FORBIDDEN_DELETION_PATTERNS.some((pattern) => normalized.includes(pattern));
}

// 判断剩余消费者是否非空：数组长度大于 0 或数字大于 0
function hasRemainingConsumers(remainingConsumers) {
  if (Array.isArray(remainingConsumers)) {
    return remainingConsumers.length > 0;
  }
  if (typeof remainingConsumers === 'number') {
    return remainingConsumers > 0;
  }
  if (remainingConsumers && typeof remainingConsumers === 'object') {
    return Object.keys(remainingConsumers).length > 0;
  }
  return false;
}

// 检查仓库保留边界关键文件是否全部存在
export function verifyRepoRetentionBoundaries(repoRoot) {
  const baseRoot = typeof repoRoot === 'string' && repoRoot.length > 0 ? repoRoot : '.';
  const missing = [];
  let checkedCount = 0;
  for (const files of Object.values(RETENTION_BOUNDARIES)) {
    for (const relativePath of files) {
      checkedCount += 1;
      const normalizedRelative = relativePath.replace(/\\/g, '/');
      const candidatePath = `${baseRoot.replace(/[\\/]+$/, '')}/${normalizedRelative}`;
      if (!existsSync(candidatePath)) {
        missing.push(relativePath);
      }
    }
  }
  return {
    intact: missing.length === 0,
    checkedCount,
    missing,
    boundaries: RETENTION_BOUNDARIES
  };
}

// W19 核心/批量删除拦截与逐项准入评审
export function evaluateW19RetirementGate(input = {}) {
  const source = input && typeof input === 'object' ? input : {};
  const globalBlockers = [];

  // 全局门槛一：W18 发布门禁必须达到新安装默认就绪
  const w18 =
    source.w18Result && typeof source.w18Result === 'object'
      ? source.w18Result
      : evaluateW18ReleaseGate(source.w18Input ?? {});
  if (w18.decision !== W18_GATE_CODES.NEW_INSTALL_DEFAULT_READY) {
    globalBlockers.push(W19_GATE_CODES.W18_DEFAULT_NOT_FLIPPED);
  }

  // 全局门槛二：观察周期至少完成 1 轮
  if (!(Number(source.observationCyclesCompleted) >= 1)) {
    globalBlockers.push(W19_GATE_CODES.OBSERVATION_PERIOD_NOT_COMPLETE);
  }

  // 全局门槛三：观察期关键问题复核六项均须为 true
  const observationClear =
    source.observationClear && typeof source.observationClear === 'object'
      ? source.observationClear
      : {};
  const allObservationClear = OBSERVATION_CLEAR_KEYS.every(
    (key) => observationClear[key] === true
  );
  if (!allObservationClear) {
    globalBlockers.push(W19_GATE_CODES.UNRESOLVED_INCIDENT_BLOCKERS);
  }

  // 全局门槛四：保留边界检查结果不得显式为缺失
  if (source.retentionCheck && source.retentionCheck.intact === false) {
    globalBlockers.push(W19_GATE_CODES.RETENTION_BOUNDARY_MISSING);
  }

  // 逐项候选清理检查
  const rawCandidates = Array.isArray(source.candidates) ? source.candidates : [];
  const approvedItems = [];
  const retainedItems = [];

  for (const candidate of rawCandidates) {
    const item = candidate && typeof candidate === 'object' ? candidate : {};
    const itemBlockers = [];

    // 批量删除、触及核心能力或路径命中核心保护清单，一律阻断
    if (
      item.isBulk === true ||
      item.touchesCoreCapability === true ||
      matchesForbiddenDeletionPattern(item.targetPath)
    ) {
      itemBlockers.push(W19_GATE_CODES.FORBIDDEN_BULK_OR_CORE_DELETION);
    }

    // 仍存在剩余消费者时阻断
    if (hasRemainingConsumers(item.remainingConsumers)) {
      itemBlockers.push(W19_GATE_CODES.REMAINING_CONSUMERS_EXIST);
    }

    // 替代路径未经测试时阻断
    if (item.alternativePathTested !== true) {
      itemBlockers.push(W19_GATE_CODES.MISSING_ALTERNATIVE_PATH_EVIDENCE);
    }

    // 回退方案未记录时阻断
    if (item.revertPlanDocumented !== true) {
      itemBlockers.push(W19_GATE_CODES.MISSING_REVERT_PLAN);
    }

    // 回退依赖未解除时阻断
    if (item.fallbackDependencyResolved !== true) {
      itemBlockers.push(W19_GATE_CODES.UNRESOLVED_FALLBACK_DEPENDENCY);
    }

    const itemRecord = {
      id: item.id ?? null,
      targetPath: item.targetPath ?? null
    };

    // 仅当全局无阻断且单项无阻断时允许清理，否则强制保留并附带原因
    if (globalBlockers.length === 0 && itemBlockers.length === 0) {
      approvedItems.push({ ...itemRecord, approved: true });
    } else {
      retainedItems.push({ ...itemRecord, approved: false, blockers: itemBlockers });
    }
  }

  // 总结论：全局无阻断且至少存在一个通过准入的单项，才允许删除
  const allowAnyDeletion = globalBlockers.length === 0 && approvedItems.length > 0;
  const decision = allowAnyDeletion
    ? W19_GATE_CODES.SINGLE_ITEM_RETIREMENT_ALLOWED
    : W19_GATE_CODES.HOLD_RETIREMENT;

  return {
    decision,
    allowAnyDeletion,
    w18Decision: w18.decision,
    globalBlockers,
    approvedItems,
    retainedItems
  };
}
