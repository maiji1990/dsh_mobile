import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import vm from 'node:vm';

const clientSource = readFileSync(
  new URL('../../src/DshMobile.Runtime/Plugins/Responsive/client.js', import.meta.url),
  'utf8'
);
const layout = JSON.parse(readFileSync(new URL('../TestVectors/web-plugin-layout.json', import.meta.url), 'utf8'));

const ZERO_COUNTERS = Object.freeze({
  styleCount: 0,
  eventListenerCount: 0,
  mutationObserverCount: 0,
  resizeObserverCount: 0,
  animationFrameCount: 0,
  timeoutCount: 0
});

function createEnvironment(options = {}) {
  const {
    hostname = '127.0.0.1',
    embedTop = false,
    withVisualViewport = true,
    withMutationObserver = true,
    bodyPresent = true,
    throwOnAppendIds = []
  } = options;

  const counters = { ...ZERO_COUNTERS };
  const logs = [];
  const styleNodes = new Set();
  const styleById = new Map();

  function createStyleNode() {
    const node = {
      tagName: 'STYLE',
      id: '',
      textContent: '',
      remove() {
        if (!styleNodes.delete(node)) return;
        counters.styleCount--;
        if (!node.id) return;
        const list = styleById.get(node.id);
        if (!list) return;
        const index = list.indexOf(node);
        if (index >= 0) list.splice(index, 1);
        if (list.length === 0) styleById.delete(node.id);
      }
    };
    return node;
  }

  function appendStyle(node) {
    if (throwOnAppendIds.some(name => node.id === name || node.id.endsWith('-' + name))) {
      throw new Error('模拟 appendChild 失败: ' + node.id);
    }
    if (styleNodes.has(node)) return node;
    styleNodes.add(node);
    counters.styleCount++;
    if (node.id) {
      const list = styleById.get(node.id) ?? [];
      list.push(node);
      styleById.set(node.id, list);
    }
    return node;
  }

  // 仅统计 visualViewport、document 与 editor 上的监听器，支持 signal 与 removeEventListener 两条注销路径。
  function createTrackedTarget() {
    const entries = [];

    function removeRecord(record) {
      if (record.removed) return;
      record.removed = true;
      const index = entries.indexOf(record);
      if (index >= 0) entries.splice(index, 1);
      counters.eventListenerCount--;
    }

    function addEventListener(type, listener, opts) {
      if (typeof listener !== 'function') return;
      const capture = typeof opts === 'boolean' ? opts : Boolean(opts?.capture);
      const signal = typeof opts === 'object' && opts ? opts.signal : undefined;
      if (signal?.aborted) return;
      const existing = entries.find(entry => entry.type === type && entry.listener === listener && entry.capture === capture);
      if (existing) return;
      const record = { type, listener, capture, signal, removed: false };
      entries.push(record);
      counters.eventListenerCount++;
      if (signal) signal.addEventListener('abort', () => removeRecord(record), { once: true });
    }

    function removeEventListener(type, listener, opts) {
      const capture = typeof opts === 'boolean' ? opts : Boolean(opts?.capture);
      const index = entries.findIndex(entry => entry.type === type && entry.listener === listener && entry.capture === capture);
      if (index >= 0) removeRecord(entries[index]);
    }

    function dispatch(type, event = {}) {
      const snapshot = entries.filter(entry => entry.type === type);
      for (const record of snapshot) {
        if (record.removed) continue;
        record.listener.call(target, event);
      }
    }

    const target = { addEventListener, removeEventListener };
    return { target, dispatch, entries };
  }

  const viewportTarget = createTrackedTarget();
  const documentTarget = createTrackedTarget();
  const editorTarget = createTrackedTarget();

  const visualViewport = withVisualViewport
    ? {
        width: 360,
        height: 640,
        offsetLeft: 0,
        offsetTop: 0,
        addEventListener: viewportTarget.target.addEventListener,
        removeEventListener: viewportTarget.target.removeEventListener
      }
    : undefined;

  const editor = {
    isConnected: true,
    isContentEditable: true,
    closest: () => null,
    getBoundingClientRect: () => ({ left: 10, top: 10, right: 160, bottom: 50, width: 150, height: 40 }),
    contains: element => element === editor,
    checkVisibility: () => true,
    addEventListener: editorTarget.target.addEventListener,
    removeEventListener: editorTarget.target.removeEventListener
  };

  const document = {
    body: bodyPresent ? {} : null,
    head: { appendChild: appendStyle },
    getElementById: id => styleById.get(id)?.[0] ?? null,
    createElement: tag => {
      assert.equal(tag, 'style');
      return createStyleNode();
    },
    addEventListener: documentTarget.target.addEventListener,
    removeEventListener: documentTarget.target.removeEventListener,
    querySelector: selector => (selector.includes('data-composer-card') ? editor : null),
    elementFromPoint: () => editor,
    activeElement: null
  };

  const activeObservers = new Set();
  let MutationObserverClass;
  if (withMutationObserver) {
    MutationObserverClass = class MutationObserver {
      constructor(callback) {
        this.callback = callback;
        this.observing = false;
        this.target = null;
      }

      observe(target, opts) {
        if (target === null || target === undefined) {
          throw new TypeError('MutationObserver.observe 目标不能为空');
        }
        if (!this.observing) {
          this.observing = true;
          activeObservers.add(this);
          counters.mutationObserverCount++;
        }
        this.target = target;
        this.options = opts;
      }

      disconnect() {
        if (!this.observing) return;
        this.observing = false;
        activeObservers.delete(this);
        counters.mutationObserverCount--;
      }

      trigger(records = []) {
        // 断开后不可再触发。
        if (!this.observing) return;
        this.callback(records, this);
      }
    };
  }

  class ResizeObserver {
    constructor(callback) {
      this.callback = callback;
      this.active = true;
      counters.resizeObserverCount++;
    }

    observe() {}

    unobserve() {}

    disconnect() {
      if (!this.active) return;
      this.active = false;
      counters.resizeObserverCount--;
    }
  }

  let nextId = 1;
  const frames = new Map();
  const timeouts = new Map();

  function requestAnimationFrame(callback) {
    const id = nextId++;
    frames.set(id, callback);
    counters.animationFrameCount++;
    return id;
  }

  function cancelAnimationFrame(id) {
    if (frames.delete(id)) counters.animationFrameCount--;
  }

  function setTimeoutCallback(callback, delay, ...args) {
    const id = nextId++;
    timeouts.set(id, { callback, args });
    counters.timeoutCount++;
    return id;
  }

  function clearTimeoutCallback(id) {
    if (timeouts.delete(id)) counters.timeoutCount--;
  }

  function flushAnimationFrames(limit = 1000) {
    let steps = 0;
    while (frames.size > 0) {
      if (++steps > limit) throw new Error('动画帧回调出现死循环');
      const [id, callback] = frames.entries().next().value;
      frames.delete(id);
      counters.animationFrameCount--;
      callback(0);
    }
  }

  let moduleDefinition;
  const windowObject = {
    location: { hostname },
    __ModuleLoader__: {
      load: definition => {
        moduleDefinition = definition;
      }
    }
  };
  if (withVisualViewport) windowObject.visualViewport = visualViewport;
  windowObject.top = embedTop ? {} : windowObject;

  const sandbox = {
    window: windowObject,
    document,
    console: { info: msg => logs.push(String(msg)) },
    AbortController,
    ResizeObserver,
    requestAnimationFrame,
    cancelAnimationFrame,
    setTimeout: setTimeoutCallback,
    clearTimeout: clearTimeoutCallback
  };
  if (withMutationObserver) sandbox.MutationObserver = MutationObserverClass;

  vm.runInNewContext(clientSource, sandbox);
  assert.equal(moduleDefinition.id, 'dshmobile-web-responsive');

  function mount() {
    let cleanup;
    moduleDefinition.factory().apply({
      effect: effect => {
        cleanup = effect();
      }
    });
    assert.equal(typeof cleanup, 'function');
    return cleanup;
  }

  function triggerViewportResize() {
    viewportTarget.dispatch('resize', {});
  }

  function triggerEditorBeforeInput(trusted = true) {
    editorTarget.dispatch('beforeinput', { isTrusted: trusted });
  }

  function styleIds() {
    return [...styleNodes].map(node => node.id);
  }

  return {
    counters,
    logs,
    mount,
    flushAnimationFrames,
    triggerViewportResize,
    triggerEditorBeforeInput,
    styleIds,
    activeObservers
  };
}

