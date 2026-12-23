import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import path from 'node:path';
import vm from 'node:vm';
import { fileURLToPath } from 'node:url';
import * as indexModule from '../../src/DshMobile.Runtime/Plugins/HostBridge/index.js';

// 被测试插件与元数据
const DIR = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '../../src/DshMobile.Runtime/Plugins/HostBridge');
const CLIENT_SRC = readFileSync(path.join(DIR, 'client.js'), 'utf8');
const PKG = JSON.parse(readFileSync(path.join(DIR, 'package.json'), 'utf8'));
const PREF_KEYS = ['themeMode', 'eagerWarmup', 'webTouch', 'terminalHighlight'];
const NATIVE_TARGETS = [['运行环境', 'runtime'], ['检查更新', 'updates'], ['权限与自动化', 'automation'], ['远程 SSH', 'remote'], ['网络与镜像', 'network'], ['离线终端', 'terminal'], ['模型凭据', 'credentials'], ['原生工作区', 'workspace_files'], ['重新加载对话页', 'reload_chat']];
const tick = () => new Promise((resolve) => setImmediate(resolve));
const okJson = (data) => ({ ok: true, status: 200, statusText: 'OK', json: async () => ({ code: 'HOST_BRIDGE_OK', data }) });
const fail503 = (message) => ({ ok: false, status: 503, statusText: 'Service Unavailable', json: async () => ({ code: 'HOST_BRIDGE_UNAVAILABLE', message }) });
// 默认宿主响应：覆盖插件读取的全部接口
function defaultFetch(url, init) {
  const body = init.body ? JSON.parse(init.body) : {};
  if (url.endsWith('/state')) return okJson({ appVersion: '1.2.3', dshState: 'ready', dshVersion: '1.0.0', themeMode: 'system', eagerWarmup: false, webTouch: false, terminalHighlight: false, sandboxCode: 'not_probed', workspace: { projectName: 'demo', fileCount: 2, gitChangedCount: 1, isGitRepo: true } });
  if (url.endsWith('/prefs')) return okJson(body);
  if (url.endsWith('/workspace/summary')) return okJson({ projectName: 'demo', fileCount: 3, gitChangedCount: 2, isGitRepo: true });
  if (url.endsWith('/sandbox-probe')) return okJson({ code: 'ok', bubblewrap: 'full', landlock: 'partial' });
  return okJson({ ok: true });
}
// 轻量同步 React 运行时：setState 通过微任务触发重渲染，卸载时运行清理函数
function createReactRuntime() {
  let current = null;
  const createElement = (type, props, ...kids) => { const raw = kids.length ? kids : (props && props.children !== undefined ? [props.children] : []); const children = raw.flat(Infinity).filter((c) => c != null && c !== false && c !== true); return { type, props: { ...(props || {}), children: children.length <= 1 ? children[0] : children }, children }; };
  const walk = (node, out) => { if (Array.isArray(node)) return node.forEach((n) => walk(n, out)); if (node && typeof node === 'object') { out.push(node); node.children.forEach((c) => walk(c, out)); } };
  const textOf = (node) => Array.isArray(node) ? node.map(textOf).join('') : typeof node === 'string' ? node : node?.children ? node.children.map(textOf).join('') : '';
  const expand = (node) => node == null || typeof node === 'boolean' ? null : typeof node === 'string' || typeof node === 'number' ? String(node) : Array.isArray(node) ? node.map(expand).flat(Infinity).filter((n) => n != null) : typeof node.type === 'function' ? expand(node.type(node.props)) : { type: node.type, props: node.props, children: node.children.map(expand).flat(Infinity).filter((n) => n != null) };
  const useState = (initial) => { const inst = current, idx = inst.idx++; if (!(idx in inst.hooks)) inst.hooks[idx] = { value: typeof initial === 'function' ? initial() : initial }; const cell = inst.hooks[idx]; return [cell.value, (next) => { const value = typeof next === 'function' ? next(cell.value) : next; if (Object.is(value, cell.value)) return; cell.value = value; inst.schedule(); }]; };
  const useRef = (initial) => { const inst = current, idx = inst.idx++; if (!(idx in inst.hooks)) inst.hooks[idx] = { value: { current: initial } }; return inst.hooks[idx].value; };
  const useEffect = (fn, deps) => { const inst = current, idx = inst.idx++, prev = inst.hooks[idx]; if (prev && deps && prev.deps && deps.length === prev.deps.length && deps.every((d, i) => Object.is(d, prev.deps[i]))) return; inst.hooks[idx] = { deps, cleanup: prev && prev.cleanup, run: fn }; inst.effects.push(idx); };
  const mountComponent = (Component) => {
    const inst = { hooks: [], idx: 0, effects: [], tree: [], alive: true, scheduled: false };
    const render = () => {
      inst.idx = 0; inst.effects = []; current = inst;
      try { const out = expand(Component({})); inst.tree = out == null ? [] : Array.isArray(out) ? out : [out]; } finally { current = null; }
      for (const idx of inst.effects.splice(0)) { const cell = inst.hooks[idx]; if (typeof cell.cleanup === 'function') { const c = cell.cleanup; cell.cleanup = undefined; c(); } if (typeof cell.run === 'function') { const fn = cell.run; cell.run = undefined; cell.cleanup = fn(); } }
    };
    inst.schedule = () => { if (!inst.alive || inst.scheduled) return; inst.scheduled = true; queueMicrotask(() => { inst.scheduled = false; if (inst.alive) render(); }); };
    render();
    const findAll = (pred) => { const out = []; walk(inst.tree, out); return out.filter(pred); };
    const button = (label) => findAll((n) => n.type === 'button' && textOf(n).trim() === label);
    const click = (label) => { const [btn] = button(label); assert.ok(btn, `找不到按钮: ${label}`); assert.ok(!btn.props.disabled, `按钮被禁用: ${label}`); btn.props.onClick(); };
    const clickRadio = (label) => { const [btn] = findAll((n) => n.type === 'button' && n.props.role === 'radio' && textOf(n).trim() === label); assert.ok(btn, `找不到选项: ${label}`); btn.props.onClick(); };
    const toggle = (label) => { const labelNode = findAll((n) => n.type === 'label' && textOf(n).includes(label))[0]; assert.ok(labelNode, `找不到开关: ${label}`); const nodes = []; walk(labelNode, nodes); const input = nodes.find((n) => n.type === 'input'); assert.ok(input && !input.props.disabled, `开关不可用: ${label}`); input.props.onChange({ target: { checked: !input.props.checked } }); };
    const unmount = () => { if (!inst.alive) return; inst.alive = false; for (const hook of inst.hooks) if (hook && typeof hook.cleanup === 'function') { const c = hook.cleanup; hook.cleanup = undefined; c(); } inst.tree = []; };
    return { findAll, textOf, textContent: () => textOf(inst.tree), button, click, clickRadio, toggle, unmount };
  };
  return { React: { createElement, useState, useEffect, useRef }, mountComponent };
}
// 构造浏览器沙箱：校验所有 fetch 均走宿主相对路径、携带同源凭据并追踪资源
function setupHarness({ hostname = '127.0.0.1', isTop = true, fetchImpl } = {}) {
  const styles = [];
  const head = { appendChild(node) { node.parentNode = head; styles.push(node); return node; }, removeChild(node) { const i = styles.indexOf(node); if (i >= 0) styles.splice(i, 1); node.parentNode = null; return node; } };
  const document = { head, createElement() { const node = { id: '', textContent: '', parentNode: null }; node.remove = () => node.parentNode?.removeChild(node); return node; }, getElementById: (id) => styles.find((s) => s.id === id) || null };
  const active = new Set(), bySignal = new WeakMap();
  class TrackingAbortController extends AbortController { constructor() { super(); active.add(this); bySignal.set(this.signal, this); } abort(reason) { active.delete(this); return super.abort(reason); } }
  const calls = [], bad = [];
  let impl = fetchImpl || defaultFetch;
  const fetch = async (url, init = {}) => {
    const method = String(init.method || 'GET').toUpperCase();
    const rec = { url, method, body: init.body ? JSON.parse(init.body) : undefined, credentials: init.credentials, contentType: init.headers?.['Content-Type'] };
    calls.push(rec);
    if (!url.startsWith('/__dshmobile/host/')) bad.push(`非宿主相对路径: ${url}`);
    if (init.credentials !== 'same-origin') bad.push(`缺少同源凭据: ${url}`);
    if (method === 'POST' && rec.contentType !== 'application/json') bad.push(`POST 未声明 JSON: ${url}`);
    const controller = init.signal ? bySignal.get(init.signal) : null;
    try { return await impl(url, init); } finally { if (controller) active.delete(controller); }
  };
  const runtime = createReactRuntime(), h = runtime.React.createElement;
  const primitives = {
    Button: (p) => h('button', { type: 'button', className: p.className || 'hb-btn', disabled: p.disabled, onClick: p.onClick }, p.children),
    Switch: (p) => h('label', { className: 'hb-switch' }, h('span', null, p.label), h('input', { type: 'checkbox', role: 'switch', checked: !!p.checked, disabled: p.disabled, onChange: (e) => p.onChange(Boolean(e.target.checked)) })),
    SegmentedControl: (p) => h('div', { className: 'hb-seg', role: 'radiogroup' }, (p.options || []).map((o) => h('button', { key: o.value, type: 'button', role: 'radio', 'aria-checked': p.value === o.value, disabled: p.disabled, onClick: () => p.onChange(o.value) }, o.label))),
    Tag: (p) => h('span', { className: p.className || 'hb-tag', 'data-tone': p.tone || 'outline' }, p.children)
  };
  let loaded = null;
  const window = { location: { hostname }, top: null, __ModuleLoader__: { load: (def) => { loaded = def; } } };
  window.top = isTop ? window : {};
  const activeSlots = new Set(), registrations = new Map(), effectCleanups = [];
  const ctx = {
    slots: {
      register(spec, component) { const rec = { spec, component }; activeSlots.add(rec); registrations.set(spec.name, rec); return () => { activeSlots.delete(rec); if (registrations.get(spec.name) === rec) registrations.delete(spec.name); }; },
      inject(name, factory) { const inner = factory(); return () => { if (typeof inner === 'function') inner(); else if (inner && typeof inner.dispose === 'function') inner.dispose(); }; }
    },
    effect(fn) { const cleanup = fn(); if (typeof cleanup === 'function') effectCleanups.push(cleanup); return () => {}; }
  };
  const loadClient = () => {
    vm.runInNewContext(CLIENT_SRC, { window, document, fetch, AbortController: TrackingAbortController, console }, { filename: 'client.js' });
    assert.ok(loaded && loaded.id === 'dshmobile-host-bridge', '应通过 __ModuleLoader__ 加载插件');
    return loaded.factory((id) => { if (id === 'react') return runtime.React; if (id === '@deepseek-ai/dsh-client-ui-primitives/client') return primitives; throw new Error(`未知模块: ${id}`); });
  };
  const waitFor = async (pred, label = '条件') => { for (let i = 0; i < 500; i += 1) { await tick(); if (pred()) return; } assert.fail(`等待超时: ${label}`); };
  return { ctx, calls, loadClient, mountComponent: runtime.mountComponent, registration: (name) => registrations.get(name), getStyleCount: () => styles.length, activeSlots: () => activeSlots.size, activeAborts: () => active.size, assertRequestsValid: () => assert.deepEqual(bad, [], `请求不合规: ${bad.join('; ')}`), setFetch: (fn) => { impl = fn; }, waitFor, disposeAll: () => { while (effectCleanups.length) effectCleanups.pop()(); } };
}
const idle = (view) => view.findAll((n) => n.type === 'button' && n.props.disabled).length === 0;
const act = async (h, view, run, expected, label) => { run(); await h.waitFor(() => h.calls.length === expected && idle(view), label); };

