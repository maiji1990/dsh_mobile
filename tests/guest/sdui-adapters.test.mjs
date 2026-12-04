/**
 * @dshmobile/sdui-adapters 的 Node 级契约与行为测试（ADR-0047）。
 *
 * 目的：
 * 1. 用与 `dsh-api-gateway` 的 `methodParameterNames` 一致的规则校验 render / dispatch / describe
 *    的形参必须是纯标识符（不允许解构、默认值、rest），且参数名与 wire 字段精确对齐；
 * 2. 用桩 Typert 协议模块真实挂载 Service，覆盖根路由 / 新增账号 / 账号详情 / 删除 / 探测失败。
 *
 * 说明：两个插件都通过 `importProtocol()` 从 `DSH_HOME/profiles/web` 等锚点解析协议包，因此本测试
 * 会在临时 HOME 的 web profile 里放一个同名桩模块，挂载期间把 `DSH_HOME` 指向它，结束后恢复环境变量
 * 并在 `finally` 中删除临时目录。
 */

import test from "node:test";
import assert from "node:assert/strict";
import { mkdtempSync, mkdirSync, readFileSync, writeFileSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { dirname, join } from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";

const here = dirname(fileURLToPath(import.meta.url));
const repoRoot = join(here, "..", "..");
const adapterPath = join(repoRoot, "runtime-bundle", "plugins", "dshmobile-sdui-adapters", "index.js");
const describePath = join(repoRoot, "runtime-bundle", "plugins", "dshmobile-sdui-describe", "index.js");

/**
 * 与 `dsh-api-gateway` 的 `methodParameterNames` 完全一致的 SRC 解析：
 * 取方法源码第一个 `(` 与 `)` 之间的文本，按 `,` 切分，每段必须匹配纯标识符且不重复。
 * @param {string} source 方法源码（Function.prototype.toString 的结果）。
 * @returns {string[]} 形参名列表。
 */
function parseSrcParameterNames(source) {
  const open = source.indexOf("(");
  const close = source.indexOf(")", open + 1);
  assert.ok(open >= 0 && close > open, "方法源码缺少参数列表");
  const body = source.slice(open + 1, close).trim();
  if (body.length === 0) return [];
  const parts = body.split(",").map((part) => part.trim());
  const names = new Set();
  for (const part of parts) {
    assert.match(
      part,
      /^[$A-Z_a-z][$\w]*$/u,
      `形参 ${JSON.stringify(part)} 不是纯标识符（含解构 / 默认值 / rest）`);
    assert.ok(!names.has(part), `形参 ${JSON.stringify(part)} 重复`);
    names.add(part);
  }
  return [...names];
}

/** 在临时目录内写入桩 Typert 协议模块，供适配器按 cwd 锚点解析。 */
function writeStubProtocol(dir) {
  const pkgDir = join(dir, "node_modules", "@deepseek-ai", "dsh-typert-protocol");
  mkdirSync(pkgDir, { recursive: true });
  writeFileSync(join(pkgDir, "package.json"), JSON.stringify({
    name: "@deepseek-ai/dsh-typert-protocol",
    version: "0.0.0-test",
    type: "module",
    main: "index.js",
  }, null, 2));
  writeFileSync(join(pkgDir, "index.js"), [
    "// 测试桩：只保留适配器用到的两个导出。",
    "export const instances = [];",
    "export class TypertRemoteService {",
    "  constructor(ctx, name) { this.ctx = ctx; this.name = name; instances.push(this); }",
    "}",
    "export function Remote(_exportName) {",
    "  return (_method, context) => { context.addInitializer(() => {}); };",
    "}",
    "",
  ].join("\n"));
  return join(pkgDir, "index.js");
}

/** 构造用量、账号、模型三个 mock 上游服务；模型探测固定返回未连通。 */
function createMockServices() {
  const usage = {
    source: "demo_live",
    rolling: { status: "ok", percent: 12, resetsAt: "2026-12-03T00:00:00Z" },
    weekly: { status: "ok", percent: 34, resetsAt: "2026-12-07T00:00:00Z" },
    monthly: { status: "rate-limited", percent: 90, resetsAt: "2027-01-01T00:00:00Z" },
  };
  const accounts = {
    // 记录收到的账号命令：测试断言 id / name / plan 的契约，而不是只看返回值。
    commands: [],
    async execute(command) {
      accounts.commands.push(command);
      return command.kind === "add" || command.kind === "remove" ? "applied" : "rejected";
    },
  };
  const models = {
    async read() {
      return { models: [{ id: "opencode-go-1", name: "Model 1", source: "go" }], stale: false };
    },
    async probe() {
      return { go: { ok: false, latencyMs: 0, error: "ECONNREFUSED" } };
    },
  };
  return { usage, accounts, models };
}

/** 轮询等待条件成立；超时即失败，避免异步挂载竞态让断言读到空实例。 */
async function waitFor(predicate, timeoutMs = 2000) {
  const deadline = Date.now() + timeoutMs;
  while (!predicate() && Date.now() < deadline) {
    await new Promise((resolve) => setTimeout(resolve, 10));
  }
  assert.ok(predicate(), "等待插件服务挂载超时");
}

/**
 * 在临时 HOME 的 profiles/web 中挂载适配器与 describe 两个 Service。
 * 临时目录仅用于放置桩协议模块，不依赖设备路径 /opt/dshapp。
 * 返回两个服务实例与同步的清理函数（恢复 DSH_HOME 并删除临时目录）。
 */
async function mountServices() {
  const home = mkdtempSync(join(tmpdir(), "sdui-adapters-home-"));
  const webProfile = join(home, "profiles", "web");
  mkdirSync(webProfile, { recursive: true });
  writeFileSync(join(webProfile, "package.json"), JSON.stringify({
    name: "sdui-adapters-test-profile",
    version: "1.0.0",
    type: "module",
  }, null, 2));
  const protocolEntry = writeStubProtocol(webProfile);
  const previousHome = process.env.DSH_HOME;
  const previousCwd = process.cwd();
  let adapterService;
  const cleanup = () => {
    if (previousHome === undefined) delete process.env.DSH_HOME;
    else process.env.DSH_HOME = previousHome;
    process.chdir(previousCwd);
    rmSync(home, { recursive: true, force: true });
  };
  process.env.DSH_HOME = home;
  // 同时切换 cwd：DSH_HOME 锚点优先，cwd 只作为兜底。
  process.chdir(home);
  try {
    const { instances } = await import(pathToFileURL(protocolEntry).href);
    const adapter = await import(pathToFileURL(adapterPath).href);
    const describePlugin = await import(pathToFileURL(describePath).href);
    const services = createMockServices();
    const registry = {
      local: { list: () => [] },
      getPackage: () => undefined,
    };
    const ctx = {
      effect(fn) { return fn(); },
      get(key) {
        if (key === "opencodeGoAccounts") return services.accounts;
        if (key === "opencodeGoUsage") return services.usage;
        if (key === "opencodeGoModels") return services.models;
        if (key === "dshmobileLiveSdui") return adapterService;
        if (key === "typert") return registry;
        return undefined;
      },
      typert: registry,
      logger: { warn() {} },
    };
    adapter.apply(ctx);
    await waitFor(() => instances.some((service) => service.name === "dshmobileLiveSdui"));
    adapterService = instances.find((service) => service.name === "dshmobileLiveSdui");

    describePlugin.apply(ctx);
    await waitFor(() => instances.some((service) => service.name === "sduiDescribe"));
    return {
      service: adapterService,
      describeService: instances.find((service) => service.name === "sduiDescribe"),
      services,
      cleanup,
    };
  } catch (error) {
    cleanup();
    throw error;
  }
}

test("@dshmobile/sdui-adapters / sdui-describe 契约与行为", async (t) => {
  const mounted = await mountServices();
  try {
    const { service, describeService, services } = mounted;

    await t.test("render / dispatch / describe 形参是纯标识符且与 wire 精确对齐", () => {
      assert.deepEqual(
        parseSrcParameterNames(service.render.toString()),
        ["packageName", "route", "params", "locale"]);
      assert.deepEqual(
        parseSrcParameterNames(service.dispatch.toString()),
        ["packageName", "route", "actionId", "stateToken", "payload"]);
      assert.deepEqual(
        parseSrcParameterNames(describeService.describe.toString()),
        ["packageName"]);
    });

    await t.test("describe 通过 apply 挂载后可返回 Live 发现声明", () => {
      const described = describeService.describe("dsh-opencode-go");
      assert.equal(described.package, "dsh-opencode-go");
      assert.ok(Array.isArray(described.endpoints));
      assert.ok(Array.isArray(described.diagnostics));
      assert.equal(described.liveSdui?.namespace, "dshmobileLiveSdui");
      assert.equal(described.liveSdui?.protocolVersion, 1);
    });

    await t.test("supportsPackage 只接受受支持包名", () => {
      assert.equal(service.supportsPackage("dsh-opencode-go"), true);
      assert.equal(service.supportsPackage("  dsh-opencode-go  "), true);
      assert.equal(service.supportsPackage("other-plugin"), false);
      assert.equal(service.supportsPackage(undefined), false);
    });

    await t.test("根路由：账号列表不可用时如实提示，并可新增账号", async () => {
      const screen = await service.render("dsh-opencode-go", "/");
      assert.equal(screen.protocolVersion, 1);
      assert.equal(screen.route, "/");
      const data = screen.document.sources[0].data;
      assert.equal(data.accountsAvailable, false);
      assert.deepEqual(data.accounts, []);
      const accountsTab = screen.document.tabs.find((tab) => tab.id === "accounts");
      assert.ok(accountsTab, "缺少账号页签");
      const banner = accountsTab.blocks[0];
      assert.match(banner.subtitle, /未暴露公开列表接口/u);
    });

    await t.test("新增账号：名称/密钥校验通过后按上游契约生成 32 位十六进制 id", async () => {
      const screen = await service.render("dsh-opencode-go", "/");

      const invalid = await service.dispatch(
        "dsh-opencode-go", "/", "add_account", screen.stateToken,
        { name: "", apiKey: "" });
      assert.equal(invalid.outcome, "validation_error");
      assert.ok(invalid.fieldErrors.name);
      assert.ok(invalid.fieldErrors.apiKey);

      const before = services.accounts.commands.length;
      const added = await service.dispatch(
        "dsh-opencode-go", "/", "add_account", screen.stateToken,
        { name: "演示账号", apiKey: "sk-test", plan: "go-plus" });
      assert.equal(added.outcome, "ok");
      assert.equal(added.effect.kind, "replace");
      assert.equal(added.effect.route, "/");

      const commands = services.accounts.commands.slice(before);
      assert.equal(commands.length, 1);
      const command = commands[0];
      assert.equal(command.kind, "add");
      // 上游 add-account 用 randomUUID().replaceAll("-", "") 生成 id：用户填的字符串绝不能当 id。
      assert.match(command.id, /^[a-f0-9]{32}$/u);
      assert.equal(command.name, "演示账号");
      assert.equal(command.key, "sk-test");
      assert.equal(command.plan, "go-plus");
    });

    await t.test("新增账号不传套餐时按上游默认档 go 提交", async () => {
      const screen = await service.render("dsh-opencode-go", "/");
      const before = services.accounts.commands.length;
      const added = await service.dispatch(
        "dsh-opencode-go", "/", "add_account", screen.stateToken,
        { name: "默认档账号", apiKey: "sk-default" });
      assert.equal(added.outcome, "ok");
      assert.equal(services.accounts.commands[before].plan, "go");
    });

    // 回归：网关用 Cordis getTraceable 的代理作 this 执行 Reflect.apply(method, receiver, args)；
    // 任何 `this.#private` 成员都会在 Proxy 接收者上抛 TypeError，被网关归为 gateway/internal，
    // 对外表现为 "Unsupported · plugin_sdui.live_render_failed"。这里必须全程走代理接收者。
    await t.test("代理接收者（getTraceable）下 add_account 不再抛 #private TypeError", async () => {
      const proxied = new Proxy(service, {});
      const screen = await Reflect.apply(service.render, proxied, ["dsh-opencode-go", "/"]);
      assert.equal(screen.route, "/");
      assert.ok(screen.stateToken.length > 0);

      const invalid = await Reflect.apply(service.dispatch, proxied, [
        "dsh-opencode-go", "/", "add_account", screen.stateToken,
        { name: "", apiKey: "" },
      ]);
      assert.equal(invalid.outcome, "validation_error");
      assert.ok(invalid.fieldErrors.name);
      assert.ok(invalid.fieldErrors.apiKey);

      const added = await Reflect.apply(service.dispatch, proxied, [
        "dsh-opencode-go", "/", "add_account", screen.stateToken,
        { name: "代理账号", apiKey: "sk-proxy" },
      ]);
      assert.equal(added.outcome, "ok");
      assert.equal(added.effect.kind, "replace");
      assert.equal(added.effect.route, "/");
    });

    await t.test("适配器源码不含 #private 成员（代理接收者安全的前置条件）", () => {
      const source = readFileSync(adapterPath, "utf8");
      assert.ok(!source.includes("#"), "index.js 不得再出现 hash 前缀私有成员");
      assert.equal((source.match(/this\.#/gu) ?? []).length, 0);
    });

    await t.test("账号详情接受上游生成的 32 位十六进制 id 路由", async () => {
      const id = "0123456789abcdef0123456789abcdef";
      const detail = await service.render("dsh-opencode-go", `/accounts/${id}`);
      assert.equal(detail.route, `/accounts/${id}`);
      assert.equal(detail.document.sources[0].data.account.ref, id);

      await assert.rejects(
        () => service.render("dsh-opencode-go", "/accounts/..%2Fetc"),
        /invalid route|unsupported route/u);
    });

    await t.test("账号详情可渲染，删除后 pop_and_refresh", async () => {
      const detail = await service.render("dsh-opencode-go", "/accounts/demo_live");
      assert.equal(detail.route, "/accounts/demo_live");
      assert.equal(detail.document.sources[0].data.account.ref, "demo_live");
      const actions = detail.document.tabs[0].blocks
        .filter((block) => block.type === "action_bar")
        .flatMap((block) => block.actions);
      assert.ok(actions.some((action) => action.actionId === "remove_account"));

      const removed = await service.dispatch(
        "dsh-opencode-go", "/accounts/demo_live", "remove_account", detail.stateToken,
        { ref: "demo_live" });
      assert.equal(removed.outcome, "ok");
      assert.equal(removed.effect.kind, "pop_and_refresh");
    });

    await t.test("模型探测未连通时如实报错，不伪造成功", async () => {
      const screen = await service.render("dsh-opencode-go", "/");
      const probed = await service.dispatch(
        "dsh-opencode-go", "/", "probe_models", screen.stateToken, {});
      assert.equal(probed.outcome, "error");
      assert.notEqual(probed.message, "模型探测已完成。");
      assert.match(probed.message, /ECONNREFUSED/u);
      assert.equal(probed.effect, undefined);
    });

    await t.test("过期令牌只冲突，不执行写操作", async () => {
      const screen = await service.render("dsh-opencode-go", "/");
      const conflict = await service.dispatch(
        "dsh-opencode-go", "/", "add_account", "stale-token",
        { name: "演示账号", apiKey: "sk-test" });
      assert.equal(conflict.outcome, "conflict");
      assert.equal(conflict.effect, undefined);
      assert.ok(screen.stateToken.length > 0);
    });
  } finally {
    mounted.cleanup();
  }
});
