'use strict';

const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { once } = require('node:events');
const { AgentSession, Coordinator, RpcPeer } = require('../src/AgentBridge.cjs');
const { TaskStore, limits, logEvent } = require('../src/BridgeState.cjs');
const room = { id: '12000000000000000000000000000001', main: 'Codex', directory: os.tmpdir(),
    collaboration: true, agents: ['Codex','PeerCodex','Dsh','Antigravity','Hermes'], sessionIds: {} };
const tick = () => new Promise(resolve => setImmediate(resolve));
function later() {
    let resolve;
    const done = new Promise(r => { resolve = r; });
    return { done, resolve };
}
function temporary(t) {
    const directory = fs.mkdtempSync(path.join(os.tmpdir(), 'relaypane-stability-'));
    t.after(() => fs.rmSync(directory, { recursive: true, force: true }));
    return directory;
}
function packet(id, agent = 'Codex') { return { id, workspace: room, agent, text: id }; }

test('multi-day native turns stay open through silence and a late peer consultation', async t => {
    t.mock.timers.enable({ apis: ['setTimeout', 'Date'] });
    const events = [];
    let coordinator;
    const factory = (agent, workspace, handler) => {
        const isCodex = agent === 'Codex';
        const session = new AgentSession(agent, workspace, handler, null, () => ({ protocol: isCodex ? 'codex' : 'acp' }));
        session.connect = async () => {
            if (session.peer) return;
            session.sessionPersistent = true;
            session.sessionId = agent;
            session.peer = { call: async (method, params, timeout) => {
                if (method === 'turn/start') return { turn: { id: 'native' } };
                assert.equal(method, 'session/prompt');
                assert.equal(timeout, 0);
                await new Promise(resolve => setTimeout(resolve, 2 * 86400000));
                session.event('session/update', { sessionId: agent, update: { sessionUpdate: 'agent_message_chunk', content: { type: 'text', text: 'peer done' } } });
                return { stopReason: 'end_turn' };
            }, close() {} };
        };
        session.settingsFields = async () => [];
        return session;
    };
    coordinator = new Coordinator(e => events.push(e), 'fixture', factory);
    const work = coordinator.fromUser(packet('multi-day'));
    await tick();
    t.mock.timers.tick(86400000);
    const peer = coordinator.tool(room.id, 'Codex', 'ask_agent', { agent: 'Dsh', message: 'consult' });
    await tick();
    t.mock.timers.tick(2 * 86400000);
    assert.equal(await peer, 'peer done');
    const main = coordinator.rooms.get(room.id).sessions.get('Codex');
    main.event('item/completed', { threadId: 'Codex', turnId: 'native', item: { type: 'agentMessage', phase: 'final_answer', text: 'done' } });
    main.event('turn/completed', { threadId: 'Codex', turn: { id: 'native', status: 'completed' } });
    await work;
    assert.equal(events.filter(e => e.type === 'finish' && e.ok).length, 2);
});

test('native stdout closing and native process exit promptly reject an unlimited call', async () => {
    for (const closePipe of [true, false]) {
        let disconnects = 0;
        const peer = new RpcPeer(process.execPath, ['-e', 'process.stdin.resume()'], {}, () => {}, () => {}, () => disconnects++);
        await once(peer.child, 'spawn');
        const exited = once(peer.child, 'close');
        const pending = assert.rejects(peer.call('fixture', {}, 0), error => error.transport === true);
        if (closePipe) peer.child.stdout.destroy(); else peer.child.kill();
        await pending;
        assert.equal(disconnects, 1);
        peer.close();
        await exited;
    }
});

test('same-provider panes, worker-to-worker append, durable tool IDs and automatic return', async t => {
    const dir = temporary(t);
    const entered = later(), release = later();
    const entries = [], events = [];
    const settings = { ...room, directories: { Codex: dir, PeerCodex: os.tmpdir() } };
    const host = new Coordinator(e => events.push(e), 'fixture', (agent, scoped, handler, mcp) => ({
        async connect(old) { this.sessionId = old || 'session-' + agent; assert.ok(mcp); },
        async prompt(text, origin) {
            entries.push({ agent, text, origin, directory: scoped.directory });
            if (text === 'busy') { entered.resolve(); await release.done; }
            if (text === 'start') {
                const out = await host.tool(room.id, 'PeerCodex', 'send_to_agent', { agent: 'Dsh', requestKey: 'one', message: 'check' });
                assert.equal(JSON.parse(out).phase, 'queued');
                assert.equal(JSON.parse(await host.tool(room.id, 'PeerCodex', 'send_to_agent', { agent: 'Dsh', requestKey: 'one', message: 'check' })).taskId, JSON.parse(out).taskId);
            }
            return 'result ' + text;
        }, close() {}
    }), new TaskStore(dir));
    const busy = host.fromUser({ workspace: settings, agent: 'Dsh', text: 'busy', id: 'busy' });
    await entered.done;
    await host.fromUser({ workspace: settings, agent: 'PeerCodex', text: 'start', id: 'worker' });
    await host.fromUser({ workspace: settings, agent: 'Codex', text: 'chat', id: 'chat' });
    release.resolve();
    await busy;
    for (let n = 0; n < 12; n++) await tick();
    assert.equal(entries.filter(e => e.agent === 'Dsh' && e.text === 'check').length, 1);
    assert.equal(entries.filter(e => e.agent === 'PeerCodex' && e.origin?.replyTo).length, 1);
    assert.equal(entries.find(e => e.agent === 'Codex').directory, dir);
    assert.equal(entries.find(e => e.agent === 'PeerCodex').directory, os.tmpdir());
    assert.notEqual(host.rooms.get(room.id).sessionIds.Codex, host.rooms.get(room.id).sessionIds.PeerCodex);
    assert.equal(host.room({ ...settings, agents: [...room.agents,'OpenCode','ClaudeCode','GeminiCli','QwenCode'] }).agents.length,9);
    assert.throws(() => host.room({ ...settings, agents: [...room.agents,'PeerDsh'] }), /每种/);
    assert.ok(events.some(e => e.type === 'queued' && e.source === 'PeerCodex'));
});

