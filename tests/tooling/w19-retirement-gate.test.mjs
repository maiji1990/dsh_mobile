// W19 退役/清理门禁单元测试：锁定真实仓库保留边界与当前 HOLD_RETIREMENT 状态，
// 并验证观察期、核心/批量保护、逐项准入与单子项放行的纯逻辑行为；不启动任何子进程。

import test from 'node:test';
import assert from 'node:assert/strict';
import { fileURLToPath } from 'node:url';
import { dirname, resolve } from 'node:path';

import {
  W19_GATE_CODES,
  RETENTION_BOUNDARIES,
  verifyRepoRetentionBoundaries,
  evaluateW19RetirementGate
} from '../../tooling/w19-retirement-gate.mjs';
import { W18_GATE_CODES, evaluateW18ReleaseGate } from '../../tooling/w18-release-gate.mjs';

// 以测试文件位置解析仓库根目录
const __dirname = dirname(fileURLToPath(import.meta.url));
const repoRoot = resolve(__dirname, '..', '..');

// 构造已通过 W18 新安装默认门禁的 W18 结果对象
function makeW18ReadyResult() {
  return { decision: W18_GATE_CODES.NEW_INSTALL_DEFAULT_READY };
}

// 构造观察期六项问题全部清零的对象
function makeObservationClearAllTrue() {
  return {
    blankScreen: true,
    crashExit: true,
    degradation: true,
    approval: true,
    upgrade: true,
    offline: true
  };
}

// 构造一个非核心、零引用、三项证据齐备的基础候选单项
function makeCleanCandidate(id, targetPath) {
  return {
    id,
    targetPath,
    isBulk: false,
    touchesCoreCapability: false,
    remainingConsumers: [],
    alternativePathTested: true,
    revertPlanDocumented: true,
    fallbackDependencyResolved: true
  };
}

// 构造已过 W18、完成至少 1 轮观察期且六项清零的全局上下文
function makeReadyGlobalContext(overrides = {}) {
  return {
    w18Result: makeW18ReadyResult(),
    observationCyclesCompleted: 1,
    observationClear: makeObservationClearAllTrue(),
    retentionCheck: { intact: true },
    candidates: [],
    ...overrides
  };
}

// 用例一：真实仓库保留边界完整性，并锁定当前基线为 HOLD_RETIREMENT
test('真实仓库保留边界完整且当前状态锁定为 HOLD_RETIREMENT', () => {
  const retention = verifyRepoRetentionBoundaries(repoRoot);
  const expectedCount = Object.values(RETENTION_BOUNDARIES).flat().length;
  assert.equal(retention.intact, true);
  assert.equal(retention.missing.length, 0);
  assert.equal(retention.checkedCount, expectedCount);

  // 使用当前仓库 W18 默认门禁结果（空输入即 HOLD_DEFAULT）与未开始观察期的基线，并附带实时候选清单
  const currentW18 = evaluateW18ReleaseGate({});
  assert.equal(currentW18.decision, W18_GATE_CODES.HOLD_DEFAULT);
  const result = evaluateW19RetirementGate({
    w18Result: currentW18,
    observationCyclesCompleted: 0,
    observationClear: {
      blankScreen: false,
      crashExit: false,
      degradation: false,
      approval: false,
      upgrade: false,
      offline: false
    },
    retentionCheck: retention,
    candidates: [
      makeCleanCandidate('chat-timeline-adapter', 'src/DshMobile.Android/Chat/ChatTimelineAdapter.cs'),
      makeCleanCandidate('chat-markdown-binder', 'src/DshMobile.Android/Chat/ChatMarkdownBinder.cs'),
      makeCleanCandidate('sdui-installer-core', 'src/DshMobile.Runtime/Plugins/SduiHostPluginInstallerCore.cs'),
      makeCleanCandidate('mobile-panel-fixture', 'tests/fixtures/webui/mobile-panel.html')
    ]
  });

  assert.equal(result.decision, W19_GATE_CODES.HOLD_RETIREMENT);
  assert.equal(result.allowAnyDeletion, false);
  assert.equal(result.approvedItems.length, 0);
  assert.ok(result.globalBlockers.includes(W19_GATE_CODES.W18_DEFAULT_NOT_FLIPPED));
  assert.ok(result.globalBlockers.includes(W19_GATE_CODES.OBSERVATION_PERIOD_NOT_COMPLETE));
  assert.ok(result.globalBlockers.includes(W19_GATE_CODES.UNRESOLVED_INCIDENT_BLOCKERS));
});