function assertZeroCounters(counters) {
  assert.deepEqual({ ...counters }, { ...ZERO_COUNTERS });
}

function assertRuleStyles(environment, expectedRuleNames) {
  const ids = environment.styleIds();
  assert.equal(new Set(ids).size, ids.length, '样式节点 ID 不应重复');
  assert.ok(ids.includes('dshmobile-web-responsive-v2'), '缺少核心样式规则');
  for (const name of expectedRuleNames) {
    assert.ok(ids.includes('dshmobile-web-responsive-' + name), '缺少样式规则: ' + name);
  }
}

test('25 consecutive mount/unmount cycles return all 6 resource counters strictly to zero', () => {
  const environment = createEnvironment();

  for (let cycle = 0; cycle < 25; cycle++) {
    const cleanup = environment.mount();

    // 挂载峰期：6 个 style，且监听器、观察器、动画帧与定时器均处于活跃状态。
    assert.equal(environment.counters.styleCount, 6);
    assertRuleStyles(environment, layout.rules);
    assert.ok(environment.counters.eventListenerCount > 0);
    assert.ok(environment.counters.mutationObserverCount > 0);
    assert.ok(environment.counters.animationFrameCount > 0);
    assert.ok(environment.counters.timeoutCount > 0);
    assert.equal(environment.counters.resizeObserverCount, 0);

    // 执行挂载安排的 rAF，使编辑器监听器完成注册。
    environment.flushAnimationFrames();
    // 触发一次视觉视口变化与编辑器 beforeinput。
    environment.triggerViewportResize();
    environment.triggerEditorBeforeInput();

    // 事件触发后仍需存在活跃资源，随后执行排队的 rAF。
    assert.equal(environment.counters.styleCount, 6);
    assert.ok(environment.counters.eventListenerCount > 0);
    assert.ok(environment.counters.mutationObserverCount > 0);
    assert.ok(environment.counters.animationFrameCount > 0);
    assert.ok(environment.counters.timeoutCount > 0);
    environment.flushAnimationFrames();

    cleanup();
    assertZeroCounters(environment.counters);
  }
});

