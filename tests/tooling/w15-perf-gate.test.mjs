// W15 性能门禁测试：读取仓库内真实脱敏样本做独立复算，并覆盖门禁红线与反例。
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import {
  SCENARIO_KINDS,
  FORBIDDEN_EDITABLE_ENDPOINTS,
  W15_BUDGETS,
  percentileNearestRank,
  computeSeriesStats,
  summarizeMetric,
  classifyScenarioTable,
  evaluateP6RelativeDelta,
  evaluateW15Budgets,
  parseCsvRows
} from '../../tooling/w15-perf-gate.mjs';
import { portalStages } from '../../tooling/webui-review.mjs';

// 读取仓库内文件并转为 UTF-8 文本
function readRepoFile(relativePath) {
  return readFileSync(fileURLToPath(new URL('../../' + relativePath, import.meta.url)), 'utf8');
}

// 从 CSV 对象行中提取指定列并转为数字
function columnNumbers(rows, column) {
  return rows.map(row => Number(row[column]));
}

// 断言错误码带有指定的 W15_* 错误码
function assertErrorCode(fn, code) {
  assert.throws(fn, error => {
    assert.equal(error.code, code);
    assert.ok(error.message.startsWith(code), `错误消息应以 ${code} 开头`);
    return true;
  });
}

