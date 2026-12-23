// W15 性能门禁纯逻辑模块：仅做分位数统计、场景分表校验与 P1–P7 预算判定；
// 不读写文件、不启动子进程、无任何模块级副作用。

// 允许的启动场景类型
export const SCENARIO_KINDS = ['cold', 'warm', 'retained', 'recycled'];

// 禁止用来冒充“可编辑就绪”的页面/阶段端点
export const FORBIDDEN_EDITABLE_ENDPOINTS = new Set([
  'documentComplete',
  'pageFinished',
  'commitVisible',
  'firstHtml',
  'loginPage'
]);

// 任务清单 P1–P7 预算常量
export const W15_BUDGETS = Object.freeze({
  P1: Object.freeze({ p50MaxMs: 300 }),
  P2: Object.freeze({ p50MaxMs: 12000 }),
  P3: Object.freeze({ p50MaxMs: 1500 }),
  P4: Object.freeze({ p50MaxMs: 200, requireZeroNavigations: true }),
  P5: Object.freeze({ imeFeedbackP95MaxMs: 100, scrollOver16_67MsMaxRate: 0.05 }),
  P6: Object.freeze({ relativeDeltaMax: 0.10 }),
  P7: Object.freeze({ minDurationMinutes: 30, minBgFgSwitches: 20 })
});

// 构造带稳定错误码的异常对象
function createError(code, message) {
  const error = new Error(`${code}: ${message}`);
  error.code = code;
  return error;
}

// 判断是否为有限数字
function isFiniteNumber(value) {
  return typeof value === 'number' && Number.isFinite(value);
}

// 线性中位数：偶数样本取中间两项均值，奇数样本取中位
function computeMedianLinear(sortedValues) {
  const count = sortedValues.length;
  if (count === 0) return null;
  const middle = Math.floor(count / 2);
  return count % 2 === 0
    ? (sortedValues[middle - 1] + sortedValues[middle]) / 2
    : sortedValues[middle];
}

// 按 nearest-rank 计算分位数，口径与 tooling/webui-review.mjs 中的 pct 一致：
// 升序样本取下标 ceil(n * p) - 1
export function percentileNearestRank(sortedValues, p) {
  if (!Array.isArray(sortedValues) || sortedValues.length === 0) {
    throw createError('W15_EMPTY_SERIES', '分位数计算要求非空数组');
  }
  if (!isFiniteNumber(p) || p <= 0 || p > 1) {
    throw createError('W15_INVALID_PERCENTILE', `分位参数 p 必须位于 (0, 1] 区间，实际为 ${p}`);
  }
  for (const value of sortedValues) {
    if (!isFiniteNumber(value)) {
      throw createError('W15_INVALID_SERIES_VALUE', `样本值必须为有限数字，实际为 ${value}`);
    }
  }
  const index = Math.ceil(sortedValues.length * p) - 1;
  const clampedIndex = Math.max(0, Math.min(sortedValues.length - 1, index));
  return sortedValues[clampedIndex];
}

// 校验非空有限数字序列并返回统计结果（同时给出 nearest-rank 分位与线性中位数）
export function computeSeriesStats(values) {
  if (!Array.isArray(values) || values.length === 0) {
    throw createError('W15_EMPTY_SERIES', '统计要求非空样本数组');
  }
  for (const value of values) {
    if (!isFiniteNumber(value)) {
      throw createError('W15_INVALID_SERIES_VALUE', `样本值必须为有限数字，实际为 ${value}`);
    }
  }
  const sorted = [...values].sort((a, b) => a - b);
  return {
    count: sorted.length,
    min: sorted[0],
    max: sorted[sorted.length - 1],
    p50: percentileNearestRank(sorted, 0.5),
    p95: percentileNearestRank(sorted, 0.95),
    medianLinear: computeMedianLinear(sorted)
  };
}

