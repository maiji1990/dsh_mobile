/**
 * @dshmobile/sdui-adapters —— Host-only Live SDUI 适配器（ADR-0047）。
 *
 * 只读安全边界：
 * - 不写文件、不读 Session/凭据、不执行 shell；
 * - 不把密钥、token、表单值或原始服务响应写入日志、stateToken 或文档；
 * - 文档只使用既有 9 类 SduiBlockTypes、`sources[].kind = "inline"` 与
 *   `actions[].kind = "live_dispatch"`，schemaVersion / protocolVersion 均为 1；
 * - 任一上游服务缺失或抛错时优雅降级为中性 status_banner，绝不伪造数据。
 *
 * 装载：cordis.patch.yml 的 insert 条目必须带 `inject: [typert]`。Cordis loader 只从 entry
 * options 解析依赖，本文件末尾的 `export const inject` 只对直接 ctx.plugin() 挂载生效。
 */

import { randomUUID } from "node:crypto";
import { createRequire } from "node:module";
import { join } from "node:path";
import { pathToFileURL } from "node:url";

/** Typert Remote 协议包：远程打标与 Service 基类都来自它。 */
const PROTOCOL_PACKAGE = "@deepseek-ai/dsh-typert-protocol";

/** Cordis service key 与 Live wire 命名空间。 */
const SERVICE_KEY = "dshmobileLiveSdui";
const LIVE_NAMESPACE = "dshmobileLiveSdui";

/** SDUI 文档与 Live 信封版本；Host 当前只接受 1。 */
const SCHEMA_VERSION = 1;
const PROTOCOL_VERSION = 1;

/** 当前适配的唯一目标包。 */
const OPENCODE_GO_PACKAGE = "dsh-opencode-go";
const SUPPORTED_PACKAGES = new Set([OPENCODE_GO_PACKAGE]);

/**
 * 账号引用名白名单：上游用随机 32 位十六进制作 `id`（`randomUUID` 去掉连字符），
 * 而 `apiKeyEnv` / 历史手工引用名是 C 标识符形态；两者都必须是路由段可接受的形状。
 */
const ACCOUNT_ROUTE_PATTERN = /^(?:[a-f0-9]{32}|[A-Za-z_][A-Za-z0-9_]*)$/;
const MAX_ACCOUNT_REF_LENGTH = 64;

/** 账号名称（上游 `add.name`）：必填，与账号 id 完全解耦。 */
const MAX_ACCOUNT_NAME_LENGTH = 80;

/** 套餐档位：与上游 `dsh-opencode-go` 的 GO_PLANS 对齐，仅用于界面换算调用次数。 */
const ACCOUNT_PLANS = ["go", "go-plus", "go-teams"];
const DEFAULT_ACCOUNT_PLAN = "go";

/** L4 路由白名单（与 PluginSduiValidator.ValidateLiveRoute 对齐）。 */
const ROUTE_PATTERN = /^\/[A-Za-z0-9/_.-]{0,127}$/;
const MAX_ROUTE_LENGTH = 128;

/** 文档内展示字段的保守长度上限。 */
const MAX_TEXT_LENGTH = 160;
const MAX_STATE_TOKEN_LENGTH = 128;
const MAX_ACCOUNTS = 100;
const MAX_MODELS = 160;

/** 上游服务 key；全部按可选服务读取，缺失时降级。 */
const ACCOUNTS_SERVICE = "opencodeGoAccounts";
const USAGE_SERVICE = "opencodeGoUsage";
const MODELS_SERVICE = "opencodeGoModels";

const STATE_TOKEN_VERSION = "v1";

/**
 * 依赖解析锚点（顺序敏感）。
 *
 * Typert 的 Remote 标记是挂在协议模块实例上的 Symbol，api-gateway 与插件必须共享同一份
 * cordis 与 @deepseek-ai/dsh-typert-protocol 实例，否则 remoteMethods() 读不到标记。
 */
function resolutionAnchors() {
  const anchors = ["/opt/dshapp/runtime"];
  const home = process.env.DSH_HOME;
  if (typeof home === "string" && home.length > 0) anchors.push(join(home, "profiles", "web"));
  anchors.push("/root/projects/.dsh/profiles/web");
  anchors.push(process.cwd());
  return anchors;
}

