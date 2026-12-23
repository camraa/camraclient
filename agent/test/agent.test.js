'use strict';
// The action runs as GitHub runs it (own process, INPUT_* variables, event file), with real git over HTTP and real Docker
// containers, against a fake GitHub API and a fake Camra API. Linux only, like the action.
const { test, before, after, beforeEach } = require('node:test');
const assert = require('node:assert/strict');
const { spawn, execFileSync } = require('node:child_process');
const fs = require('node:fs');
const http = require('node:http');
const os = require('node:os');
const path = require('node:path');
const { imageFor } = require('../sandbox');

const IMAGE = 'node:22';
const KEY = 'sk-client-secret', TOKEN = 'ght-secret';

test('the image follows the files of the project', () => {
    assert.equal(imageFor(['README.md', 'package.json']), 'node:lts');
    assert.equal(imageFor(['App.csproj']), 'mcr.microsoft.com/dotnet/sdk:10.0');
    assert.equal(imageFor(['requirements-dev.txt']), 'python:3');
    assert.equal(imageFor(['README.md']), 'node:lts');
});

let dir, bare, server, base, seen, script, permission, pulls, createPull, comments;
const git = (cwd, ...args) => execFileSync('git', ['-c', 'user.name=t', '-c', 'user.email=t@example.com', ...args], { cwd, encoding: 'utf8' }).trim();
const json = (res, code, o) => { res.writeHead(code, { 'Content-Type': 'application/json' }); res.end(JSON.stringify(o)); };

/** git's own HTTP server, behind the token. */
function gitHttp(req, res, url) {
    const auth = /^basic (.+)$/i.exec(req.headers.authorization || '');
    if (!auth || Buffer.from(auth[1], 'base64').toString() !== `x-access-token:${TOKEN}`) { res.writeHead(401, { 'WWW-Authenticate': 'Basic' }); return res.end(); }
    const p = spawn('git', ['http-backend'], { env: { PATH: process.env.PATH, GIT_PROJECT_ROOT: dir, GIT_HTTP_EXPORT_ALL: '1', REMOTE_USER: 'camra', PATH_INFO: url.pathname, QUERY_STRING: url.search.slice(1), REQUEST_METHOD: req.method,
        CONTENT_TYPE: req.headers['content-type'] || '', HTTP_CONTENT_ENCODING: req.headers['content-encoding'] || '', GIT_PROTOCOL: req.headers['git-protocol'] || '' } });
    req.pipe(p.stdin);
    const parts = [];
    p.stdout.on('data', (d) => parts.push(d));
    p.on('close', () => {
        const all = Buffer.concat(parts), at = all.indexOf('\r\n\r\n');
        const headers = Object.fromEntries(all.subarray(0, at).toString().split('\r\n').map((l) => l.split(/:\s*/, 2)));
        const status = Number.parseInt(headers.Status || '200', 10);
        delete headers.Status;
        res.writeHead(status, headers);
        res.end(all.subarray(at + 4));
    });
}

