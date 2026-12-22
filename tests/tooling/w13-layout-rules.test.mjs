import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import vm from 'node:vm';

const 文件地址 = 相对路径 => new URL(相对路径, import.meta.url);

const 客户端源码 = readFileSync(
  文件地址('../../src/DshMobile.Runtime/Plugins/Responsive/client.js'),
  'utf8'
);
const 布局向量 = JSON.parse(
  readFileSync(文件地址('../TestVectors/web-plugin-layout.json'), 'utf8')
);
const 插件样本 = readFileSync(
  文件地址('../fixtures/webui/plugin-compat.html'),
  'utf8'
);
const 历史面板样本 = readFileSync(
  文件地址('../fixtures/webui/mobile-panel.html'),
  'utf8'
);
const 布局脚本源码 = readFileSync(
  文件地址('../../tooling/check-plugin-layout.mjs'),
  'utf8'
);
const 生命周期测试源码 = readFileSync(
  文件地址('./responsive-plugin-lifecycle.test.mjs'),
  'utf8'
);
const 免费模型脚本源码 = readFileSync(
  文件地址('../../tooling/check-opencode-free.mjs'),
  'utf8'
);

/**
 * 在受限的 node:vm 沙箱中挂载响应式客户端，记录每个独立 style 规则节点。
 * 不提供 MutationObserver 与 visualViewport，使两个观察器直接降级为无操作。
 */
function 创建样式挂载环境(启用免费模型 = false) {
  const 来源 = 启用免费模型
    ? 客户端源码.replace('const verifiedFreeModels = false;', 'const verifiedFreeModels = true;')
    : 客户端源码;

  const 样式节点表 = new Map();
  const 基础页面哨兵 = { 属性被改动: false };

  function 创建样式节点() {
    const 节点 = {
      tagName: 'STYLE',
      id: '',
      textContent: '',
      disabled: false,
      remove() {
        if (!样式节点表.has(this.id)) return;
        样式节点表.get(this.id).delete(this);
        if (样式节点表.get(this.id).size === 0) 样式节点表.delete(this.id);
      }
    };
    return 节点;
  }

  const document = {
    body: {},
    head: {
      appendChild(节点) {
        const 集合 = 样式节点表.get(节点.id) ?? new Set();
        集合.add(节点);
        样式节点表.set(节点.id, 集合);
        return 节点;
      }
    },
    getElementById(id) {
      const 集合 = 样式节点表.get(id);
      return 集合 ? 集合.values().next().value ?? null : null;
    },
    createElement(标签) {
      assert.equal(标签, 'style');
      return 创建样式节点();
    }
  };

  let 模块定义;
  const window对象 = {
    location: { hostname: '127.0.0.1' },
    __ModuleLoader__: {
      load: 定义 => {
        模块定义 = 定义;
      }
    }
  };
  window对象.top = window对象;

  const 沙箱 = {
    window: window对象,
    document,
    console: { info() {} },
    AbortController,
    requestAnimationFrame: () => 1,
    cancelAnimationFrame() {},
    setTimeout: () => 1,
    clearTimeout() {}
  };

  vm.runInNewContext(来源, 沙箱);
  assert.equal(模块定义.id, 'dshmobile-web-responsive');

  function 挂载() {
    let 清理函数;
    模块定义.factory().apply({
      effect: 回调 => {
        清理函数 = 回调();
      }
    });
    assert.equal(typeof 清理函数, 'function');
    return 清理函数;
  }

  function 取规则节点(id) {
    const 集合 = 样式节点表.get('dshmobile-web-responsive-' + id);
    assert.ok(集合 && 集合.size === 1, '应存在唯一的规则节点: ' + id);
    return 集合.values().next().value;
  }

  function 样式数量() {
    let 总数 = 0;
    for (const 集合 of 样式节点表.values()) 总数 += 集合.size;
    return 总数;
  }

  return { 样式节点表, 基础页面哨兵, 挂载, 取规则节点, 样式数量 };
}