/** 读取一次底层错误的可读摘要（不泄露路径之外的任何内容）。 */
function errorMessage(error) {
  return error instanceof Error ? error.message : String(error);
}

/**
 * 载入 Typert Remote 协议模块：先按锚点解析，最后回退裸导入。
 * @returns {Promise<{ Remote: Function, TypertRemoteService: Function }>}
 */
async function importProtocol() {
  const failures = [];
  const requireFromAnchor = (anchor) => createRequire(join(anchor, "package.json"));
  for (const anchor of resolutionAnchors()) {
    try {
      const entry = requireFromAnchor(anchor).resolve(PROTOCOL_PACKAGE);
      return await import(pathToFileURL(entry).href);
    } catch (error) {
      failures.push(errorMessage(error));
    }
  }
  try {
    return await import(PROTOCOL_PACKAGE);
  } catch (error) {
    failures.push(errorMessage(error));
  }
  throw new Error(`sdui-adapters: cannot resolve ${PROTOCOL_PACKAGE} (${failures.join("; ")})`);
}

/** 读取一个可选 Cordis 服务；任何异常都视为不可用。 */
function getService(context, serviceKey) {
  try {
    const service = context.get(serviceKey, true);
    return service !== null && typeof service === "object" ? service : null;
  } catch {
    return null;
  }
}

/** 上游 RemoteResult / 网关包装的轻量兼容：只解包明确的成功外壳。 */
function unwrapResult(value) {
  if (value !== null && typeof value === "object" && !Array.isArray(value)) {
    if (value.ok === true && "value" in value) return unwrapResult(value.value);
    if (value.success === true && "value" in value) return unwrapResult(value.value);
  }
  return value;
}

/** 去除控制字符并按展示上限截断；非字符串返回空串。 */
function safeText(value, maxLength = MAX_TEXT_LENGTH) {
  if (typeof value !== "string") return "";
  const trimmed = value.trim();
  if (trimmed.length === 0) return "";
  for (let index = 0; index < trimmed.length; index++) {
    const code = trimmed.charCodeAt(index);
    if (code < 0x20 || code === 0x7f) return "";
  }
  return trimmed.length > maxLength ? trimmed.slice(0, maxLength) : trimmed;
}

/** 只接受有限数字；其余按缺失处理。 */
function finiteNumber(value) {
  return typeof value === "number" && Number.isFinite(value) ? value : null;
}

/** 账号标识白名单校验：不合法时返回 null，绝不把原始值拼进路由。 */
function safeAccountRef(value) {
  if (typeof value !== "string") return null;
  const ref = value.trim();
  if (ref.length === 0 || ref.length > MAX_ACCOUNT_REF_LENGTH) return null;
  return ACCOUNT_ROUTE_PATTERN.test(ref) ? ref : null;
}

/** Live 路由白名单校验：同时拒绝 `..`、空白与控制字符。 */
function isValidRoute(route) {
  if (typeof route !== "string" || route.length === 0 || route.length > MAX_ROUTE_LENGTH) return false;
  if (!ROUTE_PATTERN.test(route) || route.includes("..")) return false;
  for (const character of route) {
    if (character.trim().length === 0) return false;
  }
  return true;
}

/** 解析当前适配支持的两类路由；其它路由 fail-closed。 */
function parseRoute(route) {
  if (route === "/") return { kind: "root" };
  const match = /^\/accounts\/([A-Za-z0-9_]{1,64})$/.exec(route);
  if (match !== null) {
    const ref = safeAccountRef(match[1]);
    if (ref !== null) return { kind: "account", ref };
  }
  return { kind: "unknown" };
}

/** 稳定 FNV-1a 路由指纹，仅用于生成不透明令牌，不编码任何敏感信息。 */
function routeFingerprint(route) {
  let hash = 0x811c9dc5;
  for (let index = 0; index < route.length; index++) {
    hash ^= route.charCodeAt(index);
    hash = Math.imul(hash, 0x01000193);
  }
  return hash >>> 0;
}

