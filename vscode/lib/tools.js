'use strict';
// The agent's tools, also used by the command line (cli/). Reading is free, limited to the project folders; every
// write or command goes through host.approve() first. `host` is what depends on VS Code (see extension.js), so this file is testable alone.
const fs = require('node:fs/promises');
const path = require('node:path');
const { spawn } = require('node:child_process');
const { Worker } = require('node:worker_threads');

const MAX_OUTPUT = 30000;
const MAX_FILE = 5_000_000;
const SEARCH_MS = 20000;

const fn = (name, description, properties, ...required) => ({ type: 'function', function: { name, description, parameters: { type: 'object', properties, required } } });
const p = (type, description) => ({ type, description });

const DEFINITIONS = [
    fn('list_dir', 'List files and folders in a directory (relative to the project folder).', { path: p('string', 'Directory path. Default: project folder.') }),
    fn('read_file', 'Read a text file. Returns numbered lines.',
        { path: p('string', 'File path'), offset: p('integer', 'First line (1-based)'), limit: p('integer', 'Max lines (default 2000)') }, 'path'),
    fn('search', 'Search file contents with a JavaScript regular expression (recursive, line by line).',
        { pattern: p('string', 'Regex'), path: p('string', 'Directory to search (default project folder)'), glob: p('string', 'File name filter, e.g. *.cs') }, 'pattern'),
    fn('get_problems', 'Errors and warnings VS Code currently shows (compiler, linter), for one file or the whole project.', { path: p('string', 'File path. Default: every file.') }),
    fn('write_file', 'Create or overwrite a file with the given content.', { path: p('string', 'File path'), content: p('string', 'Full file content') }, 'path', 'content'),
    fn('edit_file', 'Replace an exact, unique string in a file.',
        { path: p('string', 'File path'), old_string: p('string', 'Exact text to replace (must be unique)'), new_string: p('string', 'Replacement text') }, 'path', 'old_string', 'new_string'),
    fn('run_command', 'Run a command in the project folder and return its output (PowerShell on Windows, sh elsewhere).',
        { command: p('string', 'Command'), timeout_seconds: p('integer', 'Timeout (default 120, max 600)') }, 'command'),
];

const trunc = (s) => (s.length <= MAX_OUTPUT ? s : s.slice(0, MAX_OUTPUT) + `\n… [truncated, ${s.length - MAX_OUTPUT} more characters]`);
const int = (v, def) => (Number.isFinite(Number(v)) && v !== null && v !== '' ? Math.trunc(Number(v)) : def);

/** Short text shown to the user for a tool call. */
function describe(name, args) {
    if (name === 'run_command') return String(args?.command ?? '');
    if (name === 'search') return String(args?.pattern ?? '');
    return String(args?.path || '.');
}

const inside = (root, file) => { const r = path.relative(root, file); return r === '' || (r !== '..' && !r.startsWith('..' + path.sep) && !path.isAbsolute(r)); };

/** Real path of a file that may not exist yet: links are resolved on the part that exists. */
async function real(file) {
    try { return await fs.realpath(file); }
    catch (err) {
        if (err.code !== 'ENOENT') throw err;
        // a link to a missing target is refused: writing through it would create a file somewhere else
        if (await fs.lstat(file).then(() => true, () => false)) throw new Error(`Refused: ${file} is a broken link.`);
        const dir = path.dirname(file);
        return dir === file ? file : path.join(await real(dir), path.basename(file));
    }
}

/** Absolute path of a file named by the model. Throws outside the project folders, links included. */
async function resolve(roots, name) {
    const file = path.resolve(roots[0], String(name || '.').trim().replace(/^"|"$/g, ''));
    const target = await real(file);
    for (const root of roots) if (inside(await real(root), target)) return file;
    throw new Error(`Refused: ${file} is outside the project folders.`);
}

/** Files that VS Code, git or a container run by themselves: "always allow edits" never covers them. */
const isSensitive = (file) => file.split(/[\\/]/).some((s) => /^(\.git|\.vscode|\.husky|\.devcontainer)$/i.test(s)) || /\.code-workspace$/i.test(file);

/** Text of a file on disk; `readOnly` when it is not UTF-8 (writing it back would damage it). */
async function readDisk(file) {
    const st = await fs.stat(file);
    if (st.isDirectory()) throw new Error(`${file} is a folder.`);
    if (st.size > MAX_FILE) throw new Error(`File too big (${st.size} bytes).`);
    const buf = await fs.readFile(file);
    if (buf.includes(0)) throw new Error('Not a text file.');
    try { return { text: new TextDecoder('utf-8', { fatal: true }).decode(buf), readOnly: false }; }
    catch { return { text: buf.toString('latin1'), readOnly: true }; }
}

function replaceOnce(text, oldS, newS) {
    if (!oldS) throw new Error('old_string is empty.');
    const crlf = text.includes('\r\n');
    const lf = (s) => s.replace(/\r\n/g, '\n');
    const src = lf(text), find = lf(oldS);
    const at = src.indexOf(find);
    if (at < 0) throw new Error('old_string was not found in the file.');
    if (src.indexOf(find, at + 1) >= 0) throw new Error('old_string appears several times: add more context.');
    const out = src.slice(0, at) + lf(newS) + src.slice(at + find.length);
    return crlf ? out.replace(/\n/g, '\r\n') : out;
}

