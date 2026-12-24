/* CAMRA — edit a document, slides or a table of an artifact by hand (types docx, pdf, pptx, xlsx).
   What is edited is the text of the artifact (Markdown, or CSV sheets: artifact-calc.js), so its preview, its file and the next
   answer of the model follow. What was not touched is written back exactly as it was; charts and blocks of code are kept.
   Safe by construction: only DOM and text nodes, and what is pasted comes in as plain text.
   The same file is in camra-web (src/assets/) and camraclient (src/wwwroot/): change both.
   self.CAMRA_EDIT = { can(type), start(art, { t, confirm, changed }) → { el, code(), dirty(), focus() } } */
(() => {
    'use strict';
    const calc = () => self.CAMRA_CALC;
    function el(tag, cls, ...kids) {
        const e = document.createElement(tag);
        if (cls) e.className = cls;
        e.append(...kids);
        return e;
    }
    const NS = 'http://www.w3.org/2000/svg';
    const ICONS = {
        bold: 'M7 5h6a3.5 3.5 0 0 1 0 7H7zM7 12h7a3.5 3.5 0 0 1 0 7H7z', italic: 'M10 5h8M6 19h8M14 5l-4 14', list: 'M9 6h11M9 12h11M9 18h11M4.5 6h.01M4.5 12h.01M4.5 18h.01',
        num: 'M10 6h10M10 12h10M10 18h10M4 5l1.5-1v5M4 15.5c0-2 3-2 3 0 0 1-3 2-3 3.5h3', quote: 'M5 6v12M9 8h10M9 12h10M9 16h6', table: 'M4 5h16v14H4zM4 10h16M4 14.5h16M12 5v14',
        undo: 'M9 14l-4-4 4-4M5 10h9a5 5 0 0 1 0 10h-3', redo: 'M15 14l4-4-4-4M19 10h-9a5 5 0 0 0 0 10h3', row: 'M4 5h16v6H4zM12 14v6M9 17h6', col: 'M5 4h6v16H5zM14 12h6M17 9v6',
        delRow: 'M4 5h16v6H4zM9 17h6', delCol: 'M5 4h6v16H5zM14 12h6', up: 'M12 19V5M6 11l6-6 6 6', down: 'M12 5v14M6 13l6 6 6-6', del: 'M5 7h14M7 7l1 12h8l1-12M9 7V4h6v3', add: 'M12 5v14M5 12h14',
    };
    function tool(name, label, run) {
        const s = document.createElementNS(NS, 'svg');
        s.setAttribute('viewBox', '0 0 24 24');
        s.setAttribute('aria-hidden', 'true');
        s.appendChild(document.createElementNS(NS, 'path')).setAttribute('d', ICONS[name]);
        const b = el('button', 'art-btn', s);
        b.type = 'button';
        b.title = label;
        b.setAttribute('aria-label', label);
        b.addEventListener('mousedown', (e) => e.preventDefault());   // the text keeps its selection
        b.addEventListener('click', run);
        return b;
    }
    const FENCE = /^\s*(`{3,}|~{3,})\s*(\S*)/, LIST = /^(\s*)([-*+]|\d+[.)])\s+(.*)$/, RULE = /^\s*([-*_])(\s*\1){2,}\s*$/, HEAD = /^(#{1,6})\s+(.*)$/, ROW = /^\s*\|.*\|\s*$/;
    const cells = (l) => l.trim().replace(/^\||\|$/g, '').split(/(?<!\\)\|/).map((c) => c.trim());

    // ------------------------------------------------------------------ Markdown → page to edit
    // Markdown → [{ kind, lines }]: the blocks, in order
    function blocks(src) {
        const lines = String(src ?? '').replace(/\r\n?/g, '\n').split('\n'), out = [];
        const special = (i) => FENCE.test(lines[i]) || HEAD.test(lines[i]) || RULE.test(lines[i]) || LIST.test(lines[i]) || /^\s*>/.test(lines[i]) || (ROW.test(lines[i]) && /^\s*\|?\s*:?-{2,}/.test(lines[i + 1] || ''));
        for (let i = 0; i < lines.length;) {
            if (!lines[i].trim()) { i++; continue; }
            const from = i, fence = FENCE.exec(lines[i]);
            let kind = 'p';
            if (fence) {
                kind = 'kept';
                for (i++; i < lines.length; i++) { const x = lines[i].trim(); if (x.length >= fence[1].length && x === fence[1][0].repeat(x.length)) break; }
                i++;
            } else if (HEAD.test(lines[i])) { kind = 'head'; i++; }
            else if (RULE.test(lines[i])) { kind = 'rule'; i++; }
            else if (/^\s*>/.test(lines[i])) { kind = 'quote'; while (i < lines.length && /^\s*>/.test(lines[i])) i++; }
            else if (LIST.test(lines[i])) { kind = 'list'; while (i < lines.length && (LIST.test(lines[i]) || /^\s+\S/.test(lines[i])) && !FENCE.test(lines[i])) i++; }
            else if (special(i)) { kind = 'table'; while (i < lines.length && ROW.test(lines[i])) i++; }
            else { i++; while (i < lines.length && lines[i].trim() && !special(i)) i++; }
            if (kind === 'p' && lines.slice(from, i).some((l) => /!\[[^\]]*\]\([^)]*\)/.test(l))) kind = 'kept';     // a picture
            out.push({ kind, lines: lines.slice(from, i) });
        }
        return out;
    }
    // the same marks as files.js, which draws the preview and the file
    const RE_INLINE = /\\([\\`*_{}[\]()#+.!|~>-])|(`+)([\s\S]*?[^`])\2(?!`)|\*\*\*([^*]+)\*\*\*|\*\*((?:[^*]|\*(?!\*))+)\*\*|__([^_]+)__|~~([^~]+)~~|\*([^*\s](?:[^*]*[^*\s])?)\*|(?<![\wÀ-ÿ])_([^_\s](?:[^_]*[^_\s])?)_(?![\wÀ-ÿ])|\[([^\]]+)\]\(([^)\s]+)\)|<br\s*\/?>|\n/g;
    function inline(text, parent) {
        let last = 0;
        for (const m of text.matchAll(RE_INLINE)) {
            if (m.index > last) parent.append(text.slice(last, m.index));
            last = m.index + m[0].length;
            const [, plain, , code, both, b1, b2, s, i1, i2, label, url] = m, add = (tag, x) => inline(x, parent.appendChild(el(tag)));
            if (plain) parent.append(plain);
            else if (code) parent.append(el('code', '', code.trim() || code));
            else if (both) inline(both, parent.appendChild(el('strong')).appendChild(el('em')));
            else if (b1 || b2) add('strong', b1 || b2);
            else if (s) add('s', s);
            else if (i1 || i2) add('em', i1 || i2);
            else if (label) { const a = parent.appendChild(el('span', 'ed-link')); a.dataset.url = url; a.title = url; inline(label, a); }
            else parent.append(el('br'));
        }
        if (last < text.length) parent.append(text.slice(last));
        return parent;
    }
    const filled = (e) => { if (!e.childNodes.length) e.append(el('br')); return e; };
    function list(lines) {
        const root = document.createDocumentFragment(), stack = [];
        for (const l of lines) {
            const m = LIST.exec(l);
            if (!m) { const li = stack.at(-1)?.list.lastElementChild; if (li) { li.append(' '); inline(l.trim(), li); } continue; }
            const deep = m[1].replace(/\t/g, '    ').length, tag = /\d/.test(m[2]) ? 'ol' : 'ul';
            while (stack.length && stack.at(-1).deep > deep) stack.pop();
            let top = stack.at(-1);
            if (!top || top.deep + 1 < deep || (top.deep === deep && top.list.localName !== tag && stack.length > 1)) {
                const list = el(tag);
                if (tag === 'ol') list.start = parseInt(m[2], 10);
                if (top) (top.list.lastElementChild || top.list).append(list); else root.append(list);
                stack.push(top = { deep, list });
            }
            top.list.append(filled(inline(m[3], el('li'))));
        }
        return root;
    }
    function build(b, t) {
        const text = b.lines.join('\n');
        if (b.kind === 'head') { const m = HEAD.exec(text); return filled(inline(m[2], el('h' + m[1].length))); }
        if (b.kind === 'rule') return el('hr');
        if (b.kind === 'quote') return filled(inline(b.lines.map((l) => l.replace(/^\s*>\s?/, '')).join('\n'), el('blockquote')));
        if (b.kind === 'list') return list(b.lines);
        if (b.kind === 'table') {
            const table = el('table'), align = cells(b.lines[1]).map((c) => (/^:.*:$/.test(c) ? 'center' : /:$/.test(c) ? 'right' : ''));
            b.lines.forEach((l, i) => { if (i !== 1) table.append(el('tr', '', ...cells(l).map((c, n) => { const e = filled(inline(c, el(i ? 'td' : 'th'))); if (align[n]) e.dataset.align = align[n]; return e; }))); });
            return table;
        }
        if (b.kind === 'kept') {
            const chart = /^\s*[`~]{3,}\s*chart\b/i.test(text), e = el('div', 'ed-kept', el('strong', '', t(chart ? 'edChart' : 'edKept')), el('pre', '', text));
            e.contentEditable = 'false';
            e.dataset.src = text;
            return e;
        }
        return filled(inline(text, el('p')));
    }

    // ------------------------------------------------------------------ page → Markdown
    const MARK = { B: '**', STRONG: '**', I: '*', EM: '*', S: '~~', STRIKE: '~~', DEL: '~~' };
    const BLOCK = /^(?:P|DIV|H[1-6]|UL|OL|BLOCKQUOTE|TABLE|HR|PRE)$/;
    // what is typed is text: a star stays a star
    const plain = (s) => s.replace(/[\\`*]|~~|(?<![\wÀ-ÿ])_|_(?![\wÀ-ÿ])|\[(?=[^\]]*\]\()/g, '\\$&');
    const start = (s) => s.split('\n').map((l) => l.replace(/^(#{1,6}\s|>|[-+]\s|-{3,}$|\|)/, '\\$1').replace(/^(\d+)([.)]\s)/, '$1\\$2')).join('\n');
    function words(node, inside = []) {
        let out = '';
        for (const n of node.childNodes) {
            if (n.nodeType === 3) { out += plain(n.data.replace(/\u00a0/g, ' ').replace(/[\n\t]+/g, ' ')); continue; }
            if (n.nodeType !== 1) continue;
            if (n.nodeName === 'BR') { out += '\n'; continue; }
            if (n.nodeName === 'CODE') { const v = n.textContent; if (v) out += v.includes('`') ? '`` ' + v + ' ``' : '`' + v + '`'; continue; }
            const mark = MARK[n.nodeName], v = words(n, mark ? [...inside, mark] : inside);
            if (n.dataset.url) out += v.trim() ? `[${v}](${n.dataset.url})` : v;
            else if (!mark || inside.includes(mark) || !v.trim()) out += v;
            else out += v.replace(/^(\s*)([\s\S]*?)(\s*)$/, (_, a, x, z) => a + x.split('\n').map((l) => (l.trim() ? mark + l + mark : l)).join('\n') + z);   // "** x **" would not be bold
        }
        return out;
    }
    const line = (e) => words(e).replace(/\n+$/, '').trim();
    function items(list, deep) {
        const out = [];
        let n = list.start || 1;
        for (const li of list.children) {
            if (/^[UO]L$/.test(li.nodeName)) { out.push(...items(li, deep + 1)); continue; }     // what some browsers make of a sub-list
            const own = li.cloneNode(true), inner = [...li.children].filter((x) => /^[UO]L$/.test(x.nodeName));
            own.querySelectorAll('ul,ol').forEach((x) => x.remove());
            const text = line(own).replace(/\s*\n\s*/g, ' ');
            if (text || !inner.length) out.push('   '.repeat(deep) + (list.nodeName === 'OL' ? n++ + '. ' : '- ') + text);
            for (const x of inner) out.push(...items(x, deep + 1));
        }
        return out.filter((l) => !/^\s*(?:-|\d+\.)\s*$/.test(l));
    }
    function grid(table) {
        const rows = [...table.rows].map((r) => [...r.cells].map((c) => line(c).replace(/\n/g, ' ').replace(/\|/g, '\\|')));
        const width = Math.max(1, ...rows.map((r) => r.length)), full = rows.map((r) => '| ' + Array.from({ length: width }, (_, i) => r[i] || ' ').join(' | ') + ' |');
        const align = Array.from({ length: width }, (_, i) => ({ center: ':---:', right: '---:' })[table.rows[0]?.cells[i]?.dataset.align] || '---');
        full.splice(1, 0, '| ' + align.join(' | ') + ' |');
        return full.join('\n');
    }
    function markdown(page, known) {
        const out = [];
        let loose = null;                      // text and inline elements directly in the page
        const put = (text) => { if (text.trim()) out.push(text); };
        const end = () => { if (loose) put(start(line(loose))); loose = null; };
        const visit = (n) => {
            if (n.nodeType !== 1 || !BLOCK.test(n.nodeName)) { (loose ||= el('p')).append(n.cloneNode(true)); return; }
            end();
            const k = known.get(n);
            if (k && k.html === n.outerHTML) { if (k.src) out.push(k.src); return; }
            if (n.dataset.src != null) out.push(n.dataset.src);
            else if (n.nodeName === 'HR') out.push('---');
            else if (/^[UO]L$/.test(n.nodeName)) put(items(n, 0).join('\n'));
            else if (n.nodeName === 'TABLE') out.push(grid(n));
            else if ([...n.children].some((x) => BLOCK.test(x.nodeName)) && n.nodeName !== 'BLOCKQUOTE') { n.childNodes.forEach(visit); end(); }
            else if (n.nodeName === 'BLOCKQUOTE') { const inner = [...n.children].some((x) => BLOCK.test(x.nodeName)) ? markdown(n, known) : line(n); if (inner.trim()) out.push(inner.split('\n').map((l) => ('> ' + l).trimEnd()).join('\n')); }
            else if (/^H\d$/.test(n.nodeName)) { const x = line(n).replace(/\s*\n\s*/g, ' '); if (x) out.push('#'.repeat(Number(n.nodeName[1])) + ' ' + x.replace(/^\*\*([^*]+)\*\*$/, '$1')); }
            else put(start(line(n)));
        };
        page.childNodes.forEach(visit);
        end();
        return out.join('\n\n');
    }

    // one page of text: { el, code() }
    function text(src, t, changed) {
        const page = el('div', 'ed-page'), known = new WeakMap();
        page.contentEditable = 'true';
        page.spellcheck = true;
        page.setAttribute('role', 'textbox');
        page.setAttribute('aria-multiline', 'true');
        for (const b of blocks(src)) {
            const made = build(b, t), nodes = made.nodeType === 11 ? [...made.childNodes] : [made];
            page.append(...nodes);
            nodes.forEach((n, i) => known.set(n, { src: i ? '' : b.lines.join('\n'), html: n.outerHTML }));
            // a list that changes of kind on the way is two elements for one text: they are written again together
            if (nodes.length > 1) nodes.forEach((n) => known.delete(n));
        }
        if (!page.childNodes.length) page.append(filled(el('p')));
        let touched = false;
        page.addEventListener('input', () => { touched = true; if (!page.childNodes.length) page.append(filled(el('p'))); changed(); });
        page.addEventListener('paste', (e) => {
            e.preventDefault();
            const v = e.clipboardData.getData('text/plain').replace(/\r\n?/g, '\n');
            document.execCommand('insertText', false, inCell() ? v.replace(/\s*\n\s*/g, ' ') : v);
        });
        page.addEventListener('drop', (e) => e.preventDefault());
        const at = (sel) => { const n = getSelection().anchorNode, e = n && (n.nodeType === 1 ? n : n.parentElement)?.closest(sel); return e && page.contains(e) ? e : null; };
        const inCell = () => at('td,th');
        page.addEventListener('keydown', (e) => {
            const cell = inCell();
            if (cell && e.key === 'Enter') { e.preventDefault(); document.execCommand('insertLineBreak'); }
            if (cell && e.key === 'Tab') {
                const all = [...cell.closest('table').querySelectorAll('td,th')], next = all[all.indexOf(cell) + (e.shiftKey ? -1 : 1)];
                e.preventDefault();
                if (next) getSelection().selectAllChildren(next); else if (!e.shiftKey) row(1);
            }
        });
        const touch = () => { touched = true; changed(); };
        function row(add) {
            const cell = inCell(), tr = cell?.closest('tr');
            if (!tr) return;
            if (add > 0) { const r = el('tr', '', ...[...tr.cells].map(() => filled(el('td')))); tr.after(r); getSelection().collapse(r.cells[0], 0); }
            else if (tr.parentElement.closest('table').rows.length > 1) { if (tr.rowIndex) tr.remove(); } else tr.closest('table').remove();
            touch();
        }
        function col(add) {
            const cell = inCell(), n = cell?.cellIndex, table = cell?.closest('table');
            if (!table) return;
            for (const r of [...table.rows]) { const c = r.cells[n]; if (!c) continue; if (add > 0) c.after(filled(el(c.localName))); else if (r.cells.length > 1) c.remove(); }
            touch();
        }
        function table() {
            const make = (tag) => el('tr', '', ...[0, 1, 2].map(() => filled(el(tag)))), e = el('table', '', make('th'), make('td'), make('td'));
            const sel = getSelection(), n = sel.anchorNode && page.contains(sel.anchorNode) ? sel.anchorNode : null;
            let top = n;
            while (top && top.parentNode !== page && top !== page) top = top.parentNode;
            if (top && top !== page) top.after(e); else page.append(e);
            if (!e.nextSibling) e.after(filled(el('p')));
            sel.collapse(e.rows[0].cells[0], 0);
            touch();
        }
        return { el: page, at, row, col, table, code: () => (touched ? markdown(page, known) : src), empty: () => !page.textContent.trim() && !page.querySelector('.ed-kept,table,hr') };
    }
    // The buttons above one or several pages of text. page() → the one being written in
    function textTools(t, page) {
        const run = (cmd, value) => { const p = page(); if (!p) return; if (!p.el.contains(getSelection().anchorNode)) p.el.focus(); document.execCommand('styleWithCSS', false, false); document.execCommand('defaultParagraphSeparator', false, 'p'); document.execCommand(cmd, false, value); };
        const style = el('select', 'art-pick', ...[['p', 'edText'], ['h1', 'edTitle'], ['h2', 'edSub'], ['h3', 'edSub2']].map(([v, k]) => { const o = el('option', '', t(k)); o.value = v; return o; }));
        style.setAttribute('aria-label', t('edStyle'));
        let range = null;                     // the list takes the focus: the selection comes back before the change
        style.addEventListener('mousedown', () => { const s = getSelection(); range = s.rangeCount ? s.getRangeAt(0).cloneRange() : null; });
        style.addEventListener('change', () => { const p = page(); if (p && range && p.el.contains(range.startContainer)) { p.el.focus(); const s = getSelection(); s.removeAllRanges(); s.addRange(range); } run('formatBlock', '<' + style.value + '>'); });
        const quote = () => run('formatBlock', page()?.at('blockquote') ? '<p>' : '<blockquote>');
        const inTable = [tool('row', t('edRow'), () => page()?.row(1)), tool('delRow', t('edDelRow'), () => page()?.row(-1)), tool('col', t('edCol'), () => page()?.col(1)), tool('delCol', t('edDelCol'), () => page()?.col(-1))];
        const bar = el('div', 'ed-tools', style, tool('bold', t('edBold'), () => run('bold')), tool('italic', t('edItalic'), () => run('italic')), tool('list', t('edList'), () => run('insertUnorderedList')),
            tool('num', t('edNum'), () => run('insertOrderedList')), tool('quote', t('edQuote'), quote), tool('table', t('edTable'), () => page()?.table()), ...inTable, tool('undo', t('edUndo'), () => run('undo')), tool('redo', t('edRedo'), () => run('redo')));
        const sync = () => {
            if (!bar.isConnected) return document.removeEventListener('selectionchange', sync);
            const p = page();
            if (!p || document.activeElement === style) return;
            const cell = p.at('td,th');
            for (const b of inTable) b.hidden = !cell;
            style.value = p.at('h1,h2,h3')?.localName || 'p';
        };
        for (const b of inTable) b.hidden = true;
        document.addEventListener('selectionchange', sync);
        return bar;
    }

    function docEditor(art, X) {
        const p = text(art.code, X.t, X.changed);
        p.el.setAttribute('aria-label', art.title);
        return { el: el('div', 'ed', textTools(X.t, () => p), el('div', 'ed-scroll', p.el)), code: p.code, focus: () => p.el.focus() };
    }

    // ------------------------------------------------------------------ slides: one page of text each, "---" between two
    function split(src) {
        const out = [[]];
        let fence = null;
        for (const l of String(src ?? '').replace(/\r\n?/g, '\n').split('\n')) {
            const x = l.trim(), m = FENCE.exec(l);
            if (fence) { if (x.length >= fence.length && x === fence[0].repeat(x.length)) fence = null; } else if (m) fence = m[1];
            else if (/^-{3,}$/.test(x)) { out.push([]); continue; }
            out[out.length - 1].push(l);
        }
        const list = out.map((l) => l.join('\n').trim());
        return list.length === 1 ? list[0].split(/\n(?=#{1,2} )/).map((s) => s.trim()) : list;      // without any "---", a slide at each title (files.js)
    }
    function slidesEditor(art, X) {
        const { t } = X, box = el('div', 'ed-scroll');
        let pages = [], now = null, moved = false;
        const make = (src) => {
            const p = text(src, t, X.changed);
            p.el.addEventListener('focusin', () => { now = p; });
            return p;
        };
        function draw() {
            box.replaceChildren(...pages.map((p, i) => {
                p.el.setAttribute('aria-label', t('edSlide', { n: i + 1 }));
                const up = tool('up', t('edUp'), () => move(i, -1)), down = tool('down', t('edDown'), () => move(i, 1)), del = tool('del', t('edDelSlide'), () => remove(i));
                up.disabled = !i; down.disabled = i === pages.length - 1; del.disabled = pages.length < 2;
                return el('section', 'ed-slide', el('header', '', el('span', '', t('edSlide', { n: i + 1 })), up, down, tool('add', t('edAddSlide'), () => add(i + 1)), del), p.el);
            }));
        }
        const done = (i) => { moved = true; draw(); X.changed(); now = pages[i]; box.children[i].scrollIntoView({ block: 'nearest' }); pages[i].el.focus({ preventScroll: true }); };
        const move = (i, by) => { pages.splice(i + by, 0, pages.splice(i, 1)[0]); done(i + by); };
        const add = (i) => { pages.splice(i, 0, make('## ' + t('edTitle'))); done(i); };
        const remove = async (i) => { if (!pages[i].empty() && !(await X.confirm(t('edDelSlideAsk', { n: i + 1 })))) return; pages.splice(i, 1); done(Math.min(i, pages.length - 1)); };
        pages = split(art.code).map(make);
        now = pages[0];
        draw();
        const parts = () => pages.map((p) => p.code().trim());
        return { el: el('div', 'ed', textTools(t, () => now), box), focus: () => now.el.focus(),
            code: () => (moved || parts().join('\n---\n') !== split(art.code).join('\n---\n') ? parts().join('\n\n---\n\n') : art.code) };
    }

    // ------------------------------------------------------------------ tables
    const BATCH = 300, MAX_COLS = 200;
    function sheetEditor(art, X) {
        const { t } = X, C = calc();
        let sheets = C.read(art.code), on = 0, sel = { r: 0, c: 0, r2: 0, c2: 0 }, shown = BATCH, done = [], undone = [], values = null, typing = null;
        const cur = () => sheets[on], raw = (r, c) => cur().rows[r]?.[c] ?? '';
        const width = () => cur().rows.reduce((n, r) => Math.max(n, r.length), 0);
        const table = el('table', 'ed-grid'), wrap = el('div', 'ed-scroll ed-cells', table), tabs = el('div', 'ed-tabs'), note = el('p', 'ed-note');
        const ref = el('span', 'ed-ref'), bar = el('input', 'ed-bar'), more = el('button', 'art-fix', t('edMore'));
        table.tabIndex = 0;
        table.setAttribute('role', 'grid');
        bar.setAttribute('aria-label', t('edCell'));
        bar.autocomplete = 'off'; bar.spellcheck = false; bar.enterKeyHint = 'done';
        more.type = 'button';
        more.addEventListener('click', () => { shown += BATCH; draw(); });

        const copy = () => sheets.map((s) => ({ ...s, rows: s.rows.map((r) => [...r]) }));
        const keep = () => { done.push({ sheets: copy(), on }); if (done.length > 100) done.shift(); undone = []; };
        const back = (from, to) => { stop(); const x = from.pop(); if (!x) return; to.push({ sheets: copy(), on }); ({ sheets, on } = x); draw(); X.changed(); };
        const box = () => ({ r1: Math.min(sel.r, sel.r2), r2: Math.max(sel.r, sel.r2), c1: Math.min(sel.c, sel.c2), c2: Math.max(sel.c, sel.c2) });
        function set(r, c, v) {
            const rows = cur().rows;
            if (!v && !rows[r]?.[c]) return;
            while (rows.length <= r) rows.push([]);
            while (rows[r].length <= c) rows[r].push('');
            rows[r][c] = v;
        }
        const cellAt = (r, c) => table.tBodies[0]?.rows[r]?.cells[c + 1];

        const size = () => ({ rows: Math.min(shown, Math.max(cur().rows.length + 5, 20)), cols: Math.min(MAX_COLS, Math.max(width() + 2, 8)) });
        function draw() {
            typing = null;
            const { rows, cols } = size(), head = el('tr', '', el('th')), body = el('tbody');
            for (let c = 0; c < cols; c++) { const h = el('th', '', C.colName(c)); h.dataset.c = c; head.append(h); }
            for (let r = 0; r < rows; r++) {
                const n = el('th', '', String(r + 1)), tr = el('tr', '', n);
                n.dataset.r = r;
                for (let c = 0; c < cols; c++) tr.append(el('td'));
                body.append(tr);
            }
            table.replaceChildren(el('thead', '', head), body);
            more.hidden = cur().rows.length <= shown;
            table.after(more);
            tabs.replaceChildren(...sheets.map((s, i) => {
                const b = el('button', 'art-tab', s.name || t('edSheetN', { n: i + 1 }));
                b.type = 'button';
                b.setAttribute('aria-pressed', String(i === on));
                b.addEventListener('click', () => { stop(); on = i; shown = BATCH; sel = { r: 0, c: 0, r2: 0, c2: 0 }; draw(); wrap.scrollTo(0, 0); });
                return b;
            }), tool('add', t('edSheet'), addSheet));
            const kept = cur().blocks.length;
            note.hidden = !kept;
            note.textContent = kept ? t('edBlocks', { n: kept }) : '';
            fill();
            select();
        }
        function fill() {
            const book = values = C.book(sheets);
            [...table.tBodies[0].rows].forEach((tr, r) => { for (let c = 0; c < tr.cells.length - 1; c++) {
                const v = book.get(on, r, c), td = tr.cells[c + 1], s = C.show(v);
                if (td.textContent !== s) td.textContent = s;
                td.className = v?.e ? 'is-err' : typeof v?.v === 'number' ? 'is-num' : '';
            } });
        }
        let marked = [];
        function select(scroll) {
            const b = box();
            for (const x of marked) { x.classList.remove('is-sel', 'is-cur'); x.removeAttribute('aria-selected'); }
            marked = [];
            for (let r = b.r1; r <= b.r2; r++) for (let c = b.c1; c <= b.c2; c++) { const td = cellAt(r, c); if (!td) continue; td.classList.add('is-sel'); td.setAttribute('aria-selected', 'true'); marked.push(td); }
            const td = cellAt(sel.r, sel.c);
            td?.classList.add('is-cur');
            const many = b.r1 !== b.r2 || b.c1 !== b.c2;
            ref.textContent = C.colName(b.c1) + (b.r1 + 1) + (many ? ':' + C.colName(b.c2) + (b.r2 + 1) : '');
            if (document.activeElement !== bar) bar.value = raw(sel.r, sel.c);
            if (scroll) cellAt(sel.r2, sel.c2)?.scrollIntoView({ block: 'nearest', inline: 'nearest' });
        }
        function go(r, c, extend) {
            const s = size();
            r = Math.max(0, Math.min(s.rows - 1, r)); c = Math.max(0, Math.min(s.cols - 1, c));
            sel = extend ? { ...sel, r2: r, c2: c } : { r, c, r2: r, c2: c };
            select(true);
        }
        // the table grows when the last rows or columns are used
        function changed() {
            const s = size(), rows = table.tBodies[0].rows.length, cols = table.tHead.rows[0].cells.length - 1;
            if (s.rows !== rows || s.cols !== cols) draw(); else { fill(); select(); }
            X.changed();
        }
        function write(r, c, v) { if (v === raw(r, c)) return; keep(); set(r, c, v); changed(); }

        // typing in a cell
        function type(first) {
            const td = cellAt(sel.r, sel.c);
            if (!td || typing) return;
            sel = { ...sel, r2: sel.r, c2: sel.c };
            const input = el('input', 'ed-in');
            input.value = first ?? raw(sel.r, sel.c);
            input.setAttribute('aria-label', ref.textContent);
            typing = { input, r: sel.r, c: sel.c };
            td.replaceChildren(input);
            input.focus();
            input.addEventListener('input', () => { bar.value = input.value; });
            input.addEventListener('blur', () => { if (typing?.input === input) stop(); });
            input.addEventListener('keydown', (e) => {
                e.stopPropagation();
                if (e.isComposing) return;
                const by = { Enter: [e.shiftKey ? -1 : 1, 0], Tab: [0, e.shiftKey ? -1 : 1], ...(first != null ? { ArrowUp: [-1, 0], ArrowDown: [1, 0] } : {}) }[e.key];
                if (e.key === 'Escape') { typing = null; fill(); select(); table.focus({ preventScroll: true }); }
                else if (by) { e.preventDefault(); const { r, c } = typing; stop(); table.focus({ preventScroll: true }); go(r + by[0], c + by[1]); }
            });
        }
        function stop() {
            if (!typing) return;
            const { input, r, c } = typing;
            typing = null;
            if (input.value === raw(r, c)) { fill(); select(); } else write(r, c, input.value);
        }
        bar.addEventListener('keydown', (e) => {
            if (e.isComposing || !['Enter', 'Escape', 'Tab'].includes(e.key)) return;
            e.preventDefault();
            e.stopPropagation();
            if (e.key === 'Escape') bar.value = raw(sel.r, sel.c);
            const { r, c } = sel, v = bar.value;
            table.focus({ preventScroll: true });
            write(r, c, v);
            if (e.key !== 'Escape') go(r + (e.key === 'Enter' ? 1 : 0), c + (e.key === 'Tab' ? 1 : 0));
        });
        bar.addEventListener('blur', () => { if (bar.value !== raw(sel.r, sel.c)) write(sel.r, sel.c, bar.value); });

        table.addEventListener('keydown', (e) => {
            if (typing || e.isComposing) return;
            const ctrl = e.ctrlKey || e.metaKey, by = { ArrowUp: [-1, 0], ArrowDown: [1, 0], ArrowLeft: [0, -1], ArrowRight: [0, 1], PageUp: [-15, 0], PageDown: [15, 0] }[e.key];
            if (ctrl && !e.altKey && /^[zy]$/i.test(e.key)) { e.preventDefault(); if (e.key.toLowerCase() === 'y' || e.shiftKey) back(undone, done); else back(done, undone); }
            else if (ctrl && !e.altKey && /^a$/i.test(e.key)) { e.preventDefault(); sel = { r: 0, c: 0, r2: Math.max(0, Math.min(shown, cur().rows.length) - 1), c2: Math.max(0, width() - 1) }; select(); }
            else if (by) { e.preventDefault(); if (e.shiftKey) go(sel.r2 + by[0], sel.c2 + by[1], true); else go(sel.r + by[0], sel.c + by[1]); }
            else if (e.key === 'Home') { e.preventDefault(); go(ctrl ? 0 : sel.r, 0); }
            else if (e.key === 'Tab' && !(e.shiftKey && !sel.c)) { e.preventDefault(); go(sel.r, sel.c + (e.shiftKey ? -1 : 1)); }
            else if (e.key === 'Enter' || e.key === 'F2') { e.preventDefault(); type(); }
            else if (e.key === 'Delete' || e.key === 'Backspace') { e.preventDefault(); clear(); }
            else if (e.key.length === 1 && (!ctrl || e.altKey)) { e.preventDefault(); type(e.key); }     // AltGr gives Ctrl + Alt
        });
        function clear() { const b = box(); keep(); for (let r = b.r1; r <= b.r2; r++) for (let c = b.c1; c <= b.c2; c++) if (raw(r, c)) set(r, c, ''); changed(); }
        const quote = (v) => (/[\t\n"]/.test(v) ? '"' + v.replace(/"/g, '""') + '"' : v);
        const onCopy = (cut) => (e) => {
            if (typing) return;
            e.preventDefault();
            const b = box(), rows = [];
            for (let r = b.r1; r <= b.r2; r++) { const row = []; for (let c = b.c1; c <= b.c2; c++) row.push(quote(C.show(values.get(on, r, c)))); rows.push(row.join('\t')); }
            e.clipboardData.setData('text/plain', rows.join('\n'));
            if (cut) clear();
        };
        table.addEventListener('copy', onCopy(false));
        table.addEventListener('cut', onCopy(true));
        table.addEventListener('paste', (e) => {
            if (typing) return;
            e.preventDefault();
            const v = e.clipboardData.getData('text/plain').replace(/\r\n?/g, '\n').replace(/\n$/, ''), rows = [[]];
            for (const m of v.matchAll(/(?:"((?:[^"]|"")*)"(?=\t|\n|$)|([^\t\n]*))(\t|\n|$)/g)) {
                rows.at(-1).push(m[1] != null ? m[1].replace(/""/g, '"') : m[2]);
                if (m[3] === '\n') rows.push([]);
                if (!m[3]) break;
            }
            const b = box();
            keep();
            rows.forEach((r, y) => r.forEach((x, i) => { if (b.c1 + i < MAX_COLS) set(b.r1 + y, b.c1 + i, x); }));
            sel = { r: b.r1, c: b.c1, r2: b.r1 + rows.length - 1, c2: Math.min(MAX_COLS, b.c1 + Math.max(...rows.map((r) => r.length))) - 1 };
            changed();
        });

        // mouse and finger: a cell, a range, a whole row or column; a second tap on the cell types in it
        const spot = (target) => { const td = target.closest?.('td'); return td && table.contains(td) ? { r: td.parentElement.sectionRowIndex, c: td.cellIndex - 1 } : null; };
        let drag = false;
        table.addEventListener('pointerdown', (e) => {
            if (e.target.closest('.ed-in')) return;
            const p = spot(e.target), h = e.target.closest('th');
            if (document.activeElement === bar) bar.blur();
            stop();
            if (h?.dataset.r) { sel = { r: Number(h.dataset.r), r2: Number(h.dataset.r), c: 0, c2: size().cols - 1 }; select(); }
            else if (h?.dataset.c) { sel = { c: Number(h.dataset.c), c2: Number(h.dataset.c), r: 0, r2: size().rows - 1 }; select(); }
            else if (p && e.pointerType === 'mouse') { drag = true; if (e.shiftKey) sel = { ...sel, r2: p.r, c2: p.c }; else sel = { ...p, r2: p.r, c2: p.c }; select(); }
        });
        table.addEventListener('pointerover', (e) => { const p = drag && e.buttons ? spot(e.target) : null; if (p) { sel = { ...sel, r2: p.r, c2: p.c }; select(); } });
        addEventListener('pointerup', () => { drag = false; });
        table.addEventListener('click', (e) => {
            const p = spot(e.target);
            if (!p || typing || e.pointerType === 'mouse') return;
            if (p.r === sel.r && p.c === sel.c && sel.r === sel.r2 && sel.c === sel.c2 && marked.length && table.contains(document.activeElement)) return type();
            sel = { ...p, r2: p.r, c2: p.c };
            select();
            table.focus({ preventScroll: true });
        });
        table.addEventListener('dblclick', (e) => { if (spot(e.target)) type(); });

        // rows and columns: the formulas follow
        function shift(axis, at, count) {
            const name = cur().name;
            for (const s of sheets) for (const r of s.rows) for (let c = 0; c < r.length; c++) if (r[c][0] === '=') r[c] = C.shift(r[c], s.name, name, axis, at, count);
        }
        function line(axis, add) {
            stop();
            const b = box(), at = axis === 'row' ? (add ? b.r2 + 1 : b.r1) : (add ? b.c2 + 1 : b.c1), n = axis === 'row' ? b.r2 - b.r1 + 1 : b.c2 - b.c1 + 1, rows = cur().rows;
            keep();
            if (axis === 'row') { if (!add) rows.splice(at, n); else if (at < rows.length) rows.splice(at, 0, []); }
            else for (const r of rows) { if (!add) r.splice(at, n); else if (at < r.length) r.splice(at, 0, ''); }
            shift(axis, at, add ? 1 : -n);
            sel = axis === 'row' ? { r: at, r2: at, c: b.c1, c2: b.c1 } : { r: b.r1, r2: b.r1, c: at, c2: at };
            draw();
            X.changed();
            go(sel.r, sel.c);
            table.focus({ preventScroll: true });
        }
        function addSheet() {
            stop();
            keep();
            sheets[0].name ||= t('edSheetN', { n: 1 });
            const names = new Set(sheets.map((s) => (s.name || '').toLowerCase()));
            let n = sheets.length + 1;
            while (names.has(t('edSheetN', { n }).toLowerCase())) n++;
            sheets.push({ name: t('edSheetN', { n }), rows: [], blocks: [], src: '', was: '[]' });
            on = sheets.length - 1;
            sel = { r: 0, c: 0, r2: 0, c2: 0 };
            draw();
            X.changed();
        }
        const tools = el('div', 'ed-tools', tool('undo', t('edUndo'), () => back(done, undone)), tool('redo', t('edRedo'), () => back(undone, done)), tool('row', t('edRow'), () => line('row', true)), tool('delRow', t('edDelRow'), () => line('row', false)),
            tool('col', t('edCol'), () => line('col', true)), tool('delCol', t('edDelCol'), () => line('col', false)));
        draw();
        const same = C.write(C.read(art.code));
        return { el: el('div', 'ed', tools, el('div', 'ed-formula', ref, bar), wrap, note, tabs), focus: () => table.focus({ preventScroll: true }),
            code: () => { if (typing) stop(); else if (document.activeElement === bar) bar.blur(); const v = C.write(sheets); return v === same ? art.code : v; } };
    }

    const KINDS = { docx: docEditor, pdf: docEditor, pptx: slidesEditor, xlsx: sheetEditor };
    self.CAMRA_EDIT = {
        can: (type) => Object.hasOwn(KINDS, type),
        start(art, options) {
            let touched = false;
            const e = KINDS[art.type](art, { ...options, changed: () => { touched = true; options.changed?.(); } });
            return { ...e, dirty: () => touched && e.code() !== art.code };
        },
    };
})();