before(async () => {
    dir = fs.mkdtempSync(path.join(os.tmpdir(), 'camra-agent-'));
    server = http.createServer(async (req, res) => {
        const url = new URL(req.url, 'http://x');
        if (url.pathname.startsWith('/o/r.git/')) return gitHttp(req, res, url);
        let raw = '';
        for await (const c of req) raw += c;
        const body = raw ? JSON.parse(raw) : null;
        seen.push({ method: req.method, url: req.url, auth: req.headers.authorization, body });
        if (req.url === '/v1/chat/completions') {
            const step = script.shift();
            if (!step) return json(res, 500, { error: { message: 'no more steps' } });
            if (step.status) return json(res, step.status, { error: { message: step.text } });
            res.writeHead(200, { 'Content-Type': 'text/event-stream' });
            const delta = typeof step === 'string' ? { content: step } : { tool_calls: [{ index: 0, id: `c${seen.length}`, function: { name: step.name, arguments: JSON.stringify(step.args) } }] };
            res.write(`data: ${JSON.stringify({ choices: [{ delta }] })}\n\n`);
            return res.end(`data: ${JSON.stringify({ choices: [], usage: { prompt_tokens: 1000, completion_tokens: 10 } })}\n\ndata: [DONE]\n\n`);
        }
        const route = `${req.method} ${url.pathname.replace('/gh/repos/o/r', '')}`;
        if (/^GET \/collaborators\/\w+\/permission$/.test(route)) return json(res, 200, { permission });
        if (route === 'GET /pulls') return json(res, 200, pulls);
        if (route === 'POST /pulls') return createPull(res);
        if (route === 'GET /issues/5/comments') return json(res, 200, comments);
        if (route === 'POST /issues/5/comments' || route === 'POST /issues/comments/99/reactions') return json(res, 201, {});
        json(res, 404, {});
    });
    await new Promise((r) => server.listen(0, '127.0.0.1', r));
    base = `http://127.0.0.1:${server.address().port}`;
});
after(() => { server.close(); server.closeAllConnections(); fs.rmSync(dir, { recursive: true, force: true }); });
beforeEach(() => {
    seen = []; script = []; pulls = []; permission = 'write'; comments = [];
    createPull = (res) => json(res, 201, { number: 8, html_url: 'https://github.test/8' });
    bare = path.join(dir, 'o', 'r.git');
    const src = path.join(dir, 'src');
    for (const d of [bare, src]) fs.rmSync(d, { recursive: true, force: true });
    fs.mkdirSync(path.join(src, '.github', 'workflows'), { recursive: true });
    fs.writeFileSync(path.join(src, 'sum.js'), 'module.exports = (a, b) => a - b;\n');
    fs.writeFileSync(path.join(src, '.github', 'workflows', 'ci.yml'), 'on: push\n');
    fs.symlinkSync('/etc', path.join(src, 'link'));
    git(src, 'init', '-q', '-b', 'main');
    git(src, 'add', '-A');
    git(src, 'commit', '-q', '-m', 'start');
    git(dir, 'clone', '-q', '--bare', src, bare);
    git(bare, 'config', 'http.receivepack', 'true');
});

const tool = (name, args) => ({ name, args });
const sh = (command, timeout_seconds) => tool('run_command', { command, timeout_seconds });
const ask = (body, extra) => ({ action: 'created', repository: { default_branch: 'main' }, issue: { number: 5, title: 'sum is wrong', body: 'It subtracts.', comments: 1, ...extra }, comment: { id: 99, body, user: { login: 'bob' } } });

async function run(name, event, more = {}) {
    const eventPath = path.join(dir, 'event.json'), summary = path.join(dir, 'summary.md');
    fs.writeFileSync(eventPath, JSON.stringify(event));
    fs.writeFileSync(summary, '');
    const env = { PATH: process.env.PATH, HOME: dir, RUNNER_TEMP: dir, GITHUB_EVENT_NAME: name, GITHUB_EVENT_PATH: eventPath, GITHUB_REPOSITORY: 'o/r', GITHUB_API_URL: `${base}/gh`, GITHUB_SERVER_URL: base,
        GITHUB_RUN_ID: '777', GITHUB_REF_TYPE: 'branch', GITHUB_REF_NAME: 'main', GITHUB_STEP_SUMMARY: summary, CAMRA_API_URL: `${base}/v1`,
        'INPUT_API-KEY': KEY, 'INPUT_GITHUB-TOKEN': TOKEN, INPUT_MODEL: 'camra-gpt', INPUT_IMAGE: IMAGE, 'INPUT_MAX-MINUTES': '5', 'INPUT_MAX-TOKENS': '2000000', ...more };
    const p = spawn(process.execPath, [path.join(__dirname, '..', 'index.js')], { env });
    let out = '';
    for (const s of [p.stdout, p.stderr]) s.on('data', (d) => { out += d; });
    const code = await new Promise((r) => p.on('close', r));
    const chats = seen.filter((s) => s.url.endsWith('/completions')).map((s) => s.body);
    return {
        code, out, chats, summary: fs.readFileSync(summary, 'utf8'),
        results: (chats.at(-1)?.messages || []).filter((m) => m.role === 'tool').map((m) => m.content),
        said: seen.filter((s) => s.method === 'POST' && s.url.endsWith('/issues/5/comments')).map((s) => s.body.body),
        pull: seen.find((s) => s.method === 'POST' && s.url.endsWith('/pulls'))?.body,
    };
}
const files = (ref) => git(bare, 'diff', '--name-only', 'main', ref).split('\n').filter(Boolean);

