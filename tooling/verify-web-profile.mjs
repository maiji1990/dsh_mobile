// Inspect the isolated candidate's composed profile. Never evaluate !!js or print configuration values.
import {createRequire} from 'node:module';
import {readFileSync} from 'node:fs';
import {resolve} from 'node:path';
import {pathToFileURL} from 'node:url';

const required = ['modules', 'ui-responsive', 'ui-chat', 'ui-approval', 'ui-plugin-manager'];
const expected = ['ui_click', 'ui_find', 'ui_get_element', 'ui_list_devices', 'ui_press_key',
  'ui_screenshot', 'ui_scroll', 'ui_set_text', 'ui_snapshot', 'ui_wait_for'];

// rc.3 ships desktop-only CUA rows in the web profile. Match the actual YAML tags
// and guards without evaluating arbitrary JavaScript. Unknown groups fail closed.
const desktop = [
  ['cua-provider-registry', 'computer-use'],
  ['cua-macos', 'cua-macos', "process.platform !== 'darwin'"],
  ['cua-windows', 'cua-windows', "process.platform !== 'win32'"],
  ['frame-forwarding', 'frame-forwarding'],
  ['app-cast', 'app-cast'],
  ['cua-animations', 'cua-animations'],
];
function reviewProviders(rows, tagged, path = []) {
  const reject = () => { throw Error('WEB_DEVICE_PROVIDER_REVIEW'); };
  for (const [i, row] of rows.entries()) {
    if (row.disabled === true) continue;
    if (!path.length && row.id === 'ui-cua') {
      if (row.name !== '@deepseek-ai/dsh-cua' || row.group ||
          row.disabled !== "process.platform !== 'darwin' && process.platform !== 'win32'" ||
          !tagged([i, 'disabled'])) reject();
      continue;
    }
    if (!path.length && row.id === 'cua-runtime') {
      if (row.name !== '@deepseek-ai/dsh-cua/runtime-group' || row.group !== true ||
          !Array.isArray(row.config) || row.config.length !== desktop.length) reject();
      for (const [j, [id, suffix, condition]] of desktop.entries()) {
        const child = row.config[j];
        if (child.id !== id || child.name !== '@deepseek-ai/dsh-' + suffix || child.group ||
            child.inject?.length !== 1 || child.inject[0] !== 'cuaEnabled' ||
            child.disabled !== condition || (condition && !tagged([i, 'config', j, 'disabled']))) reject();
      }
      continue;
    }
    if ([row.id, row.name].some(s => /(?:^|[-/_.])(?:cua|computer-use|browser-tools|android-tools)(?:$|[-/_.])/i.test(s)))
      reject();
    if (row.group && Array.isArray(row.config)) reviewProviders(row.config, tagged, [...path, i, 'config']);
  }
}

export function verifyProfile(rows, tools, resolvePlugin, tagged = () => false) {
  if (!Array.isArray(rows) || rows.length === 0) throw Error('WEB_PROFILE_EMPTY');
  const names = tools.map(tool => tool.name).sort();
  if (names.length !== expected.length || names.some((name, i) => name !== expected[i]))
    throw Error('WEB_DEVICE_TOOL_DRIFT');
  for (const id of required) {
    const found = rows.filter(row => row.id === id);
    if (found.length !== 1 || found[0].disabled ||
        found[0].name !== '@deepseek-ai/dsh-client-' + id)
      throw Error('WEB_MODULE_REQUIRED ' + id);
    resolvePlugin(found[0].name);
  }
  reviewProviders(rows, tagged);
  return {modules: required, tools: names};
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  const require = createRequire(resolve(process.argv[2], 'package.json'));
  const {parseDocument} = require('yaml');
  const doc = parseDocument(readFileSync(0, 'utf8'), {prettyErrors:false, logLevel:'silent'});
  if (doc.errors.length) throw Error('WEB_PROFILE_YAML');
  const {TOOLS} = await import(pathToFileURL(resolve(process.argv[3])).href);
  console.log(JSON.stringify(verifyProfile(doc.toJS(), TOOLS, name => require.resolve(name),
    path => doc.getIn(path, true)?.tag === 'tag:yaml.org,2002:js')));
}
