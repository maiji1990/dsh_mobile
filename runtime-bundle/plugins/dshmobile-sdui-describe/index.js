/**
 * @dshmobile/sdui-describe —— Host-only Cordis 插件（ADR-0038 B2）。
 *
 * 只读能力：从 Typert 运行时注册表读取指定 npm 包的反射模型与本地 InvocationDescriptor，
 * 把每个参数/结果的 JSON Schema 原样返回给 Agent 侧派生器（PluginSduiDeriver）。
 *
 * 边界（ADR-0038「安全」）：
 * - 只读：不读 Session/凭据，不写文件，不调用任何业务方法；
 * - 只暴露 namespace/method/参数 Schema 等公开契约，不返回实现函数、文件路径或类型源码；
 * - 响应上限 512 KiB：超限时从端点尾部截断并标记 truncated: true，绝不返回半截 JSON；
 * - 命名为 sduiDescribe 的保留命名空间，第三方 SDUI 文档永远不能调用它。
 *
 * 装载：cordis.patch.yml 的 insert 条目必须带 `inject: [typert]`。Cordis loader 只从 entry
 * options 解析依赖，本文件末尾的 `export const inject` 只对直接 ctx.plugin() 挂载生效；
 * 缺 loader inject 时插件 Context 读 ctx.typert 会抛 "cannot get property ... without inject"。
 */

import { createRequire } from "node:module";
import { join } from "node:path";
import { pathToFileURL } from "node:url";

/** Typert Remote 协议包：远程打标与 Service 基类都来自它。 */
const PROTOCOL_PACKAGE = "@deepseek-ai/dsh-typert-protocol";

/** Cordis service key 与 Typert wire 命名空间（Agent 侧固定调用 sduiDescribe/describe）。 */
const SERVICE_KEY = "sduiDescribe";

/** 契约协议版本；Agent 侧只接受 1。 */
const SCHEMA_VERSION = 1;

/** 单次响应字节上限（ADR-0038：512 KiB）。 */
const MAX_RESPONSE_BYTES = 512 * 1024;

/** npm 包名最大长度（与 Agent 侧 PluginPackageValidator 一致）。 */
const MAX_PACKAGE_NAME_LENGTH = 214;

/** 稳定诊断码：包未向 Typert 贡献反射模型。 */
const DIAGNOSTIC_PACKAGE_NOT_INSTRUMENTED = "package_not_instrumented";

/** 稳定诊断码：包已注册反射模型，但没有任何处于活动状态的 Service。 */
const DIAGNOSTIC_PACKAGE_NOT_ACTIVE = "package_not_active";

/** 稳定诊断码：包处于活动状态，但没有可派生的公开端点。 */
const DIAGNOSTIC_PACKAGE_UNAVAILABLE = "package_unavailable";

/** 稳定诊断码：Host codec 没有投影 JSON Schema（SRC 生成的 strict codec 常见）。 */
const DIAGNOSTIC_SCHEMA_NOT_PROJECTED = "codec_has_no_json_schema";

/** 稳定诊断码：响应超出 512 KiB，已按端点尾部截断。 */
const DIAGNOSTIC_TRUNCATED = "truncated";

/** 稳定诊断码：即使去掉全部端点仍超出上限。 */
const DIAGNOSTIC_RESPONSE_TOO_LARGE = "response_too_large";

/** Live SDUI 协议版本；Agent 侧只接受 1（ADR-0047）。 */
const LIVE_PROTOCOL_VERSION = 1;

/** Live 面板首次打开时的默认路由。 */
const LIVE_INITIAL_ROUTE = "/";

/** 插件原生 Live 服务的两个公开端点方法名。 */
const LIVE_RENDER_METHOD = "render";
const LIVE_DISPATCH_METHOD = "dispatch";

/** 官方 Host-only 适配器注册的 Cordis service key。 */
const LIVE_ADAPTER_SERVICE_KEY = "dshmobileLiveSdui";

/** 适配器未提供 namespaceFor 时使用的默认 Live 命名空间。 */
const LIVE_DEFAULT_NAMESPACE = "dshmobileLiveSdui";

/** Live 命名空间单段格式（与 Agent 侧 PluginRpcEndpointValidator 保持一致）。 */
const LIVE_NAMESPACE_PATTERN = /^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$/;

