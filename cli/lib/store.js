'use strict';
// What stays on this computer: the key, the settings, the conversations of each folder. Readable by the user only.
const crypto = require('node:crypto');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');

const MAX_CONVERSATIONS = 100;

class Store {
    constructor(env = process.env) {
        this.dir = env.CAMRA_CLI_DIR || path.join(os.homedir(), '.config', 'camra', 'cli');
    }

    read(name) {
        try { return JSON.parse(fs.readFileSync(path.join(this.dir, name), 'utf8')); } catch { return null; }
    }
    write(name, value) {
        const file = path.join(this.dir, name);
        fs.mkdirSync(path.dirname(file), { recursive: true, mode: 0o700 });
        const tmp = `${file}.${process.pid}.tmp`;   // two terminals can write at the same time
        fs.writeFileSync(tmp, JSON.stringify(value), { mode: 0o600 });
        fs.renameSync(tmp, file);
    }

    get key() { return this.read('key.json')?.key || ''; }
    set key(key) {
        if (key) this.write('key.json', { key });
        else fs.rmSync(path.join(this.dir, 'key.json'), { force: true });
    }

    get settings() { return this.read('settings.json') || {}; }
    set(change) { this.write('settings.json', { ...this.settings, ...change }); }

    folder(cwd) { return path.join('conversations', crypto.createHash('sha256').update(cwd).digest('hex').slice(0, 24)); }
    create(cwd) { return { id: crypto.randomBytes(12).toString('hex'), cwd, title: '', messages: [] }; }
    save(conv) {
        if (conv.messages.length) this.write(path.join(this.folder(conv.cwd), `${conv.id}.json`), { ...conv, updatedAt: Date.now() });
    }
    /** Conversations of a folder, the latest first. The oldest ones are deleted past the limit. */
    list(cwd) {
        const folder = this.folder(cwd);
        let names = [];
        try { names = fs.readdirSync(path.join(this.dir, folder)).filter((f) => f.endsWith('.json')); } catch { /* none yet */ }
        const all = names.map((f) => this.read(path.join(folder, f))).filter((c) => Array.isArray(c?.messages)).sort((a, b) => b.updatedAt - a.updatedAt);
        for (const old of all.splice(MAX_CONVERSATIONS)) fs.rmSync(path.join(this.dir, folder, `${old.id}.json`), { force: true });
        return all;
    }
}

module.exports = { Store };
