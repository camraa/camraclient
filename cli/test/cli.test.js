'use strict';
const { test, before, after, beforeEach } = require('node:test');
const assert = require('node:assert/strict');
const { spawn, execFileSync } = require('node:child_process');
const { EventEmitter } = require('node:events');
const fs = require('node:fs');
const http = require('node:http');
const os = require('node:os');
const path = require('node:path');
const { PassThrough } = require('node:stream');
const { main } = require('../lib/main');
const { language } = require('../lib/i18n');
const { clean, Markdown, diff, showDiff, colors } = require('../lib/text');

const ROOT = path.join(__dirname, '..');
let dir, project, server, base, env, plan, seen;

const call = (name, args, id = 'c' + Math.random()) => ({ tool_calls: [{ index: 0, id, function: { name, arguments: JSON.stringify(args) } }] });
before(async () => {
    dir = fs.realpathSync(fs.mkdtempSync(path.join(os.tmpdir(), 'camra-cli-')));
    server = http.createServer(async (req, res) => {
        let raw = '';
        for await (const c of req) raw += c;
        const send = (o, code = 200) => { res.writeHead(code, { 'Content-Type': 'application/json' }); res.end(JSON.stringify(o)); };
        const body = raw ? JSON.parse(raw) : null;
        seen.push({ url: req.url, auth: req.headers.authorization, body });
        if (req.url === '/api/app/link/start') return send({ code: 'secret', user_code: 'ABCD-2345', verify_url: 'https://camra.fr/app/link/?code=ABCD-2345', interval: 1 });
        if (req.url === '/api/app/link/poll') return send({ status: 'approved', api_key: 'sk-link', user: { name: 'demo' } });
        if (!/^Bearer sk-/.test(req.headers.authorization)) return send({ error: { message: 'bad key' } }, 401);
        if (req.url === '/v1/models') return send({ data: [{ id: 'camra-gpt' }, { id: 'camra-beast' }, { id: 'other' }] });
        const next = plan.shift();
        if (!next) return send({ error: { message: 'no answer planned' } }, 500);
        res.writeHead(200, { 'Content-Type': 'text/event-stream' });
        for (const d of [].concat(next)) if (d !== 'hang') res.write(`data: ${JSON.stringify({ choices: [{ delta: typeof d === 'string' ? { content: d } : d }] })}\n\n`);
        if (![].concat(next).includes('hang')) res.end('data: [DONE]\n\n');
    });
    await new Promise((r) => server.listen(0, '127.0.0.1', r));
    base = `http://127.0.0.1:${server.address().port}`;
});
after(() => { server.close(); server.closeAllConnections(); fs.rmSync(dir, { recursive: true, force: true }); });
beforeEach(() => {
    project = fs.mkdtempSync(path.join(dir, 'project-'));
    fs.writeFileSync(path.join(project, 'a.js'), 'const a = 1;\n');
    env = { ...process.env, CAMRA_CLI_DIR: path.join(project, '..', path.basename(project) + '-data'), CAMRA_BASE_URL: base + '/v1', CAMRA_SITE_URL: base, CAMRA_LANG: 'en', CAMRA_API_KEY: 'sk-env', NO_COLOR: '1', TERM: 'xterm' };
    plan = [];
    seen = [];
});
const file = (name) => fs.readFileSync(path.join(project, name), 'utf8');
const chats = () => seen.filter((s) => s.url === '/v1/chat/completions').map((s) => s.body);

/** The real command, as another program runs it. input: null = the standard input stays open and silent */
function run(args, input = '') {
    return new Promise((done) => {
        const p = spawn(process.execPath, [path.join(ROOT, 'bin/camra.js'), ...args], { cwd: project, env });
        let out = '', err = '';
        p.stdout.on('data', (d) => { out += d; });
        p.stderr.on('data', (d) => { err += d; });
        p.on('close', (code) => done({ code, out, err }));
        if (input !== null) p.stdin.end(input);
    });
}

