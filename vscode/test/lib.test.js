'use strict';
const { test, before, after } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const http = require('node:http');
const os = require('node:os');
const path = require('node:path');
const { Api, link } = require('../lib/api');
const { turn, fit, toApi, onlyCode } = require('../lib/agent');
const { execute, isSensitive, replaceOnce } = require('../lib/tools');

let dir, root, server, base;
let reply = () => {};          // (body, res) => answers /chat/completions
const seen = [];
before(async () => {
    dir = fs.realpathSync(fs.mkdtempSync(path.join(os.tmpdir(), 'camra-vsc-')));
    root = path.join(dir, 'project');
    fs.mkdirSync(path.join(root, 'src'), { recursive: true });
    fs.writeFileSync(path.join(root, 'src/a.js'), 'const a = 1;\nconst b = 2;\n');
    fs.writeFileSync(path.join(root, 'win.txt'), 'un\r\ndeux\r\ntrois\r\n');
    fs.writeFileSync(path.join(root, 'latin.txt'), Buffer.from('caf\xe9', 'latin1'));
    fs.writeFileSync(path.join(dir, 'secret.txt'), 'secret');
    server = http.createServer(async (req, res) => {
        let raw = '';
        for await (const c of req) raw += c;
        const body = raw ? JSON.parse(raw) : null;
        seen.push({ url: req.url, auth: req.headers.authorization, body });
        reply(body, res, req);
    });
    await new Promise((r) => server.listen(0, '127.0.0.1', r));
    base = `http://127.0.0.1:${server.address().port}`;
});
after(() => { server.close(); server.closeAllConnections(); fs.rmSync(dir, { recursive: true, force: true }); });

const json = (res, code, o) => { res.writeHead(code, { 'Content-Type': 'application/json' }); res.end(JSON.stringify(o)); };
const stream = (res, ...deltas) => {
    res.writeHead(200, { 'Content-Type': 'text/event-stream' });
    for (const d of deltas) res.write(`data: ${JSON.stringify({ choices: [{ delta: d }] })}\n\n`);
    res.end('data: [DONE]\n\n');
};
const api = () => new Api(() => ({ baseUrl: base + '/v1/', key: 'k' }));

/** Host that writes on the disk and records the questions. */
function host(answer = true) {
    const asked = [];
    return {
        asked, roots: [root], read: async () => null, problems: async () => 'src/a.js:1: Error: x',
        apply: async ({ file, after: text }) => { fs.mkdirSync(path.dirname(file), { recursive: true }); fs.writeFileSync(file, text); return ''; },
        approve: async (r) => { asked.push(r); return typeof answer === 'function' ? answer(r) : answer; },
    };
}

test('chat: text cut anywhere, tool call in pieces, key sent, camra-beast capped', async () => {
    reply = (_, res) => {
        res.writeHead(200, { 'Content-Type': 'text/event-stream' });
        const all = Buffer.from([{ content: 'é' }, { reasoning_content: 'hm' }, { content: '€!' },
            { tool_calls: [{ index: 0, id: 'c1', function: { name: 'read_file', arguments: '{"pa' } }] }, { tool_calls: [{ index: 0, function: { arguments: 'th":"x"}' } }] }]
            .map((d) => `data: ${JSON.stringify({ choices: [{ delta: d }] })}\r\n\r\n`).join('') + 'data: [DONE]\n\n');
        let i = 0;
        const next = () => { if (i >= all.length) return res.end(); res.write(all.subarray(i, i += 7)); setImmediate(next); };
        next();
    };
    let text = '', thought = '';
    const r = await api().chat({ model: 'camra-beast', messages: [], effort: 'high' }, { onText: (s) => { text += s; }, onReasoning: (s) => { thought += s; } });
    assert.equal(text, 'é€!');
    assert.equal(thought, 'hm');
    assert.deepEqual(r, { content: 'é€!', toolCalls: [{ id: 'c1', name: 'read_file', args: '{"path":"x"}' }] });
    const q = seen.at(-1);
    assert.equal(q.url, '/v1/chat/completions');
    assert.equal(q.auth, 'Bearer k');
    assert.equal(q.body.max_tokens, 32000);
    assert.equal(q.body.reasoning_effort, 'high');
});

test('API errors keep their status and message; only Camra models are listed', async () => {
    reply = (_, res) => json(res, 429, { error: { message: 'quota' } });
    await assert.rejects(api().chat({ model: 'camra-gpt', messages: [] }), { status: 429, message: 'quota' });
    reply = (_, res) => json(res, 200, { data: [{ id: 'other' }, { id: 'camra-gpt' }, { id: 'camra-arion' }] });
    assert.deepEqual(await api().models(), ['camra-gpt', 'camra-arion']);
});

