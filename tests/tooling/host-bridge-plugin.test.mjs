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
const GENERAL_TARGETS = [['重新加载对话页', 'reload_chat'], ['应急终端', 'terminal']];
const tick = () => new Promise((resolve) => setImmediate(resolve));
const okJson = (data) => ({ ok: true, status: 200, statusText: 'OK', json: async () => ({ code: 'HOST_BRIDGE_OK', data }) });
const fail503 = (message) => ({ ok: false, status: 503, statusText: 'Service Unavailable', json: async () => ({ code: 'HOST_BRIDGE_UNAVAILABLE', message }) });
// 默认宿主响应：覆盖插件读取的全部接口
function defaultFetch(url, init) {
  const body = init.body ? JSON.parse(init.body) : {};
  const runtimeInfo = () => okJson({ appVersion: '1.2.3', dshState: 'ready', dshVersion: '0.3.0-rc.3', runtimeVersion: '2026.01', channel: body.channel || 'stable', autoCheckUpdates: body.autoCheckUpdates ?? true, hostOwnsProcesses: true, isBusy: false, hasUpdate: true, updateTarget: 'layers', updateSummary: 'DSH 0.3.1', runtimeInstalled: true, linkShimOk: true, freeBytes: 536870912 });
  const networkState = () => {
    const github = [{ id: 'gh-official', name: 'GitHub 官方', kind: 'github', mode: 'direct', baseUrl: 'https://github.com', official: true, builtIn: true, enabled: true, pinned: false, latencyMs: 80, reachable: true }];
    const npm = [{ id: 'npm-custom', name: '自定义 npm', kind: 'npm', mode: 'mirror_base', baseUrl: 'https://registry.npmmirror.com', official: false, builtIn: false, enabled: true, pinned: false, latencyMs: 25, reachable: true }];
    return okJson({ autoProbe: body.autoProbe ?? true, probing: false, proxy: { enabled: body.proxyEnabled ?? false, url: body.proxyUrl !== undefined ? body.proxyUrl : 'http://127.0.0.1:7890' }, lastProbeUtc: '2026-12-23T00:00:00Z', userNpmrcPresent: false, githubWinner: github[0], npmWinner: npm[0], github, npm });
  };
  const automationState = () => okJson({ relayPhase: 'running', relayRunning: body.relayEnabled ?? true, channelRunning: true, uiToolsRegistered: true, hostUiToolsLoaded: true, accessibilityState: 'enabled', overlayGranted: true, overlayReadyByA11y: true, shizukuState: 'granted', shizukuVersion: 13, shizukuUid: 2000, localNetworkState: 'granted', surfacePreference: body.surfacePreference || 'foreground', allowedCapabilities: ['ui_snapshot', 'ui_action'] });
  const remoteState = () => okJson({ publicKeyLine: 'ecdsa-sha2-nistp256 AAAA-demo', keyFingerprint: 'SHA256:demo', hardwareBacked: true, selfTestVerified: true, hosts: [{ id: 'host-1', label: '家里服务器', host: '192.168.1.10', port: 22, user: 'demo', dshPort: 3091, hasPinnedFingerprint: true, pinnedFingerprintPreview: 'SHA256:abc...' }], connection: { state: 'READY', code: 'OK', label: '家里服务器', localPort: 13091, dshPort: 3091, hasLaunchToken: true } });
  if (url.endsWith('/runtime/info') || url.endsWith('/runtime/channel') || url.endsWith('/runtime/check-update') || url.endsWith('/runtime/restart') || url.endsWith('/runtime/stop')) return runtimeInfo();
  if (url.endsWith('/runtime/logs')) return okJson({ lines: ['[runtime] ok'], truncated: false });
  if (url.endsWith('/network/state') || url.endsWith('/network/probe') || url.endsWith('/network/config') || url.endsWith('/network/sources/upsert') || url.endsWith('/network/sources/delete')) return networkState();
  if (url.endsWith('/automation/state') || url.endsWith('/automation/policy') || url.endsWith('/automation/request-permission')) return automationState();
  if (url.endsWith('/remote/state') || url.endsWith('/remote/hosts/upsert') || url.endsWith('/remote/hosts/delete') || url.endsWith('/remote/connect') || url.endsWith('/remote/disconnect')) return remoteState();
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
    const setInput = (placeholderOrMatch, value) => {
      const inputs = findAll((n) => n.type === 'input' && n.props.type === 'text');
      let input = null;
      if (typeof placeholderOrMatch === 'function') input = inputs.find(placeholderOrMatch) || null;
      else {
        const needle = String(placeholderOrMatch);
        input = inputs.find((n) => typeof n.props.placeholder === 'string' && (n.props.placeholder === needle || n.props.placeholder.includes(needle))) || null;
        if (!input) {
          for (const labelNode of findAll((n) => n.type === 'label' && textOf(n).includes(needle))) {
            const nodes = []; walk(labelNode, nodes);
            input = nodes.find((n) => n.type === 'input' && n.props.type === 'text') || null;
            if (input) break;
          }
        }
      }
      assert.ok(input, `找不到输入框: ${placeholderOrMatch}`);
      assert.ok(!input.props.disabled, `输入框被禁用: ${placeholderOrMatch}`);
      input.props.onChange({ target: { value } });
    };
    const clickMatching = (pred) => {
      const [btn] = findAll((n) => n.type === 'button' && pred(n));
      assert.ok(btn, '找不到匹配按钮');
      assert.ok(!btn.props.disabled, `按钮被禁用: ${textOf(btn).trim()}`);
      btn.props.onClick();
    };
    const unmount = () => { if (!inst.alive) return; inst.alive = false; for (const hook of inst.hooks) if (hook && typeof hook.cleanup === 'function') { const c = hook.cleanup; hook.cleanup = undefined; c(); } inst.tree = []; };
    return { findAll, textOf, textContent: () => textOf(inst.tree), button, click, clickRadio, toggle, setInput, clickMatching, unmount };
  };
  return { React: { createElement, useState, useEffect, useRef }, mountComponent };
}
// 构造浏览器沙箱：校验所有 fetch 均走宿主相对路径、携带同源凭据并追踪资源
function setupHarness({ hostname = '127.0.0.1', isTop = true, fetchImpl } = {}) {
  const styles = [];
  const copied = [];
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
    vm.runInNewContext(CLIENT_SRC, { window, document, fetch, AbortController: TrackingAbortController, console, navigator: { clipboard: { writeText: async (txt) => { copied.push(txt); } } } }, { filename: 'client.js' });
    assert.ok(loaded && loaded.id === 'dshmobile-host-bridge', '应通过 __ModuleLoader__ 加载插件');
    return loaded.factory((id) => { if (id === 'react') return runtime.React; if (id === '@deepseek-ai/dsh-client-ui-primitives/client') return primitives; throw new Error(`未知模块: ${id}`); });
  };
  const waitFor = async (pred, label = '条件') => { for (let i = 0; i < 500; i += 1) { await tick(); if (pred()) return; } assert.fail(`等待超时: ${label}`); };
  return { ctx, calls, loadClient, mountComponent: runtime.mountComponent, registration: (name) => registrations.get(name), getStyleCount: () => styles.length, activeSlots: () => activeSlots.size, activeAborts: () => active.size, assertRequestsValid: () => assert.deepEqual(bad, [], `请求不合规: ${bad.join('; ')}`), setFetch: (fn) => { impl = fn; }, waitFor, copiedText: () => copied, disposeAll: () => { while (effectCleanups.length) effectCleanups.pop()(); } };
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
  assert.ok(h.registration('settings.section')); assert.ok(h.registration('sidebar.right.tab.files.actions')); assert.equal(h.getStyleCount(), 2);
  dispose(); h.disposeAll(); assert.equal(h.getStyleCount(), 0); assert.equal(h.activeSlots(), 0);
});

