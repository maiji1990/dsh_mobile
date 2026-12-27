// Run offline against a locally installed Chromium/Edge binary. No device or account data.
import {spawn} from 'node:child_process';
import {mkdtempSync, readFileSync, rmSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import {createServer} from 'node:http';
import {randomUUID} from 'node:crypto';
import assert from 'node:assert/strict';

const read = name => readFileSync(new URL('../' + name, import.meta.url), 'utf8');
const vector = JSON.parse(read('tests/TestVectors/web-plugin-layout.json'));
const client = 'src/DshMobile.Runtime/Plugins/Responsive/';
assert.equal(JSON.parse(read(client + 'package.json')).version, vector.client);
const fixture = read('tests/fixtures/webui/plugin-compat.html');
assert.ok(fixture.includes(vector.sample));
const html = fixture.replace(/<script src="[^"]+client\.js"><\/script>/,
  () => '<script>' + read(client + 'client.js') + '</script>');
const browser = process.argv[2];
assert.ok(browser, 'Pass the absolute path to Chromium or Edge as the first argument');

function check(v, markup) {
  const frame = document.createElement('iframe');
  frame.height = v.shortHeight;
  frame.width = v.widths[0];
  document.body.append(frame);
  const doc = frame.contentDocument;
  doc.open();
  doc.write(markup);
  doc.close();
  const el = selector => doc.querySelector(selector);
  const bounds = selector => el(selector).getBoundingClientRect();
  const style = selector => frame.contentWindow.getComputedStyle(el(selector));
  const root = doc.documentElement;
  const errors = [];
  let total = 0, mobile = 0, reverted = 0;
  for (const width of v.widths) for (const scale of v.scales) for (const theme of v.themes) {
    frame.width = width;
    root.style.fontSize = scale + '%';
    root.style.colorScheme = theme;
    const verify = (pass, label) => {if (!pass) errors.push([width, scale, theme, label]);};
    const original = bounds('#refresh').height;
    const unrelated = bounds('#unrelated').height;
    const off = frame.contentWindow.mountSample();
    verify(frame.contentWindow.innerWidth === width && root.clientWidth > 0 &&
      root.clientWidth <= width, 'viewport ' + root.clientWidth);
    verify(bounds('#unrelated').height === unrelated, 'unrelated modal changed');
    verify(doc.querySelectorAll('style[id]').length === v.rules.length + 1, 'missing styles');
    if (width <= v.mobileMax) {
      mobile++;
      const overflow = () => root.scrollWidth - root.clientWidth;
      const body = el('[data-plugin-body]');
      const list = el('#tallList');
      body.scrollTop = 140;
      verify(body.scrollTop === 140, 'list not scrollable');
      const detail = el('#details').content.firstElementChild.cloneNode(true);
      body.replaceChildren(detail);
      verify(bounds('[data-plugin-item-detail] button').top >= body.getBoundingClientRect().top &&
        body.scrollTop === 0, 'detail inherited list offset');
      detail.scrollTop = detail.scrollHeight;
      verify(detail.scrollTop > 0 && bounds('#end').bottom <= body.getBoundingClientRect().bottom + 1,
        'last detail action unreachable');
      body.replaceChildren(list);
      body.scrollTop = 0;
      verify(overflow() <= 1, 'overflow ' + overflow());
      const stream = el('#stream');
      stream.textContent = 'a'.repeat(800);
      const image = doc.createElement('img');
      image.width = 2000;
      stream.append(image);
      verify(overflow() <= 1, 'late content ' + overflow());
      stream.replaceChildren();
      verify(bounds('#value').top >= bounds('#key').bottom, 'unstacked fields');
      verify(bounds('#arg').right < bounds('.arg button').left, 'broken arguments');
      verify(el('#value').type === 'password', 'secret');
      verify(style('#unmanagedConnector').minHeight === '28px', 'changed unrelated connector action');
      verify(bounds('#ownedToggle').width === 36 && bounds('#ownedToggle').height === 20,
        'changed third-party switch');
      if (width <= 600) verify(bounds('#detailToggle').width === v.target &&
        bounds('#detailToggle').height === v.target, 'small detail switch');
      const field = bounds('#customSource'), source = bounds('#registry > div');
      verify(field.right <= source.right && field.left >= source.left &&
        field.height >= v.target, 'clipped registry field');
      verify(el('#name').scrollWidth <= el('#name').clientWidth + 1, 'title');
      for (const selector of ['#code','#table']) {
        const block = el(selector);
        block.scrollLeft = block.scrollWidth;
        verify(block.scrollLeft > 0 && block.scrollLeft + block.clientWidth >= block.scrollWidth - 1, selector);
      }
      for (const selector of ['#refresh','#mineAction','#connectorTitle','#connectorAction',
          '#uninstall','#account','#save','#remove','#source','#close','#ok','#cancel',
          '[data-cordis-approve]','[data-cordis-decline]','[data-cordis-remove]']) {
        const rect = bounds(selector);
        verify(rect.height >= v.target && rect.width >= v.target, 'small ' + selector);
      }
      for (const selector of ['#close','#source','#ok','#cancel']) {
        el(selector).scrollIntoView({block:'center'});
        const box = bounds('#installer'), target = bounds(selector);
        verify(target.top >= box.top - 1 && target.bottom <= box.bottom + 1, 'unreachable ' + selector);
        verify(el(selector).contains(doc.elementFromPoint(target.left + target.width / 2,
          target.top + target.height / 2)), 'covered ' + selector);
      }
      el('#save').click();
      verify(doc.activeElement === el('#account'), 'invalid field focus');
      el('#account').value = 'sample@example.invalid';
      verify(el('#account').checkValidity(), 'field correction');
      el('#account').value = '';
      frame.height = 99;
      const editor = el('#shortDraft');
      editor.focus();
      verify(style('#draftCard').position === 'fixed' && bounds('#shortDraft').top >= -1 &&
        bounds('#shortDraft').bottom <= 100, 'short keyboard viewport');
      el('#emptyDraft').dataset.contentPhase = 'active';
      verify(style('#draftCard').position !== 'fixed','existing chat moved');
      el('#emptyDraft').dataset.contentPhase = 'hero';
      frame.height = v.shortHeight;
      verify(style('#draftCard').position !== 'fixed' && doc.activeElement === editor &&
        editor.textContent === '本地草稿', 'draft not retained on resize');
      editor.blur();
      for (const [index, name] of v.rules.entries()) {
        const rule = doc.getElementById('dshmobile-web-responsive-' + name);
        rule.sheet.disabled = true;
        const [selector, property] = [['#name','whiteSpace'],['#code','overflowX'],['#source','minHeight'],
          ['#value','minHeight'],['[data-cordis-approve]','minHeight']][index];
        const before = style(selector)[property];
        rule.sheet.disabled = false;
        verify(style(selector)[property] !== before, 'independent ' + name);
        reverted++;
      }
      const calibration = doc.createElement('div');
      calibration.style.width = '2000px';
      calibration.style.height = '1px';
      doc.body.append(calibration);
      verify(overflow() > 100, 'overflow detector');
      calibration.remove();
      const config = el('[data-plugin-config]');
      config.removeAttribute('data-plugin-config');
      verify(style('#code').overflowX !== 'auto' && bounds('#refresh').height >= v.target,
        'missing slot');
      config.setAttribute('data-plugin-config','');
    } else {
      verify(bounds('#refresh').height === original && bounds('#value').top < bounds('#key').bottom,
        'desktop layout changed');
    }
    off();
    verify(doc.querySelectorAll('style[id]').length === 0 && bounds('#refresh').height === original, 'cleanup');
    total++;
  }
  return {total, mobile, reverted, failures:errors.length, errors:errors.slice(0,15)};
}

