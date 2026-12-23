// The side panel: sign-in, reading the page, conversation.
import * as api from './lib/api.js';
import { MAX_TEXT, firstMessage, readPage, toApi } from './lib/page.js';

const T = (id, arg) => chrome.i18n.getMessage(id, arg);
const $ = (id) => document.getElementById(id);
const LANG = chrome.i18n.getUILanguage();
const { local, session } = chrome.storage;
const windowId = (await chrome.windows.getCurrent()).id;
const JOB = `job:${windowId}`, CONV = `conv:${windowId}`;

const saved = await local.get(['key', 'model']);
let key = saved.key || '';
let models = api.MODELS;
let model = saved.model;
let balance = null;
// kept in memory by Chrome until it closes: the panel can be closed and opened again
let conv = (await session.get(CONV))[CONV] || { messages: [], page: null };
let withPage = true;
let running = null;   // AbortController of the answer being written
let done = null;      // its end
let live = null;      // its place on the screen
let reading = false;
let pending = null;   // request waiting for a sign-in or for the right to read the page
let signing = null;   // { stop, code }

/** el('div.a.b', { onclick }, child, 'text') : text is always set as text, never as HTML. */
function el(sel, props, ...kids) {
    const [tag, ...cls] = sel.split('.');
    const e = document.createElement(tag);
    if (cls.length) e.className = cls.join(' ');
    for (const [k, v] of Object.entries(props || {})) if (k in e) e[k] = v; else e.setAttribute(k, v);
    e.append(...kids.filter((k) => k != null && k !== false));
    return e;
}
const button = (sel, text, onclick, more) => el(`button.${sel}`, { type: 'button', onclick, ...more }, text);
const open = (url) => chrome.tabs.create({ url, windowId });
const buy = () => open(`${api.SITE}/panel/?tab=subscriptions`);
const pretty = (id) => 'CAMRA ' + (id === 'camra-gpt' ? 'GPT' : id.slice(6).replace(/^\w/, (c) => c.toUpperCase()));

// -------------------------------------------------------------------- page
class PageError extends Error {}

async function read({ tabId, selection }) {
    let page;
    try {
        [{ result: page }] = await chrome.scripting.executeScript({ target: { tabId }, func: readPage, args: [MAX_TEXT] });
    } catch (err) {
        // the menu gives the selection even where Chrome lets nobody read the page
        if (selection) return { title: '', url: '', text: '', selection: selection.slice(0, MAX_TEXT) };
        throw new PageError(/permission/i.test(err.message) ? 'need_access' : 'page_blocked');
    }
    page.selection ||= (selection || '').slice(0, MAX_TEXT);   // selection inside a frame
    if (!page.text && !page.selection) throw new PageError('page_empty');
    return page;
}

const activeTab = async () => (await chrome.tabs.query({ active: true, windowId }))[0]?.id;

// -------------------------------------------------------------------- requests
/** @param {{type: 'summarize' | 'explain' | 'question', tabId: number, text?: string, selection?: string}} request */
async function begin(request) {
    if (reading) return;
    pending = null;
    notice();
    if (!key) { pending = request; return render(); }
    reading = true;
    try {
        if (running) { running.abort(); await done; }
        const follows = request.type === 'question' && conv.messages.length > 0;
        if (!follows) {
            const page = request.type === 'question' && !withPage ? null : await read(request);
            conv = { messages: [], page };
        }
        const { type, text } = request;
        conv.messages.push({
            role: 'user',
            content: follows ? text : firstMessage(type, text, conv.page, new Intl.DisplayNames(['en'], { type: 'language' }).of(LANG)),
            display: text || T(type === 'summarize' ? 'summarize_page' : conv.page.selection ? 'explain_selection' : 'explain_page'),
            quote: !text && type === 'explain' ? conv.page.selection.slice(0, 300) : '',
        });
        if (text) { input.value = ''; size(); }
        done = answer();
    } catch (err) {
        if (!(err instanceof PageError)) throw err;
        if (err.message === 'need_access' && !request.clicked) {
            pending = request;
            notice(T('need_access'), button('second', T('allow_all'), async () => {
                if (await chrome.permissions.request({ origins: ['http://*/*', 'https://*/*'] })) begin(request);
            }));
        } else {
            if (request.type === 'question') withPage = false;
            notice(T(err.message === 'need_access' ? 'page_blocked' : err.message) + (request.type === 'question' ? ' ' + T('ask_without') : ''));
        }
    } finally { reading = false; render(); }
}