test('用例 2：设置页通用分组交互、白名单偏好保存与运行与更新分组探测', async () => {
  const h = setupHarness(), dispose = h.loadClient().apply(h.ctx), reg = h.registration('settings.section');
  assert.equal(reg.spec.id, 'dshmobile-android-host'); assert.equal(reg.spec.order, 85); assert.equal(reg.spec.label(), '应用与手机');
  const view = h.mountComponent(reg.component);
  await h.waitFor(() => view.button('刷新状态').length === 1 && idle(view), '读取状态完成');
  assert.match(view.textContent(), /应用信息/);
  await act(h, view, () => view.clickRadio('深色'), 3, '保存主题');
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
  for (const [label, target] of GENERAL_TARGETS) {
    const before = h.calls.length;
    await act(h, view, () => view.click(label), before + 1, `打开 ${target}`);
    assert.equal(h.calls.at(-1).url, '/__dshmobile/host/open-native'); assert.equal(h.calls.at(-1).method, 'POST'); assert.deepEqual(h.calls.at(-1).body, { target });
  }
  const beforeRuntime = h.calls.length;
  await act(h, view, () => view.click('运行与更新'), beforeRuntime + 1, '加载运行信息');
  assert.equal(h.calls.at(-1).url, '/__dshmobile/host/runtime/info'); assert.equal(h.calls.at(-1).method, 'GET');
  assert.match(view.textContent(), /运行与更新/); assert.match(view.textContent(), /0\.3\.0-rc\.3/); assert.match(view.textContent(), /512 MB/);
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
  assert.equal(h.calls.length, 12); h.assertRequestsValid(); view.unmount(); dispose(); h.disposeAll();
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
  assert.equal(h.calls.length, 3);
  h.setFetch(async () => fail503('原生动作失败'));
  const ws = h.mountComponent(h.registration('sidebar.right.tab.files.actions').component);
  await act(h, ws, () => ws.click('原生文件'), 4, '原生文件 503');
  assert.match(ws.textContent(), /原生动作失败/); assert.equal(ws.button('从手机导入').length, 1);
  h.setFetch(async () => { throw new Error('工作区离线'); });
  await act(h, ws, () => ws.click('Git Diff'), 5, 'Git Diff 网络异常');
  assert.match(ws.textContent(), /工作区离线/);
  h.assertRequestsValid(); settings.unmount(); ws.unmount(); dispose(); h.disposeAll();
});

