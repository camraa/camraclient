/* CAMRA — reads the archive ChatGPT or Claude sends to someone who asks for their data, and turns its conversations into
   Camra ones. Everything happens on the device: the archive is never sent, only the text of the conversations chosen.
   Kept: questions, answers, names of the joined files, text pasted as a file (Claude), canvas and artifacts.
   Left out: reasoning, tools, hidden messages, abandoned versions of a message, and the images themselves.
   self.CAMRA_IMPORT(files, progress) → { items: [{ from, session, size }], big, empty, broken }
   The same file is in camra-web (src/assets/) and camraclient (src/wwwroot/): change both. */
(() => {
    'use strict';
    const MAX_CONVERSATION = 7.5 * 1024 * 1024;     // bytes; the API takes 8 MB with everything around the messages
    const MAX_FILE_TEXT = 200_000;                  // characters of joined text in one message, as in the chat
    const err = (code) => Object.assign(new Error(code), { code });
    const clean = (s) => String(s ?? '').replace(/\0/g, '').replace(/\r\n?/g, '\n');

    // ------------------------------------------------------------------ the archive
    // Only the list of a zip and the parts we need are read: with its images, an archive can weigh several GB.
    const view = async (blob, from, to) => new DataView(await blob.slice(from, to).arrayBuffer());
    async function zipEntries(file) {
        const from = Math.max(0, file.size - 65_557), tail = await view(file, from, file.size);
        let end = tail.byteLength - 22;
        while (end >= 0 && tail.getUint32(end, true) !== 0x06054b50) end--;
        if (end < 0) throw err('read');
        let size = tail.getUint32(end + 12, true), at = tail.getUint32(end + 16, true);
        if ((at === 0xffffffff || size === 0xffffffff) && from + end >= 20) {                         // zip64
            const loc = await view(file, from + end - 20, from + end);
            if (loc.getUint32(0, true) !== 0x07064b50) throw err('read');
            const pos = Number(loc.getBigUint64(8, true)), rec = await view(file, pos, pos + 56);
            size = Number(rec.getBigUint64(40, true)); at = Number(rec.getBigUint64(48, true));
        }
        const v = await view(file, at, at + size), out = [];
        for (let p = 0; p + 46 <= v.byteLength && v.getUint32(p, true) === 0x02014b50;) {
            const nameLen = v.getUint16(p + 28, true), extraLen = v.getUint16(p + 30, true);
            const e = { name: new TextDecoder().decode(new Uint8Array(v.buffer, p + 46, nameLen)), method: v.getUint16(p + 10, true), size: v.getUint32(p + 20, true), at: v.getUint32(p + 42, true) };
            for (let x = p + 46 + nameLen, stop = x + extraLen; x + 4 <= stop; x += 4 + v.getUint16(x + 2, true)) {
                if (v.getUint16(x, true) !== 1) continue;
                let q = x + 4 + (v.getUint32(p + 24, true) === 0xffffffff ? 8 : 0);
                if (e.size === 0xffffffff) { e.size = Number(v.getBigUint64(q, true)); q += 8; }
                if (e.at === 0xffffffff) e.at = Number(v.getBigUint64(q, true));
            }
            out.push(e);
            p += 46 + nameLen + extraLen + v.getUint16(p + 32, true);
        }
        return out;
    }
    async function zipStream(file, e) {
        const head = await view(file, e.at, e.at + 30);
        if (head.getUint32(0, true) !== 0x04034b50 || (e.method !== 0 && e.method !== 8)) throw err('read');
        const from = e.at + 30 + head.getUint16(26, true) + head.getUint16(28, true);
        const raw = file.slice(from, from + e.size).stream();
        return e.method ? raw.pipeThrough(new DecompressionStream('deflate-raw')) : raw;
    }
    // Calls each(object) for every object of a JSON array, without ever holding the whole file (hundreds of MB for some)
    async function eachObject(stream, each) {
        const rd = stream.getReader(), dec = new TextDecoder();
        let depth = 0, string = false, escaped = false, open = false, array = false, parts = [];
        for (let last = false; !last;) {
            const { value, done } = await rd.read();
            last = done;
            const s = done ? dec.decode() : dec.decode(value, { stream: true });
            let from = 0;
            for (let i = 0; i < s.length; i++) {
                const c = s.charCodeAt(i);
                if (string) {
                    if (escaped) escaped = false; else if (c === 92) escaped = true; else if (c === 34) string = false;
                } else if (c === 34) string = true;
                else if (c === 123 || c === 91) {
                    if (!depth) { if (c === 91) array = true; else { rd.cancel().catch(() => {}); return false; } }
                    if (++depth === 2 && c === 123) { open = true; from = i; }
                } else if (c === 125 || c === 93) {
                    if (depth-- === 2 && open) {
                        parts.push(s.slice(from, i + 1));
                        const json = parts.join('');
                        open = false; parts = [];
                        await each(json);
                    }
                }
            }
            if (open) parts.push(s.slice(from));
        }
        return array;
    }

    // ------------------------------------------------------------------ what both have in common
    // a block of code, whatever it contains
    function fence(info, code) {
        const longest = Math.max(2, ...(code.match(/`+/g) || []).map((x) => x.length));
        const ticks = '`'.repeat(longest + 1);
        return `${ticks}${info}\n${code.replace(/\n$/, '')}\n${ticks}`;
    }
    const word = (s, max = 30) => String(s || '').toLowerCase().replace(/[^a-z0-9+#._-]/g, '').slice(0, max);
    // a page or a drawing becomes an artifact (artifacts.js), a text is written as it is, the rest is a block of code
    function work({ id, title, kind, code }) {
        title = clean(title || id || '').replace(/["\s]+/g, ' ').trim().slice(0, 120);
        if (kind === 'html' || kind === 'svg') return fence(`artifact type=${kind} id=${word(id || title, 80) || kind} title="${title || kind}"`, code);
        return (title ? `**${title}**\n\n` : '') + (kind === 'text' ? code : fence(kind, code));
    }
    // files in the format of the chat (webfiles.js); what the archive does not contain is said to the model
    const joined = (files) => {
        let room = MAX_FILE_TEXT;
        return files.map((f) => {
            const text = f.text ? clean(f.text).slice(0, room) : '(contenu absent de l\'export)';
            if (f.text) room -= text.length;
            return `\n\nFichier joint : ${clean(f.name).replace(/[\n`]+/g, ' ').trim().slice(0, 200) || 'image'}\n\`\`\`\n${text || '…'}\n\`\`\``;
        }).join('');
    };
    const time = (v) => { const n = typeof v === 'number' ? v * 1000 : Date.parse(v || ''); return Number.isFinite(n) && n > 0 ? Math.min(Math.floor(n), Date.now()) : 0; };

    function build(from, id, title, created, updated, turns) {
        const said = [];
        for (const m of turns) {
            const text = m.text.trim(), files = m.files || [], last = said[said.length - 1];
            if (!text && !files.length) continue;
            if (last?.role === m.role) { last.text = [last.text, text].filter(Boolean).join('\n\n'); last.files.push(...files); } else said.push({ ...m, text, files: [...files] });
        }
        if (!said.length) return null;
        const at = Math.max(0, ...turns.map((m) => m.ts || 0)) || updated || created || Date.now();
        const name = clean(title).replace(/\s+/g, ' ').trim() || (said.find((m) => m.role === 'user') || said[0]).text.replace(/\s+/g, ' ').slice(0, 60) || (from === 'claude' ? 'Claude' : 'ChatGPT');
        const messages = said.map((m) => ({ role: m.role, content: (m.text + joined(m.files)).trim(), ts: m.ts || at, ...(m.role === 'assistant' ? { model: String(m.model).slice(0, 80) } : {}), via: from }));
        // the same conversation always gets the same id: importing again does not make a copy
        const own = String(id || '').replace(/[^A-Za-z0-9]/g, '').slice(0, 32) || `${from}${created || at}`;
        return { id: own, title: name.slice(0, 200), createdAt: created || messages[0].ts, updatedAt: at, messages };
    }

    // ------------------------------------------------------------------ ChatGPT: a tree of messages, current_node is the end of the version shown
    function chatgptText(m) {
        const c = m.content || {};
        const parts = Array.isArray(c.parts) ? c.parts : [];
        let images = 0;
        let text = c.content_type === 'code' ? fence(word(c.language === 'unknown' ? '' : c.language), clean(c.text)) : parts.map((p) => {
            if (typeof p === 'string') return p;
            if (p?.content_type === 'image_asset_pointer') images++;
            return typeof p?.text === 'string' ? p.text : '';                      // audio_transcription
        }).filter(Boolean).join('\n\n');
        // sources: ChatGPT writes private characters, with the readable version next to the message
        for (const r of Array.isArray(m.metadata?.content_references) ? m.metadata.content_references : []) {
            if (typeof r?.matched_text === 'string' && /[\ue200【]/.test(r.matched_text) && typeof r.alt === 'string') text = text.split(r.matched_text).join(r.alt);
        }
        text = text.replace(/\ue200(\w+)\ue202?([^\ue201]*)\ue201/g, (_, kind, rest) => { try { return kind === 'entity' ? String(JSON.parse(rest)[1] ?? '') : ''; } catch { return ''; } })
            .replace(/【[^】\n]*†[^】\n]*】/g, '').replace(/[\ue200-\ue2ff]/g, '');
        return { text: clean(text), images };
    }
    function chatgpt(c) {
        const map = c.mapping;
        let node = map[c.current_node];
        if (!node) node = Object.values(map).filter((n) => n?.message && !n.children?.length).sort((a, b) => (b.message.create_time || 0) - (a.message.create_time || 0))[0];
        const path = [];
        for (const seen = new Set(); node && !seen.has(node); node = map[node.parent]) { seen.add(node); if (node.message) path.unshift(node.message); }
        const turns = [], canvas = new Map();
        for (const m of path) {
            const role = m.author?.role, type = m.content?.content_type, meta = m.metadata || {};
            if (meta.is_visually_hidden_from_conversation || m.weight === 0) continue;
            const model = meta.model_slug || c.default_model_slug || 'ChatGPT', ts = time(m.create_time);
            if (role === 'user' && (type === 'text' || type === 'multimodal_text')) {
                const { text, images } = chatgptText(m);
                const names = (Array.isArray(meta.attachments) ? meta.attachments : []).map((a) => a?.name).filter(Boolean);
                turns.push({ role, text, ts, files: (names.length ? names : Array(images).fill('image')).map((name) => ({ name })) });
            } else if (role === 'assistant' && /^canmore\./.test(m.recipient || '')) {
                let a;
                try { a = JSON.parse(m.content.text ?? m.content.parts?.join('')); } catch { continue; }
                // an update gives the text to replace as a pattern; ChatGPT rewrites the whole document with ".*"
                const old = [...canvas.values()].pop(), all = (Array.isArray(a?.updates) ? a.updates : []).find((u) => u?.pattern === '.*');
                const doc = typeof a?.content === 'string' ? { id: a.name, title: a.name, type: a.type, code: a.content } : old && typeof all?.replacement === 'string' ? { ...old, code: all.replacement } : null;
                if (!doc) continue;
                canvas.delete(doc.id); canvas.set(doc.id, doc);
                const lang = /^code\/(.+)/.exec(doc.type || '')?.[1];
                turns.push({ role, ts, model, text: work({ ...doc, kind: lang ? word(lang) : 'text', code: clean(doc.code) }) });
            } else if (role === 'assistant' && (!m.recipient || m.recipient === 'all') && m.channel !== 'commentary' && ['text', 'multimodal_text', 'code'].includes(type)) {
                const { text, images } = chatgptText(m);
                turns.push({ role, ts, model, text: [text, ...Array(images).fill('*[image]*')].filter(Boolean).join('\n\n') });
            } else if (role === 'tool' && type === 'multimodal_text') {                                   // an image made by ChatGPT
                const { images } = chatgptText(m);
                if (images) turns.push({ role: 'assistant', ts, model, text: Array(images).fill('*[image]*').join('\n\n') });
            }
        }
        return build('chatgpt', c.conversation_id || c.id, c.title, time(c.create_time), time(c.update_time), turns);
    }

    // ------------------------------------------------------------------ Claude: a list; when a message was rewritten, the version kept is the newest
    const ARTIFACT = { 'text/html': 'html', 'image/svg+xml': 'svg', 'text/markdown': 'text', 'application/vnd.ant.mermaid': 'mermaid', 'application/vnd.ant.react': 'jsx' };
    const KIND = { html: 'html', htm: 'html', svg: 'svg', md: 'text', markdown: 'text', txt: 'text' };
    function claude(c) {
        let list = c.chat_messages.filter((m) => m && typeof m === 'object');
        const ROOT = '00000000-0000-4000-8000-000000000000', byId = new Map(list.map((m) => [m.uuid, m]));
        if (list.length && list.every((m) => m.uuid && (m.parent_message_uuid === ROOT || byId.has(m.parent_message_uuid)))) {
            let m = list.reduce((a, b) => (time(b.created_at) >= time(a.created_at) ? b : a));
            const path = [];
            for (const seen = new Set(); m && !seen.has(m); m = byId.get(m.parent_message_uuid)) { seen.add(m); path.unshift(m); }
            list = path;
        }
        const works = new Map(), turns = [];
        for (const m of list) {
            const user = m.sender === 'human' || m.sender === 'user', ts = time(m.created_at);
            const blocks = Array.isArray(m.content) ? m.content : [], touched = new Set(), text = [];
            for (const b of blocks) {
                if (b?.type === 'text' && typeof b.text === 'string') text.push(b.text);
                const a = b?.type === 'tool_use' && !user ? b.input : null;
                if (!a || typeof a !== 'object') continue;
                if (b.name === 'artifacts') {
                    const old = works.get(a.id) || {}, w = { id: a.id, title: a.title || old.title, kind: ARTIFACT[a.type] ?? (a.type ? word(a.language) : old.kind ?? ''), code: old.code || '' };
                    if (a.command === 'update') { if (!a.old_str) continue; w.code = w.code.replace(a.old_str, () => a.new_str ?? ''); } else w.code = clean(a.content);
                    if (w.code) { works.set(a.id, w); touched.add(a.id); }
                } else if (typeof a.path === 'string' && (b.name === 'create_file' || b.name === 'str_replace')) {      // files Claude writes in its own workspace
                    const name = a.path.split('/').pop(), ext = word(/\.(\w+)$/.exec(name)?.[1]), old = works.get(a.path);
                    const code = b.name === 'create_file' ? clean(a.file_text) : old && a.old_str ? old.code.replace(a.old_str, () => a.new_str ?? '') : '';
                    if (code) { works.set(a.path, { id: name, title: name, kind: KIND[ext] || ext, code }); touched.add(a.path); }
                }
            }
            const body = text.join('\n\n').trim() || (touched.size ? '' : String(m.text || ''));
            const pasted = (Array.isArray(m.attachments) ? m.attachments : []).filter((f) => f).map((f) => ({ name: f.file_name || 'texte.txt', text: f.extracted_content }));
            const others = (Array.isArray(m.files) ? m.files : []).map((f) => f?.file_name).filter((n) => n && !pasted.some((p) => p.name === n)).map((name) => ({ name }));
            turns.push({ role: user ? 'user' : 'assistant', ts, model: c.model || 'Claude', files: user ? [...pasted, ...others] : [], text: [clean(body), ...[...touched].map((id) => work(works.get(id)))].filter((x) => x.trim()).join('\n\n') });
        }
        return build('claude', c.uuid, c.name, time(c.created_at), time(c.updated_at), turns);
    }

    // ------------------------------------------------------------------ progress(number of conversations read)
    async function read(files, progress = () => {}) {
        const found = new Map(), out = { items: [], big: 0, empty: 0, broken: 0 };
        let known = 0, seen = 0, at = Date.now();
        const each = async (json) => {
            let c, from, session;
            try { c = JSON.parse(json); } catch { out.broken++; return; }
            if (c.mapping && typeof c.mapping === 'object') from = 'chatgpt'; else if (Array.isArray(c.chat_messages)) from = 'claude'; else return;
            known++;
            try { session = (from === 'claude' ? claude : chatgpt)(c); } catch { out.broken++; return; }
            seen++;
            if (Date.now() - at > 80) { progress(seen); await new Promise((r) => setTimeout(r)); at = Date.now(); }     // lets the page breathe
            if (!session) { out.empty++; return; }
            const size = new Blob([JSON.stringify(session)]).size;
            if (size > MAX_CONVERSATION) { out.big++; return; }
            const before = found.get(session.id);                                    // the same one in two archives: the most recent
            if (!before || before.session.updatedAt < session.updatedAt) found.set(session.id, { from, session, size });
        };
        for (const file of files) {
            const head = await view(file, 0, 4), zip = head.byteLength === 4 && head.getUint32(0, true) === 0x04034b50;
            try {
                if (!zip) { await eachObject(file.stream(), each); continue; }
                for (const e of (await zipEntries(file)).filter((x) => /(?:^|\/)conversations(?:[-_]\d+)?\.json$/i.test(x.name))) await eachObject(await zipStream(file, e), each);
            } catch (e) { throw e.code && typeof e.code === 'string' ? e : err('read'); }
        }
        if (!known) throw err(out.broken ? 'read' : 'none');
        out.items = [...found.values()].sort((a, b) => b.session.updatedAt - a.session.updatedAt);
        return out;
    }

    self.CAMRA_IMPORT = read;
})();
