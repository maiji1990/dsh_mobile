window.__ModuleLoader__.load({
  id: 'dshmobile-host-bridge',
  factory: (require) => {
    var module = { exports: {} };
    var exports = module.exports;
    Object.defineProperty(exports, Symbol.toStringTag, { value: 'Module' });
    const React = require('react');
    const h = React.createElement;
    let primitives = null;
    try { primitives = require('@deepseek-ai/dsh-client-ui-primitives/client') || null; } catch (e) { primitives = null; }
    const HOST_ATTR = { 'data-dshmobile-host-section': '' };
    const WORKSPACE_ATTR = { 'data-dshmobile-workspace-actions': '' };
    const THEME_OPTIONS = [
      { value: 'system', label: '跟随系统' },
      { value: 'light', label: '浅色' },
      { value: 'dark', label: '深色' }
    ];
    const PREF_KEYS = ['themeMode', 'eagerWarmup', 'webTouch', 'terminalHighlight'];
    const PREF_SWITCHES = [
      { key: 'eagerWarmup', label: '后台静默预热' },
      { key: 'webTouch', label: '手机触控适配' },
      { key: 'terminalHighlight', label: '终端语义着色' }
    ];
    const NATIVE_TARGETS = [
      { key: 'runtime', label: '运行环境' },
      { key: 'updates', label: '检查更新' },
      { key: 'automation', label: '权限与自动化' },
      { key: 'remote', label: '远程 SSH' },
      { key: 'network', label: '网络与镜像' },
      { key: 'terminal', label: '离线终端' },
      { key: 'credentials', label: '模型凭据' },
      { key: 'workspace_files', label: '原生工作区' },
      { key: 'reload_chat', label: '重新加载对话页' }
    ];
    const WORKSPACE_ACTIONS = [
      { key: 'import', label: '从手机导入', path: '/__dshmobile/host/workspace/import', payload: () => ({}) },
      { key: 'files', label: '原生文件', path: '/__dshmobile/host/workspace/action', payload: () => ({ action: 'open_native_files' }) },
      { key: 'diff', label: 'Git Diff', path: '/__dshmobile/host/workspace/action', payload: () => ({ action: 'open_native_diff' }) }
    ];
    const CSS = `
[data-dshmobile-host-section] { display: flex; flex-direction: column; gap: 12px; color: var(--dsw-alias-label-primary); }
[data-dshmobile-host-section] .hb-card { border: 1px solid var(--dsw-alias-border-l2); border-radius: var(--dsw-radius-md); padding: 12px; display: flex; flex-direction: column; gap: 8px; }
[data-dshmobile-host-section] .hb-row { display: flex; align-items: center; justify-content: space-between; gap: 10px; flex-wrap: wrap; }
[data-dshmobile-host-section] .hb-title { font-size: 13px; font-weight: 600; }
[data-dshmobile-host-section] .hb-muted { color: var(--dsw-alias-label-secondary); font-size: 12px; }
[data-dshmobile-host-section] .hb-error, [data-dshmobile-workspace-actions] .hb-error { color: var(--dsw-alias-state-error-primary); font-size: 12px; }
[data-dshmobile-host-section] .hb-grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(96px, 1fr)); gap: 8px; }
[data-dshmobile-host-section] .hb-seg { display: inline-flex; border: 1px solid var(--dsw-alias-border-l2); border-radius: var(--dsw-radius-md); overflow: hidden; }
[data-dshmobile-host-section] .hb-seg button { border: 0; background: transparent; color: var(--dsw-alias-label-secondary); padding: 6px 10px; font-size: 12px; cursor: pointer; }
[data-dshmobile-host-section] .hb-seg button.hb-on { background: var(--dsw-alias-border-l2); color: var(--dsw-alias-label-primary); }
[data-dshmobile-host-section] .hb-switch { display: flex; align-items: center; justify-content: space-between; gap: 8px; font-size: 13px; }
[data-dshmobile-host-section] .hb-btn, [data-dshmobile-workspace-actions] .hb-btn { border: 1px solid var(--dsw-alias-border-l2); background: transparent; color: var(--dsw-alias-label-primary); border-radius: var(--dsw-radius-md); padding: 6px 10px; font-size: 12px; line-height: 1.2; cursor: pointer; }
[data-dshmobile-host-section] .hb-btn:disabled, [data-dshmobile-workspace-actions] .hb-btn:disabled { opacity: .55; cursor: default; }
[data-dshmobile-host-section] .hb-tag { display: inline-flex; align-items: center; border: 1px solid var(--dsw-alias-border-l2); border-radius: 999px; padding: 2px 8px; font-size: 12px; color: var(--dsw-alias-label-secondary); }
[data-dshmobile-host-section] .hb-warn { border-top: 1px solid var(--dsw-alias-border-l2); padding-top: 8px; color: var(--dsw-alias-label-secondary); font-size: 12px; }
[data-dshmobile-workspace-actions] { display: flex; flex-direction: column; gap: 6px; }
[data-dshmobile-workspace-actions] .hb-ws-row { display: flex; align-items: center; gap: 6px; flex-wrap: wrap; }
`;
    const Btn = (props) => {
      const Component = primitives && primitives.Button;
      if (Component) return h(Component, { ...props, variant: props.variant || 'outline', size: props.size || 'sm' }, props.children);
      return h('button', { type: 'button', className: props.className || 'hb-btn', disabled: props.disabled, onClick: props.onClick }, props.children);
    };
    const TagView = (props) => {
      const Component = primitives && primitives.Tag;
      return Component ? h(Component, { className: 'hb-tag', tone: props.tone }, props.children) : h('span', { className: 'hb-tag' }, props.children);
    };
    const Segmented = (props) => {
      const Component = primitives && primitives.SegmentedControl;
      if (Component) return h(Component, { id: 'dshmobile-theme-mode', label: '外观主题', value: props.value, options: THEME_OPTIONS, onChange: props.onChange, disabled: props.disabled });
      return h('div', { className: 'hb-seg', role: 'radiogroup', 'aria-label': '外观主题' }, THEME_OPTIONS.map((item) => h('button', {
        key: item.value, type: 'button', role: 'radio', 'aria-checked': props.value === item.value, className: props.value === item.value ? 'hb-on' : '', disabled: props.disabled, onClick: () => props.onChange(item.value)
      }, item.label)));
    };
    const SwitchRow = (props) => {
      const Component = primitives && primitives.Switch;
      if (Component) return h('div', { className: 'hb-switch' }, h('span', null, props.label), h(Component, { label: props.label, checked: !!props.checked, onChange: (next) => props.onChange(Boolean(next)), disabled: props.disabled }));
      return h('label', { className: 'hb-switch' }, h('span', null, props.label), h('input', { type: 'checkbox', role: 'switch', checked: !!props.checked, disabled: props.disabled, onChange: (event) => props.onChange(Boolean(event.target.checked)) }));
    };
    const workspaceText = (ws) => {
      if (ws == null || ws === '') return '暂无摘要';
      if (typeof ws !== 'object') return String(ws);
      const parts = [
        ws.projectName != null ? `项目 ${ws.projectName}` : null,
        ws.fileCount != null ? `文件 ${ws.fileCount}` : null,
        ws.gitChangedCount != null ? `Git 变更 ${ws.gitChangedCount}` : null,
        ws.isGitRepo != null ? (ws.isGitRepo ? 'Git 仓库' : '非 Git 仓库') : null
      ].filter(Boolean);
      if (parts.length) return parts.join(' · ');
      try { return JSON.stringify(ws); } catch (e) { return '暂无摘要'; }
    };
    const text = (value, fallback = '未知') => value == null || value === '' ? fallback : String(value);
    const sandboxInfo = (code) => {
      if (code == null || code === '' || code === 'not_probed') return { label: '未探测', tone: 'neutral' };
      const raw = String(code);
      const bad = /unavailable|fail|error|deny|blocked|missing|unsupported|timeout|失败|不可用/i.test(raw);
      const good = !bad && /ok|pass|ready|success|available|full|正常|可用|通过/i.test(raw);
      return { label: raw, tone: bad ? 'danger' : good ? 'success' : 'info' };
    };
    const probeDetail = (value) => {
      if (value == null || value === '' || value === 'not_probed') return { label: '未探测', tone: 'neutral' };
      if (value === true || value === 'full') return { label: '完整支持', tone: 'success' };
      if (value === 'partial') return { label: '部分支持', tone: 'warning' };
      if (value === false) return { label: '不可用', tone: 'danger' };
      return { label: String(value), tone: 'danger' };
    };
    const requestHost = async (path, method = 'GET', payload, signal) => {
      try {
        const verb = String(method || 'GET').toUpperCase();
        const res = await fetch(path, {
          method: verb, credentials: 'same-origin',
          headers: verb === 'POST' ? { 'Content-Type': 'application/json' } : undefined,
          body: verb === 'POST' && payload !== undefined ? JSON.stringify(payload) : undefined, signal
        });
        let body = null;
        try { body = await res.json(); } catch (e) { body = null; }
        const hasStatus = body && typeof body.statusCode === 'number';
        const ok = !!res.ok && !!body && (hasStatus ? body.statusCode < 400 : body.code === 'HOST_BRIDGE_OK');
        const data = body && Object.prototype.hasOwnProperty.call(body, 'data') ? body.data : body;
        return { ok, statusCode: res.status, code: (body && body.code) || (ok ? 'OK' : `HTTP_${res.status}`), message: (body && body.message) || (ok ? '' : res.statusText || '请求失败'), data };
      } catch (e) {
        return { ok: false, statusCode: 0, code: 'HOST_BRIDGE_UNAVAILABLE', message: e && e.name === 'AbortError' ? '请求已取消' : e && e.message ? e.message : '宿主服务不可用', data: null };
      }
    };
    const useAlive = () => { const ref = React.useRef(true); React.useEffect(() => { ref.current = true; return () => { ref.current = false; }; }, []); return ref; };
    function apply(ctx) {
      const noop = () => {};
      const loopback = typeof window !== 'undefined' && window.location?.hostname === '127.0.0.1' && window.top === window;
      if (!loopback || !ctx?.slots) return noop;
      const cleanups = [];
      let disposed = false;
      const onDispose = (fn) => {
        if (typeof fn !== 'function') return noop;
        if (disposed) { try { fn(); } catch (e) { /* 忽略卸载异常 */ } return noop; }
        cleanups.push(fn);
        return () => { const index = cleanups.lastIndexOf(fn); if (index >= 0) cleanups.splice(index, 1); };
      };
      const dispose = () => {
        if (disposed) return;
        disposed = true;
        while (cleanups.length) { const fn = cleanups.pop(); try { fn(); } catch (e) { /* 忽略卸载异常 */ } }
      };
      const call = async (path, method = 'GET', payload) => { const controller = new AbortController(); const release = onDispose(() => controller.abort()); try { return await requestHost(path, method, payload, controller.signal); } finally { release(); } };
      const styleId = 'dshmobile-host-bridge-styles';
      let style = document.getElementById(styleId);
      if (!style) { style = document.createElement('style'); style.id = styleId; style.textContent = CSS; document.head.appendChild(style); }
      onDispose(() => { if (style && style.parentNode) style.parentNode.removeChild(style); });
      function HostSettingsSection() {
        const alive = useAlive();
        const [model, setModel] = React.useState({ state: null, workspace: null, probe: null, loading: true, busy: '', error: '' });
        const patch = (next) => { if (alive.current) setModel((prev) => ({ ...prev, ...next })); };
        const loadState = async () => {
          patch({ loading: true, error: '' });
          const r = await call('/__dshmobile/host/state');
          if (!alive.current) return;
          if (!r.ok) return patch({ loading: false, error: r.message || '读取应用状态失败' });
          const data = r.data && typeof r.data === 'object' ? r.data : {};
          patch({ loading: false, state: data, workspace: data.workspace != null ? data.workspace : null });
        };
        React.useEffect(() => { loadState(); }, []);
        const run = async (key, path, method, payload, onOk) => {
          patch({ busy: key, error: '' });
          const r = await call(path, method, payload);
          if (!alive.current) return;
          if (!r.ok) return patch({ busy: '', error: r.message || '操作失败' });
          patch({ busy: '' });
          if (onOk) onOk(r.data);
        };
        const savePref = (key, value) => {
          if (!PREF_KEYS.includes(key)) return;
          run(`pref:${key}`, '/__dshmobile/host/prefs', 'POST', { [key]: value }, (data) => {
            const next = data && typeof data === 'object' ? data : { [key]: value };
            if (alive.current) setModel((prev) => ({ ...prev, state: { ...(prev.state || {}), ...next }, ...(next.workspace != null ? { workspace: next.workspace } : {}) }));
          });
        };
        const loadWorkspace = () => run('workspace', '/__dshmobile/host/workspace/summary', 'GET', undefined, (data) => patch({ workspace: data }));
        const probeSandbox = () => run('sandbox', '/__dshmobile/host/sandbox-probe', 'POST', {}, (data) => patch({ probe: data }));
        const { state, workspace, probe, loading, busy, error } = model;
        if (loading) return h('section', HOST_ATTR, h('div', { className: 'hb-card hb-row' }, h('span', { className: 'hb-muted' }, '正在读取应用与手机状态…'), h(Btn, { disabled: true }, '加载中')));
        const s = state || {};
        const sandbox = {
          code: probe && probe.code != null ? probe.code : s.sandboxCode,
          bubblewrap: probe && probe.bubblewrap != null ? probe.bubblewrap : s.sandboxBubblewrap,
          landlock: probe && probe.landlock != null ? probe.landlock : s.sandboxLandlock
        };
        const sb = sandboxInfo(sandbox.code);
        const bw = probeDetail(sandbox.bubblewrap);
        const ll = probeDetail(sandbox.landlock);
        const ws = workspace != null ? workspace : s.workspace;
        return h('section', HOST_ATTR,
          h('div', { className: 'hb-card' },
            h('div', { className: 'hb-row' }, h('span', { className: 'hb-title' }, '应用信息'), h(Btn, { onClick: loadState, disabled: !!busy }, '刷新状态')),
            h('div', { className: 'hb-row' }, h('span', { className: 'hb-muted' }, '应用版本'), h('span', null, text(s.appVersion))),
            h('div', { className: 'hb-row' }, h('span', { className: 'hb-muted' }, 'DSH 状态'), h('span', null, text(s.dshState))),
            h('div', { className: 'hb-row' }, h('span', { className: 'hb-muted' }, 'DSH 版本'), h('span', null, text(s.dshVersion)))),
          h('div', { className: 'hb-card' },
            h('div', { className: 'hb-row' }, h('span', { className: 'hb-title' }, '外观与体验'), h(Segmented, { value: s.themeMode || 'system', disabled: !!busy, onChange: (value) => savePref('themeMode', value) })),
            PREF_SWITCHES.map((item) => h(SwitchRow, { key: item.key, label: item.label, checked: !!s[item.key], disabled: !!busy, onChange: (next) => savePref(item.key, Boolean(next)) }))),
          h('div', { className: 'hb-card' },
            h('div', { className: 'hb-row' }, h('span', { className: 'hb-title' }, '工作区摘要'), h(Btn, { disabled: !!busy, onClick: loadWorkspace }, busy === 'workspace' ? '刷新中…' : '刷新摘要')),
            h('div', { className: 'hb-muted' }, workspaceText(ws))),
          h('div', { className: 'hb-card' },
            h('div', { className: 'hb-row' }, h('span', { className: 'hb-title' }, '只读沙箱'), h(TagView, { tone: sb.tone }, sb.label)),
            h('div', { className: 'hb-row' }, h('span', { className: 'hb-muted' }, 'Bubblewrap'), h(TagView, { tone: bw.tone }, bw.label)),
            h('div', { className: 'hb-row' }, h('span', { className: 'hb-muted' }, 'Landlock'), h(TagView, { tone: ll.tone }, ll.label)),
            h('div', { className: 'hb-row' }, h('span', { className: 'hb-muted' }, sandbox.code && sandbox.code !== 'not_probed' ? '已完成只读探测' : '尚未执行探测'), h(Btn, { disabled: !!busy, onClick: probeSandbox }, busy === 'sandbox' ? '探测中…' : '执行只读沙箱探测'))),
          h('div', { className: 'hb-card' },
            h('span', { className: 'hb-title' }, 'Android 原生入口'),
            h('div', { className: 'hb-grid' }, NATIVE_TARGETS.map((item) => h(Btn, { key: item.key, disabled: !!busy, onClick: () => run(`native:${item.key}`, '/__dshmobile/host/open-native', 'POST', { target: item.key }, noop) }, busy === `native:${item.key}` ? '打开中…' : item.label)))),
          error ? h('div', { className: 'hb-card hb-row' }, h('span', { className: 'hb-error' }, error), h(Btn, { onClick: loadState }, '重试')) : null,
          h('div', { className: 'hb-warn' }, '提示：高权限操作均在 Android 原生界面承接。'));
      }
      function WorkspaceActions() {
        const alive = useAlive();
        const [busy, setBusy] = React.useState('');
        const [error, setError] = React.useState('');
        const run = async (item) => {
          try {
            setBusy(item.key); setError('');
            const r = await call(item.path, 'POST', item.payload());
            if (alive.current && !r.ok) setError(r.message || `${item.label}失败`);
          } catch (e) { if (alive.current) setError(e && e.message ? e.message : `${item.label}失败`); }
          finally { if (alive.current) setBusy(''); }
        };
        return h('div', WORKSPACE_ATTR,
          h('div', { className: 'hb-ws-row' }, WORKSPACE_ACTIONS.map((item) => h(Btn, { key: item.key, disabled: !!busy, onClick: () => { run(item).catch(noop); } }, busy === item.key ? '处理中…' : item.label))),
          error ? h('div', { className: 'hb-error' }, error) : null);
      }
      const register = (slot, spec, component) => {
        let inner = null;
        const outer = ctx.slots.inject(slot, () => {
          inner = ctx.slots.register({ name: slot, ...spec }, component);
          return inner;
        });
        const cleanupInner = () => { if (typeof inner === 'function') inner(); else if (inner && typeof inner.dispose === 'function') inner.dispose(); };
        if (typeof outer === 'function') onDispose(outer);
        else if (outer && typeof outer.dispose === 'function') onDispose(() => outer.dispose());
        else onDispose(cleanupInner);
      };
      const installBackGestureGuard = () => {
        if (!window.history || typeof window.history.pushState !== 'function' || typeof window.addEventListener !== 'function') return;
        const BACK_GUARD_KEY = '__dshmobileBackGuard';
        let handlingPop = false;
        let suppressNextPop = false;
        let syncTimer = null;
        let rearmTimer = null;
        const isVisible = (node) => {
          if (!node || node.hidden) return false;
          if (typeof node.hasAttribute === 'function' && node.hasAttribute('inert')) return false;
          if (typeof node.getAttribute === 'function' && node.getAttribute('aria-hidden') === 'true') return false;
          if (typeof node.closest === 'function' && node.closest('[inert], [hidden], [aria-hidden="true"]')) return false;
          if (typeof window.getComputedStyle === 'function') {
            try {
              const styleObj = window.getComputedStyle(node);
              if (styleObj && (styleObj.display === 'none' || styleObj.visibility === 'hidden')) return false;
            } catch (e) { /* 忽略样式读取异常 */ }
          }
          if (typeof node.getBoundingClientRect === 'function') {
            try {
              const rect = node.getBoundingClientRect();
              if (rect && rect.width === 0 && rect.height === 0) return false;
            } catch (e) { /* 忽略布局读取异常 */ }
          }
          return true;
        };
        const lastVisible = (selector) => {
          if (typeof document.querySelectorAll !== 'function') return null;
          const nodes = Array.from(document.querySelectorAll(selector));
          for (let i = nodes.length - 1; i >= 0; i -= 1) if (isVisible(nodes[i])) return nodes[i];
          return null;
        };
        const listLayers = () => {
          const layers = [];
          const menu = lastVisible('[role="menu"], [role="listbox"]');
          if (menu) layers.push({ kind: 'menu', node: menu });
          const dialog = lastVisible('[role="dialog"][aria-modal="true"]:not([data-shortcut-modal="sidebar"]):not([data-layout-modal="sidebar"])');
          if (dialog) layers.push({ kind: 'dialog', node: dialog });
          const rightClose = lastVisible('button[aria-label="收起右侧边栏"], button[aria-label*="收起右侧"], button[aria-label*="Collapse right"], button[aria-label*="Close right"]');
          if (rightClose) layers.push({ kind: 'rightbar', node: rightClose });
          const leftClose = lastVisible('button[aria-label="收起侧边栏"], button[aria-label*="收起侧边"], button[aria-label*="Collapse sidebar"], button[aria-label*="Close sidebar"]');
          if (leftClose) layers.push({ kind: 'sidebar-btn', node: leftClose });
          else {
            const sidebar = lastVisible('[data-shortcut-modal="sidebar"][aria-modal="true"], [data-layout-modal="sidebar"][aria-modal="true"]');
            if (sidebar) layers.push({ kind: 'sidebar', node: sidebar });
          }
          return layers;
        };
        const findTopLayer = () => listLayers()[0] || null;
        const dispatchEscape = (target) => {
          const createEvent = () => {
            if (typeof window.KeyboardEvent === 'function') return new window.KeyboardEvent('keydown', { key: 'Escape', code: 'Escape', bubbles: true, cancelable: true });
            return { type: 'keydown', key: 'Escape', code: 'Escape', bubbles: true, cancelable: true, preventDefault() {} };
          };
          const focusTarget = (document.activeElement && target && typeof target.contains === 'function' && target.contains(document.activeElement))
            ? document.activeElement
            : (target || document);
          try { if (focusTarget && typeof focusTarget.dispatchEvent === 'function') focusTarget.dispatchEvent(createEvent()); } catch (e) { /* 忽略事件派发异常 */ }
          if (focusTarget !== document && typeof document.dispatchEvent === 'function') {
            try { document.dispatchEvent(createEvent()); } catch (e) { /* 忽略事件派发异常 */ }
          }
        };
        const dismissTopLayer = () => {
          const top = findTopLayer();
          if (!top) return false;
          if (top.kind === 'rightbar' || top.kind === 'sidebar-btn') {
            if (typeof top.node.click === 'function') top.node.click();
            return true;
          }
          dispatchEscape(top.node);
          const stillOpen = top.node.isConnected !== false && isVisible(top.node);
          if (stillOpen && top.kind === 'dialog' && typeof top.node.querySelector === 'function') {
            const closeBtn = top.node.querySelector('button[aria-label*="关闭"], button[aria-label*="Close"], button[aria-label*="取消"]');
            if (closeBtn && isVisible(closeBtn) && typeof closeBtn.click === 'function') closeBtn.click();
          } else if (stillOpen && top.kind === 'sidebar') {
            const closeBtn = lastVisible('button[aria-label*="收起侧边栏"], button[aria-label*="关闭侧边栏"], button[aria-label*="Collapse sidebar"], button[aria-label*="Close sidebar"]')
              || (typeof document.querySelector === 'function' ? document.querySelector('[data-layout-backdrop]') : null);
            if (closeBtn && typeof closeBtn.click === 'function') closeBtn.click();
          }
          return true;
        };
        const guardDepth = () => {
          const value = window.history.state && window.history.state[BACK_GUARD_KEY];
          return typeof value === 'number' && value > 0 ? value : 0;
        };
        const syncGuard = () => {
          if (disposed || handlingPop) return;
          const wanted = listLayers().length;
          const current = guardDepth();
          if (wanted > current) {
            const base = window.history.state && typeof window.history.state === 'object' ? window.history.state : {};
            const url = (window.location?.pathname || '/') + (window.location?.search || '') + (window.location?.hash || '');
            for (let level = current + 1; level <= wanted; level += 1) {
              try { window.history.pushState({ ...base, [BACK_GUARD_KEY]: level }, '', url); } catch (e) { break; }
            }
          } else if (wanted < current && typeof window.history.go === 'function') {
            suppressNextPop = true;
            try { window.history.go(wanted - current); } catch (e) { suppressNextPop = false; }
          } else if (wanted === 0 && current > 0 && typeof window.history.back === 'function') {
            suppressNextPop = true;
            try { window.history.back(); } catch (e) { suppressNextPop = false; }
          }
        };
        const scheduleSync = () => {
          if (disposed || syncTimer !== null) return;
          syncTimer = setTimeout(() => { syncTimer = null; syncGuard(); }, 20);
        };
        const onPopState = () => {
          if (disposed) return;
          if (suppressNextPop) { suppressNextPop = false; return; }
          handlingPop = true;
          try { dismissTopLayer(); } finally {
            if (rearmTimer !== null) clearTimeout(rearmTimer);
            rearmTimer = setTimeout(() => { rearmTimer = null; handlingPop = false; syncGuard(); }, 60);
          }
        };
        window.addEventListener('popstate', onPopState);
        onDispose(() => {
          if (typeof window.removeEventListener === 'function') window.removeEventListener('popstate', onPopState);
          if (syncTimer !== null) { clearTimeout(syncTimer); syncTimer = null; }
          if (rearmTimer !== null) { clearTimeout(rearmTimer); rearmTimer = null; }
        });
        const rootNode = document.body || document.documentElement;
        if (rootNode && typeof window.MutationObserver === 'function') {
          const observer = new window.MutationObserver(scheduleSync);
          observer.observe(rootNode, { childList: true, subtree: true, attributes: true, attributeFilter: ['aria-modal', 'aria-hidden', 'inert', 'hidden', 'data-sidebar-collapsed'] });
          onDispose(() => observer.disconnect());
        }
        syncGuard();
      };
      try {
        register('settings.section', { id: 'dshmobile-android-host', order: 85, label: () => '应用与手机' }, HostSettingsSection);
        register('sidebar.right.tab.files.actions', { id: 'dshmobile-workspace-android' }, WorkspaceActions);
        installBackGestureGuard();
      } catch (e) { dispose(); return noop; }
      ctx.effect?.(() => dispose);
      return dispose;
    }
    exports.inject = ['slots'];
    exports.apply = apply;
    return module.exports;
  }
});