test('用例 5：连续 20 轮挂载卸载（含挂起请求）后无样式、插槽与控制器泄漏', async () => {
  const h = setupHarness({ fetchImpl: (url, init) => new Promise((resolve, reject) => { if (!url.endsWith('/state')) return resolve(okJson({})); const fail = () => { const err = new Error('已中止'); err.name = 'AbortError'; reject(err); }; if (init.signal?.aborted) return fail(); init.signal?.addEventListener('abort', fail); }) });
  const plugin = h.loadClient();
  for (let round = 0; round < 20; round += 1) {
    const dispose = plugin.apply(h.ctx), view = h.mountComponent(h.registration('settings.section').component);
    assert.equal(h.activeSlots(), 2); assert.equal(h.getStyleCount(), 2);
    await tick();
    assert.equal(h.activeAborts(), 2, `第 ${round + 1} 轮应挂起 2 个控制器`);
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

test('检查失败时撤下旧更新，重新进入分组时按当前层刷新，不复用省略的字段', async () => {
  const h = setupHarness(), dispose = h.loadClient().apply(h.ctx);
  const view = h.mountComponent(h.registration('settings.section').component);
  await h.waitFor(() => view.button('刷新状态').length === 1 && idle(view), '读取状态完成');
  const click = (label) => act(h, view, () => view.click(label), h.calls.length + 1, label);
  await click('运行与更新');
  assert.equal(view.button('安装更新').length, 1);
  assert.match(view.textContent(), /DSH 0\.3\.1/);

  h.setFetch(async () => fail503('MANIFEST_FETCH_FAILED'));
  await click('检查更新');
  assert.match(view.textContent(), /MANIFEST_FETCH_FAILED/);
  assert.doesNotMatch(view.textContent(), /DSH 0\.3\.1|发现可用更新|已是最新版本/);
  assert.equal(view.button('安装更新').length, 0);
  assert.match(view.textContent(), /0\.3\.0-rc\.3/);

  h.setFetch(defaultFetch);
  await click('检查更新');
  assert.equal(view.button('安装更新').length, 1);
  view.click('通用');
  await tick();
  h.setFetch(async () => okJson({
    channel: 'stable', dshVersion: '0.4.0-rc.1', runtimeVersion: '0.2.5', hasUpdate: false
  }));
  await click('运行与更新');
  assert.equal(h.calls.at(-1).url, '/__dshmobile/host/runtime/info');
  assert.match(view.textContent(), /0\.4\.0-rc\.1/);
  assert.doesNotMatch(view.textContent(), /DSH 0\.3\.1|发现可用更新/);
  assert.equal(view.button('安装更新').length, 0);
  view.unmount();
  dispose();
});

test('宿主拒绝过期安装计划后不再提供旧按钮', async () => {
  const h = setupHarness(), dispose = h.loadClient().apply(h.ctx);
  const view = h.mountComponent(h.registration('settings.section').component);
  await h.waitFor(() => view.button('刷新状态').length === 1 && idle(view), '读取状态完成');
  await act(h, view, () => view.click('运行与更新'), 3, '运行信息');
  h.setFetch(async () => fail503('请重新检查'));
  await act(h, view, () => view.click('安装更新'), 4, '安装已拒绝');
  assert.match(view.textContent(), /请重新检查/);
  assert.equal(view.button('安装更新').length, 0);
  assert.doesNotMatch(view.textContent(), /DSH 0\.3\.1|发现可用更新/);
  view.unmount();
  dispose();
});

test('用例 7：运行与更新分组完整交互、二次确认停机与脱敏日志', async () => {
  const h = setupHarness(), dispose = h.loadClient().apply(h.ctx), reg = h.registration('settings.section');
  const view = h.mountComponent(reg.component);
  await h.waitFor(() => view.button('刷新状态').length === 1 && idle(view), '读取状态完成');
  await act(h, view, () => view.click('运行与更新'), 3, '加载运行信息');
  assert.equal(h.calls.at(-1).url, '/__dshmobile/host/runtime/info'); assert.equal(h.calls.at(-1).method, 'GET');
  const beforeChannel = h.calls.length;
  await act(h, view, () => view.clickRadio('预览'), beforeChannel + 1, '切换更新通道');
  assert.equal(h.calls.at(-1).url, '/__dshmobile/host/runtime/channel'); assert.equal(h.calls.at(-1).method, 'POST'); assert.deepEqual(h.calls.at(-1).body, { channel: 'preview' });
  const beforeAutoCheck = h.calls.length;
  await act(h, view, () => view.toggle('自动检查更新'), beforeAutoCheck + 1, '切换自动检查更新');
  assert.equal(h.calls.at(-1).url, '/__dshmobile/host/runtime/channel'); assert.equal(h.calls.at(-1).method, 'POST'); assert.deepEqual(h.calls.at(-1).body, { autoCheckUpdates: false });
  const beforeCheck = h.calls.length;
  await act(h, view, () => view.click('检查更新'), beforeCheck + 1, '检查更新');
  assert.equal(h.calls.at(-1).url, '/__dshmobile/host/runtime/check-update'); assert.equal(h.calls.at(-1).method, 'POST'); assert.deepEqual(h.calls.at(-1).body, {});
  assert.match(view.textContent(), /发现可用更新/);
  const beforeApply = h.calls.length;
  await act(h, view, () => view.click('安装更新'), beforeApply + 1, '安装更新');
  assert.equal(h.calls.at(-1).url, '/__dshmobile/host/runtime/apply-update'); assert.equal(h.calls.at(-1).method, 'POST'); assert.deepEqual(h.calls.at(-1).body, { kind: 'layers' });
  const beforeRestart = h.calls.length;
  await act(h, view, () => view.click('重启 DSH'), beforeRestart + 1, '重启 DSH');
  assert.equal(h.calls.at(-1).url, '/__dshmobile/host/runtime/restart'); assert.equal(h.calls.at(-1).method, 'POST'); assert.deepEqual(h.calls.at(-1).body, {});
  const beforeStop = h.calls.length;
  view.click('停止 DSH');
  await h.waitFor(() => view.button('确认停止 DSH').length === 1 && view.button('取消').length === 1, '展开停止二次确认');
  assert.equal(h.calls.length, beforeStop, '首次点击停止 DSH 不得立即发送请求');
  const beforeCancel = h.calls.length;
  view.click('取消');
  await h.waitFor(() => view.button('确认停止 DSH').length === 0 && view.button('停止 DSH').length === 1, '取消停止');
  assert.equal(h.calls.length, beforeCancel, '取消停止不得发送请求');
  view.click('停止 DSH');
  await h.waitFor(() => view.button('确认停止 DSH').length === 1, '再次展开停止二次确认');
  const beforeConfirmStop = h.calls.length;
  await act(h, view, () => view.click('确认停止 DSH'), beforeConfirmStop + 1, '确认停止 DSH');
  assert.equal(h.calls.at(-1).url, '/__dshmobile/host/runtime/stop'); assert.equal(h.calls.at(-1).method, 'POST'); assert.deepEqual(h.calls.at(-1).body, {});
  const beforeLogs = h.calls.length;
  await act(h, view, () => view.click('展开运行日志'), beforeLogs + 1, '读取脱敏日志');
  assert.equal(h.calls.at(-1).url, '/__dshmobile/host/runtime/logs'); assert.equal(h.calls.at(-1).method, 'GET');
  assert.match(view.textContent(), /\[runtime\] ok/);
  view.click('收起运行日志');
  await h.waitFor(() => view.button('展开运行日志').length === 1 && !view.textContent().includes('[runtime] ok'), '收起日志');
  assert.equal(h.calls.length, beforeLogs + 1, '收起日志不得再次请求');
  assert.equal(h.calls.length, 10);
  h.assertRequestsValid(); view.unmount(); dispose(); h.disposeAll();
  assert.equal(h.getStyleCount(), 0); assert.equal(h.activeSlots(), 0); assert.equal(h.activeAborts(), 0);
});

test('用例 8：网络与镜像分组测速、固定、启停、自定义源校验提交、删除与代理保存清空', async () => {
  const h = setupHarness(), dispose = h.loadClient().apply(h.ctx), reg = h.registration('settings.section');
  const view = h.mountComponent(reg.component);
  await h.waitFor(() => view.button('刷新状态').length === 1 && idle(view), '读取状态完成');
  await act(h, view, () => view.click('网络与镜像'), 3, '加载网络状态');
  assert.equal(h.calls.at(-1).url, '/__dshmobile/host/network/state'); assert.equal(h.calls.at(-1).method, 'GET');
  const beforeAutoProbe = h.calls.length;
  await act(h, view, () => view.toggle('启动时自动测速择优'), beforeAutoProbe + 1, '切换自动测速');
  assert.equal(h.calls.at(-1).url, '/__dshmobile/host/network/config'); assert.equal(h.calls.at(-1).method, 'POST'); assert.deepEqual(h.calls.at(-1).body, { autoProbe: false });
  const beforeProbe = h.calls.length;
  await act(h, view, () => view.click('立即测速'), beforeProbe + 1, '立即测速');
  assert.equal(h.calls.at(-1).url, '/__dshmobile/host/network/probe'); assert.equal(h.calls.at(-1).method, 'POST'); assert.deepEqual(h.calls.at(-1).body, {});
  assert.equal(view.button('停用').length, 1, '仅非官方源渲染停用按钮');
  assert.equal(view.button('删除').length, 1, '仅非官方源渲染删除按钮');
  assert.equal(view.button('置顶').length, 2, '两个未固定源各渲染一个置顶按钮');
  const beforeEndpointToggle = h.calls.length;
  await act(h, view, () => view.click('停用'), beforeEndpointToggle + 1, '停用自定义 npm 源');
  assert.equal(h.calls.at(-1).url, '/__dshmobile/host/network/config'); assert.equal(h.calls.at(-1).method, 'POST'); assert.deepEqual(h.calls.at(-1).body, { endpointId: 'npm-custom', endpointEnabled: false });
  const beforePin = h.calls.length;
  await act(h, view, () => view.click('置顶'), beforePin + 1, '固定 GitHub 官方源');
  assert.equal(h.calls.at(-1).url, '/__dshmobile/host/network/config'); assert.equal(h.calls.at(-1).method, 'POST'); assert.deepEqual(h.calls.at(-1).body, { pinnedKind: 'github', pinnedId: 'gh-official' });
  const beforeDelete = h.calls.length;
  await act(h, view, () => view.click('删除'), beforeDelete + 1, '删除自定义 npm 源');
  assert.equal(h.calls.at(-1).url, '/__dshmobile/host/network/sources/delete'); assert.equal(h.calls.at(-1).method, 'POST'); assert.deepEqual(h.calls.at(-1).body, { id: 'npm-custom' });
  view.click('添加自定义源');
  await h.waitFor(() => view.button('保存').length === 1, '展开自定义源表单');
  view.clickRadio('npm');
  view.clickRadio('镜像');
  view.setInput('名称', '本地源');
  view.setInput('URL', 'ftp://bad');
  await h.waitFor(() => {
    const values = view.findAll((n) => n.type === 'input' && n.props.type === 'text').map((n) => n.props.value);
    return values.includes('本地源') && values.includes('ftp://bad');
  }, '填写自定义源表单');
  const beforeInvalidSubmit = h.calls.length;
  view.click('保存');
  await h.waitFor(() => view.textContent().includes('源地址必须以 http:// 或 https:// 开头'), '展示自定义源本地校验错误');
  assert.equal(h.calls.length, beforeInvalidSubmit, '本地校验失败不得发送请求');
  view.setInput('URL', 'https://mirrors.example.com/npm/');
  await h.waitFor(() => view.findAll((n) => n.type === 'input' && n.props.type === 'text' && n.props.value === 'https://mirrors.example.com/npm/').length === 1, '写入合法源地址');
  const beforeUpsert = h.calls.length;
  await act(h, view, () => view.click('保存'), beforeUpsert + 1, '提交自定义源');
  assert.equal(h.calls.at(-1).url, '/__dshmobile/host/network/sources/upsert'); assert.equal(h.calls.at(-1).method, 'POST');
  assert.deepEqual(h.calls.at(-1).body, { name: '本地源', kind: 'npm', mode: 'mirror_base', baseUrl: 'https://mirrors.example.com/npm/', requiresAuthentication: false, enabled: true });
  const beforeProxyToggle = h.calls.length;
  await act(h, view, () => view.toggle('启用 HTTP 代理'), beforeProxyToggle + 1, '启用 HTTP 代理');
  assert.equal(h.calls.at(-1).url, '/__dshmobile/host/network/config'); assert.equal(h.calls.at(-1).method, 'POST'); assert.deepEqual(h.calls.at(-1).body, { proxyEnabled: true, proxyUrl: 'http://127.0.0.1:7890' });
  view.setInput('127.0.0.1:7890', 'http://127.0.0.1:8888');
  await h.waitFor(() => view.findAll((n) => n.type === 'input' && n.props.type === 'text' && n.props.value === 'http://127.0.0.1:8888').length === 1, '写入代理地址');
  const beforeProxySave = h.calls.length;
  await act(h, view, () => view.click('保存代理'), beforeProxySave + 1, '保存代理');
  assert.equal(h.calls.at(-1).url, '/__dshmobile/host/network/config'); assert.equal(h.calls.at(-1).method, 'POST'); assert.deepEqual(h.calls.at(-1).body, { proxyEnabled: true, proxyUrl: 'http://127.0.0.1:8888' });
  const beforeProxyDisable = h.calls.length;
  await act(h, view, () => view.toggle('启用 HTTP 代理'), beforeProxyDisable + 1, '关闭 HTTP 代理');
  assert.equal(h.calls.at(-1).url, '/__dshmobile/host/network/config'); assert.equal(h.calls.at(-1).method, 'POST'); assert.deepEqual(h.calls.at(-1).body, { proxyEnabled: false, proxyUrl: null });
  assert.equal(h.calls.length, 12);
  h.assertRequestsValid(); view.unmount(); dispose(); h.disposeAll();
  assert.equal(h.getStyleCount(), 0); assert.equal(h.activeSlots(), 0); assert.equal(h.activeAborts(), 0);
});

test('用例 9：权限与自动化分组状态展示、策略切换与五项权限跳转', async () => {
  const h = setupHarness(), dispose = h.loadClient().apply(h.ctx), reg = h.registration('settings.section');
  const view = h.mountComponent(reg.component);
  await h.waitFor(() => view.button('刷新状态').length === 1 && idle(view), '读取状态完成');
  await act(h, view, () => view.click('权限与自动化'), 3, '加载自动化状态');
  assert.equal(h.calls.at(-1).url, '/__dshmobile/host/automation/state'); assert.equal(h.calls.at(-1).method, 'GET');
  const content = view.textContent();
  assert.match(content, /running/);
  assert.match(content, /ui_snapshot/);
  assert.match(content, /手机自动化高危写操作始终由 Android 原生审批窗逐次确认/);
  const beforeRelay = h.calls.length;
  await act(h, view, () => view.toggle('启用手机操控中继'), beforeRelay + 1, '关闭自动化 Relay');
  assert.equal(h.calls.at(-1).url, '/__dshmobile/host/automation/policy'); assert.equal(h.calls.at(-1).method, 'POST'); assert.deepEqual(h.calls.at(-1).body, { relayEnabled: false });
  const beforePolicy = h.calls.length;
  await act(h, view, () => view.clickRadio('优先后台'), beforePolicy + 1, '切换审批弹窗策略');
  assert.equal(h.calls.at(-1).url, '/__dshmobile/host/automation/policy'); assert.equal(h.calls.at(-1).method, 'POST'); assert.deepEqual(h.calls.at(-1).body, { surfacePreference: 'background_preferred' });
  const permissions = ['accessibility', 'overlay', 'shizuku', 'notifications', 'local_network'];
  for (let i = 0; i < permissions.length; i += 1) {
    const buttons = view.button('去授权');
    assert.equal(buttons.length, 5, '五项权限各有一个去授权按钮');
    const before = h.calls.length;
    await act(h, view, () => buttons[i].props.onClick(), before + 1, `请求权限 ${permissions[i]}`);
    assert.equal(h.calls.at(-1).url, '/__dshmobile/host/automation/request-permission');
    assert.equal(h.calls.at(-1).method, 'POST');
    assert.deepEqual(h.calls.at(-1).body, { permission: permissions[i] });
  }
  assert.equal(h.calls.length, 10);
  h.assertRequestsValid(); view.unmount(); dispose(); h.disposeAll();
  assert.equal(h.getStyleCount(), 0); assert.equal(h.activeSlots(), 0); assert.equal(h.activeAborts(), 0);
});

test('用例 10：远程 SSH 分组公钥复制、主机增删连断与端口表单校验', async () => {
  const h = setupHarness(), dispose = h.loadClient().apply(h.ctx), reg = h.registration('settings.section');
  const view = h.mountComponent(reg.component);
  await h.waitFor(() => view.button('刷新状态').length === 1 && idle(view), '读取状态完成');
  await act(h, view, () => view.click('远程 SSH'), 3, '加载远程 SSH 状态');
  assert.equal(h.calls.at(-1).url, '/__dshmobile/host/remote/state'); assert.equal(h.calls.at(-1).method, 'GET');
  const assertNoPrivateKey = (value, label) => {
    assert.ok(!String(value).includes('privateKey'), `${label} 不得包含 privateKey`);
    assert.ok(!String(value).includes('PRIVATE KEY'), `${label} 不得包含 PRIVATE KEY`);
  };
  const pageText = view.textContent();
  assert.ok(pageText.includes('ecdsa-sha2-nistp256 AAAA-demo'), '应渲染 SSH 公钥');
  assertNoPrivateKey(pageText, '页面文本');
  view.click('复制公钥');
  await h.waitFor(() => h.copiedText().includes('ecdsa-sha2-nistp256 AAAA-demo') && view.textContent().includes('公钥已复制'), '复制 SSH 公钥');
  assert.deepEqual(h.copiedText(), ['ecdsa-sha2-nistp256 AAAA-demo']);
  view.click('新增远程主机');
  await h.waitFor(() => view.button('保存主机').length === 1, '展开新增远程主机表单');
  view.setInput('名称（可选）', '新节点');
  view.setInput('主机地址', 'ssh.example.com');
  view.setInput('SSH 端口', '70000');
  view.setInput('用户名', 'ops');
  await h.waitFor(() => {
    const values = view.findAll((n) => n.type === 'input' && n.props.type === 'text').map((n) => n.props.value);
    return values.includes('新节点') && values.includes('ssh.example.com') && values.includes('70000') && values.includes('ops');
  }, '填写远程主机表单');
  const beforeBadSubmit = h.calls.length;
  view.click('保存主机');
  await h.waitFor(() => view.textContent().includes('SSH 端口必须是 1 到 65535 的整数'), '展示 SSH 端口范围本地校验错误');
  assert.equal(h.calls.length, beforeBadSubmit, '本地校验失败不得发送请求');
  view.setInput('SSH 端口', '2222');
  view.setInput('DSH 端口', '3092');
  await h.waitFor(() => {
    const values = view.findAll((n) => n.type === 'input' && n.props.type === 'text').map((n) => n.props.value);
    return values.includes('2222') && values.includes('3092');
  }, '填写合法远程主机表单');
  const beforeUpsert = h.calls.length;
  await act(h, view, () => view.click('保存主机'), beforeUpsert + 1, '保存远程主机');
  assert.equal(h.calls.at(-1).url, '/__dshmobile/host/remote/hosts/upsert'); assert.equal(h.calls.at(-1).method, 'POST');
  assert.deepEqual(h.calls.at(-1).body, { label: '新节点', host: 'ssh.example.com', port: 2222, user: 'ops', dshPort: 3092 });
  const beforeConnect = h.calls.length;
  await act(h, view, () => view.click('连接'), beforeConnect + 1, '连接远程主机');
  assert.equal(h.calls.at(-1).url, '/__dshmobile/host/remote/connect'); assert.equal(h.calls.at(-1).method, 'POST'); assert.deepEqual(h.calls.at(-1).body, { id: 'host-1' });
  const beforeDisconnect = h.calls.length;
  await act(h, view, () => view.click('断开连接'), beforeDisconnect + 1, '断开远程连接');
  assert.equal(h.calls.at(-1).url, '/__dshmobile/host/remote/disconnect'); assert.equal(h.calls.at(-1).method, 'POST'); assert.deepEqual(h.calls.at(-1).body, {});
  const beforeDelete = h.calls.length;
  await act(h, view, () => view.click('删除'), beforeDelete + 1, '删除远程主机');
  assert.equal(h.calls.at(-1).url, '/__dshmobile/host/remote/hosts/delete'); assert.equal(h.calls.at(-1).method, 'POST'); assert.deepEqual(h.calls.at(-1).body, { id: 'host-1' });
  for (const call of h.calls) if (call.body !== undefined) assertNoPrivateKey(JSON.stringify(call.body), '请求体');
  h.setFetch(async () => fail503('远程状态读取失败'));
  const beforeRefresh = h.calls.length;
  await act(h, view, () => view.click('连接'), beforeRefresh + 1, '远程刷新失败隔离');
  assert.match(view.textContent(), /远程状态读取失败/);
  assert.equal(view.button('重试').length, 1);
  assert.equal(h.calls.length, 8);
  h.assertRequestsValid(); view.unmount(); dispose(); h.disposeAll();
  assert.equal(h.getStyleCount(), 0); assert.equal(h.activeSlots(), 0); assert.equal(h.activeAborts(), 0);
});

test('用例 11：启动即同步安全区 CSS 变量并响应尺寸/方向/可见性变化，20 轮装卸零泄漏', async () => {
  const styles = [];
  const vars = new Map();
  const rootStyle = {
    setProperty(name, value) { vars.set(name, value); },
    removeProperty(name) { const old = vars.get(name); vars.delete(name); return old ?? ''; }
  };
  const head = {
    appendChild(node) { node.parentNode = head; styles.push(node); return node; },
    removeChild(node) { const i = styles.indexOf(node); if (i >= 0) styles.splice(i, 1); node.parentNode = null; return node; }
  };
  const winListeners = new Map(), docListeners = new Map();
  const addListener = (map, type, fn) => { if (!map.has(type)) map.set(type, new Set()); map.get(type).add(fn); };
  const removeListener = (map, type, fn) => { map.get(type)?.delete(fn); };
  const fireListeners = (map, type) => { for (const fn of [...(map.get(type) || [])]) fn({ type }); };
  const listenerCount = (map) => [...map.values()].reduce((sum, set) => sum + set.size, 0);
  const document = {
    head, visibilityState: 'visible', documentElement: { style: rootStyle },
    createElement() { const node = { id: '', textContent: '', parentNode: null }; node.remove = () => node.parentNode?.removeChild(node); return node; },
    getElementById: (id) => styles.find((s) => s.id === id) || null,
    querySelectorAll: (sel) => sel === '#dshmobile-safe-area-style' ? styles.filter((s) => s.id === 'dshmobile-safe-area-style') : [],
    addEventListener(type, fn) { addListener(docListeners, type, fn); },
    removeEventListener(type, fn) { removeListener(docListeners, type, fn); }
  };
  const active = new Set(), bySignal = new WeakMap();
  class TrackingAbortController extends AbortController { constructor() { super(); active.add(this); bySignal.set(this.signal, this); } abort(reason) { active.delete(this); return super.abort(reason); } }
  const calls = [];
  let safeAreaResponse = { safeAreaTopCssPx: 140, safeAreaBottomCssPx: -5 };
  let fetchImpl = async () => okJson({ ...safeAreaResponse });
  const fetch = async (url, init = {}) => {
    calls.push({ url, method: String(init.method || 'GET').toUpperCase() });
    const controller = init.signal ? bySignal.get(init.signal) : null;
    try { return await fetchImpl(url, init); } finally { if (controller) active.delete(controller); }
  };
  let loaded = null;
  const window = {
    location: { hostname: '127.0.0.1', pathname: '/', search: '', hash: '' }, top: null,
    __ModuleLoader__: { load: (def) => { loaded = def; } },
    addEventListener(type, fn) { addListener(winListeners, type, fn); },
    removeEventListener(type, fn) { removeListener(winListeners, type, fn); }
  };
  window.top = window;
  vm.runInNewContext(CLIENT_SRC, { window, document, fetch, AbortController: TrackingAbortController, console, setTimeout, clearTimeout }, { filename: 'client.js' });
  const runtime = createReactRuntime();
  const plugin = loaded.factory((id) => (id === 'react' ? runtime.React : null));
  const effectCleanups = [];
  const ctx = {
    slots: { inject: (_n, f) => f(), register: () => () => {} },
    effect(fn) { const cleanup = fn(); if (typeof cleanup === 'function') effectCleanups.push(cleanup); return () => {}; }
  };
  const disposeAllEffects = () => { while (effectCleanups.length) effectCleanups.pop()(); };
  const waitFor = async (pred, label) => {
    for (let i = 0; i < 200; i += 1) {
      if (pred()) return;
      await new Promise((resolve) => setTimeout(resolve, 10));
    }
    assert.fail(`等待超时: ${label}`);
  };

  // 第 1 阶段：仅 apply() 即挂载安全区样式并立即同步宿主安全区
  const dispose1 = plugin.apply(ctx);
  const safeStyle = styles.find((s) => s.id === 'dshmobile-safe-area-style');
  assert.ok(safeStyle, 'apply 应挂载 dshmobile-safe-area-style 样式');
  assert.ok(safeStyle.textContent.includes('padding-block-start: var(--dshm-safe-top'), '安全区样式应使用 --dshm-safe-top 变量');
  assert.ok(safeStyle.textContent.includes('--dsh-frame-overlay-top: calc(var(--dshm-safe-top'), '居中弹窗外层容器应通过 --dsh-frame-overlay-top 避让顶部安全区');
  assert.ok(safeStyle.textContent.includes('[data-shortcut-modal="settings"][aria-modal="true"]'), '窄屏全屏设置面板应保留安全区规则');
  assert.ok(safeStyle.textContent.includes('body > [role="dialog"][aria-modal="true"]'), 'body 直接子级全屏对话框应保留安全区规则');
  assert.ok(!safeStyle.textContent.includes('[role="dialog"][aria-modal="true"]:not('), '不得向通用居中弹窗卡片本体施加顶部/底部安全区内边距');
  const firstStateCall = calls.find((c) => c.url === '/__dshmobile/host/state');
  assert.ok(firstStateCall, 'apply 应立即发出 GET /__dshmobile/host/state');
  assert.equal(firstStateCall.method, 'GET');
  await waitFor(() => vars.get('--dshm-safe-top') === '128px' && vars.get('--dshm-safe-bottom') === '0px', '安全区变量钳制写入');
  assert.equal(vars.get('--dshm-safe-top'), '128px', 'safeAreaTopCssPx=140 应钳制为 128px');
  assert.equal(vars.get('--dshm-safe-bottom'), '0px', 'safeAreaBottomCssPx=-5 应归零为 0px');
  assert.equal(winListeners.get('resize')?.size, 1);
  assert.equal(winListeners.get('orientationchange')?.size, 1);
  assert.equal(docListeners.get('visibilitychange')?.size, 1);

  // 第 2 阶段：响应 resize / orientationchange / visibilitychange 变化
  safeAreaResponse = { safeAreaTopCssPx: 33, safeAreaBottomCssPx: 24 };
  let before = calls.length;
  rootStyle.removeProperty('--dshm-safe-top'); rootStyle.removeProperty('--dshm-safe-bottom');
  fireListeners(winListeners, 'resize');
  await waitFor(() => vars.get('--dshm-safe-top') === '33px' && vars.get('--dshm-safe-bottom') === '24px', 'resize 同步安全区');
  assert.equal(calls.length, before + 1, 'resize 应触发 1 次安全区同步');

  before = calls.length;
  rootStyle.removeProperty('--dshm-safe-top'); rootStyle.removeProperty('--dshm-safe-bottom');
  fireListeners(winListeners, 'orientationchange');
  await waitFor(() => vars.get('--dshm-safe-top') === '33px' && vars.get('--dshm-safe-bottom') === '24px', 'orientationchange 同步安全区');
  assert.equal(calls.length, before + 1, 'orientationchange 应触发 1 次安全区同步');

  before = calls.length;
  rootStyle.removeProperty('--dshm-safe-top'); rootStyle.removeProperty('--dshm-safe-bottom');
  document.visibilityState = 'hidden';
  fireListeners(docListeners, 'visibilitychange');
  await new Promise((resolve) => setTimeout(resolve, 200));
  assert.equal(vars.has('--dshm-safe-top'), false, 'hidden 不应触发安全区同步');
  assert.equal(vars.has('--dshm-safe-bottom'), false, 'hidden 不应触发安全区同步');
  assert.equal(calls.length, before, 'hidden 不应发出同步请求');

  document.visibilityState = 'visible';
  fireListeners(docListeners, 'visibilitychange');
  await waitFor(() => vars.get('--dshm-safe-top') === '33px' && vars.get('--dshm-safe-bottom') === '24px', 'visible 同步安全区');
  assert.equal(calls.length, before + 1, 'visible 应触发 1 次安全区同步');
  dispose1();
  disposeAllEffects();
  assert.equal(styles.length, 0);
  assert.equal(vars.has('--dshm-safe-top'), false);
  assert.equal(vars.has('--dshm-safe-bottom'), false);
  assert.equal(listenerCount(winListeners), 0);
  assert.equal(listenerCount(docListeners), 0);
  assert.equal(active.size, 0);

  // 第 3 阶段：连续 20 轮 apply → 挂起请求 → dispose，零泄漏
  fetchImpl = (url, init) => new Promise((resolve, reject) => {
    if (!url.endsWith('/state')) return resolve(okJson({}));
    const fail = () => { const err = new Error('已中止'); err.name = 'AbortError'; reject(err); };
    if (init.signal?.aborted) return fail();
    init.signal?.addEventListener('abort', fail);
  });
  for (let round = 0; round < 20; round += 1) {
    const dispose = plugin.apply(ctx);
    assert.equal(styles.length, 2, `第 ${round + 1} 轮应挂载主样式与安全区样式`);
    await tick();
    assert.equal(active.size, 1, `第 ${round + 1} 轮应挂起 1 个安全区同步控制器`);
    dispose();
    disposeAllEffects();
    await tick();
    assert.equal(styles.length, 0, `第 ${round + 1} 轮样式泄漏`);
    assert.equal(vars.has('--dshm-safe-top'), false, `第 ${round + 1} 轮 --dshm-safe-top 泄漏`);
    assert.equal(vars.has('--dshm-safe-bottom'), false, `第 ${round + 1} 轮 --dshm-safe-bottom 泄漏`);
    assert.equal(listenerCount(winListeners), 0, `第 ${round + 1} 轮窗口监听泄漏`);
    assert.equal(listenerCount(docListeners), 0, `第 ${round + 1} 轮文档监听泄漏`);
    assert.equal(active.size, 0, `第 ${round + 1} 轮控制器泄漏`);
  }
});