test('用例 1：空 apply 与元数据合法，非回环或非顶层窗口安全降级', () => {
  assert.equal(typeof indexModule.apply, 'function'); assert.equal(indexModule.apply(), undefined);
  assert.equal(PKG.name, 'dshmobile-host-bridge'); assert.equal(PKG.exports['.'], './index.js'); assert.equal(PKG.exports['./client'], './client.js'); assert.equal(PKG.dsh.client.platform, 'web');
  for (const opts of [{ hostname: 'example.com' }, { hostname: '127.0.0.1', isTop: false }]) {
    const h = setupHarness(opts), dispose = h.loadClient().apply(h.ctx);
    dispose?.();
    assert.equal(h.registration('settings.section'), undefined); assert.equal(h.registration('sidebar.right.tab.files.actions'), undefined);
    assert.equal(h.activeSlots(), 0); assert.equal(h.getStyleCount(), 0); assert.equal(h.calls.length, 0); h.assertRequestsValid();
  }
  const h = setupHarness(), dispose = h.loadClient().apply(h.ctx);
  assert.ok(h.registration('settings.section')); assert.ok(h.registration('sidebar.right.tab.files.actions')); assert.equal(h.getStyleCount(), 1);
  dispose(); h.disposeAll(); assert.equal(h.getStyleCount(), 0); assert.equal(h.activeSlots(), 0);
});