/** 宿主保留命名空间：Live 发现绝不指向这些通道（大小写不敏感）。 */
const LIVE_RESERVED_NAMESPACES = new Set([
  "session",
  "commands",
  "credentials",
  "settings",
  "plugininventory",
  "pluginmanager",
  "workspace",
  "fs",
  "system",
  "relay",
  "ui",
  "remote",
  "connection",
  "webserver",
  "typert",
  "sduidescribe",
]);

/**
 * 依赖解析锚点（顺序敏感）。
 *
 * Typert 的 Remote 标记是挂在协议模块实例上的 Symbol，api-gateway 与插件必须共享同一份
 * cordis 与 @deepseek-ai/dsh-typert-protocol 实例，否则 remoteMethods() 读不到标记。
 * 因此优先使用 guest 运行层（gateway 自身所在的 /opt/dshapp/runtime/node_modules），
 * 其次才是 profile 与工作目录。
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
  throw new Error(`sdui-describe: cannot resolve ${PROTOCOL_PACKAGE} (${failures.join("; ")})`);
}

/** 把任意 Schema 视图规整为可序列化对象；缺失或非对象一律视为不可用。 */
function plainSchema(value) {
  return value !== null && typeof value === "object" ? value : undefined;
}

/** 读取一个服务的活动实例；任何异常都视为未活动，绝不抛出到调用方。 */
function isServiceActive(ctx, serviceKey) {
  try {
    return ctx.get(serviceKey, true) !== undefined;
  } catch {
    return false;
  }
}

/** 在反射模型里查找一个服务成员，用于补充端点 JSDoc 摘要。 */
function findMember(services, serviceKey, method) {
  for (const service of services) {
    if (service === null || typeof service !== "object" || service.key !== serviceKey) continue;
    const members = Array.isArray(service.members) ? service.members : [];
    for (const member of members) {
      if (member !== null && typeof member === "object" && member.name === method) return member;
    }
  }
  return undefined;
}

/** 组装一个端点的公开契约；JSON Schema 缺失时只给 jsonSchemaError 并标记 opaque。 */
function toEndpoint(descriptor, services) {
  const parameters = [];
  for (const parameter of Array.isArray(descriptor.parameters) ? descriptor.parameters : []) {
    if (parameter === null || typeof parameter !== "object") continue;
    const codec = parameter.codec !== null && typeof parameter.codec === "object" ? parameter.codec : {};
    const jsonSchema = plainSchema(codec.jsonSchema);
    const jsonSchemaError = plainSchema(codec.jsonSchema) === undefined
      ? (typeof codec.jsonSchemaError === "string" ? codec.jsonSchemaError : DIAGNOSTIC_SCHEMA_NOT_PROJECTED)
      : undefined;
    const entry = {
      name: parameter.name,
      wire: typeof parameter.wire === "string" && parameter.wire.length > 0 ? parameter.wire : parameter.name,
      source: parameter.source === "lookup" ? "lookup" : "json",
      required: parameter.acceptsUndefined !== true,
      opaque: jsonSchema === undefined,
    };
    if (typeof parameter.description === "string" && parameter.description.length > 0) {
      entry.description = parameter.description;
    }
    if (jsonSchema !== undefined) entry.jsonSchema = jsonSchema;
    if (jsonSchemaError !== undefined) entry.jsonSchemaError = jsonSchemaError;
    parameters.push(entry);
  }

  const resultCodec = descriptor.result !== null && typeof descriptor.result === "object" ? descriptor.result : {};
  const resultSchema = plainSchema(resultCodec.jsonSchema);
  const resultError = plainSchema(resultCodec.jsonSchema) === undefined
    ? (typeof resultCodec.jsonSchemaError === "string" ? resultCodec.jsonSchemaError : DIAGNOSTIC_SCHEMA_NOT_PROJECTED)
    : undefined;
  const member = findMember(services, descriptor.service, descriptor.method);
  const description = typeof descriptor.description === "string" && descriptor.description.length > 0
    ? descriptor.description
    : (typeof member?.summary === "string" && member.summary.length > 0 ? member.summary : undefined);

  const endpoint = {
    namespace: descriptor.namespace,
    method: descriptor.method,
    exportName: descriptor.method,
    parameters,
  };
  if (description !== undefined) endpoint.description = description;
  if (resultSchema !== undefined) endpoint.result = resultSchema;
  if (resultError !== undefined) endpoint.resultSchemaError = resultError;
  return endpoint;
}