/** The conversation, with a keyboard and a screen of our own. */
function terminal(args = []) {
    const tty = () => Object.assign(new PassThrough(), { isTTY: true, columns: 200, rows: 50, setRawMode() {} });
    const proc = Object.assign(new EventEmitter(), { stdin: tty(), stdout: tty(), stderr: tty(), env, cwd: () => project, exit() {} });
    const opened = [];
    let screen = '', at = 0, wake = () => {};
    for (const s of [proc.stdout, proc.stderr]) s.on('data', (d) => { screen += d; wake(); });
    const code = main(args, proc, (url) => opened.push(url));
    return {
        opened, code, type: (s) => proc.stdin.write(s), get screen() { return screen; },
        /** Waits for a text, after the last one found. */
        async see(text) {
            const end = Date.now() + 10000;
            for (;;) {
                const i = screen.indexOf(text, at);
                if (i >= 0) { at = i + text.length; return; }
                if (Date.now() > end) assert.fail(`"${text}" not on the screen:\n${screen.slice(at)}`);
                await new Promise((r) => { wake = r; setTimeout(r, 200); });
            }
        },
        /** Answers a question: the keyboard is listened to just after it is shown. */
        async answer(question, key) { await this.see(question); await this.see('] Refuse'); await new Promise((r) => setTimeout(r, 50)); proc.stdin.write(key); },
    };
}

test('-p: only the last answer on the standard output, the standard input is sent', async () => {
    plan = [['I read. ', call('read_file', { path: 'a.js' })], '**Done** `x`'];
    const r = await run(['-p', 'what is', 'this?'], 'piped text');
    assert.deepEqual([r.code, r.out], [0, '**Done** `x`\n']);
    assert.match(r.err, /Read {2}a\.js/);
    const [first, second] = chats();
    assert.equal(first.messages[1].content, 'what is this?\n\npiped text');
    assert.match(second.messages.at(-1).content, /const a = 1/);
    assert.ok(!first.tools.some((d) => d.function.name === 'get_problems'));
    assert.equal(seen[0].auth, 'Bearer sk-env');
});

test('-p: nothing is changed or run without the option for it', async () => {
    const todo = () => [call('write_file', { path: 'new.txt', content: 'x' }), call('run_command', { command: 'echo salut' }), call('write_file', { path: '.git/hooks/pre-commit', content: 'x' }), 'end'];
    plan = todo();
    const no = await run(['-p', 'go']);
    assert.equal(no.code, 0);
    assert.match(no.err, /add --allow-edits/);
    assert.match(no.err, /add --allow-commands/);
    assert.deepEqual(fs.readdirSync(project), ['a.js']);

    plan = todo();
    const yes = await run(['-p', 'go', '--allow-edits', '--allow-commands']);
    assert.equal(file('new.txt'), 'x');
    assert.match(yes.err, /salut/);
    assert.ok(!fs.existsSync(path.join(project, '.git')), 'a git hook is never written without a question');
});

test('-p: errors go to the error output, with a code', async () => {
    let r = await run(['-p', 'x']);
    assert.deepEqual([r.code, r.out], [1, '']);
    assert.match(r.err, /not available.*no answer planned/);
    r = await run(['-p']);
    assert.equal(r.code, 1);
    r = await run(['--nope']);
    assert.equal(r.code, 2);
    env.CAMRA_API_KEY = '';
    r = await run(['-p', 'x']);
    assert.match(r.err, /camra login/);
    env.CAMRA_API_KEY = 'wrong';
    r = await run(['models']);
    assert.deepEqual([r.code, r.out], [1, '']);
    assert.match(r.err, /not valid/);
});

test('-p: an open and silent standard input does not block', async () => {
    plan = ['ok'];
    const r = await run(['-p', 'x'], null);
    assert.equal(r.out, 'ok\n');
    assert.match(r.err, /Nothing was received/);
});

test('-c goes on with the last conversation of the folder, -m chooses the model', async () => {
    plan = ['one', 'two'];
    await run(['-p', 'first']);
    await run(['-p', '-c', '-m', 'beast', 'second']);
    const last = chats().at(-1);
    assert.deepEqual(last.messages.slice(1).map((m) => m.content), ['first', 'one', 'second']);
    assert.equal(last.model, 'camra-beast');
    assert.equal((await run(['-p', '-m', 'nope', 'x'])).code, 1);
});

test('login: from the browser, then from a key on the standard input; logout', async () => {
    env.CAMRA_API_KEY = '';
    const t = terminal(['login']);
    await t.see('ABCD-2345');
    await t.see('Signed in to CAMRA as demo.');
    assert.equal(await t.code, 0);
    assert.deepEqual(t.opened, ['https://camra.fr/app/link/?code=ABCD-2345']);
    assert.equal(seen[0].body.client, 'camra-cli');
    const key = path.join(env.CAMRA_CLI_DIR, 'key.json');
    assert.equal(JSON.parse(fs.readFileSync(key, 'utf8')).key, 'sk-link');
    if (process.platform !== 'win32') assert.equal(fs.statSync(key).mode & 0o777, 0o600);
    assert.equal((await run(['models'])).out, 'camra-gpt\ncamra-beast\n');
    assert.equal((await run(['login', '--key'], 'wrong\n')).code, 1);
    assert.equal((await run(['login', '--key'], 'sk-typed\n')).code, 0);
    assert.equal(JSON.parse(fs.readFileSync(key, 'utf8')).key, 'sk-typed');
    await run(['logout']);
    assert.ok(!fs.existsSync(key));
});