test('用例 2：设置页完整交互、白名单偏好保存与全部原生入口', async () => {
  const h = setupHarness(), dispose = h.loadClient().apply(h.ctx), reg = h.registration('settings.section');
  assert.equal(reg.spec.id, 'dshmobile-android-host'); assert.equal(reg.spec.order, 85); assert.equal(reg.spec.label(), '应用与手机');
  const view = h.mountComponent(reg.component);
  await h.waitFor(() => view.button('刷新状态').length === 1 && idle(view), '读取状态完成');
  assert.match(view.textContent(), /应用信息/);
  await act(h, view, () => view.clickRadio('深色'), 2, '保存主题');
  assert.deepEqual(h.calls.at(-1).body, { themeMode: 'dark' });
  for (const [label, key] of [['后台静默预热', 'eagerWarmup'], ['手机触控适配', 'webTouch'], ['终端语义着色', 'terminalHighlight']]) {
    const before = h.calls.length;
    await act(h, view, () => view.toggle(label), before + 1, `保存 ${key}`);
    assert.equal(h.calls.at(-1).url, '/__dshmobile/host/prefs'); assert.equal(h.calls.at(-1).method, 'POST'); assert.deepEqual(h.calls.at(-1).body, { [key]: true });
  }
  const prefCalls = h.calls.filter((c) => c.url.endsWith('/prefs'));
  assert.equal(prefCalls.length, 4);
  for (const call of prefCalls) { assert.equal(Object.keys(call.body).length, 1); assert.ok(PREF_KEYS.includes(Object.keys(call.body)[0])); }
  const beforeWs = h.calls.length;
  await act(h, view, () => view.click('刷新摘要'), beforeWs + 1, '刷新摘要');
  assert.equal(h.calls.at(-1).url, '/__dshmobile/host/workspace/summary'); assert.equal(h.calls.at(-1).method, 'GET'); assert.match(view.textContent(), /文件 3/);
  const beforeProbe = h.calls.length;
  await act(h, view, () => view.click('执行只读沙箱探测'), beforeProbe + 1, '沙箱探测');
  assert.equal(h.calls.at(-1).url, '/__dshmobile/host/sandbox-probe'); assert.equal(h.calls.at(-1).method, 'POST'); assert.deepEqual(h.calls.at(-1).body, {});
  assert.match(view.textContent(), /已完成只读探测/);
  h.setFetch(async (url, init) => url.endsWith('/sandbox-probe') ? okJson({ code: 'SANDBOX_UNAVAILABLE', bubblewrap: 'missing', landlock: 'unsupported' }) : defaultFetch(url, init));
  const beforeUnavailable = h.calls.length;
  await act(h, view, () => view.click('执行只读沙箱探测'), beforeUnavailable + 1, '沙箱不可用胶囊色调');
  const unavailableTag = view.findAll((n) => n.type === 'span' && view.textOf(n).trim() === 'SANDBOX_UNAVAILABLE')[0];
  assert.ok(unavailableTag, '应渲染 SANDBOX_UNAVAILABLE 胶囊');
  assert.equal(unavailableTag.props['data-tone'], 'danger', 'SANDBOX_UNAVAILABLE 不得误判为 success 绿色');
  h.setFetch(defaultFetch);
  for (const [label, target] of NATIVE_TARGETS) {
    const before = h.calls.length;
    await act(h, view, () => view.click(label), before + 1, `打开 ${target}`);
    assert.equal(h.calls.at(-1).url, '/__dshmobile/host/open-native'); assert.equal(h.calls.at(-1).method, 'POST'); assert.deepEqual(h.calls.at(-1).body, { target });
  }
  assert.equal(h.calls.length, 17); h.assertRequestsValid(); view.unmount(); dispose(); h.disposeAll();
});

