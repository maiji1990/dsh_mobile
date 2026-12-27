// Run with Node from any working directory. Requires only the adjacent, redacted CSVs.
import { readFileSync } from 'node:fs'
import assert from 'node:assert/strict'

function load(file) {
  const [head, ...lines] = readFileSync(new URL(file, import.meta.url), 'utf8').trim().split(/\r?\n/)
  const fields = head.split(',')
  return lines.map(line => {
    const row = line.split(',')
    assert.equal(row.length, fields.length)
    return Object.fromEntries(fields.map((k, i) => [k, /^-?\d+$/.test(row[i]) ? Number(row[i]) : row[i]]))
  })
}

const sorted = a => a.slice().sort((x, y) => x - y)
const median = a => (sorted(a)[(a.length - 1) >> 1] + sorted(a)[a.length >> 1]) / 2
const range = a => [Math.min(...a), Math.max(...a)].join('..')

function compare(data, columns) {
  const ids = [...new Set(data.map(r => r.pair))]
  const groups = ids.map(id => {
    const rows = data.filter(r => r.pair === id)
    assert.equal(rows.length, 2)
    return ['PRoot', 'chroot'].map(b => {
      const row = rows.find(r => r.backend === b)
      assert.ok(row)
      return row
    })
  })
  assert.ok(groups.length > 0)
  const out = columns.map(k => {
    const p = groups.map(([a]) => a[k])
    const c = groups.map(([, b]) => b[k])
    assert.ok([...p, ...c].every(v => Number.isFinite(v) && v >= 0), k)
    const dp = p.map((v, i) => v - c[i])
    return {
      ms: k, PRoot: median(p), chroot: median(c),
      'PRoot range': range(p), 'chroot range': range(c),
      'reduction %': median(p) ? (100 * (1 - median(c) / median(p))).toFixed(1) : 'n/a',
      'paired P-C': median(dp), 'C wins': dp.filter(x => x > 0).length + '/' + ids.length
    }
  })
  console.table(out)
}
const pages = load('startup.csv')
assert.equal(pages.filter(r => r.group === 'warm').length, 2)
const runs = pages.filter(r => r.group === 'page')
assert.equal(runs.length, 20)
assert.equal(new Set(pages.map(r => r.pageId)).size, pages.length)
assert.equal(runs.map(r => r.backend[0].toUpperCase()).join(''), 'PCCP'.repeat(5))
for (const r of pages) {
  assert.ok(r.hostMs > 0 && r.navigateMs > 0 && r.commitMs >= r.navigateMs && r.documentMs >= r.commitMs)
  assert.ok(r.wsMs >= r.navigateMs && r.firstEditorMs >= r.commitMs && r.editorMs >= r.firstEditorMs)
  r.afterHostMs = r.editorMs - r.hostMs
  r.afterNavMs = r.editorMs - r.navigateMs
}
console.log('WebUI — tap to native callback or first editable field')
compare(runs, ['hostMs', 'navigateMs', 'commitMs', 'wsMs', 'documentMs', 'editorMs', 'afterHostMs', 'afterNavMs', 'pollMs'])

const history = load('startup-with-history.csv')
assert.equal(history.length, 8)
assert.equal(history.map(r => r.backend[0].toUpperCase()).join(''), 'CPPCCPPC')
assert.equal(new Set([...history, ...pages].map(r => r.pageId)).size, 30)
console.log('WebUI — separate secondary check before the model sessions')
compare(history, ['hostMs', 'commitMs', 'editorMs'])

const turns = load('turns.csv')
const main = turns.filter(t => t.group === 'main')
const pilots = turns.filter(t => t.group === 'pilot')
assert.equal(turns.length, 30)
assert.equal(pilots.length, 6)
assert.equal(main.length, 24)
assert.equal(new Set(main.map(t => t.case)).size, 8)
const types = { chat: 0, read: 1, bash: 2, grep: 3 }
for (const t of turns) {
  assert.equal(t.toolCode, types[t.task])
  if (t.group === 'main') {
    const launch = history.find(r => r.run === t.run)
    assert.equal(launch?.backend, t.backend)
    assert.equal(launch?.pair, t.pair)
    assert.equal(t.case, t.run)
  }
  assert.equal(t.calls, t.task === 'chat' ? 0 : 1)
  assert.equal(t.calls, t.results)
  assert.equal(t.assistantEvents, 1 + t.calls)
  assert.ok(t.toDshMs >= 0 && t.turnMs > 0 && t.firstBusyMs > 0)
  assert.ok(t.toCallMs + t.toolMs <= t.lastMessageMs && t.lastMessageMs <= t.turnMs)
  if (t.task === 'bash') {
    assert.equal(t.group, 'pilot')
    assert.equal(t.errors, 1)
    assert.equal(t.sandboxBlocked, 1)
    assert.equal(t.expected, 0)
    assert.equal(t.completed, 0)
    assert.equal(t.doneMs, '')
    continue
  }
  assert.equal(t.errors + t.sandboxBlocked, 0)
  assert.equal(t.completed, 1)
  assert.equal(t.expected, 1)
  assert.ok(t.doneMs >= t.replyMs && t.replyMs > 0)
  t.overheadMs = t.doneMs - t.turnMs
}
for (const task of ['chat', 'read', 'grep']) {
  const matched = main.filter(t => t.task === task)
  assert.equal(matched.map(t => t.backend[0].toUpperCase()).join(''), 'CPPCCPPC')
  assert.equal(matched.length, 8)
  assert.equal(new Set(matched.map(t => t.run)).size, 8)
  console.log(task)
  compare(matched, ['toDshMs', 'firstBusyMs', 'replyMs', 'doneMs', 'turnMs', 'overheadMs',
    ...(task === 'chat' ? [] : ['toCallMs', 'toolMs']), 'lastPollMs'])
}
console.log('All 20 timed launches, 8 launches with history, 24 main turns and 6 pilot turns accounted for, including 2 sandbox errors.')
