/* CAMRA — files made by Camra (Word, Excel, PowerPoint, PDF) and charts in the answers.
   The model writes text only, in an artifact (artifacts.js): Markdown for docx and pdf, Markdown with "---" between two slides for pptx,
   "## Sheet" followed by CSV for xlsx, and ```chart blocks in all of them. The preview is drawn here from that text, and the real file is
   made here too when it is downloaded: nothing written by the model is run, nothing is sent anywhere.
   The same file in Camra Web (src/assets/) and in the desktop app (src/wwwroot/): change both.
   Uses tables.js, charts.js, docx.js, office.js and pdfdoc.js.
   self.CAMRA_DOCS = { attach, make, preview, chart, freeze, analyze, isDoc, joined, … } */
(() => {
    'use strict';
    const T = () => self.CAMRA_TABLES, C = () => self.CAMRA_CHARTS;
    const MIME = {
        docx: 'application/vnd.openxmlformats-officedocument.wordprocessingml.document', xlsx: 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet',
        pptx: 'application/vnd.openxmlformats-officedocument.presentationml.presentation', pdf: 'application/pdf', png: 'image/png',
    };
    const DOCS = ['docx', 'pdf', 'pptx', 'xlsx'];
    /* X: { t(key, values), texts() → what the customer wrote,
            scope() → id of the open conversation, path(name) → [table] of a file of the project (app only), font(name) → ArrayBuffer,
            save(name, bytes, mime), ask(text), toast(text), locale() } */
    let X = null;
    const t = (k, v) => X.t(k, v);
    const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };
    const button = (label, run, cls = 'ch-btn') => { const b = el('button', cls, label); b.type = 'button'; b.addEventListener('click', run); return b; };
    const WORDS = { column: 'errColumn', number: 'errNumber', file: 'errFile', sheet: 'errSheet', empty: 'errEmpty', json: 'errJson', type: 'errJson' };
    const why = (e) => t(WORDS[e?.code] || 'errChart', { x: e?.detail || '' });

    // ------------------------------------------------------------------ the tables of the conversation
    // files joined to the messages, last one first: [{ name, body }]
    const RE_JOINED = /(?:^|\n\n)Fichier joint : ([^\n]+)\n```\n([\s\S]*?)\n```(?=\n\nFichier joint : |\n\n\[Skill «|\s*$)/g;
    function joined(texts) {
        const out = [];
        for (const s of texts) for (const m of String(s || '').matchAll(RE_JOINED)) if (T().RE_FILE.test(m[1].trim())) out.unshift({ name: m[1].trim(), body: m[2] });
        return out;
    }
    const base = (s) => T().fold(String(s).split(/[\\/]/).pop());
    const again = new Map();                              // scope + name → [table], for a file joined again
    // said: what the customer wrote before the chart, so that a file joined later under the same name does not change it
    async function tablesOf(name, said) {
        const back = again.get(X.scope?.() + '|' + base(name));
        if (back) return back;
        const list = joined(said || X.texts?.() || []), hit = list.find((f) => base(f.name) === base(name)) || (list.length === 1 && !/\.\w+$/.test(name) ? list[0] : null);
        if (hit) {
            const b = T().fromBlock(hit.name, hit.body);
            const tables = b?.tables || (b?.id && await T().load(b.id));
            if (tables) return tables;
        }
        return (await X.path?.(hit?.name || name)) || null;
    }

    // ------------------------------------------------------------------ Markdown → page → blocks
    const table = (rows) => { const x = el('table'); rows.forEach((r, i) => { const tr = x.insertRow(); for (const c of r) tr.append(el(i ? 'td' : 'th', '', c)); }); return x; };
    const asTable = (c) => { const box = el('div'), all = C().rows(c); if (c.title) box.appendChild(el('p')).append(el('strong', '', c.title)); box.append(table(all.slice(0, 501))); return box; };
    // Markdown → nodes. Not the page's own renderer: the file must be the same from the site and from the app, with lists inside lists.
    // Only nodes and texts are made: HTML in the text stays text.
    const RE_INLINE = /\\([\\`*_{}[\]()#+.!|~>-])|(`+)([\s\S]*?[^`])\2(?!`)|\*\*\*([^*]+)\*\*\*|\*\*((?:[^*]|\*(?!\*))+)\*\*|__([^_]+)__|~~([^~]+)~~|\*([^*\s](?:[^*]*[^*\s])?)\*|(?<![\wÀ-ÿ])_([^_\s](?:[^_]*[^_\s])?)_(?![\wÀ-ÿ])|!?\[([^\]]+)\]\(([^)\s]+)\)|(https?:\/\/[^\s<>()]+[^\s<>().,;:!?'"])|<br\s*\/?>|(\n)/g;
    function inline(text, to) {
        let last = 0;
        const add = (tag, s) => inline(s, to.appendChild(el(tag))), link = (href, s) => { if (!/^(https?:\/\/|mailto:)/i.test(href)) return inline(s, to); const a = to.appendChild(el('a')); a.href = href; a.target = '_blank'; a.rel = 'noopener noreferrer nofollow'; a.textContent = s; };
        for (const m of text.matchAll(RE_INLINE)) {
            if (m.index > last) to.append(text.slice(last, m.index));
            last = m.index + m[0].length;
            if (m[1]) to.append(m[1]);
            else if (m[3]) to.append(el('code', '', m[3]));
            else if (m[4]) inline(m[4], to.appendChild(el('strong')).appendChild(el('em')));
            else if (m[5] || m[6]) add('strong', m[5] || m[6]);
            else if (m[7]) add('s', m[7]);
            else if (m[8] || m[9]) add('em', m[8] || m[9]);
            else if (m[10]) link(m[11], m[10]);
            else if (m[12]) link(m[12], m[12]);
            else to.append(el('br'));
        }
        if (last < text.length) to.append(text.slice(last));
        return to;
    }
    const RE_ITEM = /^(\s*)([-*+•]|\d{1,4}[.)])\s+(.*)$/, RE_RULE = /^\s*([-*_])(\s*\1){2,}\s*$/, RE_ROW = /^\s*\|.*\|\s*$/;
    function markdown(src, deep = 0) {
        const out = document.createDocumentFragment(), lines = String(src).replace(/\r\n?/g, '\n').replace(/\t/g, '    ').split('\n'), text = [];
        const flush = () => { if (text.length) inline(text.map((l) => l.trim()).join('\n'), out.appendChild(el('p'))); text.length = 0; };
        for (let i = 0; i < lines.length;) {
            const l = lines[i];
            let m;
            if ((m = /^\s*(`{3,}|~{3,})/.exec(l))) {
                flush();
                const code = [];
                for (i++; i < lines.length && lines[i].trim() !== m[1]; i++) code.push(lines[i]);
                i++;
                out.appendChild(el('pre')).append(el('code', '', code.join('\n')));
            } else if (!l.trim()) { flush(); i++; } else if ((m = /^\s{0,3}(#{1,6})\s+(.*?)\s*#*$/.exec(l))) { flush(); const h = out.appendChild(el('h' + m[1].length)); h.dataset.level = String(m[1].length); inline(m[2], h); i++; } else if (RE_RULE.test(l)) { flush(); out.append(el('hr')); i++; } else if (/^\s*>/.test(l) && deep < 8) {
                flush();
                const q = [];
                while (i < lines.length && /^\s*>/.test(lines[i])) q.push(lines[i++].replace(/^\s*>\s?/, ''));
                out.appendChild(el('blockquote')).append(markdown(q.join('\n'), deep + 1));
            } else if (RE_ROW.test(l) && /^\s*\|?\s*:?-{2,}/.test(lines[i + 1] || '')) {
                flush();
                const cells = (r) => r.trim().replace(/^\||\|$/g, '').split(/(?<!\\)\|/).map((c) => c.trim()), x = el('table'), row = (r, tag) => { const tr = x.insertRow(); for (const c of cells(r)) inline(c, tr.appendChild(el(tag))); };
                row(l, 'th');
                for (i += 2; i < lines.length && RE_ROW.test(lines[i]); i++) row(lines[i], 'td');
                out.append(x);
            } else if ((m = RE_ITEM.exec(l)) && deep < 8) {
                flush();
                const at = m[1].length, ordered = /\d/.test(m[2]), list = el(ordered ? 'ol' : 'ul'), items = [];
                while (i < lines.length) {
                    const n = RE_ITEM.exec(lines[i]);
                    if (n && n[1].length < at + 2) { if (/\d/.test(n[2]) !== ordered || n[1].length < at - 1) break; items.push([n[3]]); } else if (n || (items.length && /^\s{2,}\S/.test(lines[i]))) items[items.length - 1].push(lines[i].slice(at + 2)); else if (!lines[i].trim() && RE_ITEM.test(lines[i + 1] || '') && /\d/.test(RE_ITEM.exec(lines[i + 1])[2]) === ordered) { /* a blank line between two items */ } else break;
                    i++;
                }
                for (const it of items) { it[0] = it[0].replace(/^\[([ xX])\]\s+/, (_, x) => (x.trim() ? '☑ ' : '☐ ')); const li = list.appendChild(el('li')), inside = markdown(it.join('\n'), deep + 1); if (inside.firstChild?.tagName === 'P') inside.firstChild.replaceWith(...inside.firstChild.childNodes); li.append(inside); }
                out.append(list);
            } else { text.push(l); i++; }
        }
        flush();
        return out;
    }

    // the document as a page: a chart is a <div> with its numbers in _chart
    async function page(source, errors, find = tablesOf) {
        const out = el('div', 'dv-body');
        for (const p of C().split(source)) {
            if (p.chart === undefined) { out.append(markdown(p.text)); continue; }
            try {
                const c = await C().resolve(C().parse(p.chart), find);
                if (!C().drawable(c)) { const x = asTable(c); out.append(...x.childNodes); continue; }
                const d = el('div', 'dv-chart');
                d._chart = c;
                out.append(d);
            } catch (e) { errors.push(e); const d = el('p', 'dv-error', '⚠ ' + why(e)); d._error = true; out.append(d); }
        }
        return out;
    }
    const MARKS = { STRONG: 'b', B: 'b', EM: 'i', I: 'i', S: 'strike', DEL: 'strike', CODE: 'code' };
    function runs(node, style = {}) {
        if (node.nodeType === 3) return node.data ? [{ ...style, s: style.pre ? node.data : node.data.replace(/[ \t]*\n[ \t]*/g, ' ') }] : [];
        if (node.nodeType !== 1 || node.matches('button, svg, script, style, img')) return [];
        if (node.tagName === 'BR') return [{ s: '\n' }];
        if (node.tagName === 'INPUT') return [{ ...style, s: node.checked ? '☑ ' : '☐ ' }];
        const href = node.tagName === 'A' ? node.getAttribute('href') || '' : '', next = { ...style, ...(MARKS[node.tagName] ? { [MARKS[node.tagName]]: true } : {}), ...(/^(https?:\/\/|mailto:)/i.test(href) ? { href } : {}) };
        return [...node.childNodes].flatMap((n) => runs(n, next));
    }
    const HOLDS = 'p, h1, h2, h3, h4, h5, h6, ul, ol, pre, blockquote, table, hr, div, section';
    // the page as a flat list, read by the PDF and PowerPoint writers
    function flow(node, quote = false, depth = 0) {
        const out = [];
        let line = [];
        const put = (b) => out.push(quote && b.t === 'p' ? { ...b, t: 'quote' } : b), flush = () => { if (line.some((r) => r.s.trim())) put({ t: 'p', runs: line }); line = []; };
        for (const n of node.childNodes) {
            if (n.nodeType === 1 && n._error) continue;
            if (n.nodeType !== 1 || !n.matches(HOLDS)) { line.push(...runs(n)); continue; }
            flush();
            const tag = n.tagName;
            if (n._chart) put({ t: 'chart', chart: n._chart });
            else if (/^H\d$/.test(tag)) put({ t: 'h', level: Number(n.dataset.level) || 2, runs: runs(n) });
            else if (tag === 'P') put({ t: 'p', runs: runs(n) });
            else if (tag === 'HR') put({ t: 'hr' });
            else if (tag === 'PRE') put({ t: 'code', runs: [{ s: n.textContent.replace(/\n$/, '') }] });
            else if (tag === 'BLOCKQUOTE') out.push(...flow(n, true, depth));
            else if (tag === 'TABLE') put({ t: 'table', rows: [...n.rows].map((r) => [...r.cells].map((c) => runs(c))) });
            else if (tag === 'UL' || tag === 'OL') [...n.children].forEach((li, i) => {
                const inside = flow(li, false, depth + 1), first = inside[0]?.t === 'p' ? inside.shift() : { runs: [] };
                out.push({ t: 'li', depth: Math.min(depth, 4), num: tag === 'OL' ? i + 1 : 0, runs: first.runs }, ...inside);
            });
            else out.push(...flow(n, quote, depth));
        }
        flush();
        return out;
    }

    // ------------------------------------------------------------------ slides
    // "---" between two slides; without any, a new slide at each title
    function cutSlides(source) {
        const out = [[]];
        let fence = null;
        for (const l of String(source).split('\n')) {
            const f = /^\s*(```|~~~)/.exec(l);
            if (f) fence = fence ? (l.trim() === fence ? null : fence) : f[1];
            if (!fence && !f && /^\s*-{3,}\s*$/.test(l)) out.push([]); else out[out.length - 1].push(l);
        }
        let list = out.map((s) => s.join('\n')).filter((s) => s.trim());
        if (list.length === 1) list = list[0].split(/\n(?=#{1,2} )/).filter((s) => s.trim());
        return list.slice(0, 100);
    }
    // the biggest size, in points, that lets the text fit in w × h points
    function fit(blocks, w, h, max = 20) {
        for (let size = max; size > 10; size--) {
            let high = 0;
            for (const b of blocks) {
                const s = b.runs.map((r) => r.s).join(''), k = b.t === 'h' ? size * 1.12 : b.t === 'code' ? size * .8 : size, room = w - (b.t === 'li' ? 22.5 * (b.depth + 1) : 0);
                for (const l of s.split('\n')) high += Math.max(1, Math.ceil(C().width(l, k) * (b.t === 'code' ? 1.15 : 1.02) / room)) * k * 1.2;
                high += size * (b.t === 'li' ? .3 : .5);
            }
            if (high <= h) return size;
        }
        return 10;
    }
    async function slides(source, errors, find) {
        const out = [];
        for (const [i, src] of cutSlides(source).entries()) {
            const blocks = flow(await page(src, errors, find)).filter((b) => b.t !== 'hr'), title = blocks[0]?.t === 'h' ? blocks.shift() : null;
            const texts = blocks.filter((b) => b.t !== 'table' && b.t !== 'chart'), seen = blocks.filter((b) => b.t === 'table' || b.t === 'chart');
            if (title?.level === 1 && !seen.length && texts.every((b) => b.t === 'p' || b.t === 'h') && texts.length <= (i ? 2 : 4)) { const sub = texts.flatMap((b) => b.runs.reduce((l, r) => { if (r.s === '\n') l.push([]); else l[l.length - 1].push(r); return l; }, [[]])); out.push({ cover: true, title: title.runs, sub, areas: [] }); continue; }
            const PT = 844.8, high = title ? 380.7 : 453.6, areas = [], left = texts.length ? .4 : 0;
            if (texts.length && !seen.length) {
                // a long list is written in two columns rather than in small letters
                const size = fit(texts, PT, high), half = Math.ceil(texts.length / 2);
                if (size < 15 && texts.length > 6 && texts.every((b) => b.t === 'li' && !b.num)) for (const [k, part] of [texts.slice(0, half), texts.slice(half)].entries()) areas.push({ x: k * .52, y: 0, w: .48, h: 1, blocks: part, size: fit(part, PT * .48, high) });
                else areas.push({ x: 0, y: 0, w: 1, h: 1, blocks: texts, size });
            } else {
                if (left) areas.push({ x: 0, y: 0, w: left, h: 1, blocks: texts, size: fit(texts, PT * left, high, 18) });
                const from = left ? left + .04 : 0, wide = 1 - from, n = Math.min(4, seen.length), cols = left || n === 1 ? 1 : 2, rows = Math.ceil(n / cols), gap = .04;
                seen.slice(0, 4).forEach((block, k) => areas.push({ x: from + (k % cols) * (wide + gap) / cols, y: Math.floor(k / cols) * (1 + gap) / rows, w: (wide - gap * (cols - 1)) / cols, h: (1 - gap * (rows - 1)) / rows, block }));
            }
            const long = title ? C().width(title.runs.map((r) => r.s).join(''), 30) : 0;
            out.push({ cover: false, title: title?.runs || [], titleSize: long < PT * .95 ? 30 : long < PT * 1.5 ? 24 : 20, sub: [], areas });
        }
        if (!out.length) throw Object.assign(new Error('empty'), { code: 'empty' });
        return out;
    }

    // ------------------------------------------------------------------ the file
    const fonts = new Map();
    const font = (name) => { if (!fonts.has(name)) fonts.set(name, X.font(name).catch((e) => { fonts.delete(name); throw e; })); return fonts.get(name); };
    // → { bytes, errors }: errors are the charts that could not be made
    // find(name) → [table]: where the charts look for a spreadsheet, else in the conversation
    async function make(type, title, content, find = tablesOf) {
        C().setLocale(X.locale?.());
        const errors = [];
        let bytes;
        if (type === 'xlsx') { const b = await self.CAMRA_OFFICE.readBook(content, find); errors.push(...b.errors); bytes = await self.CAMRA_OFFICE.book(b.sheets); } else if (type === 'pptx') bytes = await self.CAMRA_OFFICE.pptx(title, await slides(content, errors, find));
        else {
            const node = await page(content, errors, find);
            for (const x of [...node.children]) if (x._error) x.remove();
            if (!node.childNodes.length) throw Object.assign(new Error('empty'), { code: 'empty' });
            bytes = type === 'pdf' ? await self.CAMRA_PDF.build(title, flow(node), { font, lang: (X.locale?.() || 'fr').slice(0, 5) }) : await self.CAMRA_OFFICE.docx(title, node);
        }
        return { bytes, errors };
    }
    const fileName = (title, ext) => (String(title || '').replace(/[\\/:*?"<>|\0-\x1f]+/g, ' ').replace(/\s+/g, ' ').trim().replace(/^\.+|\.+$/g, '').slice(0, 80) || 'Camra') + '.' + ext;
    async function download(art) {
        try {
            const { bytes, errors } = await make(art.type, art.title, art.code);
            await X.save(fileName(art.title, art.type), bytes, MIME[art.type]);
            if (errors.length) X.toast(t('missing', { n: errors.length, x: why(errors[0]) }));
        } catch (e) { X.toast(e?.code === 'empty' ? t('errEmptyFile') : t('errFileMade')); console.error(e); }
    }

    // ------------------------------------------------------------------ preview
    // a drawing that follows the width of its box; false once the box has left the page
    function drawIn(box, c, tip) {
        let last = 0;
        const draw = () => { const w = Math.floor(box.clientWidth); if (w < 60 || Math.abs(w - last) < 2) return; last = w; box.querySelector('.ch-svg')?.remove(); box.append(C().svg(c, w, null, tip)); };
        const see = new ResizeObserver(draw);
        see.observe(box);
        draw();
    }
    const hint = (box) => {
        const b = el('div', 'ch-tip');
        b.hidden = true;
        box.append(b);
        return (lines, ev) => {
            b.hidden = !lines;
            if (!lines) return;
            b.replaceChildren(...lines.map((l, i) => el(i ? 'span' : 'strong', '', l)));
            const r = box.getBoundingClientRect(), x = ev.clientX - r.left, y = ev.clientY - r.top;
            b.style.left = Math.max(0, Math.min(x + 14, r.width - b.offsetWidth)) + 'px';
            b.style.top = Math.max(0, y - b.offsetHeight - 12) + 'px';
        };
    };
    function spans(list, tag = 'span') {
        const f = document.createDocumentFragment();
        for (const r of list) { if (r.s === '\n') { f.append(el('br')); continue; } const s = el(r.code ? 'code' : tag, '', r.s); if (r.b) s.style.fontWeight = '700'; if (r.i) s.style.fontStyle = 'italic'; if (r.strike) s.style.textDecoration = 'line-through'; f.append(s); }
        return f;
    }
    function slide(s, n, total) {
        const box = el('section', 'dv-slide' + (s.cover ? ' dv-cover' : '')), at = (e, x, y, w, h) => { Object.assign(e.style, { left: x * 100 + '%', top: y * 100 + '%', width: w * 100 + '%', height: h * 100 + '%' }); box.append(e); return e; }, pt = (e, size) => { e.style.fontSize = size / 9.6 + 'cqw'; return e; };
        box.setAttribute('aria-label', `${n} / ${total}`);
        if (s.cover) {
            const a = pt(at(el('div', 'dv-ctitle'), .06, .3, .88, .28), 44), b = pt(at(el('div', 'dv-csub'), .06, .61, .88, .25), 20);
            a.append(el('div')); a.firstChild.append(spans(s.title));
            for (const r of s.sub) { const p = el('p'); p.append(spans(r)); b.append(p); }
            return box;
        }
        const top = s.title.length ? .215 : .08, high = .92 - top;
        if (s.title.length) pt(at(el('div', 'dv-stitle'), .06, .065, .88, .115), s.titleSize).append(spans(s.title));
        for (const a of s.areas) {
            const e = at(el('div', 'dv-area'), .06 + a.x * .88, top + a.y * high, a.w * .88, a.h * high);
            if (a.blocks) {
                pt(e, a.size);
                for (const b of a.blocks) { const p = el('p', 'dv-' + b.t); if (b.t === 'li') { p.style.marginLeft = b.depth * 1.2 + 'em'; p.dataset.n = b.num ? b.num + '.' : '•'; } p.append(b.t === 'code' ? b.runs[0].s : spans(b.runs)); e.append(p); }
            } else if (a.block.t === 'table') { const x = el('table'); a.block.rows.forEach((r, i) => { const tr = x.insertRow(); for (const c of r) { const td = el(i ? 'td' : 'th'); td.append(spans(c)); tr.append(td); } }); pt(e, a.block.rows.length > 12 ? 10 : a.block.rows.length > 8 ? 12 : 14).append(x); } else {
                // drawn at the size it has in the presentation, then reduced with the slide
                const w = a.w * .88 * 960, h = a.h * high * 540, c = a.block.chart, s2 = svgAt(c, w, h - (c.title ? 24 : 0));
                if (c.title) pt(e.appendChild(el('strong', 'dv-gtitle', c.title)), 14);
                e.append(s2);
            }
        }
        if (total > 1) pt(at(el('div', 'dv-num', String(n)), .84, .93, .1, .05), 10);
        return box;
    }
    function svgAt(c, w, h) {
        const s = C().svg(c, w, null, null, h), own = Number(s.getAttribute('height'));
        s.removeAttribute('width'); s.removeAttribute('height');
        s.style.width = '100%';
        s.setAttribute('viewBox', `0 0 ${w} ${own}`);
        return s;
    }
    const shown = (c) => { if (!c || c.v === null || c.v === undefined) return c?.unknown ? c.f : ''; if (typeof c.v === 'boolean') return c.v ? '✓' : '✗'; if (typeof c.v !== 'number') return String(c.v); const f = c.fmt || ''; if (f.startsWith('date')) { const d = T().isoOf(c.v); return new Intl.DateTimeFormat(C().locale(), { dateStyle: 'short', ...(f === 'datetime' ? { timeStyle: 'short' } : {}), timeZone: 'UTC' }).format(new Date(d.length > 10 ? d + ':00Z' : d + 'T00:00:00Z')); } return C().format(c.v, f === 'pct' ? '%' : f.startsWith('cur') ? f.slice(3) : ''); };
    function workbook(sheets) {
        const box = el('div', 'dv-book'), tabs = el('div', 'dv-tabs'), body = el('div', 'dv-sheet');
        const show = (i) => {
            const s = sheets[i], cols = s.cells.reduce((n, r) => Math.max(n, r.length), 0), x = el('table'), head = x.createTHead().insertRow(), rows = x.createTBody();
            [...tabs.children].forEach((b, k) => b.setAttribute('aria-pressed', String(k === i)));
            head.append(el('th'), ...Array.from({ length: cols }, (_, c) => el('th', '', T().colName(c))));
            s.cells.slice(0, 300).forEach((r, y) => { const tr = rows.insertRow(); tr.append(el('th', '', String(y + 1))); for (let c = 0; c < cols; c++) { const k = r[c], td = el('td', (typeof k?.v === 'number' ? 'ch-num' : '') + (y === 0 ? ' dv-first' : '') + (k?.e ? ' dv-bad' : ''), shown(k)); if (k?.f) td.title = k.f; tr.append(td); } });
            body.replaceChildren(...(cols ? [x] : []), ...(s.cells.length > 300 ? [el('p', 'dv-more', t('more', { n: s.cells.length - 300 }))] : []));
            for (const { chart: c } of s.charts || []) { const d = el('div', 'dv-chart'); if (c.title) d.append(el('strong', '', c.title)); body.append(d); drawIn(d, c, hint(d)); }
        };
        sheets.forEach((s, i) => tabs.append(button(s.name, () => show(i), 'dv-tab')));
        tabs.hidden = sheets.length < 2;
        box.append(body, tabs);
        show(0);
        return box;
    }
    // what the panel shows for an artifact of these types (artifacts.js)
    function preview(art) {
        const out = el('div', 'dv dv-' + art.type);
        out.tabIndex = 0;
        out.append(el('p', 'dv-wait', t('making')));
        (async () => {
            C().setLocale(X.locale?.());
            const errors = [];
            if (art.type === 'xlsx') { const b = await self.CAMRA_OFFICE.readBook(art.code, tablesOf); out.replaceChildren(...b.errors.map((e) => el('p', 'dv-error', '⚠ ' + why(e))), workbook(b.sheets)); } else if (art.type === 'pptx') { const list = await slides(art.code, errors); out.replaceChildren(...errors.map((e) => el('p', 'dv-error', '⚠ ' + why(e))), ...list.map((s, i) => slide(s, i + 1, list.length))); } else {
                const node = await page(art.code, errors);
                node.classList.add('dv-page');
                out.replaceChildren(node);
                for (const d of node.querySelectorAll('.dv-chart')) { if (d._chart.title) d.append(el('strong', '', d._chart.title)); drawIn(d, d._chart, hint(d)); }
            }
        })().catch((e) => { out.replaceChildren(el('p', 'dv-wait', t(e?.code === 'empty' ? 'errEmptyFile' : 'errFileMade'))); console.error(e); });
        return out;
    }

    // ------------------------------------------------------------------ a chart in the text of an answer
    const done = new Map();                               // scope + block → numbers: an answer is drawn again many times while it is written
    function chart(code, open, said) {
        const box = el('figure', 'ch-box');
        if (open) { box.append(el('p', 'ch-wait', t('drawing'))); return box; }
        const key = X.scope?.() + '|' + code + '|' + (said ? said.length : '');
        C().setLocale(X.locale?.());
        if (done.has(key)) { fill(box, ...done.get(key)); return box; }
        box.append(el('p', 'ch-wait', t('drawing')));
        const work = async () => {
            let spec = {};
            try {
                spec = C().parse(code);
                const c = await C().resolve(spec, (n) => tablesOf(n, said));
                done.set(key, [c, spec]);
                if (done.size > 200) done.delete(done.keys().next().value);
                fill(box, c, spec);
            } catch (e) {
                box.replaceChildren(...(spec.title ? [el('strong', 'ch-title', spec.title)] : []), el('p', 'ch-wait', why(e)));
                if (e?.code === 'file' && !X.readonly) {
                    // the lines of a big file only are on the device that joined it
                    const pick = el('input');
                    pick.type = 'file'; pick.accept = '.csv,.tsv,.xlsx,.xlsm'; pick.hidden = true;
                    pick.addEventListener('change', async () => {
                        const f = pick.files[0];
                        if (!f) return;
                        try { const buf = await f.arrayBuffer(), read = await T().attach(f.name, buf); again.set(X.scope?.() + '|' + base(spec.file), read.tables); T().keep(read.id, f.name, buf, read.tables); box.dispatchEvent(new CustomEvent('camra-joined', { bubbles: true })); work(); } catch { X.toast(t('errRead', { x: f.name })); }
                    });
                    box.append(pick, button(t('join', { x: spec.file }), () => pick.click()));
                }
            }
        };
        box._again = work;
        work();
        return box;
    }
    // one file given back: every chart that waited for it is drawn
    if (self.document) document.addEventListener('camra-joined', (e) => { for (const b of document.querySelectorAll('.ch-box')) if (b !== e.target && b.querySelector('input[type=file]')) b._again?.(); });
    function fill(box, c, spec) {
        const bar = el('div', 'ch-bar'), body = el('div', 'ch-body'), can = C().drawable(c) || c.type === 'number';
        const show = (asChart) => {
            body.replaceChildren();
            if (asChart) drawIn(body, c, hint(body));
            else { const g = C().grid(c); body.append(g.node); if (g.hidden) body.append(el('p', 'ch-note', t('more', { n: g.hidden }))); }
        };
        if (C().drawable(c)) {
            const b = button(t('table'), () => { const on = b.getAttribute('aria-pressed') !== 'true'; b.setAttribute('aria-pressed', String(on)); show(!on); });
            b.setAttribute('aria-pressed', 'false');
            bar.append(b, button(t('image'), async () => { try { await X.save(fileName(c.title || t('chart'), 'png'), new Uint8Array(await (await C().png(c)).arrayBuffer()), MIME.png); } catch (e) { X.toast(t('errFileMade')); console.error(e); } }));
        }
        bar.append(button('Excel', async () => { try { await X.save(fileName(c.title || t('chart'), 'xlsx'), await self.CAMRA_OFFICE.chartBook(c), MIME.xlsx); } catch (e) { X.toast(t('errFileMade')); console.error(e); } }));
        if (X.ask && spec.file) bar.append(button(t('explain'), () => X.ask(t('explainText', { x: c.title || spec.file }) + '\n\n' + T().toCsv(C().rows(c, true).slice(0, 101)))));
        const notes = [c.note, c.more ? t('more', { n: c.more }) : '', spec.file ? t('source', { x: String(spec.file).split(/[\\/]/).pop() }) : ''].filter(Boolean);
        box.replaceChildren(...(c.title ? [el('figcaption', 'ch-title', c.title)] : []), body, ...(notes.length ? [el('p', 'ch-note', notes.join(' · '))] : []), bar);
        show(can);
    }

    // ------------------------------------------------------------------ copies that no longer need the file (public link, export)
    function still(c, spec) {
        if (c.head) return { type: 'table', title: c.title, note: c.note, columns: c.head, rows: C().rows(c).slice(1, 501) };
        if (c.type === 'scatter') return { type: 'scatter', title: c.title, note: c.note, xName: c.x, yName: c.y, series: c.series.map((s) => ({ name: s.name, points: s.points })) };
        return { type: c.type, title: c.title, note: c.note, stacked: c.stacked, xName: c.x, labels: c.names, series: c.series.map((s) => ({ name: s.name, unit: s.unit, values: s.values })), ...(spec.type === 'bar' && c.type === 'hbar' ? { type: 'hbar' } : {}) };
    }
    const RE_ANY = /(^|\n)([ \t]*(?:```|~~~)[ \t]*chart[^\n]*\n)([\s\S]*?)(\n[ \t]*(?:```|~~~)[ \t]*(?=\n|$))/g;
    async function freeze(text, said) {
        const s = String(text ?? ''), jobs = [];
        for (const m of s.matchAll(RE_ANY)) jobs.push((async () => { try { const spec = C().parse(m[3]); if (!spec.file) return m[0]; return m[1] + m[2] + JSON.stringify(still(await C().resolve(spec, (n) => tablesOf(n, said)), spec)) + m[4]; } catch { return m[0]; } })());
        const all = await Promise.all(jobs);
        let i = 0;
        return s.replace(RE_ANY, () => all[i++]);
    }
    // a chart in an exported conversation: its numbers when they are known, else its title
    async function flat(code, said) {
        let spec = {};
        try { spec = C().parse(code); return asTable(await C().resolve(spec, (n) => tablesOf(n, said))); } catch { return el('p', '', '📊 ' + (spec.title || '')); }
    }
    // the same in Markdown
    async function plain(text, said) {
        const cell = (x) => String(x ?? '').replace(/\|/g, '\\|').replace(/\s+/g, ' ');
        return (await Promise.all(C().split(text).map(async (p) => {
            if (p.chart === undefined) return p.text;
            const node = await flat(p.chart, said), x = node.querySelector?.('table'), title = node.querySelector?.('strong')?.textContent || (x ? '' : node.textContent);
            const rows = x ? [...x.rows].map((r) => '| ' + [...r.cells].map((c) => cell(c.textContent)).join(' | ') + ' |') : [];
            if (rows.length) rows.splice(1, 0, '|' + ' --- |'.repeat(x.rows[0].cells.length));
            return '\n' + [title && `**${title}**`, rows.join('\n')].filter(Boolean).join('\n\n') + '\n';
        }))).join('');
    }

    // ------------------------------------------------------------------ for the agent of the desktop app: exact summary and calculations
    async function analyze(name, buf, queries) {
        const tables = await T().open(name, buf), out = [];
        if (!queries?.length) out.push(...tables.slice(0, 12).map((x) => T().profile(x) + '\nPremières lignes :\n' + T().sampleOf(x, 8)));
        for (const q of (queries || []).slice(0, 12)) {
            try { const c = await C().resolve({ type: 'table', ...q, file: name }, async () => tables), list = C().rows(c, true), max = 200; out.push(`### ${c.title || 'Résultat'}\n${T().toCsv(list.slice(0, max + 1))}${list.length > max + 1 || c.more ? `\n… ${list.length - max - 1 > 0 ? list.length - max - 1 + (c.more || 0) : c.more} lignes de plus` : ''}`); } catch (e) { out.push(`### ${q?.title || 'Calcul'}\nErreur : ${e.code ? e.message : 'calcul impossible'}. Colonnes : ${tables.map((x) => x.columns.map((c) => c.name).join(', ')).join(' | ')}`); }
        }
        return out.join('\n\n');
    }

    self.CAMRA_DOCS = {
        TYPES: DOCS, isDoc: (type) => DOCS.includes(type), MIME, make, preview, download, chart, freeze, flat, plain, analyze, joined, why,
        attach(options) { X = options; for (const k of ['other', 'count', 'distinct', 'avg', 'median', 'min', 'max', 'stdev']) { const w = X.t('w.' + k); if (w && w !== 'w.' + k) T().words[k] = w; } C().setLocale(X.locale?.()); },
        // an answer as nodes: text by the page, charts here
        rich: (text, render, said) => C().split(text).map((p) => (p.chart === undefined ? render(p.text) : chart(p.chart, p.open, said))),
    };
})();