// 汇总一组测量样本：分位与最大值仅基于 outcome === 'ok' 的样本
export function summarizeMetric(samples) {
  if (!Array.isArray(samples)) {
    throw createError('W15_INVALID_SAMPLES', '样本必须为数组');
  }
  const okValues = [];
  let timeout = 0;
  let failed = 0;

  for (const [index, sample] of samples.entries()) {
    if (!sample || typeof sample !== 'object' || Array.isArray(sample)) {
      throw createError('W15_INVALID_SAMPLE', `第 ${index} 个样本必须为对象`);
    }
    const { ms, outcome } = sample;
    if (outcome === 'ok') {
      if (!isFiniteNumber(ms)) {
        throw createError('W15_INVALID_OK_DURATION', `第 ${index} 个 ok 样本耗时必须为有限数字，实际为 ${ms}`);
      }
      if (ms < 0) {
        throw createError('W15_NEGATIVE_DURATION', `第 ${index} 个样本耗时为负数：${ms}`);
      }
      okValues.push(ms);
    } else if (outcome === 'timeout' || outcome === 'failed') {
      if (typeof ms === 'number' && ms < 0) {
        throw createError('W15_NEGATIVE_DURATION', `第 ${index} 个样本耗时为负数：${ms}`);
      }
      if (outcome === 'timeout') timeout += 1;
      else failed += 1;
    } else {
      throw createError('W15_UNKNOWN_OUTCOME', `第 ${index} 个样本 outcome 非法：${outcome}`);
    }
  }

  const total = samples.length;
  const timeoutFailed = timeout + failed;
  const failureRate = total === 0 ? 0 : timeoutFailed / total;
  okValues.sort((a, b) => a - b);
  const hasOk = okValues.length > 0;

  return {
    total,
    success: okValues.length,
    timeoutFailed,
    timeout,
    failed,
    failureRate,
    max: hasOk ? okValues[okValues.length - 1] : null,
    p50: hasOk ? percentileNearestRank(okValues, 0.5) : null,
    p95: hasOk ? percentileNearestRank(okValues, 0.95) : null,
    medianLinear: hasOk ? computeMedianLinear(okValues) : null
  };
}

// 按启动场景分表汇总，并严格拦截非法场景、伪造可编辑端点与 retained 污染样本
export function classifyScenarioTable(samples) {
  if (!Array.isArray(samples)) {
    throw createError('W15_INVALID_SAMPLES', '样本必须为数组');
  }
  const buckets = new Map();

  for (const [index, sample] of samples.entries()) {
    if (!sample || typeof sample !== 'object') {
      throw createError('W15_INVALID_SAMPLE', `第 ${index} 个样本必须为对象`);
    }
    const { scenario, endpoint, metricRole, requiresInteractive, recycled, navigations } = sample;
    if (!SCENARIO_KINDS.includes(scenario)) {
      throw createError('W15_UNKNOWN_SCENARIO', `第 ${index} 个样本场景未知：${scenario}`);
    }
    // 可编辑就绪样本不允许使用页面加载/提交类端点冒充
    if (
      (metricRole === 'editableReady' || requiresInteractive === true) &&
      FORBIDDEN_EDITABLE_ENDPOINTS.has(endpoint)
    ) {
      throw createError(
        'W15_INVALID_INTERACTIVE_ENDPOINT',
        `第 ${index} 个样本使用禁止端点 ${endpoint} 冒充可编辑就绪`
      );
    }
    // retained 场景不得混入回收/重新导航样本
    if (scenario === 'retained') {
      const navigationCount =
        navigations === undefined || navigations === null ? 0 : Number(navigations);
      if (recycled === true || navigationCount > 0 || endpoint === 'recycled') {
        throw createError(
          'W15_RETAINED_CONTAMINATED_BY_RECYCLED',
          `第 ${index} 个 retained 样本被回收/导航污染（recycled=${recycled}，navigations=${navigations}，endpoint=${endpoint}）`
        );
      }
    }
    if (!buckets.has(scenario)) buckets.set(scenario, []);
    buckets.get(scenario).push(sample);
  }

  const table = {};
  for (const scenario of SCENARIO_KINDS) {
    if (buckets.has(scenario)) {
      table[scenario] = summarizeMetric(buckets.get(scenario));
    }
  }
  return table;
}

