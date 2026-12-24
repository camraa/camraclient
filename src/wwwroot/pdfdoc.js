/* CAMRA — a document as a PDF file, written here without any library or server: selectable text, links, tables, charts as drawings.
   The fonts (fonts/doc/) are put in the file; Chinese, Japanese and Korean use the ones every PDF reader brings.
   The same file in Camra Web (src/assets/) and in the desktop app (src/wwwroot/): change both. Uses charts.js.
   self.CAMRA_PDF.build(title, blocks, { font, lang }) → Uint8Array. blocks: see flow() in files.js. font(name) → ArrayBuffer of a .ttf */
(() => {
    'use strict';
    const FACES = { '': 'sans-regular', b: 'sans-bold', i: 'sans-italic', bi: 'sans-bold-italic', m: 'mono-regular' };
    const PW = 595.28, PH = 841.89, MX = 58, TOP = 62, BOTTOM = 62, WIDE = PW - 2 * MX;
    const INK = '#1d1b26', SOFT = '#5d5a6b', VIOLET = '#5b3fd0';
    const SWAP = { '☐': '□', '☑': '■', '✓': '√', '✔': '√', '✅': '√', '❌': '×', '✗': '×', '\t': '    ', '\u00ad': '', '\u200b': '', '\ufe0f': '', '\u2009': ' ', '\u200a': ' ', '\u2003': ' ', '\u2002': ' ', '⚠': '!', '★': '•', '⭐': '•', '➡': '→', '‑': '-' };
    const hex = (n) => n.toString(16).padStart(4, '0'), r2 = (n) => String(Math.round(n * 100) / 100);
    const rgb = (h) => [1, 3, 5].map((i) => r2(parseInt(h.slice(i, i + 2), 16) / 255)).join(' ');

    // the little of a TrueType file that is needed: widths, and the drawing of each character
    function face(buf) {
        const v = new DataView(buf), t = {};
        for (let i = 0, n = v.getUint16(4); i < n; i++) { const p = 12 + i * 16; t[String.fromCharCode(v.getUint8(p), v.getUint8(p + 1), v.getUint8(p + 2), v.getUint8(p + 3))] = v.getUint32(p + 8); }
        const em = v.getUint16(t.head + 18), count = v.getUint16(t.hhea + 34), k = 1000 / em, map = new Map();
        const width = (g) => v.getUint16(t.hmtx + 4 * Math.min(g, count - 1)) * k;
        for (let i = 0, n = v.getUint16(t.cmap + 2); i < n; i++) {
            const s = t.cmap + v.getUint32(t.cmap + 8 + i * 8);
            if (v.getUint16(s) !== 4) continue;
            const seg = v.getUint16(s + 6) / 2;
            for (let j = 0; j < seg; j++) {
                const end = v.getUint16(s + 14 + j * 2), from = v.getUint16(s + 16 + seg * 2 + j * 2), delta = v.getUint16(s + 16 + seg * 4 + j * 2), at = s + 16 + seg * 6 + j * 2, off = v.getUint16(at);
                for (let c = from; c <= end && c !== 0xffff; c++) { let g = off ? v.getUint16(at + off + (c - from) * 2) : c; if (g || !off) g = (g + delta) & 0xffff; if (g) map.set(c, g); }
            }
        }
        return { buf, width, map, up: v.getInt16(t.hhea + 4) * k, down: v.getInt16(t.hhea + 6) * k, box: [36, 38, 40, 42].map((o) => Math.round(v.getInt16(t.head + o) * k)), used: new Map() };
    }
    const ASIAN = /[\u1100-\u11ff\u2e80-\u9fff\ua960-\ua97f\uac00-\ud7ff\uf900-\ufaff\ufe30-\ufe4f\uff00-\uffef]/, HANGUL = /[\u1100-\u11ff\u3130-\u318f\ua960-\ua97f\uac00-\ud7ff]/;

    async function build(title, blocks, { font, lang = 'fr' }) {
        const F = {}, load = async (k) => { F[k] ??= face(await font(FACES[k])); };
        const has = (f, l = blocks) => l.some((b) => (b.runs || []).some(f) || (b.rows || []).some((r) => r.some((c) => c.some(f))));
        await load('');
        await load('b');
        if (has((r) => r.i) || blocks.some((b) => b.t === 'quote')) { await load('i'); await load('bi'); }
        if (has((r) => r.code) || blocks.some((b) => b.t === 'code')) await load('m');
        let song = false, hangul = false;

        // text → pieces of one font each: [{ f, codes (hex), w (for a size of 1) }]
        function pieces(s, key) {
            const out = [], f = F[key];
            for (const c of s) {
                for (const ch of SWAP[c] ?? c) {
                    const n = ch.codePointAt(0);
                    let to = key, code, w;
                    if (f.map.has(n)) { code = f.map.get(n); w = f.width(code) / 1000; f.used.set(code, n); } else if (ASIAN.test(ch)) { to = HANGUL.test(ch) ? 'K' : 'S'; if (to === 'K') hangul = true; else song = true; code = n; w = 1; } else if (n < 32 || n > 0xffff || /\p{Extended_Pictographic}|\p{M}/u.test(ch)) continue; else { code = f.map.get(63); w = f.width(code) / 1000; }
                    const last = out[out.length - 1];
                    if (last?.f === to) { last.codes += hex(code); last.w += w; } else out.push({ f: to, codes: hex(code), w });
                }
            }
            return out;
        }
        const keyOf = (r, bold, italic) => { if (r.code) return 'm'; const b = r.b || bold, i = r.i || italic; return (b ? 'b' : '') + (i && F.i ? 'i' : ''); };
        const measure = (s, key, size) => pieces(s, key).reduce((n, p) => n + p.w, 0) * size;

        // ---- pages
        const pages = [];
        let page = null, y = 0;
        const start = () => { page = { ops: [], links: [] }; pages.push(page); y = PH - TOP; };
        const room = (h) => { if (y - h < BOTTOM) start(); };
        const op = (s) => page.ops.push(s);
        function draw(s, x, base, size, key, color) {
            const list = pieces(s, key);
            if (!list.length) return 0;
            let w = 0;
            op(`BT ${rgb(color)} rg ${r2(x)} ${r2(base)} Td`);
            for (const p of list) { op(`/F${p.f || 'r'} ${r2(size)} Tf <${p.codes}> Tj`); w += p.w * size; }
            op('ET');
            return w;
        }
        const rect = (x, yy, w, h, color) => op(`${rgb(color)} rg ${r2(x)} ${r2(yy)} ${r2(w)} ${r2(h)} re f`);

        // runs → lines of words that fit in `max`: [[{ s, key, w, run }]]
        function wrap(runs, size, max, bold, italic) {
            const lines = [[]];
            let used = 0;
            const push = (s, r, key, w) => { const l = lines[lines.length - 1], last = l[l.length - 1]; if (last && last.run === r) { last.s += s; last.w += w; } else l.push({ s, run: r, key, w }); used += w; };
            const next = () => { const l = lines[lines.length - 1], last = l[l.length - 1]; if (last && / $/.test(last.s)) { last.s = last.s.replace(/ +$/, ''); last.w = measure(last.s, last.key, last.run.code ? size * .9 : size); } lines.push([]); used = 0; };
            for (const r of runs) {
                const key = keyOf(r, bold, italic), k = r.code ? size * .9 : size;
                for (const part of r.s.split(/(\n)/)) {
                    if (part === '\n') { next(); continue; }
                    for (const word of part.match(/[ ]+|[\u2e80-\u9fff\uac00-\ud7ff\uff00-\uffef]|[^ \u2e80-\u9fff\uac00-\ud7ff\uff00-\uffef]+/g) || []) {
                        let w = measure(word, key, k);
                        if (word[0] === ' ') { if (used > 0 && used + w <= max) push(word, r, key, w); else if (used > 0) next(); continue; }
                        // a word may hold several styles: only what fits on a line is kept together
                        if (used + w > max && used > 0) next();
                        if (w > max) { for (const ch of word) { w = measure(ch, key, k); if (used + w > max && used > 0) next(); push(ch, r, key, w); } continue; }
                        push(word, r, key, w);
                    }
                }
            }
            return lines;
        }
        function line(l, x, base, size, color) {
            for (const p of l) {
                const k = p.run.code ? size * .9 : size, c = p.run.href ? VIOLET : color;
                if (p.run.code && p.run.shade !== false) rect(x - 1, base - size * .24, p.w + 2, size * 1.14, '#f1eff8');
                draw(p.s, x, base, k, p.key, c);
                if (p.run.strike) rect(x, base + size * .28, p.w, .7, c);
                if (p.run.href) { rect(x, base - 1.6, p.w, .5, c); page.links.push([x, base - 3, x + p.w, base + size, p.run.href]); }
                x += p.w;
            }
        }
        function para(runs, { size = 10.5, x = MX, w = WIDE, color = INK, bold, italic, lead = 1.45, before = 0, after = 6, keep = 0, bullet, side } = {}) {
            const lines = wrap(runs, size, w, bold, italic), lh = size * lead;
            y -= before;
            room(Math.min(lines.length, 2) * lh + keep);
            lines.forEach((l, i) => {
                room(lh);
                const base = y - lh + size * (lead - 1) / 2 + size * .22;
                if (side) rect(MX + 2, y - lh, 2.4, lh, side);
                if (!i && bullet) { const bw = measure(bullet, '', size); draw(bullet, x - bw - 6, base, size, '', VIOLET); }
                line(l, x, base, size, color);
                y -= lh;
            });
            y -= after;
        }
        function table(rows) {
            const cols = Math.max(...rows.map((r) => r.length)), size = cols > 8 ? 7.2 : cols > 5 ? 8.4 : 9.4, pad = 5, lh = size * 1.38;
            const flat = (c) => (c || []).map((r) => r.s).join('');
            // each column as wide as it needs, shared out when there is not enough room
            const want = Array.from({ length: cols }, (_, i) => Math.max(24, ...rows.slice(0, 200).map((r) => measure(flat(r[i]), 'b', size))) + 2 * pad), least = Array.from({ length: cols }, (_, i) => Math.min(want[i], Math.max(24, ...rows.slice(0, 200).map((r) => Math.max(0, ...flat(r[i]).split(/\s+/).map((s) => measure(s, 'b', size))))) + 2 * pad));
            const sum = (l) => l.reduce((a, b) => a + b, 0);
            let w = want;
            if (sum(want) > WIDE) { const low = sum(least); w = low >= WIDE ? least.map((x) => x * WIDE / low) : want.map((x, i) => least[i] + (x - least[i]) * (WIDE - low) / (sum(want) - low)); } else if (sum(want) > WIDE * .6) w = want.map((x) => x * WIDE / sum(want));
            const total = sum(w), right = Array.from({ length: cols }, (_, i) => rows.length > 1 && rows.slice(1).every((r) => /^[-+−(]?[\d\s\u00a0\u202f.,]*\d[\d\s\u00a0\u202f.,]*\)?\s?[%€$£]?$|^[-—]?$/.test(flat(r[i]).trim())));
            const cellsOf = (r, head) => Array.from({ length: cols }, (_, i) => wrap(r[i] || [], size, w[i] - 2 * pad, head));
            const put = (r, head) => {
                const cells = cellsOf(r, head);
                // a cell higher than a page goes on on the next one
                for (let from = 0, most = Math.max(1, ...cells.map((c) => c.length)); from < most;) {
                    const fit = Math.max(1, Math.floor((y - BOTTOM - 2 * pad) / lh)), left = most - from;
                    if (left > fit && (from || left * lh < PH - TOP - BOTTOM - 80)) { start(); if (!head) put(rows[0], true); }
                    const n = Math.min(left, Math.max(1, Math.floor((y - BOTTOM - 2 * pad) / lh))), h = n * lh + 2 * pad - 2;
                    if (head) rect(MX, y - h, total, h, VIOLET);
                    let x = MX;
                    cells.forEach((c, i) => { c.slice(from, from + n).forEach((l, j) => line(head ? l.map((p) => ({ ...p, run: { ...p.run, href: null, shade: false } })) : l, right[i] ? x + w[i] - pad - l.reduce((a, p) => a + p.w, 0) : x + pad, y - pad - (j + 1) * lh + lh * .3 + 1, size, head ? '#ffffff' : INK)); x += w[i]; });
                    y -= h;
                    if (!head) rect(MX, y, total, .6, '#dddae8');
                    from += n;
                }
            };
            y -= 4;
            room(lh * 2 + 4 * pad);
            rows.forEach((r, i) => put(r, i === 0));
            y -= 12;
        }
        function chart(c) {
            const C = self.CAMRA_CHARTS, k = .78, w = WIDE / k, full = Math.min(C.height(c, w), 720), left = (y - BOTTOM - (c.title ? 38 : 14)) / k, h = !['hbar', 'number'].includes(c.type) && left < full && left > full * .62 ? left : full, high = h * k, ink = { ink: INK, soft: SOFT, grid: '#e7e5ee', axis: '#b9b5c6' }, col = (x) => (typeof x === 'number' ? C.LIGHT[x % 7] : ink[x]);
            y -= 6;
            room(high + (c.title ? 24 : 0) + 8);
            if (c.title) para([{ s: c.title }], { size: 11, bold: true, after: 4 });
            const X = (x) => MX + x * k, Y = (v) => y - v * k, path = (pts) => pts.map((p, i) => `${r2(X(p[0]))} ${r2(Y(p[1]))} ${i ? 'l' : 'm'}`).join(' ');
            for (const p of C.layout(c, w, h)) {
                if (p.k === 'text') { const key = p.b ? 'b' : '', size = p.size * k, tw = measure(p.s, key, size); draw(p.s, X(p.x) - (p.at === 'end' ? tw : p.at === 'middle' ? tw / 2 : 0), Y(p.y), size, key, col(p.c)); } else if (p.k === 'rect') rect(X(p.x), Y(p.y + p.h), p.w * k, p.h * k, col(p.c));
                else if (p.k === 'line') op(`${rgb(col(p.c))} RG ${r2(p.w * k)} w 1 j 1 J ${path(p.pts)} S`);
                else if (p.k === 'fill') op(`${p.o ? `/G${Math.round(p.o * 100)} gs ` : ''}${rgb(col(p.c))} rg ${path(p.pts)} h f${p.o ? ' /G100 gs' : ''}`);
                else if (p.k === 'dot') { const q = p.r * k, z = q * .5523, x = X(p.x), v = Y(p.y), n = (...a) => a.map(r2).join(' '); op(`${rgb(col(p.c))} rg ${n(x + q, v)} m ${n(x + q, v + z, x + z, v + q, x, v + q)} c ${n(x - z, v + q, x - q, v + z, x - q, v)} c ${n(x - q, v - z, x - z, v - q, x, v - q)} c ${n(x + z, v - q, x + q, v - z, x + q, v)} c f`); }
            }
            y -= high + 14;
        }

        start();
        for (const [i, b] of blocks.entries()) {
            const before = i && pages[pages.length - 1].ops.length ? 1 : 0;
            if (b.t === 'h') { const [size, gap] = [[22, 14], [15, 14], [12.5, 10], [11, 8]][Math.min(b.level, 4) - 1]; para(b.runs, { size, bold: true, lead: 1.25, before: before * gap, after: b.level === 1 ? 10 : 5, keep: 34, color: b.level === 1 ? VIOLET : INK }); } else if (b.t === 'p') para(b.runs);
            else if (b.t === 'li') { const x = MX + 18 * (b.depth + 1); para(b.runs, { x, w: PW - MX - x, after: blocks[i + 1]?.t === 'li' ? 2 : 7, bullet: b.num ? b.num + '.' : '•' }); } else if (b.t === 'quote') para(b.runs, { x: MX + 16, w: WIDE - 16, italic: true, color: SOFT, side: '#cfc6ee', after: blocks[i + 1]?.t === 'quote' ? 0 : 8 });
            else if (b.t === 'hr') { y -= 6; room(8); rect(MX, y, WIDE, .7, '#cccad6'); y -= 12; } else if (b.t === 'table') table(b.rows);
            else if (b.t === 'chart') chart(b.chart);
            else if (b.t === 'code') {
                const size = 8.6, lh = size * 1.45, lines = wrap([{ s: b.runs[0].s.replace(/\t/g, '    ').replace(/ /g, '\u00a0'), code: true, shade: false }], size / .9, WIDE - 20);
                y -= 2;
                lines.forEach((l, n) => { room(lh + 8); const first = !n || y === PH - TOP, last = n === lines.length - 1; rect(MX, y - lh - (last ? 6 : 0), WIDE, lh + (first ? 6 : 0) + (last ? 6 : 0) + .3, '#f4f3f7'); line(l, MX + 10, y - lh + 3, size / .9, INK); y -= lh; });
                y -= 16;
            }
        }
        pages.forEach((p, i) => { page = p; const s = `${i + 1} / ${pages.length}`; if (pages.length > 1) draw(s, PW - MX - measure(s, '', 8.5), 32, 8.5, '', '#8a8798'); });

        // ---- the file
        const enc = new TextEncoder(), objects = [], add = (o) => objects.push(o);
        const deflate = async (d) => new Uint8Array(await new Response(new Blob([d]).stream().pipeThrough(new CompressionStream('deflate'))).arrayBuffer());
        const stream = async (data, extra = '') => { const z = await deflate(data); return [`<< /Length ${z.length} /Filter /FlateDecode${extra} >>\nstream\n`, z, '\nendstream']; };
        const utf16 = (s) => '<FEFF' + [...Array(s.length)].map((_, i) => hex(s.charCodeAt(i))).join('') + '>';
        const catalog = add(null), tree = add(null), info = add(null), fonts = [];
        for (const [k, f] of Object.entries(F)) {
            if (!f.used.size) continue;
            const name = 'CAMRAA+CamraDoc-' + FACES[k], glyphs = [...f.used.keys()].sort((a, b) => a - b), file = add(await stream(new Uint8Array(f.buf), ` /Length1 ${f.buf.byteLength}`));
            const about = add(`<< /Type /FontDescriptor /FontName /${name} /Flags ${k === 'm' ? 33 : 32} /FontBBox [${f.box.join(' ')}] /ItalicAngle ${k.includes('i') ? -12 : 0} /Ascent ${Math.round(f.up)} /Descent ${Math.round(f.down)} /CapHeight 716 /StemV ${k.includes('b') ? 140 : 80} /FontFile2 ${file} 0 R >>`);
            const kid = add(`<< /Type /Font /Subtype /CIDFontType2 /BaseFont /${name} /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> /FontDescriptor ${about} 0 R /CIDToGIDMap /Identity /W [${glyphs.map((g) => `${g} [${Math.round(f.width(g))}]`).join(' ')}] >>`);
            const chunks = [];
            for (let i = 0; i < glyphs.length; i += 100) { const l = glyphs.slice(i, i + 100); chunks.push(`${l.length} beginbfchar\n${l.map((g) => `<${hex(g)}> <${hex(f.used.get(g))}>`).join('\n')}\nendbfchar`); }
            const text = add(await stream(enc.encode(`/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def\n/CMapName /Adobe-Identity-UCS def\n/CMapType 2 def\n1 begincodespacerange\n<0000> <FFFF>\nendcodespacerange\n${chunks.join('\n')}\nendcmap\nCMapName currentdict /CMap defineresource pop\nend\nend`)));
            fonts.push(`/F${k || 'r'} ${add(`<< /Type /Font /Subtype /Type0 /BaseFont /${name} /Encoding /Identity-H /DescendantFonts [${kid} 0 R] /ToUnicode ${text} 0 R >>`)} 0 R`);
        }
        for (const [on, k, name, order, cmap] of [[song, 'S', 'STSong-Light', 'GB1', 'UniGB-UCS2-H'], [hangul, 'K', 'HYSMyeongJo-Medium', 'Korea1', 'UniKS-UCS2-H']]) {
            if (!on) continue;
            const about = add(`<< /Type /FontDescriptor /FontName /${name} /Flags 6 /FontBBox [-25 -254 1000 880] /ItalicAngle 0 /Ascent 880 /Descent -120 /CapHeight 880 /StemV 93 >>`);
            const kid = add(`<< /Type /Font /Subtype /CIDFontType0 /BaseFont /${name} /CIDSystemInfo << /Registry (Adobe) /Ordering (${order}) /Supplement 2 >> /FontDescriptor ${about} 0 R /DW 1000 >>`);
            fonts.push(`/F${k} ${add(`<< /Type /Font /Subtype /Type0 /BaseFont /${name} /Encoding /${cmap} /DescendantFonts [${kid} 0 R] >>`)} 0 R`);
        }
        const alphas = [...new Set([100, ...pages.flatMap((p) => p.ops.flatMap((s) => [...s.matchAll(/\/G(\d+) gs/g)].map((m) => Number(m[1]))))])];
        const shared = add(`<< /Font << ${fonts.join(' ')} >> /ExtGState << ${alphas.map((a) => `/G${a} << /ca ${a / 100} >>`).join(' ')} >> >>`), kids = [];
        for (const p of pages) {
            const body = add(await stream(enc.encode(p.ops.join('\n'))));
            const links = p.links.map((l) => add(`<< /Type /Annot /Subtype /Link /Border [0 0 0] /Rect [${l.slice(0, 4).map(r2).join(' ')}] /A << /S /URI /URI (${encodeURI(decodeSafe(l[4])).replace(/[\\()]/g, '\\$&')}) >> >>`));
            kids.push(add(`<< /Type /Page /Parent ${tree} 0 R /MediaBox [0 0 ${PW} ${PH}] /Resources ${shared} 0 R /Contents ${body} 0 R${links.length ? ` /Annots [${links.map((n) => n + ' 0 R').join(' ')}]` : ''} >>`));
        }
        objects[catalog - 1] = `<< /Type /Catalog /Pages ${tree} 0 R /Lang (${lang.replace(/[^\w-]/g, '')}) /ViewerPreferences << /DisplayDocTitle true >> >>`;
        objects[tree - 1] = `<< /Type /Pages /Kids [${kids.map((n) => n + ' 0 R').join(' ')}] /Count ${kids.length} >>`;
        objects[info - 1] = `<< /Title ${utf16(title)} /Producer (Camra) >>`;
        const out = [enc.encode('%PDF-1.7\n'), new Uint8Array([37, 226, 227, 207, 211, 10])], where = [];
        let at = out[0].length + out[1].length;
        const put = (x) => { const b = typeof x === 'string' ? enc.encode(x) : x; out.push(b); at += b.length; };
        objects.forEach((o, i) => { where.push(at); put(`${i + 1} 0 obj\n`); for (const x of Array.isArray(o) ? o : [o]) put(x); put('\nendobj\n'); });
        const xref = at;
        put(`xref\n0 ${objects.length + 1}\n0000000000 65535 f \n${where.map((n) => String(n).padStart(10, '0') + ' 00000 n \n').join('')}trailer\n<< /Size ${objects.length + 1} /Root ${catalog} 0 R /Info ${info} 0 R >>\nstartxref\n${xref}\n%%EOF\n`);
        const file = new Uint8Array(at);
        let i = 0;
        for (const b of out) { file.set(b, i); i += b.length; }
        return file;
    }
    const decodeSafe = (u) => { try { return decodeURI(u); } catch { return u; } };

    self.CAMRA_PDF = { build };
})();
