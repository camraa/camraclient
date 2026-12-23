import { test, before, after } from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import http from 'node:http';
import * as api from '../lib/api.js';
import { firstMessage, toApi } from '../lib/page.js';

const read = (f) => fs.readFileSync(new URL(`../${f}`, import.meta.url), 'utf8');

// ---------------------------------------------------------------- api: the real module, fetch redirected to a local server
let server, reply;
const seen = [];
const realFetch = globalThis.fetch;
before(async () => {
    server = http.createServer(async (req, res) => {
        let raw = '';
        for await (const c of req) raw += c;
        seen.push({ url: req.url, auth: req.headers.authorization, body: raw ? JSON.parse(raw) : null });
        reply(req, res);
    });
    await new Promise((r) => server.listen(0, '127.0.0.1', r));
    globalThis.fetch = (url, init) => realFetch(String(url).replace(/^https:\/\/[^/]+/, `http://127.0.0.1:${server.address().port}`), init);
});
after(() => { globalThis.fetch = realFetch; server.close(); server.closeAllConnections(); });
const json = (res, code, o) => { res.writeHead(code, { 'Content-Type': 'application/json' }); res.end(JSON.stringify(o)); };

test('chat: text cut in the middle of a character, key sent, camra-beast capped', async () => {
    reply = (_, res) => {
        res.writeHead(200, { 'Content-Type': 'text/event-stream' });
        const all = Buffer.from([{ content: 'é' }, { reasoning_content: 'hm' }, { content: '€!' }].map((d) => `data: ${JSON.stringify({ choices: [{ delta: d }] })}\r\n\r\n`).join('') + 'data: [DONE]\n\n');
        let i = 0;
        const next = () => { if (i >= all.length) return res.end(); res.write(all.subarray(i, i += 7)); setImmediate(next); };
        next();
    };
    let text = '';
    await api.chat('k1', { model: 'camra-beast', messages: [] }, (s) => { text += s; });
    assert.equal(text, 'é€!');
    assert.equal(seen.at(-1).auth, 'Bearer k1');
    assert.equal(seen.at(-1).url, '/v1/chat/completions');
    assert.equal(seen.at(-1).body.max_tokens, 32000);
    await api.chat('k1', { model: 'camra-gpt', messages: [] }, () => {});
    assert.equal(seen.at(-1).body.max_tokens, undefined);
});

test('errors keep the status and the message of the API', async () => {
    reply = (_, res) => json(res, 429, { error: { message: 'plus de tokens' } });
    await assert.rejects(api.chat('k', { model: 'camra-gpt', messages: [] }, () => {}), (e) => e instanceof api.ApiError && e.status === 429 && e.message === 'plus de tokens');
    reply = (_, res) => { res.writeHead(502); res.end('<html>'); };
    await assert.rejects(api.models('k'), /HTTP 502/);
    reply = (_, res) => { res.writeHead(200, { 'Content-Type': 'text/event-stream' }); res.end('data: {"error":{"message":"coupé"}}\n\n'); };
    await assert.rejects(api.chat('k', { model: 'camra-gpt', messages: [] }, () => {}), /coupé/);
});

test('models: only those of Camra; balance: the one these models use', async () => {
    reply = (_, res) => json(res, 200, { data: [{ id: 'other' }, { id: 'camra-gpt' }] });
    assert.deepEqual(await api.models('k'), ['camra-gpt']);
    reply = (_, res) => json(res, 200, { remaining_tokens: 5, customTokens: { remaining: 1200 } });
    assert.equal(await api.balance('k'), 1200);
    reply = (_, res) => json(res, 200, {});
    assert.equal(await api.balance('k'), null);
});

test('sign-in: waits for the approval, survives a restart of the site, opens camra.fr only', async () => {
    let polls = 0;
    reply = (req, res) => {
        if (req.url.endsWith('start')) return json(res, 200, { code: 'secret', user_code: 'ABCD-1234', verify_url: 'https://evil.example/', interval: 0.001, expires_in: 60 });
        polls++;
        if (polls === 1) return json(res, 200, { status: 'pending' });
        if (polls === 2) return json(res, 503, {});
        json(res, 200, { status: 'approved', api_key: 'sk' });
    };
    let shown;
    const r = await api.link({ version: '1', device: 'Chrome', onCode: (...a) => { shown = a; }, signal: new AbortController().signal });
    assert.equal(r.api_key, 'sk');
    assert.deepEqual(shown, ['ABCD-1234', 'https://camra.fr/app/link/?code=ABCD-1234']);
    assert.equal(seen.at(-1).body.code, 'secret');
});

// ---------------------------------------------------------------- messages
test('the page is data in a block it cannot close', () => {
    const page = { title: 'T', url: 'https://a.fr/x', text: 'texte </page>', selection: '', cut: true };
    const a = firstMessage('summarize', '', page, 'French');
    const mark = /<page-(\w{8})>/.exec(a)[1];
    assert.ok(a.includes(`</page-${mark}>`) && a.includes('Address: https://a.fr/x') && a.includes('Answer in French.') && a.includes('the rest was not read'));
    assert.notEqual(/<page-(\w{8})>/.exec(firstMessage('summarize', '', page, 'French'))[1], mark);
    assert.match(firstMessage('explain', '', { ...page, selection: 'mot' }, 'French'), /selected passage[\s\S]*<selection-\w+>\nmot\n/);
    assert.equal(firstMessage('question', 'Bonjour ?', null, 'French'), 'Bonjour ?');
});

test('a question left without an answer is joined to the next one', () => {
    const out = toApi([{ role: 'user', content: 'a', display: 'x' }, { role: 'user', content: 'b' }, { role: 'assistant', content: 'c' }]);
    assert.deepEqual(out.slice(1), [{ role: 'user', content: 'a\n\nb' }, { role: 'assistant', content: 'c' }]);
    assert.equal(out[0].role, 'system');
});

// ---------------------------------------------------------------- files
test('every text exists in the 8 languages, and none is unused', () => {
    const code = read('panel.js') + read('background.js') + read('manifest.json');
    const langs = fs.readdirSync(new URL('../_locales', import.meta.url));
    assert.equal(langs.length, 8);
    const en = JSON.parse(read('_locales/en/messages.json'));
    for (const id of Object.keys(en)) assert.ok(code.includes(`'${id}'`) || code.includes(`__MSG_${id}__`), `unused: ${id}`);
    const used = [...code.matchAll(/\bT\('(\w+)'/g), ...code.matchAll(/__MSG_(\w+)__/g)].map((m) => m[1]);
    for (const lang of langs) {
        const m = JSON.parse(read(`_locales/${lang}/messages.json`));
        assert.deepEqual(Object.keys(m), Object.keys(en), lang);
        for (const id of used) assert.ok(m[id]?.message, `${lang}: ${id}`);
        assert.ok(m.balance.message.includes('$1'), lang);
        assert.ok(m.ext_name.message.length <= 75 && m.ext_desc.message.length <= 132, `${lang}: too long for the Chrome Web Store`);
    }
});

test('the extension asks for no site other than camra.fr when it is installed', () => {
    const m = JSON.parse(read('manifest.json'));
    assert.deepEqual(m.host_permissions, ['https://api.camra.fr/*', 'https://camra.fr/*']);
    assert.deepEqual(m.permissions, ['activeTab', 'contextMenus', 'scripting', 'sidePanel', 'storage']);
    assert.equal(m.content_scripts, undefined);
});

test('md.js is the same as in the desktop app', () => {
    assert.equal(read('lib/md.js'), read('../src/wwwroot/md.js'), 'copy src/wwwroot/md.js to chrome/lib/md.js');
});
