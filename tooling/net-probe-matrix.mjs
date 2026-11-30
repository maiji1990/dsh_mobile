#!/usr/bin/env node
// PR-NET-0 测量工装：多源探针矩阵（只读、无凭据、结果可复现）。
//
// 用途：在真实网络上对 npm registry 与 GitHub 资产做应用层 TTFB 采样，回答 ADR-0040 的 D2/D4/D7：
//   - 哪个 npm 端点能被 /-/ping 与 packument HEAD 正确回答、Content-Type 是否可信；
//   - GitHub 发布下载的真实链路（github.com -> 302 -> release-assets.githubusercontent.com）；
//   - 公益前缀反代是否支持 HEAD / Range / 302，是否会在单次运行内失效。
//
// 边界（与 docs/SECURITY.md 一致）：
//   - 只发 HEAD 或 GET + Range: bytes=0-0，不下载正文；
//   - 不发送 Authorization / Cookie / 任何调用方凭据；UA 固定 DshMobile-probe/1；
//   - 每个请求独立连接（agent: false，不复用），测真实建连 + TLS + 首包；
//   - 输出里的 URL 已脱敏（去 userinfo / query / fragment）。
//
// 这不是生产探针：生产实现是 DshMobile.Runtime.Network.SourceLatencyProber（PR-NET-1），
// 判定规则见 ADR-0040 决策 3。本工具用于产出基线证据，不参与 App 运行。
//
// 用法：
//   node tooling/net-probe-matrix.mjs --samples 10
//   node tooling/net-probe-matrix.mjs --samples 20 --only npm-official,gh-official
//   node tooling/net-probe-matrix.mjs --samples 10 --json out.json --csv out.csv

