// The extension in a real Chromium: real click on the icon, real side panel, Chrome's own permissions. Only the API is a fake.
import { test, before, after } from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import http from 'node:http';
import os from 'node:os';
import path from 'node:path';
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';
const { chromium } = createRequire(import.meta.url)('playwright');

const ROOT = fileURLToPath(new URL('..', import.meta.url));
const SHOTS = process.env.SHOTS;   // folder: also writes pictures of the panel
const tmp = fs.mkdtempSync(path.join(os.tmpdir(), 'camra-chrome-'));
const asked = [];
let approve = false, fail = null, slow = false;
let server, port, context, cdp, page, id, panel;

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
async function until(what, f) {
    for (let i = 0; i < 100; i++) { const v = await f(); if (v) return v; await sleep(100); }
    assert.fail(`never happened: ${what}. Panel: ${await panel?.run('document.body.innerText').catch((e) => e.message)}`);
}

const ARTICLE = `<!DOCTYPE html><title>Les marées</title><nav>MENU-DU-SITE</nav>
<article><h1>Les marées</h1><p id="p">La Lune attire l'eau des océans.</p><p>${'Deux marées hautes par jour. '.repeat(40)}</p>
<input value="SAISIE-PRIVEE"><p hidden>TEXTE-CACHE</p></article><footer>PIED-DE-PAGE</footer>`;

async function api(req, res) {
    let raw = '';
    for await (const c of req) raw += c;
    const json = (code, o) => { res.writeHead(code, { 'Content-Type': 'application/json' }); res.end(JSON.stringify(o)); };
    const url = req.url.split('?')[0];
    if (url === '/article') { res.writeHead(200, { 'Content-Type': 'text/html; charset=utf-8' }); return res.end(ARTICLE); }
    if (url === '/other') { res.writeHead(200, { 'Content-Type': 'text/html' }); return res.end('<title>Autre page</title><main>Une autre page.</main>'); }
    if (url === '/app/link/') { res.writeHead(200, { 'Content-Type': 'text/html' }); return res.end('<title>link</title>'); }
    if (url === '/api/app/link/start') return json(200, { code: 'secret', user_code: 'ABCD-1234', interval: 1, expires_in: 60 });
    if (url === '/api/app/link/poll') return json(200, approve ? { status: 'approved', api_key: 'sk-test', user: { name: 'x' } } : { status: 'pending' });
    if (req.headers.authorization !== 'Bearer sk-test') return json(401, { error: { message: 'bad key' } });
    if (url === '/v1/models') return json(200, { data: ['camra-gpt', 'camra-arion', 'camra-beast'].map((m) => ({ id: m })) });
    if (url === '/v1/account') return json(200, { customTokens: { remaining: 1234567 } });
    if (url === '/v1/chat/completions') {
        asked.push(JSON.parse(raw));
        if (fail) { const f = fail; fail = null; return json(f, { error: { message: 'solde vide' } }); }
        res.writeHead(200, { 'Content-Type': 'text/event-stream' });
        for (const text of ['La page explique **les marées**.\n\n', '- La Lune attire l\'eau.\n', '- Il y a deux marées hautes par jour.\n', '\n<img src=x onerror="window.HACKED=1">\n']) {
            res.write(`data: ${JSON.stringify({ choices: [{ delta: { content: text } }] })}\n\n`);
            await sleep(slow ? 1500 : 20);
        }
        return res.end('data: [DONE]\n\n');
    }
    res.writeHead(404); res.end();
}

/** The side panel is not a tab: Playwright does not list it, so it is driven through the protocol. */
async function attach() {
    const target = await until('the side panel opens', async () => (await cdp.send('Target.getTargets')).targetInfos.find((t) => t.url === `chrome-extension://${id}/panel.html`));
    const { sessionId } = await cdp.send('Target.attachToTarget', { targetId: target.targetId, flatten: false });
    let n = 0;
    const waiting = new Map();
    cdp.on('Target.receivedMessageFromTarget', (e) => { if (e.sessionId !== sessionId) return; const m = JSON.parse(e.message); waiting.get(m.id)?.(m); });
    const send = (method, params = {}) => new Promise((resolve, reject) => {
        const i = ++n;
        waiting.set(i, (m) => (m.error ? reject(new Error(m.error.message)) : resolve(m.result)));
        cdp.send('Target.sendMessageToTarget', { sessionId, message: JSON.stringify({ id: i, method, params }) }).catch(reject);
    });
    const run = async (expression) => {
        const r = await send('Runtime.evaluate', { expression, awaitPromise: true, returnByValue: true, userGesture: true });
        if (r.exceptionDetails) throw new Error(r.exceptionDetails.exception?.description || r.exceptionDetails.text);
        return r.result.value;
    };
    // the target exists before its page is loaded; the text field is the last thing panel.js puts in it
    await until('the panel is loaded', () => run('!!document.querySelector("textarea")').catch(() => false));
    const seen = (text) => until(text, () => run(`document.body.innerText.includes(${JSON.stringify(text)})`));
    return {
        send, run, seen, targetId: target.targetId,
        click: async (text) => { await seen(text); await run(`[...document.querySelectorAll('button, label')].find((b) => !b.hidden && b.textContent.trim() === ${JSON.stringify(text)}).click()`); },
        type: (text) => run(`(() => { const t = document.querySelector('textarea'); t.value = ${JSON.stringify(text)}; t.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true, cancelable: true })); })()`),
        shot: async (name) => {
            if (!SHOTS) return;
            await sleep(200);
            await send('Emulation.setDeviceMetricsOverride', { width: 400, height: 720, deviceScaleFactor: 2, mobile: false });
            await sleep(100);
            fs.writeFileSync(path.join(SHOTS, `${name}.png`), Buffer.from((await send('Page.captureScreenshot')).data, 'base64'));
            await send('Emulation.clearDeviceMetricsOverride');
        },
    };
}