// 用例二：观察期未完成或关键问题未清零时禁止任何清理
test('未过观察期或存在未解决阻断时禁止任何清理', () => {
  const candidate = makeCleanCandidate(
    'chat-timeline-projector',
    'src/DshMobile.Android/Chat/ChatTimelineProjector.cs'
  );

  // 子场景 A：W18 已就绪但观察轮次为 0
  const zeroCycles = evaluateW19RetirementGate(
    makeReadyGlobalContext({ observationCyclesCompleted: 0, candidates: [candidate] })
  );
  assert.equal(zeroCycles.decision, W19_GATE_CODES.HOLD_RETIREMENT);
  assert.equal(zeroCycles.allowAnyDeletion, false);
  assert.ok(zeroCycles.globalBlockers.includes(W19_GATE_CODES.OBSERVATION_PERIOD_NOT_COMPLETE));

  // 子场景 B：approval 未清零
  const approvalPending = evaluateW19RetirementGate(
    makeReadyGlobalContext({
      observationClear: { ...makeObservationClearAllTrue(), approval: false },
      candidates: [candidate]
    })
  );
  assert.equal(approvalPending.decision, W19_GATE_CODES.HOLD_RETIREMENT);
  assert.equal(approvalPending.allowAnyDeletion, false);
  assert.ok(approvalPending.globalBlockers.includes(W19_GATE_CODES.UNRESOLVED_INCIDENT_BLOCKERS));

  // 子场景 C：offline 未清零
  const offlinePending = evaluateW19RetirementGate(
    makeReadyGlobalContext({
      observationClear: { ...makeObservationClearAllTrue(), offline: false },
      candidates: [candidate]
    })
  );
  assert.equal(offlinePending.decision, W19_GATE_CODES.HOLD_RETIREMENT);
  assert.equal(offlinePending.allowAnyDeletion, false);
  assert.ok(offlinePending.globalBlockers.includes(W19_GATE_CODES.UNRESOLVED_INCIDENT_BLOCKERS));
});

// 用例三：批量删除与核心保留能力目录严格阻断
test('批量删除或核心保留能力目录严格阻断', () => {
  const protectedCandidates = [
    makeCleanCandidate('agent-client', 'src/DshMobile.Agent'),
    makeCleanCandidate('files-dir', 'src/DshMobile.Android/Files/'),
    makeCleanCandidate('terminal-dir', 'src/DshMobile.Android/Terminal/'),
    makeCleanCandidate('remote-dir', 'src/DshMobile.Android/Remote/'),
    makeCleanCandidate('relay-dir', 'src/DshMobile.Runtime/Automation/Relay/'),
    makeCleanCandidate('user-data', 'user-data'),
    makeCleanCandidate('mobile-panel-fixture', 'tests/fixtures/webui/mobile-panel.html'),
    {
      ...makeCleanCandidate('bulk-candidate', 'src/DshMobile.Android/Chat/ChatTimelineProjector.cs'),
      isBulk: true
    },
    {
      ...makeCleanCandidate('core-touch-candidate', 'src/DshMobile.Android/Chat/ChatTimelineProjector.cs'),
      touchesCoreCapability: true
    }
  ];

  const result = evaluateW19RetirementGate(
    makeReadyGlobalContext({ candidates: protectedCandidates })
  );

  assert.equal(result.approvedItems.length, 0);
  assert.equal(result.retainedItems.length, protectedCandidates.length);
  assert.equal(result.allowAnyDeletion, false);
  assert.equal(result.decision, W19_GATE_CODES.HOLD_RETIREMENT);

  // 每个被保留单项都必须精确命中核心/批量删除阻断码
  for (const retained of result.retainedItems) {
    assert.ok(
      retained.blockers.includes(W19_GATE_CODES.FORBIDDEN_BULK_OR_CORE_DELETION),
      `候选 ${retained.id} 应命中 FORBIDDEN_BULK_OR_CORE_DELETION`
    );
  }
});

