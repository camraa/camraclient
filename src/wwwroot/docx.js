/* CAMRA — a conversation as a Word document (.docx), written here without any library or server.
   The same file in Camra Web and in the desktop app. It reads the rendered Markdown (a DOM node) and never runs anything from it.
   self.CAMRA_DOCX({ title, sub, items: [{ who, node } | { who, text }] }) → Uint8Array
   Also a document written by the model (files.js): .parts({ title, node }) → the files of the archive, .zip(files) → Uint8Array */
(() => {
    'use strict';
    // XML 1.0 refuses control characters: Word would say that the file is damaged
    const esc = (s) => String(s ?? '').replace(/[\0-\x08\x0b\x0c\x0e-\x1f\ufffe\uffff]/g, '').replace(/[&<>"]/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));
    const SKIP = 'button, svg, script, style, img, .md-lang, .md-copy, .cb-head';
    const HOLDS = 'p, h1, h2, h3, h4, h5, h6, ul, ol, pre, blockquote, table, hr, div';

    const run = (text, p = '') => text.split('\n').map((l, i) => `<w:r>${p ? `<w:rPr>${p}</w:rPr>` : ''}${i ? '<w:br/>' : ''}<w:t xml:space="preserve">${esc(l)}</w:t></w:r>`).join('');
    const para = (runs, p = '') => `<w:p>${p ? `<w:pPr>${p}</w:pPr>` : ''}${runs}</w:p>`;
    const style = (name) => `<w:pStyle w:val="${name}"/>`;
    // the order of these is imposed by the format
    const ORDER = ['<w:rStyle', '<w:rFonts', '<w:b/>', '<w:i/>', '<w:strike/>'];
    const sorted = (list) => [...new Set(list)].sort((a, b) => ORDER.findIndex((o) => a.startsWith(o)) - ORDER.findIndex((o) => b.startsWith(o))).join('');
    const MARK = { STRONG: '<w:b/>', B: '<w:b/>', EM: '<w:i/>', I: '<w:i/>', S: '<w:strike/>', DEL: '<w:strike/>', CODE: '<w:rFonts w:ascii="Consolas" w:hAnsi="Consolas" w:cs="Consolas"/>' };

    function parts(doc) {
        const links = [], lists = [], charts = [];  // targets of the links; true = numbered list; charts of a document (files.js)
        function inline(node, marks = []) {
            if (node.nodeType === 3) return run(node.data.replace(/\s*\n\s*/g, ' '), sorted(marks));
            if (node.nodeType !== 1 || node.matches(SKIP)) return '';
            if (node.tagName === 'BR') return '<w:r><w:br/></w:r>';
            if (node.tagName === 'INPUT') return run(node.checked ? '☑ ' : '☐ ');
            const m = MARK[node.tagName] ? [...marks, MARK[node.tagName]] : marks;
            const href = node.tagName === 'A' ? node.getAttribute('href') || '' : '';
            if (/^(https?:\/\/|mailto:)/i.test(href)) {
                links.push(href);
                return `<w:hyperlink r:id="link${links.length}">${kids(node, [...m, '<w:rStyle w:val="Hyperlink"/>'])}</w:hyperlink>`;
            }
            return kids(node, m);
        }
        const kids = (node, marks) => [...node.childNodes].map((n) => inline(n, marks)).join('');

        // p: properties of the paragraphs; first: those of the first one only (the bullet of a list item)
        function blocks(node, p = '', first = '', depth = 0) {
            let out = '', line = '';
            const put = (runs, own) => { out += para(runs, own ?? (first || p)); first = ''; };
            const flush = () => { if (line.replace(/<[^>]+>/g, '').trim()) put(line); line = ''; };
            for (const n of node.childNodes) {
                const tag = n.nodeType === 1 ? n.tagName : '';
                if (tag && n.matches(SKIP)) continue;
                if (!tag || !n.matches(HOLDS)) { line += inline(n); continue; }
                flush();
                if (n._chart) { charts.push(n._chart); put(self.CAMRA_OFFICE.frame(n._chart, 'chart' + charts.length, charts.length), '<w:spacing w:before="120" w:after="200"/>'); continue; }
                if (tag === 'P') put(kids(n));
                else if (/^H[1-6]$/.test(tag)) {
                    const level = Number(n.dataset.level) || 0;         // set in a document only: its own first title is « Title »
                    put(kids(n), style(level === 1 && !out && !charts.length ? 'Title' : 'Heading' + Math.min(3, Math.max(level ? 1 : 2, level || Number(tag[1])))));
                }
                else if (tag === 'PRE') put(run(n.textContent.replace(/\n$/, '').replace(/\t/g, '    ')), style('Code'));
                else if (tag === 'HR') put('', '<w:pBdr><w:bottom w:val="single" w:sz="6" w:space="1" w:color="CCCCCC"/></w:pBdr>');
                else if (tag === 'BLOCKQUOTE') out += blocks(n, style('Quote'));
                else if (tag === 'TABLE') out += table(n);
                else if (tag === 'UL' || tag === 'OL') {
                    lists.push(tag === 'OL');
                    const id = lists.length, level = Math.min(depth, 5);
                    for (const li of n.children) out += blocks(li, `<w:ind w:left="${(level + 1) * 500}"/>`, `<w:numPr><w:ilvl w:val="${level}"/><w:numId w:val="${id}"/></w:numPr>`, depth + 1);
                } else out += blocks(n, p, first, depth);
            }
            flush();
            return out;
        }
        function table(el) {
            const rows = [...el.rows], cols = Math.max(1, ...rows.map((r) => r.cells.length)), w = Math.floor(9000 / cols);
            const cell = (c) => `<w:tc><w:tcPr><w:tcW w:w="${w}" w:type="dxa"/>${c?.tagName === 'TH' ? '<w:shd w:val="clear" w:color="auto" w:fill="F1EEFC"/>' : ''}</w:tcPr>${para(c ? kids(c, c.tagName === 'TH' ? ['<w:b/>'] : []) : '', '<w:spacing w:after="40"/>')}</w:tc>`;
            const side = ['top', 'left', 'bottom', 'right', 'insideH', 'insideV'].map((s) => `<w:${s} w:val="single" w:sz="4" w:space="0" w:color="BBBBBB"/>`).join('');
            return `<w:tbl><w:tblPr><w:tblW w:w="9000" w:type="dxa"/><w:tblBorders>${side}</w:tblBorders></w:tblPr><w:tblGrid>${`<w:gridCol w:w="${w}"/>`.repeat(cols)}</w:tblGrid>${
                rows.map((r) => `<w:tr>${Array.from({ length: cols }, (_, i) => cell(r.cells[i])).join('')}</w:tr>`).join('')}</w:tbl>${para('')}`;
        }

        const body = doc.node ? blocks(doc.node) : para(run(doc.title), style('Title')) + para(run(doc.sub || ''), style('Subtitle')) + doc.items.map((x) =>
            para(run(x.who), style('Heading1')) + (x.node ? blocks(x.node) : String(x.text ?? '').split('\n').map((l) => para(run(l))).join(''))).join('');

        const W = 'xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"', REL = 'http://schemas.openxmlformats.org/officeDocument/2006/relationships';
        const head = '<?xml version="1.0" encoding="UTF-8" standalone="yes"?>\n';
        const st = (id, name, p, r, based = '<w:basedOn w:val="Normal"/>') => `<w:style w:type="paragraph" w:styleId="${id}"><w:name w:val="${name}"/>${based}<w:pPr>${p}</w:pPr><w:rPr>${r}</w:rPr></w:style>`;
        const h = (n, size, color) => st('Heading' + n, 'heading ' + n, `<w:keepNext/><w:spacing w:before="${n === 1 ? 320 : 200}" w:after="80"/><w:outlineLvl w:val="${n - 1}"/>`, `<w:b/><w:color w:val="${color}"/><w:sz w:val="${size}"/>`);
        const level = (i, num) => `<w:lvl w:ilvl="${i}"><w:start w:val="1"/><w:numFmt w:val="${num ? 'decimal' : 'bullet'}"/><w:lvlText w:val="${num ? `%${i + 1}.` : '•'}"/><w:lvlJc w:val="left"/><w:pPr><w:ind w:left="${(i + 1) * 500}" w:hanging="300"/></w:pPr></w:lvl>`;
        const files = {
            '[Content_Types].xml': `${head}<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Default Extension="xlsx" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"/>${charts.map((_, i) => `<Override PartName="/word/charts/chart${i + 1}.xml" ContentType="application/vnd.openxmlformats-officedocument.drawingml.chart+xml"/>`).join('')}${
                [['document', 'document.main'], ['styles', 'styles'], ['numbering', 'numbering']].map(([f, c]) => `<Override PartName="/word/${f}.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.${c}+xml"/>`).join('')}</Types>`,
            '_rels/.rels': `${head}<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="r1" Type="${REL}/officeDocument" Target="word/document.xml"/></Relationships>`,
            'word/_rels/document.xml.rels': `${head}<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="styles" Type="${REL}/styles" Target="styles.xml"/><Relationship Id="numbering" Type="${REL}/numbering" Target="numbering.xml"/>${
                links.map((u, i) => `<Relationship Id="link${i + 1}" Type="${REL}/hyperlink" Target="${esc(u)}" TargetMode="External"/>`).join('')}${charts.map((_, i) => `<Relationship Id="chart${i + 1}" Type="${REL}/chart" Target="charts/chart${i + 1}.xml"/>`).join('')}</Relationships>`,
            'word/styles.xml': `${head}<w:styles ${W}><w:docDefaults><w:rPrDefault><w:rPr><w:rFonts w:ascii="Calibri" w:hAnsi="Calibri" w:cs="Calibri"/><w:sz w:val="22"/></w:rPr></w:rPrDefault><w:pPrDefault><w:pPr><w:spacing w:after="120" w:line="264" w:lineRule="auto"/></w:pPr></w:pPrDefault></w:docDefaults>${
                st('Normal', 'Normal', '', '', '').replace('w:styleId', 'w:default="1" w:styleId')}${st('Title', 'Title', '<w:spacing w:after="60"/>', `<w:b/>${doc.node ? '<w:color w:val="5B3FD0"/>' : ''}<w:sz w:val="40"/>`)}${
                st('Subtitle', 'Subtitle', '<w:spacing w:after="240"/>', '<w:color w:val="777777"/><w:sz w:val="20"/>')}${doc.node ? h(1, 32, '5B3FD0') + h(2, 26, '1D1B26') + h(3, 23, '1D1B26') : h(1, 24, '7C4DDF') + h(2, 28, '1D1B26') + h(3, 24, '1D1B26')}${
                st('Code', 'Code', '<w:shd w:val="clear" w:color="auto" w:fill="F4F3F7"/><w:spacing w:line="240" w:lineRule="auto"/>', '<w:rFonts w:ascii="Consolas" w:hAnsi="Consolas" w:cs="Consolas"/><w:sz w:val="18"/>')}${
                st('Quote', 'Quote', '<w:pBdr><w:left w:val="single" w:sz="18" w:space="10" w:color="CFC6EE"/></w:pBdr><w:ind w:left="300"/>', '<w:color w:val="555555"/>')
                }<w:style w:type="character" w:styleId="Hyperlink"><w:name w:val="Hyperlink"/><w:rPr><w:color w:val="5B3FD0"/><w:u w:val="single"/></w:rPr></w:style></w:styles>`,
            'word/numbering.xml': `${head}<w:numbering ${W}>${[false, true].map((num, i) => `<w:abstractNum w:abstractNumId="${i}"><w:multiLevelType w:val="multilevel"/>${[0, 1, 2, 3, 4, 5].map((l) => level(l, num)).join('')}</w:abstractNum>`).join('')}${
                lists.map((num, i) => `<w:num w:numId="${i + 1}"><w:abstractNumId w:val="${num ? 1 : 0}"/>${num ? [0, 1, 2, 3, 4, 5].map((l) => `<w:lvlOverride w:ilvl="${l}"><w:startOverride w:val="1"/></w:lvlOverride>`).join('') : ''}</w:num>`).join('')}</w:numbering>`,
            'word/document.xml': `${head}<w:document ${W} xmlns:r="${REL}"><w:body>${body}<w:sectPr><w:pgSz w:w="11906" w:h="16838"/><w:pgMar w:top="1300" w:right="1400" w:bottom="1300" w:left="1400" w:header="700" w:footer="700" w:gutter="0"/></w:sectPr></w:body></w:document>`,
        };
        return { files, charts };
    }
    const build = (doc) => zip(parts(doc).files);

    // ---- zip
    const CRC = Uint32Array.from({ length: 256 }, (_, n) => { for (let k = 0; k < 8; k++) n = n & 1 ? 0xedb88320 ^ (n >>> 1) : n >>> 1; return n >>> 0; });
    function zip(files) {
        const enc = new TextEncoder(), parts = [], dir = [];
        let at = 0;
        const words = (list) => { const b = new DataView(new ArrayBuffer(list.reduce((n, [, s]) => n + s, 0))); let i = 0; for (const [v, s] of list) { if (s === 2) b.setUint16(i, v, true); else b.setUint32(i, v, true); i += s; } return new Uint8Array(b.buffer); };
        for (const [name, part] of Object.entries(files)) {
            // text, bytes, or { plain, packed } when it is already compressed (office.js)
            const n = enc.encode(name), plain = part.plain || (typeof part === 'string' ? enc.encode(part) : part), data = part.packed || plain;
            let crc = 0xffffffff;
            for (const x of plain) crc = CRC[(crc ^ x) & 255] ^ (crc >>> 8);
            // version, UTF-8 names, compression (0 or 8), time, date (1/1/1980), crc, sizes, length of the name, no extra field
            const info = [[20, 2], [0x800, 2], [part.packed ? 8 : 0, 2], [0, 2], [33, 2], [(crc ^ 0xffffffff) >>> 0, 4], [data.length, 4], [plain.length, 4], [n.length, 2], [0, 2]];
            const local = words([[0x04034b50, 4], ...info]);
            parts.push(local, n, data);
            dir.push(words([[0x02014b50, 4], [20, 2], ...info, [0, 2], [0, 2], [0, 2], [0, 4], [at, 4]]), n);
            at += local.length + n.length + data.length;
        }
        const size = dir.reduce((n, d) => n + d.length, 0), count = dir.length / 2;
        const all = [...parts, ...dir, words([[0x06054b50, 4], [0, 2], [0, 2], [count, 2], [count, 2], [size, 4], [at, 4], [0, 2]])];
        const out = new Uint8Array(all.reduce((n, p) => n + p.length, 0));
        let i = 0;
        for (const p of all) { out.set(p, i); i += p.length; }
        return out;
    }

    self.CAMRA_DOCX = Object.assign(build, { parts, zip });
})();
