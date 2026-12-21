// Offline review of sanitized numeric samples. Never auto-enable a surface or publish an artifact.
import { readFileSync } from 'node:fs';
import { pathToFileURL } from 'node:url';
import { createHash } from 'node:crypto';
import { lstatSync, realpathSync } from 'node:fs';
import { resolve } from 'node:path';

function positive(value) {
  if (!Number.isFinite(value) || value <= 0) throw Error('WEB_INVALID_MEASUREMENT');
  return value;
}

export function layout({width, root, block, right, sendBottom, viewportBottom}) {
  [width, root, block, right, sendBottom, viewportBottom].forEach(positive);
  return {
    overflow: Math.max(0, root - width, right - width),
    obscured: Math.max(0, sendBottom - viewportBottom),
    localScroll: block > width && right <= width
  };
}

export function summarize(rows) {
  if (!Array.isArray(rows) || !rows.length) throw Error('WEB_NO_SAMPLES');
  const samples = new Map();
  const targets = new Map([['shell','visible'], ['cold','input'], ['ready','input'],
    ['retained','input'], ['recycled','input'], ['model','token'], ['ime','feedback'],
    ['scroll','frame'], ['pss','KiB']]);
  for (const {group, stage, ms, kib, endpoint, outcome, navigations} of rows) {
    if (!['A','B','C','D'].includes(group) || !targets.has(stage) || targets.get(stage) !== endpoint ||
        !['ok','failed','timeout'].includes(outcome) ||
        (stage === 'retained' && outcome === 'ok' && navigations !== 0)) throw Error('WEB_INVALID_SAMPLE');
    const key = group + '/' + stage;
    if (!samples.has(key)) samples.set(key, {ok:[], timeout:0, failed:0});
    const values = samples.get(key);
    if (outcome === 'ok') values.ok.push(positive(stage === 'pss' ? kib : ms));
    else values[outcome]++;
  }
  const summary = {};
  for (const [key, {ok, timeout, failed}] of samples) {
    ok.sort((a,b) => a - b);
    const total = ok.length + timeout + failed;
    const pct = p => ok[Math.ceil(ok.length * p) - 1] ?? null;
    summary[key] = { total, success:ok.length, timeout, failed, failureRate:(timeout + failed) / total,
      p50:pct(.50), p95:pct(.95), max:pct(1) };
    if (key.endsWith('/scroll') && ok.length)
      summary[key].overBudget60Hz = ok.filter(ms => ms > 1000 / 60).length / ok.length;
  }
  return summary;
}

// One capture must come from a single app process. Emit only numeric timings
// and fixed categories. A visible editor is not evidence of accepted input.
export function portalStages(lines) {
  const pages = new Map();
  const allowed = new Set(['navigate','commit','document','mounted','editor-found','editable',
    'focus','beforeinput','input','mutation','feedback','field-clipped','field-visible']);
  for(const line of lines) {
    const stage = line.match(/portal-lab stage=([a-z-]+) elapsed_ms=(\d{1,9}) width=\d+ height=\d+ page_id=(\d{1,9})\s*$/);
    const hold = line.match(/portal-lab hold=(True|False) page_id=(\d{1,9}) elapsed_ms=(\d{1,9})\s*$/);
    if (stage && allowed.has(stage[1])) {
      const [,name,elapsed,id] = stage;
      if (name === 'navigate') {
        if (pages.has(id)) throw Error('WEB_REUSED_PAGE_ID');
        pages.set(id,{stages:{},heldMs:0,holds:0,clipped:0});
      }
      const page = pages.get(id);
      if (!page) continue;
      if(name === 'field-clipped') page.clipped++;
      page.stages[name] ??= Number(elapsed);
    } else if(hold) {
      const [,flag,id,elapsed] = hold, page = pages.get(id);
      if(!page) continue;
      if(flag === 'True') {
        if(page.start != null) throw Error('WEB_DUPLICATE_HOLD');
        page.start = Number(elapsed);
        page.holds++;
      } else {
        if(page.start == null || +elapsed < page.start) throw Error('WEB_UNPAIRED_HOLD');
        page.heldMs += +elapsed - page.start;
        delete page.start;
      }
    }
  }
  if(!pages.size) throw Error('WEB_NO_SAMPLES');
  return Array.from(pages.values(),({stages:s,heldMs,holds,clipped,start})=>{
    const diff = (a,b) => a != null && b != null && b >= a ? b-a : null;
    const accepted = s.input ?? s.mutation;
    return {stages:s,holds,clipped,heldMs:start == null ? heldMs : null,
      documentToEditor:diff(s.document,s['editor-found']),
      editorToEditable:diff(s['editor-found'],s.editable),
      inputFeedback:accepted != null && accepted >= s.beforeinput && s.feedback >= accepted ?
        diff(s.beforeinput,s.feedback) : null};
  });
}

export const compare = (baseline, candidate) => (positive(candidate) - positive(baseline)) / baseline;

const digest = v => typeof v === 'string' && /^[a-f0-9]{64}$/.test(v);

// One immutable report may document several cases, each with its own attestation.
function verified(root, id, ref, candidate) {
  if (!digest(candidate?.apk) || !digest(candidate?.layer) || !digest(ref?.sha256) ||
      typeof ref.path !== 'string' || !/^docs\/migration\/parity\/(?:[\w-]+\/)*[\w-]+\.md$/.test(ref.path)) return false;
  try {
    const name = resolve(realpathSync(root), ref.path);
    const info = lstatSync(name);
    if (!info.isFile() || info.size > 4 * 1024 * 1024 || realpathSync(name) !== name) return false;
    const bytes = readFileSync(name);
    if (createHash('sha256').update(bytes).digest('hex') !== ref.sha256) return false;
    const claims = bytes.toString('utf8').split(/\r?\n/).filter(line => line.startsWith('WEBUI ' + id + ' '));
    return claims.length === 1 && claims[0] === `WEBUI ${id} PASS apk=${candidate.apk} layer=${candidate.layer}`;
  } catch { return false; }
}

export function missingClaims(evidence, candidate, root, ids) {
  return ids.filter(id => !verified(root, id, evidence?.[id], candidate));
}

export function decision(evidence, candidate, root = process.cwd()) {
  const ids = [...Array.from({length:13}, (_,i) => 'T' + String(i+1).padStart(2,'0')),
    ...Array.from({length:7}, (_,i) => 'P' + (i+1))];
  const missing = missingClaims(evidence, candidate, root, ids);
  return {status:missing.length ? 'keep-native' : 'manual-review-required', missing};
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  const input = JSON.parse(readFileSync(process.argv[2], 'utf8'));
  const result = { decision:decision(input.evidence, input.candidate), layout:(input.boxes ?? []).map(layout) };
  if (input.samples) result.measurements = summarize(input.samples);
  if (input.portalLog) result.pages = portalStages(input.portalLog);
  if (input.layers) {
    const {previous, candidate} = input.layers;
    const keys = ['sourceCommit','version','sha256','signature','node','auth','modules','slots','isolation','tools','rules'];
    const present = (v,k) => typeof v?.[k] === 'string' && v[k].trim() &&
      (k !== 'sha256' || /^[a-f\d]{64}$/i.test(v[k])) &&
      (k !== 'sourceCommit' || /^[a-f\d]{40}$/i.test(v[k]));
    result.layers = Object.fromEntries(keys.map(k => [k,
      !present(previous,k) || !present(candidate,k) ? 'missing' : previous[k] === candidate[k] ? 'same' : 'changed']));
  }
  console.log(JSON.stringify(result, null, 2));
}
