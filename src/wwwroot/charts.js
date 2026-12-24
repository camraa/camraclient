/* CAMRA — charts: the ```chart block of an answer (JSON), drawn next to the text, in the files made by Camra and as a picture.
       ```chart
       { "type": "bar", "title": "Ventes par région", "file": "ventes.csv", "x": "Région", "y": "sum(Montant)" }
       ```
   With "file", the numbers are calculated here from every line of the file (tables.js); without, the block gives "labels" and "series".
   One drawing (layout) is used for the screen (SVG), the picture (PNG) and the PDF; Word, Excel and PowerPoint get a native chart (xml).
   The same file in Camra Web (src/assets/) and in the desktop app (src/wwwroot/): change both. */
(() => {
    'use strict';
    // an order checked for colour blindness, on white and on the dark background of Camra
    const LIGHT = ['#6a4ce2', '#f47230', '#00b894', '#f2a600', '#257de0', '#ee7fac', '#008a17'], DARK = ['#9887ef', '#e76624', '#00a888', '#d28e05', '#338ced', '#e24d8b', '#0aac23'];
    const TYPES = ['bar', 'hbar', 'line', 'area', 'pie', 'scatter', 'histogram', 'table', 'number'];
    const ALIAS = { column: 'bar', columns: 'bar', bars: 'bar', horizontalbar: 'hbar', barh: 'hbar', 'horizontal-bar': 'hbar', donut: 'pie', doughnut: 'pie', camembert: 'pie', lines: 'line', kpi: 'number', hist: 'histogram' };
    const RE_BLOCK = /(^|\n)[ \t]*(```|~~~)[ \t]*chart[^\n]*\n([\s\S]*?)(?:\n[ \t]*\2[ \t]*(?=\n|$)|$)/g;
    let locale = 'fr-FR';
    const bad = (code, detail) => Object.assign(new Error(detail ? code + ': ' + detail : code), { code, detail });

    // "text ```chart …``` text" → [{ text }, { chart: source, open }, …]
    function split(src) {
        const s = String(src ?? '').replace(/\r\n?/g, '\n'), out = [];
        let last = 0;
        for (const m of s.matchAll(RE_BLOCK)) {
            if (s.slice(last, m.index).trim()) out.push({ text: s.slice(last, m.index) });
            out.push({ chart: m[3], open: !/\n[ \t]*(```|~~~)[ \t]*$/.test(m[0]) });
            last = m.index + m[0].length;
        }
        if (s.slice(last).trim()) out.push({ text: s.slice(last) });
        return out;
    }
    function parse(code) {
        let spec;
        try { spec = JSON.parse(code); } catch { try { spec = JSON.parse(code.replace(/,\s*([}\]])/g, '$1').replace(/^\s*\/\/.*$/gm, '')); } catch { throw bad('json'); } }
        if (!spec || typeof spec !== 'object' || Array.isArray(spec)) throw bad('json');
        const type = String(spec.type || (spec.file ? 'bar' : 'bar')).toLowerCase();
        spec.type = ALIAS[type] || type;
        if (!TYPES.includes(spec.type)) throw bad('type', type);
        return spec;
    }
    const toNum = (v) => (typeof v === 'number' && Number.isFinite(v) ? v : typeof v === 'string' && v.trim() && Number.isFinite(Number(v)) ? Number(v) : null);

    // tablesOf(name) → [table] of the file, or null when this device does not have it
    async function resolve(spec, tablesOf) {
        let c;
        if (spec.file) {
            const tables = await tablesOf(String(spec.file));
            if (!tables) throw bad('file', String(spec.file));
            c = self.CAMRA_TABLES.query(tables, spec);
        } else if (spec.type === 'scatter') {
            const list = (spec.series || [{ name: '', points: spec.points || spec.data }]).slice(0, 3);
            c = { type: 'scatter', title: String(spec.title || ''), x: String(spec.xName || spec.x || 'x'), y: String(spec.yName || spec.y || 'y'), units: ['', spec.unit || ''], more: 0,
                series: list.map((s) => ({ name: String(s.name ?? ''), points: (s.points || s.values || s.data || []).map((p) => (Array.isArray(p) ? p : [p?.x, p?.y]).slice(0, 2).map(toNum)).filter((p) => p[0] !== null && p[1] !== null).slice(0, 2000) })) };
        } else if (spec.rows && (spec.columns || spec.head)) {
            c = { type: 'table', title: String(spec.title || ''), head: (spec.columns || spec.head).map(String), units: [], rows: spec.rows.slice(0, 5000), more: 0 };
        } else {
            const data = Array.isArray(spec.data) && typeof spec.data[0] === 'object' ? spec.data : null;
            const labels = (spec.labels || data?.map((d) => d.label ?? d.name ?? d.x) || []).slice(0, 1000).map((l) => (typeof l === 'number' ? l : String(l ?? '')));
            const series = (spec.series || [{ name: '', values: spec.values || data?.map((d) => d.value ?? d.y) || (toNum(spec.value) !== null ? [spec.value] : []) }]).slice(0, 7)
                .map((s) => ({ name: String(s.name ?? ''), unit: String(s.unit ?? spec.unit ?? ''), values: (s.values || s.data || []).slice(0, 1000).map(toNum) }));
            if (spec.type === 'number' && !labels.length) labels.push('');
            c = { type: spec.type === 'histogram' ? 'bar' : spec.type, title: String(spec.title || ''), x: String(spec.xName || ''), labels, series, by: null, more: 0 };
        }
        if (spec.unit !== undefined && c.series && spec.file) for (const s of c.series) s.unit = String(spec.unit);
        if (!(c.head ? c.rows.length : c.points || c.series.some((s) => (s.points || s.values).some((v) => v !== null)))) throw bad('empty');
        c.stacked = !!spec.stacked && c.series.length > 1;
        c.note = String(spec.note || '').slice(0, 300);
        c.names = c.labels?.map((l) => label(l, c.by));
        // many names, or long ones, are read better on lines than turned under the bars
        if (c.type === 'bar' && !c.by && spec.type === 'bar' && !c.names.every((n) => /^[\d\s–.,-]*$/.test(n)) && (c.names.length > 12 || c.names.some((n) => n.length > 16))) c.type = 'hbar';
        return c;
    }

    // ------------------------------------------------------------------ words and numbers
    function label(l, by) {
        if (typeof l === 'number') return String(l);
        const f = (o, d) => new Intl.DateTimeFormat(locale, { ...o, timeZone: 'UTC' }).format(new Date(d));
        const s = String(l);
        if (by === 'month' && /^\d{4}-\d\d$/.test(s)) return f({ month: 'short', year: 'numeric' }, s + '-01');
        if ((by === 'day' || by === 'week') && /^\d{4}-\d\d-\d\d$/.test(s)) return f({ day: 'numeric', month: 'short' }, s);
        if (by === 'weekday') return f({ weekday: 'short' }, `2024-01-0${s}`);
        if (by === 'monthofyear') return f({ month: 'short' }, `2024-${s}-01`);
        return s;
    }
    const big = (n) => Math.abs(n) >= 10_000;
    function format(n, unit = '', compact = false) {
        if (n === null || n === undefined) return '—';
        if (typeof n !== 'number') return String(n);
        const p = unit === '%', x = p ? n * 100 : n, small = Math.abs(x) < 1 && x !== 0;
        const s = new Intl.NumberFormat(locale, compact && big(x) ? { notation: 'compact', maximumFractionDigits: 1 } : { maximumFractionDigits: small ? 4 : p ? 1 : 2, minimumFractionDigits: !compact && !Number.isInteger(x) && /[€$£]/.test(unit) ? 2 : 0 }).format(x);
        return unit ? s + (unit === '$' || unit === '£' ? '' : '\u00a0') + unit : s;
    }
    // the numbers of a chart as lines of a table, the first one being the names of the columns
    function rows(c, raw) {
        const f = (v, u) => (raw ? v : typeof v === 'number' ? format(v, u) : v ?? '');
        if (c.head) return [c.head, ...c.rows.map((r) => r.map((v, i) => f(v, c.units?.[i])))];
        if (c.type === 'scatter') { const many = c.series.length > 1; return [[...(many ? [''] : []), c.x, c.y], ...c.series.flatMap((s) => s.points.map((p) => [...(many ? [s.name] : []), f(p[0], c.units?.[0]), f(p[1], c.units?.[1])]))]; }
        if (c.type === 'number' || (c.labels.length === 1 && c.labels[0] === '')) return [['', ''], ...c.series.map((s) => [s.name || c.title, f(s.values[0], s.unit)])];
        return [[c.x || '', ...c.series.map((s) => s.name || c.title || 'Total')], ...c.labels.map((l, i) => [raw && typeof l === 'number' ? l : c.names[i], ...c.series.map((s) => f(s.values[i] ?? null, s.unit))])];
    }

    // ------------------------------------------------------------------ drawing: a list of shapes, in pixels
    /* shape: { k: 'rect', x, y, w, h, c } | { k: 'line', pts, c, w } | { k: 'fill', pts, c, o } | { k: 'dot', x, y, r, c, o } | { k: 'text', x, y, s, size, at, c, b } | { k: 'hit', x, y, w, h, tip, mark }
       c: number of a series, or 'ink', 'soft', 'grid'. at: start, middle, end. (x, y) of a text: its baseline. */
    const nice = (x) => { const p = 10 ** Math.floor(Math.log10(x)), m = x / p; return (m <= 1 ? 1 : m <= 2 ? 2 : m <= 2.5 ? 2.5 : m <= 5 ? 5 : 10) * p; };
    function scale(lo, hi, n, zero = true) {
        if (zero) { lo = Math.min(0, lo); hi = Math.max(0, hi); }
        if (lo === hi) { hi = lo + (Math.abs(lo) || 1); }
        const step = nice((hi - lo) / n), from = Math.floor(lo / step + 1e-9) * step, to = Math.ceil(hi / step - 1e-9) * step, ticks = [];
        for (let i = 0; from + i * step <= to + step / 2; i++) ticks.push(Number((from + i * step).toPrecision(12)));
        return { lo: from, hi: ticks[ticks.length - 1], ticks, at: (v) => (v - from) / (ticks[ticks.length - 1] - from) };
    }
    const width = (s, size) => { let n = 0; for (const ch of String(s)) n += ch > '\u2e7f' ? 1 : /[iljtf.,:;'|! ()\u00a0\u202f]/.test(ch) ? .3 : /[mwMW%€]/.test(ch) ? .86 : /[A-Z]/.test(ch) ? .68 : .55; return n * size; };
    const clip = (s, size, max) => { s = String(s); if (width(s, size) <= max) return s; let n = s.length; while (n > 1 && width(s.slice(0, n) + '…', size) > max) n--; return s.slice(0, n).trimEnd() + '…'; };

    function height(c, w) {
        if (c.type === 'number') return 92 * Math.ceil(c.series.length / Math.max(1, Math.min(c.series.length, Math.floor(w / 170))));
        if (c.type === 'hbar') return Math.max(130, c.labels.length * (c.stacked ? 26 : Math.max(26, c.series.length * 14 + 10)) + 34 + (c.series.length > 1 ? 26 : 0));
        return Math.round(Math.min(380, Math.max(230, w * .52)));
    }
    function layout(c, w, h) {
        const out = [], S = 12, text = (x, y, s, o = {}) => out.push({ k: 'text', x, y, s: String(s), size: S, at: 'start', c: 'soft', ...o });
        const unit = c.series[0]?.unit || '', many = c.series.length > 1;
        if (c.type === 'number') {
            const cols = Math.max(1, Math.min(c.series.length, Math.floor(w / 170))), cw = w / cols;
            c.series.forEach((s, i) => {
                const x = (i % cols) * cw, y = Math.floor(i / cols) * 92, v = format(s.values[0], s.unit), size = Math.min(30, 30 * (cw - 28) / Math.max(1, width(v, 32)));
                text(x, y + 44, v, { size, c: 'ink', b: true });
                text(x, y + 68, clip(s.name || c.title, 13, cw - 16), { size: 13 });
            });
            return out;
        }
        let top = 8;
        const legend = (names) => {
            let x = 0, y = 12;
            names.forEach((n, i) => { const s = clip(n, S, Math.min(180, w - 20)), l = width(s, S) + 30; if (x && x + l > w) { x = 0; y += 20; } out.push({ k: 'rect', x, y: y - 9, w: 10, h: 10, c: i, r: 3 }); text(x + 15, y, s); x += l; });
            top = y + 16;
        };
        if (c.type === 'pie') {
            const v = c.series[0].values.map((x) => Math.max(0, x || 0)), sum = v.reduce((a, b) => a + b, 0) || 1, narrow = w < 420, r = narrow ? Math.min(w * .3, h * .27) : Math.min(h / 2 - 10, w * .24), cx = narrow ? w / 2 : r + 8, cy = narrow ? r + 8 : h / 2;
            let a = -Math.PI / 2;
            v.forEach((x, i) => {
                const b = a + x / sum * Math.PI * 2, gap = v.length > 1 ? Math.min(.012, (b - a) / 4) : 0, pts = [], n = Math.max(2, Math.ceil((b - a) / .05)), p = (t, q) => [cx + Math.cos(t) * q, cy + Math.sin(t) * q];
                for (let j = 0; j <= n; j++) pts.push(p(a + gap + (b - a - 2 * gap) * j / n, r));
                for (let j = n; j >= 0; j--) pts.push(p(a + gap + (b - a - 2 * gap) * j / n, r * .58));
                if (x > 0) out.push({ k: 'fill', pts, c: i, tip: [c.names[i], format(c.series[0].values[i], unit) + ' · ' + format(x / sum, '%')] });
                a = b;
            });
            const lx = narrow ? 8 : cx + r + 28, lh = Math.min(26, (narrow ? h - 2 * r - 26 : h - 16) / v.length), ly = narrow ? 2 * r + 34 : (h - lh * v.length) / 2 + lh * .7;
            v.forEach((x, i) => {
                const y = ly + i * lh, val = `${format(c.series[0].values[i], unit, true)} · ${format(x / sum, '%')}`;
                out.push({ k: 'rect', x: lx, y: y - 9, w: 10, h: 10, c: i, r: 3 });
                text(lx + 16, y, clip(c.names[i], S, w - lx - 32 - width(val, S)), { c: 'ink' });
                text(w - 4, y, val, { at: 'end' });
            });
            return out;
        }
        if (many) legend(c.series.map((s) => s.name));
        if (c.type === 'hbar') {
            const names = c.names.map((n) => clip(n, S, w * .36)), left = Math.max(...names.map((n) => width(n, S))) + 12, vals = c.series.flatMap((s) => s.values.map((v) => v || 0));
            const sums = c.stacked ? c.labels.map((_, i) => c.series.reduce((n, s) => n + Math.max(0, s.values[i] || 0), 0)) : vals, wide = Math.max(...sums.map((v) => width(format(v, unit, true), S))) + 10;
            const sc = scale(Math.min(...sums, 0), Math.max(...sums), 4), px = (v) => left + sc.at(v) * (w - left - (many && !c.stacked ? 6 : wide)), zero = px(0), rowH = (h - top - 4) / c.labels.length;
            c.labels.forEach((_, i) => {
                const y = top + i * rowH, bars = c.stacked ? 1 : c.series.length, bh = Math.min(20, (rowH - 8) / bars - (bars > 1 ? 1 : 0)), y0 = y + (rowH - bars * bh - (bars - 1)) / 2;
                text(left - 10, y + rowH / 2 + 4, names[i], { at: 'end', c: 'ink' });
                let from = 0;
                c.series.forEach((s, j) => {
                    const v = s.values[i] || 0, a = c.stacked ? px(from) : zero, b = c.stacked ? px(from + Math.max(0, v)) : px(v);
                    if (v) out.push({ k: 'rect', x: Math.min(a, b), y: y0 + (c.stacked ? 0 : j * (bh + 1)), w: Math.max(1, Math.abs(b - a) - (c.stacked ? 1.5 : 0)), h: bh, c: j, r: 3 });
                    from += Math.max(0, v);
                    if (!many) text(Math.max(zero, b) + 6, y + rowH / 2 + 4, format(s.values[i], unit, true));
                });
                if (c.stacked) text(px(from) + 6, y + rowH / 2 + 4, format(from, unit, true));
                out.push({ k: 'hit', x: 0, y, w, h: rowH, tip: [c.names[i], ...c.series.map((s) => (many ? s.name + ' : ' : '') + format(s.values[i], s.unit))] });
            });
            out.push({ k: 'line', pts: [[zero, top], [zero, h - 4]], c: 'grid', w: 1 });
            return out;
        }
        // an axis of values on the left, then bars, lines or dots
        const dots = c.type === 'scatter', all = dots ? c.series.flatMap((s) => s.points.map((p) => p[1])) : c.stacked ? c.labels.flatMap((_, i) => { const v = c.series.map((s) => s.values[i] || 0); return [v.filter((x) => x > 0).reduce((a, b) => a + b, 0), v.filter((x) => x < 0).reduce((a, b) => a + b, 0)]; }) : c.series.flatMap((s) => s.values.filter((v) => v !== null));
        const lo = all.reduce((a, b) => Math.min(a, b), Infinity), hi = all.reduce((a, b) => Math.max(a, b), -Infinity), bars = c.type === 'bar';
        const sy = scale(lo, hi, 5, !dots && (bars || c.type === 'area' || lo < (hi - lo) * 2)), yu = dots ? c.units?.[1] : unit, ticks = sy.ticks.map((v) => format(v, yu, true)), left = Math.max(...ticks.map((s) => width(s, S))) + 10;
        if (dots) { text(0, top + 4, clip(c.y, S, w)); top += 18; }
        const bottom = h - (dots ? 40 : 24), y = (v) => bottom - sy.at(v) * (bottom - top), pw = w - left - 6;
        sy.ticks.forEach((v, i) => { out.push({ k: 'line', pts: [[left, y(v)], [w, y(v)]], c: v === 0 ? 'axis' : 'grid', w: 1 }); text(left - 8, y(v) + 4, ticks[i], { at: 'end' }); });
        if (dots) {
            const xs = c.series.flatMap((s) => s.points.map((p) => p[0])), sx = scale(xs.reduce((a, b) => Math.min(a, b), Infinity), xs.reduce((a, b) => Math.max(a, b), -Infinity), Math.max(3, Math.floor(pw / 90)), false), x = (v) => left + 6 + sx.at(v) * (pw - 6);
            sx.ticks.forEach((v) => text(x(v), bottom + 17, format(v, c.units?.[0], true), { at: 'middle' }));
            text(left + pw / 2, h - 4, clip(c.x, S, pw), { at: 'middle' });
            const n = xs.length, r = n > 400 ? 2.5 : n > 100 ? 3.2 : 4.5;
            c.series.forEach((s, j) => s.points.forEach((p) => out.push({ k: 'dot', x: x(p[0]), y: y(p[1]), r, c: j, o: n > 100 ? .55 : .85, tip: [s.name, `${c.x} : ${format(p[0], c.units?.[0])}`, `${c.y} : ${format(p[1], c.units?.[1])}`].filter(Boolean) })));
            return out;
        }
        const n = c.labels.length, band = pw / n, mid = (i) => (bars || n === 1 ? left + 3 + band * (i + .5) : left + 6 + (pw - 12) * i / (n - 1));
        const words = c.by || n > 14 ? c.names : c.names.map((s) => clip(s, S, Math.max(40, band - 6))), longest = Math.max(...words.map((s) => width(s, S))) + (words === c.names ? 14 : 4), every = Math.max(1, Math.ceil(longest / (n > 1 ? mid(1) - mid(0) : pw)));
        words.forEach((s, i) => { if (i % every === 0) { const half = width(s, S) / 2, x = mid(i); text(Math.min(Math.max(x, half), w - half), bottom + 17, s, { at: 'middle' }); } });
        if (bars) {
            const k = c.stacked ? 1 : c.series.length, bw = Math.min(56, (band * .72 - (k - 1) * 2) / k);
            for (let i = 0; i < n; i++) {
                let up = 0, down = 0;
                c.series.forEach((s, j) => {
                    const v = s.values[i];
                    if (!v) return;
                    const from = c.stacked ? (v > 0 ? up : down) : 0, a = y(from), b = y(from + v);
                    if (v > 0) up += v; else down += v;
                    out.push({ k: 'rect', x: c.stacked ? mid(i) - bw / 2 : mid(i) - (k * bw + (k - 1) * 2) / 2 + j * (bw + 2), y: Math.min(a, b), w: Math.max(.6, bw), h: Math.max(1, Math.abs(a - b) - (c.stacked ? 1.5 : 0)), c: j, r: Math.min(3, bw / 3) });
                    const show = format(v, unit, true);
                    if (!many && n <= 14 && width(show, 11) < band) text(mid(i), Math.min(a, b) - 5, show, { at: 'middle', size: 11 });
                });
            }
        } else {
            const base = new Array(n).fill(0);
            c.series.forEach((s, j) => {
                const runs = [[]];
                s.values.forEach((v, i) => { if (v === null && !c.stacked) runs.push([]); else runs[runs.length - 1].push([mid(i), y((v || 0) + (c.stacked ? base[i] : 0)), y(c.stacked ? base[i] : Math.max(0, sy.lo))]); });
                if (c.stacked) s.values.forEach((v, i) => { base[i] += v || 0; });
                for (const r of runs) {
                    if (!r.length) continue;
                    if (c.type === 'area') out.push({ k: 'fill', pts: [...r.map((p) => [p[0], p[1]]), ...r.map((p) => [p[0], p[2]]).reverse()], c: j, o: c.stacked ? .55 : .16 });
                    out.push(r.length === 1 ? { k: 'dot', x: r[0][0], y: r[0][1], r: 4, c: j } : { k: 'line', pts: r.map((p) => [p[0], p[1]]), c: j, w: 2.2 });
                    if (n <= 24 && r.length > 1) for (const p of r) out.push({ k: 'dot', x: p[0], y: p[1], r: 3, c: j });
                }
            });
        }
        const step = n > 1 ? mid(1) - mid(0) : pw;
        for (let i = 0; i < n; i++) out.push({ k: 'hit', x: mid(i) - step / 2, y: top, w: step, h: bottom - top, mark: bars ? null : mid(i), tip: [c.names[i], ...c.series.map((s) => (many ? s.name + ' : ' : '') + format(s.values[i] ?? null, s.unit))] });
        return out;
    }

    // ------------------------------------------------------------------ on the screen
    const NS = 'http://www.w3.org/2000/svg';
    const make = (name, at) => { const e = document.createElementNS(NS, name); for (const [k, v] of Object.entries(at)) e.setAttribute(k, v); return e; };
    const f1 = (n) => Math.round(n * 10) / 10;
    // inks: colours put in the picture itself (PNG); without them the page's own colours are used (CSS variables)
    function svg(c, w, inks, tip, high) {
        const h = high || height(c, w), s = make('svg', { viewBox: `0 0 ${w} ${h}`, width: w, height: h, role: 'img', 'aria-label': c.title || rows(c)[0].join(', '), class: 'ch-svg', 'font-family': inks ? 'Arial, sans-serif' : 'inherit' });
        const col = (x) => (inks ? (typeof x === 'number' ? inks.series[x % 7] : inks[x]) : typeof x === 'number' ? `var(--ch-${x % 7 + 1})` : `var(--ch-${x})`);
        let rule = null;
        for (const p of layout(c, w, h)) {
            let e;
            if (p.k === 'rect') e = make('rect', { x: f1(p.x), y: f1(p.y), width: f1(p.w), height: f1(p.h), rx: Math.min(p.r || 0, p.w / 2, p.h / 2) });
            else if (p.k === 'dot') e = make('circle', { cx: f1(p.x), cy: f1(p.y), r: p.r, 'fill-opacity': p.o ?? 1 });
            else if (p.k === 'fill') e = make('polygon', { points: p.pts.map((q) => q.map(f1).join(',')).join(' '), 'fill-opacity': p.o ?? 1 });
            else if (p.k === 'line') { e = make('polyline', { points: p.pts.map((q) => q.map(f1).join(',')).join(' '), fill: 'none', 'stroke-width': p.w, 'stroke-linejoin': 'round', 'stroke-linecap': 'round' }); e.style.stroke = col(p.c); s.append(e); continue; }
            else if (p.k === 'text') { e = make('text', { x: f1(p.x), y: f1(p.y), 'font-size': f1(p.size), 'text-anchor': p.at, ...(p.b ? { 'font-weight': 700 } : {}) }); e.textContent = p.s; }
            else if (!tip) continue;
            else {
                e = make('rect', { x: f1(p.x), y: f1(p.y), width: f1(p.w), height: f1(p.h), 'fill-opacity': 0 });
                if (p.mark) e.addEventListener('pointerenter', () => { rule ??= s.insertBefore(make('line', { 'stroke-width': 1 }), s.firstChild); rule.style.stroke = col('axis'); for (const [k, v] of [['x1', p.mark], ['x2', p.mark], ['y1', p.y], ['y2', p.y + p.h]]) rule.setAttribute(k, v); });
            }
            e.style.fill = p.k === 'hit' ? 'transparent' : col(p.c);
            if (p.tip && tip) { e.addEventListener('pointerenter', (ev) => tip(p.tip, ev)); e.addEventListener('pointermove', (ev) => tip(p.tip, ev)); }
            s.append(e);
        }
        if (tip) s.addEventListener('pointerleave', () => { tip(null); rule?.remove(); rule = null; });
        return s;
    }
    const INKS = { series: LIGHT, ink: '#1d1b26', soft: '#6b6878', grid: '#e7e5ee', axis: '#b9b5c6' };
    // the chart as a picture, on white → Blob
    async function png(c) {
        const w = 760, s = svg(c, w, INKS), h = Number(s.getAttribute('height')), top = c.title ? 46 : 18, page = make('svg', { xmlns: NS, width: w + 40, height: h + top + 20, viewBox: `0 0 ${w + 40} ${h + top + 20}` });
        page.append(make('rect', { width: '100%', height: '100%', fill: '#fff' }));
        if (c.title) { const t = make('text', { x: 20, y: 28, 'font-family': 'Arial, sans-serif', 'font-size': 17, 'font-weight': 700, fill: INKS.ink }); t.textContent = clip(c.title, 17, w); page.append(t); }
        s.setAttribute('x', 20); s.setAttribute('y', top);
        page.append(s);
        const img = new Image();
        img.src = 'data:image/svg+xml;charset=utf-8,' + encodeURIComponent(new XMLSerializer().serializeToString(page));
        await img.decode();
        const cv = document.createElement('canvas');
        cv.width = (w + 40) * 2; cv.height = (h + top + 20) * 2;
        cv.getContext('2d').drawImage(img, 0, 0, cv.width, cv.height);
        return new Promise((ok, no) => cv.toBlob((b) => (b ? ok(b) : no(new Error('png'))), 'image/png'));
    }
    const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };
    function grid(c, max = 200) {
        const list = rows(c), wrap = el('div', 'ch-table'), t = el('table'), nums = list[0].map((_, i) => (c.head ? c.rows.some((r) => typeof r[i] === 'number') : c.type === 'scatter' ? i >= list[0].length - 2 : i > 0));
        const line = (r, tag, to) => { const tr = to.insertRow(); r.forEach((v, i) => { const x = el(tag, nums[i] ? 'ch-num' : '', v); tr.append(x); }); };
        if (list[0].some((x) => x !== '')) line(list[0], 'th', t.createTHead());
        const body = t.createTBody();
        for (const r of list.slice(1, max + 1)) line(r, 'td', body);
        wrap.tabIndex = 0;
        wrap.append(t);
        return { node: wrap, hidden: Math.max(0, list.length - 1 - max) };
    }

    // ------------------------------------------------------------------ native chart of Word, Excel and PowerPoint
    const esc = (s) => String(s ?? '').replace(/[\0-\x08\x0b\x0c\x0e-\x1f\ufffe\uffff]/g, '').replace(/[&<>"]/g, (x) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[x]));
    const code = (u) => (u === '%' ? '0.0%' : u ? `#,##0.##\\ "${u.replace(/["\\]/g, '')}"` : 'General');
    /* refs: where the numbers are in the spreadsheet: { x: "'Feuille'!$A$2:$A$6", names: ["'Feuille'!$B$1"], y: ["'Feuille'!$B$2:$B$6"] }.
       book: id of the relationship to the little spreadsheet inside a Word or PowerPoint file (« Modifier les données »). */
    function xml(c, refs, { size = 1000, book } = {}) {
        const pie = c.type === 'pie', scatter = c.type === 'scatter', horizontal = c.type === 'hbar', kind = pie ? 'doughnutChart' : scatter ? 'scatterChart' : c.type === 'line' ? 'lineChart' : c.type === 'area' ? 'areaChart' : 'barChart';
        const fill = (x) => `<a:solidFill><a:srgbClr val="${x.slice(1)}"/></a:solidFill>`, txt = (s = size, b = 0) => `<c:txPr><a:bodyPr/><a:lstStyle/><a:p><a:pPr><a:defRPr sz="${s}" b="${b}">${fill('#5d5a6b')}</a:defRPr></a:pPr><a:endParaRPr lang="fr-FR"/></a:p></c:txPr>`;
        const pts = (v) => `<c:ptCount val="${v.length}"/>${v.map((x, i) => (x === null || x === undefined ? '' : `<c:pt idx="${i}"><c:v>${esc(x)}</c:v></c:pt>`)).join('')}`;
        const strs = (f, v) => `<c:strRef><c:f>${esc(f)}</c:f><c:strCache>${pts(v)}</c:strCache></c:strRef>`, numbers = (f, v, u) => `<c:numRef><c:f>${esc(f)}</c:f><c:numCache><c:formatCode>${esc(code(u))}</c:formatCode>${pts(v)}</c:numCache></c:numRef>`;
        const labels = (on) => `<c:dLbls>${on ? txt(Math.round(size * .9)) : ''}<c:showLegendKey val="0"/><c:showVal val="${on && !pie ? 1 : 0}"/><c:showCatName val="0"/><c:showSerName val="0"/><c:showPercent val="${on && pie ? 1 : 0}"/><c:showBubbleSize val="0"/></c:dLbls>`;
        const ser = c.series.map((s, i) => {
            const paint = c.type === 'line' ? `<c:spPr><a:ln w="28575" cap="rnd">${fill(LIGHT[i])}<a:round/></a:ln></c:spPr><c:marker><c:symbol val="none"/></c:marker>` : scatter ? `<c:spPr><a:ln w="19050"><a:noFill/></a:ln></c:spPr><c:marker><c:symbol val="circle"/><c:size val="6"/><c:spPr>${fill(LIGHT[i])}<a:ln><a:noFill/></a:ln></c:spPr></c:marker>` : `<c:spPr>${fill(LIGHT[i])}</c:spPr>`;
            const slices = pie ? c.labels.map((_, j) => `<c:dPt><c:idx val="${j}"/><c:bubble3D val="0"/><c:spPr>${fill(LIGHT[j % 7])}<a:ln w="12700">${fill('#ffffff')}</a:ln></c:spPr></c:dPt>`).join('') : '';
            const values = scatter ? `<c:xVal>${numbers(refs.x[i], s.points.map((p) => p[0]), c.units?.[0])}</c:xVal><c:yVal>${numbers(refs.y[i], s.points.map((p) => p[1]), c.units?.[1])}</c:yVal><c:smooth val="0"/>` : `<c:cat>${strs(refs.x, c.names)}</c:cat><c:val>${numbers(refs.y[i], s.values, s.unit)}</c:val>${c.type === 'line' ? '<c:smooth val="0"/>' : ''}`;
            const show = pie || (!scatter && c.series.length === 1 && ['bar', 'hbar'].includes(c.type) && c.labels.length <= 14);
            return `<c:ser><c:idx val="${i}"/><c:order val="${i}"/><c:tx>${strs(refs.names[i], [s.name || c.title || 'Total'])}</c:tx>${pie ? '' : paint}${['bar', 'hbar'].includes(c.type) ? '<c:invertIfNegative val="0"/>' : ''}${slices}${scatter || c.type === 'area' ? '' : labels(show)}${values}</c:ser>`;
        }).join('');
        const line = (x) => `<c:spPr><a:ln w="9525">${x ? fill(x) : '<a:noFill/>'}</a:ln></c:spPr>`, u = scatter ? c.units?.[1] : c.series[0]?.unit;
        const title = (s) => (s ? `<c:title><c:tx><c:rich><a:bodyPr/><a:lstStyle/><a:p><a:pPr><a:defRPr sz="${size}" b="0"/></a:pPr><a:r><a:rPr lang="fr-FR" sz="${size}" b="0">${fill('#5d5a6b')}</a:rPr><a:t>${esc(s)}</a:t></a:r></a:p></c:rich></c:tx><c:overlay val="0"/></c:title>` : '');
        const axes = pie ? '' : (scatter ? `<c:valAx><c:axId val="1"/><c:scaling><c:orientation val="minMax"/></c:scaling><c:delete val="0"/><c:axPos val="b"/>${title(c.x)}<c:numFmt formatCode="${esc(code(c.units?.[0]))}" sourceLinked="0"/><c:majorTickMark val="none"/><c:minorTickMark val="none"/><c:tickLblPos val="low"/>${line('#b9b5c6')}${txt()}<c:crossAx val="2"/><c:crosses val="autoZero"/></c:valAx>`
            : `<c:catAx><c:axId val="1"/><c:scaling><c:orientation val="${horizontal ? 'maxMin' : 'minMax'}"/></c:scaling><c:delete val="0"/><c:axPos val="${horizontal ? 'l' : 'b'}"/><c:numFmt formatCode="General" sourceLinked="0"/><c:majorTickMark val="none"/><c:minorTickMark val="none"/><c:tickLblPos val="low"/>${line('#b9b5c6')}${txt()}<c:crossAx val="2"/><c:crosses val="autoZero"/><c:auto val="0"/><c:lblAlgn val="ctr"/><c:lblOffset val="100"/><c:noMultiLvlLbl val="1"/></c:catAx>`)
            + `<c:valAx><c:axId val="2"/><c:scaling><c:orientation val="minMax"/></c:scaling><c:delete val="0"/><c:axPos val="${horizontal ? 'b' : 'l'}"/><c:majorGridlines>${line('#e7e5ee')}</c:majorGridlines>${title(scatter ? c.y : '')}<c:numFmt formatCode="${esc(u === '%' ? '0%' : code(u))}" sourceLinked="0"/><c:majorTickMark val="none"/><c:minorTickMark val="none"/><c:tickLblPos val="nextTo"/>${line()}${txt()}<c:crossAx val="1"/><c:crosses val="${horizontal ? 'max' : 'autoZero'}"/><c:crossBetween val="${scatter || c.type === 'area' ? 'midCat' : 'between'}"/></c:valAx>`;
        const head = { doughnutChart: '<c:varyColors val="1"/>', scatterChart: '<c:scatterStyle val="lineMarker"/><c:varyColors val="0"/>', barChart: `<c:barDir val="${horizontal ? 'bar' : 'col'}"/><c:grouping val="${c.stacked ? 'stacked' : 'clustered'}"/><c:varyColors val="0"/>` }[kind] || `<c:grouping val="${c.stacked && c.type === 'area' ? 'stacked' : 'standard'}"/><c:varyColors val="0"/>`;
        const tail = { doughnutChart: '<c:firstSliceAng val="0"/><c:holeSize val="58"/>', barChart: `<c:gapWidth val="50"/>${c.stacked ? '<c:overlap val="100"/>' : ''}<c:axId val="1"/><c:axId val="2"/>`, lineChart: '<c:marker val="1"/><c:axId val="1"/><c:axId val="2"/>' }[kind] || '<c:axId val="1"/><c:axId val="2"/>';
        return `<?xml version="1.0" encoding="UTF-8" standalone="yes"?>\n<c:chartSpace xmlns:c="http://schemas.openxmlformats.org/drawingml/2006/chart" xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><c:roundedCorners val="0"/><c:chart>${c.title ? title(c.title).replaceAll(`sz="${size}" b="0"`, `sz="${Math.round(size * 1.3)}" b="1"`).replace('5d5a6b', '1d1b26') : ''}<c:autoTitleDeleted val="${c.title ? 0 : 1}"/><c:plotArea><c:layout/><c:${kind}>${head}${ser}${tail}</c:${kind}>${axes}</c:plotArea>${c.series.length > 1 || pie ? `<c:legend><c:legendPos val="${pie ? 'r' : 'b'}"/><c:overlay val="0"/>${txt()}</c:legend>` : ''}<c:plotVisOnly val="1"/><c:dispBlanksAs val="gap"/></c:chart><c:spPr><a:noFill/><a:ln><a:noFill/></a:ln></c:spPr>${book ? `<c:externalData r:id="${book}"><c:autoUpdate val="0"/></c:externalData>` : ''}</c:chartSpace>`;
    }
    const drawable = (c) => !['table', 'number'].includes(c.type);

    self.CAMRA_CHARTS = { split, parse, resolve, rows, format, label, layout, height, svg, png, grid, xml, code, drawable, width, clip, INKS, LIGHT, DARK, setLocale: (l) => { locale = l || locale; }, locale: () => locale };
})();