/** A real click on the icon of the extension, in the tab that shows `url`. */
async function clickIcon(url) {
    const tabs = (await cdp.send('Target.getTargets', { filter: [{ type: 'tab' }] })).targetInfos;
    await cdp.send('Extensions.triggerAction', { id, targetId: tabs.find((t) => t.url.startsWith(url)).targetId });
}

before(async () => {
    server = http.createServer(api);
    await new Promise((r) => server.listen(0, '127.0.0.1', r));
    port = server.address().port;
    // copy of the extension that talks to the fake API. The pages are on "localhost", for which it has no right.
    const dir = path.join(tmp, 'ext');
    fs.cpSync(ROOT, dir, { recursive: true, filter: (f) => !['node_modules', 'test'].includes(path.relative(ROOT, f)) });
    const local = `http://127.0.0.1:${port}`;
    for (const f of ['manifest.json', 'lib/api.js']) {
        const file = path.join(dir, f);
        fs.writeFileSync(file, fs.readFileSync(file, 'utf8').replaceAll(/https:\/\/(api\.)?camra\.fr\/\*/g, 'http://127.0.0.1/*').replaceAll(/https:\/\/(api\.)?camra\.fr/g, local));
    }
    context = await chromium.launchPersistentContext(path.join(tmp, 'profile'), {
        channel: 'chromium', headless: true, locale: 'fr-FR', env: { ...process.env, LANGUAGE: 'fr' },
        args: [`--disable-extensions-except=${dir}`, `--load-extension=${dir}`, '--enable-unsafe-extension-debugging', '--lang=fr'],
    });
    id = (context.serviceWorkers()[0] || await context.waitForEvent('serviceworker')).url().split('/')[2];
    cdp = await context.browser().newBrowserCDPSession();
    page = context.pages()[0];
    await page.goto(`http://localhost:${port}/article?jeton=PRIVE`);
});
after(async () => { await context?.close(); server.close(); server.closeAllConnections(); fs.rmSync(tmp, { recursive: true, force: true }); });

const T = (key, arg) => panel.run(`chrome.i18n.getMessage(${JSON.stringify(key)}, ${JSON.stringify(arg ?? [])})`);
const idle = () => until('the answer ends', () => panel.run('document.querySelector(".send").textContent === "↑"'));

test('sign-in with camra.fr, from the real side panel', async () => {
    await clickIcon(`http://localhost:${port}/article`);
    panel = await attach();
    await panel.seen(await T('signin_title'));
    await panel.shot('1-connexion');
    await panel.click(await T('signin'));
    await panel.seen('ABCD-1234');
    const tab = await until('the page of camra.fr opens', () => context.pages().find((p) => p.url().includes('/app/link/?code=ABCD-1234')));
    approve = true;
    await panel.seen(await T('hello'));
    await tab.close();
    await page.bringToFront();
    await until('balance', () => panel.run('/1\\D?234\\D?567/.test(document.body.innerText)'));
    await panel.shot('2-accueil');
});