// 判定 P6 相对基线变化率：(D - C) / C
export function evaluateP6RelativeDelta(
  baselineC,
  candidateD,
  maxDelta = W15_BUDGETS.P6.relativeDeltaMax
) {
  if (!isFiniteNumber(maxDelta) || maxDelta < 0) {
    throw createError('W15_INVALID_MAX_DELTA', `maxDelta 必须为非负有限数字，实际为 ${maxDelta}`);
  }
  // 基线缺失：留待补测，严禁当作达标
  if (baselineC === null || baselineC === undefined) {
    return { status: 'PENDING', passed: false, deltaRatio: null, maxDelta };
  }
  // 基线为零：拒绝除零
  if (baselineC === 0) {
    return { status: 'INVALID_ZERO_DENOMINATOR', passed: false, deltaRatio: null, maxDelta };
  }
  // 基线非有限数或为负：基线非法
  if (!isFiniteNumber(baselineC) || baselineC < 0) {
    return { status: 'INVALID_BASELINE', passed: false, deltaRatio: null, maxDelta };
  }
  // 候选值缺失
  if (candidateD === null || candidateD === undefined) {
    return { status: 'PENDING', passed: false, deltaRatio: null, maxDelta };
  }
  // 候选值非法（含零、负数、非有限数）
  if (candidateD === 0 || !isFiniteNumber(candidateD) || candidateD < 0) {
    return { status: 'INVALID_CANDIDATE', passed: false, deltaRatio: null, maxDelta };
  }
  const deltaRatio = (candidateD - baselineC) / baselineC;
  const passed = deltaRatio <= maxDelta;
  return { status: passed ? 'PASS' : 'FAIL', passed, deltaRatio, maxDelta };
}

// 构造统一的门禁项结构
function buildItem(status, reason, measured, budget) {
  return { status, reason, measured, budget };
}

// 判断分段是否显式声明不适用
function isNotApplicable(section) {
  return section.applicable === false || section.notApplicable === true;
}

// 收集样本中出现的禁止端点
function collectForbiddenEndpoints(samples) {
  const found = new Set();
  for (const sample of samples) {
    if (sample && FORBIDDEN_EDITABLE_ENDPOINTS.has(sample.endpoint)) {
      found.add(sample.endpoint);
    }
  }
  return [...found];
}

// 将计数类输入归一到非负数字，非法或缺失按 0 处理
function normalizeCount(value) {
  if (value === undefined || value === null) return 0;
  const numeric = Number(value);
  return Number.isFinite(numeric) && numeric > 0 ? numeric : 0;
}

// 判定 P1/P2/P3 这类 p50 预算项
function evaluateP50Stage(id, rawSection, p50MaxMs, checkForbiddenEndpoint) {
  const budget = { p50MaxMs };
  if (rawSection === undefined || rawSection === null) {
    return buildItem('PENDING', `${id} 未提供测量数据`, null, budget);
  }
  const section = typeof rawSection === 'number' ? { p50Ms: rawSection } : rawSection;
  if (!section || typeof section !== 'object' || Array.isArray(section)) {
    throw createError('W15_INVALID_SECTION', `${id} 输入必须为对象或数字`);
  }
  if (isNotApplicable(section)) {
    return buildItem('NOT_APPLICABLE', `${id} 已标记为不适用`, null, budget);
  }

  let p50Ms = null;
  if (Array.isArray(section.samples)) {
    if (checkForbiddenEndpoint) {
      const forbiddenEndpoints = collectForbiddenEndpoints(section.samples);
      if (forbiddenEndpoints.length > 0) {
        return buildItem(
          'FAIL',
          `${id} 样本使用禁止端点（${forbiddenEndpoints.join('、')}）冒充可编辑就绪`,
          { p50Ms: null, forbiddenEndpoints },
          budget
        );
      }
    }
    const summary = summarizeMetric(section.samples);
    p50Ms = summary.p50;
    if (p50Ms === null) {
      return buildItem(
        'PENDING',
        `${id} 没有成功的耗时样本`,
        { p50Ms: null, total: summary.total, success: summary.success },
        budget
      );
    }
  } else {
    if (checkForbiddenEndpoint && FORBIDDEN_EDITABLE_ENDPOINTS.has(section.endpoint)) {
      return buildItem(
        'FAIL',
        `${id} 使用禁止端点 ${section.endpoint} 冒充可编辑就绪`,
        { p50Ms: null, forbiddenEndpoints: [section.endpoint] },
        budget
      );
    }
    if (section.p50Ms === undefined || section.p50Ms === null) {
      return buildItem('PENDING', `${id} 缺少 p50Ms`, null, budget);
    }
    if (!isFiniteNumber(section.p50Ms) || section.p50Ms < 0) {
      return buildItem('FAIL', `${id} p50Ms 非法：${section.p50Ms}`, { p50Ms: section.p50Ms }, budget);
    }
    p50Ms = section.p50Ms;
  }

  const passed = p50Ms <= p50MaxMs;
  return buildItem(
    passed ? 'PASS' : 'FAIL',
    passed
      ? `${id} p50=${p50Ms}ms 未超过预算 ${p50MaxMs}ms`
      : `${id} p50=${p50Ms}ms 超过预算 ${p50MaxMs}ms`,
    { p50Ms },
    budget
  );
}

