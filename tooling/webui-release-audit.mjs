// Read-only inventory. No archive extraction to disk, execution of package code or release action.
import {execFileSync} from 'node:child_process';
import {createHash} from 'node:crypto';
import {readFileSync} from 'node:fs';
import {resolve} from 'node:path';
import {fileURLToPath, pathToFileURL} from 'node:url';
import {decision, missingClaims} from './webui-review.mjs';

const root = fileURLToPath(new URL('../',import.meta.url));
const hash = data => createHash('sha256').update(data).digest('hex');
const read = name => readFileSync(resolve(root,name),'utf8');
const modules = ['conversation','sidebar','plugin-manager','primitives','connectors','cordis'];
export function compatibility(files, policy) {
  const result = {};
  for (const name of modules) {
    const data = files.get(name);
    result[name] = !data ? 'absent' : policy.toLowerCase().includes(
      'match("dsh-client-ui-' + name + '", ' + data.length + ', "' + hash(data) + '")') ? 'matched' : 'changed';
  }
  return {modules:result, eligible:Object.values(result).every(v=>v==='matched')};
}

function inspect(path) {
  const archive = resolve(path);
  const sha256 = hash(readFileSync(archive));
  const tar = (...args) => execFileSync('tar',args,{maxBuffer:32*1024*1024,windowsHide:true});
  const names = tar('-tf',archive).toString().split(/\r?\n/);
  const prefix = './node_modules/@deepseek-ai/dsh';
  function entry(suffix, required=true) {
    const key = prefix + suffix;
    const found = names.filter(n=>n===key);
    if (found.length===0 && !required) return null;
    if (found.length!==1) throw Error('WEB_ARCHIVE_MEMBER ' + key);
    return tar('-xOf',archive,key);
  }
  const meta = JSON.parse(entry('/package.json'));
  if(meta.name!=='@deepseek-ai/dsh' || !meta.version || !meta.engines?.node) throw Error('WEB_LAYER_METADATA');
  const index = entry('-web-frontend/dist/index.html').toString();
  const js = index.match(/assets\/(index-[\w-]+\.js)/)?.[1];
  if(!js || !entry('-web-frontend/dist/assets/'+js).length) throw Error('WEB_FRONTEND_MISSING');
  const profile = entry('-web-app/cordis.patch.yml');
  const files = new Map(modules.map(n=>[n,entry('-client-ui-'+n+'/lib/client.js',false)]));
  const rules = compatibility(files,read('src/DshMobile.Runtime/Plugins/ResponsivePlugin.cs'));
  // The internal "blank" state renders a "hero" content phase in rc.3.
  // Verify the rendered contract against archive bytes as well as our fixture.
  const shell = files.get('conversation')?.toString() ?? '';
  const draftPhase = shell.includes('"data-content-phase":phase') &&
    shell.includes('hero?`hero`:`active`') && shell.includes('"data-composer-card":true') &&
    shell.includes('"data-composer-input":true');
  if (rules.eligible && (!draftPhase ||
      !read('tests/fixtures/webui/plugin-compat.html').includes('data-content-phase="hero"') ||
      !read('src/DshMobile.Runtime/Plugins/Responsive/client.js').includes('[data-content-phase="hero"]')))
    throw Error('WEB_DRAFT_PHASE_DRIFT');
  const digests = Object.fromEntries([...files].map(([name,bytes])=>[name, bytes && hash(bytes)]));
  if (hash(readFileSync(archive))!==sha256) throw Error('WEB_ARCHIVE_CHANGED');
  return {version:meta.version,node:meta.engines.node,sha256,js,webPatch:hash(profile),
    signature:'not-verified',sourceCommit:'not-verified',rules,draftPhase,digests};
}

export function consumers() {
  const paths = execFileSync('git',['ls-files','-z','src/**/*.cs'],{cwd:root}).toString().split('\0').filter(Boolean);
  if(!paths.length) throw Error('WEB_NO_SOURCES');
  const types = ['ChatTimelineAdapter','ChatMarkdownBinder','ChatFragment','ChatsFragment',
    'SduiHostPluginInstallerCore','CsRemoteConnection','WebUiPreferences'];
  const result = Object.fromEntries(types.map(t=>[t,[]]));
  for (const path of paths) {
    const src = read(path);
    for(const type of types) {
      if (path.endsWith('/'+type+'.cs') || !src.includes(type)) continue;
      if (new RegExp('\\b'+type+'\\b').test(src)) result[type].push(path);
    }
  }
  return result;
}

export function review(evidence, candidate, directory=root) {
  const checks = decision(evidence,candidate,directory);
  const groups = {
    nativeSsh:['SSH-native'], remoteBrowser:['SSH-browser','SSH-isolation'],
    remoteEmbedded:['SSH-embedded','SSH-isolation'],
    upgrade:['signed-pair','layer-recovery','page-recovery','tool-conflicts'],
    preview:['min-api','android-17','vendor-rom','engines','opt-out','offline-recovery'],
    cleanup:['observation','consumer-review','replacement','rollback']
  };
  const gaps = Object.fromEntries(Object.entries(groups).map(([k,keys]) =>
    [k,missingClaims(evidence,candidate,directory,keys)]));
  const current = checks.missing.length===0 && gaps.upgrade.length===0 && gaps.preview.length===0;
  return {checks,gaps,local:current?'manual-review-required':'keep-native',
    remote:'disabled',cleanup:current && !gaps.cleanup.length?'manual-review-required':'retain'};
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  const [previous, next, apk, evidence] = process.argv.slice(2);
  if(!previous || !next || !apk) throw Error('Pass previous.tar.zst candidate.tar.zst candidate.apk [evidence.json]');
  const before = inspect(previous), after = inspect(next);
  const candidate = {apk:hash(readFileSync(apk)),layer:after.sha256};
  const refs = evidence ? JSON.parse(readFileSync(evidence,'utf8')) : {};
  console.log(JSON.stringify({before,after,candidate,review:review(refs,candidate),references:consumers()},null,2));
}
