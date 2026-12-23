'use strict';
// CAMRA API (OpenAI-compatible, streamed) and sign-in with camra.fr. No dependency on VS Code.

// Reservation made by the API before it answers: (input + max output) x rate. camra-beast's default max output is
// huge, so a normal balance would be refused. Same cap as the desktop app (ApiClient.CapOutput).
const MAX_OUTPUT = 32000;
const FALLBACK_MODELS = ['camra-gpt', 'camra-arion', 'camra-beast'];

class ApiError extends Error {
    constructor(status, message) { super(message); this.status = status; }
}

const trimUrl = (u) => String(u || '').replace(/\/+$/, '');

async function errorOf(res) {
    const body = await res.text().catch(() => '');
    let msg;
    try { const e = JSON.parse(body).error; msg = typeof e === 'string' ? e : e?.message; } catch { /* not JSON */ }
    return new ApiError(res.status, msg || body.slice(0, 300) || res.statusText || `HTTP ${res.status}`);
}

/** Text of a server-sent-events body, one parsed `data:` object at a time. */
async function* sse(body) {
    const decoder = new TextDecoder();
    let buf = '';
    const parse = (line) => {
        if (!line.startsWith('data:')) return undefined;
        const data = line.slice(5).trim();
        if (data === '[DONE]') return null;
        try { return JSON.parse(data); } catch { return undefined; }
    };
    for await (const part of body) {
        buf += decoder.decode(part, { stream: true });
        const lines = buf.split(/\r?\n/);
        buf = lines.pop();
        for (const line of lines) {
            const o = parse(line);
            if (o === null) return;
            if (o) yield o;
        }
    }
    const last = parse(buf);
    if (last) yield last;
}

class Api {
    /** @param {() => {baseUrl: string, key: string}} options read at each call: settings and key can change */
    constructor(options) { this.options = options; }

    async request(path, init = {}) {
        const { baseUrl, key } = this.options();
        const res = await fetch(trimUrl(baseUrl) + path, {
            ...init,
            headers: { 'Content-Type': 'application/json', Authorization: `Bearer ${key}`, ...init.headers },
        });
        if (!res.ok) throw await errorOf(res);
        return res;
    }

    /** Camra's own models only, like the site and the desktop app. */
    async models() {
        const j = await (await this.request('/models', { signal: AbortSignal.timeout(20000) })).json();
        const ids = (j.data || []).map((m) => m.id).filter((id) => /^camra-/i.test(id || ''));
        return ids.length ? [...new Set(ids)] : FALLBACK_MODELS;
    }

    /** Token balance, or null when the API does not give one. */
    async balance() {
        const j = await (await this.request('/account', { signal: AbortSignal.timeout(20000) })).json();
        // { remaining_tokens, "…Tokens": { remaining } }: the object is the balance Camra's models use, remaining_tokens the old Regular one
        const own = Object.entries(j).find(([k, v]) => /tokens$/i.test(k) && typeof v?.remaining === 'number');
        return own ? own[1].remaining : [j.remaining_tokens, j.balance].find((v) => typeof v === 'number') ?? null;
    }

    /**
     * Streams one answer. Returns { content, toolCalls: [{id, name, args}] }.
     * @param {{model: string, messages: object[], tools?: object[], effort?: string, maxTokens?: number}} req
     */
    async chat(req, { onText = () => {}, onReasoning = () => {}, onUsage = () => {}, signal } = {}) {
        const payload = { model: req.model, messages: req.messages, stream: true, stream_options: { include_usage: true } };
        if (req.maxTokens) payload.max_tokens = req.maxTokens;
        else if (req.model === 'camra-beast') payload.max_tokens = MAX_OUTPUT;
        if (req.tools?.length) payload.tools = req.tools;
        if (req.effort) payload.reasoning_effort = req.effort;
        const res = await this.request('/chat/completions', { method: 'POST', body: JSON.stringify(payload), signal });

        let content = '';
        const calls = new Map();
        const addCall = (i, tc) => {
            const c = calls.get(i) || { id: '', name: '', args: '' };
            if (tc.id) c.id = tc.id;
            c.name += tc.function?.name || '';
            c.args += tc.function?.arguments || '';
            calls.set(i, c);
        };
        const read = (part) => {
            if (!part) return;
            const thought = part.reasoning_content || part.reasoning;
            if (typeof thought === 'string') onReasoning(thought);
            if (typeof part.content === 'string' && part.content) { content += part.content; onText(part.content); }
            (part.tool_calls || []).forEach((tc, i) => addCall(tc.index ?? i, tc));
        };
        if ((res.headers.get('content-type') || '').includes('event-stream')) {
            for await (const chunk of sse(res.body)) {
                if (chunk.error) throw new ApiError(500, chunk.error.message || JSON.stringify(chunk.error));
                read(chunk.choices?.[0]?.delta);
                if (chunk.usage) onUsage(chunk.usage);
            }
        } else {
            const body = await res.json();
            read(body.choices?.[0]?.message);
            if (body.usage) onUsage(body.usage);
        }

        const toolCalls = [...calls.entries()].sort((a, b) => a[0] - b[0]).map(([, c]) => c).filter((c) => c.name);
        toolCalls.forEach((c, i) => { c.id ||= `call_${Date.now()}_${i}`; c.args ||= '{}'; });
        return { content, toolCalls };
    }
}

async function post(url, body, signal) {
    const res = await fetch(url, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body), signal });
    if (!res.ok) throw await errorOf(res);
    return res.json();
}

const sleep = (ms, signal) => new Promise((resolve, reject) => {
    signal?.throwIfAborted();
    const stop = () => { clearTimeout(t); reject(signal.reason); };
    const t = setTimeout(() => { signal?.removeEventListener('abort', stop); resolve(); }, ms);
    signal?.addEventListener('abort', stop, { once: true });
});

/**
 * "Sign in with camra.fr": same code flow as the desktop app (docs/SITE_INTEGRATION.md, section 1).
 * Returns { status: 'approved', api_key, user } or { status: 'denied' | 'expired' }.
 */
async function link(siteUrl, { client = 'camra-vscode', version, device, onCode, signal }) {
    const site = trimUrl(siteUrl);
    const start = await post(`${site}/api/app/link/start`, { client, version, device_name: device }, signal);
    await onCode({ userCode: start.user_code, url: start.verify_url || `${site}/app/link/?code=${start.user_code}` });
    const end = Date.now() + (start.expires_in || 600) * 1000;
    while (Date.now() < end) {
        await sleep(Math.max(1, start.interval || 3) * 1000, signal);
        try {
            const r = await post(`${site}/api/app/link/poll`, { code: start.code }, signal);
            if (r.status !== 'pending') return r;
        } catch (err) {
            if (signal?.aborted) throw err;
            // the site is restarting, too many requests, connection lost for a moment: try again until the code expires
            if (err instanceof ApiError && err.status < 500 && err.status !== 429) throw err;
        }
    }
    return { status: 'expired' };
}

module.exports = { Api, ApiError, link, sse, trimUrl, FALLBACK_MODELS, MAX_OUTPUT };
