// CAMRA API (OpenAI-compatible, streamed) and sign-in with camra.fr. Same rules as vscode/lib/api.js, without the tools.

export const API = 'https://api.camra.fr/v1';
export const SITE = 'https://camra.fr';
export const MODELS = ['camra-gpt', 'camra-arion', 'camra-beast'];
// camra-beast's default max output is huge and reserved before the answer: a normal balance would be refused
const MAX_OUTPUT = 32000;

export class ApiError extends Error {
    constructor(status, message) { super(message); this.status = status; }
}

async function check(res) {
    if (res.ok) return res;
    const body = await res.text().catch(() => '');
    let msg;
    try { const e = JSON.parse(body).error; msg = typeof e === 'string' ? e : e?.message; } catch { /* not JSON */ }
    throw new ApiError(res.status, msg || `HTTP ${res.status}`);
}

const call = async (path, key, init = {}) => check(await fetch(API + path, {
    signal: AbortSignal.timeout(20000), ...init, headers: { 'Content-Type': 'application/json', Authorization: `Bearer ${key}` },
}));

/** Parsed `data:` objects of a server-sent-events body. */
export async function* sse(body) {
    const decoder = new TextDecoder();
    let buf = '';
    for await (const part of body) {
        buf += decoder.decode(part, { stream: true });
        const lines = buf.split(/\r?\n/);
        buf = lines.pop();
        for (const line of lines) {
            if (!line.startsWith('data:')) continue;
            const data = line.slice(5).trim();
            if (data === '[DONE]') return;
            try { yield JSON.parse(data); } catch { /* comment or keep-alive */ }
        }
    }
}

/** Camra's own models only, like the site and the apps. */
export async function models(key) {
    const j = await (await call('/models', key)).json();
    const ids = (j.data || []).map((m) => m.id).filter((id) => /^camra-/i.test(id || ''));
    return ids.length ? [...new Set(ids)] : MODELS;
}

/** Token balance, or null when the API does not give one. */
export async function balance(key) {
    const j = await (await call('/account', key)).json();
    // { remaining_tokens, "…Tokens": { remaining } }: the object is the balance Camra's models use, remaining_tokens the old Regular one
    const own = Object.entries(j).find(([k, v]) => /tokens$/i.test(k) && typeof v?.remaining === 'number');
    return own ? own[1].remaining : [j.remaining_tokens, j.balance].find((v) => typeof v === 'number') ?? null;
}

/** Streams one answer: onText gets each piece. */
export async function chat(key, { model, messages }, onText, signal) {
    const payload = { model, messages, stream: true };
    if (model === 'camra-beast') payload.max_tokens = MAX_OUTPUT;
    const res = await call('/chat/completions', key, { method: 'POST', body: JSON.stringify(payload), signal });
    if (!(res.headers.get('content-type') || '').includes('event-stream')) {
        return onText((await res.json()).choices?.[0]?.message?.content || '');
    }
    for await (const chunk of sse(res.body)) {
        if (chunk.error) throw new ApiError(500, chunk.error.message || JSON.stringify(chunk.error));
        const text = chunk.choices?.[0]?.delta?.content;
        if (typeof text === 'string' && text) onText(text);
    }
}

const post = async (path, body, signal) => (await check(await fetch(SITE + path, {
    method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body), signal,
}))).json();

const sleep = (ms, signal) => new Promise((resolve, reject) => {
    signal.throwIfAborted();
    const stop = () => { clearTimeout(t); reject(signal.reason); };
    const t = setTimeout(() => { signal.removeEventListener('abort', stop); resolve(); }, ms);
    signal.addEventListener('abort', stop, { once: true });
});

/**
 * "Sign in with camra.fr": same code flow as the desktop app (docs/SITE_INTEGRATION.md, section 1).
 * Returns { status: 'approved', api_key, user } or { status: 'denied' | 'expired' }.
 */
export async function link({ version, device, onCode, signal }) {
    const start = await post('/api/app/link/start', { client: 'camra-chrome', version, device_name: device }, signal);
    onCode(start.user_code, `${SITE}/app/link/?code=${encodeURIComponent(start.user_code)}`);
    const end = Date.now() + (start.expires_in || 600) * 1000;
    while (Date.now() < end) {
        await sleep(Math.max(1, start.interval || 3) * 1000, signal);
        try {
            const r = await post('/api/app/link/poll', { code: start.code }, signal);
            if (r.status !== 'pending') return r;
        } catch (err) {
            if (signal.aborted) throw err;
            // the site is restarting, too many requests, connection lost for a moment: try again until the code expires
            if (err instanceof ApiError && err.status < 500 && err.status !== 429) throw err;
        }
    }
    return { status: 'expired' };
}
