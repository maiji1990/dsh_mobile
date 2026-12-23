// W17 升级审计纯逻辑模块：解析构建锁与资产锁，评估升级候选是否具备放行条件。
// 本模块不读写文件、不启动子进程、无任何模块级副作用，全部判定均由入参推导。

// 期望的 ui_* 设备工具全集（唯一对 Agent 暴露的设备工具命名空间，browser_* 已删除）
export const EXPECTED_DEVICE_TOOLS = Object.freeze([
  'ui_click',
  'ui_find',
  'ui_get_element',
  'ui_list_devices',
  'ui_press_key',
  'ui_screenshot',
  'ui_scroll',
  'ui_set_text',
  'ui_snapshot',
  'ui_wait_for'
]);

// W17 审计结果码：候选放行、暂缓、各类阻断项与回滚格式保护
export const W17_AUDIT_CODES = Object.freeze({
  CANDIDATE_READY: 'CANDIDATE_READY',
  HOLD_CANDIDATE: 'HOLD_CANDIDATE',
  SIGNATURE_OR_COMMIT_UNVERIFIED: 'SIGNATURE_OR_COMMIT_UNVERIFIED',
  HISTORICAL_RELEASE_PAIR_UNVERIFIED: 'HISTORICAL_RELEASE_PAIR_UNVERIFIED',
  CANDIDATE_SHA256_MISSING: 'CANDIDATE_SHA256_MISSING',
  DEVICE_TOOL_CONFLICT: 'DEVICE_TOOL_CONFLICT',
  UNMATCHED_PLUGIN_RULE_SKIPPED: 'UNMATCHED_PLUGIN_RULE_SKIPPED',
  ROLLBACK_BLOCKED_INCOMPATIBLE_FORMAT: 'ROLLBACK_BLOCKED_INCOMPATIBLE_FORMAT'
});

// 候选层 SHA-256 必须为 64 位十六进制字符串
const SHA256_PATTERN = /^[0-9a-f]{64}$/i;

// 解析 KEY=VALUE 格式的构建锁文本，忽略空行与 # 注释行，返回键值对象
export function parseBuildLock(text) {
  const result = {};
  if (typeof text !== 'string') return result;
  for (const rawLine of text.split(/\r?\n/)) {
    const line = rawLine.trim();
    // 跳过空行与注释行
    if (line.length === 0 || line.startsWith('#')) continue;
    const separatorIndex = line.indexOf('=');
    // 不含等号的行不是有效键值对，直接忽略
    if (separatorIndex <= 0) continue;
    const key = line.slice(0, separatorIndex).trim();
    const value = line.slice(separatorIndex + 1).trim();
    if (!key) continue;
    result[key] = value;
  }
  return result;
}

// 解析资产锁文本：每行格式为 <file> <sha256> <url>，忽略空行与 # 注释行
export function parseAssetsLock(text) {
  const result = [];
  if (typeof text !== 'string') return result;
  for (const rawLine of text.split(/\r?\n/)) {
    const line = rawLine.trim();
    // 跳过空行与注释行
    if (line.length === 0 || line.startsWith('#')) continue;
    // 以空白分隔出文件名、SHA-256 与下载地址三列
    const parts = line.split(/\s+/);
    if (parts.length < 3) continue;
    const [file, sha256, url] = parts;
    result.push({ file, sha256, url });
  }
  return result;
}

// 兼容插件规则过滤：仅 matched === true 的规则允许加载，未匹配规则一律跳过并附稳定错误码
export function filterCompatiblePluginRules(pluginRules) {
  const loaded = [];
  const skipped = [];
  const ruleList = Array.isArray(pluginRules) ? pluginRules : [];
  for (const rule of ruleList) {
    if (!rule || typeof rule !== 'object') continue;
    if (rule.matched === true) {
      // 匹配成功的规则照常加载，保留原始字段
      loaded.push({ ...rule, loaded: true });
    } else {
      // 未匹配规则严禁加载，只记录为跳过并标注原因码
      skipped.push({
        ...rule,
        skipped: true,
        loaded: false,
        code: W17_AUDIT_CODES.UNMATCHED_PLUGIN_RULE_SKIPPED
      });
    }
  }
  return { loaded, skipped };
}

// 归一化设备工具条目：既接受字符串名称，也接受带 name 字段的对象
function getDeviceToolName(tool) {
  if (typeof tool === 'string') return tool;
  if (tool && typeof tool === 'object' && typeof tool.name === 'string') return tool.name;
  return '';
}