// 判定 P4：p50 上限 + 零导航/零回收要求
function evaluateP4(rawSection) {
  const budget = {
    p50MaxMs: W15_BUDGETS.P4.p50MaxMs,
    requireZeroNavigations: W15_BUDGETS.P4.requireZeroNavigations
  };
  if (rawSection === undefined || rawSection === null) {
    return buildItem('PENDING', 'P4 未提供测量数据', null, budget);
  }
  const section = typeof rawSection === 'number' ? { p50Ms: rawSection } : rawSection;
  if (!section || typeof section !== 'object' || Array.isArray(section)) {
    throw createError('W15_INVALID_SECTION', 'P4 输入必须为对象或数字');
  }
  if (isNotApplicable(section)) {
    return buildItem('NOT_APPLICABLE', 'P4 已标记为不适用', null, budget);
  }

  const explicitRecycled = normalizeCount(section.recycledCount);
  const explicitMaxNavigations = normalizeCount(section.maxNavigations);
  let sampleRecycled = 0;
  let sampleMaxNavigations = 0;
  let p50Ms = null;

  if (Array.isArray(section.samples)) {
    for (const sample of section.samples) {
      if (!sample) continue;
      if (sample.recycled === true) sampleRecycled += 1;
      const navigationCount = normalizeCount(sample.navigations);
      if (navigationCount > sampleMaxNavigations) sampleMaxNavigations = navigationCount;
    }
    const summary = summarizeMetric(section.samples);
    p50Ms = summary.p50;
  } else if (section.p50Ms !== undefined && section.p50Ms !== null) {
    if (!isFiniteNumber(section.p50Ms) || section.p50Ms < 0) {
      return buildItem(
        'FAIL',
        `P4 p50Ms 非法：${section.p50Ms}`,
        { p50Ms: section.p50Ms, maxNavigations: explicitMaxNavigations, recycledCount: explicitRecycled },
        budget
      );
    }
    p50Ms = section.p50Ms;
  }

  const recycledCount = Math.max(explicitRecycled, sampleRecycled);
  const maxNavigations = Math.max(explicitMaxNavigations, sampleMaxNavigations);
  const measured = { p50Ms, maxNavigations, recycledCount };

  // 出现回收或导航直接失败，不因缺 p50 而淡化为待定
  if (recycledCount > 0 || maxNavigations > 0) {
    return buildItem(
      'FAIL',
      `P4 要求零导航且未回收，实际 maxNavigations=${maxNavigations}、recycledCount=${recycledCount}`,
      measured,
      budget
    );
  }
  if (p50Ms === null) {
    return buildItem('PENDING', 'P4 缺少成功耗时样本', measured, budget);
  }
  const passed = p50Ms <= W15_BUDGETS.P4.p50MaxMs;
  return buildItem(
    passed ? 'PASS' : 'FAIL',
    passed
      ? `P4 p50=${p50Ms}ms 未超过预算 ${W15_BUDGETS.P4.p50MaxMs}ms 且无导航`
      : `P4 p50=${p50Ms}ms 超过预算 ${W15_BUDGETS.P4.p50MaxMs}ms`,
    measured,
    budget
  );
}

