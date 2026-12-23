/* CAMRA — voice conversation: you speak, Camra answers out loud, then listens again.
   Free voices only: the ones of the browser, or of Windows in the desktop app (speechSynthesis). What differs between the
   site and the app (listening, sending) comes from the page that attaches it: webvoice.js on the site, app13.js in the app.
   A bar above the message box, not a full screen: the chat, the permission requests and the questions stay usable.
   The same file is in camra-web (src/assets/) and camraclient (src/wwwroot/): change both. */
(() => {
    'use strict';
    const synth = self.speechSynthesis;
    const store = {
        get: (k) => { try { return localStorage.getItem(k) || ''; } catch { return ''; } },
        set: (k, v) => { try { localStorage.setItem(k, v); } catch { /* private mode */ } },
    };

    // ------------------------------------------------------------------ what is read out of an answer
    // one line of Markdown → the words to say
    function plain(line) {
        if (/^\s*\|?[\s:|-]*-[\s:|-]*$/.test(line)) return '';                     // --- and the second line of a table
        return line
            .replace(/!\[[^\]]*\]\([^)]*\)/g, ' ')
            .replace(/\[([^\]]+)\]\([^)]*\)/g, '$1')
            .replace(/<\/?[a-z][^>]*>/gi, ' ')
            .replace(/\bhttps?:\/\/\S+/gi, ' ')
            .replace(/^\s*(?:#{1,6}\s+|>\s?|[-*+]\s+(?:\[[ x]\]\s+)?)+/i, '')
            .replace(/^\s*\||\|\s*$/g, ' ').replace(/\s*\|\s*/g, ', ')
            .replace(/[*`~]+/g, '').replace(/(^|\s)_+|_+(?=[\s.,;:!?]|$)/g, '$1')
            .replace(/[\p{Extended_Pictographic}\u{FE0F}\u{200D}]/gu, '')
            .replace(/\s+/g, ' ').trim();
    }
    // short pieces: Chrome goes silent in the middle of a long one
    function pieces(text) {
        const out = [];
        let number = '';
        for (const s of text.match(/.+?(?:[.!?…]+["»”)]*(?=\s|$)|[。！？]+|$)/gu) || []) {
            if (/^\s*\d+\.$/.test(s)) { number = s.trim() + ' '; continue; }          // "1." goes with the words after it
            let rest = number + s.trim();
            number = '';
            while (rest.length > 200) {
                const cut = Math.max(rest.lastIndexOf(', ', 200), rest.lastIndexOf('; ', 200), rest.lastIndexOf(': ', 200), rest.lastIndexOf('，', 200));
                const at = cut > 60 ? cut + 1 : rest.lastIndexOf(' ', 200) > 60 ? rest.lastIndexOf(' ', 200) : 200;
                out.push(rest.slice(0, at).trim());
                rest = rest.slice(at).trim();
            }
            if (/[\p{L}\p{N}]/u.test(rest)) out.push(rest);
        }
        return out;
    }
    // An answer arrives little by little: add() gives the sentences that are complete, once each. Code is not read.
    function reader(codeNote) {
        let raw = '', pos = 0, mid = false, fence = '', noted = false;
        return (text, done) => {
            raw += text;
            const out = [];
            while (pos < raw.length) {
                const nl = raw.indexOf('\n', pos);
                const whole = nl >= 0 || done;
                const line = raw.slice(pos, nl >= 0 ? nl : undefined);
                const next = () => { pos = nl >= 0 ? nl + 1 : raw.length; mid = false; };
                if (fence) {
                    if (!whole) break;
                    const x = line.trim();
                    if (x.length >= fence.length && x === fence[0].repeat(x.length)) fence = '';
                    next();
                    continue;
                }
                if (!mid && /^\s*[`~|]/.test(line) && !whole) break;               // a block of code or a table, perhaps
                const open = !mid && /^\s*(`{3,}|~{3,})/.exec(line);
                if (open) {
                    fence = open[1];
                    if (!noted) { noted = true; out.push(codeNote); }
                    next();
                    continue;
                }
                if (whole) { out.push(...pieces(plain(line))); next(); continue; }
                let end = 0;
                for (const m of line.matchAll(/[.!?…]+["»”)*_]*\s+|[。！？]+/g)) {
                    const head = line.slice(0, m.index);
                    if ((!mid && /^\s*\d+$/.test(head)) || /\[[^\]]*$|\]\([^)]*$/.test(head)) continue;                // "1. " of a list, or inside a link
                    end = m.index + m[0].length;
                }
                if (!end) break;
                out.push(...pieces(plain(line.slice(0, end))));
                pos += end;
                mid = true;
                break;
            }
            return out;
        };
    }

    // ------------------------------------------------------------------ voices
    const norm = (l) => String(l || '').replace('_', '-').toLowerCase();
    function voicesFor(lang) {
        const want = norm(lang), base = want.split('-')[0];
        const score = (v) => (/natural|neural|premium|enhanced|siri/i.test(v.name) ? 8 : /google/i.test(v.name) ? 6 : 0) + (norm(v.lang) === want ? 2 : 0) + (v.default ? 1 : 0);
        return (synth ? synth.getVoices() : []).filter((v) => norm(v.lang).split('-')[0] === base).sort((a, b) => score(b) - score(a));
    }
    const chosen = () => { const l = voicesFor(X.lang()); return l.find((v) => v.voiceURI === store.get('camra_voice')) || l[0] || null; };

    // ------------------------------------------------------------------ speaking
    const Q = { list: [], now: null, timer: 0 };
    function say(sentences) {
        Q.list.push(...sentences);
        if (!Q.now) pump();
    }
    function pump() {
        clearTimeout(Q.timer);
        Q.now = null;
        const text = Q.list.shift();
        if (text === undefined) return idle();
        const u = new SpeechSynthesisUtterance(text);
        const v = chosen();
        if (v) u.voice = v;
        u.lang = v ? v.lang : X.lang();
        u.rate = Number(store.get('camra_voice_rate')) || 1;
        const over = () => { if (Q.now === u) pump(); };
        u.onend = over;
        u.onerror = over;
        Q.now = u;
        set('speak');
        synth.speak(u);
        // some online voices never say that they have finished
        Q.timer = setTimeout(() => { if (Q.now === u) { synth.cancel(); pump(); } }, 8000 + text.length * 160 / u.rate);
    }
    function hush() {
        Q.list = [];
        Q.now = null;
        clearTimeout(Q.timer);
        if (synth) synth.cancel();
    }

    // ------------------------------------------------------------------ the conversation
    // off → listen → think → speak → listen…   pause: nothing is listening, one button starts again
    let X = null, state = 'off', turn = 0, listener = null, read = null, ended = true, muted = false, waiting = false, empty = 0, words = '', lock = null, ui = null;

    function set(s) {
        if (state === 'off') return;
        state = s;
        if (s !== 'think') waiting = false;
        draw();
    }
    function drop() { turn++; const l = listener; listener = null; if (l) l.cancel(); }
    function listen() {
        if (state === 'off') return;
        drop();
        words = '';
        set('listen');
        const mine = turn;
        const guard = (f) => (...a) => { if (mine === turn && state === 'listen') f(...a); };
        listener = X.listen({
            partial: guard((t) => { words = t; draw(); }),
            done: guard((t) => { listener = null; heard(t); }),
            idle: guard(pause),
            fail: guard((msg) => { if (msg) X.toast(msg, 'error'); pause(); }),
        });
    }
    async function heard(text) {
        // "!" would run a command and "/" an action of the app: never by voice
        text = String(text || '').trim().replace(/^[!/\s]+/, '');
        if (!text) { if (++empty < 3) listen(); else pause(); return; }
        empty = 0;
        words = text;
        turn++;
        fresh();
        set('think');
        const mine = turn;
        let ok;
        try { ok = await X.send(text); } catch { ok = false; }
        if (ok === false && mine === turn && state === 'think') pause();
    }
    function fresh() { hush(); read = reader(X.t('code')); ended = false; muted = false; waiting = false; }
    function again() { const mine = ++turn; setTimeout(() => { if (mine === turn && state !== 'off' && state !== 'pause') listen(); }, 350); }   // lets the loudspeaker go quiet
    function idle() { if (state !== 'speak') return; if (ended) again(); else set('think'); }
    function pause() { drop(); hush(); ended = true; set('pause'); }
    function start() {
        if (state !== 'off') return;
        state = 'listen';
        empty = 0;
        synth.cancel();
        synth.speak(new SpeechSynthesisUtterance(''));        // iPhone: only a voice started by a tap may speak later
        navigator.wakeLock?.request('screen').then((l) => { if (state === 'off') l.release(); else lock = l; }).catch(() => {});
        X.onToggle?.(true);
        listen();
    }
    function stop() {
        if (state === 'off') return;
        drop();
        hush();
        state = 'off';
        lock?.release().catch(() => {});
        lock = null;
        ui?.bar.remove();
        ui = null;
        X.onToggle?.(false);
    }
    // the button of the bar: send now, skip the reading, or start again
    function action() {
        if (state === 'listen') listener?.finish();
        else if (state === 'speak') { muted = true; hush(); if (ended) again(); else set('think'); }
        else if (state === 'pause') { empty = 0; listen(); }
    }

    // ------------------------------------------------------------------ the bar
    function el(tag, cls, props) { const e = Object.assign(document.createElement(tag), props || {}); if (cls) e.className = cls; return e; }
    function build() {
        const bar = el('div', 'vo-bar');
        bar.setAttribute('role', 'group');
        bar.setAttribute('aria-label', X.t('title'));
        const orb = el('span', 'vo-orb'), label = el('b', 'vo-state'), text = el('span', 'vo-text');
        orb.setAttribute('aria-hidden', 'true');
        label.setAttribute('role', 'status');
        const act = el('button', 'vo-act', { type: 'button', onclick: action });
        const quit = el('button', 'vo-quit', { type: 'button', textContent: '×', title: X.t('stop'), onclick: stop });
        quit.setAttribute('aria-label', X.t('stop'));
        const voice = el('select', 'vo-sel', { title: X.t('voice'), onchange: () => store.set('camra_voice', voice.value) });
        const rate = el('select', 'vo-sel vo-rate', { title: X.t('speed'), onchange: () => store.set('camra_voice_rate', rate.value) });
        voice.setAttribute('aria-label', X.t('voice'));
        rate.setAttribute('aria-label', X.t('speed'));
        rate.append(...['0.8', '1', '1.2', '1.5'].map((r) => el('option', '', { value: r, textContent: '×' + r })));
        rate.value = store.get('camra_voice_rate') || '1';
        const line = el('div', 'vo-line'), opts = el('div', 'vo-opts');
        line.append(orb, label, text, act, quit);
        opts.append(voice, rate);
        bar.append(line, opts);
        ui = { bar, label, text, act, voice };
        fill();
    }
    function fill() {
        if (!ui) return;
        const list = voicesFor(X.lang());
        ui.voice.replaceChildren(...(list.length ? list.map((v) => el('option', '', { value: v.voiceURI, textContent: v.name.replace(/^Microsoft /, '') })) : [el('option', '', { value: '', textContent: X.t('auto') })]));
        ui.voice.disabled = list.length < 2;
        const v = chosen();
        if (v) ui.voice.value = v.voiceURI;
    }
    function draw() {
        if (!ui) build();
        if (!ui.bar.isConnected) X.mount(ui.bar);
        ui.bar.dataset.state = state;
        const label = X.t(state === 'think' && waiting ? 'wait' : state);
        if (ui.label.textContent !== label) ui.label.textContent = label;
        ui.text.textContent = state === 'listen' || state === 'think' ? words : '';
        const act = { listen: 'send', speak: 'skip', pause: 'resume' }[state];
        ui.act.hidden = !act;
        if (act) ui.act.textContent = X.t(act);
    }
    synth?.addEventListener?.('voiceschanged', fill);
    addEventListener('keydown', (e) => {
        if (e.key !== 'Escape' || state === 'off' || document.querySelector('dialog[open], .overlay')) return;
        e.preventDefault();
        e.stopImmediatePropagation();
        stop();
    }, true);
    addEventListener('pagehide', stop);

    self.CAMRA_VOICE = {
        supported: !!synth && 'SpeechSynthesisUtterance' in self,
        // { t(key), lang(), toast(text, kind), mount(bar), listen({ partial, done, idle, fail }) → { finish, cancel }, send(text) → false if refused, onToggle(on) }
        attach(ctx) { X = ctx; },
        start, stop, action,
        get on() { return state !== 'off'; },
        // the answer, as the page receives it
        begin() { if (state === 'off') return; if (state !== 'think') { drop(); words = ''; } fresh(); set('think'); },
        delta(text) { if (state === 'off' || state === 'pause' || ended || muted) return; waiting = false; const s = read(text, false); if (s.length) say(s); },
        // the end of one message; the agent may write several in a turn
        part() { if (state === 'off' || state === 'pause' || ended) return; const s = read('\n', true); read = reader(X.t('code')); if (s.length && !muted) say(s); },
        wait(on) { if (state === 'off' || state === 'pause' || ended) return; waiting = on; draw(); },
        end(failed) {
            if (state === 'off' || state === 'pause' || ended) return;
            if (failed) return pause();
            this.part();
            ended = true;
            if (!Q.now) again();
        },
        // the answer was stopped with the page's own button
        hush() { if (state === 'speak') action(); },
        // another conversation is shown
        reset() { if (state === 'think' || state === 'speak') { hush(); ended = true; listen(); } },
        _test: { plain, pieces, reader },
    };
})();