test('sign-in: code shown, waits, survives a restart of the site', async () => {
    let polls = 0;
    reply = (_, res, req) => {
        if (req.url.endsWith('/start')) return json(res, 200, { code: 'secret', user_code: 'ABCD-2345', verify_url: 'https://camra.fr/x', interval: 1, expires_in: 60 });
        polls++;
        if (polls === 1) return json(res, 502, {});
        json(res, 200, { status: 'approved', api_key: 'sk', user: { name: 'n' } });
    };
    let shown;
    const r = await link(base, { version: '1', device: 'pc', onCode: (c) => { shown = c; } });
    assert.deepEqual(shown, { userCode: 'ABCD-2345', url: 'https://camra.fr/x' });
    assert.equal(r.api_key, 'sk');
    const stop = new AbortController();
    reply = (_, res) => json(res, 200, { code: 's', user_code: 'x', interval: 5, expires_in: 60 });
    const waiting = link(base, { version: '1', device: 'pc', onCode: () => stop.abort(), signal: stop.signal });
    await assert.rejects(waiting, { name: 'AbortError' });
});

test('tools: reading stays in the project, even through a link', async (t) => {
    const h = host();
    assert.equal(await execute('list_dir', {}, h), 'src/\nlatin.txt\nwin.txt');
    assert.equal(await execute('read_file', { path: 'src/a.js', offset: 2, limit: 1 }, h), '2\tconst b = 2;\n… [3 lines in total]');
    assert.match(await execute('read_file', { path: '../secret.txt' }, h), /outside/);
    assert.match(await execute('read_file', { path: path.join(dir, 'secret.txt') }, h), /outside/);
    try { fs.symlinkSync(dir, path.join(root, 'link'), 'junction'); } catch { return t.diagnostic('no links here'); }
    assert.match(await execute('read_file', { path: 'link/secret.txt' }, h), /outside/);
    assert.match(await execute('write_file', { path: 'link/new.txt', content: 'x' }, h), /outside/);
    assert.equal(await execute('search', { pattern: 'secret' }, h), 'No result.');
    fs.rmSync(path.join(root, 'link'), { recursive: true });
    assert.ok(fs.existsSync(path.join(dir, 'secret.txt')));
    assert.equal(h.asked.length, 0);
});

test('tools: search, with a filter, and a regex that never ends', async () => {
    const h = host();
    assert.equal(await execute('search', { pattern: 'const \\w', glob: '*.js' }, h), 'src/a.js:1: const a = 1;\nsrc/a.js:2: const b = 2;');
    assert.equal(await execute('search', { pattern: 'const', glob: '*.{ts}' }, h), 'No result.');
    assert.match(await execute('search', { pattern: '(' }, h), /^Error/);
    fs.writeFileSync(path.join(root, 'slow.txt'), 'a'.repeat(60) + '!');
    const stop = new AbortController();
    setTimeout(() => stop.abort(), 300);
    await assert.rejects(execute('search', { pattern: '^(a+)+$', glob: 'slow.txt' }, h, stop.signal), { name: 'AbortError' });
    fs.rmSync(path.join(root, 'slow.txt'));
});

test('tools: nothing is written or run without a yes', async () => {
    const no = host(false);
    assert.match(await execute('write_file', { path: 'new.txt', content: 'x' }, no), /refused/);
    assert.match(await execute('run_command', { command: 'echo x' }, no), /refused/);
    assert.ok(!fs.existsSync(path.join(root, 'new.txt')));
    assert.equal(no.asked.length, 2);

    const yes = host();
    assert.match(await execute('write_file', { path: 'deep/new.txt', content: 'x' }, yes), /^Created/);
    assert.equal(yes.asked[0].before, null);
    assert.match(await execute('edit_file', { path: 'win.txt', old_string: 'un\ndeux', new_string: 'un\n2' }, yes), /^Edited/);
    assert.equal(fs.readFileSync(path.join(root, 'win.txt'), 'utf8'), 'un\r\n2\r\ntrois\r\n');
    assert.match(await execute('edit_file', { path: 'latin.txt', old_string: 'c', new_string: 'k' }, yes), /UTF-8/);
    assert.match(await execute('run_command', { command: 'echo salut' }, yes), /salut\s+\[exit code 0\]/);

    // typed by the user while the question was on screen
    const late = host(() => { fs.appendFileSync(path.join(root, 'src/a.js'), '// me\n'); return true; });
    assert.match(await execute('edit_file', { path: 'src/a.js', old_string: 'a = 1', new_string: 'a = 3' }, late), /changed in the meantime/);
    assert.match(fs.readFileSync(path.join(root, 'src/a.js'), 'utf8'), /a = 1/);
});

