'use strict';

const fs = require('node:fs');
const path = require('node:path');
const { createHash, randomUUID } = require('node:crypto');

function limits(env = process.env) {
    function number(name, fallback, max = 2147483647) {
        const value = env['RELAYPANE_' + name];
        if (value == null || value.trim() === '') return fallback;
        const parsed = Number(value);
        if (!Number.isSafeInteger(parsed) || parsed < 0 || parsed > max) throw new Error('无效的 RELAYPANE_' + name);
        return parsed;
    }
    return { rpc: number('RPC_MS', 120000) || 120000, turn: number('TURN_MS', 0),
        probe: number('PROBE_MS', 20000) || 20000, discovery: number('DISCOVERY_MS', 120000) || 120000,
        toolSeconds: number('TOOL_SECONDS', 2592000) || 2592000,
        idle: number('IDLE_MS', 0), approval: number('APPROVAL_MS', 0), steer: number('STEER_MS', 30000) || 30000, retries: number('RECONNECTS', 3, 8),
        binding: number('BIND_MS', 60000) || 60000, interrupt: number('CANCEL_GRACE_MS', 15000) || 15000 };
}

function key(...parts) {
    return createHash('sha256').update(JSON.stringify(parts)).digest('hex');
}

// The desktop's single-instance mutex owns the host. Each task is committed independently.
class TaskStore {
    constructor(directory) {
        this.directory = directory;
        this.rooms = new Map();
    }

    room(id) {
        if (!/^[a-f0-9]{32}$/.test(id)) throw new Error('无效的工作区编号。');
        if (this.rooms.has(id)) return this.rooms.get(id);
        const tasks = new Map();
        if (this.directory) {
            const dir = path.join(this.directory, id);
            fs.mkdirSync(dir, { recursive: true });
            for (const name of fs.readdirSync(dir).filter(name => /^[a-f0-9]{64}\.json$/.test(name))) {
                const task = JSON.parse(fs.readFileSync(path.join(dir, name), 'utf8'));
                if (task.room !== id || name !== key(task.id) + '.json') throw new Error('任务记录校验失败，已暂停提交。');
                tasks.set(task.id, task);
            }
        }
        this.rooms.set(id, tasks);
        return tasks;
    }

    save(task, changes) {
        const next = { ...task, ...changes, updated: Date.now() };
        const tasks = this.room(next.room);
        if (this.directory) {
            const target = path.join(this.directory, next.room, key(next.id) + '.json');
            const tmp = target + '.' + randomUUID() + '.tmp';
            try {
                const fd = fs.openSync(tmp, 'wx', 0o600);
                try { fs.writeFileSync(fd, JSON.stringify(next)); fs.fsyncSync(fd); } finally { fs.closeSync(fd); }
                fs.renameSync(tmp, target);
            } finally { try { fs.unlinkSync(tmp); } catch (e) { if (e.code !== 'ENOENT') throw e; } }
        }
        Object.assign(task, next);
        tasks.set(task.id, task);
        return task;
    }

    reserve(room, id, agent, text, origin) {
        if (typeof id !== 'string' || !id || id.length > 256) throw new Error('缺少任务编号。');
        const existing = this.room(room).get(id);
        if (existing && (existing.agent !== agent || existing.input !== text || existing.origin?.source !== origin?.source))
            throw new Error('同一任务编号对应了不同的输入。');
        if (existing) return existing;
        return this.save({ room, id, agent, input: text, origin, sequence: this.room(room).size }, { phase: 'queued' });
    }
}

function logEvent(directory, fields) {
    if (!directory) return;
    try {
        fs.mkdirSync(directory, { recursive: true });
        const file = path.join(directory, 'connection.jsonl');
        if (fs.existsSync(file) && fs.statSync(file).size > 2 * 1024 * 1024) {
            fs.renameSync(file, file + '.1');
        }
        fs.appendFileSync(file, JSON.stringify({ time: new Date().toISOString(), ...fields }) + '\n', { mode: 0o600 });
    } catch { /* Losing diagnostics must not terminate a native turn. */ }
}

module.exports = { TaskStore, limits, key, logEvent };