// 评估 ui_* 设备工具唯一性与完整性：必须恰好包含期望的 10 个工具，不得出现 browser_* 或额外工具
export function evaluateDeviceToolUniqueness(deviceTools) {
  const toolList = Array.isArray(deviceTools) ? deviceTools : [];
  const toolNames = toolList.map(getDeviceToolName).filter((name) => name.length > 0);
  const expectedSet = new Set(EXPECTED_DEVICE_TOOLS);
  const nameCounts = new Map();
  for (const name of toolNames) {
    nameCounts.set(name, (nameCounts.get(name) ?? 0) + 1);
  }
  // 不在期望清单中的工具（含 browser_* 与其他新设备工具）按首次出现顺序去重列出
  const unexpectedTools = [];
  for (const name of toolNames) {
    if (!expectedSet.has(name) && !unexpectedTools.includes(name)) {
      unexpectedTools.push(name);
    }
  }
  // 缺失的期望工具按期望清单顺序列出
  const missingTools = EXPECTED_DEVICE_TOOLS.filter((name) => !nameCounts.has(name));
  const hasBrowserTools = toolNames.some((name) => name.startsWith('browser_'));
  // 存在重复工具名时同样不满足唯一性
  const hasDuplicateTools = [...nameCounts.values()].some((count) => count > 1);
  const uniqueAndComplete =
    unexpectedTools.length === 0 &&
    missingTools.length === 0 &&
    !hasBrowserTools &&
    !hasDuplicateTools;
  return { uniqueAndComplete, unexpectedTools, missingTools, hasBrowserTools };
}

// 评估回滚格式保护：候选格式不支持降级时禁止回滚且保留用户数据
export function evaluateRollbackFormatGuard(rollbackCheck) {
  const check = rollbackCheck && typeof rollbackCheck === 'object' ? rollbackCheck : {};
  if (check.formatDowngradeSupported === false) {
    return {
      rollbackAllowed: false,
      preserveUserData: true,
      action: 'STOP_ROLLBACK_KEEP_USER_DATA',
      reasonCode: W17_AUDIT_CODES.ROLLBACK_BLOCKED_INCOMPATIBLE_FORMAT
    };
  }
  const layerRollbackCapable = Boolean(check.layerRollbackCapable);
  return {
    rollbackAllowed: layerRollbackCapable,
    preserveUserData: true,
    action: layerRollbackCapable ? 'ROLLBACK_SUPPORTED' : 'NO_PREVIOUS_LAYER',
    reasonCode: 'OK'
  };
}

// 评估升级候选：生成结构化对照清单、收集阻断项并给出放行或暂缓决定
export function evaluateUpgradeCandidate(input) {
  const source = input && typeof input === 'object' ? input : {};
  const previous = source.previous ?? null;
  const candidate = source.candidate && typeof source.candidate === 'object' ? source.candidate : {};
  const deviceTools = Array.isArray(source.deviceTools) ? source.deviceTools : [];
  const pluginRules = Array.isArray(source.pluginRules) ? source.pluginRules : [];

  // 兼容规则过滤结果
  const rules = filterCompatiblePluginRules(pluginRules);
  // 设备工具唯一性报告
  const toolReport = evaluateDeviceToolUniqueness(deviceTools);
  // 回滚格式保护判定
  const rollbackGuard = evaluateRollbackFormatGuard(source.rollbackCheck);

  // 候选来源提交是否已验签确认
  const sourceCommitVerified =
    typeof candidate.sourceCommit === 'string' &&
    candidate.sourceCommit.length > 0 &&
    candidate.sourceCommit !== 'not-verified';
  const signatureVerified = candidate.signatureVerified === true;
  const candidateSha256 = typeof candidate.sha256 === 'string' ? candidate.sha256 : '';
  const sha256Valid = SHA256_PATTERN.test(candidateSha256);
  // 历史发布对（上一版本与候选成对签名）是否已核验
  const historicalPairVerified = source.verifiedHistoricalReleasePair === true;

  // 收集阻断项，按固定顺序给出稳定错误码
  const blockers = [];
  if (!signatureVerified || !sourceCommitVerified) {
    blockers.push(W17_AUDIT_CODES.SIGNATURE_OR_COMMIT_UNVERIFIED);
  }
  if (!historicalPairVerified) {
    blockers.push(W17_AUDIT_CODES.HISTORICAL_RELEASE_PAIR_UNVERIFIED);
  }
  if (!sha256Valid) {
    blockers.push(W17_AUDIT_CODES.CANDIDATE_SHA256_MISSING);
  }
  if (!toolReport.uniqueAndComplete) {
    blockers.push(W17_AUDIT_CODES.DEVICE_TOOL_CONFLICT);
  }

  // 结构化对照清单：覆盖来源提交、签名、候选层哈希、Node 版本、认证契约、模块路径、Slot、样式隔离、工具唯一性、规则匹配与回滚支持度
  const authContract = source.authContract ?? candidate.authContract ?? null;
  const modulePaths = source.modulePaths ?? candidate.modulePaths ?? null;
  const slots = source.slots ?? candidate.slots ?? null;
  const styleIsolation = source.styleIsolation ?? candidate.styleIsolation ?? null;
  const requiredNodeVersion = candidate.node ?? source.requiredNodeVersion ?? null;
  const installedNodeVersion = source.installedNodeVersion ?? source.nodeVersion ?? null;

  const comparison = {
    version: {
      previous: previous?.version ?? null,
      candidate: candidate.version ?? null
    },
    sourceCommit: {
      previous: previous?.sourceCommit ?? null,
      candidate: candidate.sourceCommit ?? null,
      verified: sourceCommitVerified
    },
    signature: {
      previous: previous?.signature ?? null,
      candidate: candidate.signature ?? null,
      verified: signatureVerified
    },
    candidateLayerSha256: {
      value: candidateSha256,
      valid: sha256Valid
    },
    node: {
      required: requiredNodeVersion,
      installed: installedNodeVersion,
      buildLockNodeVersion: source.buildLock?.NODE_VERSION ?? null
    },
    authContract,
    modulePaths,
    slots,
    styleIsolation,
    deviceTools: {
      expected: [...EXPECTED_DEVICE_TOOLS],
      actual: deviceTools.map(getDeviceToolName).filter((name) => name.length > 0),
      uniqueAndComplete: toolReport.uniqueAndComplete,
      unexpectedTools: toolReport.unexpectedTools,
      missingTools: toolReport.missingTools,
      hasBrowserTools: toolReport.hasBrowserTools
    },
    pluginRules: {
      loaded: rules.loaded.map((rule) => rule.id ?? null),
      skipped: rules.skipped.map((rule) => ({ id: rule.id ?? null, code: rule.code }))
    },
    rollback: rollbackGuard,
    verifiedHistoricalReleasePair: historicalPairVerified
  };

  return {
    eligible: blockers.length === 0,
    decision:
      blockers.length === 0
        ? W17_AUDIT_CODES.CANDIDATE_READY
        : W17_AUDIT_CODES.HOLD_CANDIDATE,
    blockers,
    comparison,
    rules,
    toolReport,
    rollbackGuard
  };
}