test('concurrent duplicate apply calls never duplicate style nodes and cleanup resets all counters to zero', () => {
  const environment = createEnvironment();

  const firstCleanup = environment.mount();
  const secondCleanup = environment.mount();

  assert.equal(environment.counters.styleCount, 6);
  const ids = environment.styleIds();
  assert.equal(ids.length, 6);
  assert.equal(new Set(ids).size, 6, '并发 apply 不应产生重复的样式 ID');
  assertRuleStyles(environment, layout.rules);

  // 第二次 apply 在已有核心样式时提前返回，不应叠加监听器、观察器或定时器。
  assert.equal(environment.counters.eventListenerCount, 4);
  assert.equal(environment.counters.mutationObserverCount, 1);
  assert.equal(environment.counters.animationFrameCount, 1);
  assert.equal(environment.counters.timeoutCount, 1);
  assert.equal(environment.counters.resizeObserverCount, 0);

  // 先后调用两次清理函数，全部资源计数严格归零。
  firstCleanup();
  secondCleanup();
  assertZeroCounters(environment.counters);
});

test('missing capabilities or runtime errors degrade gracefully without crashing page or leaking resources', () => {
  const allRules = layout.rules;
  const unexpectedErrors = [];

  function runScenario(scenario, verify) {
    let cleanup;
    try {
      cleanup = scenario.mount();
    } catch (error) {
      unexpectedErrors.push(error);
      return;
    }
    try {
      verify(scenario, cleanup);
    } finally {
      cleanup();
      assertZeroCounters(scenario.counters);
    }
  }

  // (a) 缺失 MutationObserver：仅布局规则与视口监听器生效。
  runScenario(createEnvironment({ withMutationObserver: false }), (environment, cleanup) => {
    assert.equal(environment.counters.styleCount, 6);
    assertRuleStyles(environment, allRules);
    assert.equal(environment.counters.mutationObserverCount, 0);
    cleanup();
  });

  // (b) 缺失 window.visualViewport：编辑器观察与事件监听仍可安全运行。
  runScenario(createEnvironment({ withVisualViewport: false }), (environment, cleanup) => {
    assert.equal(environment.counters.styleCount, 6);
    assertRuleStyles(environment, allRules);
    environment.flushAnimationFrames();
    // 编辑器在首帧即被发现并注册 focus、beforeinput、input 三个监听器。
    assert.equal(environment.counters.eventListenerCount, 3);
    assert.equal(environment.counters.mutationObserverCount, 0);
    cleanup();
  });

  // (c) document.body === null：observe 失败被隔离，其余规则照常挂载。
  runScenario(createEnvironment({ bodyPresent: false }), (environment, cleanup) => {
    assert.equal(environment.counters.styleCount, 6);
    assertRuleStyles(environment, allRules);
    assert.equal(environment.counters.mutationObserverCount, 0);
    assert.equal(environment.counters.animationFrameCount, 0);
    assert.equal(environment.counters.timeoutCount, 0);
    cleanup();
  });

  // (d) 非回环域名或嵌入式窗口：拒绝启用编辑器与视口观察，但布局规则仍挂载。
  for (const variant of [{ hostname: 'example.com' }, { hostname: '127.0.0.1', embedTop: true }]) {
    runScenario(createEnvironment(variant), (environment, cleanup) => {
      assert.equal(environment.counters.styleCount, 6);
      assertRuleStyles(environment, allRules);
      assert.equal(environment.counters.eventListenerCount, 0);
      assert.equal(environment.counters.mutationObserverCount, 0);
      assert.equal(environment.counters.animationFrameCount, 0);
      assert.equal(environment.counters.timeoutCount, 0);
      cleanup();
    });
  }

  // (e) appendChild 对 connectors 与 install 规则抛异常：其余规则继续生效且随后可完整清理。
  runScenario(createEnvironment({ throwOnAppendIds: ['connectors', 'install'] }), (environment, cleanup) => {
    assert.equal(environment.counters.styleCount, 4);
    const ids = environment.styleIds();
    assert.equal(ids.length, 4);
    assert.equal(new Set(ids).size, 4);
    assert.ok(ids.includes('dshmobile-web-responsive-v2'));
    for (const name of ['manager', 'content', 'cordis']) {
      assert.ok(ids.includes('dshmobile-web-responsive-' + name), '未受影响的规则应继续生效: ' + name);
    }
    assert.ok(!ids.includes('dshmobile-web-responsive-connectors'));
    assert.ok(!ids.includes('dshmobile-web-responsive-install'));
    assert.ok(environment.counters.mutationObserverCount > 0);
    assert.ok(environment.counters.animationFrameCount > 0);
    assert.ok(environment.counters.timeoutCount > 0);
    environment.flushAnimationFrames();
    assert.ok(environment.counters.eventListenerCount > 0);
    cleanup();
  });

  assert.deepEqual(unexpectedErrors, []);
});