test('crash after native acceptance reads original turn and deduplicates desktop replay', async t => {
    const dir = temporary(t);
    const store = new TaskStore(dir);
    const task = store.reserve(room.id, 'once', 'Codex', 'once');
    store.save(task, { phase: 'accepted', sessionId: 'original', nativeTurn: 'turn-A', progress: 'work' });
    const results = [], reads = [], opens = [];
    const settings = { ...room, sessionIds: { Codex: 'original' } };
    const resumed = new Coordinator(e => results.push(e), 'fixture', () => ({
        definition: { protocol: 'codex' }, async connect() { assert.fail('read-only reconciliation must not acquire the writer'); },
        async readNativeTurn(id, turnId) { opens.push(id); reads.push('thread/read'); assert.equal(turnId,'turn-A');
            return { id: turnId, status: 'completed', items: [{ type: 'agentMessage', phase: 'final_answer', text: 'saved' }] }; },
        async prompt() { assert.fail('duplicate charged prompt'); }, close() {}
    }), new TaskStore(dir));
    await resumed.recover(settings);
    await resumed.fromUser({ ...packet('once'), workspace: settings });
    assert.deepEqual(opens, ['original']);
    assert.deepEqual(reads, ['thread/read']);
    assert.equal(results.find(e => e.type === 'restored').text, 'saved');
    resumed.ack({ workspace: room.id, agent: 'Codex', run: 'once', phase: 'done' });
    const after = results.length;
    await resumed.recover(settings);
    assert.equal(results.length, after);
});

test('lost ACP receipt, no replacement session or replay, queued follow-up stays saved', async t => {
    const dir = temporary(t), store = new TaskStore(dir);
    store.save(store.reserve(room.id, 'A', 'Dsh', 'already sent'), { phase: 'submitting', sessionId: 'original' });
    store.reserve(room.id, 'B', 'Dsh', 'waiting');
    let prompts = 0;
    const c = new Coordinator(() => {}, 'fixture', () => ({ definition: { protocol: 'acp' },
        async connect(id) { assert.equal(id, 'original'); this.sessionId = id; }, async prompt() { prompts++; }, close() {} }), new TaskStore(dir));
    await c.recover({ ...room, sessionIds: { Dsh: 'original' } });
    assert.equal(prompts, 0);
    assert.equal(c.store.room(room.id).get('A').phase, 'unknown');
    assert.equal(c.store.room(room.id).get('B').phase, 'queued');
});

test('safe transport handshake retries, permanent provider failures stop immediately', async () => {
    for (const retry of [true, false]) {
        let attempts = 0, prompts = 0;
        const host = new Coordinator(() => {}, 'fixture', () => ({
            async connect() { attempts++; if (attempts === 1) throw Object.assign(new Error('offline'), { transport: retry }); this.sessionId = 'session'; },
            async prompt() { prompts++; return 'ok'; }, close() {}
        }));
        await host.fromUser(packet('retry', 'Dsh'));
        assert.equal(attempts, retry ? 2 : 1);
        assert.equal(prompts, retry ? 1 : 0);
    }
});

test('permanent network outage exhausts the configured handshake retry budget without a prompt', async t => {
    t.mock.timers.enable({apis:['setTimeout']});
    let attempts = 0;
    const c = new Coordinator(()=>{},'fixture',()=>({ async connect(){ attempts++; throw Object.assign(new Error('socket hang up'),{transport:true}); },
        async prompt(){assert.fail('must not submit');},close(){} }));
    const work = c.fromUser(packet('outage','Dsh'));
    await tick();
    for (const backoff of [500,1000,2000]) { t.mock.timers.tick(backoff); await tick(); }
    await work;
    assert.equal(attempts,4);
    assert.equal(c.store.room(room.id).get('outage').phase,'failed');
});

test('limits validate zero, finite overrides and retry bounds; diagnostics survive restart', t => {
    assert.equal(limits({}).turn, 0);
    assert.equal(limits({}).idle, 0);
    assert.equal(limits({ RELAYPANE_TURN_MS: '3000' }).turn, 3000);
    assert.throws(() => limits({ RELAYPANE_RECONNECTS: '9' }));
    const dir = temporary(t);
    logEvent(dir, { event: 'disconnect', code: 'EPIPE' });
    assert.equal(JSON.parse(fs.readFileSync(path.join(dir,'connection.jsonl'),'utf8')).code, 'EPIPE');
});