// 从仓库内三份基线文本构建升级对照：构建锁、资产锁与 webui 免费审计对象
export function buildRepoUpgradeComparison({ buildLockText, assetsLockText, freeAudit }) {
  const buildLock = parseBuildLock(buildLockText);
  const assetsLock = parseAssetsLock(assetsLockText);
  const audit = freeAudit && typeof freeAudit === 'object' ? freeAudit : {};
  const before = audit.before && typeof audit.before === 'object' ? audit.before : {};
  const after = audit.after && typeof audit.after === 'object' ? audit.after : {};

  // 从 after.rules.modules 还原插件规则列表：matched 视为已匹配，其余视为未匹配
  const moduleRules = after.rules && after.rules.modules && typeof after.rules.modules === 'object'
    ? after.rules.modules
    : {};
  const pluginRules = Object.entries(moduleRules).map(([id, status]) => ({
    id,
    status,
    matched: status === 'matched'
  }));

  // 保留资产锁中两个固定发布资产（Web UI 层与 Debian 运行层）的完整信息
  // Web UI 层优先按构建锁 DSH_VERSION 精确匹配，未命中时回退到任意 .tar.zst
  const expectedWebUiFile =
    typeof buildLock.DSH_VERSION === 'string' && buildLock.DSH_VERSION.length > 0
      ? `${buildLock.DSH_VERSION}.tar.zst`
      : null;
  const webUiLayerAsset =
    (expectedWebUiFile
      ? assetsLock.find((asset) => asset.file === expectedWebUiFile)
      : undefined) ??
    assetsLock.find((asset) => asset.file.endsWith('.tar.zst')) ??
    null;

  // 运行层 Zip 优先按 BUNDLE_NAME/BUNDLE_VERSION 精确匹配，未命中时回退到任意运行时 zip
  const expectedRuntimeZipFile =
    typeof buildLock.BUNDLE_NAME === 'string' &&
    buildLock.BUNDLE_NAME.length > 0 &&
    typeof buildLock.BUNDLE_VERSION === 'string' &&
    buildLock.BUNDLE_VERSION.length > 0
      ? `${buildLock.BUNDLE_NAME}-${buildLock.BUNDLE_VERSION}.zip`
      : null;
  const matchesBundleVersionZip = (asset) => {
    if (!asset.file.endsWith('.zip')) return false;
    if (expectedRuntimeZipFile && asset.file === expectedRuntimeZipFile) return true;
    if (typeof buildLock.BUNDLE_VERSION !== 'string' || buildLock.BUNDLE_VERSION.length === 0) {
      return false;
    }
    return (
      asset.file.startsWith('dshmobile-runtime-') &&
      asset.file.endsWith(`-${buildLock.BUNDLE_VERSION}.zip`)
    );
  };
  const runtimeZipAsset =
    assetsLock.find(matchesBundleVersionZip) ??
    assetsLock.find(
      (asset) => asset.file.startsWith('dshmobile-runtime-') && asset.file.endsWith('.zip')
    ) ??
    null;

  // 从审计对象构造候选与上一版本信息；签名与来源提交直接映射审计字段
  const previous = {
    ...before,
    version: before.version ?? null,
    sourceCommit: before.sourceCommit ?? 'not-verified',
    signature: before.signature ?? 'not-verified'
  };
  const candidate = {
    ...after,
    version: after.version ?? buildLock.DSH_VERSION ?? null,
    sourceCommit: after.sourceCommit ?? 'not-verified',
    signature: after.signature ?? 'not-verified',
    signatureVerified: after.signature === 'verified',
    sha256: audit.candidate?.layer ?? after.sha256 ?? '',
    node: after.node ?? null,
    apkSha256: audit.candidate?.apk ?? null
  };

  // 设备工具默认采用期望清单；若审计对象显式提供则以其为准
  const deviceTools = Array.isArray(audit.deviceTools)
    ? audit.deviceTools
    : [...EXPECTED_DEVICE_TOOLS];

  // 回滚检查默认假设支持层回滚与格式降级；若审计对象显式提供则以其为准
  const rollbackCheck =
    audit.rollbackCheck && typeof audit.rollbackCheck === 'object'
      ? audit.rollbackCheck
      : { layerRollbackCapable: true, formatDowngradeSupported: true };

  // 历史发布对默认未经核验，仅当审计对象明确给出 true 时才视为已核验
  const verifiedHistoricalReleasePair = audit.verifiedHistoricalReleasePair === true;

  const evaluation = evaluateUpgradeCandidate({
    previous,
    candidate,
    deviceTools,
    pluginRules,
    rollbackCheck,
    authContract: audit.authContract ?? null,
    modulePaths: audit.modulePaths ?? null,
    slots: audit.slots ?? null,
    styleIsolation: audit.styleIsolation ?? null,
    verifiedHistoricalReleasePair,
    // 供对照清单读取构建锁中的 Node 版本
    buildLock
  });

  // 在对照清单上补充仓库基线信息：构建锁关键字段、两个固定资产与前后审计差异
  const comparison = {
    ...evaluation.comparison,
    node: {
      ...evaluation.comparison.node,
      installed: buildLock.NODE_VERSION ?? evaluation.comparison.node.installed
    },
    buildLock: {
      BUNDLE_NAME: buildLock.BUNDLE_NAME ?? null,
      BUNDLE_VERSION: buildLock.BUNDLE_VERSION ?? null,
      DSH_VERSION: buildLock.DSH_VERSION ?? null,
      NODE_VERSION: buildLock.NODE_VERSION ?? null,
      NODE_SHA256: buildLock.NODE_SHA256 ?? null,
      DSH_PACKAGE_JSON_SHA256: buildLock.DSH_PACKAGE_JSON_SHA256 ?? null,
      DSH_PACKAGE_LOCK_SHA256: buildLock.DSH_PACKAGE_LOCK_SHA256 ?? null
    },
    assetsLock: {
      webUiLayer: webUiLayerAsset,
      runtimeZip: runtimeZipAsset,
      all: assetsLock
    },
    freeAudit: {
      before: {
        version: before.version ?? null,
        node: before.node ?? null,
        sha256: before.sha256 ?? null,
        js: before.js ?? null,
        webPatch: before.webPatch ?? null,
        signature: before.signature ?? null,
        sourceCommit: before.sourceCommit ?? null,
        rules: before.rules ?? null,
        draftPhase: before.draftPhase ?? null
      },
      after: {
        version: after.version ?? null,
        node: after.node ?? null,
        sha256: after.sha256 ?? null,
        js: after.js ?? null,
        webPatch: after.webPatch ?? null,
        signature: after.signature ?? null,
        sourceCommit: after.sourceCommit ?? null,
        rules: after.rules ?? null,
        draftPhase: after.draftPhase ?? null
      },
      candidate: audit.candidate ?? null,
      review: {
        checks: audit.review?.checks ?? null,
        gaps: audit.review?.gaps ?? {},
        local: audit.review?.local ?? null,
        remote: audit.review?.remote ?? null,
        cleanup: audit.review?.cleanup ?? null
      }
    }
  };

  return { ...evaluation, comparison };
}