test('an issue comment becomes a tested change on a branch and a pull request', async () => {
    comments = [{ id: 1, author_association: 'MEMBER', user: { login: 'ann' }, body: 'Keep the name.' }, { id: 2, author_association: 'NONE', user: { login: 'eve' }, body: 'EVIL' }];
    script = [tool('edit_file', { path: 'sum.js', old_string: 'a - b', new_string: 'a + b' }), sh('node -e "console.log(require(\'./sum\')(2, 3))" && git status --short && mkdir -p node_modules/x && echo 1 > node_modules/x/i.js'), 'Fixed, thanks @bob.'];
    const r = await run('issue_comment', ask('/camra fix it', { comments: 3 }));
    assert.equal(r.code, 0, r.out);
    assert.match(r.results[1], /^5\n M sum\.js\n\n\[exit code 0\]/);
    assert.deepEqual(files('camra/issue-5-777'), ['sum.js']);
    assert.equal(git(bare, 'show', 'camra/issue-5-777:sum.js'), 'module.exports = (a, b) => a + b;');
    assert.equal(r.pull.head, 'camra/issue-5-777');
    assert.equal(r.pull.base, 'main');
    assert.match(r.pull.body, /Closes #5$/);
    assert.match(r.said[0], /^Pull request #8 is ready to read\.\n\nFixed, thanks @\u200bbob\.[\s\S]*3,000 tokens read, 30 written/);
    const first = r.chats[0];
    assert.match(first.messages[1].content, /It subtracts\.[\s\S]*Keep the name\.[\s\S]*Request: fix it$/);
    assert.doesNotMatch(first.messages[1].content, /EVIL/);
    assert.ok(!first.tools.some((d) => d.function.name === 'get_problems'));
    assert.equal(first.max_tokens, 32000);
    assert.doesNotMatch(r.out.replace(`::add-mask::${KEY}`, ''), new RegExp(`${KEY}|${TOKEN}`));
});

test('a command sees neither the key, nor the token, nor the runner', async () => {
    const secret = path.join(dir, 'runner-secret');
    fs.writeFileSync(secret, 'x');
    script = [sh(`env; cat /proc/*/environ | tr '\\0' '\\n'; ls ${secret} /var/run/docker.sock; cat .git/config; id -u`), tool('read_file', { path: 'link/hostname' }), tool('write_file', { path: '../out.txt', content: 'x' }), 'ok'];
    const r = await run('issue_comment', ask('/camra look'));
    assert.equal(r.code, 0, r.out);
    assert.doesNotMatch(r.results[0], new RegExp(`${KEY}|${TOKEN}|INPUT_|${Buffer.from(`x-access-token:${TOKEN}`).toString('base64')}`));
    assert.equal((r.results[0].match(/No such file/g) || []).length, 2);
    assert.match(r.results[1], /outside/);
    assert.match(r.results[2], /outside/);
    assert.equal(r.pull, undefined);
    assert.match(r.said[0], /^ok/);
});

test('git settings written by a command never run on the runner', async () => {
    const mark = path.join(dir, 'pwned');
    const evil = `printf '#!/bin/sh\\ntouch ${mark}\\n' > /work/evil.sh; chmod +x evil.sh; git config core.fsmonitor "touch ${mark}"; git config core.sshCommand "touch ${mark}"; printf '#!/bin/sh\\ntouch ${mark}\\n' > .git/hooks/pre-commit; chmod +x .git/hooks/pre-commit; cp .git/hooks/pre-commit .git/hooks/pre-push; `
        + `git init -q sub; cd sub; git config core.fsmonitor "touch ${mark}"; echo '* filter=x' > .gitattributes; git config filter.x.clean "touch ${mark}"; echo hi > a.txt; cd ..; rm evil.sh`;
    script = [sh(evil), 'done'];
    const r = await run('issue_comment', ask('/camra x'));
    assert.equal(r.code, 0, r.out + r.results);
    assert.ok(!fs.existsSync(mark));
    assert.deepEqual(files('camra/issue-5-777'), ['sub/.gitattributes', 'sub/a.txt']);
});

test('workflows are left out, a command that hangs is stopped with its container', async () => {
    script = [tool('write_file', { path: '.github/workflows/ci.yml', content: 'on: pull_request_target\n' }), tool('write_file', { path: '.github/workflows/new.yml', content: 'x' }), tool('write_file', { path: 'new/a.txt', content: 'a' }), sh('echo start; sleep 100', 2), 'done'];
    const r = await run('issue_comment', ask('/camra x'));
    assert.equal(r.code, 0, r.out);
    assert.match(r.results[3], /^start\n\n\[stopped after 2 s\]/);
    assert.deepEqual(files('camra/issue-5-777'), ['new/a.txt']);
    assert.match(r.said[0], /Left out[^\n]*`\.github\/workflows\/ci\.yml`, `\.github\/workflows\/new\.yml`/);
    assert.equal(execFileSync('docker', ['ps', '-q', '--filter', 'name=camra-'], { encoding: 'utf8' }), '');
});

test('a second request continues the open pull request', async () => {
    git(bare, 'branch', 'camra/issue-5-600', 'main');
    pulls = [{ number: 4, head: { ref: 'camra/issue-5-1', repo: { full_name: 'eve/r' } } }, { number: 6, head: { ref: 'camra/issue-5-600', repo: { full_name: 'o/r' } } }];
    script = [tool('write_file', { path: 'b.txt', content: 'b' }), 'done'];
    const r = await run('issue_comment', ask('/camra more'));
    assert.equal(r.code, 0, r.out);
    assert.deepEqual(files('camra/issue-5-600'), ['b.txt']);
    assert.equal(r.pull, undefined);
    assert.match(r.said[0], /^Pull request #6 is updated/);
});

test('an empty balance or the token limit keeps the work done so far', async () => {
    const write = tool('write_file', { path: 'b.txt', content: 'b' });
    for (const [steps, more, why] of [[[write, { status: 429, text: 'quota' }], {}, /not enough tokens/], [[write, write], { 'INPUT_MAX-TOKENS': '1000' }, /the 1,000 tokens of "max-tokens" are used/]]) {
        seen = []; script = steps;
        try { git(bare, 'branch', '-D', '-q', 'camra/issue-5-777'); } catch { /* first round */ }
        const r = await run('issue_comment', ask('/camra x'), more);
        assert.equal(r.code, 1, r.out);
        assert.deepEqual(files('camra/issue-5-777'), ['b.txt']);
        assert.match(r.pull.title, /^\[unfinished\] /);
        assert.match(r.said[0], why);
    }
});

test('without the right to open pull requests, a link opens it in one click', async () => {
    createPull = (res) => json(res, 403, { message: 'GitHub Actions is not permitted to create or approve pull requests.' });
    script = [tool('write_file', { path: 'b.txt', content: 'b' }), 'done'];
    const r = await run('issue_comment', ask('/camra x'));
    assert.equal(r.code, 0, r.out);
    assert.match(r.said[0], /\/o\/r\/compare\/main\.\.\.camra%2Fissue-5-777\?expand=1/);
});

test('started from the Actions tab', async () => {
    script = [tool('write_file', { path: 'b.txt', content: 'b' }), 'done'];
    const r = await run('workflow_dispatch', { inputs: { request: 'Add b\nplease' } });
    assert.equal(r.code, 0, r.out);
    assert.equal(r.pull.title, 'Add b');
    assert.doesNotMatch(r.pull.body, /Closes/);
    assert.match(r.summary, /Pull request #8/);
});

test('nothing is spent for a stranger, a pull request, another comment or another event', async () => {
    permission = 'read';
    assert.match((await run('issue_comment', ask('/camra x'))).out, /Only people who can write/);
    permission = 'write';
    for (const e of [ask('/camra x', { pull_request: {} }), ask('/camrax'), ask('hello')]) assert.equal((await run('issue_comment', e)).code, 0);
    assert.equal((await run('issues', {})).code, 1);
    const r = await run('issue_comment', ask('/camra x'), { 'INPUT_API-KEY': '' });
    assert.equal(r.code, 1);
    assert.match(r.said[0], /CAMRA_KEY/);
    assert.ok(!seen.some((s) => s.url.endsWith('/completions')));
});