/** 每个 adapter 实例一份的轻量内存令牌表；路由栈中的旧令牌仍可匹配。 */
function createTokenStore() {
  let version = 0;
  const tokensByRoute = new Map();

  return {
    issue(route) {
      version += 1;
      const token = `${STATE_TOKEN_VERSION}.${version.toString(36)}.${routeFingerprint(route).toString(36)}`;
      tokensByRoute.set(route, token);
      return token.length > MAX_STATE_TOKEN_LENGTH ? token.slice(0, MAX_STATE_TOKEN_LENGTH) : token;
    },
    matches(route, token) {
      if (typeof token !== "string" || token.length === 0 || token.length > MAX_STATE_TOKEN_LENGTH) {
        return false;
      }
      return tokensByRoute.get(route) === token;
    },
    invalidate() {
      version += 1;
      tokensByRoute.clear();
    },
  };
}

/** 规范化 usage window；不合法时返回 null。 */
function normalizeUsageWindow(window) {
  if (window === null || typeof window !== "object") return null;
  return {
    status: safeText(window.status, 32),
    percent: finiteNumber(window.percent),
    resetsAt: safeText(window.resetsAt, 64),
  };
}

/** 规范化 GoUsage；仅保留可展示字段。 */
function normalizeUsage(rawValue) {
  const value = unwrapResult(rawValue);
  if (value === null || typeof value !== "object" || Array.isArray(value)) return null;
  const rolling = normalizeUsageWindow(value.rolling);
  const weekly = normalizeUsageWindow(value.weekly);
  const monthly = normalizeUsageWindow(value.monthly);
  if (rolling === null && weekly === null && monthly === null) return null;
  return {
    source: safeText(value.source, 32),
    rolling,
    weekly,
    monthly,
  };
}

/** 规范化账号列表；绝不保留密钥、token 或任意原始对象。 */
function normalizeAccounts(rawValue) {
  const value = unwrapResult(rawValue);
  const list = Array.isArray(value)
    ? value
    : (value !== null && typeof value === "object" && Array.isArray(value.accounts)
      ? value.accounts
      : (value !== null && typeof value === "object" && Array.isArray(value.items) ? value.items : null));
  if (list === null) return null;

  const accounts = [];
  for (const candidate of list) {
    if (candidate === null || typeof candidate !== "object" || Array.isArray(candidate)) continue;
    // 优先 apiKeyEnv：上游 `remove` / 用量读取都按它定位账号，id 只用于展示与路由。
    const ref = safeAccountRef(candidate.apiKeyEnv ?? candidate.ref ?? candidate.id ?? candidate.accountRef);
    if (ref === null) continue;
    const name = safeText(candidate.name ?? candidate.label ?? ref, 80) || ref;
    const status = safeText(candidate.status ?? candidate.state, 32) ||
      (candidate.enabled === false || candidate.active === false ? "已停用" : "可用");
    accounts.push({ ref, name, status });
    if (accounts.length >= MAX_ACCOUNTS) break;
  }
  return accounts;
}

/** 规范化模型目录；只保留公开展示字段。 */
function normalizeModels(rawValue) {
  const value = unwrapResult(rawValue);
  const list = Array.isArray(value)
    ? value
    : (value !== null && typeof value === "object" && Array.isArray(value.models) ? value.models : null);
  if (list === null) return null;

  const models = [];
  for (const candidate of list) {
    if (candidate === null || typeof candidate !== "object" || Array.isArray(candidate)) continue;
    const id = safeText(candidate.id ?? candidate.name, 120);
    if (id.length === 0) continue;
    models.push({
      id,
      name: safeText(candidate.name, 120),
      source: safeText(candidate.source, 24),
      deprecated: candidate.deprecated === true,
    });
    if (models.length >= MAX_MODELS) break;
  }
  return models;
}

/** 尝试账号服务的只读方法；任一方法抛错即整体降级，不再尝试别的入口。 */
async function readAccounts(accountsService) {
  if (accountsService === null) return null;

  try {
    if (Array.isArray(accountsService.accounts)) {
      return normalizeAccounts(accountsService.accounts);
    }

    for (const method of ["list", "listAccounts", "readAccounts", "snapshot"]) {
      if (typeof accountsService[method] !== "function") continue;
      return normalizeAccounts(await accountsService[method]());
    }
  } catch {
    return null;
  }
  return null;
}