const dir = mkdtempSync(join(tmpdir(), 'dshmobile-layout-'));
const path = '/' + randomUUID();
const input = JSON.stringify(html).replaceAll('<', '\\u003c');
const page = '<!doctype html><body><script>const send=r=>navigator.sendBeacon(location.pathname, JSON.stringify(r));' +
  'window.onerror=(e,s,l)=>send({error:e,line:l});send((' + check.toString() + ')(' +
  JSON.stringify(vector) + ',' + input + '))</script>';
const result = Promise.withResolvers();
const server = createServer((req, res) => {
  if (req.url !== path) return res.writeHead(404).end();
  if (req.method === 'GET') return res.writeHead(200, {'Content-Type':'text/html; charset=utf-8'}).end(page);
  if (req.method !== 'POST' || req.headers.origin !== origin) return res.writeHead(403).end();
  let body = '';
  req.on('data', b => { if (body.length < 8192) body += b; });
  req.on('end', () => { res.writeHead(204).end(); result.resolve(body); });
});
await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
const origin = 'http://127.0.0.1:' + server.address().port;
const child = spawn(browser, ['--headless','--no-first-run','--disable-background-networking',
  '--disable-extensions', '--user-data-dir=' + join(dir,'profile'), '--dump-dom', origin + path],
  {windowsHide:true, stdio:['ignore','ignore','inherit']});
const timeout = setTimeout(() => result.reject(Error('No result from local fixture')), 30000);
child.on('error', result.reject);
const exit = new Promise(resolve => child.once('close', resolve));
try {
  const report = JSON.parse(await result.promise);
  assert.ok(!report.error, JSON.stringify(report));
  console.log(report);
  assert.equal(report.total, vector.widths.length * vector.scales.length * vector.themes.length);
  assert.ok(report.mobile > 0 && report.reverted === report.mobile * vector.rules.length);
  assert.equal(report.failures, 0);
} finally {
  clearTimeout(timeout);
  server.close();
  if (child.exitCode == null) {
    const stop = setTimeout(() => child.kill(), 3000);
    await exit;
    clearTimeout(stop);
  }
  rmSync(dir, {recursive:true, force:true, maxRetries:5, retryDelay:300});
}
