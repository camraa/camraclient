'use strict';
// Page of the chat. It keeps no state of its own: extension side is lib/chat.js.
(() => {
    const vscode = acquireVsCodeApi();
    const $ = (id) => document.getElementById(id);
    const log = $('log'), ask = $('ask'), composer = $('composer');
    let S = null;              // last state
    let empty = true;
    let live = null;           // { el, body, text, thought } answer being written
    const tools = new Map();   // call id -> row
    const questions = new Map();

    /** el('div.a.b', { onclick }, child, 'text') : text is always set as text, never as HTML. */
    function el(sel, props, ...kids) {
        const [tag, ...cls] = sel.split('.');
        const e = document.createElement(tag);
        if (cls.length) e.className = cls.join(' ');
        for (const [k, v] of Object.entries(props || {})) if (k in e) e[k] = v; else e.setAttribute(k, v);
        e.append(...kids.filter((k) => k != null && k !== false));
        return e;
    }
    const post = (type, more) => vscode.postMessage({ type, ...more });
    const pretty = (id) => 'CAMRA ' + (id === 'camra-gpt' ? 'GPT' : id.slice(6).replace(/^\w/, (c) => c.toUpperCase()));

    // ---------------------------------------------------------------- log
    let stick = true;
    log.addEventListener('scroll', () => { stick = log.scrollHeight - log.scrollTop - log.clientHeight < 40; });
    const follow = () => { if (stick) log.scrollTop = log.scrollHeight; };

    function markdown(node, text) {
        node.innerHTML = MD.render(text);   // escapes everything first
        for (const b of node.querySelectorAll('.cb-head')) {
            const code = () => b.parentNode.querySelector('code').textContent;
            b.querySelector('button').remove();
            const copy = el('button', { type: 'button', onclick: () => { post('copy', { text: code() }); copy.textContent = S.strings.copied; setTimeout(() => { copy.textContent = S.strings.copy; }, 1200); } }, S.strings.copy);
            b.append(copy, el('button', { type: 'button', onclick: () => post('insert', { text: code() }) }, S.strings.insert));
        }
    }

    function answer(m) {
        const e = el('article.answer');
        if (m.text) { const b = el('div.md'); markdown(b, m.text); e.append(b); }
        for (const c of m.calls || []) {
            const out = el('pre');
            const row = el('details.tool', null, el('summary', { title: c.summary }, el('i'), el('b', null, S.strings[c.name] || c.name), el('span', null, c.summary)), out);
            tools.set(c.id, { row, out });
            e.append(row);
        }
        if (m.error) {
            e.append(el(m.status ? 'div.error' : 'div.note', { role: m.status ? 'alert' : 'note' }, m.error,
                m.status === 429 && el('button.link', { type: 'button', onclick: () => post('buy') }, S.strings.buy),
                (m.status === 401 || m.status === 403) && el('button.link', { type: 'button', onclick: () => post('signIn') }, S.strings.signIn)));
        }
        return e;
    }

    function add(m) {
        if (empty) { log.replaceChildren(); empty = false; }
        if (m.role === 'user') {
            stick = true;
            log.append(el('article.mine', { ariaLabel: S.strings.you }, el('div', null, m.text), m.files.length > 0 && el('div.chips', null, ...m.files.map((f) => el('span.chip', { title: f }, f)))));
        } else if (m.role === 'tool') {
            const x = tools.get(m.id);
            if (x) { x.row.classList.remove('busy'); x.row.classList.add(m.bad ? 'bad' : 'ok'); x.out.textContent = m.text; }
        } else {
            const e = answer(m);
            if (live) { live.el.replaceWith(e); live = null; } else log.append(e);
        }
        follow();
    }

    function writing() {
        if (!live) {
            const body = el('div.md'), thought = el('pre');
            const box = el('details.thought', { hidden: true }, el('summary', null, S.strings.thinking), thought);
            live = { el: el('article.answer', null, box, body), body, box, thought, text: '', due: false };
            if (empty) { log.replaceChildren(); empty = false; }
            log.append(live.el);
        }
        return live;
    }
    function draw(l) {   // at most once per frame, whatever the speed of the answer
        if (l.due) return;
        l.due = true;
        requestAnimationFrame(() => { l.due = false; if (live === l) { markdown(l.body, l.text); follow(); } });
    }

    function welcome() {
        const s = S.strings;
        const icon = el('img', { src: document.body.dataset.icon, alt: '', width: 48, height: 48 });
        log.replaceChildren(S.signedIn
            ? el('div.welcome', null, icon, el('h1', null, s.hello), el('p', null, s.hint))
            : el('div.welcome', null, icon, el('h1', null, s.signInTitle), el('p', null, s.signInText),
                el('button.primary', { type: 'button', onclick: () => post('signIn') }, s.signIn), el('button.link', { type: 'button', onclick: () => post('enterKey') }, s.pasteKey)));
    }

    // ---------------------------------------------------------------- composer (built once: rebuilding it would lose what is typed)
    const input = el('textarea', { rows: 1, id: 'input' });
    const chips = el('div.chips'), send = el('button.primary.send', { type: 'button' });
    const attach = el('button.ghost', { type: 'button', onclick: () => post('attach') }, '+');
    const model = el('select', { onchange: () => post('model', { value: model.value }) });
    const mode = el('select', { onchange: () => post('mode', { value: mode.value }) });
    const balance = el('button.link.balance', { type: 'button', onclick: () => post('buy') });
    composer.append(el('div.box', null, chips, input, el('div.bar', null, attach, mode, model, el('span.grow'), send)), balance);

    const size = () => { input.style.height = 'auto'; input.style.height = Math.min(input.scrollHeight, 220) + 'px'; };
    function submit() {
        if (S.running) return post('stop');
        if (!input.value.trim()) return;
        post('send', { text: input.value });
        input.value = '';
        vscode.setState({ draft: '' });
        size();
    }
    send.onclick = submit;
    input.addEventListener('input', () => { size(); vscode.setState({ draft: input.value }); });
    input.addEventListener('keydown', (e) => {
        if (e.key === 'Enter' && !e.shiftKey && !e.isComposing) { e.preventDefault(); if (!S.running) submit(); }
        if (e.key === 'Escape' && S.running) post('stop');
    });

    function options(select, list, value) {
        select.replaceChildren(...list.map(([v, label]) => el('option', { value: v }, label)));
        select.value = value;
    }

    function state(m) {
        S = m;
        const s = S.strings;
        document.body.classList.toggle('out', !S.signedIn);
        document.body.classList.toggle('running', S.running);
        input.placeholder = s.placeholder; input.ariaLabel = s.placeholder;
        attach.title = s.add; attach.ariaLabel = s.add;
        send.textContent = S.running ? '■' : '↑'; send.title = S.running ? s.stop : s.send; send.ariaLabel = send.title;
        options(model, S.models.map((id) => [id, pretty(id)]), S.model);
        options(mode, [['agent', s.agent], ['chat', s.chat]], S.agent ? 'agent' : 'chat');
        mode.hidden = !S.canAgent; mode.title = s.agentTip; mode.ariaLabel = s.mode; model.title = s.model; model.ariaLabel = s.model;
        model.disabled = mode.disabled = S.running;
        chips.replaceChildren(...S.files.map((f, index) => el('span.chip', { title: f }, f, el('button', { type: 'button', title: s.remove, ariaLabel: `${s.remove} ${f}`, onclick: () => post('detach', { index }) }, '×'))));
        balance.hidden = S.balance === null;
        balance.title = s.buy;
        if (S.balance !== null) balance.textContent = s.balance.replace('{0}', S.balance.toLocaleString(S.locale));
        size();   // hidden until the sign-in, the box had no height
        if (empty) welcome();
        if (!S.running) for (const x of tools.values()) x.row.classList.remove('busy');
    }

    // ---------------------------------------------------------------- questions
    function question(q) {
        const s = S.strings;
        const reply = (decision) => () => post('approve', { id: q.id, decision });
        const edit = q.kind === 'edit';
        const card = el('div.question', { role: 'group' },
            el('strong', null, edit ? (q.create ? s.askCreate : s.askEdit) : s.askCommand), el('pre', { tabIndex: 0 }, q.text),
            el('div.bar', null,
                el('button.primary', { type: 'button', onclick: reply('allow') }, s.allow),
                edit && !q.sensitive && el('button.second', { type: 'button', title: s.alwaysTip, onclick: reply('always') }, s.always),
                el('button.second', { type: 'button', onclick: reply('refuse') }, s.refuse),
                edit && el('button.link', { type: 'button', onclick: () => post('diff', { id: q.id }) }, s.seeDiff)));
        questions.get(q.id)?.remove();
        questions.set(q.id, card);
        ask.append(card);
        follow();
    }

    window.addEventListener('message', ({ data: m }) => {
        if (m.type === 'state') return state(m);
        if (!S) return;
        if (m.type === 'conversation') {
            tools.clear(); questions.clear(); ask.replaceChildren(); live = null; empty = true; stick = true;
            if (m.messages.length) m.messages.forEach(add); else welcome();
        } else if (m.type === 'message') add(m.message);
        else if (m.type === 'text') { const l = writing(); l.text += m.text; draw(l); }
        else if (m.type === 'reasoning') { const l = writing(); l.box.hidden = false; l.thought.append(m.text); follow(); }
        else if (m.type === 'tool') tools.get(m.id)?.row.classList.add('busy');
        else if (m.type === 'approval') question(m);
        else if (m.type === 'answered') { questions.get(m.id)?.remove(); questions.delete(m.id); }
        else if (m.type === 'focus') input.focus();
    });

    input.value = vscode.getState()?.draft || '';
    post('ready');
    requestAnimationFrame(size);
})();
