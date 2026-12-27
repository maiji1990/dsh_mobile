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
    const GROUP_TABS = [
      { value: 'general', label: '通用' },
      { value: 'runtime', label: '运行与更新' },
      { value: 'network', label: '网络与镜像' },
      { value: 'automation', label: '权限与自动化' },
      { value: 'remote', label: '远程 SSH' }
    ];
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
    const CHANNEL_OPTIONS = [
      { value: 'stable', label: '稳定' },
      { value: 'preview', label: '预览' }
    ];
    const SURFACE_OPTIONS = [
      { value: 'foreground', label: '前台' },
      { value: 'background_preferred', label: '优先后台' }
    ];
    const SOURCE_KIND_OPTIONS = [
      { value: 'github', label: 'GitHub' },
      { value: 'npm', label: 'npm' }
    ];
    const SOURCE_MODE_OPTIONS = [
      { value: 'direct', label: '直连' },
      { value: 'prefix_proxy', label: '反代' },
      { value: 'mirror_base', label: '镜像' }
    ];
    const QUICK_TARGETS = [
      { key: 'reload_chat', label: '重新加载对话页' },
      { key: 'terminal', label: '应急终端' }
    ];
    const PERMISSIONS = [
      { key: 'accessibility', label: '无障碍服务', description: '读取界面控件并执行点击、滑动与按键' },
      { key: 'overlay', label: '悬浮审批卡', description: '在其他应用上层显示审批卡片' },
      { key: 'shizuku', label: 'Shizuku（可选）', description: '借助 Shizuku 执行部分高权限操作' },
      { key: 'notifications', label: '通知', description: '在通知栏显示审批与运行状态' },
      { key: 'local_network', label: '局域网访问', description: '访问局域网内的远程主机与镜像源' }
    ];
    const WORKSPACE_ACTIONS = [
      { key: 'import', label: '从手机导入', path: '/__dshmobile/host/workspace/import', payload: () => ({}) },
      { key: 'files', label: '原生文件', path: '/__dshmobile/host/workspace/action', payload: () => ({ action: 'open_native_files' }) },
      { key: 'diff', label: 'Git Diff', path: '/__dshmobile/host/workspace/action', payload: () => ({ action: 'open_native_diff' }) }
    ];
    const CSS = `
[data-dshmobile-host-section] { display: flex; flex-direction: column; gap: 12px; width: 100%; max-width: 100%; min-width: 0; box-sizing: border-box; color: var(--dsw-alias-label-primary); }
[data-dshmobile-host-section] *, [data-dshmobile-host-section] *::before, [data-dshmobile-host-section] *::after { box-sizing: border-box; }
[data-dshmobile-host-section] .hb-panel { display: flex; flex-direction: column; gap: 12px; width: 100%; max-width: 100%; min-width: 0; }
[data-dshmobile-host-section] .hb-card { border: 1px solid var(--dsw-alias-border-l2); border-radius: var(--dsw-radius-md); padding: 12px; display: flex; flex-direction: column; gap: 8px; width: 100%; max-width: 100%; min-width: 0; overflow-wrap: anywhere; }
[data-dshmobile-host-section] .hb-row { display: flex; align-items: center; justify-content: space-between; gap: 10px; flex-wrap: wrap; width: 100%; max-width: 100%; min-width: 0; }
[data-dshmobile-host-section] .hb-col { display: flex; flex-direction: column; gap: 4px; min-width: 0; max-width: 100%; flex: 1 1 120px; }
[data-dshmobile-host-section] .hb-title { font-size: 13px; font-weight: 600; overflow-wrap: anywhere; }
[data-dshmobile-host-section] .hb-muted { color: var(--dsw-alias-label-secondary); font-size: 12px; overflow-wrap: anywhere; }
[data-dshmobile-host-section] .hb-value { font-size: 13px; max-width: 100%; min-width: 0; overflow-wrap: anywhere; text-align: right; }
[data-dshmobile-host-section] .hb-error, [data-dshmobile-workspace-actions] .hb-error { color: var(--dsw-alias-state-error-primary); font-size: 12px; overflow-wrap: anywhere; }
[data-dshmobile-host-section] .hb-ok { color: var(--dsw-alias-state-success-primary, var(--dsw-alias-label-primary)); font-size: 12px; overflow-wrap: anywhere; }
[data-dshmobile-host-section] .hb-grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(96px, 1fr)); gap: 8px; width: 100%; max-width: 100%; min-width: 0; }
[data-dshmobile-host-section] .hb-tabs { display: flex; flex-wrap: wrap; gap: 6px; width: 100%; max-width: 100%; min-width: 0; }
[data-dshmobile-host-section] .hb-tab { border: 1px solid var(--dsw-alias-border-l2); background: transparent; color: var(--dsw-alias-label-secondary); border-radius: var(--dsw-radius-md); padding: 7px 10px; font-size: 12px; line-height: 1.2; cursor: pointer; max-width: 100%; min-width: 0; }
[data-dshmobile-host-section] .hb-tab.hb-on { background: var(--dsw-alias-border-l2); color: var(--dsw-alias-label-primary); font-weight: 600; }
[data-dshmobile-host-section] .hb-seg-wrap { display: flex; flex-wrap: wrap; max-width: 100%; min-width: 0; }
[data-dshmobile-host-section] .hb-seg { display: inline-flex; flex-wrap: wrap; max-width: 100%; min-width: 0; border: 1px solid var(--dsw-alias-border-l2); border-radius: var(--dsw-radius-md); overflow: hidden; }
[data-dshmobile-host-section] .hb-seg button { border: 0; background: transparent; color: var(--dsw-alias-label-secondary); padding: 6px 10px; font-size: 12px; cursor: pointer; max-width: 100%; min-width: 0; }
[data-dshmobile-host-section] .hb-seg button.hb-on { background: var(--dsw-alias-border-l2); color: var(--dsw-alias-label-primary); }
[data-dshmobile-host-section] .hb-switch { display: flex; align-items: center; justify-content: space-between; gap: 8px; font-size: 13px; width: 100%; max-width: 100%; min-width: 0; }
[data-dshmobile-host-section] .hb-btn, [data-dshmobile-workspace-actions] .hb-btn { border: 1px solid var(--dsw-alias-border-l2); background: transparent; color: var(--dsw-alias-label-primary); border-radius: var(--dsw-radius-md); padding: 7px 10px; font-size: 12px; line-height: 1.2; cursor: pointer; max-width: 100%; min-width: 0; }
[data-dshmobile-host-section] .hb-btn:disabled, [data-dshmobile-workspace-actions] .hb-btn:disabled { opacity: .55; cursor: default; }
[data-dshmobile-host-section] .hb-btn-danger { color: var(--dsw-alias-state-error-primary); }
[data-dshmobile-host-section] .hb-tag { display: inline-flex; align-items: center; border: 1px solid var(--dsw-alias-border-l2); border-radius: 999px; padding: 2px 8px; font-size: 12px; color: var(--dsw-alias-label-secondary); max-width: 100%; min-width: 0; overflow-wrap: anywhere; }
[data-dshmobile-host-section] .hb-warn { border-top: 1px solid var(--dsw-alias-border-l2); padding-top: 8px; color: var(--dsw-alias-label-secondary); font-size: 12px; overflow-wrap: anywhere; }
[data-dshmobile-host-section] .hb-actions { display: flex; flex-wrap: wrap; align-items: center; gap: 6px; max-width: 100%; min-width: 0; }
[data-dshmobile-host-section] .hb-inline { display: flex; flex-wrap: wrap; align-items: center; gap: 6px; max-width: 100%; min-width: 0; }
[data-dshmobile-host-section] .hb-list { display: flex; flex-direction: column; gap: 8px; width: 100%; max-width: 100%; min-width: 0; }
[data-dshmobile-host-section] .hb-item { border: 1px solid var(--dsw-alias-border-l2); border-radius: var(--dsw-radius-md); padding: 10px; display: flex; flex-direction: column; gap: 6px; width: 100%; max-width: 100%; min-width: 0; }
[data-dshmobile-host-section] .hb-form { display: flex; flex-direction: column; gap: 8px; width: 100%; max-width: 100%; min-width: 0; }
[data-dshmobile-host-section] .hb-field { display: flex; flex-direction: column; gap: 4px; width: 100%; max-width: 100%; min-width: 0; }
[data-dshmobile-host-section] .hb-field-label { font-size: 12px; color: var(--dsw-alias-label-secondary); }
[data-dshmobile-host-section] .hb-input, [data-dshmobile-host-section] .hb-select { width: 100%; max-width: 100%; min-width: 0; border: 1px solid var(--dsw-alias-border-l2); border-radius: var(--dsw-radius-md); background: transparent; color: var(--dsw-alias-label-primary); padding: 8px 10px; font-size: 13px; line-height: 1.3; font-family: inherit; }
[data-dshmobile-host-section] .hb-mono { font-family: ui-monospace, SFMono-Regular, Menlo, Consolas, "Liberation Mono", monospace; font-size: 12px; overflow-wrap: anywhere; word-break: break-word; max-width: 100%; min-width: 0; }
[data-dshmobile-host-section] .hb-key { border: 1px solid var(--dsw-alias-border-l2); border-radius: var(--dsw-radius-md); padding: 8px; display: block; width: 100%; max-width: 100%; min-width: 0; white-space: pre-wrap; word-break: break-all; }
[data-dshmobile-host-section] .hb-logs { margin: 0; padding: 8px; border: 1px solid var(--dsw-alias-border-l2); border-radius: var(--dsw-radius-md); max-height: 220px; overflow-y: auto; overflow-x: hidden; white-space: pre-wrap; overflow-wrap: anywhere; word-break: break-word; width: 100%; max-width: 100%; min-width: 0; background: rgba(127, 127, 127, .08); }
[data-dshmobile-workspace-actions] { display: flex; flex-direction: column; gap: 6px; }
[data-dshmobile-workspace-actions] .hb-ws-row { display: flex; align-items: center; gap: 6px; flex-wrap: wrap; }
`;
    const Btn = (props) => {
      const Component = primitives && primitives.Button;
      if (Component) return h(Component, { ...props, variant: props.variant || 'outline', size: props.size || 'sm' }, props.children);
      const cls = props.className ? `hb-btn ${props.className}` : 'hb-btn';
      return h('button', { type: 'button', className: cls, disabled: props.disabled, onClick: props.onClick, 'aria-label': props['aria-label'] }, props.children);
    };
    const TagView = (props) => {
      const Component = primitives && primitives.Tag;
      const tone = props.tone || 'neutral';
      return Component ? h(Component, { className: 'hb-tag', tone }, props.children) : h('span', { className: 'hb-tag', 'data-tone': tone }, props.children);
    };
    const SegControl = (props) => {
      const Component = primitives && primitives.SegmentedControl;
      const options = Array.isArray(props.options) ? props.options : [];
      if (Component) return h('div', { className: 'hb-seg-wrap' }, h(Component, { id: props.id, label: props.label, value: props.value, options, onChange: props.onChange, disabled: props.disabled }));
      return h('div', { className: 'hb-seg', role: 'radiogroup', 'aria-label': props.label || '选项' }, options.map((item) => h('button', {
        key: item.value, type: 'button', role: 'radio', 'aria-checked': props.value === item.value, className: props.value === item.value ? 'hb-on' : '', disabled: props.disabled, onClick: () => props.onChange(item.value)
      }, item.label)));
    };
    const SwitchRow = (props) => {
      const Component = primitives && primitives.Switch;
      if (Component) return h('div', { className: 'hb-switch' }, h('span', null, props.label), h(Component, { label: props.label, checked: !!props.checked, onChange: (next) => props.onChange(Boolean(next)), disabled: props.disabled }));
      return h('label', { className: 'hb-switch' }, h('span', null, props.label), h('input', { type: 'checkbox', role: 'switch', checked: !!props.checked, disabled: props.disabled, onChange: (event) => props.onChange(Boolean(event.target.checked)) }));
    };
    const Field = (props) => h('label', { className: 'hb-field' },
      h('span', { className: 'hb-field-label' }, props.label),
      h('input', {
        className: 'hb-input',
        type: props.type || 'text',
        value: props.value == null ? '' : String(props.value),
        placeholder: props.placeholder || '',
        inputMode: props.inputMode,
        autoComplete: 'off',
        spellCheck: false,
        disabled: props.disabled,
        onChange: (event) => props.onChange(event && event.target ? event.target.value : '')
      }));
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
    const isObject = (value) => value != null && typeof value === 'object' && !Array.isArray(value);
    const hasOwn = (obj, key) => obj != null && Object.prototype.hasOwnProperty.call(obj, key);
    const boolText = (value, yes, no) => value === true ? yes : value === false ? no : '未知';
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
    const formatBytes = (value) => {
      if (value == null || value === '') return '未知';
      const bytes = Number(value);
      if (!isFinite(bytes) || bytes < 0) return '未知';
      if (bytes < 1024) return `${Math.round(bytes)} B`;
      const units = ['KB', 'MB', 'GB', 'TB'];
      let size = bytes / 1024;
      let unitIndex = 0;
      while (size >= 1024 && unitIndex < units.length - 1) { size /= 1024; unitIndex += 1; }
      return `${size >= 100 ? Math.round(size) : Math.round(size * 10) / 10} ${units[unitIndex]}`;
    };
    const latencyInfo = (source) => {
      if (!source || source.latencyMs == null) return { label: '未测速', tone: 'neutral' };
      if (source.reachable === false) return { label: '超时', tone: 'danger' };
      const ms = Number(source.latencyMs);
      if (!isFinite(ms) || ms < 0) return { label: '未测速', tone: 'neutral' };
      if (ms < 200) return { label: `${Math.round(ms)} ms`, tone: 'success' };
      if (ms <= 800) return { label: `${Math.round(ms)} ms`, tone: 'warning' };
      return { label: `${Math.round(ms)} ms`, tone: 'danger' };
    };
    const sourceModeLabel = (mode) => {
      if (mode === 'prefix_proxy') return '反代';
      if (mode === 'mirror_base') return '镜像';
      if (mode === 'direct') return '直连';
      return text(mode);
    };
    const relayPhaseInfo = (phase) => {
      const value = String(phase || 'stopped');
      if (value === 'running') return { label: '运行中', tone: 'success' };
      if (value === 'starting') return { label: '正在开启', tone: 'warning' };
      if (value === 'degraded') return { label: '部分可用', tone: 'warning' };
      if (value === 'stopped') return { label: '已停止', tone: 'neutral' };
      return { label: value, tone: 'neutral' };
    };
    const connectionInfo = (connection) => {
      if (!connection) return { label: '未连接', tone: 'neutral' };
      const state = String(connection.state || '').toUpperCase();
      const code = String(connection.code || '');
      if (code === 'HOST_KEY_UNKNOWN') return { label: '等待核对主机指纹', tone: 'warning' };
      if (code === 'HOST_KEY_CHANGED') return { label: '主机指纹已变更', tone: 'danger' };
      if (state === 'READY') return { label: '已就绪', tone: 'success' };
      if (state === 'CONNECTED') return { label: '已连接', tone: 'success' };
      if (state === 'STARTING') return { label: '启动中', tone: 'warning' };
      if (state === 'DISCONNECTED') return { label: '已断开', tone: 'danger' };
      return { label: connection.state ? String(connection.state) : '未知', tone: 'neutral' };
    };
    const permissionStatus = (key, data) => {
      const valueSource = isObject(data) ? data : {};
      if (key === 'accessibility') {
        const value = text(valueSource.accessibilityState, '');
        if (value === 'enabled') return { label: '已开启', tone: 'success', detail: '屏幕读取与操作已就绪' };
        if (value === 'not_bound') return { label: '未连接', tone: 'warning', detail: '系统中已开启但服务尚未连接' };
        if (value === 'revoked') return { label: '未开启', tone: 'danger', detail: '需要在系统设置中开启无障碍服务' };
        return { label: value || '未知', tone: 'neutral', detail: '等待读取状态' };
      }
      if (key === 'overlay') {
        if (valueSource.overlayGranted === true) return { label: '已允许', tone: 'success', detail: '已允许显示在其他应用上层' };
        if (valueSource.overlayReadyByA11y === true) return { label: '已就绪', tone: 'success', detail: '可通过无障碍覆盖层显示审批卡' };
        return { label: '未就绪', tone: 'warning', detail: '需开启无障碍服务或系统悬浮窗权限' };
      }
      if (key === 'shizuku') {
        const value = text(valueSource.shizukuState, '');
        const extra = [];
        if (valueSource.shizukuVersion != null) extra.push(`v${valueSource.shizukuVersion}`);
        if (valueSource.shizukuUid != null) extra.push(`uid ${valueSource.shizukuUid}`);
        const suffix = extra.length ? `（${extra.join('，')}）` : '';
        if (value === 'granted') return { label: '已授权', tone: 'success', detail: `Shizuku 已授权${suffix}` };
        if (value === 'can_request') return { label: '未授权', tone: 'warning', detail: `Shizuku 运行中，可请求授权${suffix}` };
        if (value === 'permanently_denied') return { label: '已永久拒绝', tone: 'danger', detail: '请在 Shizuku 应用授权列表中手动允许' };
        if (value === 'unsupported') return { label: '版本不支持', tone: 'danger', detail: `当前 Shizuku 版本过旧${suffix}` };
        if (value === 'not_running') return { label: '未运行', tone: 'neutral', detail: '未检测到运行中的 Shizuku 服务' };
        return { label: value || '未知', tone: 'neutral', detail: '等待读取状态' };
      }
      if (key === 'local_network') {
        const value = text(valueSource.localNetworkState, '');
        if (value === 'granted') return { label: '已授权', tone: 'success', detail: '可访问局域网内的主机与源' };
        if (value === 'needs_permission') return { label: '需要授权', tone: 'warning', detail: '访问局域网地址前需要允许本地网络权限' };
        if (value === 'not_required') return { label: '免授权', tone: 'neutral', detail: '当前系统不要求额外本地网络授权' };
        if (value === 'undeclared') return { label: '未声明', tone: 'danger', detail: '应用清单未声明本地网络权限' };
        return { label: value || '未知', tone: 'neutral', detail: '等待读取状态' };
      }
      if (key === 'notifications') return { label: '系统管理', tone: 'neutral', detail: '通知权限由 Android 系统设置统一管理' };
      return { label: '未知', tone: 'neutral', detail: '' };
    };
    const hasControlChar = (value) => /[\u0000-\u001f\u007f]/.test(String(value));
    const hasWhitespaceOrControl = (value) => /[\s\u0000-\u001f\u007f]/.test(String(value));
    const validateSourceUrl = (raw) => {
      const value = String(raw == null ? '' : raw).trim();
      if (!value) return '请填写源地址';
      if (hasWhitespaceOrControl(value)) return '源地址不能包含空白或控制字符';
      if (value.indexOf('\\') >= 0 || value.indexOf('@') >= 0) return '源地址不能包含反斜杠或凭据信息';
      if (!/^https?:\/\/[^/?#\s]+/i.test(value)) return '源地址必须以 http:// 或 https:// 开头';
      return '';
    };
    const validateProxyUrl = (raw) => {
      const value = String(raw == null ? '' : raw).trim();
      if (!value) return '请填写代理地址';
      if (hasWhitespaceOrControl(value)) return '代理地址不能包含空白或控制字符';
      if (value.indexOf('\\') >= 0 || value.indexOf('@') >= 0) return '代理地址不能包含反斜杠或凭据信息';
      if (!/^(?:https?|socks5?):\/\/[^/?#\s\\@]+/i.test(value)) return '代理地址必须是 http://、https://、socks:// 或 socks5:// 绝对地址';
      return '';
    };
    const looksLikeRuntimeInfo = (data) => isObject(data) && (hasOwn(data, 'channel') || hasOwn(data, 'hostOwnsProcesses') || hasOwn(data, 'dshState') || hasOwn(data, 'runtimeInstalled'));
    const looksLikeNetworkState = (data) => isObject(data) && (Array.isArray(data.github) || Array.isArray(data.npm));
    const looksLikeAutomationState = (data) => isObject(data) && (hasOwn(data, 'relayPhase') || hasOwn(data, 'relayRunning') || hasOwn(data, 'accessibilityState'));
    const looksLikeRemoteState = (data) => isObject(data) && Array.isArray(data.hosts);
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
      let applySafeAreaSnapshot = noop;
      const applySafeAreaFromSnapshot = (data) => {
        if (!isObject(data)) return;
        if (!hasOwn(data, 'safeAreaTopCssPx') && !hasOwn(data, 'safeAreaBottomCssPx')) return;
        applySafeAreaSnapshot(data.safeAreaTopCssPx, data.safeAreaBottomCssPx);
      };
      const styleId = 'dshmobile-host-bridge-styles';
      let style = document.getElementById(styleId);
      if (!style) { style = document.createElement('style'); style.id = styleId; style.textContent = CSS; document.head.appendChild(style); }
      onDispose(() => { if (style && style.parentNode) style.parentNode.removeChild(style); });
      function HostSettingsSection() {
        const alive = useAlive();
        const [tab, setTab] = React.useState('general');
        const [stateModel, setStateModel] = React.useState({ state: null, workspace: null, probe: null, loading: true, error: '' });
        const [busy, setBusy] = React.useState('');
        const [runtime, setRuntime] = React.useState({ info: null, loading: false, error: '' });
        const [network, setNetwork] = React.useState({ data: null, loading: false, error: '' });
        const [automation, setAutomation] = React.useState({ data: null, loading: false, error: '' });
        const [remote, setRemote] = React.useState({ data: null, loading: false, error: '' });
        const [logsOpen, setLogsOpen] = React.useState(false);
        const [logsModel, setLogsModel] = React.useState({ loading: false, loaded: false, lines: [], truncated: false, error: '' });
        const [confirmStop, setConfirmStop] = React.useState(false);
        const [runtimeNotice, setRuntimeNotice] = React.useState('');
        const [proxyDraft, setProxyDraft] = React.useState({ enabled: false, url: '' });
        const [customOpen, setCustomOpen] = React.useState(false);
        const [customForm, setCustomForm] = React.useState({ kind: 'github', mode: 'direct', name: '', baseUrl: '', requiresAuthentication: false });
        const [customError, setCustomError] = React.useState('');
        const [hostFormOpen, setHostFormOpen] = React.useState(false);
        const [hostForm, setHostForm] = React.useState({ label: '', host: '', port: '22', user: '', dshPort: '3091' });
        const [hostFormError, setHostFormError] = React.useState('');
        const [copyNotice, setCopyNotice] = React.useState('');
        const loadedRef = React.useRef({ network: false, automation: false, remote: false });
        const loadingRef = React.useRef({ runtime: false, network: false, automation: false, remote: false });
        const statePatch = (next) => { if (alive.current) setStateModel((prev) => ({ ...prev, ...next })); };
        // Optional fields are omitted when a newer snapshot has no offer. Never merge an old action back in.
        const withoutOffer = (info) => info && ({ ...info, hasUpdate: false, updateTarget: null, updateSummary: null });
        const applyRuntimeInfo = (data, fallbackPatch) => {
          if (!alive.current) return;
          if (looksLikeRuntimeInfo(data)) {
            setRuntime({ info: data, loading: false, error: '' });
            return;
          }
          if (!fallbackPatch) return;
          setRuntime((prev) => ({ ...prev, info: { ...withoutOffer(prev.info), ...fallbackPatch }, loading: false, error: '' }));
        };
        const applyNetworkState = (data, patch) => {
          if (!alive.current) return;
          if (looksLikeNetworkState(data)) {
            loadedRef.current.network = true;
            setNetwork((prev) => ({ ...prev, data: { ...(isObject(prev.data) ? prev.data : {}), ...data }, loading: false, error: '' }));
            const proxy = isObject(data.proxy) ? data.proxy : {};
            setProxyDraft({ enabled: !!proxy.enabled, url: proxy.url == null ? '' : String(proxy.url) });
            return;
          }
          if (!patch) return;
          setNetwork((prev) => {
            const base = isObject(prev.data) ? { ...prev.data } : null;
            if (!base) return { ...prev, error: '' };
            if (hasOwn(patch, 'autoProbe')) base.autoProbe = Boolean(patch.autoProbe);
            if (hasOwn(patch, 'proxyEnabled') || hasOwn(patch, 'proxyUrl')) {
              const enabled = hasOwn(patch, 'proxyEnabled') ? Boolean(patch.proxyEnabled) : !!(isObject(base.proxy) && base.proxy.enabled);
              const url = hasOwn(patch, 'proxyUrl') ? (patch.proxyUrl == null ? null : String(patch.proxyUrl)) : (isObject(base.proxy) && base.proxy.url != null ? String(base.proxy.url) : null);
              base.proxy = { enabled, url };
            }
            if (patch.pinnedKind && patch.pinnedId) {
              const listKey = patch.pinnedKind === 'npm' ? 'npm' : 'github';
              if (Array.isArray(base[listKey])) base[listKey] = base[listKey].map((item) => ({ ...item, pinned: item.id === patch.pinnedId }));
            }
            if (patch.endpointId && hasOwn(patch, 'endpointEnabled')) {
              const patchList = (list) => Array.isArray(list) ? list.map((item) => item.id === patch.endpointId ? { ...item, enabled: Boolean(patch.endpointEnabled) } : item) : list;
              if (Array.isArray(base.npm)) base.npm = patchList(base.npm);
              if (Array.isArray(base.github)) base.github = patchList(base.github);
            }
            return { ...prev, data: base, loading: false, error: '' };
          });
          if (hasOwn(patch, 'proxyEnabled') || hasOwn(patch, 'proxyUrl')) {
            const enabled = hasOwn(patch, 'proxyEnabled') ? Boolean(patch.proxyEnabled) : false;
            const url = hasOwn(patch, 'proxyUrl') && patch.proxyUrl != null ? String(patch.proxyUrl) : '';
            setProxyDraft({ enabled, url });
          }
        };
        const applyAutomationState = (data, patch) => {
          if (!alive.current) return;
          if (looksLikeAutomationState(data)) {
            setAutomation((prev) => ({ ...prev, data: { ...(isObject(prev.data) ? prev.data : {}), ...data }, loading: false, error: '' }));
            return;
          }
          if (!patch) return;
          setAutomation((prev) => {
            const base = isObject(prev.data) ? { ...prev.data } : null;
            if (!base) return { ...prev, error: '' };
            if (hasOwn(patch, 'relayEnabled')) {
              base.relayRunning = Boolean(patch.relayEnabled);
              base.relayPhase = patch.relayEnabled ? 'running' : 'stopped';
            }
            if (patch.surfacePreference) base.surfacePreference = patch.surfacePreference;
            return { ...prev, data: base, loading: false, error: '' };
          });
        };
        const applyRemoteState = (data, fallback) => {
          if (!alive.current) return;
          if (looksLikeRemoteState(data)) {
            setRemote((prev) => ({ ...prev, data: { ...(isObject(prev.data) ? prev.data : {}), ...data }, loading: false, error: '' }));
            return;
          }
          if (!fallback) return;
          setRemote((prev) => {
            const base = isObject(prev.data) ? { ...prev.data } : null;
            if (!base) return { ...prev, error: '' };
            if (fallback.disconnect) base.connection = null;
            return { ...prev, data: base, loading: false, error: '' };
          });
        };
        const loadState = async () => {
          statePatch({ loading: true, error: '' });
          const r = await call('/__dshmobile/host/state');
          if (!alive.current) return;
          if (!r.ok) { statePatch({ loading: false, error: r.message || '读取应用状态失败' }); return; }
          const data = isObject(r.data) ? r.data : {};
          applySafeAreaFromSnapshot(data);
          statePatch({ loading: false, state: data, workspace: data.workspace != null ? data.workspace : null, error: '' });
        };
        const loadRuntime = async () => {
          if (!alive.current || loadingRef.current.runtime || busy) return;
          loadingRef.current.runtime = true;
          setRuntimeNotice('');
          setRuntime((prev) => ({ info: withoutOffer(prev.info), loading: true, error: '' }));
          const r = await call('/__dshmobile/host/runtime/info');
          loadingRef.current.runtime = false;
          if (!alive.current) return;
          if (!r.ok) {
            setRuntime((prev) => ({ ...prev, loading: false, error: r.message || '读取运行与更新状态失败' }));
            return;
          }
          const data = isObject(r.data) ? r.data : {};
          setRuntime({ info: data, loading: false, error: '' });
        };
        const loadNetwork = async (force) => {
          if (!alive.current) return;
          if (!force && (loadedRef.current.network || loadingRef.current.network)) return;
          loadingRef.current.network = true;
          setNetwork((prev) => ({ ...prev, loading: true, error: '' }));
          const r = await call('/__dshmobile/host/network/state');
          loadingRef.current.network = false;
          if (!alive.current) return;
          if (!r.ok) {
            setNetwork((prev) => ({ ...prev, loading: false, error: r.message || '读取网络与镜像状态失败' }));
            return;
          }
          loadedRef.current.network = true;
          const data = isObject(r.data) ? r.data : {};
          setNetwork((prev) => ({ data: { ...(isObject(prev.data) ? prev.data : {}), ...data }, loading: false, error: '' }));
          const proxy = isObject(data.proxy) ? data.proxy : {};
          setProxyDraft({ enabled: !!proxy.enabled, url: proxy.url == null ? '' : String(proxy.url) });
        };
        const loadAutomation = async (force) => {
          if (!alive.current) return;
          if (!force && (loadedRef.current.automation || loadingRef.current.automation)) return;
          loadingRef.current.automation = true;
          setAutomation((prev) => ({ ...prev, loading: true, error: '' }));
          const r = await call('/__dshmobile/host/automation/state');
          loadingRef.current.automation = false;
          if (!alive.current) return;
          if (!r.ok) {
            setAutomation((prev) => ({ ...prev, loading: false, error: r.message || '读取权限与自动化状态失败' }));
            return;
          }
          loadedRef.current.automation = true;
          const data = isObject(r.data) ? r.data : {};
          setAutomation((prev) => ({ data: { ...(isObject(prev.data) ? prev.data : {}), ...data }, loading: false, error: '' }));
        };
        const loadRemote = async (force) => {
          if (!alive.current) return;
          if (!force && (loadedRef.current.remote || loadingRef.current.remote)) return;
          loadingRef.current.remote = true;
          setRemote((prev) => ({ ...prev, loading: true, error: '' }));
          const r = await call('/__dshmobile/host/remote/state');
          loadingRef.current.remote = false;
          if (!alive.current) return;
          if (!r.ok) {
            setRemote((prev) => ({ ...prev, loading: false, error: r.message || '读取远程 SSH 状态失败' }));
            return;
          }
          loadedRef.current.remote = true;
          const data = isObject(r.data) ? r.data : {};
          setRemote((prev) => ({ data: { ...(isObject(prev.data) ? prev.data : {}), ...data }, loading: false, error: '' }));
          setCopyNotice('');
        };
        const loadLogs = async (force) => {
          if (!alive.current) return;
          if (!force && (logsModel.loaded || logsModel.loading)) return;
          setLogsModel((prev) => ({ ...prev, loading: true, error: '' }));
          const r = await call('/__dshmobile/host/runtime/logs');
          if (!alive.current) return;
          if (!r.ok) {
            setLogsModel((prev) => ({ ...prev, loading: false, error: r.message || '读取运行日志失败' }));
            return;
          }
          const data = isObject(r.data) ? r.data : {};
          const lines = Array.isArray(data.lines) ? data.lines.map((line) => String(line)) : [];
          setLogsModel({ loading: false, loaded: true, lines, truncated: !!data.truncated, error: '' });
        };
        React.useEffect(() => { loadState(); }, []);
        const runAction = async (tabName, key, path, method, payload, onOk) => {
          if (!alive.current) return;
          setBusy(key);
          const setTabError = (message) => {
            if (!alive.current) return;
            if (tabName === 'general') setStateModel((prev) => ({ ...prev, error: message }));
            else if (tabName === 'runtime') setRuntime((prev) => ({
              ...prev, error: message,
              info: key === 'runtime:check' || key === 'runtime:channel' || (message && key === 'runtime:apply')
                ? withoutOffer(prev.info) : prev.info
            }));
            else if (tabName === 'network') setNetwork((prev) => ({ ...prev, error: message }));
            else if (tabName === 'automation') setAutomation((prev) => ({ ...prev, error: message }));
            else if (tabName === 'remote') setRemote((prev) => ({ ...prev, error: message }));
          };
          setTabError('');
          const r = await call(path, method, payload);
          if (!alive.current) return;
          if (!r.ok) {
            setBusy('');
            setTabError(r.message || '操作失败');
            return;
          }
          try { if (onOk) onOk(r.data); }
          catch (e) { /* 忽略回调异常 */ }
          finally { if (alive.current) setBusy(''); }
        };
        const savePref = (key, value) => {
          if (PREF_KEYS.indexOf(key) < 0) return;
          runAction('general', `pref:${key}`, '/__dshmobile/host/prefs', 'POST', { [key]: value }, (data) => {
            if (!alive.current) return;
            const next = isObject(data) ? data : { [key]: value };
            applySafeAreaFromSnapshot(next);
            setStateModel((prev) => {
              const merged = { ...(isObject(prev.state) ? prev.state : {}), ...next };
              merged[key] = value;
              return { ...prev, state: merged, ...(next.workspace != null ? { workspace: next.workspace } : {}) };
            });
          });
        };
        const loadWorkspace = () => runAction('general', 'workspace', '/__dshmobile/host/workspace/summary', 'GET', undefined, (data) => statePatch({ workspace: data }));
        const openQuick = (item) => runAction('general', `native:${item.key}`, '/__dshmobile/host/open-native', 'POST', { target: item.key });
        const probeSandbox = () => runAction('runtime', 'sandbox', '/__dshmobile/host/sandbox-probe', 'POST', {}, (data) => statePatch({ probe: data }));
        const saveRuntimeChannel = (key, payload) => {
          setRuntimeNotice('');
          runAction('runtime', key, '/__dshmobile/host/runtime/channel', 'POST', payload, (data) => applyRuntimeInfo(data, payload));
        };
        const checkRuntimeUpdate = () => {
          setRuntimeNotice('');
          runAction('runtime', 'runtime:check', '/__dshmobile/host/runtime/check-update', 'POST', {}, (data) => applyRuntimeInfo(data));
        };
        const applyRuntimeUpdate = () => {
          setRuntimeNotice('');
          const info = isObject(runtime.info) ? runtime.info : {};
          const kind = info.updateTarget === 'app' ? 'app' : 'layers';
          runAction('runtime', 'runtime:apply', '/__dshmobile/host/runtime/apply-update', 'POST', { kind }, (data) => {
            if (looksLikeRuntimeInfo(data)) applyRuntimeInfo(data);
            else if (alive.current) setRuntimeNotice(data && data.kind === 'app' ? '已打开原生应用更新确认窗' : '已触发更新确认');
          });
        };
        const restartRuntime = () => {
          setRuntimeNotice('');
          runAction('runtime', 'runtime:restart', '/__dshmobile/host/runtime/restart', 'POST', {}, (data) => applyRuntimeInfo(data));
        };
        const stopRuntime = () => {
          setRuntimeNotice('');
          setConfirmStop(false);
          runAction('runtime', 'runtime:stop', '/__dshmobile/host/runtime/stop', 'POST', {}, (data) => {
            applyRuntimeInfo(data);
            if (alive.current) setRuntimeNotice('已请求停止 DSH');
          });
        };
        const toggleLogs = () => {
          const next = !logsOpen;
          setLogsOpen(next);
          if (next && !logsModel.loaded && !logsModel.loading) loadLogs(false);
        };
        const changeNetworkConfig = (key, payload) => runAction('network', key, '/__dshmobile/host/network/config', 'POST', payload, (data) => applyNetworkState(data, payload));
        const probeNetwork = () => runAction('network', 'network:probe', '/__dshmobile/host/network/probe', 'POST', {}, (data) => applyNetworkState(data));
        const pinSource = (kind, source) => changeNetworkConfig(`network:pin:${kind}:${source.id}`, { pinnedKind: kind, pinnedId: source.id });
        const toggleSource = (source) => changeNetworkConfig(`network:enable:${source.id}`, { endpointId: source.id, endpointEnabled: !source.enabled });
        const deleteSource = (source) => {
          runAction('network', `network:delete:${source.id}`, '/__dshmobile/host/network/sources/delete', 'POST', { id: source.id }, (data) => {
            if (looksLikeNetworkState(data)) { applyNetworkState(data); return; }
            if (!alive.current) return;
            setNetwork((prev) => {
              const base = isObject(prev.data) ? { ...prev.data } : null;
              if (!base) return { ...prev, error: '' };
              if (Array.isArray(base.github)) base.github = base.github.filter((item) => item.id !== source.id);
              if (Array.isArray(base.npm)) base.npm = base.npm.filter((item) => item.id !== source.id);
              return { ...prev, data: base, loading: false, error: '' };
            });
          });
        };
        const toggleProxyDraft = (next) => {
          if (!next) {
            setProxyDraft({ enabled: false, url: '' });
            changeNetworkConfig('network:proxy', { proxyEnabled: false, proxyUrl: null });
            return;
          }
          const url = String(proxyDraft.url || '').trim();
          if (!url) {
            setProxyDraft((prev) => ({ enabled: true, url: prev.url }));
            return;
          }
          const error = validateProxyUrl(url);
          if (error) {
            if (alive.current) setNetwork((prev) => ({ ...prev, error }));
            return;
          }
          setProxyDraft({ enabled: true, url });
          changeNetworkConfig('network:proxy', { proxyEnabled: true, proxyUrl: url });
        };
        const saveProxy = () => {
          const url = String(proxyDraft.url || '').trim();
          if (!proxyDraft.enabled || !url) {
            setProxyDraft({ enabled: false, url: '' });
            changeNetworkConfig('network:proxy', { proxyEnabled: false, proxyUrl: null });
            return;
          }
          const error = validateProxyUrl(url);
          if (error) {
            if (alive.current) setNetwork((prev) => ({ ...prev, error }));
            return;
          }
          setProxyDraft({ enabled: true, url });
          changeNetworkConfig('network:proxy', { proxyEnabled: true, proxyUrl: url });
        };
        const submitCustomSource = () => {
          const name = String(customForm.name || '').trim();
          const baseUrl = String(customForm.baseUrl || '').trim();
          const kind = customForm.kind === 'npm' ? 'npm' : 'github';
          const mode = ['direct', 'prefix_proxy', 'mirror_base'].indexOf(customForm.mode) >= 0 ? customForm.mode : 'direct';
          if (!name) { setCustomError('请填写源名称'); return; }
          if (hasControlChar(name)) { setCustomError('源名称不能包含控制字符'); return; }
          if (name.length > 128) { setCustomError('源名称长度不能超过 128'); return; }
          const urlError = validateSourceUrl(baseUrl);
          if (urlError) { setCustomError(urlError); return; }
          setCustomError('');
          runAction('network', 'network:upsert', '/__dshmobile/host/network/sources/upsert', 'POST', {
            name, kind, mode, baseUrl, requiresAuthentication: Boolean(customForm.requiresAuthentication), enabled: true
          }, (data) => {
            applyNetworkState(data);
            if (!alive.current) return;
            setCustomOpen(false);
            setCustomForm({ kind: 'github', mode: 'direct', name: '', baseUrl: '', requiresAuthentication: false });
            setCustomError('');
          });
        };
        const updateAutomationPolicy = (key, payload) => runAction('automation', key, '/__dshmobile/host/automation/policy', 'POST', payload, (data) => applyAutomationState(data, payload));
        const requestPermission = (permission) => runAction('automation', `perm:${permission}`, '/__dshmobile/host/automation/request-permission', 'POST', { permission }, (data) => applyAutomationState(data));
        const connectHost = (host) => runAction('remote', `remote:connect:${host.id}`, '/__dshmobile/host/remote/connect', 'POST', { id: host.id }, (data) => applyRemoteState(data));
        const deleteHost = (host) => runAction('remote', `remote:delete:${host.id}`, '/__dshmobile/host/remote/hosts/delete', 'POST', { id: host.id }, (data) => applyRemoteState(data));
        const disconnectHost = () => runAction('remote', 'remote:disconnect', '/__dshmobile/host/remote/disconnect', 'POST', {}, (data) => applyRemoteState(data, { disconnect: true }));
        const submitHost = () => {
          const label = String(hostForm.label || '').trim();
          const host = String(hostForm.host || '').trim();
          const user = String(hostForm.user || '').trim();
          const portRaw = String(hostForm.port == null ? '' : hostForm.port).trim();
          const dshPortRaw = String(hostForm.dshPort == null ? '' : hostForm.dshPort).trim();
          if (!host) { setHostFormError('请填写主机地址'); return; }
          if (hasWhitespaceOrControl(host)) { setHostFormError('主机地址不能包含空白或控制字符'); return; }
          if (!user) { setHostFormError('请填写用户名'); return; }
          if (hasWhitespaceOrControl(user)) { setHostFormError('用户名不能包含空白或控制字符'); return; }
          if (!/^\d+$/.test(portRaw)) { setHostFormError('SSH 端口必须是 1 到 65535 的整数'); return; }
          const port = Number(portRaw);
          if (!Number.isInteger(port) || port < 1 || port > 65535) { setHostFormError('SSH 端口必须是 1 到 65535 的整数'); return; }
          if (!/^\d+$/.test(dshPortRaw)) { setHostFormError('DSH 端口必须是 1 到 65535 的整数'); return; }
          const dshPort = Number(dshPortRaw);
          if (!Number.isInteger(dshPort) || dshPort < 1 || dshPort > 65535) { setHostFormError('DSH 端口必须是 1 到 65535 的整数'); return; }
          if (hasControlChar(label)) { setHostFormError('名称不能包含控制字符'); return; }
          if (label.length > 128) { setHostFormError('名称长度不能超过 128'); return; }
          setHostFormError('');
          runAction('remote', 'remote:upsert', '/__dshmobile/host/remote/hosts/upsert', 'POST', { label, host, port, user, dshPort }, (data) => {
            applyRemoteState(data);
            if (!alive.current) return;
            setHostFormOpen(false);
            setHostForm({ label: '', host: '', port: '22', user: '', dshPort: '3091' });
            setHostFormError('');
          });
        };
        const copyPublicKey = async () => {
          const source = isObject(remote.data) ? remote.data : {};
          const line = source.publicKeyLine ? String(source.publicKeyLine) : '';
          if (!line) return;
          try {
            if (typeof navigator === 'undefined' || !navigator.clipboard || typeof navigator.clipboard.writeText !== 'function') {
              throw new Error('当前环境不支持剪贴板');
            }
            await navigator.clipboard.writeText(line);
            if (alive.current) setCopyNotice('公钥已复制');
          } catch (e) {
            if (alive.current) setCopyNotice(e && e.message ? `复制失败：${e.message}` : '复制失败');
          }
        };
        const selectTab = (next) => {
          if (next === tab) return;
          if (alive.current) setTab(next);
          if (next === 'runtime') loadRuntime().catch(noop);
          else if (next === 'network') loadNetwork(false).catch(noop);
          else if (next === 'automation') loadAutomation(false).catch(noop);
          else if (next === 'remote') loadRemote(false).catch(noop);
        };
        const renderGeneral = () => {
          const s = isObject(stateModel.state) ? stateModel.state : {};
          const ws = stateModel.workspace != null ? stateModel.workspace : s.workspace;
          const items = [
            h('div', { className: 'hb-card', key: 'general-info' },
              h('div', { className: 'hb-row' },
                h('span', { className: 'hb-title' }, '应用信息'),
                h(Btn, { onClick: loadState, disabled: !!busy || stateModel.loading }, stateModel.loading ? '刷新中…' : '刷新状态')),
              h('div', { className: 'hb-row' }, h('span', { className: 'hb-muted' }, '应用版本'), h('span', { className: 'hb-value' }, text(s.appVersion))),
              h('div', { className: 'hb-row' }, h('span', { className: 'hb-muted' }, 'DSH 状态'), h('span', { className: 'hb-value' }, text(s.dshState))),
              h('div', { className: 'hb-row' }, h('span', { className: 'hb-muted' }, 'DSH 版本'), h('span', { className: 'hb-value' }, text(s.dshVersion)))),
            h('div', { className: 'hb-card', key: 'general-prefs' },
              h('div', { className: 'hb-row' },
                h('span', { className: 'hb-title' }, '外观与体验'),
                h(SegControl, { id: 'dshmobile-theme-mode', label: '外观主题', options: THEME_OPTIONS, value: s.themeMode || 'system', disabled: !!busy, onChange: (value) => savePref('themeMode', value) })),
              PREF_SWITCHES.map((item) => h(SwitchRow, { key: item.key, label: item.label, checked: !!s[item.key], disabled: !!busy, onChange: (next) => savePref(item.key, Boolean(next)) }))),
            h('div', { className: 'hb-card', key: 'general-workspace' },
              h('div', { className: 'hb-row' },
                h('span', { className: 'hb-title' }, '工作区摘要'),
                h(Btn, { disabled: !!busy, onClick: loadWorkspace }, busy === 'workspace' ? '刷新中…' : '刷新摘要')),
              h('div', { className: 'hb-muted' }, workspaceText(ws))),
            h('div', { className: 'hb-card', key: 'general-quick' },
              h('span', { className: 'hb-title' }, '快捷入口'),
              h('div', { className: 'hb-grid' }, QUICK_TARGETS.map((item) => h(Btn, { key: item.key, disabled: !!busy, onClick: () => openQuick(item) }, busy === `native:${item.key}` ? '打开中…' : item.label))))
          ];
          if (stateModel.error) {
            items.push(h('div', { className: 'hb-card hb-row', key: 'general-error' },
              h('span', { className: 'hb-error' }, stateModel.error),
              h(Btn, { onClick: loadState }, '重试')));
          }
          return h('div', { className: 'hb-panel' }, items);
        };
        const renderRuntime = () => {
          const rt = isObject(runtime.info) ? runtime.info : {};
          const rs = isObject(stateModel.state) ? stateModel.state : {};
          const probe = isObject(stateModel.probe) ? stateModel.probe : {};
          const sandbox = {
            code: probe.code != null ? probe.code : rs.sandboxCode,
            bubblewrap: probe.bubblewrap != null ? probe.bubblewrap : rs.sandboxBubblewrap,
            landlock: probe.landlock != null ? probe.landlock : rs.sandboxLandlock
          };
          const sb = sandboxInfo(sandbox.code);
          const bw = probeDetail(sandbox.bubblewrap);
          const ll = probeDetail(sandbox.landlock);
          const items = [];
          if (runtime.error) {
            items.push(h('div', { className: 'hb-card hb-row', key: 'runtime-error' },
              h('span', { className: 'hb-error' }, runtime.error),
              h(Btn, { onClick: () => loadRuntime(), disabled: !!busy || runtime.loading }, '重试')));
          }
          if (runtime.loading && !runtime.info) {
            items.push(h('div', { className: 'hb-card hb-row', key: 'runtime-loading' },
              h('span', { className: 'hb-muted' }, '正在读取运行与更新状态…')));
          }
          if (runtime.info) {
            items.push(h('div', { className: 'hb-card', key: 'runtime-info' },
              h('div', { className: 'hb-row' },
                h('span', { className: 'hb-title' }, '运行与更新'),
                h(Btn, { disabled: !!busy || runtime.loading, onClick: () => loadRuntime() }, runtime.loading ? '刷新中…' : '刷新运行信息')),
              h('div', { className: 'hb-row' }, h('span', { className: 'hb-muted' }, '应用版本'), h('span', { className: 'hb-value' }, text(rt.appVersion))),
              h('div', { className: 'hb-row' }, h('span', { className: 'hb-muted' }, 'DSH 状态'), h('span', { className: 'hb-value' }, text(rt.dshState))),
              h('div', { className: 'hb-row' }, h('span', { className: 'hb-muted' }, 'DSH 版本'), h('span', { className: 'hb-value' }, text(rt.dshVersion))),
              h('div', { className: 'hb-row' }, h('span', { className: 'hb-muted' }, '运行层版本'), h('span', { className: 'hb-value' }, text(rt.runtimeVersion))),
              h('div', { className: 'hb-row' }, h('span', { className: 'hb-muted' }, '当前通道'), h('span', { className: 'hb-value' }, rt.channel === 'preview' ? '预览' : rt.channel === 'stable' ? '稳定' : text(rt.channel))),
              h('div', { className: 'hb-row' }, h('span', { className: 'hb-muted' }, '宿主接管进程'), h('span', { className: 'hb-value' }, boolText(rt.hostOwnsProcesses, '是', '否'))),
              h('div', { className: 'hb-row' }, h('span', { className: 'hb-muted' }, '运行层已安装'), h('span', { className: 'hb-value' }, boolText(rt.runtimeInstalled, '已安装', '未安装'))),
              h('div', { className: 'hb-row' }, h('span', { className: 'hb-muted' }, '链接垫片'), h('span', { className: 'hb-value' }, boolText(rt.linkShimOk, '正常', '异常'))),
              h('div', { className: 'hb-row' }, h('span', { className: 'hb-muted' }, '可用空间'), h('span', { className: 'hb-value' }, formatBytes(rt.freeBytes))),
              h('div', { className: 'hb-row' }, h('span', { className: 'hb-muted' }, '运行状态'), h('span', { className: 'hb-value' }, boolText(rt.isBusy, '忙碌中', '空闲'))),
              rt.currentOperation ? h('div', { className: 'hb-row' }, h('span', { className: 'hb-muted' }, '当前操作'), h('span', { className: 'hb-value' }, text(rt.currentOperation))) : null,
              h('div', { className: 'hb-row' }, h('span', { className: 'hb-muted' }, '最近错误码'), h('span', { className: 'hb-value' }, text(rt.lastErrorCode, '无'))),
              h('div', { className: 'hb-row' },
                h('span', { className: 'hb-muted' }, '更新通道'),
                h(SegControl, { id: 'dshmobile-update-channel', label: '更新通道', options: CHANNEL_OPTIONS, value: rt.channel || 'stable', disabled: !!busy || runtime.loading, onChange: (value) => saveRuntimeChannel('runtime:channel', { channel: value }) })),
              h(SwitchRow, { label: '自动检查更新', checked: !!rt.autoCheckUpdates, disabled: !!busy || runtime.loading, onChange: (next) => saveRuntimeChannel('runtime:autocheck', { autoCheckUpdates: Boolean(next) }) }),
              rt.hasUpdate
                ? h('div', { className: 'hb-row' },
                  h('div', { className: 'hb-col' },
                    h('span', { className: 'hb-title' }, '发现可用更新'),
                    rt.updateSummary ? h('span', { className: 'hb-muted' }, text(rt.updateSummary)) : null),
                  h(Btn, { onClick: applyRuntimeUpdate, disabled: !!busy }, busy === 'runtime:apply' ? '处理中…' : '安装更新'))
                : h('div', { className: 'hb-row' }, h('span', { className: 'hb-muted' }, rt.updateSummary ? text(rt.updateSummary) : '请检查当前通道的可用更新。')),
              h('div', { className: 'hb-actions' },
                h(Btn, { disabled: !!busy || runtime.loading, onClick: checkRuntimeUpdate }, busy === 'runtime:check' ? '检查中…' : '检查更新'),
                h(Btn, { disabled: !!busy, onClick: restartRuntime }, busy === 'runtime:restart' ? '重启中…' : '重启 DSH'),
                confirmStop
                  ? h(Btn, { className: 'hb-btn-danger', disabled: !!busy, onClick: stopRuntime }, busy === 'runtime:stop' ? '停止中…' : '确认停止 DSH')
                  : h(Btn, { className: 'hb-btn-danger', disabled: !!busy, onClick: () => setConfirmStop(true) }, '停止 DSH'),
                confirmStop ? h(Btn, { disabled: !!busy, onClick: () => setConfirmStop(false) }, '取消') : null),
              runtimeNotice ? h('div', { className: 'hb-ok' }, runtimeNotice) : null,
              busy === 'runtime:restart' ? null : (rt.isBusy ? h('div', { className: 'hb-muted' }, '宿主当前正在执行其他操作。') : null)));
          }
          items.push(h('div', { className: 'hb-card', key: 'runtime-sandbox' },
            h('div', { className: 'hb-row' }, h('span', { className: 'hb-title' }, '只读沙箱探测'), h(TagView, { tone: sb.tone }, sb.label)),
            h('div', { className: 'hb-row' }, h('span', { className: 'hb-muted' }, 'Bubblewrap'), h(TagView, { tone: bw.tone }, bw.label)),
            h('div', { className: 'hb-row' }, h('span', { className: 'hb-muted' }, 'Landlock'), h(TagView, { tone: ll.tone }, ll.label)),
            h('div', { className: 'hb-row' },
              h('span', { className: 'hb-muted' }, sandbox.code && sandbox.code !== 'not_probed' ? '已完成只读探测' : '尚未执行探测'),
              h(Btn, { disabled: !!busy, onClick: probeSandbox }, busy === 'sandbox' ? '探测中…' : '执行只读沙箱探测'))));
          const logLines = logsModel.lines.length ? h('pre', { className: 'hb-logs hb-mono' }, logsModel.lines.join('\n')) : h('div', { className: 'hb-muted' }, logsModel.loading ? '正在读取运行日志…' : '暂无日志');
          items.push(h('div', { className: 'hb-card', key: 'runtime-logs' },
            h('div', { className: 'hb-row' },
              h('span', { className: 'hb-title' }, '脱敏运行日志'),
              h(Btn, { onClick: toggleLogs }, logsOpen ? '收起运行日志' : '展开运行日志')),
            logsOpen
              ? h('div', { className: 'hb-panel' },
                h('div', { className: 'hb-actions' },
                  h(Btn, { disabled: logsModel.loading || !!busy, onClick: () => loadLogs(true) }, logsModel.loading ? '刷新中…' : '刷新日志'),
                  logsModel.truncated ? h(TagView, { tone: 'warning' }, '已截断') : null),
                logsModel.error
                  ? h('div', { className: 'hb-row' },
                    h('span', { className: 'hb-error' }, logsModel.error),
                    h(Btn, { onClick: () => loadLogs(true) }, '重试'))
                  : logLines)
              : null));
          return h('div', { className: 'hb-panel' }, items);
        };
        const renderSourceItem = (kind, source) => {
          const latency = latencyInfo(source);
          const busyPin = busy === `network:pin:${kind}:${source.id}`;
          const busyEnable = busy === `network:enable:${source.id}`;
          const busyDelete = busy === `network:delete:${source.id}`;
          return h('div', { className: 'hb-item', key: `${kind}:${source.id}` },
            h('div', { className: 'hb-row' },
              h('div', { className: 'hb-col' },
                h('span', { className: 'hb-title' }, text(source.name)),
                h('span', { className: 'hb-muted' }, source.baseUrl ? `${sourceModeLabel(source.mode)} · ${source.baseUrl}` : sourceModeLabel(source.mode))),
              h('div', { className: 'hb-actions' },
                h(TagView, { tone: latency.tone }, latency.label),
                source.official ? h(TagView, { tone: 'neutral' }, '官方') : null,
                source.pinned ? h(TagView, { tone: 'success' }, '已固定') : null,
                !source.enabled ? h(TagView, { tone: 'warning' }, '已停用') : null)),
            h('div', { className: 'hb-actions' },
              source.errorCode ? h('span', { className: 'hb-muted' }, `错误码 ${source.errorCode}`) : null,
              !source.pinned ? h(Btn, { disabled: !!busy, onClick: () => pinSource(kind, source) }, busyPin ? '置顶中…' : '置顶') : null,
              !source.official ? h(Btn, { disabled: !!busy, onClick: () => toggleSource(source) }, busyEnable ? '处理中…' : (source.enabled ? '停用' : '启用')) : null,
              !source.official ? h(Btn, { className: 'hb-btn-danger', disabled: !!busy, onClick: () => deleteSource(source) }, busyDelete ? '删除中…' : '删除') : null));
        };
        const renderNetwork = () => {
          const ns = isObject(network.data) ? network.data : {};
          const ghSources = Array.isArray(ns.github) ? ns.github : [];
          const npmSources = Array.isArray(ns.npm) ? ns.npm : [];
          const items = [];
          if (network.error) {
            items.push(h('div', { className: 'hb-card hb-row', key: 'network-error' },
              h('span', { className: 'hb-error' }, network.error),
              h(Btn, { onClick: () => loadNetwork(true), disabled: !!busy || network.loading }, '重试')));
          }
          if (!network.data && network.loading) {
            items.push(h('div', { className: 'hb-card hb-row', key: 'network-loading' },
              h('span', { className: 'hb-muted' }, '正在读取网络与镜像状态…')));
          }
          if (network.data) {
            const ghWinner = isObject(ns.githubWinner) ? ns.githubWinner : null;
            const npmWinner = isObject(ns.npmWinner) ? ns.npmWinner : null;
            const probingBusy = busy === 'network:probe' || ns.probing === true;
            items.push(h('div', { className: 'hb-card', key: 'network-summary' },
              h('div', { className: 'hb-row' },
                h('span', { className: 'hb-title' }, '网络与镜像'),
                h('div', { className: 'hb-actions' },
                  h(Btn, { disabled: !!busy || network.loading, onClick: () => loadNetwork(true) }, network.loading ? '刷新中…' : '刷新网络状态'),
                  h(Btn, { disabled: !!busy, onClick: probeNetwork }, probingBusy ? '测速中…' : '立即测速'))),
              h(SwitchRow, { label: '启动时自动测速择优', checked: !!ns.autoProbe, disabled: !!busy, onChange: (next) => changeNetworkConfig('network:autoprobe', { autoProbe: Boolean(next) }) }),
              ns.probing ? h('div', { className: 'hb-actions' }, h(TagView, { tone: 'warning' }, '测速中')) : null,
              h('div', { className: 'hb-row' }, h('span', { className: 'hb-muted' }, '最近测速'), h('span', { className: 'hb-value' }, text(ns.lastProbeUtc, '尚未测速'))),
              h('div', { className: 'hb-row' }, h('span', { className: 'hb-muted' }, 'GitHub 当前源'), h('span', { className: 'hb-value' }, ghWinner ? text(ghWinner.name) : '暂无')),
              h('div', { className: 'hb-row' }, h('span', { className: 'hb-muted' }, 'npm 当前源'), h('span', { className: 'hb-value' }, npmWinner ? text(npmWinner.name) : '暂无')),
              ns.userNpmrcPresent ? h('div', { className: 'hb-muted' }, '检测到 guest 内已有 ~/.npmrc：插件安装将跟随你的配置，镜像切换对 pnpm 可能需重启 DSH。') : null));
            items.push(h('div', { className: 'hb-card', key: 'network-github' },
              h('span', { className: 'hb-title' }, 'GitHub 资产与仓库源'),
              ghSources.length ? h('div', { className: 'hb-list' }, ghSources.map((source) => renderSourceItem('github', source))) : h('div', { className: 'hb-muted' }, '暂无可用源')));
            items.push(h('div', { className: 'hb-card', key: 'network-npm' },
              h('span', { className: 'hb-title' }, 'npm 镜像源（沙箱与插件）'),
              h('span', { className: 'hb-muted' }, '修改或测速切换后自动生效，无需重启运行中的 DSH。'),
              npmSources.length ? h('div', { className: 'hb-list' }, npmSources.map((source) => renderSourceItem('npm', source))) : h('div', { className: 'hb-muted' }, '暂无可用源')));
            items.push(h('div', { className: 'hb-card', key: 'network-proxy' },
              h('span', { className: 'hb-title' }, '通用代理（高级）'),
              h(SwitchRow, { label: '启用 HTTP 代理', checked: !!proxyDraft.enabled, disabled: !!busy, onChange: toggleProxyDraft }),
              h(Field, { label: '代理地址（http://host:port）', value: proxyDraft.url, placeholder: 'http://127.0.0.1:7890', disabled: !!busy, onChange: (value) => setProxyDraft((prev) => ({ ...prev, url: value })) }),
              h('div', { className: 'hb-actions' },
                h(Btn, { disabled: !!busy, onClick: saveProxy }, busy === 'network:proxy' ? '保存中…' : '保存代理')),
              h('div', { className: 'hb-muted' }, '始终排除 127.0.0.1 / localhost / ::1，避免劫持本机服务；清空地址并保存将关闭代理，代理地址不得包含凭据。')));
            items.push(h('div', { className: 'hb-card', key: 'network-custom' },
              h('div', { className: 'hb-row' },
                h('span', { className: 'hb-title' }, '自定义源'),
                h(Btn, { disabled: !!busy, onClick: () => { setCustomError(''); setCustomOpen((prev) => !prev); } }, customOpen ? '收起自定义源表单' : '添加自定义源')),
              customOpen
                ? h('div', { className: 'hb-form' },
                  h('div', { className: 'hb-field' },
                    h('span', { className: 'hb-field-label' }, '分组'),
                    h(SegControl, { id: 'dshmobile-source-kind', label: '分组', options: SOURCE_KIND_OPTIONS, value: customForm.kind, disabled: !!busy, onChange: (value) => setCustomForm((prev) => ({ ...prev, kind: value })) })),
                  h('div', { className: 'hb-field' },
                    h('span', { className: 'hb-field-label' }, '路由类型'),
                    h(SegControl, { id: 'dshmobile-source-mode', label: '路由类型', options: SOURCE_MODE_OPTIONS, value: customForm.mode, disabled: !!busy, onChange: (value) => setCustomForm((prev) => ({ ...prev, mode: value })) })),
                  h(Field, { label: '名称', value: customForm.name, disabled: !!busy, onChange: (value) => setCustomForm((prev) => ({ ...prev, name: value })) }),
                  h(Field, { label: 'URL', value: customForm.baseUrl, placeholder: 'https://example.com/', disabled: !!busy, onChange: (value) => setCustomForm((prev) => ({ ...prev, baseUrl: value })) }),
                  h(SwitchRow, { label: '该源需要认证（仅直连可用）', checked: !!customForm.requiresAuthentication, disabled: !!busy, onChange: (next) => setCustomForm((prev) => ({ ...prev, requiresAuthentication: Boolean(next) })) }),
                  customError ? h('span', { className: 'hb-error' }, customError) : null,
                  h('div', { className: 'hb-actions' },
                    h(Btn, { disabled: !!busy, onClick: submitCustomSource }, busy === 'network:upsert' ? '保存中…' : '保存'),
                    h(Btn, { disabled: !!busy, onClick: () => { setCustomOpen(false); setCustomError(''); setCustomForm({ kind: 'github', mode: 'direct', name: '', baseUrl: '', requiresAuthentication: false }); } }, '取消')))
                : null,
              h('div', { className: 'hb-muted' }, '第三方源可以看到并替换你安装的包；只添加你信任的地址。官方源是回退基线，不能删除或停用。')));
          }
          return h('div', { className: 'hb-panel' }, items);
        };
        const renderAutomation = () => {
          const au = isObject(automation.data) ? automation.data : {};
          const items = [];
          if (automation.error) {
            items.push(h('div', { className: 'hb-card hb-row', key: 'automation-error' },
              h('span', { className: 'hb-error' }, automation.error),
              h(Btn, { onClick: () => loadAutomation(true), disabled: !!busy || automation.loading }, '重试')));
          }
          if (!automation.data && automation.loading) {
            items.push(h('div', { className: 'hb-card hb-row', key: 'automation-loading' },
              h('span', { className: 'hb-muted' }, '正在读取权限与自动化状态…')));
          }
          if (automation.data) {
            const phaseInfo = relayPhaseInfo(au.relayPhase);
            const toolsText = au.uiToolsRegistered ? (au.hostUiToolsLoaded === true ? '已注册，当前 DSH 已加载' : '已注册，下次启动 DSH 时加载') : '未注册';
            const capabilities = Array.isArray(au.allowedCapabilities) ? au.allowedCapabilities : [];
            items.push(h('div', { className: 'hb-card', key: 'automation-relay' },
              h('div', { className: 'hb-row' },
                h('span', { className: 'hb-title' }, '手机操控中继'),
                h('div', { className: 'hb-actions' },
                  h(TagView, { tone: phaseInfo.tone }, phaseInfo.label),
                  h(Btn, { disabled: !!busy || automation.loading, onClick: () => loadAutomation(true) }, automation.loading ? '刷新中…' : '刷新状态'))),
              h('div', { className: 'hb-row' }, h('span', { className: 'hb-muted' }, '中继阶段'), h('span', { className: 'hb-value' }, text(au.relayPhase))),
              h('div', { className: 'hb-row' }, h('span', { className: 'hb-muted' }, '通道运行'), h('span', { className: 'hb-value' }, boolText(au.channelRunning, '运行中', '未运行'))),
              h('div', { className: 'hb-row' }, h('span', { className: 'hb-muted' }, 'DSH 工具'), h('span', { className: 'hb-value' }, toolsText)),
              h('div', { className: 'hb-row' }, h('span', { className: 'hb-muted' }, '降级原因'), h('span', { className: 'hb-value' }, text(au.degradedReason, '无'))),
              h(SwitchRow, { label: '启用手机操控中继', checked: !!au.relayRunning, disabled: !!busy, onChange: (next) => updateAutomationPolicy('automation:relay', { relayEnabled: Boolean(next) }) }),
              h('div', { className: 'hb-row' },
                h('span', { className: 'hb-muted' }, '执行面偏好'),
                h(SegControl, { id: 'dshmobile-surface-preference', label: '执行面偏好', options: SURFACE_OPTIONS, value: au.surfacePreference || 'foreground', disabled: !!busy, onChange: (value) => updateAutomationPolicy('automation:surface', { surfacePreference: value }) })),
              h('div', { className: 'hb-row' },
                h('span', { className: 'hb-muted' }, '已允许能力'),
                h('div', { className: 'hb-actions' }, capabilities.length ? capabilities.map((capability) => h(TagView, { key: String(capability), tone: 'neutral' }, String(capability))) : h('span', { className: 'hb-muted' }, '暂无')))));
            const permissionRows = PERMISSIONS.map((item) => {
              const status = permissionStatus(item.key, au);
              return h('div', { className: 'hb-item', key: `perm:${item.key}` },
                h('div', { className: 'hb-row' },
                  h('div', { className: 'hb-col' },
                    h('span', { className: 'hb-title' }, item.label),
                    h('span', { className: 'hb-muted' }, item.description),
                    status.detail ? h('span', { className: 'hb-muted' }, status.detail) : null),
                  h('div', { className: 'hb-actions' },
                    h(TagView, { tone: status.tone }, status.label),
                    h(Btn, { disabled: !!busy, onClick: () => requestPermission(item.key) }, busy === `perm:${item.key}` ? '处理中…' : '去授权'))));
            });
            items.push(h('div', { className: 'hb-card', key: 'automation-permissions' },
              h('span', { className: 'hb-title' }, '系统权限与授权'),
              h('div', { className: 'hb-list' }, permissionRows),
              h('div', { className: 'hb-warn' }, '手机自动化高危写操作始终由 Android 原生审批窗逐次确认；无障碍、悬浮窗、Shizuku 等系统授权均需你本人在系统界面开启。')));
          }
          return h('div', { className: 'hb-panel' }, items);
        };
        const renderRemote = () => {
          const rm = isObject(remote.data) ? remote.data : {};
          const hosts = Array.isArray(rm.hosts) ? rm.hosts : [];
          const connection = isObject(rm.connection) ? rm.connection : null;
          const items = [];
          if (remote.error) {
            items.push(h('div', { className: 'hb-card hb-row', key: 'remote-error' },
              h('span', { className: 'hb-error' }, remote.error),
              h(Btn, { onClick: () => loadRemote(true), disabled: !!busy || remote.loading }, '重试')));
          }
          if (!remote.data && remote.loading) {
            items.push(h('div', { className: 'hb-card hb-row', key: 'remote-loading' },
              h('span', { className: 'hb-muted' }, '正在读取远程 SSH 状态…')));
          }
          if (remote.data) {
            const keyTags = [];
            if (rm.hardwareBacked === true) keyTags.push(h(TagView, { key: 'hw', tone: 'success' }, '硬件保护'));
            else if (rm.hardwareBacked === false) keyTags.push(h(TagView, { key: 'sw', tone: 'neutral' }, '软件密钥库'));
            if (rm.selfTestVerified === true) keyTags.push(h(TagView, { key: 'self-ok', tone: 'success' }, '自检通过'));
            else if (rm.selfTestVerified === false) keyTags.push(h(TagView, { key: 'self-bad', tone: 'danger' }, '自检未通过'));
            items.push(h('div', { className: 'hb-card', key: 'remote-key' },
              h('div', { className: 'hb-row' },
                h('span', { className: 'hb-title' }, '本机公钥'),
                h('div', { className: 'hb-actions' },
                  keyTags,
                  copyNotice ? h('span', { className: 'hb-ok' }, copyNotice) : null,
                  h(Btn, { disabled: !rm.publicKeyLine, onClick: () => { copyPublicKey().catch(noop); } }, '复制公钥'))),
              rm.keyError ? h('div', { className: 'hb-error' }, text(rm.keyError)) : null,
              rm.publicKeyLine
                ? h('code', { className: 'hb-mono hb-key' }, text(rm.publicKeyLine))
                : h('div', { className: 'hb-muted' }, '尚未生成或读取本机公钥。'),
              h('div', { className: 'hb-row' }, h('span', { className: 'hb-muted' }, '指纹预览'), h('span', { className: 'hb-mono hb-value' }, text(rm.keyFingerprint))),
              h('div', { className: 'hb-muted' }, '把上方公钥加入远端 authorized_keys；私钥仅保存在 Android Keystore 内，不可导出。')));
            const connInfo = connectionInfo(connection);
            const connDetail = [];
            if (connection) {
              connDetail.push(h('div', { className: 'hb-row', key: 'conn-state' }, h('span', { className: 'hb-muted' }, '状态码'), h('span', { className: 'hb-value' }, text(connection.state))));
              connDetail.push(h('div', { className: 'hb-row', key: 'conn-code' }, h('span', { className: 'hb-muted' }, '结果码'), h('span', { className: 'hb-value' }, text(connection.code))));
              if (connection.label) connDetail.push(h('div', { className: 'hb-row', key: 'conn-label' }, h('span', { className: 'hb-muted' }, '目标主机'), h('span', { className: 'hb-value' }, text(connection.label))));
              if (connection.message) connDetail.push(h('div', { className: 'hb-row', key: 'conn-message' }, h('span', { className: 'hb-muted' }, '提示信息'), h('span', { className: 'hb-value' }, text(connection.message))));
              const forwardText = connection.localPort != null && connection.dshPort != null
                ? `127.0.0.1:${connection.localPort} → 远端 ${connection.dshPort}`
                : text(connection.localPort != null ? connection.localPort : connection.dshPort, '未建立');
              connDetail.push(h('div', { className: 'hb-row', key: 'conn-forward' }, h('span', { className: 'hb-muted' }, '本机转发'), h('span', { className: 'hb-value' }, forwardText)));
              connDetail.push(h('div', { className: 'hb-row', key: 'conn-token' }, h('span', { className: 'hb-muted' }, '远端启动令牌'), h('span', { className: 'hb-value' }, connection.hasLaunchToken ? '已在本机原生侧持有（不显示）' : '无')));
              if (connection.unknownFingerprint) connDetail.push(h('div', { className: 'hb-row', key: 'conn-fp' }, h('span', { className: 'hb-muted' }, '未知主机指纹'), h('span', { className: 'hb-mono hb-value' }, text(connection.unknownFingerprint))));
              if (connection.unknownKeyType) connDetail.push(h('div', { className: 'hb-row', key: 'conn-keytype' }, h('span', { className: 'hb-muted' }, '未知密钥类型'), h('span', { className: 'hb-value' }, text(connection.unknownKeyType))));
            } else {
              connDetail.push(h('div', { className: 'hb-muted', key: 'conn-none' }, '当前未连接远程主机。'));
            }
            items.push(h('div', { className: 'hb-card', key: 'remote-connection' },
              h('div', { className: 'hb-row' },
                h('span', { className: 'hb-title' }, '连接状态'),
                h('div', { className: 'hb-actions' },
                  h(TagView, { tone: connInfo.tone }, connInfo.label),
                  connection ? h(Btn, { className: 'hb-btn-danger', disabled: !!busy, onClick: disconnectHost }, busy === 'remote:disconnect' ? '断开中…' : '断开连接') : null)),
              h('div', { className: 'hb-panel' }, connDetail)));
            const hostItems = hosts.map((host) => {
              const title = host.label ? String(host.label) : `${text(host.user, '')}@${text(host.host, '')}`;
              return h('div', { className: 'hb-item', key: host.id || title },
                h('div', { className: 'hb-row' },
                  h('div', { className: 'hb-col' },
                    h('span', { className: 'hb-title' }, title),
                    h('span', { className: 'hb-muted' }, `${text(host.user, '未知')}@${text(host.host, '未知')}:${text(host.port, '22')} · DSH 端口 ${text(host.dshPort, '3091')}`)),
                  h('div', { className: 'hb-actions' },
                    host.hasPinnedFingerprint ? h(TagView, { tone: 'success' }, host.pinnedFingerprintPreview ? `指纹 ${host.pinnedFingerprintPreview}` : '已固定指纹') : h(TagView, { tone: 'neutral' }, '未固定指纹'))),
                h('div', { className: 'hb-actions' },
                  h(Btn, { disabled: !!busy, onClick: () => connectHost(host) }, busy === `remote:connect:${host.id}` ? '连接中…' : '连接'),
                  h(Btn, { className: 'hb-btn-danger', disabled: !!busy, onClick: () => deleteHost(host) }, busy === `remote:delete:${host.id}` ? '删除中…' : '删除')));
            });
            items.push(h('div', { className: 'hb-card', key: 'remote-hosts' },
              h('div', { className: 'hb-row' },
                h('span', { className: 'hb-title' }, '远程主机'),
                h(Btn, { disabled: !!busy, onClick: () => { setHostFormError(''); setHostFormOpen((prev) => !prev); } }, hostFormOpen ? '收起新增表单' : '新增远程主机')),
              hostFormOpen
                ? h('div', { className: 'hb-form' },
                  h(Field, { label: '名称（可选）', value: hostForm.label, disabled: !!busy, onChange: (value) => setHostForm((prev) => ({ ...prev, label: value })) }),
                  h(Field, { label: '主机地址', value: hostForm.host, placeholder: 'example.com 或 192.168.1.10', disabled: !!busy, onChange: (value) => setHostForm((prev) => ({ ...prev, host: value })) }),
                  h(Field, { label: 'SSH 端口', value: hostForm.port, inputMode: 'numeric', disabled: !!busy, onChange: (value) => setHostForm((prev) => ({ ...prev, port: value })) }),
                  h(Field, { label: '用户名', value: hostForm.user, placeholder: 'root', disabled: !!busy, onChange: (value) => setHostForm((prev) => ({ ...prev, user: value })) }),
                  h(Field, { label: 'DSH 端口', value: hostForm.dshPort, inputMode: 'numeric', disabled: !!busy, onChange: (value) => setHostForm((prev) => ({ ...prev, dshPort: value })) }),
                  hostFormError ? h('span', { className: 'hb-error' }, hostFormError) : null,
                  h('div', { className: 'hb-actions' },
                    h(Btn, { disabled: !!busy, onClick: submitHost }, busy === 'remote:upsert' ? '保存中…' : '保存主机'),
                    h(Btn, { disabled: !!busy, onClick: () => { setHostFormOpen(false); setHostFormError(''); setHostForm({ label: '', host: '', port: '22', user: '', dshPort: '3091' }); } }, '取消')))
                : null,
              hostItems.length ? h('div', { className: 'hb-list' }, hostItems) : h('div', { className: 'hb-muted' }, '尚未添加远程主机'),
              h('div', { className: 'hb-warn' }, '安全提示：未知或变更的主机指纹将弹出 Android 原生安全确认框，确认前不会固定信任；固定后指纹若变化将拒绝连接。')));
          }
          return h('div', { className: 'hb-panel' }, items);
        };
        if (stateModel.loading && !stateModel.state) {
          return h('section', HOST_ATTR, h('div', { className: 'hb-card hb-row' }, h('span', { className: 'hb-muted' }, '正在读取应用与手机状态…'), h(Btn, { disabled: true }, '加载中')));
        }
        if (!stateModel.state && stateModel.error) {
          return h('section', HOST_ATTR,
            h('div', { className: 'hb-card' },
              h('div', { className: 'hb-row' }, h('span', { className: 'hb-title' }, '应用与手机'), h(Btn, { onClick: loadState }, '重试')),
              h('span', { className: 'hb-error' }, stateModel.error)));
        }
        const tabsBar = h('div', { className: 'hb-tabs', role: 'tablist', 'aria-label': '配置分组' },
          GROUP_TABS.map((item) => h('button', {
            key: item.value, type: 'button', role: 'tab', 'aria-selected': tab === item.value,
            className: tab === item.value ? 'hb-tab hb-on' : 'hb-tab',
            onClick: () => selectTab(item.value)
          }, item.label)));
        let panel = null;
        if (tab === 'runtime') panel = renderRuntime();
        else if (tab === 'network') panel = renderNetwork();
        else if (tab === 'automation') panel = renderAutomation();
        else if (tab === 'remote') panel = renderRemote();
        else panel = renderGeneral();
        return h('section', HOST_ATTR, tabsBar, panel);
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
      const installSafeAreaSync = () => {
        const SAFE_AREA_STYLE_ID = 'dshmobile-safe-area-style';
        const SAFE_AREA_CSS = `
          :root { --dsh-frame-overlay-top: calc(var(--dshm-safe-top, env(safe-area-inset-top, 0px)) + 20px); }
          html, body { box-sizing: border-box; }
          body { padding-block-start: var(--dshm-safe-top, env(safe-area-inset-top, 0px)); padding-block-end: var(--dshm-safe-bottom, env(safe-area-inset-bottom, 0px)); }
          @media (max-width: 767px) { [data-shortcut-modal="settings"][aria-modal="true"] { box-sizing: border-box; padding-block-start: var(--dshm-safe-top, env(safe-area-inset-top, 0px)); padding-block-end: var(--dshm-safe-bottom, env(safe-area-inset-bottom, 0px)); } }
          body > [role="dialog"][aria-modal="true"] { box-sizing: border-box; padding-block-start: var(--dshm-safe-top, env(safe-area-inset-top, 0px)); padding-block-end: var(--dshm-safe-bottom, env(safe-area-inset-bottom, 0px)); }
        `;
        const removeSafeAreaStyleNodes = () => {
          const removed = [];
          try {
            if (typeof document.querySelectorAll === 'function') {
              for (const node of Array.from(document.querySelectorAll(`#${SAFE_AREA_STYLE_ID}`))) removed.push(node);
            }
          } catch (e) { /* 忽略查询异常 */ }
          try {
            if (!removed.length && typeof document.getElementById === 'function') {
              const node = document.getElementById(SAFE_AREA_STYLE_ID);
              if (node) removed.push(node);
            }
          } catch (e) { /* 忽略查询异常 */ }
          for (const node of removed) {
            try {
              if (node && node.parentNode) node.parentNode.removeChild(node);
              else if (node && typeof node.remove === 'function') node.remove();
            } catch (e) { /* 忽略清理异常 */ }
          }
        };
        removeSafeAreaStyleNodes();
        let safeAreaStyle = null;
        try {
          const mountNode = document.head || document.documentElement;
          if (mountNode && typeof document.createElement === 'function' && typeof mountNode.appendChild === 'function') {
            safeAreaStyle = document.createElement('style');
            safeAreaStyle.id = SAFE_AREA_STYLE_ID;
            safeAreaStyle.textContent = SAFE_AREA_CSS;
            mountNode.appendChild(safeAreaStyle);
          }
        } catch (e) { safeAreaStyle = null; }
        onDispose(() => {
          try {
            if (safeAreaStyle && safeAreaStyle.parentNode) safeAreaStyle.parentNode.removeChild(safeAreaStyle);
            else if (safeAreaStyle && typeof safeAreaStyle.remove === 'function') safeAreaStyle.remove();
          } catch (e) { /* 忽略清理异常 */ }
          try {
            const rootStyle = document.documentElement?.style;
            if (rootStyle && typeof rootStyle.removeProperty === 'function') {
              rootStyle.removeProperty('--dshm-safe-top');
              rootStyle.removeProperty('--dshm-safe-bottom');
            }
          } catch (e) { /* 忽略清理异常 */ }
        });
        const clampSafePx = (value) => {
          const n = Number(value);
          return Number.isFinite(n) && n > 0 ? Math.min(128, Math.round(n)) : 0;
        };
        const applySafeAreaVars = (topPx, bottomPx) => {
          const rootStyle = document.documentElement?.style;
          if (!rootStyle || typeof rootStyle.setProperty !== 'function') return;
          rootStyle.setProperty('--dshm-safe-top', `${clampSafePx(topPx)}px`);
          rootStyle.setProperty('--dshm-safe-bottom', `${clampSafePx(bottomPx)}px`);
        };
        applySafeAreaSnapshot = applySafeAreaVars;
        onDispose(() => { applySafeAreaSnapshot = noop; });
        const syncSafeArea = async () => {
          if (disposed) return;
          try {
            const r = await call('/__dshmobile/host/state', 'GET');
            if (disposed || !r || !r.ok || !isObject(r.data)) return;
            applySafeAreaVars(r.data.safeAreaTopCssPx, r.data.safeAreaBottomCssPx);
          } catch (e) { /* 静默保留 env 安全区兜底 */ }
        };
        let safeAreaSyncTimer = null;
        let disposedSafeArea = false;
        const scheduleSafeAreaSync = () => {
          if (disposed || disposedSafeArea) return;
          if (typeof setTimeout !== 'function') { syncSafeArea().catch(noop); return; }
          if (safeAreaSyncTimer !== null) clearTimeout(safeAreaSyncTimer);
          safeAreaSyncTimer = setTimeout(() => {
            safeAreaSyncTimer = null;
            if (!disposed && !disposedSafeArea) syncSafeArea().catch(noop);
          }, 120);
        };
        const onResize = () => scheduleSafeAreaSync();
        const onOrientationChange = () => scheduleSafeAreaSync();
        const onVisibilityChange = () => {
          if (document.visibilityState === undefined || document.visibilityState === 'visible') scheduleSafeAreaSync();
        };
        let windowListenersBound = false;
        if (typeof window.addEventListener === 'function' && typeof window.removeEventListener === 'function') {
          window.addEventListener('resize', onResize);
          window.addEventListener('orientationchange', onOrientationChange);
          windowListenersBound = true;
        }
        let documentListenerBound = false;
        if (typeof document.addEventListener === 'function' && typeof document.removeEventListener === 'function') {
          document.addEventListener('visibilitychange', onVisibilityChange);
          documentListenerBound = true;
        }
        onDispose(() => {
          disposedSafeArea = true;
          if (safeAreaSyncTimer !== null) {
            if (typeof clearTimeout === 'function') clearTimeout(safeAreaSyncTimer);
            safeAreaSyncTimer = null;
          }
          if (windowListenersBound) {
            window.removeEventListener('resize', onResize);
            window.removeEventListener('orientationchange', onOrientationChange);
          }
          if (documentListenerBound) document.removeEventListener('visibilitychange', onVisibilityChange);
        });
        syncSafeArea().catch(noop);
      };
      try {
        register('settings.section', { id: 'dshmobile-android-host', order: 85, label: () => '应用与手机' }, HostSettingsSection);
        register('sidebar.right.tab.files.actions', { id: 'dshmobile-workspace-android' }, WorkspaceActions);
        installBackGestureGuard();
        installSafeAreaSync();
      } catch (e) { dispose(); return noop; }
      ctx.effect?.(() => dispose);
      return dispose;
    }
    exports.inject = ['slots'];
    exports.apply = apply;
    return module.exports;
  }
});
