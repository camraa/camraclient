/* CAMRA — Excel (.xlsx) and PowerPoint (.pptx) files, and the charts of the Word ones, written here without any library or server.
   Texts and numbers only: nothing written by the model is run, and a formula is only ever read by Excel or by tables.js.
   The same file in Camra Web (src/assets/) and in the desktop app (src/wwwroot/): change both. Uses tables.js, charts.js and docx.js.
   self.CAMRA_OFFICE = { xlsx, pptx, docx, frame, pack } */
(() => {
    'use strict';
    const T = () => self.CAMRA_TABLES, C = () => self.CAMRA_CHARTS;
    const HEAD = '<?xml version="1.0" encoding="UTF-8" standalone="yes"?>\n', REL = 'http://schemas.openxmlformats.org/officeDocument/2006/relationships', PKG = 'http://schemas.openxmlformats.org/package/2006';
    const NS = `xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main" xmlns:r="${REL}"`;
    const esc = (s) => String(s ?? '').replace(/[\0-\x08\x0b\x0c\x0e-\x1f\ufffe\uffff]/g, '').replace(/[&<>"]/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));
    const rels = (list) => `${HEAD}<Relationships xmlns="${PKG}/relationships">${list.map(([id, type, target, ext]) => `<Relationship Id="${id}" Type="${REL}/${type}" Target="${esc(target)}"${ext ? ' TargetMode="External"' : ''}/>`).join('')}</Relationships>`;
    const types = (list) => `${HEAD}<Types xmlns="${PKG}/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Default Extension="xlsx" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"/>${
        list.map(([part, type]) => `<Override PartName="/${part}" ContentType="application/vnd.openxmlformats-officedocument.${type}+xml"/>`).join('')}</Types>`;

    // the archive; its big parts are compressed
    async function pack(files) {
        const out = {}, enc = new TextEncoder();
        for (const [name, part] of Object.entries(files)) {
            const plain = typeof part === 'string' ? enc.encode(part) : part;
            out[name] = plain.length < 2000 || name.endsWith('.xlsx') ? plain : { plain, packed: new Uint8Array(await new Response(new Blob([plain]).stream().pipeThrough(new CompressionStream('deflate-raw'))).arrayBuffer()) };
        }
        return self.CAMRA_DOCX.zip(out);
    }

    // ------------------------------------------------------------------ Excel
    const FMT = { '': 0, int: 3, pct: 10, date: 14, datetime: 22 };       // Excel's own formats; the currencies are added after 164
    const CUR = ['€', '$', '£', '¥'];
    // 31 characters, none of \ / ? * [ ] : and never twice
    function sheetName(name, used) {
        const base = String(name || '').replace(/[\\/?*[\]:\0-\x1f]/g, ' ').replace(/^'+|'+$/g, '').replace(/\s+/g, ' ').trim().slice(0, 31) || 'Feuille ' + (used.size + 1);
        let s = base;
        for (let i = 2; used.has(s.toLowerCase()); i++) s = base.slice(0, 27) + ' (' + i + ')';
        used.add(s.toLowerCase());
        return s;
    }
    const isTotal = (row) => /^(sous-?)?(total|totaux|somme|sum|summe|gesamt|totale|итого|всего|合计|总计)\b/i.test(String(row?.find((c) => c && c.v !== null)?.v ?? ''));
    /* sheets: [{ name, cells: [[{ v, f, fmt }]], charts: [{ chart, refs }] }]. The first line of each sheet is its header. */
    async function book(sheets) {
        const used = new Set(), files = {}, parts = [['xl/workbook.xml', 'spreadsheetml.sheet.main'], ['xl/styles.xml', 'spreadsheetml.styles']];
        const names = sheets.map((s) => sheetName(s.name, used));
        // styles: normal, header, total × format
        const formats = ['', 'int', 'pct', 'date', 'datetime', ...CUR.map((c) => 'cur' + c)], xf = (kind, fmt) => kind * formats.length + Math.max(0, formats.indexOf(fmt));
        const idOf = (f) => (f.startsWith('cur') ? 164 + CUR.indexOf(f.slice(3)) : FMT[f]);
        let n = 0, m = 0;
        sheets.forEach((s, i) => {
            const rows = s.cells, cols = rows.reduce((x, r) => Math.max(x, r.length), 1), headed = rows.length > 1 && rows[0].every((c) => !c || typeof c.v !== 'number' || c.f === undefined && c.fmt === '');
            const wide = Array.from({ length: cols }, (_, c) => { let w = 8; for (let r = 0; r < Math.min(rows.length, 500); r++) { const x = rows[r][c]; if (x && x.v !== null) w = Math.max(w, (typeof x.v === 'number' ? (x.fmt.startsWith('date') ? 10 : C().format(x.v, x.fmt.startsWith('cur') ? '€' : '').length + 1) : String(x.v).length) + (r === 0 ? 4 : 2)); } return Math.min(60, w); });
            const body = rows.map((r, y) => {
                const kind = headed && y === 0 ? 1 : y > 0 && isTotal(r) ? 2 : 0;
                return `<row r="${y + 1}">${r.map((c, x) => {
                    if (!c || (c.v === null && !c.f && kind !== 2)) return '';
                    const at = ` r="${T().colName(x)}${y + 1}" s="${xf(kind, c.fmt || '')}"`;
                    let f = '';
                    if (c.f) { try { f = `<f>${esc(T().normal(c.f))}</f>`; } catch { return `<c${at} t="inlineStr"><is><t xml:space="preserve">${esc(c.f)}</t></is></c>`; } }     // not a formula after all: its text
                    if (c.v === null || c.v === undefined) return `<c${at}>${f}</c>`;
                    if (typeof c.v === 'number') return `<c${at}>${f}<v>${c.v}</v></c>`;
                    if (typeof c.v === 'boolean') return `<c${at} t="b">${f}<v>${c.v ? 1 : 0}</v></c>`;
                    if (f) return `<c${at} t="${c.e ? 'e' : 'str'}">${f}<v>${esc(c.v)}</v></c>`;
                    return `<c${at} t="inlineStr"><is><t xml:space="preserve">${esc(String(c.v).slice(0, 32_000))}</t></is></c>`;
                }).join('')}</row>`;
            }).join('');
            const charts = s.charts || [], last = `${T().colName(cols - 1)}${Math.max(1, rows.length)}`;
            files[`xl/worksheets/sheet${i + 1}.xml`] = `${HEAD}<worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="${REL}"><sheetViews><sheetView workbookViewId="0"${i ? '' : ' tabSelected="1"'}>${headed ? '<pane ySplit="1" topLeftCell="A2" activePane="bottomLeft" state="frozen"/>' : ''}</sheetView></sheetViews><sheetFormatPr defaultRowHeight="15"/><cols>${
                wide.map((w, c) => `<col min="${c + 1}" max="${c + 1}" width="${w}" customWidth="1"/>`).join('')}</cols><sheetData>${body}</sheetData>${headed && rows.length > 20 ? `<autoFilter ref="A1:${last}"/>` : ''}${charts.length ? '<drawing r:id="d"/>' : ''}</worksheet>`;
            parts.push([`xl/worksheets/sheet${i + 1}.xml`, 'spreadsheetml.worksheet']);
            if (!charts.length) return;
            m++;
            files[`xl/worksheets/_rels/sheet${i + 1}.xml.rels`] = rels([['d', 'drawing', `../drawings/drawing${m}.xml`]]);
            const links = [];
            let top = 1;
            files[`xl/drawings/drawing${m}.xml`] = `${HEAD}<xdr:wsDr xmlns:xdr="http://schemas.openxmlformats.org/drawingml/2006/spreadsheetDrawing" ${NS}>${charts.map(({ chart, refs }, j) => {
                n++;
                files[`xl/charts/chart${n}.xml`] = C().xml(chart, refs);
                parts.push([`xl/charts/chart${n}.xml`, 'drawingml.chart']);
                links.push([`c${j + 1}`, 'chart', `../charts/chart${n}.xml`]);
                const rowsHigh = Math.max(17, Math.round(C().height(chart, 620) / 20)), from = top;
                top += rowsHigh + 2;
                return `<xdr:twoCellAnchor><xdr:from><xdr:col>${cols + 1}</xdr:col><xdr:colOff>0</xdr:colOff><xdr:row>${from}</xdr:row><xdr:rowOff>0</xdr:rowOff></xdr:from><xdr:to><xdr:col>${cols + 10}</xdr:col><xdr:colOff>0</xdr:colOff><xdr:row>${from + rowsHigh}</xdr:row><xdr:rowOff>0</xdr:rowOff></xdr:to>${
                    `<xdr:graphicFrame macro=""><xdr:nvGraphicFramePr><xdr:cNvPr id="${j + 2}" name="${esc(chart.title || 'Graphique ' + (j + 1))}"/><xdr:cNvGraphicFramePr/></xdr:nvGraphicFramePr><xdr:xfrm><a:off x="0" y="0"/><a:ext cx="0" cy="0"/></xdr:xfrm><a:graphic><a:graphicData uri="http://schemas.openxmlformats.org/drawingml/2006/chart"><c:chart xmlns:c="http://schemas.openxmlformats.org/drawingml/2006/chart" r:id="c${j + 1}"/></a:graphicData></a:graphic></xdr:graphicFrame>`}<xdr:clientData/></xdr:twoCellAnchor>`;
            }).join('')}</xdr:wsDr>`;
            parts.push([`xl/drawings/drawing${m}.xml`, 'drawing']);
            files[`xl/drawings/_rels/drawing${m}.xml.rels`] = rels(links);
        });
        files['xl/styles.xml'] = `${HEAD}<styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><numFmts count="${CUR.length}">${CUR.map((c, i) => `<numFmt numFmtId="${164 + i}" formatCode="${esc(c === '€' ? '#,##0.00\\ "€"' : `"${c}"#,##0.00`)}"/>`).join('')}</numFmts><fonts count="3"><font><sz val="11"/><name val="Calibri"/><family val="2"/></font><font><b/><sz val="11"/><color rgb="FFFFFFFF"/><name val="Calibri"/><family val="2"/></font><font><b/><sz val="11"/><name val="Calibri"/><family val="2"/></font></fonts><fills count="3"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill><fill><patternFill patternType="solid"><fgColor rgb="FF5B3FD0"/><bgColor indexed="64"/></patternFill></fill></fills><borders count="2"><border><left/><right/><top/><bottom/><diagonal/></border><border><left/><right/><top style="thin"><color rgb="FF5B3FD0"/></top><bottom/><diagonal/></border></borders><cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs><cellXfs count="${formats.length * 3}">${
            [0, 1, 2].flatMap((k) => formats.map((f) => `<xf numFmtId="${idOf(f)}" fontId="${k}" fillId="${k === 1 ? 2 : 0}" borderId="${k === 2 ? 1 : 0}" xfId="0" applyNumberFormat="1" applyFont="1" applyFill="1" applyBorder="1"${k === 1 ? ' applyAlignment="1"><alignment vertical="center"/></xf>' : '/>'}`)).join('')}</cellXfs><cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles></styleSheet>`;
        files['xl/workbook.xml'] = `${HEAD}<workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="${REL}"><sheets>${names.map((x, i) => `<sheet name="${esc(x)}" sheetId="${i + 1}" r:id="s${i + 1}"/>`).join('')}</sheets><calcPr calcId="191029" fullCalcOnLoad="1"/></workbook>`;
        files['xl/_rels/workbook.xml.rels'] = rels([...names.map((_, i) => [`s${i + 1}`, 'worksheet', `worksheets/sheet${i + 1}.xml`]), ['styles', 'styles', 'styles.xml']]);
        files['_rels/.rels'] = rels([['r1', 'officeDocument', 'xl/workbook.xml']]);
        return pack({ '[Content_Types].xml': types(parts), ...files });
    }
    const quoted = (name) => `'${name.replaceAll("'", "''")}'`, abs = (c, r) => `$${T().colName(c)}$${r + 1}`;
    const unitFmt = (u) => (u === '%' ? 'pct' : CUR.includes(u) ? 'cur' + u : '');
    const plainCell = (v, unit) => (typeof v === 'number' ? { v, fmt: unitFmt(unit) } : /^\d{4}-\d\d-\d\d(T\d\d:\d\d)?$/.test(v ?? '') ? { v: T().serial(v), fmt: v.length > 10 ? 'datetime' : 'date' } : { v: v === '' ? null : v ?? null, fmt: '' });
    // the numbers of a chart as a sheet, and where each series is in it
    function chartSheet(c, name) {
        const q = quoted(name);
        if (c.type === 'scatter') {
            const cells = [[]], refs = { x: [], names: [], y: [] };
            c.series.forEach((s, i) => {
                const x = i * 2, n = s.points.length;
                cells[0][x] = { v: c.x, fmt: '' }; cells[0][x + 1] = { v: s.name || c.y, fmt: '' };
                s.points.forEach((p, r) => { cells[r + 1] ??= []; cells[r + 1][x] = plainCell(p[0], c.units?.[0]); cells[r + 1][x + 1] = plainCell(p[1], c.units?.[1]); });
                refs.x.push(`${q}!${abs(x, 1)}:${abs(x, n)}`); refs.y.push(`${q}!${abs(x + 1, 1)}:${abs(x + 1, n)}`); refs.names.push(`${q}!${abs(x + 1, 0)}`);
            });
            return { name, cells: cells.map((r) => Array.from(r, (x) => x ?? { v: null, fmt: '' })), refs };
        }
        const raw = C().rows(c, true), units = c.head ? c.units || [] : ['', ...c.series.map((s) => s.unit)];
        const cells = raw.map((r, y) => r.map((v, x) => (y ? plainCell(v, units[x]) : { v: v || null, fmt: '' }))), n = c.labels?.length || 0;
        return { name, cells, refs: c.series && n ? { x: `${q}!${abs(0, 1)}:${abs(0, n)}`, names: c.series.map((_, i) => `${q}!${abs(i + 1, 0)}`), y: c.series.map((_, i) => `${q}!${abs(i + 1, 1)}:${abs(i + 1, n)}`) } : null };
    }
    // one chart, with its numbers → .xlsx
    const chartBook = (c) => { const s = chartSheet(c, 'Données'); return book([{ name: s.name, cells: s.cells, charts: C().drawable(c) ? [{ chart: c, refs: s.refs }] : [] }]); };

    /* content written by the model: "## Sheet" + CSV with formulas, then ```chart blocks. A chart with "file" is calculated from the file;
       one without reads the columns of its own sheet ("x" and "y": names of columns), and follows them when they are changed in Excel.
       → { sheets: [{ name, cells, charts, notes }], errors } for the preview and for the file */
    async function readBook(content, tablesOf) {
        const used = new Set(), sheets = [], errors = [];
        let cur = null;
        const start = (name) => { cur = { name: sheetName(name, used), rows: [], specs: [] }; sheets.push(cur); };
        for (const p of C().split(content)) {
            if (p.chart !== undefined) { if (!cur) start(''); cur.specs.push(p.chart); continue; }
            for (const s of T().sheets(p.text)) { if (s.name || !cur) start(s.name); cur.rows.push(...s.rows); }
        }
        const book = T().sheet(sheets);
        for (const [i, s] of sheets.entries()) {
            let cells = book[i].rows;
            s.charts = [];
            for (const code of s.specs) {
                try {
                    const spec = C().parse(code);
                    if (spec.file) {
                        const c = await C().resolve(spec, tablesOf);
                        if (!C().drawable(c)) { const add = chartSheet(c, s.name).cells; cells = cells.length ? [...cells, [], ...add] : add; continue; }
                        // its numbers get a sheet of their own, which the chart reads
                        const data = chartSheet(c, sheetName(c.title || 'Données', used));
                        s.charts.push({ chart: c, refs: data.refs });
                        (s.extra ??= []).push({ name: data.name, cells: data.cells, charts: [] });
                    } else if (spec.labels || spec.series || spec.data || spec.values) {
                        const c = await C().resolve(spec, tablesOf), data = chartSheet(c, sheetName(c.title || 'Données', used));
                        if (C().drawable(c)) s.charts.push({ chart: c, refs: data.refs });
                        (s.extra ??= []).push({ name: data.name, cells: data.cells, charts: [] });
                    } else s.charts.push(await ownChart(spec, s.name, cells));
                } catch (e) { errors.push(e); }
            }
            s.cells = cells;
        }
        const extra = sheets.flatMap((s) => s.extra || []);
        const list = [...sheets.map((s) => ({ name: s.name, cells: s.cells.length || s.charts.length ? s.cells : [[]], charts: s.charts })), ...extra];
        if (!list.some((s) => s.cells.length || s.charts.length)) throw Object.assign(new Error('empty'), { code: 'empty' });
        return { sheets: list, errors };
    }
    async function ownChart(spec, name, cells) {
        const head = cells[0] || [], col = (x) => { const k = T().fold(x), i = head.findIndex((c) => T().fold(c?.v) === k); if (i < 0) throw Object.assign(new Error('column: ' + x), { code: 'column', detail: String(x) }); return i; };
        let n = cells.length - 1;
        while (n > 1 && (isTotal(cells[n]) || !cells[n].some((c) => c && c.v !== null))) n--;                // the total is not one of the bars
        const x = spec.x === undefined ? 0 : col(spec.x), ys = (Array.isArray(spec.y) ? spec.y : spec.y === undefined ? head.slice(1).map((c) => c.v) : [spec.y]).slice(0, 7).map((y) => col(String(y?.col ?? y).replace(/^\w+\((.*)\)$/, '$1')));
        const unit = (c) => { const f = cells.slice(1, n + 1).map((r) => r[c]?.fmt).find(Boolean) || ''; return f === 'pct' ? '%' : f.startsWith('cur') ? f.slice(3) : ''; };
        const text = (c) => (!c || c.v === null ? '' : c.fmt?.startsWith('date') ? T().isoOf(c.v) : c.v), at = (c) => cells.slice(1, n + 1).map((r) => (typeof r[c]?.v === 'number' ? r[c].v : null)), q = quoted(name), range = (c) => `${q}!${abs(c, 1)}:${abs(c, n)}`;
        if (spec.type === 'scatter') {
            const points = at(x).map((v, i) => [v, at(ys[0])[i]]);
            return { chart: await C().resolve({ ...spec, series: [{ name: '', points }], xName: head[x].v, yName: head[ys[0]].v }), refs: { x: [range(x)], y: [range(ys[0])], names: [`${q}!${abs(ys[0], 0)}`] } };
        }
        const chart = await C().resolve({ ...spec, xName: head[x]?.v, labels: cells.slice(1, n + 1).map((r) => String(text(r[x]))), series: ys.map((c) => ({ name: String(head[c].v ?? ''), unit: unit(c), values: at(c) })) });
        return { chart, refs: { x: range(x), names: ys.map((c) => `${q}!${abs(c, 0)}`), y: ys.map(range) } };
    }

    // ------------------------------------------------------------------ a chart inside a Word or PowerPoint file
    const EMU = 9525;
    const graphic = (id) => `<a:graphic xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main"><a:graphicData uri="http://schemas.openxmlformats.org/drawingml/2006/chart"><c:chart xmlns:c="http://schemas.openxmlformats.org/drawingml/2006/chart" xmlns:r="${REL}" r:id="${id}"/></a:graphicData></a:graphic>`;
    const frame = (c, id, n) => { const h = Math.min(420, C().height(c, 600)); return `<w:r><w:drawing><wp:inline xmlns:wp="http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing" distT="0" distB="0" distL="0" distR="0"><wp:extent cx="${605 * EMU}" cy="${h * EMU}"/><wp:docPr id="${n}" name="Graphique ${n}" descr="${esc(c.title)}"/><wp:cNvGraphicFramePr/>${graphic(id)}</wp:inline></w:drawing></w:r>`; };
    async function chartParts(files, dir, n, c, size) {
        const s = chartSheet(c, 'Données');
        files[`${dir}/charts/chart${n}.xml`] = C().xml(c, s.refs, { size, book: 'data' });
        files[`${dir}/charts/_rels/chart${n}.xml.rels`] = rels([['data', 'package', `../embeddings/data${n}.xlsx`]]);
        files[`${dir}/embeddings/data${n}.xlsx`] = await book([{ name: s.name, cells: s.cells }]);
    }
    async function docx(title, node) {
        const { files, charts } = self.CAMRA_DOCX.parts({ title, node, items: [] });
        for (const [i, c] of charts.entries()) await chartParts(files, 'word', i + 1, c, 900);
        return pack(files);
    }

    // ------------------------------------------------------------------ PowerPoint
    const W = 12192000, H = 6858000, INK = '1D1B26', SOFT = '5D5A6B', VIOLET = '5B3FD0';
    /* slides: [{ title: [run], sub: [[run]], cover, blocks }], made by files.js from the Markdown.
       run: { s, b, i, strike, code, href }; block: { t: 'p' | 'li' | 'quote' | 'code' | 'h', runs, depth, num } | { t: 'table', rows: [[[run]]] } | { t: 'chart', chart } */
    async function pptx(title, slides) {
        const files = {}, parts = [['ppt/presentation.xml', 'presentationml.presentation.main'], ['ppt/slideMasters/slideMaster1.xml', 'presentationml.slideMaster'], ['ppt/theme/theme1.xml', 'theme']];
        let charts = 0;
        for (const [i, s] of slides.entries()) {
            const links = [['layout', 'slideLayout', `../slideLayouts/slideLayout${s.cover ? 1 : 2}.xml`]];
            let id = 2;
            const color = (c) => `<a:solidFill><a:srgbClr val="${c}"/></a:solidFill>`;
            const runs = (list, size, c, bold) => list.map((r) => {
                if (r.s === '\n') return '<a:br/>';
                let link = '';
                if (r.href) { links.push([`l${links.length}`, 'hyperlink', r.href, true]); link = `<a:hlinkClick r:id="l${links.length - 1}"/>`; }
                return `<a:r><a:rPr lang="fr-FR" sz="${size}"${r.b || bold ? ' b="1"' : ''}${r.i ? ' i="1"' : ''}${r.strike ? ' strike="sngStrike"' : ''} dirty="0">${color(c)}${r.code ? '<a:latin typeface="Consolas"/><a:cs typeface="Consolas"/>' : ''}${link}</a:rPr><a:t>${esc(r.s)}</a:t></a:r>`;
            }).join('');
            const box = (name, ph, x, y, w, h, body, anchor = 't') => `<p:sp><p:nvSpPr><p:cNvPr id="${id++}" name="${name}"/><p:cNvSpPr${ph ? '><a:spLocks noGrp="1"/></p:cNvSpPr>' : ' txBox="1"/>'}<p:nvPr>${ph ? `<p:ph ${ph}/>` : ''}</p:nvPr></p:nvSpPr><p:spPr><a:xfrm><a:off x="${Math.round(x)}" y="${Math.round(y)}"/><a:ext cx="${Math.round(w)}" cy="${Math.round(h)}"/></a:xfrm>${ph ? '' : '<a:prstGeom prst="rect"><a:avLst/></a:prstGeom><a:noFill/>'}</p:spPr><p:txBody><a:bodyPr lIns="0" tIns="0" rIns="0" bIns="0" anchor="${anchor}" wrap="square"><a:normAutofit/></a:bodyPr><a:lstStyle/>${body}</p:txBody></p:sp>`;
            // the same sizes as the preview: see fit() in files.js
            const write = (blocks, size) => blocks.map((b) => {
                const c = b.t === 'quote' ? SOFT : INK, sz = b.t === 'h' ? Math.round(size * 1.12) : b.t === 'code' ? Math.round(size * .8) : size, gap = `<a:spcBef><a:spcPts val="${Math.round(size * (b.t === 'li' ? .3 : .5))}"/></a:spcBef>`;
                const p = b.t === 'li' ? `<a:pPr marL="${285750 * (b.depth + 1)}" indent="-285750">${gap}<a:buClr><a:srgbClr val="${VIOLET}"/></a:buClr>${b.num ? '<a:buFont typeface="+mj-lt"/><a:buAutoNum type="arabicPeriod"/>' : '<a:buFont typeface="Arial"/><a:buChar char="•"/>'}</a:pPr>` : `<a:pPr marL="0" indent="0">${gap}<a:buNone/></a:pPr>`;
                return `<a:p>${p}${b.t === 'code' ? b.runs[0].s.split('\n').map((l, n) => (n ? '<a:br/>' : '') + runs([{ s: l || ' ', code: true }], sz, c)).join('') : runs(b.t === 'quote' ? b.runs.map((r) => ({ ...r, i: true })) : b.runs, sz, c, b.t === 'h')}</a:p>`;
            }).join('') || '<a:p><a:endParaRPr lang="fr-FR"/></a:p>';
            const table = (b, x, y, w, h) => {
                const cols = Math.max(...b.rows.map((r) => r.length)), size = b.rows.length > 12 ? 1000 : b.rows.length > 8 || cols > 6 ? 1200 : 1400, rh = Math.round(Math.min(h / b.rows.length, 420000)), cw = Math.floor(w / cols);
                const side = (n, c) => `<a:${n} w="6350">${c ? color(c) : '<a:noFill/>'}</a:${n}>`;
                return `<p:graphicFrame><p:nvGraphicFramePr><p:cNvPr id="${id++}" name="Tableau"/><p:cNvGraphicFramePr><a:graphicFrameLocks noGrp="1"/></p:cNvGraphicFramePr><p:nvPr/></p:nvGraphicFramePr><p:xfrm><a:off x="${Math.round(x)}" y="${Math.round(y)}"/><a:ext cx="${cw * cols}" cy="${rh * b.rows.length}"/></p:xfrm><a:graphic><a:graphicData uri="http://schemas.openxmlformats.org/drawingml/2006/table"><a:tbl><a:tblPr firstRow="1"/><a:tblGrid>${`<a:gridCol w="${cw}"/>`.repeat(cols)}</a:tblGrid>${
                    b.rows.map((r, n) => `<a:tr h="${rh}">${Array.from({ length: cols }, (_, c) => `<a:tc><a:txBody><a:bodyPr/><a:lstStyle/><a:p>${runs(r[c] || [], size, n ? INK : 'FFFFFF', !n)}<a:endParaRPr lang="fr-FR" sz="${size}"/></a:p></a:txBody><a:tcPr marL="91440" marR="91440" marT="45720" marB="45720" anchor="ctr">${side('lnL')}${side('lnR')}${side('lnT')}${side('lnB', 'DDDAE8')}${n ? '<a:noFill/>' : color(VIOLET)}</a:tcPr></a:tc>`).join('')}</a:tr>`).join('')}</a:tbl></a:graphicData></a:graphic></p:graphicFrame>`;
            };
            const M = 0.06 * W;
            let shapes = '';
            if (s.cover) {
                shapes += box('Titre', 'type="ctrTitle"', M, H * .3, W - 2 * M, H * .28, `<a:p>${runs(s.title, 4400, 'FFFFFF', true)}</a:p>`, 'b');
                if (s.sub.length) shapes += box('Sous-titre', 'type="subTitle" idx="1"', M, H * .61, W - 2 * M, H * .25, s.sub.map((r) => `<a:p><a:pPr marL="0" indent="0"><a:buNone/></a:pPr>${runs(r, 2000, 'D9D2FA')}</a:p>`).join(''));
            } else {
                const top = s.title.length ? H * .215 : H * .08, high = H * .92 - top, place = s.areas;
                if (s.title.length) shapes += box('Titre', 'type="title"', M, H * .065, W - 2 * M, H * .115, `<a:p>${runs(s.title, s.titleSize * 100, INK, true)}</a:p>`, 'ctr');
                for (const a of place) {
                    const x = M + a.x * (W - 2 * M), y = top + a.y * high, w = a.w * (W - 2 * M), h = a.h * high;
                    if (a.blocks) shapes += box('Contenu', place.filter((q) => q.blocks).length === 1 ? 'idx="1"' : '', x, y, w, h, write(a.blocks, a.size * 100));
                    else if (a.block.t === 'table') shapes += table(a.block, x, y, w, h);
                    else {
                        charts++;
                        await chartParts(files, 'ppt', charts, a.block.chart, 1200);
                        parts.push([`ppt/charts/chart${charts}.xml`, 'drawingml.chart']);
                        links.push([`g${charts}`, 'chart', `../charts/chart${charts}.xml`]);
                        shapes += `<p:graphicFrame><p:nvGraphicFramePr><p:cNvPr id="${id++}" name="Graphique" descr="${esc(a.block.chart.title)}"/><p:cNvGraphicFramePr/><p:nvPr/></p:nvGraphicFramePr><p:xfrm><a:off x="${Math.round(x)}" y="${Math.round(y)}"/><a:ext cx="${Math.round(w)}" cy="${Math.round(h)}"/></p:xfrm>${graphic('g' + charts)}</p:graphicFrame>`;
                    }
                }
            }
            files[`ppt/slides/slide${i + 1}.xml`] = `${HEAD}<p:sld ${NS} xmlns:p="http://schemas.openxmlformats.org/presentationml/2006/main"><p:cSld>${TREE}${shapes}</p:spTree></p:cSld><p:clrMapOvr><a:masterClrMapping/></p:clrMapOvr></p:sld>`;
            files[`ppt/slides/_rels/slide${i + 1}.xml.rels`] = rels(links);
            parts.push([`ppt/slides/slide${i + 1}.xml`, 'presentationml.slide']);
        }
        Object.assign(files, frameOf(slides.length, parts, title));
        return pack({ '[Content_Types].xml': types(parts), ...files });
    }
    const TREE = '<p:spTree><p:nvGrpSpPr><p:cNvPr id="1" name=""/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr><p:grpSpPr><a:xfrm><a:off x="0" y="0"/><a:ext cx="0" cy="0"/><a:chOff x="0" y="0"/><a:chExt cx="0" cy="0"/></a:xfrm></p:grpSpPr>';
    // what every presentation needs: theme, master, a layout for the first slide and one for the others
    function frameOf(count, parts) {
        const P = 'xmlns:p="http://schemas.openxmlformats.org/presentationml/2006/main"', files = {};
        const ph = (id, name, type, x, y, w, h, text) => `<p:sp><p:nvSpPr><p:cNvPr id="${id}" name="${name}"/><p:cNvSpPr><a:spLocks noGrp="1"/></p:cNvSpPr><p:nvPr><p:ph ${type}/></p:nvPr></p:nvSpPr><p:spPr><a:xfrm><a:off x="${Math.round(x * W)}" y="${Math.round(y * H)}"/><a:ext cx="${Math.round(w * W)}" cy="${Math.round(h * H)}"/></a:xfrm><a:prstGeom prst="rect"><a:avLst/></a:prstGeom></p:spPr><p:txBody><a:bodyPr lIns="0" tIns="0" rIns="0" bIns="0"><a:normAutofit/></a:bodyPr><a:lstStyle/><a:p>${text}</a:p></p:txBody></p:sp>`;
        const bar = (x, y, w, h, c) => `<p:sp><p:nvSpPr><p:cNvPr id="20" name="Trait"/><p:cNvSpPr/><p:nvPr userDrawn="1"/></p:nvSpPr><p:spPr><a:xfrm><a:off x="${Math.round(x * W)}" y="${Math.round(y * H)}"/><a:ext cx="${Math.round(w * W)}" cy="${Math.round(h * H)}"/></a:xfrm><a:prstGeom prst="rect"><a:avLst/></a:prstGeom><a:solidFill><a:schemeClr val="${c}"/></a:solidFill><a:ln><a:noFill/></a:ln></p:spPr><p:txBody><a:bodyPr/><a:lstStyle/><a:p><a:endParaRPr lang="fr-FR"/></a:p></p:txBody></p:sp>`;
        const number = ph(6, 'Numéro', 'type="sldNum" sz="quarter" idx="12"', .84, .935, .1, .04, '<a:pPr algn="r"/><a:fld id="{B6F15528-21DE-4FAA-801E-634DDDAF4B2B}" type="slidenum"><a:rPr lang="fr-FR" sz="1000"/><a:t>‹#›</a:t></a:fld>');
        const t = '<a:r><a:rPr lang="fr-FR"/><a:t>Titre</a:t></a:r>', x = '<a:r><a:rPr lang="fr-FR"/><a:t>Texte</a:t></a:r>';
        const layout = (type, name, bg, body) => `${HEAD}<p:sldLayout ${NS} ${P} type="${type}" preserve="1"><p:cSld name="${name}">${bg}${TREE}${body}</p:spTree></p:cSld><p:clrMapOvr><a:masterClrMapping/></p:clrMapOvr></p:sldLayout>`;
        files['ppt/slideLayouts/slideLayout1.xml'] = layout('title', 'Titre', `<p:bg><p:bgPr><a:gradFill><a:gsLst><a:gs pos="0"><a:srgbClr val="1B1433"/></a:gs><a:gs pos="100000"><a:srgbClr val="4B32B8"/></a:gs></a:gsLst><a:lin ang="2700000" scaled="0"/></a:gradFill><a:effectLst/></p:bgPr></p:bg>`,
            ph(2, 'Titre', 'type="ctrTitle"', .06, .3, .88, .28, t) + ph(3, 'Sous-titre', 'type="subTitle" idx="1"', .06, .61, .88, .25, x));
        files['ppt/slideLayouts/slideLayout2.xml'] = layout('obj', 'Titre et contenu', '', bar(0, .065, .012, .115, 'accent1') + ph(2, 'Titre', 'type="title"', .06, .065, .88, .115, t) + ph(3, 'Contenu', 'idx="1"', .06, .215, .88, .7, x) + number);
        for (const n of [1, 2]) { files[`ppt/slideLayouts/_rels/slideLayout${n}.xml.rels`] = rels([['m', 'slideMaster', '../slideMasters/slideMaster1.xml']]); parts.push([`ppt/slideLayouts/slideLayout${n}.xml`, 'presentationml.slideLayout']); }
        const lvl = (n, sz, extra) => `<a:lvl${n}pPr marL="${285750 * n}" indent="-285750"><a:spcBef><a:spcPts val="600"/></a:spcBef><a:buFont typeface="Arial"/><a:buChar char="•"/><a:defRPr sz="${sz}"${extra || ''}><a:solidFill><a:schemeClr val="tx1"/></a:solidFill><a:latin typeface="+mn-lt"/></a:defRPr></a:lvl${n}pPr>`;
        files['ppt/slideMasters/slideMaster1.xml'] = `${HEAD}<p:sldMaster ${NS} ${P}><p:cSld><p:bg><p:bgPr><a:solidFill><a:schemeClr val="bg1"/></a:solidFill><a:effectLst/></p:bgPr></p:bg>${TREE}${ph(2, 'Titre', 'type="title"', .06, .065, .88, .115, t)}${ph(3, 'Contenu', 'type="body" idx="1"', .06, .215, .88, .7, x)}${number}</p:spTree></p:cSld><p:clrMap bg1="lt1" tx1="dk1" bg2="lt2" tx2="dk2" accent1="accent1" accent2="accent2" accent3="accent3" accent4="accent4" accent5="accent5" accent6="accent6" hlink="hlink" folHlink="folHlink"/><p:sldLayoutIdLst><p:sldLayoutId id="2147483649" r:id="l1"/><p:sldLayoutId id="2147483650" r:id="l2"/></p:sldLayoutIdLst><p:txStyles><p:titleStyle><a:lvl1pPr><a:defRPr sz="3000" b="1"><a:solidFill><a:schemeClr val="tx1"/></a:solidFill><a:latin typeface="+mj-lt"/></a:defRPr></a:lvl1pPr></p:titleStyle><p:bodyStyle>${[1, 2, 3, 4, 5].map((n) => lvl(n, 2000 - (n - 1) * 200)).join('')}</p:bodyStyle><p:otherStyle/></p:txStyles></p:sldMaster>`;
        files['ppt/slideMasters/_rels/slideMaster1.xml.rels'] = rels([['l1', 'slideLayout', '../slideLayouts/slideLayout1.xml'], ['l2', 'slideLayout', '../slideLayouts/slideLayout2.xml'], ['t', 'theme', '../theme/theme1.xml']]);
        const c = (n, v) => `<a:${n}><a:srgbClr val="${v}"/></a:${n}>`, P7 = C().LIGHT.map((h) => h.slice(1).toUpperCase()), solid = '<a:solidFill><a:schemeClr val="phClr"/></a:solidFill>', ln = `<a:ln w="9525">${solid}</a:ln>`, none = '<a:effectStyle><a:effectLst/></a:effectStyle>';
        files['ppt/theme/theme1.xml'] = `${HEAD}<a:theme xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main" name="Camra"><a:themeElements><a:clrScheme name="Camra">${c('dk1', INK)}${c('lt1', 'FFFFFF')}${c('dk2', '2B2147')}${c('lt2', 'F4F2FB')}${c('accent1', VIOLET)}${P7.slice(1, 6).map((h, i) => c('accent' + (i + 2), h)).join('')}${c('hlink', VIOLET)}${c('folHlink', '7C4DDF')}</a:clrScheme><a:fontScheme name="Camra"><a:majorFont><a:latin typeface="Calibri"/><a:ea typeface=""/><a:cs typeface=""/></a:majorFont><a:minorFont><a:latin typeface="Calibri"/><a:ea typeface=""/><a:cs typeface=""/></a:minorFont></a:fontScheme><a:fmtScheme name="Camra"><a:fillStyleLst>${solid.repeat(3)}</a:fillStyleLst><a:lnStyleLst>${ln.repeat(3)}</a:lnStyleLst><a:effectStyleLst>${none.repeat(3)}</a:effectStyleLst><a:bgFillStyleLst>${solid.repeat(3)}</a:bgFillStyleLst></a:fmtScheme></a:themeElements></a:theme>`;
        files['ppt/presentation.xml'] = `${HEAD}<p:presentation ${NS} ${P}><p:sldMasterIdLst><p:sldMasterId id="2147483648" r:id="m"/></p:sldMasterIdLst><p:sldIdLst>${Array.from({ length: count }, (_, i) => `<p:sldId id="${256 + i}" r:id="s${i + 1}"/>`).join('')}</p:sldIdLst><p:sldSz cx="${W}" cy="${H}"/><p:notesSz cx="${H}" cy="${W}"/></p:presentation>`;
        files['ppt/_rels/presentation.xml.rels'] = rels([['m', 'slideMaster', 'slideMasters/slideMaster1.xml'], ...Array.from({ length: count }, (_, i) => [`s${i + 1}`, 'slide', `slides/slide${i + 1}.xml`]), ['t', 'theme', 'theme/theme1.xml']]);
        files['_rels/.rels'] = rels([['r1', 'officeDocument', 'ppt/presentation.xml']]);
        return files;
    }

    self.CAMRA_OFFICE = { readBook, book, chartBook, chartSheet, docx, pptx, frame, pack };
})();