/** Answers the last message of the conversation. */
async function answer() {
    const stop = running = new AbortController();
    const c = conv;
    const m = { role: 'assistant', content: '' };
    delete c.error;
    const mine = live = el('article.md', null, el('p.dim', null, T('thinking')));
    render();
    log.scrollTop = log.scrollHeight;
    let due = false;
    try {
        await api.chat(key, { model, messages: toApi(c.messages) }, (s) => {
            m.content += s;
            if (due) return;
            due = true;   // drawn at most once per frame, whatever the speed of the answer
            requestAnimationFrame(() => {
                due = false;
                if (running !== stop) return;
                const stick = atBottom();
                markdown(mine, m.content);
                if (stick) log.scrollTop = log.scrollHeight;
            });
        }, stop.signal);
        if (!m.content.trim()) c.error = { text: T('empty_answer') };
    } catch (err) {
        c.error = stop.signal.aborted ? { text: T('stopped') } : { text: message(err), status: err.status || -1 };
    }
    if (m.content.trim()) c.messages.push(m);
    if (running === stop) running = null;
    render();
    if (conv === c) session.set({ [CONV]: c }).catch((err) => console.error('[camra]', err));
    account();
}

function message(err) {
    if (err instanceof api.ApiError) {
        if (err.status === 401 || err.status === 403) return T('err_key');
        if (err.status === 429) return `${T('err_limit')} (${err.message})`;
        if (err.status >= 500) return `${T('err_down')} (${err.message})`;
        return err.message;
    }
    return err instanceof TypeError ? T('err_net') : err.message;   // fetch() raises a TypeError without a connection
}

const ask = async (type, text) => begin({ type, text, tabId: await activeTab() });

function clear() {
    running?.abort();
    conv = { messages: [], page: null };
    withPage = true;
    pending = null;
    session.remove(CONV);
    notice();
    render();
    input.focus();
}

// -------------------------------------------------------------------- account
/** Models and balance. */
async function account() {
    if (!key) return;
    const [m, b] = await Promise.allSettled([api.models(key), api.balance(key)]);
    if (m.status === 'fulfilled') models = m.value;
    if (b.status === 'fulfilled') balance = b.value;
    bar();
}

// the panels of the other windows follow
chrome.storage.onChanged.addListener((changes, area) => {
    if (area === 'local' && changes.key) {
        key = changes.key.newValue || '';
        balance = null;
        if (!key) return clear();
        render();
        account();
        if (pending) begin(pending);
    }
    if (area === 'session' && changes[JOB]?.newValue) job(changes[JOB].newValue);
});

async function signIn() {
    const mine = signing = { stop: new AbortController(), code: '' };
    render();
    let problem = '';
    try {
        const r = await api.link({
            version: chrome.runtime.getManifest().version, device: `Chrome · ${navigator.userAgentData?.platform || ''}`.slice(0, 64), signal: mine.stop.signal,
            onCode: (code, url) => { mine.code = code; render(); open(url); },
        });
        if (r.status === 'approved' && r.api_key) await local.set({ key: r.api_key });
        else problem = T(r.status === 'denied' ? 'link_denied' : 'link_expired');
    } catch (err) {
        if (!mine.stop.signal.aborted) problem = message(err);
    }
    if (signing === mine) signing = null;
    if (problem) notice(problem);
    render();
}

async function saveKey(value) {
    const k = value.trim();
    if (!k) return;
    try { await api.models(k); }
    catch (err) { return notice(err.status === 401 || err.status === 403 ? T('key_bad') : message(err)); }
    notice();
    signing?.stop.abort();
    await local.set({ key: k });
}

// -------------------------------------------------------------------- screen
const log = $('log');
const atBottom = () => log.scrollHeight - log.scrollTop - log.clientHeight < 40;

function notice(...kids) { $('notice').replaceChildren(...(kids[0] ? [el('div.card', null, ...kids)] : [])); }

const copyButton = (text) => {
    const b = button('link', T('copy'), async () => { await navigator.clipboard.writeText(text()); b.textContent = T('copied'); setTimeout(() => { b.textContent = T('copy'); }, 1200); });
    return b;
};

function markdown(node, text) {
    node.innerHTML = MD.render(text);   // escapes everything first
    for (const head of node.querySelectorAll('.cb-head')) head.querySelector('button').replaceWith(copyButton(() => head.parentNode.querySelector('code').textContent));
    return node;
}

