'use strict';

const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const readline = require('node:readline');
const { spawn } = require('node:child_process');
const { once, EventEmitter } = require('node:events');
const { AgentSession, Coordinator } = require('../src/AgentBridge.cjs');
const { TaskStore } = require('../src/BridgeState.cjs');

const roomId = '00000000000000000000000000000002';
const settings = { id: roomId, directory: os.tmpdir(), main: 'Codex', agents: ['Codex','Dsh'], collaboration: true, filePolicies:{Dsh:'ask'}, sessionIds: {} };
const fixture = `
const fs = require('node:fs');
const input = require('node:readline').createInterface({input:process.stdin});
const output = msg => process.stdout.write(JSON.stringify(msg)+'\\n');
input.on('line', line => {
 const m=JSON.parse(line);
 if (m.method==='initialize') output({id:m.id,result:{agentCapabilities:{loadSession:true}}});
 if (m.method==='session/new' || m.method==='session/load') output({id:m.id,result:{sessionId:'original-acp'}});
 if (m.method==='session/prompt') {
    fs.appendFileSync(process.env.FIXTURE_COUNT,'prompt\\n');
    output({method:'session/update', params:{sessionId:'original-acp',update:{sessionUpdate:'agent_message_chunk',content:{type:'text',text:'saved progress'}}}});
 }
});
`;

function host(directory) {
    const child = spawn(process.execPath, [path.join(__dirname,'../src/AgentBridge.cjs'),path.join(directory,'endpoint.json')], {
        windowsHide: true, env: { ...process.env, COLLAB_DSH: path.join(directory,'fixture.cjs'), FIXTURE_COUNT: path.join(directory,'calls') }
    });
    const events = new EventEmitter();
    const history = [];
    const lines = readline.createInterface({ input: child.stdout });
    lines.on('line', raw => { const item=JSON.parse(raw); history.push(item); events.emit('packet',item); });
    return { child, send: item => child.stdin.write(JSON.stringify(item)+'\n'), wait: (type, predicate = () => true) => {
        const match = item => item.type === type && predicate(item);
        const existing = history.find(match);
        if (existing) return Promise.resolve(existing);
        return new Promise((resolve, reject) => {
            const timer = setTimeout(() => { events.off('packet', listener); reject(new Error('Missing packet ' + type)); }, 5000);
            const listener = item => { if(match(item)){ clearTimeout(timer); events.off('packet', listener); resolve(item); } };
            events.on('packet',listener);
        });
    } };
}

test('real stdio bridge crash after ACP received prompt preserves progress and never resends', async t => {
    const dir = fs.mkdtempSync(path.join(os.tmpdir(),'relaypane-host-'));
    fs.writeFileSync(path.join(dir,'fixture.cjs'),fixture);
    let h = host(dir);
    t.after(async () => {
        if (h.child.exitCode === null && h.child.signalCode === null) { const stopped = once(h.child,'close'); h.child.stdin.end(); await stopped; }
        fs.rmSync(dir,{recursive:true,force:true});
    });
    const packet = {type:'send',workspace:settings,agent:'Dsh',id:'once',text:'work'};
    await h.wait('ready');
    h.send(packet);
    await h.wait('reply');
    const stopped = once(h.child,'close');
    h.child.kill();
    await stopped;
    const record = new TaskStore(path.join(dir,'tasks')).room(roomId).get('once');
    assert.equal(record.progress,'saved progress');
    const restored = {...settings,sessionIds:{Dsh:'original-acp'}};
    h=host(dir);
    await h.wait('ready');
    h.send({type:'recover',workspace:restored});
    await h.wait('restored', e => e.phase==='unknown');
    h.send({...packet,workspace:restored});
    await h.wait('received',e=>e.run==='once');
    assert.deepEqual(fs.readFileSync(path.join(dir,'calls'),'utf8').trim().split('\n'),['prompt']);
});

