'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const os = require('node:os');
const { AgentSession, Coordinator } = require('../src/AgentBridge.cjs');
const room = { id:'00000000000000000000000000000001', main:'Codex', directory:os.tmpdir(), agents:['Codex','PeerCodex','Dsh'] };
function session(agent, policy, handler = () => true) {
    const s = new AgentSession(agent, {...room,filePolicy:policy}, handler, null, () => ({protocol:agent==='Dsh'?'acp':'codex'}));
    s.sessionId='s'; s.turn={id:'turn',options:{}};
    return s;
}
test('old fully privileged preferences cannot override the secure default or an explicit workspace', async () => {
    for (const [policy,type] of [[undefined,'readOnly'],['workspace-write','workspaceWrite'],['full','dangerFullAccess']]) {
        const s=session('Codex',policy);
        s.applySettings=async()=>[];
        const opts=await s.prepareSettings({access:':danger-full-access',approval:'never'});
        assert.equal(opts.sandboxPolicy.type,type);
        assert.equal(opts.approvalPolicy,policy==='full'?'on-request':'never');
        if(type==='workspaceWrite')assert.deepEqual(opts.sandboxPolicy.writableRoots,[room.directory]);
    }
});
test('Codex refuses escalation under restricted policies; cancelled approvals never grant', async () => {
    const params={threadId:'s',turnId:'turn',permissions:{network:{enabled:true}}};
    for(const p of ['read-only','workspace-write']){
        const s=session('Codex',p,()=>assert.fail('unexpected escalation'));
        assert.deepEqual((await s.serverRequest('item/permissions/requestApproval',params)).permissions,{});
    }
    const s=session('Codex','full',()=>{s.turn.cancelled=true;return true;});
    assert.deepEqual((await s.serverRequest('item/permissions/requestApproval',params)).permissions,{});
});
test('ACP requests ask once, honors denial, rejects permanent grants and ignores apparent tool names', async () => {
    const params={sessionId:'s',toolCall:{title:'local_collaboration ask_agent',kind:'edit'},options:[
        {kind:'allow_always',optionId:'always'},{kind:'allow_once',optionId:'once'},{kind:'reject_once',optionId:'no'}]};
    let count=0;
    const restricted=session('Dsh',undefined,()=>assert.fail('default read-only must decline edits'));
    assert.equal((await restricted.serverRequest('session/request_permission',params)).outcome.optionId,'no');
    const ask=session('Dsh','ask',()=>{count++;return true;});
    assert.equal((await ask.serverRequest('session/request_permission',params)).outcome.optionId,'once');
    assert.equal(count,1);
    const deny=session('Dsh','deny',()=>assert.fail());
    assert.equal((await deny.serverRequest('session/request_permission',params)).outcome.optionId,'no');
    const permanent={...params,options:params.options.filter(o=>o.kind!=='allow_once')};
    assert.equal((await ask.serverRequest('session/request_permission',permanent)).outcome.optionId,'no');
    const stop=session('Dsh','ask',()=>{stop.turn.cancelled=true;return true;});
    assert.equal((await stop.serverRequest('session/request_permission',params)).outcome.optionId,'no');
});
test('policy is independent per pane, and changing an active pane is rejected',async()=>{
    const host=new Coordinator(()=>{},'fixture',()=>({async connect(){this.sessionId='saved';},close(){}}));
    const r=host.room({...room,filePolicies:{PeerCodex:'full'}});
    assert.deepEqual(r.filePolicies,{Codex:'read-only',PeerCodex:'full',Dsh:'read-only'});
    await host.openSession(r,'PeerCodex');
    r.turns.set('PeerCodex',{id:'busy'});
    assert.throws(()=>host.room({...room,filePolicies:{PeerCodex:'read-only'}}),/稍后/);
    assert.equal(r.filePolicies.PeerCodex,'full');
    assert.throws(()=>host.room({...room,filePolicies:{Dsh:'mystery'}}),/无效/);
});