/** 读取总用量或单账号用量；服务缺失/抛错/形状不可识别都按不可用处理。 */
async function readUsage(usageService, accountRef) {
  if (usageService === null) return null;
  try {
    const raw = accountRef === undefined
      ? await usageService.read()
      : await usageService.readAccount(accountRef);
    return normalizeUsage(raw);
  } catch {
    return null;
  }
}

/** 读取模型目录；服务缺失/抛错/形状不可识别都按不可用处理。 */
async function readModels(modelsService) {
  if (modelsService === null) return null;
  try {
    return normalizeModels(await modelsService.read());
  } catch {
    return null;
  }
}

/**
 * 写账号命令。只接受服务返回的明确成功值；`rejected` / `unknown` / 不可识别结果
 * 一律按失败返回，绝不假装写入成功。
 */
async function executeAccountCommand(accountsService, command) {
  if (accountsService === null || typeof accountsService.execute !== "function") {
    return { ok: false, message: "账号服务不可用，未做任何更改。" };
  }

  try {
    const result = unwrapResult(await accountsService.execute(command));
    if (result === "applied") return { ok: true };
    if (result !== null && typeof result === "object" && !Array.isArray(result)) {
      if (result.status === "applied" || result.ok === true) return { ok: true };
      if (result.status === "rejected" || result.status === "unknown" || result.ok === false) {
        return { ok: false, message: "账号服务拒绝了本次操作。" };
      }
    }
    return { ok: false, message: "账号服务未返回可识别的结果，未确认写入成功。" };
  } catch {
    return { ok: false, message: "账号服务调用失败，未确认写入成功。" };
  }
}

/** 构造 inline 数据源；data 永远是对象，避免 Host 因缺少 data 而整份拒绝。 */
function inlineSource(data) {
  return {
    id: "live",
    kind: "inline",
    autoLoad: true,
    data,
  };
}

/** 构造 SDUI v1 根文档；调用方负责只传入白名单区块与动作。 */
function createDocument(pkg, title, data, actions, tabs) {
  return {
    schemaVersion: SCHEMA_VERSION,
    pluginPackage: pkg,
    pluginVersion: "0.1.0",
    title,
    sources: [inlineSource(data)],
    actions,
    tabs,
  };
}

/** 构造一屏 Live 响应信封；令牌只由内存表签发。 */
function createScreen(route, title, document, stateToken) {
  return {
    protocolVersion: PROTOCOL_VERSION,
    route,
    title,
    stateToken,
    document,
  };
}

/** 用量页签/详情的 metric_grid + quota_bar 组；没有可展示百分比时给出中性空态。 */
function usageBlocks(usage) {
  if (usage === null) {
    return [{
      type: "status_banner",
      tone: "neutral",
      title: "用量暂不可用",
      subtitle: "用量服务未激活或未返回可识别结果；稍后重试即可。",
    }];
  }

  const blocks = [];
  const windows = [
    ["rolling", "滚动窗口"],
    ["weekly", "本周额度"],
    ["monthly", "本月额度"],
  ];

  const metrics = [];
  for (const [key, label] of windows) {
    const window = usage[key];
    if (window === null || window === undefined || window.percent === null) continue;
    metrics.push({
      label: `${label}使用率`,
      valueBind: `sources.live.usage.${key}.percent`,
      unit: "%",
      format: "number",
    });
  }
  if (metrics.length > 0) {
    blocks.push({ type: "metric_grid", title: "用量概览", items: metrics });
  }

  for (const [key, label] of windows) {
    const window = usage[key];
    if (window === null || window === undefined || window.percent === null) continue;
    blocks.push({
      type: "quota_bar",
      label,
      percentBind: `sources.live.usage.${key}.percent`,
      statusBind: `sources.live.usage.${key}.status`,
      resetAtBind: `sources.live.usage.${key}.resetsAt`,
    });
  }

  if (usage.source.length > 0) {
    blocks.push({
      type: "key_value_list",
      title: "用量来源",
      items: [{ label: "数据来源", valueBind: "sources.live.usage.source" }],
    });
  }

  if (blocks.length === 0) {
    blocks.push({
      type: "status_banner",
      tone: "neutral",
      title: "用量暂不可用",
      subtitle: "用量服务没有返回可展示的窗口数据。",
    });
  }
  return blocks;
}