// 判定 P5：IME 反馈 p95 与滚动超帧率
function evaluateP5(section) {
  const budget = {
    imeFeedbackP95MaxMs: W15_BUDGETS.P5.imeFeedbackP95MaxMs,
    scrollOver16_67MsMaxRate: W15_BUDGETS.P5.scrollOver16_67MsMaxRate
  };
  if (section === undefined || section === null) {
    return buildItem('PENDING', 'P5 未提供测量数据', null, budget);
  }
  if (!section || typeof section !== 'object' || Array.isArray(section)) {
    throw createError('W15_INVALID_SECTION', 'P5 输入必须为对象');
  }
  if (isNotApplicable(section)) {
    return buildItem('NOT_APPLICABLE', 'P5 已标记为不适用', null, budget);
  }

  const imeFeedbackP95Ms = section.imeFeedbackP95Ms;
  const scrollOverBudgetRate = section.scrollOverBudgetRate;
  const imeMissing =
    imeFeedbackP95Ms === undefined ||
    imeFeedbackP95Ms === null ||
    (typeof imeFeedbackP95Ms === 'number' && Number.isNaN(imeFeedbackP95Ms));
  const scrollMissing =
    scrollOverBudgetRate === undefined ||
    scrollOverBudgetRate === null ||
    (typeof scrollOverBudgetRate === 'number' && Number.isNaN(scrollOverBudgetRate));

  if (imeMissing || scrollMissing) {
    return buildItem(
      'PENDING',
      `P5 缺少测量项：${[imeMissing ? 'imeFeedbackP95Ms' : null, scrollMissing ? 'scrollOverBudgetRate' : null]
        .filter(Boolean)
        .join('、')}`,
      { imeFeedbackP95Ms: imeMissing ? null : imeFeedbackP95Ms, scrollOverBudgetRate: scrollMissing ? null : scrollOverBudgetRate },
      budget
    );
  }

  const imeInvalid = !isFiniteNumber(imeFeedbackP95Ms) || imeFeedbackP95Ms < 0;
  const scrollInvalid = !isFiniteNumber(scrollOverBudgetRate) || scrollOverBudgetRate < 0;
  if (imeInvalid || scrollInvalid) {
    return buildItem(
      'FAIL',
      'P5 存在非法测量值（必须为非负有限数字）',
      { imeFeedbackP95Ms, scrollOverBudgetRate },
      budget
    );
  }

  const imePassed = imeFeedbackP95Ms <= W15_BUDGETS.P5.imeFeedbackP95MaxMs;
  const scrollPassed = scrollOverBudgetRate <= W15_BUDGETS.P5.scrollOver16_67MsMaxRate;
  const passed = imePassed && scrollPassed;
  return buildItem(
    passed ? 'PASS' : 'FAIL',
    passed
      ? `P5 imeP95=${imeFeedbackP95Ms}ms、scroll 超帧率=${scrollOverBudgetRate} 均在预算内`
      : `P5 超预算：imeP95=${imeFeedbackP95Ms}ms（上限 100）、scroll 超帧率=${scrollOverBudgetRate}（上限 0.05）`,
    { imeFeedbackP95Ms, scrollOverBudgetRate },
    budget
  );
}

