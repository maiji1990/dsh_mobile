import test from 'node:test';
import assert from 'node:assert/strict';
import {verifyProfile} from '../../tooling/verify-web-profile.mjs';
import {TOOLS} from '../../src/DshMobile.Runtime/Automation/Assets/ui-facade.mjs';

const rows = ['modules', 'ui-responsive', 'ui-chat', 'ui-approval', 'ui-plugin-manager']
  .map(id => ({id, name:'@deepseek-ai/dsh-client-' + id}));
const verify = (entries, tools=TOOLS) => verifyProfile(entries, tools, () => {});
test('complete Web profile requires official mobile modules and the sole ui_* facade', () => {
  assert.equal(verify(rows).tools.length, 10);
  assert.throws(() => verify([]), /PROFILE_EMPTY/);
  assert.throws(() => verify(rows.slice(1)), /MODULE_REQUIRED/);
  assert.throws(() => verify([...rows, rows[0]]), /MODULE_REQUIRED/);
  assert.throws(() => verify(rows.map(row => ({...row, disabled:row.id==='ui-responsive'}))), /MODULE_REQUIRED/);
  assert.throws(() => verifyProfile(rows, TOOLS, () => {throw Error('missing dependency')}), /missing dependency/);
});

test('desktop guards must be platform-specific JS tags and unknown nested providers fail closed', () => {
  const ui = {id:'ui-cua', name:'@deepseek-ai/dsh-cua',
    disabled:"process.platform !== 'darwin' && process.platform !== 'win32'"};
  const group = {id:'cua-runtime', name:'@deepseek-ai/dsh-cua/runtime-group', group:true,
    config:['cua-provider-registry','cua-macos','cua-windows','frame-forwarding','app-cast','cua-animations']
      .map((id, i) => ({id, name:'@deepseek-ai/dsh-' + (i===0?'computer-use':id), inject:['cuaEnabled']}))};
  group.config[1].disabled = "process.platform !== 'darwin'";
  group.config[2].disabled = "process.platform !== 'win32'";
  const profile = [...rows, ui, group];
  const check = () => verifyProfile(profile, TOOLS, () => {}, () => true);
  assert.equal(check().modules.length, 5);
  assert.throws(() => verify(profile), /PROVIDER_REVIEW/);
  assert.throws(() => verify([...rows,{group:true,config:[{id:'cua-android'}]}]), /PROVIDER_REVIEW/);
  group.config[2].disabled = undefined;
  assert.throws(check, /PROVIDER_REVIEW/);
  group.config.push({id:'android-tools'});
  assert.throws(check, /PROVIDER_REVIEW/);
});
test('candidate cannot introduce a second device provider or alter facade names', () => {
  assert.throws(() => verify([...rows, {name:'@deepseek-ai/dsh-cua-mcp'}]), /PROVIDER_REVIEW/);
  assert.throws(() => verify(rows, [...TOOLS, {name:'browser_click'}]), /TOOL_DRIFT/);
  assert.throws(() => verify(rows, TOOLS.slice(1)), /TOOL_DRIFT/);
});