/** 构造基础响应（没有任何端点时也要给出稳定诊断，绝不伪造契约）。 */
function baseResponse(packageName, endpoints, services, diagnostics) {
  return {
    schemaVersion: SCHEMA_VERSION,
    package: packageName,
    endpoints,
    services,
    diagnostics,
  };
}

/** 判断命名空间能否作为 Live 扩展 RPC 的一段；保留命名空间一律拒绝。 */
function isAllowedLiveNamespace(value) {
  if (typeof value !== "string") return false;
  const namespace = value.trim();
  if (!LIVE_NAMESPACE_PATTERN.test(namespace) || namespace.includes("..")) return false;
  return !LIVE_RESERVED_NAMESPACES.has(namespace.toLowerCase());
}

/** 组装 Live 发现声明；字段名与 Agent 侧 SduiLiveDiscoveryDescriptor 一一对应。 */
function buildLiveDiscovery(namespace) {
  return {
    namespace,
    protocolVersion: LIVE_PROTOCOL_VERSION,
    initialRoute: LIVE_INITIAL_ROUTE,
  };
}

/**
 * 方式 A（插件原生）：同一活动 Service 同时公开非流式、direct 调用的 render 与 dispatch。
 * 只有两个端点齐全且命名空间合法时才构成 Live 声明，绝不因单个端点臆测能力。
 */
function detectNativeLiveSdui(descriptors, activeKeys) {
  const active = new Set(activeKeys);
  const byService = new Map();
  for (const descriptor of descriptors) {
    if (descriptor === null || typeof descriptor !== "object") continue;
    if (typeof descriptor.service !== "string" || !active.has(descriptor.service)) continue;
    if (descriptor.mode === "stream") continue;
    if (descriptor.invocation?.kind !== "direct") continue;
    const method = descriptor.method;
    if (method !== LIVE_RENDER_METHOD && method !== LIVE_DISPATCH_METHOD) continue;

    let entry = byService.get(descriptor.service);
    if (entry === undefined) {
      entry = { hasRender: false, hasDispatch: false, namespace: undefined };
      byService.set(descriptor.service, entry);
    }
    if (method === LIVE_RENDER_METHOD) entry.hasRender = true;
    if (method === LIVE_DISPATCH_METHOD) entry.hasDispatch = true;
    if (entry.namespace === undefined &&
        typeof descriptor.namespace === "string" &&
        descriptor.namespace.trim().length > 0) {
      entry.namespace = descriptor.namespace.trim();
    }
  }

  for (const entry of byService.values()) {
    if (!entry.hasRender || !entry.hasDispatch) continue;
    if (!isAllowedLiveNamespace(entry.namespace)) continue;
    return buildLiveDiscovery(entry.namespace);
  }
  return undefined;
}

/**
 * 方式 B（Host-only 适配器）：已激活的 @dshmobile/sdui-adapters 声明支持当前包时提供 Live 能力。
 * 读取适配器失败、supportsPackage 抛错或命名空间非法都视为没有 Live，绝不抛出到调用方。
 */
function detectAdapterLiveSdui(ctx, packageName) {
  let adapter;
  try {
    adapter = ctx.get(LIVE_ADAPTER_SERVICE_KEY, true);
  } catch {
    return undefined;
  }
  if (adapter === null || typeof adapter !== "object") return undefined;

  let supported = false;
  try {
    supported = typeof adapter.supportsPackage === "function" &&
      adapter.supportsPackage(packageName) === true;
  } catch {
    return undefined;
  }
  if (!supported) return undefined;

  let namespace = LIVE_DEFAULT_NAMESPACE;
  if (typeof adapter.namespaceFor === "function") {
    let candidate;
    try {
      candidate = adapter.namespaceFor(packageName);
    } catch {
      return undefined;
    }
    if (typeof candidate === "string" && candidate.trim().length > 0) {
      namespace = candidate.trim();
    }
  }
  if (!isAllowedLiveNamespace(namespace)) return undefined;
  return buildLiveDiscovery(namespace);
}

/** 依次尝试插件原生与官方适配器；两者都没有时返回 undefined，响应中完全省略 liveSdui。 */
function detectLiveSdui(ctx, descriptors, activeKeys, packageName) {
  return detectNativeLiveSdui(descriptors, activeKeys) ??
    detectAdapterLiveSdui(ctx, packageName);
}