// 判定 P6：交互 p95 与稳态 PSS 相对基线变化均不超过 10%
function evaluateP6(section) {
  const budget = { relativeDeltaMax: W15_BUDGETS.P6.relativeDeltaMax };
  if (section === undefined || section === null) {
    return buildItem('PENDING', 'P6 未提供基线/候选数据', null, budget);
  }
  if (!section || typeof section !== 'object' || Array.isArray(section)) {
    throw createError('W15_INVALID_SECTION', 'P6 输入必须为对象');
  }
  if (isNotApplicable(section)) {
    return buildItem('NOT_APPLICABLE', 'P6 已标记为不适用', null, budget);
  }

  const baselineC = section.baselineC;
  const candidateD = section.candidateD;
  const metricKeys = ['interactiveP95', 'steadyPssKiB'];
  const measured = {};

  for (const key of metricKeys) {
    const baselineValue =
      baselineC && typeof baselineC === 'object' ? baselineC[key] : undefined;
    const candidateValue =
      candidateD && typeof candidateD === 'object' ? candidateD[key] : undefined;
    measured[key] = evaluateP6RelativeDelta(baselineValue, candidateValue);
  }

  const results = Object.values(measured);
  if (results.some(result => result.status === 'INVALID_ZERO_DENOMINATOR')) {
    return buildItem(
      'INVALID_ZERO_DENOMINATOR',
      'P6 基线为零，拒绝除零并阻断',
      measured,
      budget
    );
  }
  const failedKeys = metricKeys.filter(key => {
    const status = measured[key].status;
    return status === 'FAIL' || status === 'INVALID_BASELINE' || status === 'INVALID_CANDIDATE';
  });
  if (failedKeys.length > 0) {
    return buildItem(
      'FAIL',
      `P6 未通过：${failedKeys.map(key => `${key}=${measured[key].status}`).join('、')}`,
      measured,
      budget
    );
  }
  if (results.some(result => result.status === 'PENDING')) {
    return buildItem('PENDING', 'P6 缺少基线或候选测量', measured, budget);
  }
  return buildItem('PASS', 'P6 交互 p95 与稳态 PSS 相对基线变化均在 10% 以内', measured, budget);
}

// 判定 P7：时长、前后台切换与稳定性零缺陷指标
function evaluateP7(section) {
  const budget = {
    minDurationMinutes: W15_BUDGETS.P7.minDurationMinutes,
    minBgFgSwitches: W15_BUDGETS.P7.minBgFgSwitches
  };
  if (section === undefined || section === null) {
    return buildItem('PENDING', 'P7 未提供稳定性数据', null, budget);
  }
  if (!section || typeof section !== 'object' || Array.isArray(section)) {
    throw createError('W15_INVALID_SECTION', 'P7 输入必须为对象');
  }
  if (isNotApplicable(section)) {
    return buildItem('NOT_APPLICABLE', 'P7 已标记为不适用', null, budget);
  }

  const missing = [];
  const violations = [];
  const measured = {};

  const duration = section.durationMinutes;
  if (duration === undefined || duration === null || (typeof duration === 'number' && Number.isNaN(duration))) {
    missing.push('durationMinutes');
  } else if (!isFiniteNumber(duration) || duration < W15_BUDGETS.P7.minDurationMinutes) {
    violations.push(`durationMinutes=${duration}（要求 >= ${W15_BUDGETS.P7.minDurationMinutes}）`);
  }
  if (duration !== undefined && duration !== null) measured.durationMinutes = duration;

  const switches = section.bgFgSwitches;
  if (switches === undefined || switches === null || (typeof switches === 'number' && Number.isNaN(switches))) {
    missing.push('bgFgSwitches');
  } else if (!isFiniteNumber(switches) || switches < W15_BUDGETS.P7.minBgFgSwitches) {
    violations.push(`bgFgSwitches=${switches}（要求 >= ${W15_BUDGETS.P7.minBgFgSwitches}）`);
  }
  if (switches !== undefined && switches !== null) measured.bgFgSwitches = switches;

  const requiredFlags = ['zeroCrash', 'zeroAnr', 'zeroDuplicateSend', 'zeroFalseStop', 'zeroLeak'];
  for (const flag of requiredFlags) {
    const value = section[flag];
    if (value === undefined || value === null) {
      missing.push(flag);
    } else if (value !== true) {
      violations.push(`${flag}=${String(value)}`);
    }
    if (value !== undefined && value !== null) measured[flag] = value;
  }

  if (violations.length > 0) {
    return buildItem('FAIL', `P7 违例：${violations.join('；')}`, measured, budget);
  }
  if (missing.length > 0) {
    return buildItem('PENDING', `P7 缺少字段：${missing.join('、')}`, measured, budget);
  }
  return buildItem('PASS', 'P7 时长、切换次数与稳定性零缺陷指标均满足', measured, budget);
}

