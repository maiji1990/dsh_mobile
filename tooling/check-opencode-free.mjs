// Manual integration check. Use a pinned local npm archive, never npm install.
// No model keys, profile, backend, auth service, clipboard or account operations.
import {execFileSync, spawn} from 'node:child_process';
import {createHash} from 'node:crypto';
import {readFileSync, mkdtempSync, rmSync} from 'node:fs';
import {join, resolve} from 'node:path';
import {tmpdir} from 'node:os';
import {createServer} from 'node:http';
import assert from 'node:assert/strict';
import {once} from 'node:events';

const [, , browser, archive] = process.argv;
assert.ok(browser && archive, 'Pass absolute browser path and dsh-opencode-free-models-0.1.0.tgz');
const hash = bytes => createHash('sha256').update(bytes).digest('hex');
const file = resolve(archive);
assert.equal(hash(readFileSync(file)), '7a1813e552537a18240cdffa9303d28460351fc1ab006b9044acd278365579b9');
const unpack = name => execFileSync('tar', ['-xOf', file, 'package/' + name]);
const client = unpack('lib/client.cjs');
assert.equal(hash(client), 'b65ec168a4130494c5e97838ecf926a4956f298edaed5ba0a9982e36b286b4d4');
assert.equal(hash(unpack('package.json')), 'b4da9654abdb5ffe16e671d867d03eabaa7591f2e03cb7d3c9e2b6852a3b5f4e');
const read = path => readFileSync(new URL('../' + path, import.meta.url), 'utf8');
const review = read('src/DshMobile.Runtime/Plugins/ResponsivePlugin.cs').toLowerCase();
for (const bytes of [client, unpack('package.json')]) assert.ok(review.includes(hash(bytes)));
const local = read('src/DshMobile.Runtime/Plugins/Responsive/client.js')
  .replace('const verifiedFreeModels = false;', 'const verifiedFreeModels = true;');
const sizes = JSON.parse(read('tests/TestVectors/web-plugin-layout.json'));

// Uses the actual client in its disconnected state. No override of fetch or the license result.
async function exercise(sizes) {
  const mods = new Map();
  const cleanups = [];
  window.__ModuleLoader__ = {load:m => mods.set(m.id, m)};
  const root = document.getElementById('sample');
  const doc = root.contentDocument;
  const query = s => doc.querySelector(s);
  const size = s => query(s).getBoundingClientRect();
  const errors = [];
  const verify = (ok, why) => { if (!ok) errors.push(why); };
  const load = src => new Promise((resolve, reject) => {
    const s = doc.createElement('script');
    s.onload = resolve;
    s.onerror = reject;
    s.src = src;
    doc.head.append(s);
  });
  root.contentWindow.__ModuleLoader__ = window.__ModuleLoader__;
  await load('/client.cjs');
  await load('/mobile.js');
  const mount = name => mods.get(name).factory().apply({effect(fn){cleanups.push(fn());}});
  mount('dsh-opencode-free-models');
  for (let i=0; i<100 && !query('.ozf-launcher'); ++i)
    await new Promise(resolve => setTimeout(resolve, 10));
  const launch = '.ozf-launcher', close = '.ozf-auth-close', submit = '.ozf-auth-submit';
  query(launch).click();
  const original = size(close).height;
  const short = size(submit).bottom > root.contentWindow.innerHeight;
  verify(original < sizes.target && short, 'baseline not reproduced');
  mount('dshmobile-web-responsive');
  let tested = 0;
  const input = query('.ozf-auth-box input');
  input.focus();
  for (const width of sizes.widths) for (const height of [236,360,720]) {
    root.width = width;
    root.height = height;
    verify(doc.activeElement === input, 'lost focus');
    if (width > sizes.mobileMax) {
      verify(size(close).height === original, 'wide style leak');
      continue;
    }
    for (const selector of [close, '.ozf-auth-box input', submit]) {
      const field = query(selector);
      field.scrollIntoView({block:'center'});
      const r = size(selector);
      verify(r.height >= sizes.target && r.width >= sizes.target &&
        r.top >= 0 && r.bottom <= height && r.left >= 0 && r.right <= width &&
        field.contains(doc.elementFromPoint(r.x + r.width / 2, r.y + r.height / 2)),
        [width,height,selector]);
    }
    tested++;
  }
  root.width = 360;
  root.height = 300;
  const adapted = size(close).height;
  query(close).click();
  verify(!query(close) && size(launch).height >= sizes.target, 'dismiss');
  verify(root.contentWindow.getComputedStyle(query('.ozf-drawer')).visibility === 'hidden', 'closed drawer');
  query(launch).click();
  verify(!!query(close), 'reopen');
  cleanups.pop()();
  verify(size(close).height === original, 'rollback');
  query(close).click();
  for (const fn of cleanups.reverse()) fn();
  verify(!query(launch) && !query('.ozf-drawer'), 'client cleanup');
  return {original, adapted, short, tested, failures:errors.length, errors:errors.slice(0,5)};
}

