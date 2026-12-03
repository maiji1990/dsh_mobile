#!/usr/bin/env node
// 更新 release/<channel>.json 中的 app 制品条目（ADR-0049）。
// 与 src/DshMobile.Android/PackageIdentity.props 使用完全相同的版本与 versionCode 规则；
// 只修改 kind === "app" 且同 abi 的条目，保留 runtime / dsh / 其它 abi 条目。
//
//   node tooling/update-app-release-spec.mjs --spec release/preview.json --version <v>
//        --version-code <n> --file <apk> --release-tag <tag> [--abi universal]
//        [--version-build <0..9>] [--min-app-version <v>]
//
// 依赖零第三方包；作为模块导入时可复用 deriveVersionCode / updateAppReleaseSpec / parseCliArgs。

import { readFileSync, writeFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { SpecError } from './release-manifest-build.mjs';

export { SpecError };

// 与 PackageIdentity.props 严格一致：正式版、预览版 preview.1..79、候选版 rc.1..10。
const STABLE_VERSION = /^(\d{1,3})\.(\d{1,2})\.(\d{1,2})$/;
const PREVIEW_VERSION = /^(\d{1,3})\.(\d{1,2})\.(\d{1,2})-preview\.([1-9]|[1-7][0-9])$/;
const RC_VERSION = /^(\d{1,3})\.(\d{1,2})\.(\d{1,2})-rc\.([1-9]|10)$/;
const ABI = /^[a-z0-9][a-z0-9_-]{0,31}$/;
const FILE = /^[A-Za-z0-9][A-Za-z0-9._+-]{0,127}$/;
const TAG = /^[A-Za-z0-9][A-Za-z0-9._+-]{0,127}$/;
// minAppVersion 沿用 release-manifest-build.mjs 的版本形态，保持两份规格可互相消费。
const VERSION = /^v?[0-9][0-9A-Za-z.+-]{0,63}$/;
const MAX_VERSION_CODE = 2147483647;

function need(condition, message) {
  if (!condition) throw new SpecError(message);
}

function combineVersionCode(match, slot) {
  return Number(match[1]) * 1000000 + Number(match[2]) * 10000 + Number(match[3]) * 100 + slot;
}

/** 纯函数：按 PackageIdentity.props 的规则推导 versionCode；非法版本或 build 抛 SpecError。 */
export function deriveVersionCode(version, build = 0) {
  const versionText = typeof version === 'string' ? version : '';
  const buildText = typeof build === 'string' ? build : String(build);
  need(/^(0|[1-9][0-9]*)$/.test(buildText), `DshVersionBuild must be a non-negative integer without leading zeros, got ${build}`);
  const buildNumber = Number(buildText);

  const stableMatch = STABLE_VERSION.exec(versionText);
  if (stableMatch) {
    need(buildNumber <= 9, `stable version ${version} requires DshVersionBuild 0..9, got ${build}`);
    return combineVersionCode(stableMatch, 90 + buildNumber);
  }

  const previewMatch = PREVIEW_VERSION.exec(versionText);
  if (previewMatch) {
    need(buildNumber === 0, `preview version ${version} requires DshVersionBuild 0, got ${build}`);
    return combineVersionCode(previewMatch, Number(previewMatch[4]));
  }

  const rcMatch = RC_VERSION.exec(versionText);
  if (rcMatch) {
    need(buildNumber === 0, `rc version ${version} requires DshVersionBuild 0, got ${build}`);
    return combineVersionCode(rcMatch, 79 + Number(rcMatch[4]));
  }

  throw new SpecError(`version must be major.minor.patch, major.minor.patch-preview.1..79 or major.minor.patch-rc.1..10; got ${version}`);
}

/** 纯函数：返回更新后的规格副本，不修改入参。 */
export function updateAppReleaseSpec(spec, options) {
  need(spec !== null && typeof spec === 'object' && !Array.isArray(spec), 'spec must be a JSON object');
  need(Array.isArray(spec.artifacts), 'spec.artifacts must be an array');
  const settings = options ?? {};
  const abi = settings.abi ?? 'universal';
  const versionBuild = settings.versionBuild ?? 0;
  const { version, versionCode, file, releaseTag, minAppVersion } = settings;

  need(ABI.test(abi), `abi is malformed: ${abi}`);
  const derivedVersionCode = deriveVersionCode(version, versionBuild);
  need(Number.isInteger(versionCode) && versionCode >= 1 && versionCode <= MAX_VERSION_CODE, `versionCode must be an integer 1..${MAX_VERSION_CODE}, got ${versionCode}`);
  need(versionCode === derivedVersionCode, `versionCode ${versionCode} does not match version ${version} (derived ${derivedVersionCode})`);
  need(typeof file === 'string' && FILE.test(file) && file.endsWith('.apk'), `file must be a plain .apk file name, got ${file}`);
  need(TAG.test(releaseTag ?? ''), `releaseTag is malformed: ${releaseTag}`);
  need(minAppVersion === undefined || (typeof minAppVersion === 'string' && VERSION.test(minAppVersion)), 'minAppVersion is malformed');

  // 发布通道只增不减：同 abi 的 app 条目 versionCode 不得持平或下降（ADR-0049）。
  for (const existing of spec.artifacts) {
    if (existing && existing.kind === 'app' && existing.abi === abi && Number.isInteger(existing.versionCode) && existing.versionCode >= versionCode) {
      throw new SpecError(`refusing to downgrade app (${abi}): existing versionCode ${existing.versionCode} >= new ${versionCode}`);
    }
  }

  const newEntry = { kind: 'app', version, abi, file, releaseTag, versionCode };
  if (minAppVersion !== undefined) newEntry.minAppVersion = minAppVersion;

  let replaced = false;
  const artifacts = spec.artifacts.map((existing) => {
    if (existing && existing.kind === 'app' && existing.abi === abi) {
      replaced = true;
      return newEntry;
    }
    return existing;
  });
  if (!replaced) artifacts.push(newEntry);
  return { ...spec, artifacts };
}

/** 纯函数：解析 CLI 参数，返回 camelCase 选项对象。 */
export function parseCliArgs(argv) {
  const optionToKey = new Map([
    ['--spec', 'spec'],
    ['--version', 'version'],
    ['--version-code', 'versionCode'],
    ['--version-build', 'versionBuild'],
    ['--file', 'file'],
    ['--release-tag', 'releaseTag'],
    ['--abi', 'abi'],
    ['--min-app-version', 'minAppVersion'],
  ]);
  const parsed = { abi: 'universal', versionBuild: 0 };
  const seen = new Set();

  for (let index = 0; index < argv.length; index += 1) {
    const name = argv[index];
    need(optionToKey.has(name), `unknown argument: ${name}`);
    need(!seen.has(name), `${name} is given more than once`);
    const value = argv[index + 1];
    need(value !== undefined && value !== '' && !value.startsWith('--'), `${name} requires a value`);
    seen.add(name);
    index += 1;

    const key = optionToKey.get(name);
    if (key === 'versionCode' || key === 'versionBuild') {
      const number = Number(value);
      need(Number.isInteger(number), `${name} must be an integer, got ${value}`);
      parsed[key] = number;
    }
    else {
      parsed[key] = value;
    }
  }

  for (const [optionName, key] of [['--spec', 'spec'], ['--version', 'version'], ['--version-code', 'versionCode'], ['--file', 'file'], ['--release-tag', 'releaseTag']]) {
    need(parsed[key] !== undefined, `${optionName} is required`);
  }
  return parsed;
}

/** 稳定序列化：2 空格缩进 + 末尾换行（与仓库内 JSON 规格一致）。 */
export function serializeSpec(spec) {
  return JSON.stringify(spec, null, 2) + '\n';
}

function main() {
  const options = parseCliArgs(process.argv.slice(2));
  const specPath = resolve(options.spec);
  const spec = JSON.parse(readFileSync(specPath, 'utf8'));
  const updated = updateAppReleaseSpec(spec, options);
  writeFileSync(specPath, serializeSpec(updated));
  console.log(`${specPath}: app ${options.version} (${options.abi}) versionCode ${options.versionCode} -> ${options.releaseTag}`);
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  try {
    main();
  }
  catch (error) {
    console.error(error instanceof SpecError ? `spec error: ${error.message}` : error);
    process.exit(2);
  }
}