test('tools: a command that lasts is stopped with what it started', async () => {
    const node = `"${process.execPath}"`;
    const wait = (process.platform === 'win32' ? '& ' : '') + `${node} -e "setInterval(()=>{},1000)"`;
    const t0 = Date.now();
    assert.match(await execute('run_command', { command: wait, timeout_seconds: 2 }, host()), /stopped after 2 s/);
    const stop = new AbortController();
    setTimeout(() => stop.abort(), 1000);
    await assert.rejects(execute('run_command', { command: wait }, host(), stop.signal), { name: 'AbortError' });
    assert.ok(Date.now() - t0 < 20000);
});

test('files that run by themselves are always asked', () => {
    for (const f of ['/p/.vscode/tasks.json', 'C:\\p\\.git\\hooks\\pre-commit', '/p/x.code-workspace', '/p/.husky/a']) assert.ok(isSensitive(f), f);
    for (const f of ['/p/src/git.js', '/p/.gitignore', '/p/vscode/a.js']) assert.ok(!isSensitive(f), f);
});

test('edit_file: exact and unique, $ is plain text', () => {
    assert.equal(replaceOnce('a b', 'b', '$& $1'), 'a $& $1');
    assert.throws(() => replaceOnce('a a', 'a', 'b'), /several/);
    assert.throws(() => replaceOnce('aaa', 'aa', 'b'), /several/);
    assert.throws(() => replaceOnce('a', 'z', 'b'), /not found/);
});

test('agent: calls a tool, gives its result back, answers', async () => {
    let n = 0;
    reply = (body, res) => (n++ === 0
        ? stream(res, { content: 'Je lis.' }, { tool_calls: [{ index: 0, id: 'c1', function: { name: 'read_file', arguments: '{"path":"win.txt"}' } }, { index: 1, id: 'c2', function: { name: 'nope', arguments: '{' } }] })
        : stream(res, { content: 'Fini.' }));
    const conv = { model: 'camra-gpt', messages: [{ role: 'user', content: 'go' }] };
    const run = [];
    await turn({ api: api(), conv, system: 'S', agent: true, host: host(), on: { text() {}, reasoning() {}, message() {}, tool: (c) => run.push(c.name) } });
    assert.deepEqual(run, ['read_file', 'nope']);
    assert.deepEqual(conv.messages.map((m) => m.role), ['user', 'assistant', 'tool', 'tool', 'assistant']);
    const sent = seen.at(-1).body;
    assert.deepEqual(sent.messages.map((m) => m.role), ['system', 'user', 'assistant', 'tool', 'tool']);
    assert.match(sent.messages[3].content, /trois/);
    assert.match(sent.messages[4].content, /invalid JSON/);
    assert.ok(sent.tools.length > 3);
});

test('a stopped tool call is not sent again, a long conversation fits', () => {
    const calls = (id) => ({ role: 'assistant', content: '', tool_calls: [{ id, type: 'function', function: { name: 'x', arguments: '{}' } }] });
    assert.deepEqual(toApi([{ role: 'user', content: 'a', display: 'z' }, calls('1'), { role: 'assistant', content: '', error: 'Stopped' }]), [{ role: 'user', content: 'a' }]);

    const long = [{ role: 'user', content: 'old' + 'x'.repeat(500) }, { role: 'assistant', content: 'y' }, { role: 'user', content: 'new' }];
    for (let i = 0; i < 9; i++) long.push(calls('' + i), { role: 'tool', tool_call_id: '' + i, content: 'z'.repeat(1000) });
    const one = fit(long, 8000);
    assert.equal(one.length, long.length);
    assert.match(one[4].content, /^\[old result/);
    assert.equal(long[4].content.length, 1000, 'the stored conversation is not changed');
    const two = fit(long, 7000);
    assert.equal(two[0].content, 'new');
});

test('onlyCode removes the fence, keeps the indentation', () => {
    assert.equal(onlyCode('```js\n  a();\n```\n'), '  a();');
    assert.equal(onlyCode('\n  a();\n'), '  a();');
    assert.equal(onlyCode('x = `\n```\n`'), 'x = `\n```\n`');
});
