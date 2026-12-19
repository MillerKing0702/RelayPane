'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const { Coordinator } = require('../src/AgentBridge.cjs');
const { TaskStore } = require('../src/BridgeState.cjs');
const tick = () => new Promise(resolve => setImmediate(resolve));

function gate() {
    let finish;
    const wait = new Promise(resolve => { finish = resolve; });
    return { wait, finish };
}

async function fixture(delegationLimit = 0) {
    const workspace = { id: 'a'.repeat(32), directory: __dirname, main: 'Codex', agents: ['Codex', 'Dsh'],
        collaboration: true, delegationLimit, sessionIds: { Codex: 'main-test', Dsh: 'peer-test' } };
    const events = [], prompts = [], steers = [], main = gate(), settings = gate();
    const store = new TaskStore();
    const host = new Coordinator(e => events.push(e), 'unused', (agent, ws, notify) => ({
        async connect(id) { this.sessionId = id; },
        async prompt(text, origin) {
            prompts.push({agent, text, origin});
            notify('accepted', {nativeTurn: 'mock-' + prompts.length});
            if (agent === 'Codex' && text === 'hold') await main.wait;
            return 'done';
        },
        async applySettings() { await settings.wait; return []; },
        async steer(text) {
            steers.push(text);
            if (text === 'unconfirmed') throw new Error('mock transport interruption');
            return true;
        },
        close() {}, stop() { main.finish(); }
    }), store);
    const send = (id, text) => host.fromUser({ workspace, id, agent: 'Codex', text });
    const peer = (name, message) => host.tool(workspace.id, 'Codex', name, {agent: 'Dsh', message});
    const tasks = store.room(workspace.id);
    const running = send('initial', 'hold');
    const end = async () => { main.finish(); await running; await tick(); };
    await tick();
    return {workspace, events, prompts, steers, settings, store, host, send, peer, tasks, end};
}

test('unresolved delivery blocks synchronous delegation without reserving another task', async () => {
    const f = await fixture();
    const old = f.store.reserve(f.workspace.id, 'pending', 'Dsh', 'prior work');
    f.store.save(old, {phase: 'unknown', sessionId: 'peer-test'});
    await assert.rejects(f.peer('ask_agent', 'consult'), /核对/);
    await f.end();
    assert.equal(old.phase, 'unknown');
    assert.equal(f.tasks.size, 2);
    assert.deepEqual(f.prompts.map(p => p.text), ['hold']);
});

test('lost steer receipt notifies the desktop and blocks steering and dispatch until resolution', async () => {
    const f = await fixture();
    await f.send('a', 'unconfirmed'); await tick();
    await f.send('b', 'next'); await tick();
    await f.end();
    await f.send('c', 'later'); await tick();
    assert.deepEqual(['a','b','c'].map(id => f.tasks.get(id).phase), ['unknown', 'queued', 'queued']);
    assert.deepEqual(f.steers, ['unconfirmed']);
    assert.ok(f.events.some(e => e.type === 'restored' && e.run === 'a' && e.phase === 'unknown'));
    await f.host.resolveUnknown({ workspace: f.workspace, agent: 'Codex', runs: ['a'] }); await tick();
    assert.equal(f.tasks.get('a').phase, 'resolved');
    assert.deepEqual(f.prompts.map(p => p.text).concat(f.steers.slice(1)), ['hold','next','later']);
});

test('thirteen automatic replies survive a busy recipient and repeated recovery, in order', async () => {
    const f = await fixture();
    const ids = [];
    for (let i = 0; i < 13; i++) {
        ids.push(JSON.parse(await f.peer('send_to_agent', 'work-' + i)).taskId);
        await tick();
    }
    await f.end(); await tick();
    await f.host.recover(f.workspace); await tick();
    await f.host.recover(f.workspace); await tick();
    assert.equal(f.prompts.filter(p => p.agent === 'Dsh').length, 13);
    assert.deepEqual(f.prompts.filter(p => p.origin?.replyTo).map(p => p.origin.replyTo), ids);
    assert.deepEqual(f.events.filter(e => e.type === 'delivery' && e.phase === 'done').map(e => e.run), ids);
});

test('automatic replies and the twelve ordinary input slots are independent', async () => {
    const f = await fixture();
    await f.peer('send_to_agent', 'work'); await tick();
    for (let i = 0; i <= 12; i++) await f.send('u' + i, 'input-' + i);
    assert.equal(f.tasks.get('u11').phase, 'queued');
    assert.equal(f.tasks.get('u12').phase, 'failed');
    await f.end();
    assert.equal(f.prompts.filter(p => p.origin?.replyTo).length, 1);
});

test('work submitted during settings applies once on completion without a restart', async () => {
    const f = await fixture();
    const configuring = f.host.agentSettings({workspace:f.workspace, agent:'Dsh', id:'preferences'});
    await tick();
    const {taskId} = JSON.parse(await f.peer('send_to_agent','during-settings'));
    assert.equal(f.tasks.get(taskId).phase, 'queued');
    f.settings.finish(); await configuring; await f.end();
    assert.equal(f.tasks.get(taskId).phase, 'done');
    await f.host.recover(f.workspace); await tick();
    assert.equal(f.prompts.filter(p => p.text === 'during-settings').length, 1);
    assert.equal(f.events.some(e => e.type === 'error'), false);
});

test('one root budget covers both delegation modes without charging retries or automatic returns', async () => {
    const f = await fixture(2);
    assert.equal(await f.peer('ask_agent','sync'), 'done');
    const first = JSON.parse(await f.peer('send_to_agent','async')); await tick();
    assert.equal(JSON.parse(await f.peer('send_to_agent','async')).taskId, first.taskId);
    await assert.rejects(f.peer('ask_agent','more'), /上限/);
    await assert.rejects(f.peer('send_to_agent','more'), /上限/);
    await f.end();
    assert.equal(f.prompts.filter(p => p.agent === 'Dsh').length, 2);
    assert.equal(f.prompts.filter(p => p.origin?.replyTo).length, 1);
});
