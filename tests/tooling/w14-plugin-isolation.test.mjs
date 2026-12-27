import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import vm from 'node:vm';

const clientSource = readFileSync(
  new URL('../../src/DshMobile.Runtime/Plugins/Responsive/client.js', import.meta.url),
  'utf8'
);
const layoutVector = JSON.parse(
  readFileSync(new URL('../TestVectors/web-plugin-layout.json', import.meta.url), 'utf8')
);

const composerSelector = '[data-composer-card] [data-composer-input][role="textbox"]';
const missingSlotMarkers = [
  '[data-plugin-config]',
  '[data-cordis-business-view]',
  '[data-connector-page]',
  '[data-plugin-body]'
];

/**
 * 在受限 node:vm 沙箱中挂载响应式客户端，记录样式、监听、观察器、定时器与动画帧，
 * 用于验证缺失标记、规则异常和第三方异常隔离以及卸载后的资源归零。
 */
function createRuntimeHarness({ source = clientSource, shouldThrowAppend = () => false } = {}) {
  const styles = new Map();
  const listeners = new Map();
  const observers = new Set();
  const timers = new Map();
  const frames = new Map();
  const signals = [];
  let nextId = 1;
  let moduleDefinition;
  let hit = true;

  const editor = {
    isConnected: true,
    isContentEditable: true,
    closest: () => null,
    contains: element => element === editor,
    getBoundingClientRect: () => ({ left: 10, top: 10, width: 150, height: 40 }),
    addEventListener(name, callback, options) {
      assert.equal(options?.passive, true);
      assert.equal(options?.capture, true);
      const key = 'editor:' + name;
      listeners.set(key, callback);
      options.signal.addEventListener('abort', () => {
        if (listeners.get(key) === callback) listeners.delete(key);
      });
    },
    removeEventListener(name) {
      listeners.delete('editor:' + name);
    }
  };

  function subscribeFor(targetName) {
    return (name, callback, options) => {
      assert.equal(options?.passive, true);
      assert.equal(options?.capture, true);
      const key = targetName + ':' + name;
      listeners.set(key, callback);
      options.signal.addEventListener('abort', () => {
        if (listeners.get(key) === callback) listeners.delete(key);
      });
    };
  }

  const viewport = {
    width: 360,
    height: 360,
    offsetTop: 0,
    offsetLeft: 0,
    addEventListener: subscribeFor('viewport')
  };

  const documentObject = {
    body: { children: 0, attributes: 0 },
    addEventListener: subscribeFor('document'),
    getElementById: id => styles.get(id) ?? null,
    createElement(tag) {
      assert.equal(tag, 'style');
      return {
        tagName: 'STYLE',
        id: '',
        textContent: '',
        disabled: false,
        remove() {
          if (styles.get(this.id) === this) styles.delete(this.id);
        }
      };
    },
    head: {
      appendChild(node) {
        if (shouldThrowAppend(node.id)) throw new Error('模拟规则挂载异常: ' + node.id);
        assert.ok(!styles.has(node.id), '不应重复挂载样式: ' + node.id);
        styles.set(node.id, node);
        return node;
      }
    },
    querySelector(selector) {
      if (missingSlotMarkers.includes(selector)) return null;
      if (selector === composerSelector) return editor;
      return null;
    },
    elementFromPoint: () => (hit ? editor : null),
    activeElement: undefined
  };

  class FakeMutationObserver {
    constructor(callback) {
      this.callback = callback;
      observers.add(this);
    }

    observe() {}

    disconnect() {
      observers.delete(this);
    }

    trigger() {
      this.callback();
    }
  }

  const windowObject = {
    location: { hostname: '127.0.0.1' },
    visualViewport: viewport,
    __ModuleLoader__: {
      load(definition) {
        if (definition.id === 'dshmobile-web-responsive') moduleDefinition = definition;
      }
    }
  };
  windowObject.top = windowObject;

  const sandbox = {
    window: windowObject,
    document: documentObject,
    console: { info: message => signals.push(message) },
    AbortController,
    MutationObserver: FakeMutationObserver,
    requestAnimationFrame(callback) {
      const id = nextId++;
      frames.set(id, callback);
      return id;
    },
    cancelAnimationFrame(id) {
      frames.delete(id);
    },
    setTimeout(callback) {
      const id = nextId++;
      timers.set(id, callback);
      return id;
    },
    clearTimeout(id) {
      timers.delete(id);
    }
  };

  vm.runInNewContext(source, sandbox);
  assert.equal(moduleDefinition?.id, 'dshmobile-web-responsive');

  function mount() {
    let cleanup;
    assert.doesNotThrow(() => {
      moduleDefinition.factory().apply({
        effect: callback => {
          cleanup = callback();
        }
      });
    });
    assert.equal(typeof cleanup, 'function');
    return cleanup;
  }

  function tickFrame() {
    const pending = [...frames.entries()];
    for (const [id, callback] of pending) {
      if (!frames.has(id)) continue;
      frames.delete(id);
      callback();
    }
  }

  function emitEditorInput(trusted = true) {
    const handler = listeners.get('editor:input');
    assert.ok(handler, '编辑器输入监听应已注册');
    handler({ isTrusted: trusted });
  }

  function loadModule(definition) {
    windowObject.__ModuleLoader__.load(definition);
  }

  function styleCount() {
    return styles.size;
  }

  function assertCleaned() {
    assert.equal(styles.size, 0, '清理后不应残留样式');
    assert.equal(listeners.size, 0, '清理后不应残留事件监听');
    assert.equal(observers.size, 0, '清理后不应残留观察器');
    assert.equal(timers.size, 0, '清理后不应残留定时器');
    assert.equal(frames.size, 0, '清理后不应残留动画帧');
  }

  return {
    document: documentObject,
    styles,
    signals,
    mount,
    tickFrame,
    emitEditorInput,
    loadModule,
    styleCount,
    assertCleaned
  };
}