import https from 'node:https';
import { performance } from 'node:perf_hooks';
import { writeFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { resolve } from 'node:path';

/** GitHub 探针用的固定小资产（107 B，属于不可变 Release）。换版本时必须换到另一个**已存在**的不可变资产。 */
export const GITHUB_PROBE_ASSET =
  'https://github.com/maiji1990/dsh_mobile/releases/download/runtime-0.2.1/SHA256SUMS';

/** 只用于确认「通道清单在不在」；不在时不能判定 GitHub 不可达。 */
export const CHANNEL_MANIFESTS = [
  { id: 'gh-channel-preview', url: 'https://github.com/maiji1990/dsh_mobile/releases/download/channel-preview/release-manifest.json' },
  { id: 'gh-channel-stable', url: 'https://github.com/maiji1990/dsh_mobile/releases/download/channel-stable/release-manifest.json' },
];

export const DEFAULT_TARGETS = [
  { id: 'npm-official', kind: 'npm', base: 'https://registry.npmjs.org' },
  { id: 'npm-npmmirror', kind: 'npm', base: 'https://registry.npmmirror.com' },
  { id: 'npm-tencent', kind: 'npm', base: 'https://mirrors.cloud.tencent.com/npm' },
  { id: 'npm-huawei', kind: 'npm', base: 'https://repo.huaweicloud.com/repository/npm' },
  { id: 'gh-official', kind: 'github', base: 'https://github.com/' },
  { id: 'gh-prefix-gh-proxy', kind: 'github', base: 'https://gh-proxy.com/', route: 'prefix' },
  { id: 'gh-prefix-ghfast', kind: 'github', base: 'https://ghfast.top/', route: 'prefix' },
  { id: 'gh-prefix-ghproxy-net', kind: 'github', base: 'https://ghproxy.net/', route: 'prefix' },
  // 仅用于确认通道清单是否存在；404 不代表 GitHub 不可达。
  { id: 'gh-channel-preview', kind: 'github', base: 'https://github.com/', overrideUrl: CHANNEL_MANIFESTS[0].url },
  { id: 'gh-channel-stable', kind: 'github', base: 'https://github.com/', overrideUrl: CHANNEL_MANIFESTS[1].url },
];

const UA = 'DshMobile-probe/1';

/** 脱敏：去掉 userinfo、query、fragment；解析失败时只回显 scheme。 */
export function sanitizeUrl(value) {
  try {
    const url = new URL(value);
    url.username = '';
    url.password = '';
    url.search = '';
    url.hash = '';
    return url.toString();
  } catch {
    return '<invalid-url>';
  }
}

/** 只允许 https（探针的安全底线）。 */
export function isHttps(value) {
  try {
    return new URL(value).protocol === 'https:';
  } catch {
    return false;
  }
}

/**
 * 路由拼装：
 * - direct：原样使用规范 URL；
 * - prefix：base（需以 / 结尾）+ 规范 URL（公益反代的 proxy/https://... 形态）。
 * 无法表示时返回 null（生产实现里必须显式拒绝，不得静默降级成直连）。
 */
export function applyRoute(base, canonical, route) {
  if (!isHttps(canonical)) return null;
  if (route === 'prefix') {
    if (!isHttps(base) || !base.endsWith('/')) return null;
    return base + canonical;
  }
  return canonical;
}

/** 解析一次重定向；只接受 https 目标，最多一跳由调用方控制。 */
export function resolveRedirect(location, from) {
  if (!location) return null;
  // GitHub 只会发 http(s) 绝对地址或以 / 开头的绝对路径；其它形态视为不可信，不做「尽力解析」。
  if (!/^https?:\/\//i.test(location) && !location.startsWith('/')) return null;
  let next;
  try {
    next = new URL(location, from);
  } catch {
    return null;
  }
  if (next.protocol !== 'https:') return null;
  return next.toString();
}

/**
 * 判定一次已到响应头的探测是否「有效」。
 * 规则（ADR-0040 决策 3）：2xx（GitHub 允许多跳后仍 2xx）→ 非 text/html → 若有 Content-Length 必须 > 0。
 * npm 的 206 不算（packument HEAD 从不返回 206）；GitHub Range 回退接受 206。
 */
export function classify(response, kind) {
  const status = Number(response.status || 0);
  const type = String(response.contentType || '').toLowerCase();
  const length = response.contentLength === null || response.contentLength === undefined
    ? null
    : Number(response.contentLength);

  if (status === 0) return { ok: false, code: response.error || 'PROBE_ERROR' };
  if (kind === 'github' ? status !== 200 && status !== 206 : status !== 200) {
    return { ok: false, code: 'PROBE_HTTP_' + status };
  }
  if (type.includes('text/html') || type.includes('xhtml')) {
    return { ok: false, code: 'PROBE_HTML_RESPONSE' };
  }
  if (length !== null && length <= 0) {
    return { ok: false, code: 'PROBE_EMPTY_BODY' };
  }
  return { ok: true, code: 'OK' };
}

/** 最近秩百分位（p 取 0..100）；空数组返回 null。 */
export function percentile(sortedValues, p) {
  if (!sortedValues || sortedValues.length === 0) return null;
  const rank = Math.ceil((p / 100) * sortedValues.length) - 1;
  return sortedValues[Math.min(Math.max(rank, 0), sortedValues.length - 1)];
}

/** 汇总一组样本：成功数、失败码分布、p50/p95/min/max。 */
export function summarize(samples) {
  const ok = samples.filter((s) => s.ok);
  const values = ok.map((s) => s.ttfbMs).filter((v) => Number.isFinite(v)).sort((a, b) => a - b);
  const codes = {};
  for (const s of samples) {
    if (!s.ok) codes[s.code] = (codes[s.code] || 0) + 1;
  }
  return {
    samples: samples.length,
    reachable: ok.length,
    p50: percentile(values, 50),
    p95: percentile(values, 95),
    min: values.length ? values[0] : null,
    max: values.length ? values[values.length - 1] : null,
    codes,
  };
}

/** CSV 转义：引号、逗号、换行都要包起来。 */
export function csvEscape(value) {
  const text = value === null || value === undefined ? '' : String(value);
  return /[",\n\r]/.test(text) ? '"' + text.replaceAll('"', '""') + '"' : text;
}

export const CSV_COLUMNS = [
  'target', 'kind', 'route', 'sample', 'ok', 'code', 'status', 'finalHost',
  'contentType', 'contentLength', 'redirects', 'ttfbMs', 'method', 'usedRange', 'error',
];

export function toCsvRow(target, sample, index) {
  const row = {
    target: target.id,
    kind: target.kind,
    route: target.route || 'direct',
    sample: index,
    ok: sample.ok,
    code: sample.code,
    status: sample.status,
    finalHost: sample.finalHost,
    contentType: sample.contentType,
    contentLength: sample.contentLength,
    redirects: sample.redirects,
    ttfbMs: Math.round(sample.ttfbMs * 10) / 10,
    method: sample.method,
    usedRange: sample.usedRange,
    error: sample.error,
  };
  return CSV_COLUMNS.map((c) => csvEscape(row[c])).join(',');
}

/** 一次请求，measured 到响应头为止；body 立刻销毁。 */
function requestOnce(url, options) {
  return new Promise((resolve) => {
    const started = performance.now();
    const marks = { dns: null, tcp: null, tls: null };
    const req = https.request(url, {
      method: options.method,
      agent: false,
      headers: Object.assign({ 'User-Agent': UA, 'Accept-Encoding': 'identity' }, options.headers || {}),
      timeout: options.timeoutMs,
    });
    req.on('socket', (socket) => {
      socket.once('lookup', () => { marks.dns = performance.now() - started; });
      socket.once('connect', () => { marks.tcp = performance.now() - started; });
      socket.once('secureConnect', () => { marks.tls = performance.now() - started; });
    });
    req.on('response', (res) => {
      const ttfbMs = performance.now() - started;
      res.destroy();
      resolve({
        status: res.statusCode,
        headers: res.headers,
        ttfbMs,
        dnsMs: marks.dns,
        tcpMs: marks.tcp,
        tlsMs: marks.tls,
        url: url,
      });
    });
    req.on('timeout', () => {
      req.destroy(Object.assign(new Error('timeout'), { code: 'TIMEOUT' }));
    });
    req.on('error', (err) => {
      const code = err.code === 'ETIMEDOUT' || /timeout/i.test(err.message || '') ? 'PROBE_TIMEOUT'
        : err.code === 'ENOTFOUND' || err.code === 'EAI_AGAIN' ? 'PROBE_DNS'
        : /CERT|SSL|TLS/i.test(String(err.code)) ? 'PROBE_TLS'
        : 'PROBE_CONNECT';
      resolve({ status: 0, headers: {}, ttfbMs: performance.now() - started, url: url, error: code, detail: err.code || err.message });
    });
    req.end();
  });
}

/** HEAD；失败或 405/501 时退化为 GET + Range: bytes=0-0（前缀反代常见）。 */
async function probeGithub(url) {
  let method = 'HEAD';
  let usedRange = false;
  let response = await requestOnce(url, { method, timeoutMs: 3500 });
  const needsRange = response.status === 0 || response.status === 405 || response.status === 501;
  if (needsRange) {
    method = 'GET';
    usedRange = true;
    response = await requestOnce(url, { method, headers: { Range: 'bytes=0-0' }, timeoutMs: 3500 });
  }
  return { response, method, usedRange };
}

async function probeNpm(base) {
  const packument = base.replace(/\/+$/, '') + '/@deepseek-ai%2Fdsh';
  let response = await requestOnce(packument, { method: 'HEAD', timeoutMs: 3000 });
  let method = 'HEAD';
  let usedRange = false;
  if (response.status === 404 || response.status === 405 || response.status === 501 || response.status === 0) {
    const ping = base.replace(/\/+$/, '') + '/-/ping';
    response = await requestOnce(ping, { method: 'HEAD', timeoutMs: 3000 });
    method = 'HEAD /-/ping';
    if (response.status === 0 || response.status === 405 || response.status === 501) {
      response = await requestOnce(ping, { method: 'GET', headers: { Range: 'bytes=0-0' }, timeoutMs: 3000 });
      method = 'GET /-/ping';
      usedRange = true;
    }
  }
  return { response, method, usedRange };
}

/** 跟随至多一跳重定向，返回最终响应与跳转次数；非 https 目标视为不安全。 */
async function followOnce(response) {
  let redirects = 0;
  let current = response;
  if ([301, 302, 303, 307, 308].includes(Number(current.status))) {
    const next = resolveRedirect(current.headers.location, current.url);
    if (!next) {
      return { response: { ...current, status: 0, error: 'PROBE_REDIRECT_INSECURE' }, redirects: 0 };
    }
    current = await requestOnce(next, { method: 'GET', headers: { Range: 'bytes=0-0' }, timeoutMs: 3500 });
    redirects = 1;
  }
  return { response: current, redirects };
}

async function probeTarget(target) {
  const canonical = target.overrideUrl || (target.kind === 'github' ? GITHUB_PROBE_ASSET : target.base);
  const url = target.kind === 'github' ? applyRoute(target.base, canonical, target.route) : canonical;
  if (!url) {
    return { ok: false, code: 'PROBE_ROUTE_UNREPRESENTABLE', status: 0, ttfbMs: 0, redirects: 0, method: '-', usedRange: false };
  }
  const attempt = target.kind === 'github' ? await probeGithub(url) : await probeNpm(target.base);
  const followed = await followOnce(attempt.response);
  const final = followed.response;
  const judged = classify({
    status: final.status,
    contentType: final.headers && final.headers['content-type'],
    contentLength: final.headers && final.headers['content-length'],
    error: final.error,
  }, target.kind);
  let finalHost = '';
  try { finalHost = new URL(final.url || url).host; } catch { finalHost = ''; }
  // 用户感知的延迟 = 首跳 + 跟随跳（两次独立连接），不是只看最后一跳。
  const totalTtfb = (attempt.response.ttfbMs || 0) + (followed.redirects > 0 ? (final.ttfbMs || 0) : 0);
  return {
    ok: judged.ok,
    code: judged.code,
    status: final.status,
    ttfbMs: totalTtfb || final.ttfbMs || attempt.response.ttfbMs || 0,
    redirects: followed.redirects,
    method: attempt.method,
    usedRange: attempt.usedRange,
    finalHost,
    contentType: (final.headers && final.headers['content-type']) || '',
    contentLength: final.headers && final.headers['content-length'] !== undefined ? Number(final.headers['content-length']) : null,
    error: final.error || null,
  };
}

function parseArgs(argv) {
  const args = { samples: 5, intervalMs: 150, only: null, json: null, csv: null };
  for (let i = 0; i < argv.length; i += 1) {
    const key = argv[i];
    const value = argv[i + 1];
    if (key === '--samples') { args.samples = Number(value); i += 1; }
    else if (key === '--interval') { args.intervalMs = Number(value); i += 1; }
    else if (key === '--only') { args.only = String(value).split(',').map((s) => s.trim()).filter(Boolean); i += 1; }
    else if (key === '--json') { args.json = value; i += 1; }
    else if (key === '--csv') { args.csv = value; i += 1; }
    else if (key === '--help' || key === '-h') { args.help = true; }
  }
  return args;
}

function sleep(ms) {
  return new Promise((resolve) => setTimeout(resolve, ms));
}

async function main() {
  const args = parseArgs(process.argv.slice(2));
  if (args.help) {
    console.log('usage: net-probe-matrix.mjs [--samples N] [--interval ms] [--only id,...] [--json path] [--csv path]');
    return;
  }
  const targets = DEFAULT_TARGETS.filter((t) => !args.only || args.only.includes(t.id));
  const results = [];
  const csvRows = [CSV_COLUMNS.join(',')];
  for (const target of targets) {
    const samples = [];
    for (let i = 0; i < args.samples; i += 1) {
      const sample = await probeTarget(target);
      samples.push(sample);
      csvRows.push(toCsvRow(target, sample, i));
      if (i < args.samples - 1) await sleep(args.intervalMs);
    }
    const summary = summarize(samples);
    results.push({ target, samples, summary });
    const p50 = summary.p50 === null ? '-' : Math.round(summary.p50) + 'ms';
    const p95 = summary.p95 === null ? '-' : Math.round(summary.p95) + 'ms';
    console.log(target.id.padEnd(24) + ' reachable ' + summary.reachable + '/' + summary.samples +
      '  p50 ' + p50 + '  p95 ' + p95 + '  ' + JSON.stringify(summary.codes));
  }
  const report = {
    schema: 1,
    generatedAt: new Date().toISOString(),
    node: process.version,
    samples: args.samples,
    githubProbeAsset: sanitizeUrl(GITHUB_PROBE_ASSET),
    targets: results.map((r) => ({
      id: r.target.id,
      kind: r.target.kind,
      base: sanitizeUrl(r.target.base),
      route: r.target.route || 'direct',
      summary: r.summary,
      samples: r.samples.map((s) => ({ ...s, finalHost: s.finalHost })),
    })),
  };
  if (args.json) {
    writeFileSync(args.json, JSON.stringify(report, null, 2) + '\n');
    console.log('json: ' + args.json);
  }
  if (args.csv) {
    writeFileSync(args.csv, csvRows.join('\n') + '\n');
    console.log('csv: ' + args.csv);
  }
}

if (process.argv[1] && fileURLToPath(import.meta.url) === resolve(process.argv[1])) {
  await main();
}
