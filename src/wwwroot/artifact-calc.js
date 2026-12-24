/* CAMRA — the text of a table (artifact of type xlsx) while it is edited by hand: sheets ↔ text, and formulas that follow the rows.
   Reading a cell and calculating is done by tables.js, as for the preview and the file.
   The same file is in camra-web (src/assets/) and camraclient (src/wwwroot/): change both.
   self.CAMRA_CALC = { read, write, book, show, shift } */
(() => {
    'use strict';
    const T = () => self.CAMRA_TABLES;
    const colName = (i) => T().colName(i), colIndex = (s) => T().ref(s + '1')[0];

    // → [{ name ('' when the text started without one), rows: [[text]], blocks: [```chart …```], src }]
    function read(text) {
        const sheets = [];
        let cur = null, lines = [], own = [], fence = null;
        const close = () => { if (cur) { cur.rows = T().csv(lines.join('\n').trim()); cur.src = own.join('\n').trim(); cur.was = JSON.stringify(cur.rows); } lines = []; own = []; };
        const open = (name) => { close(); cur = { name, rows: [], blocks: [] }; sheets.push(cur); };
        for (const l of String(text ?? '').replace(/\r\n?/g, '\n').split('\n')) {
            const x = l.trim(), head = !fence && /^##?\s+(.+?)\s*$/.exec(l), block = !fence && /^\s*(`{3,}|~{3,})/.exec(l);
            if (head) { open(head[1]); continue; }
            if (!cur) { if (!x) continue; open(''); }
            own.push(l);
            if (fence) { cur.blocks[cur.blocks.length - 1] += '\n' + l; if (x.length >= fence.length && x === fence[0].repeat(x.length)) fence = null; }
            else if (block) { fence = block[1]; cur.blocks.push(l); } else lines.push(l);
        }
        close();
        return sheets.length ? sheets : [{ name: '', rows: [], blocks: [], src: '', was: '[]' }];
    }
    // Every row as wide as the sheet, two cells at least: an empty row in the middle has to stay where it is, the formulas count on it
    function csv(rows) {
        const full = (r) => r.some((v) => v !== ''), last = rows.reduce((n, r, i) => (full(r) ? i + 1 : n), 0), kept = rows.slice(0, last);
        const width = kept.reduce((n, r) => Math.max(n, r.reduce((k, v, i) => (v !== '' ? i + 1 : k), 0)), 2);
        return T().toCsv(kept.map((r) => Array.from({ length: width }, (_, i) => r[i] ?? '')));
    }
    const write = (sheets) => sheets.map((s) => [s.name && '## ' + s.name, ...(JSON.stringify(s.rows) === s.was ? [s.src] : [csv(s.rows), ...s.blocks])].filter((x) => x).join('\n')).join('\n\n');

    // The cells of the workbook with their values: get(sheet, row, column) → { v, f, fmt, e, unknown } or undefined
    function book(sheets) {
        const all = T().sheet(sheets.map((s) => ({ name: s.name, rows: s.rows })));
        return { get: (s, r, c) => all[s]?.rows[r]?.[c] };
    }
    function show(c) {
        if (!c) return '';
        if (c.v === null || c.v === undefined) return c.f || '';                     // calculated by Excel when the file is opened
        if (typeof c.v === 'boolean') return c.v ? 'TRUE' : 'FALSE';
        if (typeof c.v !== 'number') return String(c.v);
        const fmt = c.fmt || '';
        if (fmt.startsWith('date')) return T().isoOf(c.v).replace('T', ' ');
        const n = Number(c.v.toPrecision(12));
        return fmt === 'pct' ? Number((n * 100).toPrecision(12)) + ' %' : fmt.startsWith('cur') ? n + ' ' + fmt.slice(3) : String(n);
    }

    // References after `count` rows ('row') or columns ('col') were added (> 0) or removed (< 0) at `at` in the sheet `name`
    function shift(raw, here, name, axis, at, count) {
        if (raw[0] !== '=') return raw;
        const same = (on) => (on == null ? here === name : on.replace(/^'|'$/g, '').replace(/''/g, "'").toLowerCase() === (name ?? '').toLowerCase());
        return raw.replace(/"(?:[^"]|"")*"|((?:'(?:[^']|'')+'|[\p{L}_][\p{L}\p{N}_.]*)!)?(\$?)([A-Za-z]{1,3})(\$?)(\d{1,7})(?![\p{L}\p{N}_(])(?::(\$?)([A-Za-z]{1,3})(\$?)(\d{1,7}))?/gu, (m, on, d1, c1, e1, r1, d2, c2, e2, r2, pos, all) => {
            if (!c1 || !same(on?.slice(0, -1)) || (!on && /[\p{L}\p{N}_.]/u.test(all[pos - 1] || ''))) return m;
            const move = (n, edge) => {           // edge: −1 for the start of a range, 1 for its end, 0 for one cell
                if (count > 0) return n >= at ? n + count : n;
                if (n >= at - count) return n + count;
                return n < at ? n : edge < 0 ? at : edge > 0 ? at - 1 : null;
            };
            const spot = (d, c, e, r, edge) => {
                const x = axis === 'col' ? move(colIndex(c), edge) : colIndex(c), y = axis === 'row' ? move(Number(r) - 1, edge) : Number(r) - 1;
                return x == null || y == null ? null : { x, y, s: d + (axis === 'col' ? colName(x) : c) + e + (y + 1) };
            };
            const a = spot(d1, c1, e1, r1, c2 ? -1 : 0), b = c2 ? spot(d2, c2, e2, r2, 1) : null;
            if (!a || (c2 && (b.x < a.x || b.y < a.y))) return '#REF!';
            return (on || '') + a.s + (b ? ':' + b.s : '');
        });
    }

    self.CAMRA_CALC = { read, write, book, show, shift, colName: (i) => colName(i) };
})();