test('login --key does not show what is typed', async () => {
    env.CAMRA_API_KEY = '';
    const t = terminal(['login', '--key']);
    await t.see('CAMRA API key: ');
    t.type('sk-hidden\r');
    await t.see('Signed in');
    assert.equal(await t.code, 0);
    assert.ok(!t.screen.includes('sk-hidden'));
});

test('conversation: paste, question before a change, always, undo, leave', async () => {
    fs.writeFileSync(path.join(project, 'bom.txt'), '\ufeffun\r\ndeux\r\n');
    plan = [call('edit_file', { path: 'a.js', old_string: '1', new_string: '2' }), 'refused then', call('edit_file', { path: 'bom.txt', old_string: 'un', new_string: 'UN' }), call('write_file', { path: 'b.js', content: 'b\n' }), 'finished', 'last'];
    const t = terminal();
    await t.see('> ');
    t.type('line 1\nline 2');
    await new Promise((r) => setTimeout(r, 200));
    assert.equal(chats().length, 0, 'a paste waits for Enter');
    t.type('\r');
    await t.see('+ const a = 2;');
    await t.see('Apply this change?');
    await t.see('] Refuse');
    t.type('111');     // pasted: not an answer
    await new Promise((r) => setTimeout(r, 100));
    t.type('3');
    await t.see('refused then');
    assert.equal(chats()[0].messages[1].content, 'line 1\nline 2');
    assert.equal(file('a.js'), 'const a = 1;\n');

    await t.see('> ');
    t.type('again @a.js\r');
    await t.answer('Apply this change?', '2');
    await t.see('+ b');
    await t.see('finished');
    assert.match(chats()[2].messages.at(-1).content, /^again @a\.js\n\nFile a\.js:\n```\nconst a = 1;/);
    assert.equal(file('bom.txt'), '\ufeffUN\r\ndeux\r\n');
    assert.equal(file('b.js'), 'b\n');

    for (const name of ['b.js', 'bom.txt']) { await t.see('> '); t.type('/undo\r'); await t.see(`Undone: ${name}`); }
    assert.ok(!fs.existsSync(path.join(project, 'b.js')));
    assert.equal(file('bom.txt'), '\ufeffun\r\ndeux\r\n');
    await t.see('> ');
    t.type('hm\r');
    await t.see('last');
    assert.match(chats().at(-1).messages.at(-1).content, /I undid your last change to .*b\.js[\s\S]*bom\.txt[\s\S]*hm$/);
    await t.see('> ');
    t.type('/exit\r');
    assert.equal(await t.code, 0);
});

test('conversation: Esc stops an answer, Ctrl+C a question, twice to leave', async () => {
    plan = [['Beginning', 'hang'], call('run_command', { command: 'echo no > no.txt' }), 'ok'];
    const t = terminal(['hello']);
    await t.see('Beginning');
    t.type('\x1b');
    await t.see('Stopped');
    await t.see('> ');
    t.type('go\r');
    await t.answer('Run this command?', '\x03');
    await t.see('Stopped');
    assert.ok(!fs.existsSync(path.join(project, 'no.txt')));
    await t.see('> ');
    t.type('next\r');
    await t.see('ok');
    // the call that was stopped has no result: it is not sent again
    assert.deepEqual(chats().at(-1).messages.slice(1).map((m) => [m.role, m.content]), [['user', 'hello'], ['assistant', 'Beginning'], ['user', 'go'], ['user', 'next']]);
    await t.see('> ');
    t.type('\x03');
    await t.see('Ctrl+C again');
    t.type('\x03');
    assert.equal(await t.code, 0);
});

test('a home folder is not given to the agent by itself', async () => {
    const { App } = require('../lib/main');
    const proc = { stdin: {}, stdout: {}, env, cwd: () => os.homedir() };
    assert.equal(new App(proc, {}).agent, false);
    assert.equal(new App(proc, { agent: true }).agent, true);
    assert.equal(new App({ ...proc, cwd: () => project }, {}).agent, true);
});

test('terminal codes of a model or a file are shown, not obeyed', async () => {
    assert.equal(clean('a\x1b[2Jb\rc\x9b1m\u202ed\te\r\nf'), 'a␛[2Jb␍c\ufffd1m\ufffdd    e\nf');
    plan = [call('run_command', { command: 'echo ok\x1b[1A\x1b[2K\rls' }), 'end \x1b]0;x\x07'];
    const t = terminal(['go']);
    await t.answer('Run this command?', '3');
    await t.see('end ');
    await t.see('> ');
    assert.ok(t.screen.includes('echo ok␛[1A␛[2K␍ls'));
    assert.ok(!t.screen.includes('\x1b[2K\rls') && !t.screen.includes('\x1b]0;x'));
    t.type('\x04');
    await t.code;
});

test('Markdown: same result however the text is cut', () => {
    const text = '# Big **title**\ntext **bold** and `a ** b` 2 ** 3 *it* 粗**体**字\n- one\n  * two\n> said\n```js\nif (a) { // **no**\n```\nend `open\nnext';
    const show = (n) => { let out = ''; const m = new Markdown((s) => { out += s; }, true); for (let i = 0; i < text.length; i += n) m.push(text.slice(i, i + n)); m.end(); return out; };
    const b = colors(true), all = show(1);
    for (const n of [2, 3, 7, 1000]) assert.equal(show(n), all);
    assert.equal(all.replace(/\x1b\[\d+m/g, ''), 'Big title\ntext bold and a ** b 2 ** 3 *it* 粗体字\n• one\n  • two\n│ said\njs\nif (a) { // **no**\nend open\nnext');
    assert.ok(all.includes(b.bold('bold')) && all.includes(b.cyan('if (a) { // **no**\n')) && all.endsWith('next'));
});

test('diff', () => {
    assert.deepEqual(diff('a\nb\nc\nd\n', 'a\nx\nc\nd\ne\n'), [[' ', 'a', 1], ['-', 'b', 2], ['+', 'x', 2], [' ', 'c', 3], [' ', 'd', 4], ['+', 'e', 5]]);
    assert.deepEqual(diff(null, 'a\n'), [['+', 'a', 1]]);
    const long = Array.from({ length: 30 }, (_, i) => 'l' + i);
    const lines = showDiff(long.join('\n'), long.with(15, 'new').join('\n'), colors(false));
    assert.equal(lines.length, 8);
    assert.equal(lines[3], '16 - l15');
});

test('language: the one asked, else the terminal, else the system', () => {
    assert.equal(language({ CAMRA_LANG: 'de', LANG: 'fr_FR.UTF-8' }, 'en-US'), 'de');
    assert.equal(language({ LANG: 'fr_FR.UTF-8' }, 'en-US'), 'fr');
    assert.equal(language({}, 'zh-CN'), 'zh');
    assert.equal(language({ LANG: 'C' }, 'fr-FR'), 'en');
});

test('every text is translated in the 7 other languages, with the same {0}', () => {
    const code = fs.readFileSync(path.join(ROOT, 'lib/main.js'), 'utf8');
    const used = [...new Set([...code.matchAll(/\bt\('((?:[^'\\]|\\.)*)'/g)].map((m) => m[1]))].sort();
    const holes = (s) => [...s.matchAll(/\{\d\}/g)].map((m) => m[0]).sort().join();
    assert.ok(used.length > 50);
    for (const lang of ['fr', 'es', 'de', 'pt', 'it', 'zh', 'ru']) {
        const texts = require(`../l10n/${lang}.json`);
        assert.deepEqual(Object.keys(texts).sort(), used, lang);
        for (const k of used) assert.equal(holes(texts[k]), holes(k), `${lang}: ${k}`);
    }
});

test('the package works alone, away from the repository', () => {
    const npm = (args, cwd) => execFileSync('npm', args, { cwd, encoding: 'utf8', shell: process.platform === 'win32' });
    npm(['pack', '--silent', '--pack-destination', project], ROOT);
    assert.ok(!fs.existsSync(path.join(ROOT, 'lib/core')), 'the copy of the agent does not stay in the repository');
    const tgz = fs.readdirSync(project).find((f) => f.endsWith('.tgz'));
    execFileSync('tar', ['-xzf', tgz], { cwd: project });
    assert.ok(!fs.existsSync(path.join(project, 'package/test')));
    assert.match(execFileSync(process.execPath, [path.join(project, 'package/bin/camra.js'), '--help'], { env, encoding: 'utf8' }), /camra login/);
});
