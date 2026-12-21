import { test } from 'node:test';
import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { mkdirSync, mkdtempSync, rmSync, writeFileSync, readFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import vm from 'node:vm';
import { decision } from '../../tooling/webui-review.mjs';

test('only exact candidate bytes and explicit cases enter manual review', t => {
  const root = mkdtempSync(join(tmpdir(), 'dsh-evidence-'));
  t.after(() => rmSync(root, {recursive:true, force:true}));
  const candidate = {apk:'a'.repeat(64), layer:'b'.repeat(64)};
  const path = 'docs/migration/parity/review.md';
  mkdirSync(join(root, 'docs/migration/parity'), {recursive:true});
  const ids = decision({}).missing;
  const body = ids.map(id => `WEBUI ${id} PASS apk=${candidate.apk} layer=${candidate.layer}`).join('\n');
  const ref = {path, sha256:createHash('sha256').update(body).digest('hex')};
  const refs = Object.fromEntries(ids.map(id => [id,ref]));
  assert.equal(decision(refs, candidate, root).missing.length, 20);
  writeFileSync(join(root,path),body);
  assert.equal(decision(refs, candidate, root).status, 'manual-review-required');
  assert.equal(decision(refs, {...candidate, apk:'c'.repeat(64)}, root).missing.length, 20);
  assert.deepEqual(decision({...refs, T02:{...ref,path:'../review.md'}}, candidate, root).missing, ['T02']);
  writeFileSync(join(root,path),body+'\n');
  assert.equal(decision(refs, candidate, root).missing.length, 20);
});

test('client touch rule has one owner, respects unmount, and never hooks clicks', () => {
  const source = readFileSync(new URL('../../src/DshMobile.Runtime/Plugins/Responsive/client.js', import.meta.url), 'utf8');
  let mod;
  let current;
  const document = {
    getElementById: id => current?.id === id ? current : null,
    createElement: tag => { assert.equal(tag, 'style'); return {remove(){current = undefined;}}; },
    head:{appendChild(style){assert.equal(current, undefined); current = style;}}
  };
  vm.runInNewContext(source, {window:{__ModuleLoader__:{load:m => {mod=m;}}},document});
  assert.equal(mod.id, 'dshmobile-web-responsive');
  const apply = () => {
    let remove;
    mod.factory().apply({effect:fn => {remove = fn();}});
    return remove;
  };
  const close = apply();
  const duplicate = apply();
  duplicate();
  assert.match(current.textContent, /\[data-plugin-panel\]/);
  assert.match(current.textContent, /width: 48px;\s+height: 48px;/);
  assert.doesNotMatch(current.textContent, /overflow|zoom|pointer-events|!important/);
  close();
  assert.equal(current, undefined);
  apply()();
  assert.equal(current, undefined);
});