/** 只在确实发现 Live 能力时附加 liveSdui，保证无 Live 的旧响应字节不变。 */
function attachLiveSdui(ctx, packageName, response, descriptors = [], activeKeys = []) {
  const liveSdui = detectLiveSdui(ctx, descriptors, activeKeys, packageName);
  if (liveSdui !== undefined) response.liveSdui = liveSdui;
  return response;
}

/**
 * 把响应压到 512 KiB 以内：按端点尾部逐个丢弃并标记 truncated。
 * 不做字符串截断，保证交出去的永远是完整 JSON。
 */
function limitResponse(response) {
  if (Buffer.byteLength(JSON.stringify(response), "utf8") <= MAX_RESPONSE_BYTES) return response;

  const endpoints = [...response.endpoints];
  const diagnostics = [...response.diagnostics, DIAGNOSTIC_TRUNCATED];
  while (endpoints.length > 0) {
    endpoints.pop();
    const truncated = { ...response, endpoints, diagnostics, truncated: true };
    if (Buffer.byteLength(JSON.stringify(truncated), "utf8") <= MAX_RESPONSE_BYTES) return truncated;
  }
  const fallback = {
    ...baseResponse(response.package, [], [], [...diagnostics, DIAGNOSTIC_RESPONSE_TOO_LARGE]),
    truncated: true,
  };
  // 端点全部丢弃时 Live 发现声明仍然很小，必须保留，避免把能力误降级为静态文档。
  if (response.liveSdui !== undefined) fallback.liveSdui = response.liveSdui;
  return fallback;
}

/** 读取 Typert 包反射模型；任何异常都按「未贡献反射」处理。 */
function readPackageRecord(registry, packageName) {
  try {
    try {
      return registry.getPackage(packageName, "host");
    } catch {
      // 未注册的包在部分实现里以抛错表达：按“未插桩”处理，绝不把异常透给网关。
      return undefined;
    }
  } catch {
    return undefined;
  }
}

/**
 * 由协议模块构造 Service 子类。
 *
 * 纯 JS 没有 stage-3 装饰器语法，因此手工调用协议导出的装饰器工厂并在构造函数里执行它登记的
 * initializer，等价于源码里的 `@Remote('describe')`（SRC 模式，无需 Typert 生成器）。
 */