/**
 * 纯函数形式的根页面溢出判定合同。
 * 根节点超出 1px 即视为根溢出；块内元素仅在 overflow-x: auto 时允许局部横向滚动。
 */
function 判定根溢出(viewportWidth, rootScrollWidth) {
  return Math.max(0, rootScrollWidth - viewportWidth) <= 1;
}

function 判定块内横向滚动({ blockScrollWidth, blockClientWidth, overflowX }) {
  const 存在超出内容 = blockScrollWidth > blockClientWidth;
  const 允许块内滚动 = overflowX === 'auto' || overflowX === 'scroll';
  const 可达最右端 = 允许块内滚动 && 存在超出内容;
  const 最大滚动距离 = 可达最右端 ? blockScrollWidth - blockClientWidth : 0;
  return { 存在超出内容, 可达最右端, 最大滚动距离 };
}

test('W13-04 static guardrails prohibit global hidden overflow, full-page zoom, setInterval, and session hijacking in client.js', () => {
  // 1) 禁止全局 html/body 规则；所有 body 选择器都必须位于 verifiedFreeModels 条件块内。
  assert.doesNotMatch(客户端源码, /(^|[\s}])html\s*[{,]/, '不应出现全局 html 规则');
  assert.doesNotMatch(客户端源码, /(^|[\s}])html\s*,\s*body\s*[{]/, '不应出现 html, body 联合规则');
  assert.doesNotMatch(客户端源码, /(^|[\s}])body\s*\{/, '不应出现未限定的全局 body 规则');

  const 条件块起点 = 客户端源码.indexOf('if (verifiedFreeModels) {');
  const 条件块终点 = 客户端源码.indexOf('function mountRule');
  assert.ok(条件块起点 >= 0 && 条件块终点 > 条件块起点, '应保留 verifiedFreeModels 条件块');
  const 条件块正文 = 客户端源码.slice(条件块起点, 条件块终点);

  let 搜索位置 = 0;
  const body选择器列表 = [];
  while ((搜索位置 = 客户端源码.indexOf('body >', 搜索位置)) >= 0) {
    body选择器列表.push(搜索位置);
    搜索位置 += 'body >'.length;
  }
  assert.ok(body选择器列表.length > 0, '应存在受条件保护的 body > .ozf-* 选择器');
  for (const 位置 of body选择器列表) {
    assert.ok(
      位置 >= 条件块起点 && 位置 < 条件块终点,
      'body 选择器必须限定在 verifiedFreeModels 条件块内'
    );
    const 行尾 = 客户端源码.indexOf('\n', 位置);
    const 选择器行 = 客户端源码.slice(位置, 行尾);
    assert.match(
      选择器行,
      /^body > (aside\.ozf-drawer|button\.ozf-launcher|\.ozf-auth-overlay|\.ozf-overlay)/,
      '只允许作用域限定的 ozf 选择器: ' + 选择器行
    );
  }
  assert.match(条件块正文, /pluginRules\.openCodeFree\s*=/, 'openCodeFree 规则应位于条件块内');

  // 2) 禁止全局隐藏滚动、整页缩放、定时轮询、强制覆盖与外部导入。
  assert.doesNotMatch(客户端源码, /overflow(?:-[xy])?\s*:\s*hidden\b/, '不应出现 overflow: hidden 或 overflow-x: hidden');
  assert.doesNotMatch(客户端源码, /zoom\s*:/, '不应出现整页 zoom 缩放');
  assert.doesNotMatch(客户端源码, /transform\s*:\s*scale/, '不应出现整页 transform: scale');
  assert.doesNotMatch(客户端源码, /setInterval/, '不应出现 setInterval 定时扫描');
  assert.doesNotMatch(客户端源码, /!important/, '不应使用 !important 覆盖');
  assert.doesNotMatch(客户端源码, /@import/, '不应使用 @import');
  assert.doesNotMatch(客户端源码, /history\.pushState/, '不应替换路由历史');
  assert.doesNotMatch(客户端源码, /sendMessage/, '不应注入消息发送逻辑');
  assert.doesNotMatch(客户端源码, /fetch\s*\(/, '不应拦截或替换 fetch');

  // 3) 唯一的 overflow-x: auto 仅用于 content 规则中的块内 pre/table 滚动。
  const overflowX匹配 = 客户端源码.match(/overflow-x\s*:\s*auto\s*;/g) ?? [];
  assert.equal(overflowX匹配.length, 1, 'overflow-x: auto 在 client.js 中应唯一');
  const content规则起点 = 客户端源码.indexOf('content: `');
  const content规则终点 = 客户端源码.indexOf('install: `');
  assert.ok(content规则起点 >= 0 && content规则终点 > content规则起点, 'content 规则应位于 pluginRules 中');
  const content规则正文 = 客户端源码.slice(content规则起点, content规则终点);
  assert.ok(content规则正文.includes('overflow-x: auto;'), 'overflow-x: auto 应位于 content 规则内');
  assert.match(
    content规则正文,
    /:is\(pre,\s*table\)\s*\{[\s\S]*?overflow-x:\s*auto;/,
    'overflow-x: auto 应只作用于 pre, table'
  );
  assert.match(
    content规则正文,
    /:is\(\[data-plugin-panel\] \[data-plugin-config\],\s*\[data-cordis-business-view\]\)/,
    '块内滚动应限定在插件配置与 Cordis 业务视图'
  );

  // 4) 两个观察器按帧合并测量，并在退出时完整清理。
  const 编辑器观察器起点 = 客户端源码.indexOf('function observeComposer()');
  const 视口观察器起点 = 客户端源码.indexOf('function observeViewport()');
  const 规则表起点 = 客户端源码.indexOf('const pluginRules =');
  assert.ok(编辑器观察器起点 >= 0 && 视口观察器起点 > 编辑器观察器起点 && 规则表起点 > 视口观察器起点);
  const 编辑器观察器正文 = 客户端源码.slice(编辑器观察器起点, 视口观察器起点);
  const 视口观察器正文 = 客户端源码.slice(视口观察器起点, 规则表起点);

  assert.match(编辑器观察器正文, /function schedule\(\)\s*\{\s*if \(!stopped && !frame\) frame = requestAnimationFrame\(check\);/, '编辑器观察器应防重入并按帧合并');
  assert.match(编辑器观察器正文, /observer\.disconnect\(\)/, '退出时应断开突变观察器');
  assert.match(编辑器观察器正文, /change\?\.disconnect\(\)/, '退出时应断开编辑器突变观察器');
  assert.match(编辑器观察器正文, /events\.abort\(\)/, '退出时应中止事件监听');
  assert.match(编辑器观察器正文, /cancelAnimationFrame\(frame\)/, '退出时应取消排队动画帧');
  assert.match(编辑器观察器正文, /clearTimeout\(timeout\)/, '退出时应清理超时定时器');
  assert.match(编辑器观察器正文, /timeout = setTimeout\(stop, 45000\)/, '应带有一次性超时兜底停止');
  assert.doesNotMatch(编辑器观察器正文, /setInterval/, '编辑器观察器不应轮询');

  assert.match(视口观察器正文, /function schedule\(\)\s*\{\s*if \(!frame\) frame = requestAnimationFrame\(measure\);/, '视口观察器应防重入并按帧合并');
  assert.match(视口观察器正文, /events\.abort\(\)/, '视口观察器清理应中止监听');
  assert.match(视口观察器正文, /cancelAnimationFrame\(frame\)/, '视口观察器清理应取消动画帧');
  assert.doesNotMatch(视口观察器正文, /setInterval/, '视口观察器不应轮询');
});

test('rule registry maps every W13a, W13b, and W13c rule to scoped media queries and independent sheet disablement', () => {
  // 向量基础约束。
  assert.deepEqual(布局向量.rules, ['manager', 'content', 'install', 'connectors', 'cordis']);
  assert.equal(布局向量.widths[0], 320);
  assert.equal(布局向量.widths.at(-1), 1024);
  assert.deepEqual(布局向量.scales, [100, 130, 200]);
  assert.deepEqual(布局向量.themes, ['light', 'dark']);
  assert.equal(布局向量.target, 48);
  assert.equal(布局向量.mobileMax, 767);

  // 默认变体：v2 + 5 条受管规则，无 openCodeFree。
  const 默认环境 = 创建样式挂载环境(false);
  const 默认清理 = 默认环境.挂载();
  assert.equal(默认环境.样式数量(), 6, '默认变体应挂载 6 个样式节点');
  assert.ok(!默认环境.样式节点表.has('dshmobile-web-responsive-openCodeFree'), '默认变体不应挂载 openCodeFree');

  for (const 规则名 of 布局向量.rules) {
    const 节点 = 默认环境.取规则节点(规则名);
    assert.match(
      节点.textContent,
      /^@media \(max-width: 767px\) \{/,
      '受管规则应以移动端媒体查询限定: ' + 规则名
    );
  }
  const v2 = 默认环境.取规则节点('v2');
  const manager = 默认环境.取规则节点('manager');
  const content = 默认环境.取规则节点('content');
  const install = 默认环境.取规则节点('install');
  const connectors = 默认环境.取规则节点('connectors');
  const cordis = 默认环境.取规则节点('cordis');

  // W13a：长内容与短视口局部滚动。
  assert.match(v2.textContent, /@media \(max-height: 180px\) and \(pointer: coarse\), \(max-height: 180px\) and \(max-width: 767px\)/);
  assert.match(
    v2.textContent,
    /\[data-conversation-content\]\[data-content-phase="hero"\] \[data-composer-card\]:focus-within\s*\{[\s\S]*?overflow-y: auto;/
  );
  assert.match(v2.textContent, /\[data-composer-card\] \[data-input-scroll\]\s*\{[\s\S]*?max-block-size: clamp\(64px, 30dvh, 192px\);/);
  assert.match(content.textContent, /:is\(pre, table\)\s*\{[\s\S]*?overflow-x: auto;[\s\S]*?overscroll-behavior-inline: contain;/);
  assert.match(content.textContent, /overflow-wrap: anywhere;/);
  assert.match(manager.textContent, /\[data-plugin-source\] :is\(dt, dd, code\)[\s\S]*?overflow-wrap: anywhere;/);
  assert.match(manager.textContent, /\[data-plugin-runtime-error\], \[data-client-sync-failure\], \[data-package-meta-error\]\)\s*\{[\s\S]*?overflow-wrap: anywhere;/);

  // W13b：表单、弹窗与详情独立滚动。
  assert.match(manager.textContent, /\[data-plugin-body\]:has\(> :is\(\[data-plugin-item-detail\], \[data-plugin-row-detail\], \[data-plugin-detail\]\)\)\s*\{[\s\S]*?padding-block-end: 0;/);
  assert.match(manager.textContent, /\[data-plugin-body\] > :is\([^)]*\)\s*\{[\s\S]*?overflow-y: auto;[\s\S]*?padding-block-end: 48px;/);
  assert.match(content.textContent, /font-size: max\(16px, 1em\);/);
  assert.match(content.textContent, /scroll-margin-block: 16px;/);
  assert.match(install.textContent, /\[role="dialog"\]\[aria-modal="true"\]/);
  assert.match(install.textContent, /\[role="dialog"\]\[aria-modal="true"\][\s\S]*?overflow-y: auto;/);
  assert.match(install.textContent, /fieldset\[data-install-registry\]/);
  assert.match(install.textContent, /max-block-size: min\(60dvh, 28rem\);/);
  assert.match(install.textContent, /font-size: max\(16px, 1em\);/);
  assert.match(connectors.textContent, /fieldset > div:has\(> span:nth-child\(2\) > input\):has\(> button:last-child\)\s*\{[\s\S]*?grid-template-columns: minmax\(0, 1fr\) auto;/);
  assert.match(connectors.textContent, /min-block-size: 48px;/);

  // W13c：48dp 触摸目标与无 hover 入口。
  assert.match(v2.textContent, /@media \(pointer: coarse\), \(max-width: 600px\)/);
  assert.match(v2.textContent, /button\[role="switch"\]\[aria-checked\][\s\S]*?width: 48px;[\s\S]*?height: 48px;/);
  assert.match(v2.textContent, /border: solid transparent;/);
  assert.match(v2.textContent, /border-width: 14px 6px;/);
  assert.match(v2.textContent, /button\[data-sidebar-opener\],\s*\[data-conversation-header-corner\] button\[aria-label\]:not\(\[role="switch"\]\)\s*\{[\s\S]*?min-inline-size: 48px;[\s\S]*?min-block-size: 48px;[\s\S]*?touch-action: manipulation;/);
  assert.match(manager.textContent, /min-block-size: 48px;/);
  assert.match(content.textContent, /min-block-size: 48px;/);
  assert.match(install.textContent, /min-block-size: 48px;/);
  assert.match(connectors.textContent, /min-block-size: 48px;/);
  assert.match(cordis.textContent, /min-inline-size: 48px;[\s\S]*?min-block-size: 48px;/);

  // 启用变体：额外挂载 openCodeFree，且覆盖授权框、弹窗与 16px 输入框。
  const 启用环境 = 创建样式挂载环境(true);
  const 启用清理 = 启用环境.挂载();
  assert.equal(启用环境.样式数量(), 7, '启用变体应挂载 7 个样式节点');
  const openCodeFree = 启用环境.取规则节点('openCodeFree');
  assert.match(openCodeFree.textContent, /^@media \(max-width: 767px\) \{/);
  assert.match(openCodeFree.textContent, /body > \.ozf-auth-overlay > \.ozf-auth-box\[role="dialog"\],\s*body > \.ozf-overlay > \.ozf-dialog\s*\{[\s\S]*?overflow-y: auto;/);
  assert.match(openCodeFree.textContent, /\.ozf-auth-overlay \.ozf-auth-box input[\s\S]*?font-size: 16px;/);
  assert.match(openCodeFree.textContent, /min-block-size: 48px;/);
  启用清理();
  assert.equal(启用环境.样式数量(), 0, '启用变体清理后样式数应为 0');

  // 逐条关闭单条规则：仅目标规则失效，其余规则与基础页零改动；恢复后重新生效；卸载归零。
  const 内容节点 = 默认环境.取规则节点('content');
  const 安装节点 = 默认环境.取规则节点('install');
  const 其他节点快照 = ['v2', 'manager', 'connectors', 'cordis'].map(id => {
    const 节点 = 默认环境.取规则节点(id);
    return { id, textContent: 节点.textContent, disabled: 节点.disabled };
  });

  内容节点.disabled = true;
  assert.equal(内容节点.disabled, true, 'content 规则应可单独禁用');
  assert.equal(默认环境.样式数量(), 6, '禁用不等于移除');
  for (const 快照 of 其他节点快照) {
    const 当前节点 = 默认环境.取规则节点(快照.id);
    assert.equal(当前节点.disabled, 快照.disabled, '其他规则不应被误禁用: ' + 快照.id);
    assert.equal(当前节点.textContent, 快照.textContent, '其他规则内容不应变化: ' + 快照.id);
  }
  内容节点.disabled = false;
  assert.equal(内容节点.disabled, false, 'content 规则恢复后应重新生效');
  assert.ok(内容节点.textContent.includes('overflow-x: auto;'), '恢复后规则内容应保持完整');

  安装节点.remove();
  assert.ok(!默认环境.样式节点表.has('dshmobile-web-responsive-install'), 'install 规则应被单独移除');
  assert.equal(默认环境.样式数量(), 5, '移除 install 后只应少一个样式节点');
  for (const 快照 of 其他节点快照) {
    const 当前节点 = 默认环境.取规则节点(快照.id);
    assert.equal(当前节点.textContent, 快照.textContent, '移除 install 不应改动其他规则: ' + 快照.id);
  }
  assert.equal(默认环境.基础页面哨兵.属性被改动, false, '基础页面不应被改动');

  默认清理();
  assert.equal(默认环境.样式数量(), 0, '卸载清理后所有样式节点应移除');
});

test('layout fixtures and pure overflow contract cover W13a, W13b, W13c sample structures and check-plugin-layout invariants', () => {
  // plugin-compat.html 覆盖 W13a/b/c 的样本结构。
  const 样本必备片段 = [
    'plugin-compat-v1',
    'data-plugin-source',
    '<code>https://example.invalid/',
    'id="code"',
    'id="table"',
    'id="stream"',
    'id="account"',
    'aria-describedby="err"',
    'role="alert" id="err"',
    'id="key"',
    'id="value" type="password"',
    'id="installer"',
    'id="registry"',
    'id="customSource"',
    'id="unrelated"',
    'id="detailToggle"',
    'id="ownedToggle"',
    'id="draftCard"',
    'id="shortDraft"',
    'data-cordis-approve',
    'src="../../../src/DshMobile.Runtime/Plugins/Responsive/client.js"'
  ];
  for (const 片段 of 样本必备片段) {
    assert.ok(插件样本.includes(片段), 'plugin-compat.html 缺少样本片段: ' + 片段);
  }

  // check-plugin-layout.mjs 的矩阵、逐条禁用、校准与桌面保护断言。
  assert.match(布局脚本源码, /read\('tests\/fixtures\/webui\/plugin-compat\.html'\)/);
  assert.match(布局脚本源码, /assert\.equal\(report\.total, vector\.widths\.length \* vector\.scales\.length \* vector\.themes\.length\)/);
  assert.equal(布局向量.widths.length * 布局向量.scales.length * 布局向量.themes.length, 72, '全矩阵应为 12x3x2=72 组');
  assert.match(布局脚本源码, /rule\.sheet\.disabled = true;/);
  assert.match(布局脚本源码, /rule\.sheet\.disabled = false;/);
  assert.match(布局脚本源码, /reverted === report\.mobile \* vector\.rules\.length/);
  assert.match(布局脚本源码, /calibration\.style\.width = '2000px'/);
  assert.match(布局脚本源码, /verify\(overflow\(\) > 100, 'overflow detector'\)/);
  assert.match(布局脚本源码, /verify\(bounds\('#unrelated'\)\.height === unrelated, 'unrelated modal changed'\)/);
  assert.match(布局脚本源码, /desktop layout changed/);
  assert.match(布局脚本源码, /verify\(overflow\(\) <= 1, 'overflow ' \+ overflow\(\)\)/);
  assert.match(布局脚本源码, /verify\(overflow\(\) <= 1, 'late content ' \+ overflow\(\)\)/);

  // 历史隔离样本 mobile-panel.html 的故意撑宽与根溢出测量。
  assert.ok(历史面板样本.includes('id="defect"'), 'mobile-panel.html 应保留故意撑宽开关');
  assert.ok(历史面板样本.includes('width:1800px'), 'mobile-panel.html 应保留 1800px 撑宽规则');
  assert.ok(历史面板样本.includes('root.scrollWidth - root.clientWidth'), 'mobile-panel.html 应测量根溢出');

  // 纯函数根溢出判定合同。
  assert.equal(判定根溢出(360, 360), true);
  assert.equal(判定根溢出(360, 361), true, '1px 以内溢出差值放行');
  assert.equal(判定根溢出(360, 362), false, '超过 1px 的根溢出应报错');
  assert.equal(判定根溢出(360, 360 + 2000), false, '2000px 校准块导致的根溢出应报错');
  assert.equal(判定根溢出(360, 1800), false, 'mobile-panel 的 1800px 撑宽应报错');

  // 局部 pre/table 在 overflow-x: auto 时允许横向滚动至最右端，不计为根溢出。
  const 局部滚动 = 判定块内横向滚动({ blockScrollWidth: 1200, blockClientWidth: 320, overflowX: 'auto' });
  assert.equal(局部滚动.存在超出内容, true);
  assert.equal(局部滚动.可达最右端, true);
  assert.equal(局部滚动.最大滚动距离, 880);
  const 局部无载荷 = 判定块内横向滚动({ blockScrollWidth: 320, blockClientWidth: 320, overflowX: 'auto' });
  assert.equal(局部无载荷.存在超出内容, false);
  assert.equal(局部无载荷.可达最右端, false);
  const 被禁止的局部滚动 = 判定块内横向滚动({ blockScrollWidth: 1200, blockClientWidth: 320, overflowX: 'visible' });
  assert.equal(被禁止的局部滚动.存在超出内容, true);
  assert.equal(被禁止的局部滚动.可达最右端, false, '非 auto/scroll 时内容溢出应仍算根溢出');
});

test('responsive-plugin-lifecycle and w13-layout fixtures explicitly document unverified mobile-panel and browser-only selectors', () => {
  // check-plugin-layout.mjs 只引用 plugin-compat.html，不引用历史 mobile-panel.html。
  assert.ok(布局脚本源码.includes('tests/fixtures/webui/plugin-compat.html'), '布局脚本应引用 plugin-compat.html');
  assert.ok(!布局脚本源码.includes('mobile-panel.html'), '布局脚本不应引用历史 mobile-panel.html');
  assert.ok(生命周期测试源码.includes('Responsive/client.js'), '生命周期测试应读取 client.js');
  assert.ok(生命周期测试源码.includes('web-plugin-layout.json'), '生命周期测试应读取布局向量');

  // plugin-compat.html 中缺失、仅由浏览器覆盖的选择器，由 client.js 规则持有并显式记录。
  const 仅浏览器覆盖选择器 = [
    'button[data-sidebar-opener]',
    '[data-conversation-header-corner] button[aria-label]:not([role="switch"])',
    '[data-plugin-runtime-error]',
    '[data-package-meta-error]',
    '[data-connector-page]'
  ];
  for (const 选择器 of 仅浏览器覆盖选择器) {
    assert.ok(客户端源码.includes(选择器), 'client.js 应保留浏览器覆盖选择器: ' + 选择器);
  }
  for (const 样本缺失标记 of ['data-sidebar-opener', 'data-conversation-header-corner', 'data-plugin-runtime-error', 'data-package-meta-error', 'data-connector-page']) {
    assert.ok(
      !插件样本.includes(样本缺失标记),
      'plugin-compat.html 目前不包含该选择器，需由 W14/W19 跟踪补充: ' + 样本缺失标记
    );
  }

  // openCodeFree 仍被默认关闭，授权框样本由独立脚本用固定 npm 归档验证，不在 plugin-compat.html 中。
  assert.ok(客户端源码.includes('const verifiedFreeModels = false;'), 'openCodeFree 默认应保持关闭');
  assert.ok(!插件样本.includes('ozf-'), 'plugin-compat.html 不包含 openCodeFree 授权框样本');
  assert.ok(免费模型脚本源码.includes('.ozf-auth-box'), 'openCodeFree 授权框由独立脚本覆盖');
  assert.ok(免费模型脚本源码.includes('verifiedFreeModels = true'), '独立脚本应以启用变体验证 openCodeFree');

  // 历史样本 mobile-panel.html 当前仅由文档记录，不再被脚本或测试引用。
  assert.ok(布局脚本源码.includes('plugin-compat.html'));
  const 文档引用来源 = readFileSync(
    文件地址('../../docs/migration/parity/2026-12-21-webui-consolidated.md'),
    'utf8'
  );
  assert.ok(文档引用来源.includes('mobile-panel.html'), '历史样本引用应仅保留在文档中');
});