test('用例 3：工作区动作按钮分别请求导入与原生命令接口', async () => {
  const h = setupHarness(), dispose = h.loadClient().apply(h.ctx), reg = h.registration('sidebar.right.tab.files.actions');
  assert.equal(reg.spec.id, 'dshmobile-workspace-android');
  const view = h.mountComponent(reg.component);
  for (const [label, url, body] of [['从手机导入', '/__dshmobile/host/workspace/import', {}], ['原生文件', '/__dshmobile/host/workspace/action', { action: 'open_native_files' }], ['Git Diff', '/__dshmobile/host/workspace/action', { action: 'open_native_diff' }]]) {
    const before = h.calls.length;
    await act(h, view, () => view.click(label), before + 1, label);
    assert.equal(h.calls.at(-1).url, url); assert.equal(h.calls.at(-1).method, 'POST'); assert.deepEqual(h.calls.at(-1).body, body);
  }
  h.assertRequestsValid(); view.unmount(); dispose(); h.disposeAll();
});

test('用例 4：设置页与工作区动作失败时隔离错误且不外抛', async () => {
  const h = setupHarness({ fetchImpl: async () => fail503('宿主服务不可用') });
  const dispose = h.loadClient().apply(h.ctx), settings = h.mountComponent(h.registration('settings.section').component);
  await h.waitFor(() => settings.button('重试').length === 1 && settings.textContent().includes('宿主服务不可用'), '展示 503 错误与重试');
  h.setFetch(async () => { throw new Error('网络不可用'); });
  settings.click('重试');
  await h.waitFor(() => settings.textContent().includes('网络不可用') && settings.button('重试').length === 1, '网络异常展示且可重试');
  assert.equal(h.calls.length, 2);
  h.setFetch(async () => fail503('原生动作失败'));
  const ws = h.mountComponent(h.registration('sidebar.right.tab.files.actions').component);
  await act(h, ws, () => ws.click('原生文件'), 3, '原生文件 503');
  assert.match(ws.textContent(), /原生动作失败/); assert.equal(ws.button('从手机导入').length, 1);
  h.setFetch(async () => { throw new Error('工作区离线'); });
  await act(h, ws, () => ws.click('Git Diff'), 4, 'Git Diff 网络异常');
  assert.match(ws.textContent(), /工作区离线/);
  h.assertRequestsValid(); settings.unmount(); ws.unmount(); dispose(); h.disposeAll();
});