// 逐项判定 P1–P7 并给出是否放行候选版本
export function evaluateW15Budgets(input) {
  if (!input || typeof input !== 'object' || Array.isArray(input)) {
    throw createError('W15_INVALID_INPUT', '门禁输入必须为对象');
  }
  // 同时兼容大写键（P1）与小写键（p1）
  const readSection = id => (input[id] !== undefined ? input[id] : input[id.toLowerCase()]);

  const p1 = evaluateP50Stage('P1', readSection('P1'), W15_BUDGETS.P1.p50MaxMs, false);
  const p2 = evaluateP50Stage('P2', readSection('P2'), W15_BUDGETS.P2.p50MaxMs, true);
  const p3 = evaluateP50Stage('P3', readSection('P3'), W15_BUDGETS.P3.p50MaxMs, true);
  const p4 = evaluateP4(readSection('P4'));
  const p5 = evaluateP5(readSection('P5'));
  const p6 = evaluateP6(readSection('P6'));
  const p7 = evaluateP7(readSection('P7'));

  const items = { P1: p1, P2: p2, P3: p3, P4: p4, P5: p5, P6: p6, P7: p7 };
  const blockers = [];
  for (const id of ['P1', 'P2', 'P3', 'P4', 'P5', 'P6', 'P7']) {
    const item = items[id];
    if (item.status !== 'PASS' && item.status !== 'NOT_APPLICABLE') {
      blockers.push({ id, status: item.status, reason: item.reason });
    }
  }
  return {
    items,
    blockers,
    decision: blockers.length === 0 ? 'CANDIDATE_READY' : 'HOLD_DEFAULT'
  };
}

// 将 CSV 文本拆分为原始记录（支持双引号包裹、"" 转义与 CRLF/LF 换行）
function splitCsvRecords(text) {
  const records = [];
  let record = [];
  let field = '';
  let inQuotes = false;
  let index = 0;

  while (index < text.length) {
    const char = text[index];
    if (inQuotes) {
      if (char === '"') {
        if (text[index + 1] === '"') {
          field += '"';
          index += 2;
          continue;
        }
        inQuotes = false;
        index += 1;
        continue;
      }
      field += char;
      index += 1;
      continue;
    }
    if (char === '"') {
      inQuotes = true;
      index += 1;
      continue;
    }
    if (char === ',') {
      record.push(field);
      field = '';
      index += 1;
      continue;
    }
    if (char === '\r' || char === '\n') {
      record.push(field);
      field = '';
      records.push(record);
      record = [];
      if (char === '\r' && text[index + 1] === '\n') index += 2;
      else index += 1;
      continue;
    }
    field += char;
    index += 1;
  }
  if (inQuotes) {
    throw createError('W15_CSV_UNTERMINATED_QUOTE', 'CSV 存在未闭合的双引号');
  }
  if (field.length > 0 || record.length > 0) {
    record.push(field);
    records.push(record);
  }
  return records;
}

// 解析简单 CSV 为对象数组，字段保持原始字符串
export function parseCsvRows(csvText) {
  if (typeof csvText !== 'string') {
    throw createError('W15_INVALID_CSV', 'CSV 文本必须为字符串');
  }
  const text = csvText.charCodeAt(0) === 0xfeff ? csvText.slice(1) : csvText;
  const records = splitCsvRecords(text).filter(
    record => !(record.length === 1 && record[0].trim() === '')
  );
  if (records.length === 0) return [];

  const headers = records[0];
  const rows = [];
  for (let rowIndex = 1; rowIndex < records.length; rowIndex += 1) {
    const fields = records[rowIndex];
    const row = {};
    for (let column = 0; column < headers.length; column += 1) {
      row[headers[column]] = column < fields.length ? fields[column] : '';
    }
    rows.push(row);
  }
  return rows;
}
