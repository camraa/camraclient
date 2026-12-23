'use strict';
// Text on the screen: colours, Markdown as it arrives, differences between two versions of a file.

/**
 * What comes from a model, a file or a command can hold terminal codes that hide or rewrite what is on the screen,
 * the approval question included. They are shown instead of being obeyed. Same for the characters that reverse the text.
 */
const clean = (s) => String(s).replace(/\r\n/g, '\n').replace(/\t/g, '    ')
    .replace(/[\u0000-\u0009\u000b-\u001f\u007f-\u009f\u2028\u2029\u202a-\u202e\u2066-\u2069]/g, (c) => (c < ' ' ? String.fromCharCode(0x2400 + c.charCodeAt(0)) : '\ufffd'));

const STYLES = { bold: [1, 22], dim: [2, 22], red: [31, 39], green: [32, 39], yellow: [33, 39], magenta: [35, 39], cyan: [36, 39] };
/** { bold(s), red(s)… }, plain text when `on` is false. */
const colors = (on) => Object.fromEntries(Object.entries(STYLES).map(([k, [a, b]]) => [k, on ? (s) => `\x1b[${a}m${s}\x1b[${b}m` : String]));

/** Markdown written as it arrives, word by word (Chinese: character by character). Code blocks go line by line. */
class Markdown {
    /** @param {(s: string) => void} write */
    constructor(write, on) {
        this.write = write;
        this.c = colors(on);
        this.on = on;
        this.held = '';          // the word being received
        this.lineStart = true;
        this.fence = '';
        this.code = this.bold = this.title = false;
    }

    push(text) {
        if (!this.on) return this.write(clean(text));
        let out = '';
        for (const ch of clean(text)) {
            this.held += ch;
            if (ch === '\n' || (!this.block() && /[\s\u3000-\u9fff\uff00-\uffef]/.test(ch))) out += this.take();
        }
        if (out) this.write(out);
    }

    end() {
        if (this.held) this.write(this.take());
        this.fence = '';
        this.lineStart = true;
        this.code = this.bold = this.title = false;
    }

    /** Inside a code block, or on the line that opens one. */
    block() { return this.fence || (this.lineStart && /^(`{3,}|~{3,})/.test(this.held)); }

    take() {
        const word = this.held;
        this.held = '';
        const mark = /^\s*(`{3,}|~{3,})(.*)/.exec(word);
        if (this.fence) {
            if (mark && mark[1].startsWith(this.fence) && !mark[2].trim()) { this.fence = ''; return ''; }
            return this.c.cyan(word);
        }
        if (this.lineStart && mark) {
            this.fence = mark[1];
            return mark[2].trim() ? this.c.dim(mark[2].trim()) + '\n' : '';
        }
        if (this.lineStart && word.trim()) {
            if (/^#{1,6} $/.test(word)) { this.title = true; this.lineStart = false; return ''; }
            if (/^[-*+] $/.test(word)) { this.lineStart = false; return '• '; }
            if (/^>\s$/.test(word)) { this.lineStart = word.endsWith('\n'); return this.c.dim('│') + word.slice(1); }
            this.lineStart = false;
        }
        let out = '';
        for (const part of word.split(/(`|\*\*|\n)/)) {
            if (!part) continue;
            if (part === '`') this.code = !this.code;
            else if (part === '\n') { out += part; this.lineStart = true; this.code = this.bold = this.title = false; }
            else if (part === '**' && !this.code && (this.bold || /\*\*[^\s*]/.test(word))) this.bold = !this.bold;
            else out += this.code ? this.c.cyan(part) : this.bold || this.title ? this.c.bold(part) : part;
        }
        return out;
    }
}

const MAX_CELLS = 4_000_000;

/** Lines of a change: [' ' | '-' | '+', text, line number]. */
function diff(before, after) {
    const split = (s) => { const l = (s ?? '').replace(/\r\n/g, '\n').split('\n'); if (l.at(-1) === '') l.pop(); return l; };
    const a = split(before), b = split(after);
    let from = 0, endA = a.length, endB = b.length;
    while (from < endA && from < endB && a[from] === b[from]) from++;
    while (endA > from && endB > from && a[endA - 1] === b[endB - 1]) { endA--; endB--; }
    const rows = a.slice(0, from).map((l, i) => [' ', l, i + 1]);
    const n = endA - from, m = endB - from;
    let i = 0, j = 0;
    if (n && m && n * m <= MAX_CELLS) {
        // longest common subsequence, on the part that differs
        const w = m + 1, len = new Uint32Array((n + 1) * w);
        for (let x = n - 1; x >= 0; x--) for (let y = m - 1; y >= 0; y--)
            len[x * w + y] = a[from + x] === b[from + y] ? len[(x + 1) * w + y + 1] + 1 : Math.max(len[(x + 1) * w + y], len[x * w + y + 1]);
        while (i < n && j < m) {
            if (a[from + i] === b[from + j]) { rows.push([' ', a[from + i], from + j + 1]); i++; j++; }
            else if (len[(i + 1) * w + j] >= len[i * w + j + 1]) rows.push(['-', a[from + i], from + ++i]);
            else rows.push(['+', b[from + j], from + ++j]);
        }
    }
    while (i < n) rows.push(['-', a[from + i], from + ++i]);
    while (j < m) rows.push(['+', b[from + j], from + ++j]);
    for (let k = endB; k < b.length; k++) rows.push([' ', b[k], k + 1]);
    return rows;
}

/** The change as lines of text, with 3 lines around each part. */
function showDiff(before, after, c) {
    const rows = diff(before, after);
    const near = new Uint8Array(rows.length);
    rows.forEach(([k], i) => { if (k !== ' ') near.fill(1, Math.max(0, i - 3), i + 4); });
    const wide = String(rows.reduce((n, r) => Math.max(n, r[2]), 1)).length;
    const out = [];
    rows.forEach(([k, text, n], i) => {
        if (!near[i]) { if (i && near[i - 1]) out.push(c.dim(' '.repeat(wide) + ' …')); return; }
        const line = `${String(n).padStart(wide)} ${k} ${clean(text)}`;
        out.push(k === '+' ? c.green(line) : k === '-' ? c.red(line) : c.dim(line));
    });
    if (out.length && !near[rows.length - 1]) out.pop();
    return out;
}

module.exports = { clean, colors, Markdown, diff, showDiff };