test('用例 5：连续 20 轮挂载卸载（含挂起请求）后无样式、插槽与控制器泄漏', async () => {
  const h = setupHarness({ fetchImpl: (url, init) => new Promise((resolve, reject) => { if (!url.endsWith('/state')) return resolve(okJson({})); const fail = () => { const err = new Error('已中止'); err.name = 'AbortError'; reject(err); }; if (init.signal?.aborted) return fail(); init.signal?.addEventListener('abort', fail); }) });
  const plugin = h.loadClient();
  for (let round = 0; round < 20; round += 1) {
    const dispose = plugin.apply(h.ctx), view = h.mountComponent(h.registration('settings.section').component);
    assert.equal(h.activeSlots(), 2); assert.equal(h.getStyleCount(), 1);
    await tick();
    assert.equal(h.activeAborts(), 1, `第 ${round + 1} 轮应挂起 1 个控制器`);
    view.unmount(); dispose(); h.disposeAll(); await tick();
    assert.equal(h.getStyleCount(), 0, `第 ${round + 1} 轮样式泄漏`);
    assert.equal(h.activeSlots(), 0, `第 ${round + 1} 轮插槽泄漏`);
    assert.equal(h.activeAborts(), 0, `第 ${round + 1} 轮控制器泄漏`);
  }
  h.assertRequestsValid();
});