/** 根路由文档：账号 / 用量 / 模型三个页签。 */
function buildRootDocument(pkg, accounts, usage, models, accountsServiceAvailable) {
  const actions = [
    {
      id: "open_add_form",
      kind: "open_form",
      title: "新增 OpenCode Go 账号",
      // 与上游 add-account 表单对齐：名称 + API Key + 套餐。账号 id 由服务端随机生成，
      // 绝不能把用户输入当 id（ADR-0047 决策 5 的契约）。
      fields: [
        {
          key: "name",
          label: "名称",
          type: "text",
          required: true,
          maxLength: MAX_ACCOUNT_NAME_LENGTH,
          placeholder: "账号显示名称，例如 主力号",
        },
        {
          key: "apiKey",
          label: "API Key",
          type: "secret_input",
          required: true,
          maxLength: 512,
          placeholder: "仅本次提交使用，不会回显",
        },
        {
          key: "plan",
          label: "套餐",
          type: "select",
          required: false,
          defaultValue: DEFAULT_ACCOUNT_PLAN,
          options: [
            { value: "go", label: "Go ($10)" },
            { value: "go-plus", label: "Go Plus ($40)" },
            { value: "go-teams", label: "Go Teams ($20)" },
          ],
        },
      ],
      submitAction: "add_account",
    },
    { id: "add_account", kind: "live_dispatch" },
    { id: "probe_models", kind: "live_dispatch" },
  ];

  // 上游 opencodeGoAccounts 没有公开列表接口，readAccounts 返回 null 是正常降级：
  // 服务在但无列表时，仍允许新增账号，并在成功后直接进入 /accounts/<ref> 详情。
  const accountsListUnavailable = accounts === null;
  const accountsServiceMissing = accountsServiceAvailable !== true;
  const accountsAvailable = !accountsListUnavailable;

  const accountsBlocks = [{
    type: "status_banner",
    tone: accountsAvailable ? "info" : "neutral",
    title: accountsServiceMissing
      ? "账号服务暂不可用"
      : (accountsListUnavailable ? "账号列表暂不可用" : "OpenCode Go 账号"),
    subtitle: accountsServiceMissing
      ? "未读取到活跃账号服务；仍可尝试新增账号，失败时会如实提示。"
      : (accountsListUnavailable
        ? "当前账号服务未暴露公开列表接口；仍可新增账号，提交后将进入该账号详情页。"
        : "可新增账号，或进入单账号详情查看用量。"),
  }];

  if (accounts !== null) {
    accountsBlocks.push({
      type: "list_section",
      title: "账号",
      itemsBind: "sources.live.accounts",
      itemTitleBind: "item.name",
      itemSubtitleBind: "item.ref",
      itemBadgeBind: "item.status",
      emptyText: "暂无账号",
      itemActions: [{ label: "详情", actionId: "open_detail", style: "text" }],
    });
    actions.push({
      id: "open_detail",
      kind: "live_dispatch",
      payloadTemplate: { ref: { $bind: "item.ref" } },
    });
  }
  accountsBlocks.push({
    type: "action_bar",
    actions: [{ label: "新增账号", actionId: "open_add_form", style: "primary" }],
  });

  const modelsBlocks = [];
  if (models === null) {
    modelsBlocks.push({
      type: "status_banner",
      tone: "neutral",
      title: "模型列表暂不可用",
      subtitle: "模型服务未激活或未返回可识别目录；可尝试重新探测。",
    });
  } else {
    modelsBlocks.push({
      type: "list_section",
      title: "模型",
      itemsBind: "sources.live.models",
      itemTitleBind: "item.id",
      itemSubtitleBind: "item.name",
      itemBadgeBind: "item.source",
      emptyText: "暂无可展示模型",
    });
  }
  modelsBlocks.push({
    type: "action_bar",
    actions: [{ label: "重新探测模型", actionId: "probe_models", style: "text" }],
  });

  const data = {
    route: "/",
    accounts: accounts ?? [],
    accountsAvailable,
    usage,
    models: models ?? [],
    modelsAvailable: models !== null,
  };

  return createDocument(pkg, "OpenCode Go", data, actions, [
    { id: "accounts", label: "账号", blocks: accountsBlocks },
    { id: "usage", label: "用量", blocks: usageBlocks(usage) },
    { id: "models", label: "模型", blocks: modelsBlocks },
  ]);
}