test('missing slot markers do not throw or disrupt remaining plugin surfaces and composer', () => {
  const harness = createRuntimeHarness();

  // 挂载前确认对话槽、连接器、Cordis 与插件主体标记均不在页面中。
  for (const marker of missingSlotMarkers) {
    assert.equal(harness.document.querySelector(marker), null, '页面应缺少标记: ' + marker);
  }

  const cleanup = harness.mount();
  assert.equal(harness.styleCount(), 6);
  assert.ok(harness.styles.has('dshmobile-web-responsive-v2'));
  for (const ruleName of layoutVector.rules) {
    assert.ok(
      harness.styles.has('dshmobile-web-responsive-' + ruleName),
      '核心规则应正常挂载: ' + ruleName
    );
  }

  // 基础聊天输入区观察仍能完成发现、可编辑与反馈上报。
  harness.tickFrame();
  assert.deepEqual(harness.signals, [
    'dshmobile:mounted',
    'dshmobile:editor-found',
    'dshmobile:editable'
  ]);
  harness.emitEditorInput(true);
  harness.tickFrame();
  assert.deepEqual(harness.signals, [
    'dshmobile:mounted',
    'dshmobile:editor-found',
    'dshmobile:editable',
    'dshmobile:input',
    'dshmobile:feedback'
  ]);

  cleanup();
  harness.assertCleaned();
});

const outerMobileMedia = '@media (max-width: 767px)';
const touchMedia = '@media (pointer: coarse), (max-width: 600px)';
const shortHeroMedia =
  '@media (max-height: 180px) and (pointer: coarse), (max-height: 180px) and (max-width: 767px)';
const narrowComposerMedia = '@media (max-width: 600px), (max-height: 480px) and (pointer: coarse)';
const installerShortMedia = '@media (max-height: 520px)';
const reducedMotionMedia = '@media (prefers-reduced-motion: reduce)';
const allowedInnerMedia = new Set([
  touchMedia,
  shortHeroMedia,
  narrowComposerMedia,
  installerShortMedia,
  reducedMotionMedia
]);

const allowedSelectorPrefixes = [
  '[data-plugin-panel]',
  ':is([data-plugin-panel] [data-plugin-config], [data-cordis-business-view])',
  '[data-cordis-panel]',
  ':is([data-connector-page], [data-connectors][data-connector-detail], [data-custom-server-page])',
  '[data-connectors][data-connector-detail]',
  '[data-connector-page]',
  '[data-custom-server-page]',
  'fieldset[data-install-registry]',
  '[data-conversation-content]',
  '[data-composer-card]',
  '[data-content-phase="hero"] [data-composer-card]',
  'button[data-sidebar-opener]',
  '[data-conversation-header-corner]'
];

const installDialogPrefixes = [
  '[role="dialog"][aria-modal="true"]:is(:has([data-install-phase]), :has(input[data-modal-autofocus][type="text"]):has(button[aria-expanded][aria-controls][aria-haspopup="dialog"]))',
  '[role="dialog"][aria-modal="true"]:has(button[aria-haspopup="dialog"][aria-controls])'
];

function isAllowedSelector(selector) {
  if (allowedSelectorPrefixes.some(prefix => selector.startsWith(prefix))) return true;
  if (installDialogPrefixes.some(prefix => selector.startsWith(prefix))) return true;
  if (/^body > (?:aside\.ozf-drawer|button\.ozf-launcher|\.ozf-)/.test(selector)) return true;
  return false;
}

