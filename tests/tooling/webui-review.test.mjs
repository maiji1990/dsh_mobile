import test from 'node:test';
import assert from 'node:assert/strict';
import { summarize, compare, layout, decision } from '../../tooling/webui-review.mjs';

test('root overflow differs from intentional horizontal scroll inside a code block', () => {
  const box = { width: 359, root: 359, block: 1600, right: 359, sendBottom: 300, viewportBottom: 304 };
  assert.deepEqual(layout(box), { overflow: 0, obscured: 0, localScroll: true });
  assert.equal(layout({...box, root: 520}).overflow, 161);
  assert.equal(layout({...box, sendBottom: 334}).obscured, 30);
  assert.throws(() => layout({...box, width: 0}));
});

test('failed and recycled samples are not hidden or mixed with retained pages', () => {
  const item = {group:'C', stage:'retained', ms:10, outcome:'ok', endpoint:'input', navigations:0};
  const result = summarize([item, {...item, ms:100}, {...item, outcome:'timeout', ms:5000},
    {...item, stage:'recycled', navigations:1}]);
  assert.equal(result['C/retained'].p95, 100);
  assert.equal(result['C/retained'].timeout, 1);
  assert.equal(result['C/retained'].failureRate, 1/3);
  assert.equal(result['C/recycled'].total, 1);
  assert.throws(() => summarize([]));
  assert.throws(() => summarize([{...item, endpoint:'pageFinished'}]));
  assert.throws(() => summarize([{...item, navigations:1}]));
  assert.throws(() => summarize([{...item, ms:-5}]));
  assert.equal(summarize([{...item, outcome:'failed'}])['C/retained'].p50, null);
});

test('missing baseline or observations never imply approval', () => {
  assert.throws(() => compare(0, 2));
  assert.equal(compare(100, 112), 0.12);
  assert.equal(decision({}).status, 'keep-native');
  assert.equal(decision({T01:true}).missing.length, 20);
  assert.equal(decision({T01:'pass'}).missing.length, 20);
});