function welcome() {
    const icon = el('img', { src: 'icons/128.png', alt: '', width: 48, height: 48 });
    if (key) {
        return el('div.welcome', null, icon, el('h1', null, T('hello')), el('p', null, T('privacy')),
            el('div.row', null, button('primary', T('summarize'), () => ask('summarize')), button('primary', T('explain'), () => ask('explain'))));
    }
    if (signing) {
        return el('div.welcome', null, icon, el('h1', null, T('signin')), el('p', null, signing.code ? T('signin_wait') : '…'), signing.code && el('p.code', null, signing.code),
            button('second', T('cancel'), () => { signing.stop.abort(); }));
    }
    const field = el('input', { type: 'password', autocomplete: 'off', placeholder: T('paste_key'), ariaLabel: T('paste_key') });
    return el('div.welcome', null, icon, el('h1', null, T('signin_title')), el('p', null, T('signin_text')), button('primary', T('signin'), signIn),
        el('form.row', { onsubmit: (e) => { e.preventDefault(); saveKey(field.value); } }, field, el('button.second', { type: 'submit' }, 'OK')),
        el('p', null, T('privacy')));
}

function render() {
    const { messages, page, error } = conv;
    $('top').replaceChildren(...(key ? [
        messages.length > 0 && page && el('span.about', { title: page.url }, page.title || page.url), el('span.grow'),
        messages.length > 0 && button('link', T('new_chat'), clear), button('link', T('sign_out'), () => local.remove('key')),
    ].filter(Boolean) : []));
    composer.hidden = !key;
    const top = log.scrollTop, stick = atBottom();
    if (!key || !messages.length) log.replaceChildren(welcome());
    else {
        log.replaceChildren(...messages.map((m) => (m.role === 'user'
            ? el('article.mine', null, m.display, m.quote && el('blockquote', null, m.quote))
            : el('article', null, markdown(el('div.md'), m.content), copyButton(() => m.content)))));
        if (page?.cut) log.children[0].after(el('p.dim', null, T('page_cut')));
        if (error) {
            log.append(el(error.status ? 'div.card.error' : 'div.dim', null, error.text, ' ',
                messages.at(-1).role === 'user' && button('link', T('retry'), () => { if (!running) done = answer(); }),
                error.status === 429 && button('link', T('buy'), buy),
                (error.status === 401 || error.status === 403) && button('link', T('signin'), () => local.remove('key'))));
        }
        if (running) log.append(live);
        log.scrollTop = stick ? log.scrollHeight : top;   // who scrolled up to read stays there
    }
    bar();
}

// composer, built once: rebuilding it would lose what is typed
const composer = $('composer');
const input = el('textarea', { rows: 1, placeholder: T('placeholder'), ariaLabel: T('placeholder') });
const send = button('primary.send', '', () => submit());
const select = el('select', { title: T('model'), ariaLabel: T('model'), onchange: () => { model = select.value; local.set({ model }); } });
const pageBox = el('input', { type: 'checkbox', onchange: () => { withPage = pageBox.checked; } });
const pageLabel = el('label', null, pageBox, T('with_page'));
const tokens = button('link', '', buy, { title: T('buy') });
composer.append(el('div.box', null, input, el('div.row', null, pageLabel, select, el('span.grow'), send)), tokens);

const size = () => { input.style.height = 'auto'; input.style.height = Math.min(input.scrollHeight, 200) + 'px'; };
function submit() {
    if (running) return running.abort();
    const text = input.value.trim();
    if (text) ask('question', text);
}
input.addEventListener('input', size);
input.addEventListener('keydown', (e) => {
    if (e.key === 'Enter' && !e.shiftKey && !e.isComposing) { e.preventDefault(); if (!running) submit(); }
    if (e.key === 'Escape') running?.abort();
});

function bar() {
    if (!models.includes(model)) model = models[0];
    select.replaceChildren(...models.map((id) => el('option', { value: id }, pretty(id))));
    select.value = model;
    select.disabled = !!running;
    pageLabel.hidden = conv.messages.length > 0;   // the page is read once, at the start of the conversation
    pageBox.checked = withPage;
    send.textContent = running ? '■' : '↑';
    send.title = send.ariaLabel = T(running ? 'stop' : 'send');
    tokens.hidden = balance === null;
    if (balance !== null) tokens.textContent = T('balance', balance.toLocaleString(LANG));
}

// -------------------------------------------------------------------- start
let lastJob = '';
/** What the icon, the shortcut or the menu asked (background.js). */
function job(j) {
    if (!j || j.id === lastJob) return;
    lastJob = j.id;
    session.remove(JOB);
    if (j.type !== 'open') return begin(j);
    // the click on the icon gives the right to read this tab
    if (pending?.tabId === j.tabId) begin({ ...pending, clicked: true });
    else notice();
}

document.documentElement.lang = LANG;
render();
if (key) input.focus();
account();
job((await session.get(JOB))[JOB]);
