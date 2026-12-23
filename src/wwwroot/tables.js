/* CAMRA — tables (CSV, Excel): reading them, describing them to the model, and exact calculations on every row.
   Everything is done here, on the customer's device, and no code written by the model is ever run: it only fills in a description
   of the calculation ({ x, y, by, split, where… }), and formulas are read by the small interpreter below.
   The same file in Camra Web (src/assets/) and in the desktop app (src/wwwroot/): change both. Works without a page too (tests).
   self.CAMRA_TABLES = { csv, open, table, profile, query, attach, fromBlock, keep, load, forget, unzip, sheet, value, normal, ref, colName, … } */
(() => {
    'use strict';
    const MAX_ROWS = 500_000, MAX_COLS = 200;
    const MAX_XML = 200 * 1024 * 1024;          // one unzipped part: stops an archive made to fill the memory
    const WHOLE = 60_000;                       // characters: a smaller file is sent whole with its summary, a bigger one as its summary only
    const err = (code, detail) => Object.assign(new Error(detail ? code + ': ' + detail : code), { code, detail });
    const fold = (s) => String(s ?? '').normalize('NFD').replace(/[\u0300-\u036f]/g, '').replace(/\s+/g, ' ').trim().toLowerCase();

    // ------------------------------------------------------------------ CSV
    function delimiter(text) {
        const lines = text.slice(0, 20_000).split(/\r?\n/).filter((l) => l.trim()).slice(0, 20);
        let best = ',', score = -1;
        for (const d of ['\t', ';', ',', '|']) {
            const n = lines.map((l) => l.replace(/"[^"]*"/g, '').split(d).length - 1);
            const usual = [...n].sort((a, b) => a - b)[Math.floor(n.length / 2)] || 0;
            const s = usual ? usual * n.filter((x) => x === usual).length / n.length : 0;
            if (s > score) { score = s; best = d; }
        }
        return best;
    }
    // text → [[cell]]. A cell that starts with "=" keeps the separators between its parentheses: =SUM(B2,B3) needs no quotes.
    function csv(text, sep) {
        const s = String(text ?? '').replace(/^\ufeff/, ''), d = sep || delimiter(s), rows = [];
        let row = [], i = 0;
        const n = s.length;
        while (i < n) {
            let cell = '';
            if (s[i] === '"') {
                for (i++; i < n; i++) {
                    if (s[i] !== '"') { const e = s.indexOf('"', i); const to = e < 0 ? n : e; cell += s.slice(i, to); i = to - 1; } else if (s[i + 1] === '"') { cell += '"'; i++; } else { i++; break; }
                }
                while (i < n && s[i] !== d && s[i] !== '\n' && s[i] !== '\r') cell += s[i++];
            } else if (s[i] === '=') {
                let depth = 0, str = false;
                for (; i < n && s[i] !== '\n' && s[i] !== '\r' && (str || depth > 0 || s[i] !== d); i++) {
                    if (s[i] === '"') str = !str; else if (!str && s[i] === '(') depth++; else if (!str && s[i] === ')') depth--;
                    cell += s[i];
                }
            } else { const from = i; while (i < n && s[i] !== d && s[i] !== '\n' && s[i] !== '\r') i++; cell = s.slice(from, i); }
            row.push(cell);
            if (i < n && s[i] === d) { i++; if (i === n) row.push(''); else continue; }
            if (row.length > 1 || row[0].trim()) rows.push(row);
            row = [];
            if (s[i] === '\r') i++;
            if (s[i] === '\n') i++;
            if (rows.length > MAX_ROWS) break;
        }
        return rows;
    }
    const quote = (v) => { const s = String(v ?? ''); return /[",;\t\n\r]|^\s|\s$/.test(s) ? '"' + s.replaceAll('"', '""') + '"' : s; };
    const toCsv = (rows) => rows.map((r) => r.map(quote).join(',')).join('\n');

    // ------------------------------------------------------------------ zip and Excel files
    async function unzip(buf, max = MAX_XML) {
        const v = new DataView(buf), u8 = new Uint8Array(buf);
        let end = buf.byteLength - 22;
        while (end >= 0 && end > buf.byteLength - 65_558 && v.getUint32(end, true) !== 0x06054b50) end--;
        if (end < 0 || v.getUint32(end, true) !== 0x06054b50) throw err('read');
        const entries = new Map();
        for (let i = 0, at = v.getUint32(end + 16, true), n = v.getUint16(end + 10, true); i < n; i++) {
            if (v.getUint32(at, true) !== 0x02014b50) break;
            const nameLen = v.getUint16(at + 28, true);
            entries.set(new TextDecoder().decode(u8.subarray(at + 46, at + 46 + nameLen)), { method: v.getUint16(at + 10, true), size: v.getUint32(at + 20, true), at: v.getUint32(at + 42, true) });
            at += 46 + nameLen + v.getUint16(at + 30, true) + v.getUint16(at + 32, true);
        }
        return {
            names: [...entries.keys()],
            async xml(name) {
                const e = entries.get(name);
                if (!e) return null;
                const from = e.at + 30 + v.getUint16(e.at + 26, true) + v.getUint16(e.at + 28, true);
                const raw = u8.subarray(from, from + e.size);
                let text = '';
                if (e.method === 0) text = new TextDecoder().decode(raw);
                else {
                    const dec = new TextDecoder(), rd = new Blob([raw]).stream().pipeThrough(new DecompressionStream('deflate-raw')).getReader();
                    for (let total = 0; ;) {
                        const { value, done } = await rd.read();
                        if (done) break;
                        if ((total += value.length) > max) { rd.cancel(); throw err('big'); }
                        text += dec.decode(value, { stream: true });
                    }
                }
                return new DOMParser().parseFromString(text, 'application/xml');
            },
        };
    }
    const all = (node, name) => [...node.getElementsByTagNameNS('*', name)];
    // serial number of a day in Excel ↔ ISO date
    const DAY = 86_400_000, EPOCH = Date.UTC(1899, 11, 30);
    const serial = (iso) => { const m = /^(\d{4})-(\d\d)-(\d\d)(?:[T ](\d\d):(\d\d)(?::(\d\d))?)?/.exec(iso); return m ? (Date.UTC(+m[1], m[2] - 1, +m[3], +(m[4] || 0), +(m[5] || 0), +(m[6] || 0)) - EPOCH) / DAY : NaN; };
    function isoOf(n, system1904) {
        const d = new Date(EPOCH + Math.round((Number(n) + (system1904 ? 1462 : 0)) * 86_400) * 1000);
        if (Number.isNaN(d.getTime())) return String(n);
        const s = d.toISOString();
        return Number(n) % 1 ? s.slice(0, 16) : s.slice(0, 10);
    }
    const isDateFormat = (id, code) => (id >= 14 && id <= 17) || id === 22 || (id >= 27 && id <= 36) || (id >= 50 && id <= 58) || (!!code && /[dy]/i.test(code.replace(/"[^"]*"|\\.|\[[^\]]*\]/g, '')));

    // Excel file → [{ name, rows: [[text]] }], dates written as ISO dates
    async function xlsx(buf, maxText = Infinity) {
        const zip = await unzip(buf);
        const [book, rels, shared, styles] = await Promise.all(['xl/workbook.xml', 'xl/_rels/workbook.xml.rels', 'xl/sharedStrings.xml', 'xl/styles.xml'].map((n) => zip.xml(n)));
        if (!book || !rels) throw err('read');
        const words = shared ? all(shared, 'si').map((si) => all(si, 't').filter((t) => t.parentNode.localName !== 'rPh').map((t) => t.textContent).join('')) : [];
        const codes = new Map(styles ? all(styles, 'numFmt').map((f) => [Number(f.getAttribute('numFmtId')), f.getAttribute('formatCode')]) : []);
        const xfs = styles && all(styles, 'cellXfs')[0];
        const dated = xfs ? [...xfs.children].map((x) => { const id = Number(x.getAttribute('numFmtId')); return isDateFormat(id, codes.get(id)); }) : [];
        const old = /^(1|true)$/.test(all(book, 'workbookPr')[0]?.getAttribute('date1904') || '');
        const target = new Map(all(rels, 'Relationship').map((r) => [r.getAttribute('Id'), r.getAttribute('Target')]));
        const out = [];
        let size = 0;
        for (const s of all(book, 'sheet')) {
            const id = s.getAttributeNS('http://schemas.openxmlformats.org/officeDocument/2006/relationships', 'id') || s.getAttribute('r:id');
            const path = String(target.get(id) || ''), sheet = await zip.xml(path.startsWith('/') ? path.slice(1) : 'xl/' + path);
            if (!sheet) continue;
            const rows = [];
            out.push({ name: s.getAttribute('name'), rows });
            for (const row of all(sheet, 'row')) {
                const cells = [];
                let last = 0;
                for (const c of row.children) {
                    if (c.localName !== 'c') continue;
                    const col = [...(/^[A-Z]+/.exec(c.getAttribute('r') || '')?.[0] || '')].reduce((n, x) => n * 26 + x.charCodeAt(0) - 64, 0) || last + 1;
                    last = col;
                    if (col > MAX_COLS) continue;
                    const type = c.getAttribute('t'), val = all(c, 'v')[0]?.textContent ?? '';
                    cells[col - 1] = type === 's' ? words[Number(val)] ?? '' : type === 'inlineStr' ? all(c, 't').map((t) => t.textContent).join('') : type === 'b' ? (val === '1' ? 'TRUE' : 'FALSE')
                        : val && !type && dated[Number(c.getAttribute('s') || 0)] ? isoOf(val, old) : val && type !== 'str' && type !== 'e' && /\d{16}|e/i.test(val) ? String(Number(Number(val).toPrecision(15))) : val;
                }
                const list = Array.from(cells, (x) => x ?? '');
                if (list.some((x) => x.trim())) { rows.push(list); size += list.reduce((n, x) => n + x.length + 1, 0); }
                if (rows.length > MAX_ROWS || size > maxText) break;
            }
            if (size > maxText) break;
        }
        return out;
    }

    function decode(buf) {
        const u8 = new Uint8Array(buf);
        const utf16 = u8[0] === 0xff && u8[1] === 0xfe ? 'utf-16le' : u8[0] === 0xfe && u8[1] === 0xff ? 'utf-16be' : null;
        if (utf16) return new TextDecoder(utf16).decode(buf);
        if (u8.subarray(0, 8000).includes(0)) throw err('type');
        try { return new TextDecoder('utf-8', { fatal: true }).decode(buf); } catch { return new TextDecoder('windows-1252').decode(buf); }
    }

    // ------------------------------------------------------------------ typed columns
    const RE_NUM = /^\(?[-+−]?\s?(?:[€$£¥]\s?)?\d[\d\s\u00a0\u202f.,'’]*(?:e[-+]?\d+)?\s?(?:%|€|\$|£|¥|eur|usd|gbp|chf)?\)?$/i;
    // decimal: the character that marks the decimals in this column
    function number(s, decimal = '.') {
        let x = String(s ?? '').trim();
        if (!RE_NUM.test(x)) return NaN;
        const minus = /^\(.*\)$/.test(x) || /^[-−(]/.test(x), percent = x.endsWith('%');
        x = x.replace(/[^\d.,e+-]|^[-+−]/gi, '').replace(/eur?|usd|gbp|chf/gi, '').replace(/^[-+]/, '');
        x = decimal === ',' ? x.replace(/\./g, '').replace(',', '.') : x.replace(/,/g, '');
        const n = x === '' ? NaN : Number(x);
        return (minus ? -n : n) / (percent ? 100 : 1);
    }
    function decimalOf(values, sep) {
        let comma = 0, dot = 0, both = 0;
        for (const v of values) {
            const s = v.replace(/[^\d.,]/g, ''), c = s.lastIndexOf(','), d = s.lastIndexOf('.');
            if (c >= 0 && d >= 0) both += c > d ? 1 : -1;
            else if (c >= 0) { if (s.indexOf(',') !== c) dot++; else if (s.length - c - 1 !== 3 || sep === ';' || sep === '\t' || /^0,/.test(s)) comma++; else dot += .5; }
            else if (d >= 0) { if (s.indexOf('.') !== d) comma++; else dot++; }
        }
        return both ? (both > 0 ? ',' : '.') : comma > dot ? ',' : '.';
    }
    const p2 = (n) => String(n).padStart(2, '0');
    const RE_ISO = /^(\d{4})[-/.](\d{1,2})(?:[-/.](\d{1,2}))?(?:[T ](\d{1,2}):(\d\d)(?::\d\d(?:\.\d+)?)?\s*(?:Z|[+-]\d\d:?\d\d)?)?$/, RE_DMY = /^(\d{1,2})[-/.](\d{1,2})[-/.](\d{4}|\d\d)(?:[ T,]+(\d{1,2}):(\d\d)(?::\d\d)?(?:\s*(am|pm))?)?$/i;
    function date(s, monthFirst) {
        let m = RE_ISO.exec(s), y, mo, d, hh, mm;
        if (m) [, y, mo, d = 1, hh, mm] = m;
        else if ((m = RE_DMY.exec(s))) {
            [, d, mo, y, hh, mm] = m;
            if (monthFirst) [d, mo] = [mo, d];
            if (y.length === 2) y = (Number(y) > 69 ? '19' : '20') + y;
            if (m[6]) hh = String(Number(hh) % 12 + (/pm/i.test(m[6]) ? 12 : 0));
        } else return null;
        if (mo < 1 || mo > 12 || d < 1 || d > new Date(Date.UTC(+y, +mo, 0)).getUTCDate() || hh > 23) return null;
        return `${y}-${p2(mo)}-${p2(d)}` + (hh !== undefined && !(Number(hh) === 0 && mm === '00') ? `T${p2(hh)}:${mm}` : '');
    }
    const EMPTY = /^(?:|-|—|n\/?a|null|none|nan|#n\/a)$/i;

    function column(name, raw, sep) {
        const filled = raw.filter((v) => !EMPTY.test(v)), sample = filled.length > 5000 ? filled.filter((_, i) => i % Math.ceil(filled.length / 5000) === 0) : filled;
        const base = { name, empty: raw.length - filled.length };
        const mostly = (f) => sample.length > 0 && sample.filter(f).length >= sample.length * .95;
        if (mostly((v) => RE_ISO.test(v) || RE_DMY.test(v))) {
            const parts = sample.map((v) => RE_DMY.exec(v)).filter(Boolean);
            const monthFirst = parts.some((m) => m[2] > 12) && !parts.some((m) => m[1] > 12);
            if (mostly((v) => date(v, monthFirst))) return { ...base, type: 'date', values: raw.map((v) => (EMPTY.test(v) ? null : date(v, monthFirst))) };
        }
        // 00123, 0612345678: a code or a phone number, not a quantity
        if (mostly((v) => RE_NUM.test(v)) && !sample.some((v) => /^0\d+$/.test(v) || /^\+?\d{2}(?: \d\d){4}$/.test(v))) {
            const decimal = decimalOf(sample, sep), percent = sample.every((v) => v.endsWith('%'));
            const unit = percent ? '%' : ['€', '$', '£', '¥'].find((u) => sample.filter((v) => v.includes(u)).length > sample.length / 2) || '';
            const values = raw.map((v) => { const n = EMPTY.test(v) ? NaN : number(v, decimal); return Number.isNaN(n) ? null : n; });
            return { ...base, type: 'number', unit, values, empty: values.filter((v) => v === null).length };
        }
        return { ...base, type: 'text', values: raw.map((v) => (EMPTY.test(v) ? null : v)) };
    }

    // [[text]] → { name, n, columns: [{ name, type, unit, values, empty }], cut }
    function table(rows, name = '', sep = ',') {
        const clean = rows.map((r) => r.map((c) => String(c ?? '').trim()));
        const width = (r) => r.filter((c) => c !== '').length;
        const widths = clean.slice(0, 200).map(width).sort((a, b) => a - b), usual = widths[Math.floor(widths.length / 2)] || 1;
        let top = clean.findIndex((r) => width(r) >= Math.max(1, usual * .6));     // a title above the table is not its first line
        if (top < 0) top = 0;
        const first = clean[top] || [], looksData = first.some((c) => c && (RE_NUM.test(c) || RE_ISO.test(c) || RE_DMY.test(c)) && !/^(19|20)\d\d$/.test(c));
        const body = clean.slice(looksData ? top : top + 1), cols = Math.min(MAX_COLS, clean.slice(top, top + 1000).reduce((n, r) => Math.max(n, r.length), 0));
        const seen = new Map(), columns = [];
        for (let i = 0; i < cols; i++) {
            const values = body.map((r) => r[i] ?? '');
            let label = (looksData ? '' : first[i] || '').replace(/\s+/g, ' ').slice(0, 80);
            if (!label) { if (values.every((v) => !v)) continue; label = 'Colonne ' + (i + 1); }
            const k = fold(label), times = (seen.get(k) || 0) + 1;
            seen.set(k, times);
            columns.push(column(times > 1 ? `${label} (${times})` : label, values, sep));
        }
        return { name, n: body.length, columns, cut: rows.length > MAX_ROWS };
    }

    // name and content of a file → [table]
    async function open(name, buf) {
        const excel = /\.xls[xm]$/i.test(name);
        if (excel) return (await xlsx(buf)).filter((s) => s.rows.length).map((s) => table(s.rows, s.name));
        const text = typeof buf === 'string' ? buf : decode(buf), sep = delimiter(text);
        return [table(csv(text, sep), name.replace(/^.*[\\/]/, '').replace(/\.\w+$/, ''), sep)];
    }
    const RE_FILE = /\.(csv|tsv|xlsx|xlsm)$/i;

    // ------------------------------------------------------------------ formulas (Excel's own, and [Column] in a calculation)
    const FR = { SOMME: 'SUM', MOYENNE: 'AVERAGE', NB: 'COUNT', NBVAL: 'COUNTA', 'NB.VIDE': 'COUNTBLANK', 'SOMME.SI': 'SUMIF', 'NB.SI': 'COUNTIF', 'MOYENNE.SI': 'AVERAGEIF', 'SOMME.SI.ENS': 'SUMIFS', 'NB.SI.ENS': 'COUNTIFS', SI: 'IF', SIERREUR: 'IFERROR', ET: 'AND', OU: 'OR', NON: 'NOT',
        ARRONDI: 'ROUND', 'ARRONDI.SUP': 'ROUNDUP', 'ARRONDI.INF': 'ROUNDDOWN', ENT: 'INT', RACINE: 'SQRT', PUISSANCE: 'POWER', MEDIANE: 'MEDIAN', PRODUIT: 'PRODUCT', SOMMEPROD: 'SUMPRODUCT', RECHERCHEV: 'VLOOKUP', EQUIV: 'MATCH', CONCATENER: 'CONCATENATE', GAUCHE: 'LEFT', DROITE: 'RIGHT', STXT: 'MID', NBCAR: 'LEN', MAJUSCULE: 'UPPER', MINUSCULE: 'LOWER', SUPPRESPACE: 'TRIM', ANNEE: 'YEAR', MOIS: 'MONTH', JOUR: 'DAY', RANG: 'RANK', VPM: 'PMT', 'GRANDE.VALEUR': 'LARGE', 'PETITE.VALEUR': 'SMALL', ECARTYPE: 'STDEV' };
    const RE_TOKEN = /\s+|"(?:[^"]|"")*"|(?:'(?:[^']|'')+'|[A-Za-z_À-ÿ][\wÀ-ÿ.]*)!|\$?[A-Za-z]{1,3}\$?\d+(?![\w(.])|\$?[A-Za-z]{1,3}:\$?[A-Za-z]{1,3}(?![\w(])|\[[^\]]+\]|\d+(?:\.\d+)?(?:[eE][+-]?\d+)?|\.\d+|[A-Za-z_À-ÿ][\wÀ-ÿ.]*|<>|<=|>=|[-+*/^&=<>%(),;:{}]/y;
    function tokens(src) {
        const s = String(src).replace(/^\s*=/, ''), out = [];
        RE_TOKEN.lastIndex = 0;
        for (let at = 0; at < s.length; at = RE_TOKEN.lastIndex) {
            RE_TOKEN.lastIndex = at;
            const m = RE_TOKEN.exec(s);
            if (!m) throw err('formula', s.slice(at, at + 20));
            const v = m[0];
            if (!v.trim()) continue;
            const kind = v[0] === '"' ? 'str' : v.endsWith('!') ? 'sheet' : v[0] === '[' ? 'col' : /^[\d.]/.test(v) ? 'num' : /^\$?[A-Za-z]{1,3}\$?\d+$/.test(v) ? 'cell' : /^\$?[A-Za-z]{1,3}:\$?[A-Za-z]{1,3}$/.test(v) ? 'cols' : /^[A-Za-z_À-ÿ]/.test(v) ? 'name' : 'op';
            out.push({ kind, v: kind === 'op' && v === ';' ? ',' : kind === 'name' ? (FR[v.normalize('NFD').replace(/[\u0300-\u036f]/g, '').toUpperCase()] || v.toUpperCase()) : kind === 'cell' || kind === 'cols' ? v.toUpperCase() : v });
        }
        return out;
    }
    // the formula as the file must hold it: English names, commas, no "="
    const normal = (src) => tokens(src).map((t) => t.v).join('');
    function parseFormula(src) {
        const list = tokens(src);
        let i = 0, depth = 0;
        const is = (v) => list[i]?.kind === 'op' && list[i].v === v, eat = (v) => { if (!is(v)) throw err('formula', src); i++; };
        const LEVELS = [['=', '<>', '<', '>', '<=', '>='], ['&'], ['+', '-'], ['*', '/'], ['^']];
        function binary(l) {
            if (l === LEVELS.length) return unary();
            let a = binary(l + 1);
            while (list[i]?.kind === 'op' && LEVELS[l].includes(list[i].v)) { const op = list[i++].v; a = { op, a, b: binary(l + 1) }; }
            return a;
        }
        function unary() {
            if (is('-')) { i++; return { op: 'neg', a: unary() }; }
            if (is('+')) { i++; return unary(); }
            let a = atom();
            while (is('%')) { i++; a = { op: '%', a }; }
            return a;
        }
        function atom() {
            if (++depth > 400) throw err('formula', src);
            const t = list[i++];
            if (!t) throw err('formula', src);
            if (t.kind === 'num') return { k: Number(t.v) };
            if (t.kind === 'str') return { k: t.v.slice(1, -1).replaceAll('""', '"') };
            if (t.kind === 'col') return { col: t.v.slice(1, -1) };
            if (t.kind === 'op' && t.v === '(') { const a = binary(0); eat(')'); return a; }
            let sheet = null, c = t;
            if (t.kind === 'sheet') { sheet = t.v.slice(0, -1).replace(/^'|'$/g, '').replaceAll("''", "'"); c = list[i++]; }
            if (c?.kind === 'cols') return { range: c.v.replaceAll('$', '').split(':').map((x) => ref(x + '1')).map(([col], n) => [col, n ? Infinity : 0]), sheet };
            if (c?.kind === 'cell') {
                const a = ref(c.v);
                if (is(':')) { i++; const e = list[i++]; if (e?.kind !== 'cell') throw err('formula', src); return { range: [a, ref(e.v)], sheet }; }
                return { cell: a, sheet };
            }
            if (t.kind === 'name') {
                if (t.v === 'TRUE' || t.v === 'FALSE') { if (is('(')) { i++; eat(')'); } return { k: t.v === 'TRUE' }; }
                eat('(');
                const args = [];
                if (!is(')')) for (;;) { args.push(is(',') || is(')') ? { k: null } : binary(0)); if (!is(',')) break; i++; }
                eat(')');
                return { fn: t.v, args };
            }
            throw err('formula', src);
        }
        const tree = binary(0);
        if (i < list.length) throw err('formula', src);
        return tree;
    }
    // "B12" → [column, row], from 0
    const ref = (s) => { const m = /^\$?([A-Z]{1,3})\$?(\d+)$/i.exec(s); return m ? [[...m[1].toUpperCase()].reduce((n, x) => n * 26 + x.charCodeAt(0) - 64, 0) - 1, Number(m[2]) - 1] : null; };
    const colName = (i) => { let s = ''; for (let n = i + 1; n > 0; n = Math.floor((n - 1) / 26)) s = String.fromCharCode(65 + (n - 1) % 26) + s; return s; };

    const bad = (code) => Object.assign(new Error(code), { cell: code });          // an error as Excel shows it: #DIV/0!
    const num = (v) => { if (Array.isArray(v)) v = v.flat()[0]; if (v === null || v === undefined || v === '') return 0; if (typeof v === 'number') return v; if (typeof v === 'boolean') return v ? 1 : 0; const n = Number(v); if (Number.isNaN(n)) throw bad('#VALUE!'); return n; };
    const one = (v) => (Array.isArray(v) ? v.flat()[0] ?? null : v);
    const str = (v) => { v = one(v); return v === null || v === undefined ? '' : v === true ? 'TRUE' : v === false ? 'FALSE' : typeof v === 'number' ? String(Number(v.toPrecision(15))) : String(v); };
    const nums = (args) => args.flatMap((a) => (Array.isArray(a) ? a.flat().filter((x) => typeof x === 'number') : a === null ? [] : [num(a)]));
    const cmp = (a, b) => { a = one(a) ?? (typeof b === 'string' ? '' : 0); b = one(b) ?? (typeof a === 'string' ? '' : 0); const rank = (x) => (typeof x === 'number' ? 0 : typeof x === 'string' ? 1 : 2); if (rank(a) !== rank(b)) return rank(a) - rank(b); if (typeof a === 'string') { a = a.toLowerCase(); b = b.toLowerCase(); } return a < b ? -1 : a > b ? 1 : 0; };
    const compare = { '=': (c) => c === 0, '<>': (c) => c !== 0, '<': (c) => c < 0, '>': (c) => c > 0, '<=': (c) => c <= 0, '>=': (c) => c >= 0 };
    // the condition of SUMIF & co: ">100", "Nord", "a*"
    function test(cond) {
        cond = one(cond);
        const m = typeof cond === 'string' ? /^(<>|<=|>=|=|<|>)?([\s\S]*)$/.exec(cond) : null;
        const op = m?.[1] || '=', want = m ? (m[2] !== '' && !Number.isNaN(Number(m[2])) ? Number(m[2]) : m[2]) : cond;
        if (typeof want === 'string' && /[*?]/.test(want) && (op === '=' || op === '<>')) {
            // read with two pointers, not with a regular expression: "*a*a*a*a*b" would freeze the page
            const like = (s) => { const p = want.toLowerCase(); s = str(s).toLowerCase(); let i = 0, j = 0, star = -1, from = 0; while (i < s.length) { if (p[j] === '*') { star = j++; from = i; } else if (j < p.length && (p[j] === '?' || p[j] === s[i])) { i++; j++; } else if (star >= 0) { j = star + 1; i = ++from; } else return false; } while (p[j] === '*') j++; return j === p.length; };
            return op === '=' ? like : (v) => !like(v);
        }
        return (v) => { v = v ?? ''; if (typeof v !== typeof want) return op === '<>'; return compare[op](cmp(v, want)); };
    }
    const round = (x, d, f = Math.round) => { const k = 10 ** Math.trunc(d), v = Math.abs(x) * k; return Math.sign(x) * f(Number(v.toPrecision(15))) / k; };
    const mean = (l) => { if (!l.length) throw bad('#DIV/0!'); return total(l) / l.length; };
    const total = (l) => { let s = 0, c = 0; for (const x of l) { const y = s + x; c += Math.abs(s) >= Math.abs(x) ? s - y + x : x - y + s; s = y; } return s + c; };   // Neumaier: 0.1 + 0.2 many times stays exact
    const most = (l, f) => { let r = l.length ? l[0] : 0; for (const x of l) if (f(x, r)) r = x; return r; };
    const median = (l) => { if (!l.length) throw bad('#NUM!'); const s = Float64Array.from(l).sort(), m = s.length >> 1; return s.length % 2 ? s[m] : (s[m - 1] + s[m]) / 2; };
    const stdev = (l) => { if (l.length < 2) throw bad('#DIV/0!'); const m = mean(l); return Math.sqrt(total(l.map((x) => (x - m) ** 2)) / (l.length - 1)); };
    const picked = (range, pairs) => { const v = range.flat(), t = pairs.map(([r, c]) => [r.flat(), test(c)]); return v.filter((_, i) => t.every(([r, f]) => f(r[i]))); };
    const pairs = (a) => Array.from({ length: a.length >> 1 }, (_, i) => [a[i * 2], a[i * 2 + 1]]);
    const day = (v) => new Date(EPOCH + Math.floor(num(v)) * DAY);
    const F = {
        SUM: (...a) => total(nums(a)), AVERAGE: (...a) => mean(nums(a)), MIN: (...a) => most(nums(a), (x, r) => x < r), MAX: (...a) => most(nums(a), (x, r) => x > r), COUNT: (...a) => nums(a.filter((x) => Array.isArray(x) || typeof x === 'number')).length,
        COUNTA: (...a) => a.flat(2).filter((x) => x !== null && x !== '').length, COUNTBLANK: (a) => a.flat().filter((x) => x === null || x === '').length, PRODUCT: (...a) => nums(a).reduce((x, y) => x * y, 1), MEDIAN: (...a) => median(nums(a)), STDEV: (...a) => stdev(nums(a)), 'STDEV.S': (...a) => stdev(nums(a)),
        ABS: (a) => Math.abs(num(a)), ROUND: (a, d) => round(num(a), num(d)), ROUNDUP: (a, d) => round(num(a), num(d), Math.ceil), ROUNDDOWN: (a, d) => round(num(a), num(d), Math.floor), INT: (a) => Math.floor(num(a)), MOD: (a, b) => { if (!num(b)) throw bad('#DIV/0!'); return num(a) - num(b) * Math.floor(num(a) / num(b)); },
        SQRT: (a) => { if (num(a) < 0) throw bad('#NUM!'); return Math.sqrt(num(a)); }, POWER: (a, b) => num(a) ** num(b), EXP: (a) => Math.exp(num(a)), LN: (a) => { if (num(a) <= 0) throw bad('#NUM!'); return Math.log(num(a)); }, LOG10: (a) => Math.log10(num(a)),
        AND: (...a) => a.flat(2).filter((x) => x !== null).every((x) => !!num(x)), OR: (...a) => a.flat(2).some((x) => !!num(x)), NOT: (a) => !num(a),
        SUMIF: (r, c, s) => total(picked(s || r, [[r, c]]).filter((x) => typeof x === 'number')), COUNTIF: (r, c) => r.flat().filter(test(c)).length, AVERAGEIF: (r, c, s) => mean(picked(s || r, [[r, c]]).filter((x) => typeof x === 'number')),
        SUMIFS: (s, ...a) => total(picked(s, pairs(a)).filter((x) => typeof x === 'number')), COUNTIFS: (...a) => picked(a[0], pairs(a)).length, AVERAGEIFS: (s, ...a) => mean(picked(s, pairs(a)).filter((x) => typeof x === 'number')),
        SUMPRODUCT: (...a) => { const l = a.map((x) => (Array.isArray(x) ? x.flat() : [x])); return total(l[0].map((_, i) => l.reduce((p, r) => p * (typeof r[i] === 'number' ? r[i] : 0), 1))); },
        VLOOKUP: (v, r, c, near) => { const hit = near === undefined || num(near) ? r.filter((x) => cmp(x[0], v) <= 0).pop() : r.find((x) => cmp(x[0], v) === 0); if (!hit) throw bad('#N/A'); if (num(c) > hit.length) throw bad('#REF!'); return hit[num(c) - 1]; },
        MATCH: (v, r, how) => { const l = r.flat(), h = how === undefined ? 1 : num(how), i = h === 0 ? l.findIndex((x) => cmp(x, v) === 0) : l.reduce((n, x, j) => ((h > 0 ? cmp(x, v) <= 0 : cmp(x, v) >= 0) ? j : n), -1); if (i < 0) throw bad('#N/A'); return i + 1; },
        INDEX: (r, a, b) => { const x = r.length === 1 && b === undefined ? r[0][num(a) - 1] : r[num(a) - 1]?.[b === undefined ? 0 : num(b) - 1]; if (x === undefined) throw bad('#REF!'); return x; },
        LARGE: (r, k) => { const x = nums([r]).sort((a, b) => b - a)[num(k) - 1]; if (x === undefined) throw bad('#NUM!'); return x; }, SMALL: (r, k) => { const x = nums([r]).sort((a, b) => a - b)[num(k) - 1]; if (x === undefined) throw bad('#NUM!'); return x; },
        RANK: (v, r, up) => { const x = num(v); return 1 + nums([r]).filter((y) => (up && num(up) ? y < x : y > x)).length; },
        CONCATENATE: (...a) => a.map(str).join(''), CONCAT: (...a) => a.flat(2).map(str).join(''), LEFT: (s, n) => str(s).slice(0, n === undefined ? 1 : num(n)), RIGHT: (s, n) => { const k = n === undefined ? 1 : num(n); return k ? str(s).slice(-k) : ''; }, MID: (s, a, n) => str(s).substr(num(a) - 1, num(n)), LEN: (s) => str(s).length, UPPER: (s) => str(s).toUpperCase(), LOWER: (s) => str(s).toLowerCase(), TRIM: (s) => str(s).trim().replace(/ +/g, ' '),
        YEAR: (d) => day(d).getUTCFullYear(), MONTH: (d) => day(d).getUTCMonth() + 1, DAY: (d) => day(d).getUTCDate(), DATE: (y, m, d) => (Date.UTC(num(y), num(m) - 1, num(d)) - EPOCH) / DAY,
        PMT: (r, n, p, f = 0) => { r = num(r); n = num(n); p = num(p); f = num(f); return r ? -(p * (1 + r) ** n + f) * r / ((1 + r) ** n - 1) : -(p + f) / n; },
    };
    // env: { cell(sheet, col, row), range(sheet, from, to), col(name) }
    function run(t, env) {
        if ('k' in t) return t.k;
        if (t.cell) return env.cell(t.sheet, t.cell[0], t.cell[1]);
        if (t.range) return env.range(t.sheet, t.range[0], t.range[1]);
        if (t.col !== undefined) return env.col(t.col);
        if (t.fn === 'IF') return num(run(t.args[0], env)) ? run(t.args[1] || { k: true }, env) : t.args[2] ? run(t.args[2], env) : false;
        if (t.fn === 'IFERROR') { try { return run(t.args[0], env); } catch (e) { if (!e.cell) throw e; return run(t.args[1] || { k: '' }, env); } }
        if (t.fn) { if (!Object.hasOwn(F, t.fn)) throw err('unknown', t.fn); return F[t.fn](...t.args.map((a) => run(a, env))); }
        if (t.op === 'neg') return -num(run(t.a, env));
        if (t.op === '%') return num(run(t.a, env)) / 100;
        const a = run(t.a, env), b = run(t.b, env);
        if (compare[t.op]) return compare[t.op](cmp(a, b));
        if (t.op === '&') return str(a) + str(b);
        const x = num(a), y = num(b);
        if (t.op === '/' && y === 0) throw bad('#DIV/0!');
        return t.op === '+' ? x + y : t.op === '-' ? x - y : t.op === '*' ? x * y : t.op === '/' ? x / y : x ** y;
    }

    // ---- a spreadsheet written by the model: "## Sheet" + CSV with formulas → typed cells with their calculated values
    // cell: { v, f, fmt } — v: number, text, boolean, null or an Excel error; f: formula; fmt: '', int, dec, pct, cur, date, datetime
    function typed(raw) {
        const s = String(raw ?? '').trim();
        if (s === '') return { v: null, fmt: '' };
        if (s[0] === '=' && s.length > 1) return { v: null, f: s, fmt: '' };
        if (s[0] === "'") return { v: s.slice(1), fmt: '' };
        if (/^(true|false|vrai|faux)$/i.test(s)) return { v: /^(true|vrai)$/i.test(s), fmt: '' };
        const d = /^\d{4}-\d\d-\d\d/.test(s) || /^\d{1,2}\/\d{1,2}\/\d{4}$/.test(s) ? date(s) : null;
        if (d) return { v: serial(d), fmt: d.length > 10 ? 'datetime' : 'date' };
        if (RE_NUM.test(s) && !/^0\d/.test(s) && !/^\+?\d{2}(?: \d\d){4}$/.test(s) && s.replace(/\D/g, '').length < 16) {
            const n = number(s, decimalOf([s], ';'));
            const cur = /€|eur/i.test(s) ? '€' : /\$|usd/i.test(s) ? '$' : /£|gbp/i.test(s) ? '£' : /¥/.test(s) ? '¥' : '';
            if (!Number.isNaN(n)) return { v: n, fmt: s.endsWith('%') ? 'pct' : cur ? 'cur' + cur : '' };
        }
        return { v: s, fmt: '' };
    }
    function sheet(list) {                              // [{ name, rows: [[raw]] }] → the same with cells
        const book = list.map((s) => ({ name: s.name, rows: s.rows.map((r) => r.map(typed)) }));
        const find = (name, own) => { if (name === null || name === undefined) return own; const i = book.findIndex((s) => fold(s.name) === fold(name)); if (i < 0) throw bad('#REF!'); return i; };
        const state = new Map();
        let deep = 0;
        function get(si, c, r) {
            const cell = book[si].rows[r]?.[c];
            if (!cell) return null;
            if (!cell.f) return cell.v;
            const key = si + ':' + c + ':' + r, was = state.get(key);
            if (was === 'busy') throw bad('#REF!');                    // a formula that needs itself
            if (!was) {
                state.set(key, 'busy');
                try {
                    if (++deep > 900) throw err('unknown', 'depth');
                    const v = one(run(parseFormula(cell.f), {
                        cell: (s, x, y) => get(find(s, si), x, y),
                        range: (s, [x1, y1], [x2, y2]) => {
                            const at = find(s, si), rows = [], bottom = Math.min(Math.max(y1, y2), book[at].rows.length - 1);
                            for (let y = Math.min(y1, y2); y <= bottom; y++) { const row = []; for (let x = Math.min(x1, x2); x <= Math.max(x1, x2); x++) row.push(get(at, x, y)); rows.push(row); }
                            return rows;
                        },
                        col: () => { throw bad('#NAME?'); },
                    }));
                    cell.v = typeof v === 'number' && !Number.isFinite(v) ? '#NUM!' : v ?? 0;
                    if (cell.v === '#NUM!') cell.e = true;
                } catch (e) { if (e.cell) { cell.v = e.cell; cell.e = true; } else { cell.v = null; cell.unknown = true; } }
                deep--;
                state.set(key, 'done');
            }
            if (cell.e) throw bad(cell.v);
            if (cell.unknown) throw err('unknown', 'cell');            // calculated by Excel when the file is opened
            return cell.v;
        }
        book.forEach((s, si) => s.rows.forEach((row, r) => row.forEach((cell, c) => { if (cell.f) try { get(si, c, r); } catch { /* kept in the cell */ } })));
        // a formula is shown like the numbers it is made of: those of its column, else of its row
        for (const s of book) {
            const usual = (cells) => { const n = new Map(); for (const x of cells) if (x && typeof x.v === 'number' && x.fmt) n.set(x.fmt, (n.get(x.fmt) || 0) + 1); return [...n].sort((a, b) => b[1] - a[1])[0]?.[0] || ''; };
            const known = (cells) => usual(cells.filter((x) => x && !x.f)), byCol = [], later = [];
            for (const row of s.rows) for (const [c, cell] of row.entries()) if (cell.f && typeof cell.v !== 'string' && typeof cell.v !== 'boolean') {
                byCol[c] ??= known(s.rows.map((r) => r[c]));
                const percent = typeof cell.v === 'number' && Math.abs(cell.v) <= 5 && cell.f.includes('/') && /%|\bparts?\b|taux|share|rate|marge|margin|anteil|quota|cuota|parte|доля|占比|率/i.test(String(s.rows[0]?.[c]?.v ?? '')), free = cell.f.includes('/') || /\bCOUNTA?(IFS?)?\b|\bNB/i.test(cell.f);
                cell.fmt = byCol[c] || (percent ? 'pct' : free ? '' : known(row.filter((x) => x.fmt !== 'date')));
                if (!cell.fmt && !free) later.push([cell, c]);
            }
            for (const [cell, c] of later) cell.fmt = usual(s.rows.map((r) => r[c]));          // a total of formulas
        }
        return book;
    }

    // ------------------------------------------------------------------ calculations described by the model
    const AGG = { sum: 'sum', somme: 'sum', total: 'sum', avg: 'avg', mean: 'avg', average: 'avg', moyenne: 'avg', min: 'min', max: 'max', count: 'count', nombre: 'count', median: 'median', mediane: 'median', distinct: 'distinct', stdev: 'stdev' };
    const AGGS = {
        sum: (l) => total(l), avg: (l) => (l.length ? mean(l) : null), min: (l) => (l.length ? most(l, (x, r) => x < r) : null), max: (l) => (l.length ? most(l, (x, r) => x > r) : null), median: (l) => (l.length ? median(l) : null), stdev: (l) => (l.length > 1 ? stdev(l) : null),
        count: (l) => l.length, distinct: (l) => new Set(l).size,
    };
    const find = (t, name) => { const k = fold(String(name).replace(/^\[|\]$/g, '')), hit = t.columns.find((c) => c.name === name) || t.columns.find((c) => fold(c.name) === k); if (!hit) throw err('column', String(name)); return hit; };
    const known = (t, name) => { try { return find(t, name); } catch { return null; } };
    // a column, or a calculation on columns: "[Price]*[Quantity]" → row → value
    function getter(t, what) {
        const c = known(t, what);
        if (c) return { at: (i) => c.values[i], unit: c.unit || '', type: c.type };
        let src = String(what);
        if (!src.includes('[')) for (const n of [...t.columns].map((x) => x.name).sort((a, b) => b.length - a.length)) src = src.split(/(\[[^\]]*\])/).map((p) => (p[0] === '[' ? p : p.replaceAll(n, `[${n}]`))).join('');
        if (!src.includes('[')) throw err('column', what);
        const tree = parseFormula(src), cols = new Map();
        for (const m of src.matchAll(/\[([^\]]+)\]/g)) cols.set(m[1], find(t, m[1]));
        const unit = [...cols.values()].map((x) => x.unit).find((u) => u && u !== '%') || '';
        return { unit: /\//.test(src) ? '' : unit, type: 'number', at: (i) => {
            let hole = false;
            try { const v = one(run(tree, { col: (n) => { const x = cols.get(n), v = x.values[i]; if (v === null) hole = true; return x.type === 'date' && v ? serial(v) : v; }, cell: () => { throw bad('#REF!'); }, range: () => { throw bad('#REF!'); } })); return hole || (typeof v === 'number' && !Number.isFinite(v)) ? null : v; } catch (e) { if (e.cell) return null; throw e; }
        } };
    }
    function measures(t, spec) {
        const list = (Array.isArray(spec.y) ? spec.y : [spec.y ?? 'count']).slice(0, 8);
        return list.map((y) => {
            const o = y && typeof y === 'object' ? y : { col: y }, src = String(o.expr ?? o.col ?? o.column ?? 'count').trim();
            const m = known(t, src) ? null : /^([a-zé]+)\s*\(([\s\S]*)\)$/i.exec(src), f = m && AGG[fold(m[1])];
            let agg = AGG[fold(o.agg ?? spec.agg ?? '')] || 'sum', what = src;
            if (f) { agg = f; what = m[2].trim(); }
            if (/^(count|nombre|\*|)$/i.test(what) && !known(t, what) || (agg === 'count' && what === '*')) return { name: String(o.name || words.count), agg: 'count', unit: '', at: () => 1, all: true };
            const g = getter(t, what);
            if (g.type !== 'number' && !['count', 'distinct'].includes(agg)) { if (f || o.agg || spec.agg) throw err('number', what); agg = 'count'; }
            return { name: String(o.name || what.replace(/[[\]]/g, '') + (agg === 'sum' ? '' : ` (${words[agg]})`)), agg, unit: ['count', 'distinct'].includes(agg) ? '' : g.unit, at: g.at };
        });
    }
    function filter(t, where) {
        const list = (Array.isArray(where) ? (where.length && !Array.isArray(where[0]) && typeof where[0] !== 'object' ? [where] : where) : where ? [where] : []).map((w) => (Array.isArray(w) ? w : [w.col ?? w.column, w.op ?? '=', w.value]));
        const tests = list.map(([name, op, value]) => {
            const c = find(t, name), o = String(op).toLowerCase().trim();
            const conv = (v) => (c.type === 'number' ? (typeof v === 'number' ? v : number(v, decimalOf([String(v)], ';'))) : c.type === 'date' ? date(String(v)) || String(v) : fold(v));
            const own = (i) => (c.values[i] === null ? null : c.type === 'text' ? fold(c.values[i]) : c.values[i]);
            if (o === 'empty') return (i) => c.values[i] === null;
            if (o === 'notempty' || o === 'not empty') return (i) => c.values[i] !== null;
            if (o === 'contains') return (i) => fold(c.values[i]).includes(fold(value));
            if (o === 'in' || o === 'not in' || Array.isArray(value)) { const set = new Set((Array.isArray(value) ? value : [value]).map(conv)), yes = o !== 'not in' && o !== '!='; return (i) => set.has(own(i)) === yes; }
            const want = conv(value), f = { '=': (a) => a === want, '==': (a) => a === want, '!=': (a) => a !== want, '<>': (a) => a !== want, '>': (a) => a > want, '>=': (a) => a >= want, '<': (a) => a < want, '<=': (a) => a <= want }[o];
            if (!f) throw err('spec', 'where ' + op);
            // a day includes its hours, a month its days: "<= 2026-03" keeps all of March
            if (c.type === 'date') return (i) => c.values[i] !== null && f(c.values[i].slice(0, want.length === 10 ? 10 : undefined));
            return (i) => own(i) !== null && f(own(i));
        });
        const out = [];
        for (let i = 0; i < t.n; i++) if (tests.every((f) => f(i))) out.push(i);
        return out;
    }
    function week(iso) {                                // Monday of the week
        const d = new Date(iso.slice(0, 10) + 'T00:00:00Z');
        d.setUTCDate(d.getUTCDate() - (d.getUTCDay() + 6) % 7);
        return d.toISOString().slice(0, 10);
    }
    const PERIOD = { hour: (d) => (d.length > 10 ? d.slice(0, 13) + ':00' : d), day: (d) => d.slice(0, 10), week, month: (d) => d.slice(0, 7), quarter: (d) => d.slice(0, 4) + '-T' + Math.ceil(d.slice(5, 7) / 3), year: (d) => d.slice(0, 4),
        weekday: (d) => String((new Date(d.slice(0, 10) + 'T00:00:00Z').getUTCDay() + 6) % 7 + 1), monthofyear: (d) => d.slice(5, 7) };
    const MAX_SERIES = 7;
    const words = { other: 'Autres', count: 'Nombre', distinct: 'différents', avg: 'moyenne', median: 'médiane', min: 'min', max: 'max', stdev: 'écart type' };             // replaced by the page with the customer's language
    // the periods between two others, so that a month without a sale is seen as zero
    function between(keys, by) {
        if (!['day', 'week', 'month', 'year'].includes(by) || keys.length < 2) return keys;
        const out = [], end = keys[keys.length - 1];
        for (let k = keys[0]; k <= end; ) {
            out.push(k);
            if (out.length > 800) return keys;
            if (by === 'year') k = String(Number(k) + 1).padStart(4, '0');
            else if (by === 'month') { const [y, m] = k.split('-').map(Number); k = m === 12 ? `${y + 1}-01` : `${y}-${p2(m + 1)}`; }
            else { const d = new Date(k + 'T00:00:00Z'); d.setUTCDate(d.getUTCDate() + (by === 'week' ? 7 : 1)); k = d.toISOString().slice(0, 10); }
        }
        return out;
    }
    const nice = (x) => { const p = 10 ** Math.floor(Math.log10(x)), m = x / p; return (m <= 1 ? 1 : m <= 2 ? 2 : m <= 5 ? 5 : 10) * p; };

    /* The description of a calculation → { type, title, labels, series: [{ name, values, unit }], x: name of the labels, more }
       type: bar, hbar, line, area, pie, scatter, histogram, table, number. more: how many groups were left out by `limit`. */
    function query(tables, spec) {
        const t = spec.sheet !== undefined ? tables.find((x) => fold(x.name) === fold(spec.sheet)) : tables[0];
        if (!t) throw err('sheet', String(spec.sheet));
        const type = spec.type || 'table', rows = filter(t, spec.where), title = String(spec.title || '');
        const base = { type, title, more: 0, by: null };
        if (type === 'table' && !spec.y && !spec.x || spec.columns) {
            const cols = (spec.columns || t.columns.map((c) => c.name)).map((n) => { const g = getter(t, n); return { name: String(n).replace(/^\[|\]$/g, ''), ...g }; });
            let list = rows;
            if (spec.sort) { const down = /^-/.test(spec.sort), g = getter(t, String(spec.sort).replace(/^[-+]/, '')); list = [...rows].sort((a, b) => { const x = g.at(a), y = g.at(b); return x === null ? 1 : y === null ? -1 : (x < y ? -1 : x > y ? 1 : 0) * (down ? -1 : 1); }); }
            const max = Math.max(1, Number(spec.limit) || Infinity);
            return { ...base, type: 'table', head: cols.map((c) => c.name), units: cols.map((c) => c.unit || ''), rows: list.slice(0, max).map((i) => cols.map((c) => c.at(i))), more: Math.max(0, list.length - max) };
        }
        if (type === 'scatter') {
            const gx = getter(t, spec.x), y = Array.isArray(spec.y) ? spec.y[0] : spec.y, gy = getter(t, y), split = spec.split ? find(t, spec.split) : null;
            if (gx.type !== 'number' || gy.type !== 'number') throw err('number', gx.type !== 'number' ? spec.x : y);
            const pts = rows.map((i) => [gx.at(i), gy.at(i), split ? split.values[i] ?? '—' : '']).filter((p) => p[0] !== null && p[1] !== null), step = Math.max(1, pts.length / 1500);
            const kept = step > 1 ? Array.from({ length: 1500 }, (_, i) => pts[Math.floor(i * step)]) : pts;
            const names = [...new Set(kept.map((p) => p[2]))].slice(0, 3);                    // more than three colours of dots cannot be told apart
            return { ...base, x: String(spec.x), y: String(y), units: [gx.unit, gy.unit], series: names.map((n) => ({ name: n, points: kept.filter((p) => p[2] === n).map((p) => [p[0], p[1]]) })), more: pts.length - kept.length };
        }
        const ms = measures(t, spec);
        if (type === 'number' || spec.x === undefined || spec.x === null) {
            return { ...base, type: type === 'table' ? 'table' : 'number', labels: [''], series: ms.map((m) => ({ name: m.name, unit: m.unit, values: [aggregate(rows, m)] })), ...(type === 'table' ? { x: '' } : {}) };
        }
        const gx = getter(t, spec.x);
        let by = spec.by ?? null, key, order = null;
        if (gx.type === 'date') {
            if (!PERIOD[by]) { const days = new Set(rows.map((i) => gx.at(i)?.slice(0, 10))).size; by = days > 730 ? 'year' : days > 45 ? 'month' : 'day'; }
            key = (v) => PERIOD[by](v);
        } else if (type === 'histogram' || (gx.type === 'number' && Number(by) > 0)) {
            const v = rows.map((i) => gx.at(i)).filter((x) => x !== null), lo = most(v, (x, r) => x < r), hi = most(v, (x, r) => x > r);
            let size = Number(by) > 0 ? Number(by) : nice((hi - lo) / Math.min(20, Math.max(5, Math.ceil(Math.log2(v.length || 1) + 1))) || 1);
            if ((hi - lo) / size > 200) size = nice((hi - lo) / 20);
            const start = Math.floor(lo / size), clean = (x) => Number((x * size).toPrecision(12));
            order = v.length ? Array.from({ length: Math.floor(hi / size) - start + 1 }, (_, i) => `${clean(start + i)} – ${clean(start + i + 1)}`) : [];
            key = (x) => order[Math.floor(x / size) - start];
            by = null;
        } else { by = null; key = (v) => (typeof v === 'number' ? v : String(v)); }

        let split = null;
        if (spec.split) {                                 // the biggest ones keep their name, the rest is « Autres »
            const c = find(t, spec.split), size = new Map();
            for (const i of rows) { const k = String(c.values[i] ?? '—'); size.set(k, (size.get(k) || 0) + (ms[0].all ? 1 : Math.abs(Number(ms[0].at(i))) || 0)); }
            const top = [...size].sort((a, b) => b[1] - a[1]).map((x) => x[0]), names = top.length > MAX_SERIES ? [...top.slice(0, MAX_SERIES - 1), words.other] : top;
            split = { names, of: (i) => { const k = String(c.values[i] ?? '—'); return names.includes(k) ? k : words.other; } };
        }
        const groups = new Map();
        for (const i of rows) { const v = gx.at(i); if (v === null) { if (gx.type !== 'text') continue; } const k = v === null ? '—' : key(v); if (k === undefined) continue; if (!groups.has(k)) groups.set(k, []); groups.get(k).push(i); }
        let labels = [...groups.keys()];
        const lines = split ? split.names.map((n) => ({ name: n, unit: ms[0].unit, m: ms[0], only: n })) : ms.slice(0, type === 'table' ? 8 : MAX_SERIES).map((m) => ({ name: m.name, unit: m.unit, m }));
        const at = (k, l) => aggregate((groups.get(k) || []).filter((i) => !l.only || split.of(i) === l.only), l.m);
        const cached = new Map(), cell = (k, l) => { const id = lines.indexOf(l) + '|' + k; if (!cached.has(id)) cached.set(id, at(k, l)); return cached.get(id); };
        const sum = (k) => (split ? total(lines.map((l) => cell(k, l) || 0)) : cell(k, lines[0]) || 0);       // two measures are not added up
        const natural = gx.type !== 'text' || order;
        const sort = String(spec.sort || (natural ? 'x' : '-y')).toLowerCase(), down = sort[0] === '-' ? -1 : 1;
        if (/x$/.test(sort)) { if (order) labels = order; else labels.sort((a, b) => (typeof a === 'number' ? a - b : String(a).localeCompare(String(b), 'fr', { numeric: !by })) || 0); if (gx.type === 'date' && lines.every((l) => ['sum', 'count'].includes(l.m.agg))) labels = between(labels, by); if (down < 0) labels.reverse(); }
        else labels.sort((a, b) => (sum(a) - sum(b)) * down);
        const max = Math.max(1, Number(spec.limit) || (type === 'pie' ? 7 : type === 'table' ? 1000 : type === 'line' || type === 'area' ? 800 : 40));
        let more = Math.max(0, labels.length - max), rest = null;
        if (more && type === 'pie') { const cutAt = max - 1; rest = labels.slice(cutAt); labels = labels.slice(0, cutAt); more = 0; }
        else labels = labels.slice(0, max);
        const out = lines.map((l) => ({ name: l.name || '', unit: l.unit, values: labels.map((k) => cell(k, l)) }));
        if (rest) { out.forEach((s, n) => s.values.push(aggregate(rest.flatMap((k) => groups.get(k) || []).filter((i) => !lines[n].only || split.of(i) === lines[n].only), lines[n].m))); labels.push(words.other); }
        return { ...base, type: type === 'histogram' ? 'bar' : type, x: String(spec.x), by, labels, series: type === 'pie' ? out.slice(0, 1) : out, more };
    }
    function aggregate(rows, m) {
        if (m.all) return rows.length;
        const l = [];
        for (const i of rows) { const v = m.at(i); if (v !== null && v !== undefined && (typeof v === 'number' || m.agg === 'count' || m.agg === 'distinct')) l.push(v); }
        const v = AGGS[m.agg](l);
        return typeof v === 'number' ? Number(v.toPrecision(15)) : v;
    }

    // ------------------------------------------------------------------ what the model is told about a table
    const short = (n) => (n === null || n === undefined ? '—' : typeof n === 'number' ? String(Number.isInteger(n) ? n : Number(n.toFixed(Math.abs(n) < 1 ? 4 : 2))) : String(n).replace(/\s+/g, ' ').slice(0, 60));
    // a number that identifies a line (id, year, postal code) is not to be added up
    const isId = (c, n) => /^(id|n°|no|num(ero)?|code|cp|ref|year|annee|index|zip)\b|[_ ]id$/i.test(fold(c.name)) || (n > 20 && c.values.every((v, i) => v !== null && Number.isInteger(v) && (i === 0 || v === c.values[i - 1] + 1)));
    function profile(t) {
        const out = [`### ${t.name || 'Tableau'} : ${t.n} lignes${t.cut ? ' (fichier coupé à ' + MAX_ROWS + ' lignes)' : ''}, ${t.columns.length} colonnes`];
        const groups = [];
        for (const c of t.columns.slice(0, 40)) {
            const v = c.values.filter((x) => x !== null), holes = c.empty ? `, ${c.empty} vides` : '';
            if (!v.length) { out.push(`- ${c.name} : vide`); continue; }
            if (c.type === 'number') out.push(`- ${c.name} (nombre${c.unit ? ' en ' + c.unit : ''}${holes}) : ` + (isId(c, t.n) ? `de ${short(most(v, (x, r) => x < r))} à ${short(most(v, (x, r) => x > r))}`
                : `somme ${short(total(v))}, moyenne ${short(mean(v))}, médiane ${short(median(v))}, min ${short(most(v, (x, r) => x < r))}, max ${short(most(v, (x, r) => x > r))}`));
            else if (c.type === 'date') out.push(`- ${c.name} (date${holes}) : du ${v.reduce((a, b) => (b < a ? b : a))} au ${v.reduce((a, b) => (b > a ? b : a))}`);
            else {
                const n = new Map();
                for (const x of v) n.set(x, (n.get(x) || 0) + 1);
                const top = [...n].sort((a, b) => b[1] - a[1]);
                if (n.size > 1 && n.size <= 50) groups.push([c, n.size]);
                out.push(`- ${c.name} (texte${holes}) : ${n.size} valeurs différentes` + (n.size < v.length ? ` ; ${top.slice(0, 8).map(([k, x]) => `${short(k)} (${x})`).join(', ')}${n.size > 8 ? '…' : ''}` : ` ; par exemple ${top.slice(0, 3).map(([k]) => short(k)).join(', ')}`));
            }
        }
        if (t.columns.length > 40) out.push(`- … et ${t.columns.length - 40} autres colonnes : ${t.columns.slice(40).map((c) => c.name).join(', ').slice(0, 1500)}`);
        const sums = t.columns.filter((c) => c.type === 'number' && !isId(c, t.n)).slice(0, 3), dates = t.columns.filter((c) => c.type === 'date').slice(0, 1), facts = [];
        for (const c of [...dates, ...groups.sort((a, b) => a[1] - b[1]).slice(0, 3).map((g) => g[0])]) for (const m of sums.length ? sums : [null]) {
            const agg = m?.unit === '%' ? 'avg' : 'sum', r = query([t], { type: 'table', x: `[${c.name}]`, y: [m ? { col: m.name, agg } : 'count'], limit: 1000 }), n = r.labels.length;
            const from = c.type === 'date' ? Math.max(0, n - 24) : 0, list = r.labels.slice(from, from + (c.type === 'date' ? 24 : 12));
            facts.push(`- ${m ? `${m.name} (${agg === 'avg' ? 'moyenne' : 'somme'})` : 'Lignes'} par ${c.name}${r.by ? { day: ' et par jour', month: ' et par mois', year: ' et par an' }[r.by] : ''} : ${list.map((k, i) => `${short(k)} = ${short(r.series[0].values[from + i])}`).join(' ; ')}${n > list.length ? ` (${n - list.length} de plus)` : ''}`);
        }
        if (facts.length) out.push('Totaux exacts :', ...facts);
        const seen = new Set();
        let twice = 0;
        for (let i = 0; i < t.n; i++) { const k = t.columns.map((c) => c.values[i]).join('\u0001'); if (seen.has(k)) twice++; else seen.add(k); }
        if (twice) out.push(`Lignes en double : ${twice}`);
        return out.join('\n');
    }
    const sampleOf = (t, n) => toCsv([t.columns.map((c) => c.name), ...Array.from({ length: Math.min(n, t.n) }, (_, i) => t.columns.map((c) => short(c.values[i])))]);

    // ------------------------------------------------------------------ a table joined to a message
    const RE_HEAD = /^\[Données ([0-9a-f]{16}) · (entier|résumé)\]\n/;
    async function idOf(buf) { return [...new Uint8Array(await crypto.subtle.digest('SHA-256', buf))].slice(0, 8).map((b) => b.toString(16).padStart(2, '0')).join(''); }
    // The text sent for a table: its summary with exact totals, then every line, or for a big file only the first ones.
    // The file itself stays on this device (keep), where the charts are calculated from all of its lines.
    async function attach(name, buf, room = Infinity) {
        const excel = /\.xls[xm]$/i.test(name), sheets = excel ? (await xlsx(buf)).filter((s) => s.rows.length) : null, raw = excel ? null : decode(buf).replace(/\r\n?/g, '\n').replace(/\u0000/g, '').trim();
        const tables = excel ? sheets.map((s) => table(s.rows, s.name)) : await open(name, raw);
        if (!tables.some((t) => t.n && t.columns.length)) throw err('empty');
        const text = excel ? sheets.map((s) => `## ${s.name}\n${toCsv(s.rows)}`).join('\n\n') : raw, summary = tables.slice(0, 12).map(profile).join('\n\n').slice(0, 24_000), whole = text.length <= Math.min(WHOLE, room - summary.length - 200) && !text.includes('\n```');
        const id = await idOf(buf);
        const lines = whole ? '[Lignes]\n' + text : `[Premières lignes]\n${tables.slice(0, 12).map((t) => (tables.length > 1 ? `## ${t.name}\n` : '') + sampleOf(t, 15)).join('\n\n')}\n[Le reste des lignes n'est pas montré ici, mais tous les graphiques et calculs ci-dessous en tiennent compte.]`;
        return { id, whole, tables, text: `[Données ${id} · ${whole ? 'entier' : 'résumé'}]\n${summary}\n${lines.replaceAll('```', "'''")}` };
    }
    // the same text, read again: { id, tables } (tables: null when only the device that joined the file has its lines)
    function fromBlock(name, text) {
        const m = RE_HEAD.exec(text);
        if (!m) return RE_FILE.test(name) ? { id: null, tables: read(name, text) } : null;
        const at = text.indexOf('\n[Lignes]\n');
        return { id: m[1], tables: m[2] === 'entier' && at >= 0 ? read(name, text.slice(at + 10)) : null };
    }
    function read(name, text) {
        const parts = /^## /.test(text) ? sheets(text) : null;
        if (parts?.length) return parts.filter((s) => s.rows.length).map((s) => table(s.rows, s.name));
        const sep = delimiter(text);
        return [table(csv(text, sep), name.replace(/^.*[\\/]/, '').replace(/\.\w+$/, ''), sep)];
    }
    // "## Name" + CSV, several times → [{ name, rows }]
    function sheets(text) {
        const out = [];
        let cur = null;
        for (const l of String(text).split('\n')) {
            const h = /^##?\s+(.+?)\s*$/.exec(l);
            if (h) { cur = { name: h[1], lines: [] }; out.push(cur); } else { if (!cur && l.trim()) { cur = { name: '', lines: [] }; out.push(cur); } cur?.lines.push(l); }
        }
        return out.map((s) => ({ name: s.name, rows: csv(s.lines.join('\n').trim()) }));
    }

    // ---- the files kept on this device (IndexedDB), so that charts can still be drawn when the conversation is opened again
    const DB = 'camra-data', KEEP = 30;
    const db = () => new Promise((ok, no) => { const r = indexedDB.open(DB, 1); r.onupgradeneeded = () => r.result.createObjectStore('files', { keyPath: 'id' }); r.onsuccess = () => ok(r.result); r.onerror = () => no(r.error); });
    const done = (r) => new Promise((ok, no) => { r.onsuccess = () => ok(r.result); r.onerror = () => no(r.error); });
    const memory = new Map();                            // id → [table]
    // store false: only until the page is closed (private conversation)
    async function keep(id, name, buf, tables, store = true) {
        memory.set(id, tables);
        for (const k of memory.keys()) { if (memory.size <= 6) break; memory.delete(k); }
        if (!store) return;
        try {
            const d = await db(), s = d.transaction('files', 'readwrite').objectStore('files');
            await done(s.put({ id, name, data: new Blob([buf]), at: Date.now() }));
            const old = (await done(s.getAll())).sort((a, b) => b.at - a.at).slice(KEEP);
            for (const x of old) s.delete(x.id);
            d.close();
        } catch { /* private window, or no room: the charts work until the page is closed */ }
    }
    async function load(id) {
        if (memory.has(id)) return memory.get(id);
        try {
            const d = await db(), r = await done(d.transaction('files').objectStore('files').get(id));
            d.close();
            if (!r) return null;
            const tables = await open(r.name, await r.data.arrayBuffer());
            memory.set(id, tables);
            return tables;
        } catch { return null; }
    }
    // signed out: nothing of the customer stays on this device
    function forget() { memory.clear(); try { indexedDB.deleteDatabase(DB); } catch { /* none */ } }

    self.CAMRA_TABLES = { csv, toCsv, delimiter, unzip, xlsx, decode, table, open, profile, sampleOf, query, attach, fromBlock, sheets, sheet, normal, ref, colName, serial, isoOf, fold, number, keep, load, forget, words, RE_FILE };
})();
