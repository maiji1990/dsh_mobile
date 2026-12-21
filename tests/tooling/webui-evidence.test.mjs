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
  const styles = new Map();
  const document = {
    getElementById: id => styles.get(id),
    createElement: tag => { assert.equal(tag, 'style'); return {remove(){styles.delete(this.id);}}; },
    head:{appendChild(style){assert.ok(!styles.has(style.id)); styles.set(style.id, style);}}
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
  const current = styles.get('dshmobile-web-responsive-v2');
  const vector = JSON.parse(readFileSync(new URL('../TestVectors/web-plugin-layout.json', import.meta.url)));
  assert.equal(vector.rules.length, 5);
  assert.equal(styles.size, vector.rules.length + 1);
  for (const name of vector.rules) {
    const rule = styles.get('dshmobile-web-responsive-' + name).textContent;
    assert.match(rule, /^@media \(max-width: 767px\)/);
    assert.doesNotMatch(rule, /overflow[^:]*:\s*(hidden|clip)|zoom|pointer-events|!important|@import|url\(/);
  }
  assert.match(current.textContent, /\[data-plugin-panel\]/);
  assert.match(current.textContent, /width: 48px;\s+height: 48px;/);
  assert.match(current.textContent, /^\s*button\[data-sidebar-opener\],/m);
  assert.match(current.textContent, /\[data-plugin-panel\] \[data-plugin-config\]/);
  assert.match(current.textContent, /\[data-composer-card\] \[data-input-scroll\]/);
  assert.match(current.textContent, /overflow-wrap: anywhere/);
  const draft = /\[data-conversation-content\]\[data-content-phase="hero"\] \[data-composer-card\]:focus-within\s*\{[^{}]*\}/;
  const compact = current.textContent.match(draft)?.[0] ?? '';
  assert.match(compact, /max-block-size: 100dvh;/);
  assert.match(compact, /overflow-y: auto;/);
  assert.doesNotMatch(compact, /overflow[^:]*:\s*(hidden|clip)/);
  const remaining = current.textContent.replace(draft, '');
  assert.doesNotMatch(remaining, /overflow(?!-wrap)|position:\s*fixed/);
  assert.doesNotMatch(current.textContent, /zoom|pointer-events|!important/);
  close();
  assert.equal(styles.size, 0);
  for (let i=0; i<20; i++) { apply()(); assert.equal(styles.size, 0); }
  const append = document.head.appendChild;
  document.head.appendChild = style => {
    if (style.id.endsWith('-install')) throw Error('isolated fixture error');
    append(style);
  };
  const unload = apply();
  assert.equal(styles.size, 5);
  assert.ok(styles.has('dshmobile-web-responsive-connectors'));
  unload();
  assert.equal(styles.size, 0);
});

test('viewport reports clipped and recovered fields without inspecting input or accumulating listeners', () => {
  const source = readFileSync(new URL('../../src/DshMobile.Runtime/Plugins/Responsive/client.js', import.meta.url), 'utf8');
  const listeners = new Map(), signals = [];
  let frame, disposed, mod;
  const subscribe = (name, fn, opts) => {
    listeners.set(name, fn);
    opts.signal.addEventListener('abort', () => listeners.delete(name));
  };
  const vp = {height:300, width:360, offsetTop:0, offsetLeft:0, addEventListener:subscribe};
  const window = {visualViewport:vp, location:{hostname:'127.0.0.1'}, __ModuleLoader__:{load:m=>{mod=m;}}};
  window.top = window;
  const document = {addEventListener:subscribe, getElementById:()=>null,
    createElement:()=>({remove(){}}), head:{appendChild(){}},
    activeElement:{matches:()=>true, get value(){throw Error('private');},
      getBoundingClientRect:()=>({left:1,right:150,top:180,bottom:230,width:149,height:50})}};
  vm.runInNewContext(source,{window,document,AbortController,
    console:{info:v=>signals.push(v)},requestAnimationFrame:fn=>{frame=fn;return 1;},
    cancelAnimationFrame:()=>{frame=undefined;}});
  mod.factory().apply({effect:fn=>{disposed=fn();}});
  for (const height of [300,180,178,300]) {
    vp.height=height;
    listeners.get('resize')();
    listeners.get('scroll')();
    frame();
  }
  assert.deepEqual(signals,['dshmobile:field-visible','dshmobile:field-clipped','dshmobile:field-visible']);
  disposed();
  assert.equal(listeners.size,0);
});

test('composer timings wait for an editable visible hit, trust only real events and stop on unmount', () => {
  const source = readFileSync(new URL('../../src/DshMobile.Runtime/Plugins/Responsive/client.js', import.meta.url), 'utf8');
  let mod, frame, changed, cleanup, timeout, hit = false, connected = true;
  const signals = [], listeners = new Map();
  const editor = {
    isConnected:true, isContentEditable:false, closest:() => null,
    getBoundingClientRect:() => ({left:10, top:10, width:150, height:40}),
    contains:element => element === editor,
    addEventListener(name, fn, options) {
      assert.ok(options.passive);
      listeners.set(name, fn);
      options.signal.addEventListener('abort', () => listeners.delete(name));
    },
    removeEventListener(name) { listeners.delete(name); }
  };
  const document = {
    body:{}, getElementById:() => null, createElement:() => ({remove(){}}), head:{appendChild(){}},
    querySelector:() => editor, elementFromPoint:() => hit ? editor : null
  };
  const window = {location:{hostname:'127.0.0.1'}, __ModuleLoader__:{load:m => {mod=m;}},
    visualViewport:{width:360, height:20, offsetTop:0, offsetLeft:0}};
  window.top = window;
  vm.runInNewContext(source, {window, document, AbortController,
    MutationObserver:class {
      constructor(fn){changed = fn;}
      observe(){connected = true;}
      disconnect(){connected = false;}
    },
    requestAnimationFrame(fn){frame = fn; return 1;}, cancelAnimationFrame(){frame = undefined;},
    setTimeout(fn){timeout = fn; return 1;}, clearTimeout(){timeout = undefined;},
    console:{info:msg => signals.push(msg)}
  });
  const start = () => mod.factory().apply({effect:fn => {cleanup = fn();}});
  const tick = () => {const next = frame; frame = undefined; next();};
  start();
  tick();
  assert.equal(frame, undefined);
  editor.isContentEditable = true;
  changed(); tick();
  window.visualViewport.height = 360;
  tick();
  assert.deepEqual(signals, ['dshmobile:mounted','dshmobile:editor-found']);
  hit = true;
  tick();
  assert.equal(connected, false);
  listeners.get('input')({isTrusted:false});
  assert.deepEqual(signals, ['dshmobile:mounted','dshmobile:editor-found','dshmobile:editable']);
  listeners.get('focus')({isTrusted:true});
  listeners.get('input')({isTrusted:true});
  tick();
  assert.deepEqual(signals, ['dshmobile:mounted','dshmobile:editor-found','dshmobile:editable','dshmobile:focus','dshmobile:input','dshmobile:feedback']);
  assert.equal(listeners.size, 0);
  assert.equal(timeout, undefined);
  cleanup();
  start(); tick(); cleanup();
  assert.equal(listeners.size, 0);
  start(); tick();
  listeners.get('beforeinput')({isTrusted:true});
  changed();
  tick();
  assert.deepEqual(signals.slice(-3), ['dshmobile:beforeinput','dshmobile:mutation','dshmobile:feedback']);
  assert.equal(listeners.size, 0);
  cleanup();
  start(); timeout();
  assert.equal(connected, false);
  assert.equal(frame, undefined);
});
