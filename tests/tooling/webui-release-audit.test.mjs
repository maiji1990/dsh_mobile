import test from 'node:test';
import assert from 'node:assert/strict';
import {createHash} from 'node:crypto';
import {compatibility, review} from '../../tooling/webui-release-audit.mjs';
import {portalStages} from '../../tooling/webui-review.mjs';

test('missing module or changed bytes block the optional overlay',()=>{
  const names = ['conversation','sidebar','plugin-manager','primitives','connectors','cordis'];
  const files = new Map(names.map(n=>[n,Buffer.from(n)]));
  const policy = names.map(n=>'Match("dsh-client-ui-'+n+'", '+n.length+', "'+
    createHash('sha256').update(n).digest('hex')+'")').join('\n');
  assert.equal(compatibility(files,policy).eligible,true);
  files.set('connectors',Buffer.from('0123456789'));
  assert.equal(compatibility(files,policy).eligible,false);
  files.delete('sidebar');
  assert.equal(compatibility(files,policy).modules.sidebar,'absent');
});

test('local release, remote isolation and consumer retirement require separate evidence',()=>{
  const r = review({'SSH-native':true,'signed-pair':'PASS'}, {});
  assert.equal(r.local,'keep-native');
  assert.equal(r.remote,'disabled');
  assert.equal(r.cleanup,'retain');
  assert.equal(r.checks.missing.length,20);
  assert.deepEqual(r.gaps.remoteEmbedded,['SSH-embedded','SSH-isolation']);
  assert.deepEqual(r.gaps.remoteBrowser,['SSH-browser','SSH-isolation']);
  assert.deepEqual(r.gaps.nativeSsh,['SSH-native']);
  assert.ok(r.gaps.upgrade.includes('signed-pair'));
  assert.ok(r.gaps.cleanup.includes('replacement'));
});

test('navigation, DOM, editor hit, accepted input, and holds are independent',()=>{
  const row=(name,ms,id=1)=>'portal-lab stage='+name+' elapsed_ms='+ms+' width=320 height=680 page_id='+id;
  const lines = [row('navigate',1),row('document',100),row('editor-found',160),row('editable',210),
    row('private',211),row('beforeinput',230),row('mutation',236),row('feedback',250),
    'portal-lab hold=True page_id=1 elapsed_ms=251',
    'portal-lab hold=False page_id=1 elapsed_ms=301',row('navigate',3,2),row('commit',40,2),
    'portal-lab hold=True page_id=2 elapsed_ms=55'];
  const [first,second] = portalStages(lines);
  assert.equal(first.documentToEditor,60);
  assert.equal(first.editorToEditable,50);
  assert.equal(first.inputFeedback,20);
  assert.equal(first.heldMs,50);
  assert.equal(second.heldMs,null);
  assert.equal(second.inputFeedback,null);
  assert.equal(second.editorToEditable,null);
  assert.ok(!JSON.stringify(first).includes('private'));
  assert.throws(()=>portalStages([...lines,row('navigate',100)]),/REUSED/);
  assert.throws(()=>portalStages([]),/NO_SAMPLES/);
});
