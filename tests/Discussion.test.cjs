'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const path = require('node:path');
const os = require('node:os');
const fs = require('node:fs');
const readline = require('node:readline');
const {spawn} = require('node:child_process');
const {once, EventEmitter} = require('node:events');
const {AgentSession, Coordinator} = require('../src/AgentBridge.cjs');
const tick = () => new Promise(resolve => setImmediate(resolve));
const workspace = { id: 'b'.repeat(32), agents:['Codex','Dsh','Antigravity'], main:'Codex', directory:__dirname, collaboration:true, roundtable:true, sessionIds:{} };
const group = 'a'.repeat(32);
function setup(){
    const events = [], prompts = [], gates = new Map();
    const c = new Coordinator(e => events.push(e),'unused',(agent,ws,notify,mcp) => ({
        async connect(old){this.sessionId = old || agent+'-session';},
        async prompt(text,origin,roster) {
            prompts.push({agent,text,origin,roster,mcp});
            notify('accepted',{});
            if (text==='hold') await new Promise(resolve=>gates.set(agent,resolve));
            return text === 'escalate' ? '@主人 请决定。' : 'response-'+agent;
        },
        stop(){ gates.get(agent)?.(); }, close(){}
    }));
    const send = (agent,id,text='hold',w=workspace) => c.fromUser({workspace:w,agent,text,id,group});
    const tool = (actor,method,args,id) => c.tool(workspace.id,actor,method,args,id);
    return {c,events,prompts,gates,send,tool};
}
test('one independent pane per provider, switch lead without rebinding; preserve grouped results on replay',async()=>{
    const f=setup();
    await Promise.all([f.send('Codex','c','initial'), f.send('Dsh','d','initial')]);
    const room=f.c.rooms.get(workspace.id);
    assert.deepEqual(f.events.filter(e=>e.type==='finish' && e.group===group).map(e=>e.agent).sort(),['Codex','Dsh']);
    assert.ok(f.prompts.every(p=>p.mcp.args.at(-1)==='discussion' && p.roster.includes('独立成员')));
    assert.throws(()=>f.c.room({...workspace,agents:['Codex','PeerCodex']}),/一个/);
    const old=room.sessions.get('Codex');
    await f.send('Codex','c2','follow up',{...workspace,main:'Dsh'});
    assert.equal(room.sessions.get('Codex'),old);
    assert.match(f.prompts.at(-1).roster,/负责人：DSH/);
    await f.send('Dsh','d','initial');
    assert.equal(f.prompts.length,3);
    assert.ok(f.events.some(e=>e.type==='restored' && e.group===group && e.run==='d'));
});
test('a dissenting peer can ask the human, incorrect identities and stale answers are ignored',async()=>{
    const f=setup(), work=f.send('Dsh','peer');
    await tick();
    const question=f.tool('Dsh','ask_owner',{question:'是否继续？'},'q1');
    const q = f.events.find(e=>e.type==='ownerQuestion');
    assert.ok(q);
    for (const wrong of [{agent:'Codex'}, {workspace:'other'}, {run:'old'}, {id:'other'}])
        f.c.answerOwner({...q,text:'wrong',...wrong});
    assert.equal(f.c.questions.size,1);
    await assert.rejects(f.tool('Dsh','send_to_agent',{agent:'Codex', message:'do work'}),/等待用户/);
    f.c.answerOwner({...q,text:'不执行'});
    assert.equal(await question,'用户本人答复：不执行');
    f.c.answerOwner({...q,text:'late'});
    assert.equal(f.events.filter(e=>e.type==='ownerClosed').length,1);
    const again=f.tool('Dsh','ask_owner',{question:'second'},'q2');
    f.c.cancelCall(workspace.id,'Dsh','q2');
    assert.match(await again,/停止/);
    f.gates.get('Dsh')();await work;
});
test('an owner-directed reply is not used as a prompt for another model',async()=>{
    const f=setup(), work=f.send('Codex','main');
    await tick();
    await f.tool('Codex','send_to_agent',{agent:'Dsh',message:'escalate'});
    await tick();
    f.gates.get('Codex')();await work;await tick();
    assert.deepEqual(f.prompts.map(p=>p.text),['hold','escalate']);
    assert.ok(f.events.some(e=>e.type==='finish' && e.text.startsWith('@主人')));
});
test('cooperative resource claims conflict across panes and release with the holder',async()=>{
    const f=setup(),a=f.send('Codex','main'),b=f.send('Antigravity','check');
    await tick();
    for (const args of [{resource:'desktop'},{resource:'gpu'},{resource:'file',path:__filename}]) {
        assert.match(await f.tool('Codex','claim_resource',args),/已登记/);
        assert.match(await f.tool('Antigravity','release_resource',args),/占用中/);
        assert.match(await f.tool('Antigravity','claim_resource',args),/占用中/);
    }
    f.gates.get('Codex')();await a;
    assert.match(await f.tool('Antigravity','claim_resource',{resource:'desktop'}),/已登记/);
    f.gates.get('Antigravity')();await b;
    assert.equal(f.c.resources.size,0);
});
test('Codex native child activities update once and ignore unrelated or private content',async()=>{
    const events=[];
    const s=new AgentSession('Codex',workspace,(t,p)=>events.push({t,p}),null,()=>({protocol:'codex'}));
    s.sessionId='parent';
    s.peer={async call(method,args){
        assert.equal(method,'turn/start');
        const item=(item,threadId='parent',turnId='run')=>s.event('item/completed',{threadId,turnId,item});
        item({type:'subAgentActivity',kind:'started',agentThreadId:'bad',agentPath:'WRONG'},'alien');
        s.event('thread/started',{thread:{id:'bad',parentThreadId:'alien',agentNickname:'WRONG'}});
        s.event('thread/started',{thread:{id:'child',parentThreadId:'parent',agentNickname:'review'}});
        const event={type:'subAgentActivity',id:'evt',kind:'started',agentPath:'/review',agentThreadId:'child',model:'mock-model'};
        item(event);item(event);
        item({type:'collabAgentToolCall',id:'a',tool:'spawnAgent',senderThreadId:'parent',receiverThreadIds:['child'],prompt:'review scope',status:'completed',agentsStates:{child:{status:'running'}}});
        item({type:'commandExecution',status:'completed',command:'SECRET',aggregatedOutput:'SECRET'},'child');
        item({type:'reasoning',content:['SECRET']},'child');
        item({type:'agentMessage',phase:'final_answer',text:'SECRET',annotations:{audience:['assistant']}},'child');
        item({type:'agentMessage',phase:'final_answer',text:'public child result'},'child');
        item({...event,kind:'completed'});
        item({type:'agentMessage',id:'parentMsg',phase:'final_answer',text:'parent only'});
        s.event('turn/completed',{threadId:'parent',turn:{id:'run',status:'completed'}});
        return {turn:{id:'run'}};
    }};
    assert.equal(await s.prompt('check'),'parent only');
    const children=events.filter(e=>e.t==='childActivity').map(e=>e.p);
    assert.equal(children.length,6);
    assert.equal(children.at(-1).phase,'completed');
    assert.equal(children.at(-1).detail,'public child result');
    assert.equal(children.at(-1).task,'review scope');
    assert.match(children.at(-1).action,/终端命令/);
    assert.doesNotMatch(JSON.stringify(events),/SECRET|WRONG/);
});
test('MCP stdio and local HTTP broker deliver a human answer to the correct simulated ACP turn',async t=>{
    const dir=fs.mkdtempSync(path.join(os.tmpdir(),'relaypane-discussion-'));
    const script=path.resolve(__dirname,'../src/AgentBridge.cjs');
    const endpoint=path.join(dir,'host.json'), fake=path.join(dir,'acp.cjs');
    const fixture=[
        "const lines=require('node:readline').createInterface({input:process.stdin});",
        "const write=m=>process.stdout.write(JSON.stringify(m)+'\\n');",
        "lines.on('line',s=>{const m=JSON.parse(s);",
        "if(m.method==='initialize')write({id:m.id,result:{agentCapabilities:{}}});",
        "if(m.method==='session/new')write({id:m.id,result:{sessionId:'fixture'}});",
        "if(m.method==='session/prompt')write({method:'session/update',params:{sessionId:'fixture',update:{sessionUpdate:'agent_message_chunk',content:{type:'text',text:'working'}}}});",
        "});"
    ].join('\n');
    fs.writeFileSync(fake,fixture);
    const children=[];
    const launch=args=>{
        const child=spawn(process.execPath,[script,...args],{windowsHide:true,env:{...process.env,COLLAB_DSH:fake}});
        children.push(child);
        const emitter=new EventEmitter(), history=[];
        readline.createInterface({input:child.stdout}).on('line',line=>{const p=JSON.parse(line); history.push(p);emitter.emit('line',p);});
        return {send:p=>child.stdin.write(JSON.stringify(p)+'\n'),wait:predicate=>new Promise((resolve,reject)=>{
            const seen=history.find(predicate); if(seen)return resolve(seen);
            const timeout=setTimeout(()=>reject(Error('missing event')),6000);
            const check=p=>{if(predicate(p)){clearTimeout(timeout);emitter.off('line',check);resolve(p);}};
            emitter.on('line',check);
        })};
    };
    t.after(async()=>{for (const child of children.reverse()) if (child.exitCode===null && !child.signalCode){
        const done=once(child,'close');child.stdin.end();await done;
    }fs.rmSync(dir,{recursive:true,force:true});});
    const host=launch([endpoint]);
    await host.wait(p=>p.type==='ready');
    host.send({type:'send',workspace:{...workspace,directory:dir,filePolicies:{Dsh:'ask'}},agent:'Dsh',id:'work',text:'hello',group});
    await host.wait(p=>p.type==='reply');
    const mcp=launch(['mcp',endpoint,workspace.id,'Dsh','discussion']);
    mcp.send({jsonrpc:'2.0',id:1,method:'tools/list'});
    assert.ok((await mcp.wait(p=>p.id===1)).result.tools.some(t=>t.name==='ask_owner'));
    mcp.send({jsonrpc:'2.0',id:2,method:'tools/call',params:{name:'ask_owner',arguments:{question:'选择哪个？'}}});
    const q=await host.wait(p=>p.type==='ownerQuestion');
    host.send({...q,type:'ownerAnswer',text:'选择 A'});
    const response=await mcp.wait(p=>p.id===2);
    assert.equal(response.result.content[0].text,'用户本人答复：选择 A');
    await host.wait(p=>p.type==='ownerClosed');
});
