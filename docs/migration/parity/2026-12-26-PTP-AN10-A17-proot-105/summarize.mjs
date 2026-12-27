// Run with Node.js. Verify the crossover design before computing medians.
import { readFileSync } from 'node:fs';
import assert from 'node:assert/strict';

function median(xs) {
  const sorted = xs.toSorted((a, b) => a - b);
  const i = Math.floor(sorted.length / 2);
  return (sorted[i] + sorted[sorted.length - 1 - i]) / 2;
}

for (const [file, variants, blocks, pairs] of [
  ['main.csv', 'ABCDEF', 12, ['AD', 'BC', 'CD', 'BD', 'DE', 'AF', 'AE']],
  ['extra.csv', 'ADG', 6, ['AD', 'DG', 'AG']],
  ['statx.csv', 'ADGH', 12, ['AD', 'DH', 'AH', 'GH', 'AG']],
]) {
  const [header, ...rows] = readFileSync(new URL(file, import.meta.url), 'utf8').trim().split(/\r?\n/);
  assert.equal(header, 'block,variant,node_ms,git_ms,first_output_ms,ready_ms,total_ms,stop_ms,auth_http,interruptions');
  assert.equal(rows.length, (blocks + 1) * variants.length);
  const groups = Array.from({ length: blocks + 1 }, () => new Map());
  for (const row of rows) {
    const [block, variant, ...data] = row.split(',');
    assert.equal(data.length, 8);
    assert.equal(data[6], '401');
    assert.equal(data[7], '0');
    assert.ok(data.slice(0, 6).every(x => Number.isFinite(+x) && +x > 0));
    assert.ok([...variants].includes(variant) && !groups[block].has(variant));
    groups[block].set(variant, data.slice(0, 6).map(Number));
  }
  groups.shift(); // omit warmups
  console.log(file, blocks, 'blocks');
  for (const v of variants) {
    const samples = groups.map(g => g.get(v));
    const p50 = samples[0].map((_, i) => median(samples.map(row => row[i])));
    const p90 = samples.map(row => row[4]).sort((a,b) => a-b)[Math.ceil(blocks * 0.9)-1];
    console.log(v, ...p50.map(ms => ms.toFixed(2)), 'total p90', p90);
  }
  for (const [a,b] of pairs) {
    const deltas = groups.map(g => g.get(b)[4] - g.get(a)[4]);
    console.log(a, '→', b, 'paired median change (ms)', median(deltas).toFixed(2),
      'faster blocks', deltas.filter(d => d < 0).length);
  }
}