test('summarize: only the content of the page is sent, without menus, fields or private address', async () => {
    await panel.click(await T('summarize'));
    await panel.seen('deux marées hautes par jour.');
    await idle();
    const sent = asked.at(-1).messages.at(-1).content;
    assert.match(sent, /La Lune attire l'eau/);
    assert.match(sent, /Title: Les marées/);
    assert.doesNotMatch(sent, /MENU-DU-SITE|PIED-DE-PAGE|SAISIE-PRIVEE|TEXTE-CACHE|PRIVE/);
    assert.equal(await panel.run('window.HACKED'), undefined, 'HTML of the answer is shown as text');
    assert.ok(await panel.run('document.querySelector(".md strong").textContent') === 'les marées');
    await panel.shot('3-resume');
});

test('a question goes on with the same page', async () => {
    await panel.type('Pourquoi deux ?');
    await until('second answer', () => asked.at(-1).messages.at(-1).content === 'Pourquoi deux ?');
    await idle();
    assert.equal(asked.at(-1).messages.length, 4);
    assert.match(asked.at(-1).messages[1].content, /La Lune/);
});

test('no tokens left: message, link to buy, try again', async () => {
    fail = 429;
    await panel.type('Encore ?');
    await panel.seen('solde vide');
    await panel.seen(await T('buy'));
    await panel.shot('4-solde');
    const n = asked.length;
    await panel.click(await T('retry'));
    await until('sent again', () => asked.length === n + 1);
    await idle();
    assert.equal(asked.at(-1).messages.at(-1).content, 'Encore ?');
    assert.equal(await panel.run('document.body.innerText.includes("solde vide")'), false);
});

test('stop keeps what was written; a new chat forgets everything', async () => {
    slow = true;
    await panel.type('Lentement');
    await until('it writes', () => panel.run('document.querySelector(".send").textContent === "■" && document.querySelector("#log article:last-child strong") !== null'));
    await panel.run('document.querySelector(".send").click()');
    await panel.seen(await T('stopped'));
    slow = false;
    assert.ok(await panel.run('document.querySelector("#log article:last-of-type").innerText.includes("les marées")'));
    // new chat while an answer is being written
    slow = true;
    await panel.type('Encore');
    await until('it writes', () => panel.run('document.querySelector(".send").textContent === "■"'));
    await panel.click(await T('new_chat'));
    slow = false;
    await panel.seen(await T('hello'));
    await sleep(300);
    assert.deepEqual(Object.keys(await panel.run('chrome.storage.session.get()')), []);
});

test('explain the selection', async () => {
    await page.evaluate(() => getSelection().selectAllChildren(document.getElementById('p')));
    await panel.click(await T('explain'));
    await panel.seen(await T('explain_selection'));
    await idle();
    assert.match(asked.at(-1).messages.at(-1).content, /<selection-\w+>\nLa Lune attire l'eau des océans\.\n/);
});

test('another site: nothing is read before the click on the icon, then the request goes on', async () => {
    const other = await context.newPage();
    await other.goto(`http://127.0.0.1:${port}/other`);   // the extension has the right here (stands for camra.fr)
    await other.goto(`http://localhost:${port}/other`);
    await other.bringToFront();
    await panel.click(await T('new_chat'));
    const n = asked.length;
    await panel.click(await T('summarize'));
    await panel.seen(await T('need_access'));
    await panel.shot('5-autorisation');
    assert.equal(asked.length, n);
    await clickIcon(`http://localhost:${port}/other`);
    await until('the request goes on', () => asked.length === n + 1);
    assert.match(asked.at(-1).messages.at(-1).content, /Une autre page\./);
    await idle();
    await other.close();
});

test('pages of Chrome: refused with a message, then the question can go without the page', async () => {
    const tab = await context.newPage();
    await tab.goto('chrome://version');
    await tab.bringToFront();
    await panel.click(await T('new_chat'));
    const n = asked.length;
    await panel.type('Bonjour ?');
    await panel.seen(await T('page_blocked'));
    assert.equal(asked.length, n);
    assert.equal(await panel.run('document.querySelector("textarea").value'), 'Bonjour ?');
    await panel.run('document.querySelector(".send").click()');
    await until('sent', () => asked.length === n + 1);
    assert.equal(asked.at(-1).messages.at(-1).content, 'Bonjour ?');
    await idle();
    await tab.close();
});

test('request from the right-click menu, panel closed and opened again: the conversation is still there', async () => {
    await page.bringToFront();
    await cdp.send('Target.closeTarget', { targetId: panel.targetId });
    await until('the panel is closed', async () => !(await cdp.send('Target.getTargets')).targetInfos.some((t) => t.url.endsWith('/panel.html')));
    await clickIcon(`http://localhost:${port}/article`);
    panel = await attach();
    await panel.seen('Bonjour ?');
    // what background.js writes when an entry of the menu is chosen (the menu itself cannot be clicked from a test)
    const n = asked.length;
    await panel.run(`(async () => { const w = await chrome.windows.getCurrent(); const [t] = await chrome.tabs.query({ active: true, windowId: w.id });
        await chrome.storage.session.set({ ['job:' + w.id]: { id: 'x', type: 'summarize', tabId: t.id, selection: '' } }); })()`);
    await until('the request is sent', () => asked.length === n + 1);
    assert.match(asked.at(-1).messages.at(-1).content, /Summarize[\s\S]*La Lune/);
    await idle();
});

test('key refused: sign in again; sign-out removes the key and the conversation', async () => {
    fail = 401;
    await panel.type('Et ?');
    await panel.seen(await T('err_key'));
    await panel.click(await T('sign_out'));
    await panel.seen(await T('signin_title'));
    assert.deepEqual(await panel.run('chrome.storage.local.get("key")'), {});
    assert.deepEqual(await panel.run('chrome.storage.session.get()'), {});
});