/** 详情路由文档：单账号元信息 + 用量 + 返回/删除动作。 */
function buildAccountDocument(pkg, ref, account, usage) {
  const displayName = account?.name || ref;
  const displayStatus = account?.status || "未知";
  const blocks = [];

  if (account === null) {
    blocks.push({
      type: "status_banner",
      tone: "neutral",
      title: "账号详情暂不完整",
      subtitle: "账号服务未返回该账号的元信息；以下仅展示路由中的账号标识。",
    });
  }

  blocks.push({
    type: "key_value_list",
    title: "账号",
    items: [
      { label: "账号标识", valueBind: "sources.live.account.ref", monospace: true },
      { label: "显示名称", valueBind: "sources.live.account.name" },
      { label: "状态", valueBind: "sources.live.account.status" },
    ],
  });

  blocks.push(...usageBlocks(usage));
  blocks.push({
    type: "action_bar",
    actions: [
      { label: "返回", actionId: "back_to_list", style: "text" },
      {
        label: "删除账号",
        actionId: "remove_account",
        style: "danger",
        confirm: true,
        confirmTitle: "删除账号",
        confirmMessage: "将调用账号服务删除该账号，此操作不可撤销。",
      },
    ],
  });

  const actions = [
    { id: "back_to_list", kind: "live_dispatch" },
    { id: "remove_account", kind: "live_dispatch" },
  ];
  const data = {
    route: `/accounts/${ref}`,
    account: {
      ref,
      name: displayName,
      status: displayStatus,
    },
    usage,
  };

  return createDocument(pkg, displayName, data, actions, [
    { id: "account", label: "账号", blocks },
  ]);
}

/**
 * 校验并执行新增账号；密钥只在本次调用栈内使用，绝不回显或记录。
 *
 * 刻意做成模块级纯函数而不是 Service 的私有方法：`dsh-api-gateway` 用
 * `receiverContext.extend({ invocation }).get(descriptor.service)` 拿到的 Cordis 可追踪
 * 代理作为 `Reflect.apply` 的 this；ES2022 私有（hash 前缀）成员在 Proxy 接收者上会抛
 * `TypeError`，被网关归为 `gateway/internal`（对外表现为 Unsupported）。这里只依赖
 * 显式传入的 tokenStore，`this` 不再参与，因此对任何代理接收者都安全。
 * @param {{invalidate: () => void}} tokenStore 当前 Service 的并发令牌存储。
 * @param {object|null} accountsService 账号服务；不可用时如实失败。
 * @param {object} values 动作载荷。
 * @returns {Promise<object>} SDUI 动作结果。
 */
async function addAccount(tokenStore, accountsService, values) {
  const name = typeof values.name === "string" ? values.name.trim() : "";
  const apiKey = typeof values.apiKey === "string" ? values.apiKey : "";
  const plan = ACCOUNT_PLANS.includes(values.plan) ? values.plan : DEFAULT_ACCOUNT_PLAN;
  const fieldErrors = {};

  if (name.length === 0 || name.length > MAX_ACCOUNT_NAME_LENGTH ||
      [...name].some((character) => {
        const code = character.charCodeAt(0);
        return code < 0x20 || code === 0x7f;
      })) {
    fieldErrors.name = "名称不能为空、不能超过 80 个字符，也不能包含控制字符。";
  }
  if (apiKey.trim().length === 0) {
    fieldErrors.apiKey = "请输入 API Key。";
  }
  if (Object.keys(fieldErrors).length > 0) {
    return { outcome: "validation_error", message: "请检查表单输入。", fieldErrors };
  }

  // 上游 add-account 的 `id` 是随机 32 位十六进制（randomUUID 去掉连字符），不是用户输入：
  // 名称走 `name`、套餐走 `plan`。把用户填的字符串当 id 会被上游命令解析拒绝。
  const id = randomUUID().replaceAll("-", "");
  const result = await executeAccountCommand(accountsService, {
    kind: "add",
    id,
    name,
    key: apiKey,
    plan,
  });
  if (!result.ok) return { outcome: "error", message: result.message };

  tokenStore.invalidate();
  return {
    outcome: "ok",
    message: "账号已添加。",
    // 详情 / 删除按上游 apiKeyEnv 定位，而这里只能生成 id（前缀常量在 DSH core 内），
    // 所以不猜详情路由：回列表页并保留成功提示，避免打开一个查不到的账号页。
    effect: { kind: "replace", route: "/" },
  };
}