function createServiceClass({ Remote, TypertRemoteService }, registryOf) {
  const initializers = [];

  class SduiDescribeService extends TypertRemoteService {
    constructor(ctx) {
      super(ctx, SERVICE_KEY);
      // 调用上下文（gateway 为每次 Remote 调用 extend 出来的 Context）没有插件声明的 inject，
      // 直接读 this.ctx.typert 会抛 "cannot get property ... without inject"。因此在插件 apply 的
      // Context 上解析服务并闭包进来：那里已经由 `inject = ['typert']` 保证可读。
      this.registryOf = registryOf;
      // 等价于装饰器在实例构造期打标：把 Remote 标记写到实例所在的 prototype 上。
      for (const initialize of initializers) initialize.call(this);
    }

    /**
     * 返回指定 npm 包的公开契约（端点、参数 Schema、结果 Schema 与诊断）。
     * @param {string} packageName - 目标 npm 包名。
     */
    describe(packageName) {
      if (typeof packageName !== "string" || packageName.trim().length === 0) {
        throw new Error("sdui-describe: describe(packageName) requires a non-empty package name");
      }

      const name = packageName.trim();
      if (name.length > MAX_PACKAGE_NAME_LENGTH) {
        throw new Error("sdui-describe: describe(packageName) package name is too long");
      }

      let registry;
      try {
        registry = this.registryOf();
      } catch {
        // 注入未生效时不要抛错：Agent 侧需要一个可读诊断，而不是笼统的 gateway/internal。
        // Host-only 适配器不依赖 Typert 反射，仍然可以独立声明 Live 能力。
        return attachLiveSdui(this.ctx, name, baseResponse(name, [], [], ["registry_unavailable"]));
      }
      if (registry === undefined || typeof registry.getPackage !== "function") {
        return attachLiveSdui(this.ctx, name, baseResponse(name, [], [], ["registry_unavailable"]));
      }
      const record = readPackageRecord(registry, name);
      if (record === undefined) {
        return attachLiveSdui(
          this.ctx,
          name,
          baseResponse(name, [], [], [DIAGNOSTIC_PACKAGE_NOT_INSTRUMENTED]),
        );
      }

      const services = Array.isArray(record.model?.services) ? record.model.services : [];
      const descriptors = readLocalDescriptors(registry);

      // 反射模型里的 services 是文档面，不是端点归属的权威来源：SRC 生成的贡献可以只带
      // invocations、把 model.services 留空（dsh-opencode-go 0.4.5/0.5.2 即如此）。
      // 生成式 id 固定为 `<package>#<service>/<method>`，据此把端点归回本包；模型有
      // services 时仍以模型为准，避免把同 service 名的其它包端点误认进来。
      const modelServiceKeys = new Set();
      for (const service of services) {
        if (service !== null && typeof service === "object" && typeof service.key === "string") {
          modelServiceKeys.add(service.key);
        }
      }
      const owned = descriptors.filter((descriptor) => {
        if (descriptor === null || typeof descriptor !== "object") return false;
        if (modelServiceKeys.size > 0) return modelServiceKeys.has(descriptor.service);
        return typeof descriptor.id === "string" && descriptor.id.startsWith(`${name}#`);
      });

      const serviceKeys = new Set(modelServiceKeys);
      for (const descriptor of owned) {
        if (typeof descriptor.service === "string" && descriptor.service.length > 0) {
          serviceKeys.add(descriptor.service);
        }
      }

      const activeKeys = [];
      for (const key of serviceKeys) {
        if (isServiceActive(this.ctx, key)) activeKeys.push(key);
      }

      const endpoints = [];
      for (const descriptor of owned) {
        // 未活动的 Service 不可调用：不把它的端点写进契约，避免派生出一份全坏的文档。
        if (!activeKeys.includes(descriptor.service)) continue;
        // 流式端点与需要调用方 Context 身份的端点都不适合 SDUI 数据源/动作。
        if (descriptor.mode === "stream") continue;
        if (descriptor.invocation?.kind !== "direct") continue;
        endpoints.push(toEndpoint(descriptor, services));
      }

      const diagnostics = [];
      if (endpoints.length === 0) {
        diagnostics.push(activeKeys.length === 0
          ? (serviceKeys.size === 0 ? DIAGNOSTIC_PACKAGE_UNAVAILABLE : DIAGNOSTIC_PACKAGE_NOT_ACTIVE)
          : DIAGNOSTIC_PACKAGE_UNAVAILABLE);
      }

      // Live 发现与端点数量无关：即使 SRC 缺少 endpoints 导致 endpoints 为空，
      // 只要原生服务或适配器给出合法命名空间，也必须附带 liveSdui。
      const response = baseResponse(name, endpoints, activeKeys.sort(), diagnostics);
      return limitResponse(attachLiveSdui(this.ctx, name, response, owned, activeKeys));
    }
  }

  // `name: 'describe'` 对应 `@Remote('describe')`：导出方法与实现成员同名。
  Remote("describe")(SduiDescribeService.prototype.describe, {
    name: "describe",
    private: false,
    static: false,
    addInitializer(initializer) {
      initializers.push(initializer);
    },
  });

  return SduiDescribeService;
}

/** 读取本地 InvocationDescriptor 快照；注册表异常按空表处理。 */
function readLocalDescriptors(registry) {
  try {
    const descriptors = registry.local.list();
    return Array.isArray(descriptors) ? descriptors : [];
  } catch {
    return [];
  }
}

/** Cordis 服务依赖：没有 Typert 注册表时插件不挂载（Agent 侧得到 describe_unavailable）。 */
export const inject = ["typert"];

/**
 * 插件入口：等协议模块就绪后注册 Host-only Service。
 * 协议无法解析只记一条告警，不阻断 DSH 启动（Agent 侧会如实得到 describe_unavailable）。
 */
export function apply(ctx) {
  ctx.effect(() => {
    let active = true;
    importProtocol().then(
      (protocol) => {
        if (!active) return;
        // 在插件 Context 上解析 registry：只有这里的 fiber 声明了 typert inject。
        const Service = createServiceClass(protocol, () => ctx.typert);
        new Service(ctx);
      },
      (error) => {
        ctx.logger?.warn?.(`sdui-describe: ${errorMessage(error)}`);
      },
    );
    return () => {
      active = false;
    };
  }, "sdui-describe: Typert Remote contract reflection");
}

export default apply;