function search(root, pattern, glob, signal) {
    return new Promise((done, fail) => {
        const w = new Worker(path.join(__dirname, 'search-worker.js'), { workerData: { root, pattern, glob } });
        const end = (f, v) => { clearTimeout(timer); signal?.removeEventListener('abort', stop); w.terminate(); f(v); };
        const stop = () => end(fail, signal.reason);
        const timer = setTimeout(() => end(fail, new Error('Search took too long: use a simpler regex or a smaller folder.')), SEARCH_MS);
        signal?.addEventListener('abort', stop, { once: true });
        w.once('message', (hits) => end(done, hits.length ? hits.join('\n') : 'No result.'));
        w.once('error', (err) => end(fail, err));
    });
}

function run(command, cwd, seconds, signal) {
    const win = process.platform === 'win32';
    const [exe, args] = win
        ? ['powershell.exe', ['-NoProfile', '-NonInteractive', '-Command', "[Console]::OutputEncoding=[Text.Encoding]::UTF8; $ProgressPreference='SilentlyContinue'; " + command]]
        : ['/bin/sh', ['-c', command]];
    return new Promise((done, fail) => {
        // its own process group outside Windows, so that stopping it also stops what it started
        const child = spawn(exe, args, { cwd, windowsHide: true, detached: !win, stdio: ['ignore', 'pipe', 'pipe'] });
        let out = '', why = '';
        const add = (s) => { if (out.length < MAX_OUTPUT * 4) out += s; };
        for (const s of [child.stdout, child.stderr]) { s.setEncoding('utf8'); s.on('data', add); }
        const kill = () => {
            if (win) spawn('taskkill', ['/pid', String(child.pid), '/T', '/F'], { windowsHide: true }).on('error', () => child.kill());
            else try { process.kill(-child.pid, 'SIGKILL'); } catch { /* already gone */ }
        };
        const stop = () => { why = 'abort'; kill(); };
        const timer = setTimeout(() => { why = 'timeout'; kill(); }, seconds * 1000);
        signal?.addEventListener('abort', stop, { once: true });
        const clean = () => { clearTimeout(timer); signal?.removeEventListener('abort', stop); };
        child.once('error', (err) => { clean(); fail(err); });
        child.once('close', (code) => {
            clean();
            if (why === 'abort') return fail(signal.reason);
            done(trunc(out || '(no output)\n') + (why === 'timeout' ? `\n[stopped after ${seconds} s]` : `\n[exit code ${code}]`));
        });
    });
}

/**
 * Runs one tool call and returns the text given to the model. Only an abort throws.
 * host.run(command, folder, seconds, signal) -> text, optional, replaces the shell of this machine (GitHub agent).
 * host: { roots, read(file) -> {text, readOnly} | null, apply({file, before, after}) -> note, problems(file | null), approve(request) -> bool }
 */
async function execute(name, args, host, signal) {
    const refused = 'The user refused this action. Ask how to continue, or suggest something else.';
    const read = async (file) => (await host.read(file)) || readDisk(file);
    try {
        signal?.throwIfAborted();
        if (!args || typeof args !== 'object') return 'Error: invalid JSON arguments.';
        if (name === 'run_command') {
            const command = String(args.command || '');
            if (!command.trim()) return 'Error: empty command.';
            if (!(await host.approve({ kind: 'command', command }))) return refused;
            signal?.throwIfAborted();
            return await (host.run || run)(command, host.roots[0], Math.min(600, Math.max(1, int(args.timeout_seconds, 120))), signal);
        }
        if (name === 'get_problems') return trunc((await host.problems(args.path ? await resolve(host.roots, args.path) : null)) || 'No problem.');
        if (!DEFINITIONS.some((d) => d.function.name === name)) return `Error: unknown tool "${name}".`;

        const file = await resolve(host.roots, args.path);
        if (name === 'list_dir') {
            const entries = await fs.readdir(file, { withFileTypes: true });
            const rows = entries.map((e) => (e.isDirectory() ? e.name + '/' : e.name)).sort((a, b) => b.endsWith('/') - a.endsWith('/') || a.localeCompare(b));
            return trunc(rows.join('\n') || '(empty folder)');
        }
        if (name === 'search') return trunc(await search(file, String(args.pattern || ''), String(args.glob || ''), signal));
        if (name === 'read_file') {
            const lines = (await read(file)).text.split(/\r?\n/);
            const from = Math.max(1, int(args.offset, 1)), count = Math.max(1, int(args.limit, 2000));
            const part = lines.slice(from - 1, from - 1 + count);
            if (!part.length) return `(nothing after line ${lines.length})`;
            const more = from - 1 + part.length < lines.length ? `\n… [${lines.length} lines in total]` : '';
            return trunc(part.map((l, i) => `${from + i}\t${l}`).join('\n')) + more;
        }

        const current = await read(file).catch((err) => { if (err.code === 'ENOENT' && name === 'write_file') return null; throw err; });
        if (current?.readOnly) return 'Error: this file is not in UTF-8. Nothing was changed: the user can open it in an editor and save it in UTF-8.';
        const before = current ? current.text : null;
        const after = name === 'write_file' ? String(args.content ?? '') : replaceOnce(before, String(args.old_string ?? ''), String(args.new_string ?? ''));
        if (before === after) return 'Nothing to change: the file already has this content.';
        const change = { file, before, after };
        if (!(await host.approve({ kind: 'edit', ...change, sensitive: isSensitive(await real(file)) }))) return refused;
        signal?.throwIfAborted();
        // the user may have typed in the file while the question was on screen
        const now = await read(file).catch(() => null);
        if ((now ? now.text : null) !== before) return 'Error: the file changed in the meantime. Read it again before editing it.';
        return (await host.apply(change)) || `${before === null ? 'Created' : 'Edited'}: ${file}`;
    } catch (err) {
        if (signal?.aborted) throw err;
        return `Error: ${err.message}`;
    }
}

module.exports = { DEFINITIONS, execute, describe, resolve, isSensitive, replaceOnce, trunc };
