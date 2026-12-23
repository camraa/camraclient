/* CAMRA — artifacts: a page, mini-app or drawing written by the model, shown and usable next to the chat.
   In the text of an answer, an artifact is a fenced block (the same in CAMRA Web and in the desktop app, so it follows the
   conversation from one to the other, and an older version simply shows its code):
       ```artifact type=html id=timer title="Timer"
       <!doctype html>…
       ```
   type docx, pdf, pptx or xlsx: a file to download, written as text (Markdown, CSV) and made by files.js, never run.
   Same id again later in the conversation = a new version of the same artifact.
   The code is only ever run in artifact.html, inside a sandboxed frame with no access to this page and no network.
   Its localStorage and its questions to the AI (camra.ask) go through this file, by messages: see « what an artifact may ask » below.
   The same file is in camra-web (src/assets/) and camraclient (src/wwwroot/): change both. */
(() => {
    'use strict';
    const FILES = ['docx', 'pdf', 'pptx', 'xlsx'];
    const TYPES = ['html', 'svg', ...FILES];
    const READY_TIMEOUT = 8000;

    // "text ```artifact …``` text" → [{ text }, { art: { type, id, title, code, open } }, { text }]
    function parse(src) {
        const lines = String(src ?? '').replace(/\r\n?/g, '\n').split('\n');
        const out = [];
        let text = [];
        const flush = () => { if (text.some((l) => l.trim())) out.push({ text: text.join('\n') }); text = []; };
        for (let i = 0; i < lines.length; i++) {
            const m = /^\s*(`{3,}|~{3,})\s*(.*)$/.exec(lines[i]);
            if (!m) { text.push(lines[i]); continue; }
            const closes = (l, mark = m[1]) => { const x = l.trim(); return x.length >= mark.length && x === mark[0].repeat(x.length); };
            const info = /^artifact(?:\s+(.*))?$/i.exec(m[2].trim());
            const a = {};
            if (info) for (const x of (info[1] || '').matchAll(/([a-z]+)\s*=\s*(?:"([^"]*)"|'([^']*)'|(\S+))/gi)) a[x[1].toLowerCase()] = x[2] ?? x[3] ?? x[4];
            const type = (a.type || 'html').toLowerCase();
            let end = i + 1;
            while (end < lines.length && !closes(lines[end])) {
                // the text of a file has blocks of its own (```chart, ```js): their end is not the end of the artifact
                const inner = info && FILES.includes(type) && /^\s*(`{3,}|~{3,})\s*[\w{]/.exec(lines[end]);
                if (inner) do end++; while (end < lines.length && !closes(lines[end], inner[1]));
                end++;
            }
            if (!info || !TYPES.includes(type)) {            // an ordinary block of code stays in the text, whatever it contains
                text.push(...lines.slice(i, end + 1));
            } else {
                flush();
                const title = (a.title || a.id || 'Artifact').trim().slice(0, 120);
                out.push({ art: { type, id: (a.id || title).toLowerCase().slice(0, 80), title, code: lines.slice(i + 1, Math.min(end, lines.length)).join('\n'), open: end >= lines.length } });
            }
            i = end;
        }
        flush();
        return out;
    }
    const has = (src) => /^\s*(?:`{3,}|~{3,})\s*artifact\b/im.test(String(src ?? ''));

    function el(tag, cls, text) {
        const e = document.createElement(tag);
        if (cls) e.className = cls;
        if (text != null) e.textContent = text;
        return e;
    }
    const NS = 'http://www.w3.org/2000/svg';
    const ICONS = {
        html: 'M4 5h16v14H4zM4 9h16M10 12l-2 2 2 2M14 12l2 2-2 2', svg: 'M4 19h16L14 8l-4 6-2-2zM7 7h.01',
        erase: 'M4 20h16M8 16l-3-3 9-9 6 6-9 9H8zM9 9l6 6',
        docx: 'M6 3h8l4 4v14H6zM14 3v4h4M9 12h6M9 15h6M9 18h3', pdf: 'M6 3h8l4 4v14H6zM14 3v4h4M9 17l3-5 3 5M10 15.5h4', pptx: 'M3 5h18v11H3zM12 16v3M8 20h8M8 12v-1M12 12V8M16 12v-3', xlsx: 'M4 4h16v16H4zM4 9h16M4 14.5h16M10 4v16',
        reload: 'M19 12a7 7 0 1 1-2-5M19 4v4h-4', copy: 'M9 9h10v11H9zM5 15V4h10', save: 'M12 4v11M7 11l5 5 5-5M5 20h14', full: 'M4 9V4h5M20 9V4h-5M4 15v5h5M20 15v5h-5', close: 'M6 6l12 12M18 6 6 18',
        edit: 'M4 20h4L19 9l-4-4L4 16zM13 7l4 4', share: 'M12 15V3M7 8l5-5 5 5M5 13v6a2 2 0 0 0 2 2h10a2 2 0 0 0 2-2v-6',
    };
    function icon(name) {
        const s = document.createElementNS(NS, 'svg');
        s.setAttribute('viewBox', '0 0 24 24');
        s.setAttribute('aria-hidden', 'true');
        s.appendChild(document.createElementNS(NS, 'path')).setAttribute('d', ICONS[name]);
        return s;
    }

    // { host, src, t, copy, save, texts, onToggle, onFix, onShare, fixed }; without onFix or onShare: no such button; fixed: no close button
    // load(art) → { key: text } and store(art, data): the localStorage of an artifact; confirm(text) → true or false, before erasing it
    // onSave(art) → promise: keeps a version changed by hand (artifact-edit.js); without it, nothing can be edited
    // canEdit() → false: not in the conversation shown now
    // ask({ system, messages }, onText, signal) → { text, cost }; ready() → null, or { text, label, href } when this person cannot ask
    let O = null;
    let cur = null;       // the artifact shown in the panel
    let edit = null;       // the editor open in the panel: { el, code, dirty, focus }
    let tab = 'view', frame = null, timer = 0, opener = null, ui = null;
    const auto = new Set();   // already opened by themselves

    const same = (a, b) => a.id === b.id && a.type === b.type && a.code === b.code;
    // a version changed by hand is kept in the conversation as a message of the person: this line, then the whole block
    const MANUAL = '[Modifié à la main]';
    const isManual = (text) => String(text ?? '').startsWith(MANUAL + '\n') && has(text);
    // every version of an artifact in the open conversation, oldest first
    function versions(art) {
        const list = [];
        for (const text of O.texts()) {
            if (!has(text)) continue;
            for (const p of parse(text)) if (p.art && p.art.id === art.id && !(list.length && same(list[list.length - 1], p.art))) list.push(p.art);
        }
        if (!list.some((x) => same(x, art))) list.push(art);
        return list;
    }

    // The card shown in the message in place of the code. `writing`: the answer is still arriving.
    function card(art, writing) {
        const busy = writing && art.open;
        const b = el('button', 'art-card' + (busy ? ' art-busy' : ''));
        b.type = 'button';
        b.disabled = busy;
        const main = el('span', 'art-card-main');
        const n = busy ? 0 : versions(art).findIndex((x) => same(x, art)) + 1;
        const sub = busy ? O.t('writing', { n: Math.max(1, Math.round(art.code.length / 1024)) })
            : [O.t(art.type), n > 1 ? 'v' + n : '', art.open ? O.t('cut') : ''].filter(Boolean).join(' · ');
        main.append(el('strong', '', art.title), el('span', 'art-card-sub', sub));
        if (art.manual) main.lastChild.textContent += ' · ' + O.t('manual');
        b.append(icon(art.type), main);
        if (!busy) b.append(el('span', 'art-card-go', O.t('open')));
        b.addEventListener('click', () => { opener = b; open(art); });
        return b;
    }

    function button(name, label, run) {
        const b = el('button', 'art-btn art-do-' + name);
        b.type = 'button';
        b.title = label;
        b.setAttribute('aria-label', label);
        b.append(icon(name));
        b.addEventListener('click', run);
        return b;
    }
    function build() {
        const u = { title: el('strong', 'art-title'), pick: el('select', 'art-pick'), view: el('button', 'art-tab', O.t('preview')), code: el('button', 'art-tab', O.t('code')), body: el('div', 'art-body'), err: el('div', 'art-err'), errText: el('span'), fix: el('button', 'art-fix', O.t('fix')) };
        u.pick.setAttribute('aria-label', O.t('version'));
        u.pick.addEventListener('change', () => { const v = versions(cur)[Number(u.pick.value)]; if (v && !edit) open(v); });
        for (const [b, name] of [[u.view, 'view'], [u.code, 'code']]) { b.type = 'button'; b.addEventListener('click', () => { tab = name; draw(); }); }
        u.reload = button('reload', O.t('reload'), () => draw());
        u.full = button('full', O.t('full'), () => { (document.fullscreenElement ? document.exitFullscreen() : u.body.requestFullscreen()).catch(() => {}); });
        u.full.hidden = !document.fullscreenEnabled;
        u.fix.hidden = !O.onFix;
        u.ai = el('div', 'art-ai');
        u.ai.setAttribute('role', 'status');
        u.ai.hidden = true;
        u.erase = button('erase', O.t('erase'), erase);
        u.erase.hidden = true;
        u.edit = el('button', 'art-fix', O.t('edit'));
        u.edit.type = 'button';
        u.edit.prepend(icon('edit'));
        u.edit.addEventListener('click', startEdit);
        u.edit.hidden = true;
        u.close = button('close', O.t('close'), async () => { if (await canLeave()) close(); });
        u.close.hidden = !!O.fixed;
        const head = el('div', 'art-head'), bar = el('div', 'art-bar'), tabs = el('div', 'art-tabs');
        tabs.append(u.view, u.code);
        head.append(u.title, u.pick, u.close);
        u.bar = bar;
        bar.append(tabs, u.edit, u.erase, u.reload, button('copy', O.t('copy'), () => O.copy(cur.code)),
            button('save', O.t('save'), () => (FILES.includes(cur.type) ? self.CAMRA_DOCS.download(cur) : O.save((cur.id.replace(/[^\w-]+/g, '-').replace(/^-+|-+$/g, '') || 'artifact') + '.' + cur.type, cur.code, cur.type))), u.full);
        if (O.onShare) u.full.before(button('share', O.t('share'), () => O.onShare(cur)));
        u.err.setAttribute('role', 'status');
        u.fix.type = 'button';
        u.fix.addEventListener('click', () => O.onFix(cur, u.errText.textContent));
        u.err.append(u.errText, u.fix);
        O.host.replaceChildren(head, bar, u.err, u.ai, u.body);
        return u;
    }

    // what is written in the frame: a drawing gets a page around it
    const page = (art) => (art.type === 'svg'
        ? '<!doctype html><meta charset="utf-8"><style>html,body{height:100%;margin:0}body{display:grid;place-items:center;background:#fff}svg{max-width:100%;max-height:100vh;height:auto}</style>' + art.code
        : art.code);
    function run(art) {
        clearTimeout(timer);
        const f = el('iframe', 'art-frame');
        f.setAttribute('sandbox', 'allow-scripts allow-forms');
        f.setAttribute('referrerpolicy', 'no-referrer');
        f.name = 'camra-artifact';
        f.title = art.title;
        f.src = O.src;
        frame = f;
        f._html = page(art);
        f._art = art;
        f._kept = O.load ? O.load(art).catch(() => null) : Promise.resolve({});
        startAi(f);
        ui.body.replaceChildren(f);
        timer = setTimeout(() => { if (frame === f) ui.body.replaceChildren(el('p', 'art-note', O.t('failed'))); }, READY_TIMEOUT);
    }
    // Messages from the frame come from the model's code: only these are understood, and an error is shown as text.
    addEventListener('message', (e) => {
        if (!frame || e.source !== frame.contentWindow || !e.data) return;
        if (e.data.camraArtifact === 'ready') {                          // also after location.reload() in the artifact
            clearTimeout(timer);
            const f = frame;
            f._kept.then((data) => {                                     // null: not read, so nothing is written over it
                if (frame !== f) return;
                f._data ||= data || {};
                f._keep = data != null;
                ui.erase.hidden = !Object.keys(f._data).length;
                f.contentWindow.postMessage({ camraArtifact: f._html, data: f._data }, '*');   // its origin is opaque: no other target is possible
            });
        } else if (e.data.camraArtifact === 'store') keep(frame, e.data.data);
        else if (e.data.camraArtifact === 'ask') asked(frame, e.data);
        else if (e.data.camraArtifact === 'error' && ui.err.hidden && typeof e.data.message === 'string') {
            ui.errText.textContent = O.t('error', { msg: e.data.message.slice(0, 300) });
            ui.err.hidden = false;
        }
    });

    // ------------------------------------------------------------------ what an artifact may ask
    // 1. Its localStorage, kept for the next opening, whatever the version.
    const MAX_DATA = 200_000;           // characters, as in artifact.html and on the server
    let saving = null;                  // { art, data, timer }: written a moment after the last change
    function keep(f, data) {
        if (!f._keep) { if (f._data) notice(O.t('dataOff')); return; }
        if (!data || typeof data !== 'object') return;
        const list = Object.entries(data).filter(([, v]) => typeof v === 'string');
        if (list.reduce((n, [k, v]) => n + k.length + v.length, 0) > MAX_DATA) return;
        f._data = Object.fromEntries(list);
        ui.erase.hidden = !list.length;
        if (!O.store) return;
        if (saving && saving.art.id !== f._art.id) flush();
        clearTimeout(saving?.timer);
        saving = { art: f._art, data: f._data, timer: setTimeout(flush, 800) };
    }
    function flush() {
        const s = saving;
        saving = null;
        if (!s) return;
        clearTimeout(s.timer);
        O.store(s.art, s.data).catch(() => { if (cur && cur.id === s.art.id) notice(O.t('dataFailed')); });
    }
    addEventListener('pagehide', flush);
    document.addEventListener('visibilitychange', () => { if (document.hidden) flush(); });
    async function erase() {
        const art = cur, f = frame;
        if (!f || !(await O.confirm(O.t('eraseAsk'))) || frame !== f) return;
        clearTimeout(saving?.timer);
        saving = null;
        f._keep = false;                                                 // what this frame still sends comes too late
        f._data = null;
        try { if (O.store) await O.store(art, {}); } catch { return notice(O.t('dataFailed')); }
        if (cur === art) draw();
    }

    // 2. The AI. Every answer is paid by the person, so nothing is sent before they accept, for this exact code and for a number of
    //    questions: a new version, or a loop, asks again.
    const ROUND = 20, TOGETHER = 2, MAX_WAITING = 20, MAX_ASK = 60_000;
    const allowed = new Map();          // code accepted → questions left
    let ai = null;                      // { f, queue, running, count, cost, refused, checking }
    function startAi(f) {
        stopAi();
        ai = f && { f, queue: [], running: new Set(), count: 0, cost: 0, refused: false, checking: false };
        ui.ai.hidden = true;
    }
    function stopAi() { for (const c of ai?.running || []) c.abort(); ai = null; }
    const reply = (a, id, what) => a.f.contentWindow?.postMessage({ camraReply: { id, ...what } }, '*');
    const refuse = (a, key) => { for (const q of a.queue.splice(0)) reply(a, q.id, { error: O.t(key) }); };
    const notice = (text, ...buttons) => { ui.ai.replaceChildren(el('span', '', text), ...buttons); ui.ai.hidden = false; };
    function action(label, run, main) {
        const b = el('button', 'art-fix' + (main ? ' art-yes' : ''), label);
        b.type = 'button';
        b.addEventListener('click', run);
        return b;
    }
    function asked(f, d) {
        const a = ai, id = d.id;
        if (!a || a.f !== f || typeof id !== 'number') return;
        const messages = Array.isArray(d.messages) ? d.messages.slice(0, 41).map((m) => ({ role: m?.role, content: m?.content })) : [], system = typeof d.system === 'string' ? d.system : '';
        const ok = messages.length && messages.length <= 40 && messages.every((m) => ['user', 'assistant'].includes(m.role) && typeof m.content === 'string' && m.content.trim())
            && messages[messages.length - 1].role === 'user' && messages.reduce((n, m) => n + m.content.length, system.length) <= MAX_ASK;
        if (!O.ask || !ok || a.queue.length >= MAX_WAITING) return reply(a, id, { error: O.t('aiBad') });
        if (a.refused) return reply(a, id, { error: O.t('aiRefused') });
        a.queue.push({ id, system, messages });
        next(a);
    }
    function next(a) {
        const code = a.f._art.code;
        while (a.queue.length && a.running.size < TOGETHER && allowed.get(code) > 0) {
            allowed.set(code, allowed.get(code) - 1);
            answer(a, a.queue.shift());
        }
        if (a.queue.length && !(allowed.get(code) > 0)) askConsent(a);
    }
    async function askConsent(a) {
        if (a.checking) return;
        a.checking = true;
        const no = O.ready ? await O.ready().catch(() => ({ text: O.t('aiFailed') })) : null;
        if (ai !== a) return;
        if (no) {
            a.checking = false;
            refuse(a, 'aiRefused');
            const link = no.href && el('a', 'art-fix art-yes', no.label);
            if (link) link.href = no.href;
            return notice(no.text, ...(link ? [link] : []));
        }
        const done = (yes) => {
            a.checking = false;
            ui.ai.hidden = true;
            if (yes) { allowed.set(a.f._art.code, ROUND); status(a); next(a); } else { a.refused = true; refuse(a, 'aiRefused'); }
        };
        notice(O.t('aiAsk', { n: ROUND }), action(O.t('aiNo'), () => done(false)), action(O.t('aiYes'), () => done(true), true));
    }
    function status(a) {
        if (ai !== a || a.checking) return;
        const stop = a.running.size ? [action(O.t('aiStop'), () => { refuse(a, 'aiRefused'); for (const c of a.running) c.abort(); })] : [];
        notice(a.running.size ? O.t('aiBusy') : O.t('aiUsed', { n: a.count, cost: O.number(a.cost) }), ...stop);
    }
    async function answer(a, q) {
        const ctrl = new AbortController();
        a.running.add(ctrl);
        status(a);
        try {
            const r = await O.ask({ system: q.system, messages: q.messages }, (part) => reply(a, q.id, { part }), ctrl.signal);
            a.count++;
            a.cost += r.cost || 0;
            reply(a, q.id, { text: r.text });
        } catch (e) { reply(a, q.id, { error: ctrl.signal.aborted ? O.t('aiRefused') : e.message || O.t('aiFailed') }); }
        a.running.delete(ctrl);
        if (ai === a) { status(a); next(a); }
    }

    // ------------------------------------------------------------------ changes made by hand
    const canLeave = async () => !edit || !edit.dirty() || O.confirm(O.t('editLose'));
    function startEdit() {
        const art = cur;
        tab = 'view';
        draw();                                                          // stops what was running
        edit = self.CAMRA_EDIT.start(art, { t: O.t, confirm: O.confirm });
        const save = action(O.t('editSave'), async () => {
            const e = edit, code = e.code();
            if (code === art.code) return stopEdit(art);
            save.disabled = no.disabled = true;
            const next = { type: art.type, id: art.id, title: art.title, code };
            try { await O.onSave(next); } catch (x) { save.disabled = no.disabled = false; ui.errText.textContent = x.message || O.t('editFailed'); ui.fix.hidden = true; ui.err.hidden = false; return; }
            if (edit === e) stopEdit(next);
        }, true);
        const no = action(O.t('editCancel'), async () => { if (await canLeave()) stopEdit(art); });
        ui.bar.hidden = ui.pick.hidden = true;
        ui.err.hidden = true;
        ui.body.replaceChildren(edit.el);
        ui.body.after(ui.foot = el('div', 'ed-foot'));
        ui.foot.append(no, save);
        edit.focus();
    }
    function stopEdit(art) { edit = null; tab = 'view'; open(art); }
    addEventListener('beforeunload', (e) => { if (edit?.dirty()) e.preventDefault(); });

    function draw() {
        ui.title.textContent = cur.title;
        const list = versions(cur);
        ui.pick.hidden = list.length < 2;
        ui.pick.replaceChildren(...list.map((v, i) => { const o = el('option', '', 'v' + (i + 1)); o.value = String(i); return o; }));
        ui.pick.value = String(list.findIndex((x) => same(x, cur)));
        ui.view.setAttribute('aria-pressed', String(tab === 'view'));
        ui.code.setAttribute('aria-pressed', String(tab === 'code'));
        ui.reload.hidden = tab !== 'view' || FILES.includes(cur.type);
        ui.edit.hidden = !O.onSave || O.canEdit?.() === false || cur.open || !self.CAMRA_EDIT?.can(cur.type);
        ui.err.hidden = true;
        ui.erase.hidden = true;
        flush();
        startAi(frame = null);
        clearTimeout(timer);
        if (tab === 'view' && FILES.includes(cur.type)) return ui.body.replaceChildren(self.CAMRA_DOCS.preview(cur));   // drawn from its text: no frame, nothing is run
        if (tab === 'view') return run(cur);
        const pre = el('pre', 'art-code');
        pre.tabIndex = 0;
        pre.append(el('code', '', cur.code));
        ui.body.replaceChildren(pre);
    }
    function open(art) {
        if (edit?.dirty()) { canLeave().then((yes) => { if (yes) { edit = null; open(art); } }); return; }
        if (!cur || cur.id !== art.id) tab = 'view';
        edit = null;
        cur = art;
        ui = build();
        O.host.hidden = false;
        O.onToggle?.(true);
        draw();
    }
    function close() {
        if (!cur) return;
        flush();
        stopAi();
        edit = null;
        cur = null; frame = null;
        clearTimeout(timer);
        O.host.hidden = true;
        O.host.replaceChildren();
        O.onToggle?.(false);
        if (opener?.isConnected) opener.focus();
        opener = null;
    }

    self.CAMRA_ARTIFACTS = {
        parse, has, isManual, card, open, close, canLeave,
        // the artifact of a message kept by hand, for its card
        manual: (text) => { const art = parse(text).find((p) => p.art)?.art; return art && { ...art, manual: true }; },
        attach(options) { O = options; },
        current: () => cur,
        editing: () => !!edit,
        // An answer has just been written: show its last complete artifact, once.
        finished(text) {
            const art = parse(text).filter((p) => p.art && !p.art.open).pop()?.art;
            const key = art && art.id + '\n' + art.code;
            if (!art || auto.has(key) || edit) return;                  // not over what is being written by hand
            auto.add(key);
            open(art);
        },
    };
})();