function findMatchingBrace(text, openIndex) {
  let depth = 0;
  for (let index = openIndex; index < text.length; index++) {
    if (text[index] === '{') depth++;
    else if (text[index] === '}') {
      depth--;
      if (depth === 0) return index;
    }
  }
  return -1;
}

function splitTopLevelCommas(text) {
  const parts = [];
  let depth = 0;
  let start = 0;
  let quote = null;
  for (let index = 0; index < text.length; index++) {
    const character = text[index];
    if (quote) {
      if (character === quote && text[index - 1] !== '\\') quote = null;
      continue;
    }
    if (character === '"' || character === "'") {
      quote = character;
      continue;
    }
    if (character === '(' || character === '[') depth++;
    else if (character === ')' || character === ']') depth--;
    else if (character === ',' && depth === 0) {
      parts.push(text.slice(start, index));
      start = index + 1;
    }
  }
  assert.equal(depth, 0, '选择器括号应配平');
  parts.push(text.slice(start));
  return parts;
}

function collectCssRules(styleText, styleName) {
  const trimmed = styleText.trim();
  const rules = [];
  if (styleName === 'dshmobile-web-responsive-v2') {
    // v2 直接由多条顶层媒体查询组成，外层没有统一的 767px 包装。
    parseBlocks(trimmed.replace(/\/\*[\s\S]*?\*\//g, ''), [], rules, styleName);
    return rules;
  }
  assert.ok(
    trimmed.startsWith(outerMobileMedia + ' {'),
    '每条样式都应处于外层移动端媒体查询约束内: ' + styleName
  );
  assert.ok(trimmed.endsWith('}'), '外层媒体查询应以花括号闭合: ' + styleName);
  const withoutOuterWrapper = trimmed.slice(trimmed.indexOf('{') + 1, -1);
  const withoutComments = withoutOuterWrapper.replace(/\/\*[\s\S]*?\*\//g, '');
  parseBlocks(withoutComments, [outerMobileMedia], rules, styleName);
  return rules;
}

function parseBlocks(cssText, mediaPath, rules, styleName) {
  let cursor = 0;
  while (cursor < cssText.length) {
    while (cursor < cssText.length && /\s/.test(cssText[cursor])) cursor++;
    if (cursor >= cssText.length) break;

    if (cssText.startsWith('@media', cursor)) {
      const open = cssText.indexOf('{', cursor);
      assert.ok(open > cursor, '媒体查询块缺少花括号: ' + styleName);
      const prelude = cssText.slice(cursor, open).trim().replace(/\s+/g, ' ');
      assert.ok(allowedInnerMedia.has(prelude), '出现未受控的嵌套媒体查询: ' + prelude);
      const close = findMatchingBrace(cssText, open);
      assert.ok(close > open, '媒体查询块缺少闭合花括号: ' + styleName);
      parseBlocks(cssText.slice(open + 1, close), [...mediaPath, prelude], rules, styleName);
      cursor = close + 1;
      continue;
    }

    const open = cssText.indexOf('{', cursor);
    assert.ok(open > cursor, 'CSS 规则缺少花括号: ' + styleName);
    const close = cssText.indexOf('}', open);
    assert.ok(close > open, 'CSS 规则缺少闭合花括号: ' + styleName);
    const prelude = cssText.slice(cursor, open).trim();
    assert.ok(!prelude.startsWith('@'), '仅允许受控 @media 包装: ' + prelude);
    const declarations = cssText.slice(open + 1, close).trim();
    assert.ok(declarations.length > 0, '规则声明不应为空: ' + styleName);
    for (const rawSelector of splitTopLevelCommas(prelude)) {
      const selector = rawSelector.replace(/\s+/g, ' ').trim();
      assert.ok(selector.length > 0, '选择器不应为空: ' + styleName);
      rules.push({ styleName, selector, declarations, mediaPath: [...mediaPath] });
    }
    cursor = close + 1;
  }
}

test('style rules remain strictly scoped and never bleed into unrelated panels or dialogs', () => {
  assert.deepEqual(layoutVector.rules, ['manager', 'content', 'install', 'connectors', 'cordis']);

  const defaultHarness = createRuntimeHarness();
  const defaultCleanup = defaultHarness.mount();
  assert.equal(defaultHarness.styleCount(), 6);
  assert.ok(!defaultHarness.styles.has('dshmobile-web-responsive-openCodeFree'));
  for (const ruleName of layoutVector.rules) {
    assert.ok(defaultHarness.styles.has('dshmobile-web-responsive-' + ruleName));
  }

  const enabledSource = clientSource.replace(
    'const verifiedFreeModels = false;',
    'const verifiedFreeModels = true;'
  );
  assert.notEqual(enabledSource, clientSource);
  const enabledHarness = createRuntimeHarness({ source: enabledSource });
  const enabledCleanup = enabledHarness.mount();
  assert.equal(enabledHarness.styleCount(), 7);
  assert.ok(enabledHarness.styles.has('dshmobile-web-responsive-openCodeFree'));

  const allStyles = [
    ...[...defaultHarness.styles.entries()].map(([id, node]) => ({ id, node })),
    ...[...enabledHarness.styles.entries()].map(([id, node]) => ({ id, node }))
  ];
  const allSelectors = [];
  for (const { id, node } of allStyles) {
    const rules = collectCssRules(node.textContent, id);
    assert.ok(rules.length > 0, '样式应包含至少一条规则: ' + id);
    for (const rule of rules) {
      if (id === 'dshmobile-web-responsive-v2') {
        assert.ok(rule.mediaPath.length >= 1, 'v2 规则应位于媒体查询约束内: ' + rule.selector);
        assert.ok(
          allowedInnerMedia.has(rule.mediaPath[0]),
          'v2 规则首层媒体查询应在白名单内: ' + rule.mediaPath[0]
        );
      } else {
        assert.equal(rule.mediaPath[0], outerMobileMedia, '每条规则都应受移动端媒体查询约束: ' + id);
      }
      for (const inner of rule.mediaPath.slice(1)) {
        assert.ok(allowedInnerMedia.has(inner), '嵌套媒体查询应在白名单内: ' + inner);
      }
      assert.ok(
        isAllowedSelector(rule.selector),
        '选择器前缀应精确绑定受管容器标记: ' + id + ' -> ' + rule.selector
      );
      assert.ok(
        rule.selector !== '*' && !rule.selector.startsWith('*'),
        '不应存在无作用域通配符选择器: ' + rule.selector
      );
      assert.ok(
        !rule.selector.includes('#unrelated'),
        '不应出现会误伤无关弹窗的选择器: ' + rule.selector
      );
      assert.ok(
        !/^(?:html|body)(?:\s|,|$)/.test(rule.selector) ||
          /^body > (?:aside\.ozf-drawer|button\.ozf-launcher|\.ozf-)/.test(rule.selector),
        '不应出现未限定的全局 html/body 选择器: ' + rule.selector
      );
      if (rule.selector.startsWith('[role="dialog"]')) {
        assert.ok(
          rule.selector.startsWith('[role="dialog"][aria-modal="true"]'),
          '弹窗规则必须同时要求 aria-modal="true": ' + rule.selector
        );
      }
      if (id === 'dshmobile-web-responsive-v2') {
        assert.ok(rule.mediaPath.length >= 1, 'v2 规则必须位于具体交互或视口媒体查询内: ' + rule.selector);
        assert.ok(
          allowedInnerMedia.has(rule.mediaPath[0]),
          'v2 规则首层媒体查询应在白名单内: ' + rule.mediaPath[0]
        );
      }
      if (
        rule.selector.startsWith('button[data-sidebar-opener]') ||
        rule.selector.startsWith('[data-conversation-header-corner]')
      ) {
        assert.ok(rule.mediaPath.includes(touchMedia), '触控入口应在 pointer: coarse / 窄屏约束内');
      }
      if (rule.selector.includes(':focus-within')) {
        assert.ok(rule.mediaPath.includes(shortHeroMedia), ' hero 聚焦草稿应在短视口约束内');
      }
      if (rule.selector.startsWith('[data-composer-card]')) {
        assert.ok(rule.mediaPath.includes(narrowComposerMedia), '输入区规则应在窄屏约束内');
      }
      if (rule.mediaPath.includes(installerShortMedia)) {
        assert.ok(
          rule.selector.startsWith('[role="dialog"][aria-modal="true"]'),
          '安装器矮视口规则必须限定在受管对话框内: ' + rule.selector
        );
      }
      if (rule.mediaPath.includes(reducedMotionMedia)) {
        assert.ok(
          id === 'dshmobile-web-responsive-openCodeFree',
          '减少动态效果媒体查询仅属于 openCodeFree 规则'
        );
      }
      allSelectors.push(rule.selector);
    }
  }

  const requiredFragments = [
    '[data-plugin-panel]',
    '[data-cordis-business-view]',
    '[data-cordis-panel]',
    '[data-connector-page]',
    '[data-connectors][data-connector-detail]',
    '[data-plugin-panel] [data-mine-group]',
    '[data-custom-server-page]',
    '[role="dialog"][aria-modal="true"]:is(:has([data-install-phase])',
    'fieldset[data-install-registry]',
    '[data-conversation-content]',
    '[data-composer-card]',
    'button[data-sidebar-opener]',
    '[data-conversation-header-corner]',
    'body > .ozf-',
    'body > aside.ozf-drawer'
  ];
  for (const fragment of requiredFragments) {
    assert.ok(
      allSelectors.some(selector => selector.includes(fragment)),
      '应存在绑定受管容器的选择器片段: ' + fragment
    );
  }
  assert.ok(
    !allStyles.some(({ node }) => node.textContent.includes('#unrelated')),
    '样式文本中不应出现无关弹窗标识'
  );

  defaultCleanup();
  enabledCleanup();
  defaultHarness.assertCleaned();
  enabledHarness.assertCleaned();
});

test('single-plugin or single-rule runtime exception never breaks sibling rules or chat composer', () => {
  const brokenRuleNames = ['content', 'connectors'];
  const harness = createRuntimeHarness({
    shouldThrowAppend: id =>
      brokenRuleNames.some(name => id === 'dshmobile-web-responsive-' + name)
  });

  // 模拟第三方插件模块应用阶段抛出异常，响应式客户端仍应独立完成挂载。
  const brokenThirdPartyDefinition = {
    id: 'third-party-broken-plugin',
    factory: () => ({
      apply() {
        throw new Error('第三方插件模块异常');
      }
    })
  };
  harness.loadModule(brokenThirdPartyDefinition);
  assert.throws(
    () => brokenThirdPartyDefinition.factory().apply({ effect() {} }),
    /第三方插件模块异常/
  );
  assert.equal(harness.styleCount(), 0, '第三方异常不应改变响应式客户端的初始状态');

  const cleanup = harness.mount();
  assert.ok(harness.styles.has('dshmobile-web-responsive-v2'));
  assert.ok(harness.styles.has('dshmobile-web-responsive-manager'));
  assert.ok(harness.styles.has('dshmobile-web-responsive-install'));
  assert.ok(harness.styles.has('dshmobile-web-responsive-cordis'));
  assert.ok(!harness.styles.has('dshmobile-web-responsive-content'));
  assert.ok(!harness.styles.has('dshmobile-web-responsive-connectors'));
  assert.equal(harness.styleCount(), 4);

  harness.tickFrame();
  assert.deepEqual(harness.signals, [
    'dshmobile:mounted',
    'dshmobile:editor-found',
    'dshmobile:editable'
  ]);
  harness.emitEditorInput(true);
  harness.tickFrame();
  assert.deepEqual(harness.signals, [
    'dshmobile:mounted',
    'dshmobile:editor-found',
    'dshmobile:editable',
    'dshmobile:input',
    'dshmobile:feedback'
  ]);

  cleanup();
  harness.assertCleaned();
});

test('unverified third-party package defaults never mount openCodeFree and disabling enhancement restores baseline', () => {
  // 默认客户端源码必须保持专项规则关闭。
  assert.ok(clientSource.includes('const verifiedFreeModels = false;'));
  assert.ok(!clientSource.includes('const verifiedFreeModels = true;'));

  const harness = createRuntimeHarness();
  const bodyBaseline = { children: 0, attributes: 0 };
  assert.deepEqual(harness.document.body, bodyBaseline);

  const cleanup = harness.mount();
  assert.equal(harness.styleCount(), 6);
  assert.equal(harness.document.getElementById('dshmobile-web-responsive-openCodeFree'), null);
  assert.ok(!harness.styles.has('dshmobile-web-responsive-openCodeFree'));
  assert.ok(harness.styles.has('dshmobile-web-responsive-v2'));
  for (const ruleName of layoutVector.rules) {
    assert.ok(harness.styles.has('dshmobile-web-responsive-' + ruleName));
  }

  cleanup();
  harness.assertCleaned();
  assert.equal(harness.document.getElementById('dshmobile-web-responsive-openCodeFree'), null);
  assert.deepEqual(harness.document.body, bodyBaseline, '卸载后不应留下任何 DOM 改动');

  // 再次挂载并卸载，确认每次都能回归官方基线且不残留事件或观察器。
  const secondCleanup = harness.mount();
  assert.equal(harness.styleCount(), 6);
  assert.ok(!harness.styles.has('dshmobile-web-responsive-openCodeFree'));
  secondCleanup();
  harness.assertCleaned();
  assert.deepEqual(harness.document.body, bodyBaseline, '二次卸载后仍不应留下 DOM 残留');
});