// 构造一个全项达标、可用于 CANDIDATE_READY 的门禁输入
function makeAllPassInput() {
  return {
    P1: { samples: [{ ms: 200, outcome: 'ok' }, { ms: 240, outcome: 'ok' }] },
    P2: { samples: [{ ms: 5000, outcome: 'ok', endpoint: 'editable' }] },
    P3: { samples: [{ ms: 1000, outcome: 'ok', endpoint: 'editable' }] },
    P4: { samples: [{ ms: 150, outcome: 'ok', navigations: 0, recycled: false }] },
    P5: { imeFeedbackP95Ms: 90, scrollOverBudgetRate: 0.02 },
    P6: {
      baselineC: { interactiveP95: 1000, steadyPssKiB: 200000 },
      candidateD: { interactiveP95: 1050, steadyPssKiB: 205000 }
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

test('真实样本 W06 的 B-before 与 B-after 复算结果与 README 一致', () => {
  const beforeRows = parseCsvRows(
    readRepoFile('docs/migration/parity/2026-12-21-M2007J1SC-A17-webui-W06/B-before.csv')
  );
  const afterRows = parseCsvRows(
    readRepoFile('docs/migration/parity/2026-12-21-M2007J1SC-A17-webui-W06/B-after.csv')
  );
  assert.equal(beforeRows.length, 10);
  assert.equal(afterRows.length, 10);

  const beforeHttp = computeSeriesStats(columnNumbers(beforeRows, 'http_ms'));
  assert.equal(beforeHttp.medianLinear, 4527);
  assert.equal(beforeHttp.p95, 5626);
  assert.equal(
    percentileNearestRank(
      columnNumbers(beforeRows, 'http_ms').sort((a, b) => a - b),
      0.95
    ),
    5626
  );
  assert.equal(computeSeriesStats(columnNumbers(beforeRows, 'app_pss_kib')).medianLinear, 442305);
  assert.equal(computeSeriesStats(columnNumbers(beforeRows, 'node_pss_kib')).medianLinear, 301422);
  assert.equal(computeSeriesStats(columnNumbers(beforeRows, 'http_ms')).p50, 4405);

  const afterHttp = computeSeriesStats(columnNumbers(afterRows, 'http_ms'));
  assert.equal(afterHttp.medianLinear, 5736.5);
  assert.equal(afterHttp.p95, 6087);
  assert.equal(afterHttp.p50, 5728);
  assert.equal(computeSeriesStats(columnNumbers(afterRows, 'app_pss_kib')).medianLinear, 393225.5);
  assert.equal(computeSeriesStats(columnNumbers(afterRows, 'node_pss_kib')).medianLinear, 299656);
});

test('真实样本 recheck/paired.csv 按 variant 拆分为两组且分位正确落地', () => {
  const rows = parseCsvRows(
    readRepoFile('docs/migration/parity/2026-12-21-M2007J1SC-A17-webui-recheck/paired.csv')
  );
  assert.equal(rows.length, 20);

  const groupA = rows.filter(row => row.variant === 'A');
  const groupB = rows.filter(row => row.variant === 'B');
  assert.equal(groupA.length, 10);
  assert.equal(groupB.length, 10);

  const statsA = computeSeriesStats(columnNumbers(groupA, 'http_ms'));
  const statsB = computeSeriesStats(columnNumbers(groupB, 'http_ms'));
  for (const stats of [statsA, statsB]) {
    assert.equal(stats.count, 10);
    for (const key of ['p50', 'p95', 'max', 'min', 'medianLinear']) {
      assert.ok(Number.isFinite(stats[key]) && stats[key] > 0, `${key} 应为有限正数`);
    }
    assert.ok(stats.min <= stats.p50 && stats.p50 <= stats.p95);
    assert.ok(stats.p95 <= stats.max);
  }
  // 独立复算两组 http_ms 的最近秩分位与最大值
  assert.equal(statsA.p50, 4973);
  assert.equal(statsA.p95, 6661);
  assert.equal(statsA.max, 6661);
  assert.equal(statsB.p50, 5000);
  assert.equal(statsB.p95, 6709);
  assert.equal(statsB.max, 6709);

  // 含空字段的行也必须保留字段占位（paired.csv 第 6–9 行缺 pre_spawn_ms）
  const rowWithEmptyFields = rows.find(row => row.sample === '6');
  assert.equal(rowWithEmptyFields.pre_spawn_ms, '');
  assert.equal(rowWithEmptyFields.spawn_to_http_ms, '');
});

test('真实样本 guest-touch.csv 的 C、D regular 与 D pinned 三组复算正确', () => {
  const rows = parseCsvRows(
    readRepoFile('docs/migration/parity/2026-12-21-webui-guest-touch.csv')
  );
  assert.equal(rows.length, 30);

  const groupC = rows.filter(row => row.group === 'C');
  const groupDRegular = rows.filter(row => row.group === 'D' && row.variant === 'regular');
  const groupDPinned = rows.filter(row => row.group === 'D' && row.variant === 'pinned');
  assert.equal(groupC.length, 10);
  assert.equal(groupDRegular.length, 10);
  assert.equal(groupDPinned.length, 10);

  // C 组四个阶段指标
  assert.equal(computeSeriesStats(columnNumbers(groupC, 'commit_ms')).p50, 288);
  assert.equal(computeSeriesStats(columnNumbers(groupC, 'commit_ms')).p95, 636);
  assert.equal(computeSeriesStats(columnNumbers(groupC, 'document_ms')).p50, 2260);
  assert.equal(computeSeriesStats(columnNumbers(groupC, 'document_ms')).p95, 2694);
  assert.equal(computeSeriesStats(columnNumbers(groupC, 'editor_seen_ms')).p50, 6360);
  assert.equal(computeSeriesStats(columnNumbers(groupC, 'editor_seen_ms')).p95, 6697);
  assert.equal(computeSeriesStats(columnNumbers(groupC, 'focus_upper_ms')).p50, 9458);
  assert.equal(computeSeriesStats(columnNumbers(groupC, 'focus_upper_ms')).p95, 9833);

  // D regular 组
  assert.equal(computeSeriesStats(columnNumbers(groupDRegular, 'commit_ms')).p50, 248);
  assert.equal(computeSeriesStats(columnNumbers(groupDRegular, 'commit_ms')).p95, 440);
  assert.equal(computeSeriesStats(columnNumbers(groupDRegular, 'focus_upper_ms')).p50, 9539);
  assert.equal(computeSeriesStats(columnNumbers(groupDRegular, 'focus_upper_ms')).p95, 10614);

  // D pinned 组
  assert.equal(computeSeriesStats(columnNumbers(groupDPinned, 'commit_ms')).p50, 235);
  assert.equal(computeSeriesStats(columnNumbers(groupDPinned, 'commit_ms')).p95, 438);
  assert.equal(computeSeriesStats(columnNumbers(groupDPinned, 'focus_upper_ms')).p50, 9472);
  assert.equal(computeSeriesStats(columnNumbers(groupDPinned, 'focus_upper_ms')).p95, 11277);
});

test('真实样本 free-timing.json 经 portalStages 解析出阶段耗时', () => {
  const timing = JSON.parse(
    readRepoFile('docs/migration/parity/2026-12-21-webui-free-timing.json')
  );
  const pages = portalStages(timing.portalLog);
  assert.equal(pages.length, 1);
  assert.equal(pages[0].documentToEditor, 137);
  assert.equal(pages[0].documentToEditor, 2642 - 2505);
  assert.equal(pages[0].editorToEditable, 8793);
  assert.equal(pages[0].editorToEditable, 11435 - 2642);
  assert.equal(pages[0].inputFeedback, 36);
  assert.equal(pages[0].inputFeedback, 24112 - 24076);
});

test('summarizeMetric 独立统计总量、成功率与分位口径', () => {
  const samples = [
    { ms: 300, outcome: 'ok' },
    { ms: 100, outcome: 'ok' },
    { ms: 200, outcome: 'ok' },
    { ms: 400, outcome: 'ok' },
    { ms: 5000, outcome: 'timeout' },
    { ms: 3000, outcome: 'failed' }
  ];
  const summary = summarizeMetric(samples);
  assert.equal(summary.total, 6);
  assert.equal(summary.success, 4);
  assert.equal(summary.timeout, 1);
  assert.equal(summary.failed, 1);
  assert.equal(summary.timeoutFailed, 2);
  assert.equal(summary.failureRate, 2 / 6);
  assert.equal(summary.max, 400);
  // 升序 ok 样本为 [100, 200, 300, 400]：nearest-rank p50 取下标 1=200，p95 取下标 3=400
  assert.equal(summary.p50, 200);
  assert.equal(summary.p95, 400);
  // 线性中位数为中间两项均值
  assert.equal(summary.medianLinear, 250);
});

test('summarizeMetric 全失败组不产出虚假分位', () => {
  const summary = summarizeMetric([
    { ms: 5000, outcome: 'timeout' },
    { outcome: 'failed' }
  ]);
  assert.equal(summary.total, 2);
  assert.equal(summary.success, 0);
  assert.equal(summary.timeoutFailed, 2);
  assert.equal(summary.failureRate, 1);
  assert.equal(summary.p50, null);
  assert.equal(summary.p95, null);
  assert.equal(summary.max, null);
  assert.equal(summary.medianLinear, null);
});

test('summarizeMetric 遇到负耗时抛 W15_NEGATIVE_DURATION', () => {
  assertErrorCode(
    () => summarizeMetric([{ ms: -1, outcome: 'ok' }]),
    'W15_NEGATIVE_DURATION'
  );
  assertErrorCode(
    () => summarizeMetric([{ ms: -5, outcome: 'timeout' }]),
    'W15_NEGATIVE_DURATION'
  );
});

test('pageFinished 与 documentComplete 严禁冒充 editableReady', () => {
  assertErrorCode(
    () => classifyScenarioTable([
      { scenario: 'warm', metricRole: 'editableReady', endpoint: 'pageFinished', outcome: 'ok', ms: 1400 }
    ]),
    'W15_INVALID_INTERACTIVE_ENDPOINT'
  );
  assertErrorCode(
    () => classifyScenarioTable([
      { scenario: 'warm', requiresInteractive: true, endpoint: 'documentComplete', outcome: 'ok', ms: 900 }
    ]),
    'W15_INVALID_INTERACTIVE_ENDPOINT'
  );
  assert.ok(FORBIDDEN_EDITABLE_ENDPOINTS.has('pageFinished'));
  assert.ok(FORBIDDEN_EDITABLE_ENDPOINTS.has('documentComplete'));

  // evaluateW15Budgets 对 P2/P3 传入禁止端点必须判 FAIL 并阻断
  for (const endpoint of ['documentComplete', 'pageFinished']) {
    const input = makeAllPassInput();
    input.P2 = { samples: [{ ms: 5000, outcome: 'ok', endpoint }] };
    const resultP2 = evaluateW15Budgets(input);
    assert.equal(resultP2.items.P2.status, 'FAIL');
    assert.equal(resultP2.decision, 'HOLD_DEFAULT');

    const inputP3 = makeAllPassInput();
    inputP3.P3 = { samples: [{ ms: 1000, outcome: 'ok', endpoint }] };
    const resultP3 = evaluateW15Budgets(inputP3);
    assert.equal(resultP3.items.P3.status, 'FAIL');
    assert.equal(resultP3.decision, 'HOLD_DEFAULT');
  }
});

test('recycled 与导航样本严禁混入 retained 与 P4', () => {
  // classifyScenarioTable 严格拒绝 retained 污染
  assertErrorCode(
    () => classifyScenarioTable([
      { scenario: 'retained', recycled: true, navigations: 0, outcome: 'ok', ms: 200 }
    ]),
    'W15_RETAINED_CONTAMINATED_BY_RECYCLED'
  );
  assertErrorCode(
    () => classifyScenarioTable([
      { scenario: 'retained', recycled: false, navigations: 1, outcome: 'ok', ms: 200 }
    ]),
    'W15_RETAINED_CONTAMINATED_BY_RECYCLED'
  );
  assertErrorCode(
    () => classifyScenarioTable([
      { scenario: 'retained', endpoint: 'recycled', outcome: 'ok', ms: 200 }
    ]),
    'W15_RETAINED_CONTAMINATED_BY_RECYCLED'
  );

  // 合法的四类场景分表汇总
  const table = classifyScenarioTable([
    { scenario: 'cold', outcome: 'ok', ms: 8000 },
    { scenario: 'warm', outcome: 'ok', ms: 1200 },
    { scenario: 'retained', outcome: 'ok', ms: 100 },
    { scenario: 'recycled', outcome: 'ok', ms: 180 }
  ]);
  assert.deepEqual(Object.keys(table), SCENARIO_KINDS);
  assert.equal(table.cold.p50, 8000);
  assert.equal(table.warm.p50, 1200);
  assert.equal(table.retained.p50, 100);
  assert.equal(table.recycled.p50, 180);

  // P4 中出现回收样本或导航样本必须 FAIL
  const inputRecycled = makeAllPassInput();
  inputRecycled.P4 = { samples: [{ ms: 150, outcome: 'ok', recycled: true, navigations: 0 }] };
  const resultRecycled = evaluateW15Budgets(inputRecycled);
  assert.equal(resultRecycled.items.P4.status, 'FAIL');
  assert.equal(resultRecycled.decision, 'HOLD_DEFAULT');

  const inputNavigated = makeAllPassInput();
  inputNavigated.P4 = { samples: [{ ms: 150, outcome: 'ok', recycled: false, navigations: 1 }] };
  const resultNavigated = evaluateW15Budgets(inputNavigated);
  assert.equal(resultNavigated.items.P4.status, 'FAIL');
  assert.equal(resultNavigated.decision, 'HOLD_DEFAULT');

  // 显式计数也必须生效
  const inputExplicit = makeAllPassInput();
  inputExplicit.P4 = { p50Ms: 150, recycledCount: 1, maxNavigations: 0 };
  assert.equal(evaluateW15Budgets(inputExplicit).items.P4.status, 'FAIL');
  inputExplicit.P4 = { p50Ms: 150, recycledCount: 0, maxNavigations: 2 };
  assert.equal(evaluateW15Budgets(inputExplicit).items.P4.status, 'FAIL');
});

test('P6 零分母、缺失基线与 10% 阈值守卫', () => {
  const zeroDenominator = evaluateP6RelativeDelta(0, 100);
  assert.equal(zeroDenominator.status, 'INVALID_ZERO_DENOMINATOR');
  assert.equal(zeroDenominator.passed, false);
  assert.equal(zeroDenominator.deltaRatio, null);

  const missingBaseline = evaluateP6RelativeDelta(null, 100);
  assert.equal(missingBaseline.status, 'PENDING');
  assert.equal(missingBaseline.passed, false);
  assert.equal(missingBaseline.deltaRatio, null);

  const negativeBaseline = evaluateP6RelativeDelta(-10, 100);
  assert.equal(negativeBaseline.status, 'INVALID_BASELINE');
  assert.equal(negativeBaseline.passed, false);

  const missingCandidate = evaluateP6RelativeDelta(100, null);
  assert.equal(missingCandidate.status, 'PENDING');
  assert.equal(missingCandidate.passed, false);

  const invalidCandidate = evaluateP6RelativeDelta(100, 0);
  assert.equal(invalidCandidate.status, 'INVALID_CANDIDATE');
  assert.equal(invalidCandidate.passed, false);

  // 合法增幅 ≤ 10% 通过
  const withinBudget = evaluateP6RelativeDelta(1000, 1100);
  assert.equal(withinBudget.status, 'PASS');
  assert.equal(withinBudget.passed, true);
  assert.equal(withinBudget.deltaRatio, 0.1);
  assert.equal(withinBudget.maxDelta, W15_BUDGETS.P6.relativeDeltaMax);

  // 增幅 14.69% 超过 10% 判 FAIL
  const overBudget = evaluateP6RelativeDelta(1000, 1146.9);
  assert.equal(overBudget.status, 'FAIL');
  assert.equal(overBudget.passed, false);
  assert.ok(overBudget.deltaRatio > 0.1);

  // evaluateW15Budgets 在 P6 基线为 0 时输出 INVALID_ZERO_DENOMINATOR 并阻断
  const zeroInput = makeAllPassInput();
  zeroInput.P6 = {
    baselineC: { interactiveP95: 0, steadyPssKiB: 200000 },
    candidateD: { interactiveP95: 1000, steadyPssKiB: 205000 }
  };
  const zeroResult = evaluateW15Budgets(zeroInput);
  assert.equal(zeroResult.items.P6.status, 'INVALID_ZERO_DENOMINATOR');
  assert.equal(zeroResult.decision, 'HOLD_DEFAULT');

  // 缺失基线时 P6 为 PENDING 并阻断
  const missingInput = makeAllPassInput();
  missingInput.P6 = {
    baselineC: { interactiveP95: null, steadyPssKiB: 200000 },
    candidateD: { interactiveP95: 1000, steadyPssKiB: 205000 }
  };
  const missingResult = evaluateW15Budgets(missingInput);
  assert.equal(missingResult.items.P6.status, 'PENDING');
  assert.equal(missingResult.decision, 'HOLD_DEFAULT');

  // 任一指标超 10% 即阻断
  const overInput = makeAllPassInput();
  overInput.P6 = {
    baselineC: { interactiveP95: 1000, steadyPssKiB: 200000 },
    candidateD: { interactiveP95: 1146.9, steadyPssKiB: 205000 }
  };
  const overResult = evaluateW15Budgets(overInput);
  assert.equal(overResult.items.P6.status, 'FAIL');
  assert.equal(overResult.decision, 'HOLD_DEFAULT');
});

test('真实阻断复演：P3 热重载中位数 2245.5 ms 超 1500 ms 预算判 HOLD_DEFAULT', () => {
  const input = makeAllPassInput();
  input.P3 = {
    samples: [
      { ms: 2245.5, outcome: 'ok', endpoint: 'editable' },
      { ms: 2245.5, outcome: 'ok', endpoint: 'editable' }
    ]
  };
  const result = evaluateW15Budgets(input);
  assert.equal(result.items.P3.status, 'FAIL');
  assert.equal(result.items.P3.measured.p50Ms, 2245.5);
  assert.equal(result.items.P3.budget.p50MaxMs, 1500);
  assert.equal(result.decision, 'HOLD_DEFAULT');
  assert.ok(result.blockers.some(blocker => blocker.id === 'P3'));

  // 待测项输出 PENDING 并阻断
  const pendingInput = makeAllPassInput();
  delete pendingInput.P1;
  pendingInput.P5 = {};
  pendingInput.P7 = { durationMinutes: 30, bgFgSwitches: 20 };
  const pendingResult = evaluateW15Budgets(pendingInput);
  assert.equal(pendingResult.items.P1.status, 'PENDING');
  assert.equal(pendingResult.items.P5.status, 'PENDING');
  assert.equal(pendingResult.items.P7.status, 'PENDING');
  assert.equal(pendingResult.decision, 'HOLD_DEFAULT');
  assert.ok(pendingResult.blockers.some(blocker => blocker.id === 'P1'));
  assert.ok(pendingResult.blockers.some(blocker => blocker.id === 'P5'));
  assert.ok(pendingResult.blockers.some(blocker => blocker.id === 'P7'));
});

test('全项达标场景输出 CANDIDATE_READY', () => {
  const result = evaluateW15Budgets(makeAllPassInput());
  assert.equal(result.items.P1.status, 'PASS');
  assert.equal(result.items.P2.status, 'PASS');
  assert.equal(result.items.P3.status, 'PASS');
  assert.equal(result.items.P4.status, 'PASS');
  assert.equal(result.items.P5.status, 'PASS');
  assert.equal(result.items.P6.status, 'PASS');
  assert.equal(result.items.P7.status, 'PASS');
  assert.equal(result.blockers.length, 0);
  assert.equal(result.decision, 'CANDIDATE_READY');
});