// 用例四：残留消费者、缺失替代证据、缺撤销方案或未解回退依赖均强制保留
test('残留消费者或证据/撤销/回退依赖缺失均强制保留', () => {
  const consumerCandidate = {
    ...makeCleanCandidate('chat-markdown-binder', 'src/DshMobile.Android/Chat/ChatMarkdownBinder.cs'),
    remainingConsumers: ['src/DshMobile.Android/Plugins/PluginDetailFragment.cs']
  };
  const noAlternativeCandidate = {
    ...makeCleanCandidate('no-alt', 'src/DshMobile.Android/Chat/ChatTimelineProjector.cs'),
    alternativePathTested: false
  };
  const noRevertPlanCandidate = {
    ...makeCleanCandidate('no-revert', 'src/DshMobile.Android/Chat/ChatTimelineProjector.cs'),
    revertPlanDocumented: false
  };
  const unresolvedFallbackCandidate = {
    ...makeCleanCandidate('fallback-open', 'src/DshMobile.Android/Chat/ChatTimelineProjector.cs'),
    fallbackDependencyResolved: false
  };

  const result = evaluateW19RetirementGate(
    makeReadyGlobalContext({
      candidates: [
        consumerCandidate,
        noAlternativeCandidate,
        noRevertPlanCandidate,
        unresolvedFallbackCandidate
      ]
    })
  );

  assert.equal(result.approvedItems.length, 0);
  assert.equal(result.allowAnyDeletion, false);
  assert.equal(result.decision, W19_GATE_CODES.HOLD_RETIREMENT);

  const retainedById = new Map(result.retainedItems.map((item) => [item.id, item]));
  assert.ok(retainedById.get('chat-markdown-binder').blockers.includes(W19_GATE_CODES.REMAINING_CONSUMERS_EXIST));
  assert.ok(retainedById.get('no-alt').blockers.includes(W19_GATE_CODES.MISSING_ALTERNATIVE_PATH_EVIDENCE));
  assert.ok(retainedById.get('no-revert').blockers.includes(W19_GATE_CODES.MISSING_REVERT_PLAN));
  assert.ok(retainedById.get('fallback-open').blockers.includes(W19_GATE_CODES.UNRESOLVED_FALLBACK_DEPENDENCY));
});

// 用例五：全局与单项条件全部满足后，仅放行单个非核心无引用子项
test('满足全部条件后仅放行单个非核心无引用子项', () => {
  const nonCoreCandidate = makeCleanCandidate(
    'chat-timeline-projector',
    'src/DshMobile.Android/Chat/ChatTimelineProjector.cs'
  );
  const coreCandidate = makeCleanCandidate('agent-client', 'src/DshMobile.Agent');

  const result = evaluateW19RetirementGate(
    makeReadyGlobalContext({ candidates: [nonCoreCandidate, coreCandidate] })
  );

  assert.equal(result.decision, W19_GATE_CODES.SINGLE_ITEM_RETIREMENT_ALLOWED);
  assert.equal(result.allowAnyDeletion, true);
  assert.equal(result.approvedItems.length, 1);
  assert.equal(result.approvedItems[0].id, 'chat-timeline-projector');
  assert.equal(result.approvedItems[0].approved, true);

  assert.equal(result.retainedItems.length, 1);
  assert.equal(result.retainedItems[0].id, 'agent-client');
  assert.equal(result.retainedItems[0].approved, false);
  assert.ok(result.retainedItems[0].blockers.includes(W19_GATE_CODES.FORBIDDEN_BULK_OR_CORE_DELETION));
});
