'use strict';
// Regex search in the project's files. In a worker thread: a regex written by the model can take forever,
// and it must be possible to stop it without freezing VS Code (see search() in tools.js).
const { parentPort, workerData } = require('node:worker_threads');
const fs = require('node:fs');
const path = require('node:path');

const SKIP = new Set(['.git', 'node_modules', 'bin', 'obj', '.venv', 'dist', 'build']);
const MAX_HITS = 300;

const { root, pattern, glob } = workerData;
const rx = new RegExp(pattern);
const nameRx = glob && new RegExp('^' + glob.split(/(\*\*\/|\*\*|\*|\?)/).map((p) => ({ '**/': '(?:.*/)?', '**': '.*', '*': '[^/]*', '?': '[^/]' }[p] ?? p.replace(/[.+^${}()|[\]\\]/g, '\\$&'))).join('') + '$', 'i');

const hits = [];
function file(full, rel) {
    const target = glob?.includes('/') ? rel : path.basename(rel);
    if (nameRx && !nameRx.test(target)) return;
    let text;
    try {
        if (fs.statSync(full).size > 2_000_000) return;
        text = fs.readFileSync(full, 'utf8');
    } catch { return; }
    if (text.includes('\0')) return;
    const lines = text.split(/\r?\n/);
    for (let i = 0; i < lines.length && hits.length < MAX_HITS; i++)
        if (rx.test(lines[i])) hits.push(`${rel}:${i + 1}: ${lines[i].trim().slice(0, 400)}`);
}
function walk(dir, rel) {
    let entries = [];
    try { entries = fs.readdirSync(dir, { withFileTypes: true }); } catch { /* not readable: skip */ }
    for (const e of entries) {
        if (hits.length >= MAX_HITS) return;
        const full = path.join(dir, e.name), r = rel ? `${rel}/${e.name}` : e.name;
        // links are neither files nor folders here: they are not followed, they could lead out of the project
        if (e.isDirectory()) { if (!SKIP.has(e.name.toLowerCase())) walk(full, r); }
        else if (e.isFile()) file(full, r);
    }
}
if (fs.statSync(root).isDirectory()) walk(root, '');
else file(root, path.basename(root));
parentPort.postMessage(hits.length >= MAX_HITS ? [...hits, `… (${MAX_HITS} results at most)`] : hits);