/** 由协议模块构造 Service 子类；闭包捕获插件 Context 以解析可选服务。 */
function createServiceClass({ Remote, TypertRemoteService }, pluginContext) {
  const initializers = [];

  class SduiAdaptersService extends TypertRemoteService {
    constructor(ctx) {
      super(ctx, SERVICE_KEY);
      this.pluginContext = pluginContext;
      this.tokens = createTokenStore();
      for (const initialize of initializers) initialize.call(this);
    }

    /** 当前适配器声明支持的包名；供 sduiDescribe 的 Live 发现调用。 */
    supportsPackage(packageName) {
      return typeof packageName === "string" && SUPPORTED_PACKAGES.has(packageName.trim());
    }

    /** 适配器注册的 Live 命名空间；是否支持由 supportsPackage 单独决定。 */
    namespaceFor(packageName) {
      return LIVE_NAMESPACE;
    }

    /**
     * 返回一屏完整的 SDUI v1 文档。
     *
     * 形参必须保持纯标识符：Typert Gateway 的 SRC 规则用形参名生成 wire 字段，
     * 解构、默认值与 rest 会被 gateway/signature-invalid 直接拒绝。
     * @param {string} packageName 目标插件包名。
     * @param {string} route 目标路由。
     * @param {object|undefined} params 只读路由参数（当前保留未用）。
     * @param {string|undefined} locale 界面语言提示（当前保留未用）。
     */
    async render(packageName, route, params, locale) {
      // 保留形参只为与 wire 字段对齐；当前文档不消费这两个字段。
      void params;
      void locale;
      const normalizedPackage = typeof packageName === "string" ? packageName.trim() : "";
      if (!SUPPORTED_PACKAGES.has(normalizedPackage)) {
        throw new Error("sdui-adapters: unsupported package");
      }
      if (!isValidRoute(route)) {
        throw new Error("sdui-adapters: invalid route");
      }

      const parsed = parseRoute(route);
      if (parsed.kind === "unknown") {
        throw new Error("sdui-adapters: unsupported route");
      }

      const accountsService = getService(this.pluginContext, ACCOUNTS_SERVICE);
      const usageService = getService(this.pluginContext, USAGE_SERVICE);
      const modelsService = getService(this.pluginContext, MODELS_SERVICE);

      if (parsed.kind === "root") {
        const [accounts, usage, models] = await Promise.all([
          readAccounts(accountsService),
          readUsage(usageService, undefined),
          readModels(modelsService),
        ]);
        const document = buildRootDocument(
          normalizedPackage, accounts, usage, models, accountsService !== null);
        return createScreen(route, "OpenCode Go", document, this.tokens.issue(route));
      }

      const [accounts, usage] = await Promise.all([
        readAccounts(accountsService),
        readUsage(usageService, parsed.ref),
      ]);
      const account = accounts === null
        ? null
        : accounts.find((candidate) => candidate.ref === parsed.ref) ?? null;
      const document = buildAccountDocument(normalizedPackage, parsed.ref, account, usage);
      return createScreen(route, account?.name || parsed.ref, document, this.tokens.issue(route));
    }

    /**
     * 派发一个用户显式触发的 live_dispatch 动作。令牌不匹配时只返回 conflict，
     * 不执行任何写操作，也不重放。
     *
     * 与 render 相同，形参必须是纯标识符，否则 Gateway 的 SRC 推导会失败。
     * @param {string} packageName 目标插件包名。
     * @param {string} route 动作发生时所在路由。
     * @param {string} actionId 当前文档声明的动作 ID。
     * @param {string} stateToken 当前屏幕的并发令牌。
     * @param {object|undefined} payload 动作载荷；敏感字段只留在内存中。
     */
    async dispatch(packageName, route, actionId, stateToken, payload) {
      const normalizedPackage = typeof packageName === "string" ? packageName.trim() : "";
      if (!SUPPORTED_PACKAGES.has(normalizedPackage)) {
        throw new Error("sdui-adapters: unsupported package");
      }
      if (!isValidRoute(route)) {
        return { outcome: "error", message: "请求路由不合法，未执行任何操作。" };
      }
      if (!this.tokens.matches(route, stateToken)) {
        return { outcome: "conflict", message: "页面状态已过期，请刷新后重试。" };
      }

      const parsed = parseRoute(route);
      const id = typeof actionId === "string" ? actionId.trim() : "";
      const values = payload !== null && typeof payload === "object" && !Array.isArray(payload)
        ? payload
        : {};

      const accountsService = getService(this.pluginContext, ACCOUNTS_SERVICE);
      const modelsService = getService(this.pluginContext, MODELS_SERVICE);

      switch (id) {
        case "add_account":
          return addAccount(this.tokens, accountsService, values);

        case "remove_account": {
          const ref = safeAccountRef(values.ref ?? values.accountRef ?? parsed.ref);
          if (ref === null) {
            return { outcome: "error", message: "账号标识不合法，未执行删除。" };
          }
          const result = await executeAccountCommand(accountsService, { kind: "remove", ref });
          if (!result.ok) return { outcome: "error", message: result.message };
          this.tokens.invalidate();
          return { outcome: "ok", message: "账号已删除。", effect: { kind: "pop_and_refresh" } };
        }

        case "probe_models": {
          if (modelsService === null || typeof modelsService.probe !== "function") {
            return { outcome: "error", message: "模型探测服务不可用，未执行探测。" };
          }
          let probeResult;
          try {
            probeResult = await modelsService.probe({});
          } catch {
            return { outcome: "error", message: "模型探测失败，未更新模型列表。" };
          }
          // 只有探测结果明确连通才算成功；ok=false 或形状不可识别一律如实报错，绝不伪造完成。
          if (probeResult === null || typeof probeResult !== "object" || probeResult.go?.ok === false) {
            return {
              outcome: "error",
              message: safeText(probeResult?.go?.error, 120) || "模型探测未连通，未更新模型列表。",
            };
          }
          this.tokens.invalidate();
          return { outcome: "ok", message: "模型探测已完成。", effect: { kind: "replace", route: "/" } };
        }

        case "open_detail": {
          const ref = safeAccountRef(values.ref ?? values.accountRef);
          if (ref === null) {
            return { outcome: "error", message: "账号标识不合法，无法打开详情。" };
          }
          return { outcome: "ok", effect: { kind: "push", route: `/accounts/${ref}` } };
        }

        case "back_to_list":
          return { outcome: "ok", effect: { kind: "pop" } };

        default:
          return { outcome: "error", message: "不支持的操作。" };
      }
    }
  }

  // `name: 'render'` 对应 `@Remote('render')`：导出方法与实现成员同名。
  Remote("render")(SduiAdaptersService.prototype.render, {
    name: "render",
    private: false,
    static: false,
    addInitializer(initializer) {
      initializers.push(initializer);
    },
  });

  Remote("dispatch")(SduiAdaptersService.prototype.dispatch, {
    name: "dispatch",
    private: false,
    static: false,
    addInitializer(initializer) {
      initializers.push(initializer);
    },
  });

  return SduiAdaptersService;
}

/** Cordis 服务依赖：适配器不读 Typert，但 loader 条目统一声明该依赖。 */
export const inject = ["typert"];

/**
 * 插件入口：等协议模块就绪后注册 Host-only Service。
 * 协议无法解析只记一条告警，不阻断 DSH 启动（Agent 侧会如实回退静态来源）。
 */
export function apply(ctx) {
  ctx.effect(() => {
    let active = true;
    importProtocol().then(
      (protocol) => {
        if (!active) return;
        const Service = createServiceClass(protocol, ctx);
        new Service(ctx);
      },
      (error) => {
        ctx.logger?.warn?.(`sdui-adapters: ${errorMessage(error)}`);
      },
    );
    return () => {
      active = false;
    };
  }, "sdui-adapters: Host-only Live SDUI adapter");
}

export default apply;
