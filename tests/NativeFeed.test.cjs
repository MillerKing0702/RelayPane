'use strict';
const test=require('node:test');
const assert=require('node:assert/strict');
const { AgentSession }=require('../src/AgentBridge.cjs');
const workspace={main:'Codex', directory:process.cwd()};
test('ACP displays client-visible native thinking, updates one tool row and keeps peer replies clean',async()=>{
    for(const name of ['Dsh','Antigravity','ClaudeCode','GeminiCli','Hermes','OpenCode','QwenCode']){
        const events=[];
        const s=new AgentSession(name,workspace,(type,data)=>events.push({type,data}),null,()=>({protocol:'acp'}));
        s.sessionId='original';
        s.peer={async call(){
            const update=(u,id='original')=>s.event('session/update',{sessionId:id,update:u});
            const text=(value,audience)=>({type:'text',text:value,annotations:audience?{audience}:undefined});
            update({sessionUpdate:'agent_thought_chunk',messageId:'m',content:text('visible')});
            update({sessionUpdate:'agent_thought_chunk',messageId:'m',content:text(' only here',['user'])});
            update({sessionUpdate:'agent_thought_chunk',content:text('WRONG_SESSION')},'another');
            update({sessionUpdate:'agent_thought_chunk',content:text('HIDDEN',['assistant'])});
            update({sessionUpdate:'tool_call',toolCallId:'t',title:'读取文件',status:'pending'});
            update({sessionUpdate:'tool_call_update',toolCallId:'t',status:'completed',content:[
                {type:'content',content:text('public output')},{type:'content',content:text('HIDDEN',['assistant'])}
            ]});
            update({sessionUpdate:'plan',entries:[{status:'completed',content:'核对文件'}]});
            update({sessionUpdate:'agent_message_chunk',content:text('final reply')});
            return {stopReason:'end_turn'};
        }};
        assert.equal(await s.prompt('fixture'), 'final reply');
        const payload=events.find(e=>e.type==='nativeFeed').data;
        assert.deepEqual(payload.items.map(i=>i.kind),['thought','tool','plan']);
        assert.equal(payload.items[0].text,'visible only here');
        assert.equal(payload.items[1].text,'public output');
        assert.equal(payload.items[1].status,'完成');
        assert.doesNotMatch(JSON.stringify(events),/HIDDEN|WRONG_SESSION/);
        assert.doesNotMatch(JSON.stringify(events.filter(e=>e.type!=='nativeFeed')),/visible only here|public output/);
    }
});
test('Codex accepts the original turn’s published summary, plan and tools, excluding raw reasoning',async()=>{
    const rows=[];
    const s=new AgentSession('Codex',workspace,(t,p)=>{if(t==='nativeFeed')rows.push(...p.items);},null,()=>({protocol:'codex'}));
    s.sessionId='thread';
    s.peer={async call(){
        const send=(m,p)=>s.event(m,{threadId:'thread',turnId:'turn',...p});
        send('item/reasoning/summaryTextDelta',{itemId:'r',summaryIndex:0,delta:'visible summary'});
        send('item/reasoning/textDelta',{itemId:'r',delta:'HIDDEN'});
        send('item/reasoning/summaryTextDelta',{turnId:'other',itemId:'x',delta:'WRONG_TURN'});
        send('item/completed',{item:{type:'reasoning',id:'r',summary:['visible summary'],content:['HIDDEN']}});
        send('turn/plan/updated',{plan:[{status:'completed',step:'compare both files'}]});
        send('item/started',{item:{type:'commandExecution',id:'tool',command:'HIDDEN'}});
        send('item/completed',{item:{type:'commandExecution',id:'tool',status:'completed',aggregatedOutput:'ok'}});
        send('item/completed',{item:{type:'agentMessage',id:'msg',phase:'final_answer',text:'done'}});
        send('turn/completed',{turn:{id:'turn',status:'completed'}});
        return {turn:{id:'turn'}};
    }};
    assert.equal(await s.prompt('fixture'),'done');
    assert.deepEqual(rows.map(i=>i.kind),['summary','plan','tool']);
    assert.equal(rows[0].text,'visible summary');assert.equal(rows[2].status,'完成');
    assert.doesNotMatch(JSON.stringify(rows),/HIDDEN|WRONG_TURN/);
});
