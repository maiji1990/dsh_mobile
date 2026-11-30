import test from 'node:test';
import assert from 'node:assert/strict';
import {
  CSV_COLUMNS,
  DEFAULT_TARGETS,
  GITHUB_PROBE_ASSET,
  applyRoute,
  classify,
  csvEscape,
  isHttps,
  percentile,
  resolveRedirect,
  sanitizeUrl,
  summarize,
  toCsvRow,
} from '../../tooling/net-probe-matrix.mjs';

test('sanitizeUrl 去掉凭据、query 与 fragment，保留路径', () => {
  assert.equal(
    sanitizeUrl('https://user:pass@proxy.example.com/https://github.com/a/b?token=secret#x'),
    'https://proxy.example.com/https://github.com/a/b',
  );
  assert.equal(sanitizeUrl('not a url'), '<invalid-url>');
});

test('isHttps 只接受 https 绝对地址', () => {
  assert.equal(isHttps('https://registry.npmjs.org'), true);
  assert.equal(isHttps('http://registry.npmjs.org'), false);
  assert.equal(isHttps('ftp://x'), false);
  assert.equal(isHttps('registry.npmjs.org'), false);
});

test('applyRoute：direct 原样返回，prefix 拼接，非法一律 null', () => {
  const canonical = 'https://github.com/o/r/releases/download/t/a.zip';
  assert.equal(applyRoute('https://github.com/', canonical, undefined), canonical);
  assert.equal(applyRoute('https://gh-proxy.com/', canonical, 'prefix'), 'https://gh-proxy.com/' + canonical);
  assert.equal(applyRoute('http://gh-proxy.com/', canonical, 'prefix'), null);
  assert.equal(applyRoute('https://gh-proxy.com', canonical, 'prefix'), null, '缺少结尾斜杠必须拒绝');
  assert.equal(applyRoute('https://gh-proxy.com/', 'http://github.com/x', 'prefix'), null);
});

test('resolveRedirect 只接受 https 目标，支持相对地址', () => {
  const from = 'https://github.com/a/b';
  assert.equal(resolveRedirect('https://release-assets.githubusercontent.com/x', from), 'https://release-assets.githubusercontent.com/x');
  assert.equal(resolveRedirect('/next', from), 'https://github.com/next');
  assert.equal(resolveRedirect('http://insecure.example.com/x', from), null);
  assert.equal(resolveRedirect('', from), null);
  assert.equal(resolveRedirect('::::', from), null);
});

test('classify：npm 必须 200 且不是 html，长度 0 视为空响应', () => {
  assert.deepEqual(classify({ status: 200, contentType: 'application/json', contentLength: 2 }, 'npm'), { ok: true, code: 'OK' });
  assert.equal(classify({ status: 200, contentType: 'text/html; charset=utf-8', contentLength: 500 }, 'npm').code, 'PROBE_HTML_RESPONSE');
  assert.equal(classify({ status: 200, contentType: 'application/xhtml+xml' }, 'npm').code, 'PROBE_HTML_RESPONSE');
  assert.equal(classify({ status: 200, contentType: 'application/json', contentLength: 0 }, 'npm').code, 'PROBE_EMPTY_BODY');
  assert.equal(classify({ status: 404, contentType: 'application/json' }, 'npm').code, 'PROBE_HTTP_404');
  assert.equal(classify({ status: 206, contentType: 'application/json' }, 'npm').code, 'PROBE_HTTP_206');
});

test('classify：github 接受 200/206（Range 回退），拒绝 302 与 html', () => {
  assert.equal(classify({ status: 200, contentType: 'application/octet-stream', contentLength: 107 }, 'github').ok, true);
  assert.equal(classify({ status: 206, contentType: 'application/octet-stream', contentLength: 1 }, 'github').ok, true);
  assert.equal(classify({ status: 302, contentType: 'text/html' }, 'github').code, 'PROBE_HTTP_302');
  assert.equal(classify({ status: 200, contentType: 'text/html', contentLength: 100 }, 'github').code, 'PROBE_HTML_RESPONSE');
});

test('classify：传输层错误原样透出稳定码', () => {
  assert.deepEqual(classify({ status: 0, error: 'PROBE_TIMEOUT' }, 'npm'), { ok: false, code: 'PROBE_TIMEOUT' });
  assert.deepEqual(classify({ status: 0, error: 'PROBE_TLS' }, 'github'), { ok: false, code: 'PROBE_TLS' });
});

test('percentile 使用最近秩，空数组返回 null', () => {
  assert.equal(percentile([], 50), null);
  assert.equal(percentile([10], 50), 10);
  assert.equal(percentile([10, 20, 30, 40], 50), 20);
  assert.equal(percentile([10, 20, 30, 40], 95), 40);
});

test('summarize 只统计成功样本的延迟，并给出失败码分布', () => {
  const summary = summarize([
    { ok: true, ttfbMs: 100 },
    { ok: true, ttfbMs: 40 },
    { ok: false, code: 'PROBE_TIMEOUT', ttfbMs: 3000 },
    { ok: false, code: 'PROBE_TIMEOUT', ttfbMs: 3000 },
    { ok: false, code: 'PROBE_HTML_RESPONSE', ttfbMs: 90 },
  ]);
  assert.equal(summary.samples, 5);
  assert.equal(summary.reachable, 2);
  assert.equal(summary.p50, 40);
  assert.equal(summary.min, 40);
  assert.equal(summary.max, 100);
  assert.deepEqual(summary.codes, { PROBE_TIMEOUT: 2, PROBE_HTML_RESPONSE: 1 });
});

test('csvEscape 处理逗号、引号与换行', () => {
  assert.equal(csvEscape('a,b'), '"a,b"');
  assert.equal(csvEscape('say "hi"'), '"say ""hi"""');
  assert.equal(csvEscape('line\nbreak'), '"line\nbreak"');
  assert.equal(csvEscape(null), '');
});

test('toCsvRow 列数与 CSV_COLUMNS 一致且已转义', () => {
  const row = toCsvRow(
    { id: 'npm-official', kind: 'npm', route: 'direct' },
    { ok: true, code: 'OK', status: 200, finalHost: 'registry.npmjs.org', contentType: 'application/json', contentLength: 2, redirects: 0, ttfbMs: 12.34, method: 'HEAD', usedRange: false, error: null },
    0,
  );
  assert.equal(row.split(',').length, CSV_COLUMNS.length);
  assert.ok(row.includes('npm-official,0') === false, 'sample 是数值列，不是字符串拼接');
  assert.ok(row.startsWith('npm-official,npm,direct,0,true,OK,200,registry.npmjs.org'));
});

test('内置目标：id 唯一、全部 https、GitHub 固定资产来自不可变 Release', () => {
  const ids = DEFAULT_TARGETS.map((t) => t.id);
  assert.equal(new Set(ids).size, ids.length);
  for (const target of DEFAULT_TARGETS) {
    assert.equal(isHttps(target.base), true, target.id);
    assert.ok(['npm', 'github'].includes(target.kind), target.id);
  }
  assert.match(GITHUB_PROBE_ASSET, /^https:\/\/github\.com\/maiji1990\/dsh_mobile\/releases\/download\/[^/]+\/[^/]+$/);
});