test('native read-only reconciliation finds a Codex user-message ID after a lost turn/start receipt', async () => {
    const wire = `require('node:readline').createInterface({input:process.stdin}).on('line',raw=>{
       const m=JSON.parse(raw);if(m.id==null)return;
       let result;
       if(m.method==='initialize')result={};
       else if(m.method==='thread/read')result={thread:{id:'original',turns:[{id:'native-turn',status:'completed',items:[{type:'userMessage',clientId:'durable-input'},{type:'agentMessage',phase:'final_answer',text:'done'}]}]}};
       else throw Error('unexpected write '+m.method);
       process.stdout.write(JSON.stringify({id:m.id,result})+'\\n');
    });`;
    const store = new TaskStore();
    store.save(store.reserve(roomId,'durable','Codex','original input'),{phase:'submitting',sessionId:'original',clientId:'durable-input'});
    const c = new Coordinator(()=>{},'fixture',(agent,ws,handler)=>new AgentSession(agent,ws,handler,null,()=>({
        protocol:'codex',command:process.execPath,args:['-e',wire],cwd:os.tmpdir(),env:process.env
    })),store);
    await c.recover({...settings,sessionIds:{Codex:'original'}});
    const result = store.room(roomId).get('durable');
    assert.equal(result.phase,'done');
    assert.equal(result.nativeTurn,'native-turn');
    assert.equal(result.result,'done');
});

test('explicit reconciliation releases only queued inputs and never repeats an unknown delivery', async () => {
    const store = new TaskStore(), prompts = [];
    const host = new Coordinator(()=>{},'fixture',()=>({ async connect(){this.sessionId='original';},async prompt(text){prompts.push(text);return 'done';},close(){} }),store);
    store.save(store.reserve(roomId,'A','Dsh','uncertain'),{phase:'unknown',sessionId:'original'});
    const workspace = {...settings,sessionIds:{Dsh:'original'}};
    await host.fromUser({workspace,agent:'Dsh',id:'B',text:'queued'});
    assert.deepEqual(prompts,[]);
    await host.resolveUnknown({workspace,agent:'Dsh',runs:['A']});
    await new Promise(resolve=>setImmediate(resolve));
    assert.deepEqual(prompts,['queued']);
    assert.equal(store.room(roomId).get('A').phase,'resolved');
});

test('explicit workspace shutdown durably cancels unsubmitted tasks before desktop exit', async () => {
    const store = new TaskStore();
    const notices = [];
    const host = new Coordinator(e=>notices.push(e),'fixture',()=>{assert.fail('no native work on shutdown');},store);
    store.reserve(roomId,'queued','Dsh','queued');
    store.save(store.reserve(roomId,'sent','Dsh','maybe delivered'),{phase:'unknown'});
    host.stopWorkspace(settings);
    assert.equal(store.room(roomId).get('queued').phase,'cancelled');
    assert.equal(store.room(roomId).get('sent').cancelRequested,true);
    assert.equal(notices.at(-1).type,'stopRecorded');
});

test('MCP cancellation targets the matching synchronous delegate and keeps unrelated calls alive', async () => {
    let coordinator, done, releaseMain;
    const started = new EventEmitter();
    coordinator = new Coordinator(()=>{},'fixture',agent=>({
        async connect(){this.sessionId=agent;},
        async prompt(){if(agent==='Codex')return new Promise(r=>{releaseMain=r;started.emit('main');});
            return new Promise(r=>{done=r;started.emit('peer');});},
        stop(){done('stopped');}, close(){}
    }));
    const readyMain=once(started,'main');
    const run=coordinator.fromUser({workspace:settings,id:'main',agent:'Codex',text:'root'});
    await readyMain;
    const readyPeer=once(started,'peer');
    const call=coordinator.tool(roomId,'Codex','ask_agent',{agent:'Dsh',message:'check'},'call-id');
    await readyPeer;
    coordinator.cancelCall(roomId,'Dsh','call-id');
    assert.equal(coordinator.rooms.get(roomId).turns.get('Dsh').cancelled,false);
    coordinator.cancelCall(roomId,'Codex','call-id');
    await assert.rejects(call,/已停止/);
    releaseMain('done');
    await run;
});