test('用例 6：手势返回按优先级逐层关闭设置弹窗、右侧边栏与左侧边栏，卸载零监听泄漏', async () => {
  const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));
  const observers = new Set();
  const listeners = new Set();
  const stack = [{ state: null, url: '/' }];
  let idx = 0;
  let dialogOpen = false, rightOpen = false, sidebarOpen = false;
  const closedOrder = [];
  const makeNode = (onEsc, onClick) => ({
    hidden: false, isConnected: true,
    hasAttribute: () => false, getAttribute: () => null, closest: () => null, contains: () => false,
    dispatchEvent(evt) { if (evt.key === 'Escape' && onEsc) onEsc(); return true; },
    click() { if (onClick) onClick(); }
  });
  const dialogNode = makeNode(() => { dialogOpen = false; closedOrder.push('dialog'); });
  const rightCloseBtn = makeNode(null, () => { rightOpen = false; closedOrder.push('rightbar'); });
  const sidebarCloseBtn = makeNode(null, () => { sidebarOpen = false; closedOrder.push('sidebar'); });
  const sidebarNode = makeNode(() => { sidebarOpen = false; closedOrder.push('sidebar'); });
  const document = {
    head: { appendChild(n) { n.parentNode = this; return n; }, removeChild(n) { n.parentNode = null; return n; } },
    body: {}, activeElement: null,
    createElement() { const n = { id: '', textContent: '', parentNode: null }; n.remove = () => n.parentNode?.removeChild(n); return n; },
    getElementById: () => null,
    dispatchEvent() { return true; },
    querySelectorAll(sel) {
      if (sel.includes('[role="dialog"]')) return dialogOpen ? [dialogNode] : [];
      if (sel.includes('收起右侧边栏')) return rightOpen ? [rightCloseBtn] : [];
      if (sel.includes('收起侧边栏')) return sidebarOpen ? [sidebarCloseBtn] : [];
      if (sel.includes('data-shortcut-modal="sidebar"')) return sidebarOpen ? [sidebarNode] : [];
      return [];
    },
    querySelector: () => null
  };
  let loaded = null;
  const firePop = () => { for (const fn of [...listeners]) fn({ type: 'popstate', state: stack[idx].state }); };
  const history = {
    get state() { return stack[idx].state; },
    pushState(state, _title, url) { stack.splice(idx + 1); stack.push({ state, url }); idx = stack.length - 1; },
    back() { if (idx > 0) { idx -= 1; firePop(); } },
    go(delta) { const next = idx + delta; if (next >= 0 && next < stack.length && next !== idx) { idx = next; firePop(); } }
  };
  class FakeMutationObserver {
    constructor(cb) { this.cb = cb; }
    observe() { observers.add(this); }
    disconnect() { observers.delete(this); }
    trigger() { this.cb(); }
  }
  const window = {
    location: { hostname: '127.0.0.1', pathname: '/', search: '', hash: '' }, top: null, history,
    MutationObserver: FakeMutationObserver,
    addEventListener(type, fn) { if (type === 'popstate') listeners.add(fn); },
    removeEventListener(type, fn) { if (type === 'popstate') listeners.delete(fn); },
    __ModuleLoader__: { load: (def) => { loaded = def; } }
  };
  window.top = window;
  vm.runInNewContext(CLIENT_SRC, { window, document, fetch: async () => okJson({}), AbortController, console, setTimeout, clearTimeout }, { filename: 'client.js' });
  const runtime = createReactRuntime();
  const plugin = loaded.factory((id) => (id === 'react' ? runtime.React : null));
  const ctx = { slots: { register: () => () => {}, inject: (_n, f) => f() }, effect: () => () => {} };

  const dispose = plugin.apply(ctx);
  assert.equal(observers.size, 1); assert.equal(listeners.size, 1); assert.equal(idx, 0);

  // 逐层打开 3 层：左侧栏 → 右侧栏 → 设置弹窗 → 自动按深度压入 3 条同源哨兵
  sidebarOpen = true;
  for (const obs of observers) obs.trigger();
  await sleep(40);
  assert.equal(idx, 1, '打开左侧栏后应压入 1 条同源历史哨兵');
  rightOpen = true;
  for (const obs of observers) obs.trigger();
  await sleep(40);
  assert.equal(idx, 2, '叠加右侧栏后应压入第 2 条哨兵');
  dialogOpen = true;
  for (const obs of observers) obs.trigger();
  await sleep(40);
  assert.equal(idx, 3, '叠加设置弹窗后应压入第 3 条哨兵');

  // 连续 3 次侧滑返回：按优先级逐层关闭设置弹窗 → 右侧边栏 → 左侧边栏，最后回到根历史 idx=0
  history.back();
  assert.deepEqual(closedOrder, ['dialog']);
  assert.equal(idx, 2);
  history.back();
  assert.deepEqual(closedOrder, ['dialog', 'rightbar']);
  assert.equal(idx, 1);
  history.back();
  assert.deepEqual(closedOrder, ['dialog', 'rightbar', 'sidebar']);
  await sleep(90);
  assert.equal(idx, 0, '所有浮层关闭后应回到根历史 idx=0，下一次返回交由 C# 双击防误触');

  // 再次打开弹窗但用户手动点关闭：自动弹掉空哨兵
  dialogOpen = true;
  for (const obs of observers) obs.trigger();
  await sleep(40);
  assert.equal(idx, 1);
  dialogOpen = false;
  for (const obs of observers) obs.trigger();
  await sleep(40);
  assert.equal(idx, 0, '手动关闭浮层后应自动清理空哨兵');

  dispose();
  assert.equal(observers.size, 0, '卸载后 MutationObserver 必须归零');
  assert.equal(listeners.size, 0, '卸载后 popstate 监听必须归零');
});
