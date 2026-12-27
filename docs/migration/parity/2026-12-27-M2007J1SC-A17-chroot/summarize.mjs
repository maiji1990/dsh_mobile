import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'

const metrics = ['node_ms', 'git_ms', 'fs_ms', 'first_output_ms', 'ready_ms', 'total_ms', 'page_ms', 'stop_ms']
const order = ['CPA', 'APC', 'PCA', 'CAP', 'CPA', 'PAC', 'ACP', 'PAC', 'ACP', 'CPA', 'CAP', 'APC', 'PCA']
assert.equal(order.length, 13)
for (const s of ['APC', 'ACP', 'PAC', 'PCA', 'CAP', 'CPA']) {
  assert.equal(order.slice(1).filter(x => x === s).length, 2)
}

function loadBlocks(file) {
  const path = new URL(file, import.meta.url)
  const [columns, ...data] = readFileSync(path, 'utf8').trim().split(/\r?\n/)
  const names = columns.split(',')
  assert.deepEqual(names, ['block', 'variant', ...metrics, 'auth_http', 'login_http', 'page_http', 'replay_http', 'interruptions', 'foreground'])
  assert.equal(data.length, 3 * order.length)
  const blocks = order.map(() => ({}))
  for (const [i, line] of data.entries()) {
    const parts = line.split(',')
    const b = Math.floor(i / 3)
    assert.equal(parts.length, names.length)
    assert.deepEqual(parts.slice(0, 2), [String(b), order[b][i % 3]])
    assert.deepEqual(parts.slice(-6), ['401', '303', '200', '403', '0', '0'])
    const item = blocks[b][parts[1]] = {}
    for (const m of metrics) {
      item[m] = Number(parts[names.indexOf(m)])
      assert(Number.isFinite(item[m]) && item[m] > 0, line)
    }
    assert(item.page_ms >= item.total_ms)
    assert(item.total_ms >= item.ready_ms)
  }
  return blocks.slice(1)
}

function median(values) {
  const sorted = [...values].sort((a, b) => a - b)
  assert(sorted.length > 0)
  const half = Math.floor(sorted.length / 2)
  return sorted.length % 2 ? sorted[half] : (sorted[half - 1] + sorted[half]) / 2
}

const fixed = n => (Math.round((n + 1e-8) * 100) / 100).toFixed(2)
const first = loadBlocks('samples.csv')
const repeat = loadBlocks('repeat.csv')
assert.notDeepEqual(first, repeat)
console.log('run,blocks,metric,A_ms,P_ms,C_ms,C_vs_P_paired_pct,C_faster_pairs,C_vs_A_paired_pct,P_vs_A_paired_pct')
for (const [label, pairs] of [['first', first], ['repeat', repeat], ['combined', [...first, ...repeat]]]) {
  for (const m of metrics) {
    const group = k => fixed(median(pairs.map(x => x[k][m])))
    const diff = (a, b) => fixed(median(pairs.map(x => 100 * (x[a][m] / x[b][m] - 1))))
    const wins = pairs.filter(x => x.C[m] < x.P[m]).length
    console.log([label, pairs.length, m, group('A'), group('P'), group('C'), diff('C', 'P'), wins, diff('C', 'A'), diff('P', 'A')].join(','))
  }
}