const code = 'window.onload=()=>(' + exercise.toString() + ')(' + JSON.stringify(sizes) +
  ').then(r=>navigator.sendBeacon("/result",JSON.stringify(r))).catch(e=>navigator.sendBeacon("/result",JSON.stringify({error:e.name, at:e.stack?.split("\\n")[1]?.slice(-45)})))';
const reply = Promise.withResolvers();
const server = createServer((req, res) => {
  if (req.url === '/result' && req.method === 'POST') {
    let data = '';
    req.on('data', b => { if (data.length < 2048) data += b; });
    req.on('end', () => { res.writeHead(204).end(); reply.resolve(data); });
    return;
  }
  const connect = req.url === '/' ? "'self'" : "'none'";
  res.setHeader('Content-Security-Policy', "default-src 'none'; script-src 'self'; style-src 'unsafe-inline'; connect-src " + connect + "; img-src 'none'; frame-src 'self'; form-action 'none'; base-uri 'none'");
  res.setHeader('Cache-Control','no-store');
  if (req.url === '/') {
    res.writeHead(200, {'Content-Type':'text/html;charset=utf-8'});
    res.end('<!doctype html><iframe id="sample" src="/sample" width="320" height="236"></iframe><script src="/check.js"></script>');
    return;
  }
  if (req.url === '/sample') {
    res.writeHead(200, {'Content-Type':'text/html;charset=utf-8'});
    res.end('<!doctype html><body></body>');
    return;
  }
  const source = new Map([['/check.js', code], ['/mobile.js', local], ['/client.cjs', client]]).get(req.url);
  res.writeHead(source ? 200 : 404, {'Content-Type':'text/javascript;charset=utf-8'});
  res.end(source);
});
await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
const dir = mkdtempSync(join(tmpdir(), 'dsh-free-check-'));
try {
  const child = spawn(browser,['--headless','--no-first-run','--disable-extensions',
    '--disable-background-networking','--user-data-dir=' + join(dir,'profile'),
    '--dump-dom','--virtual-time-budget=4000','http://127.0.0.1:' + server.address().port + '/'],
    {windowsHide:true,timeout:30000,stdio:['ignore','pipe','ignore']});
  child.stdout.resume();
  const done = once(child,'close');
  const timer = setTimeout(()=>reply.resolve('{}'),12000);
  const data = await reply.promise;
  clearTimeout(timer);
  assert.equal((await done)[0], 0);
  const result = JSON.parse(data ?? '{}');
  console.log(result);
  assert.equal(result.tested, sizes.widths.filter(w => w <= sizes.mobileMax).length * 3);
  assert.equal(result.failures,0);
} finally {
  server.close();
  rmSync(dir,{recursive:true,force:true,maxRetries:5,retryDelay:300});
}
