'use strict';
// One turn of a conversation: asks the model, runs the tools it calls, until it answers without calling any.
const { DEFINITIONS, execute } = require('./tools');
const { ApiError } = require('./api');

const MAX_STEPS = 60;
const MAX_CHARS = 600_000;   // about 150,000 tokens, under the 200,000 context limit used by the desktop app
const KEEP_TOOLS = 6;

const size = (m) => (m.content || '').length + (m.tool_calls ? JSON.stringify(m.tool_calls).length : 0);

/** What the API accepts of the stored messages, without tool calls left unanswered by a stop. */
function toApi(messages) {
    const answered = new Set(messages.filter((m) => m.role === 'tool').map((m) => m.tool_call_id));
    const out = [];
    for (const m of messages) {
        if (m.error) continue;
        const o = { role: m.role, content: m.content || '' };
        if (m.role === 'tool') o.tool_call_id = m.tool_call_id;
        const calls = (m.tool_calls || []).filter((c) => answered.has(c.id));
        if (calls.length) o.tool_calls = calls;
        else if (m.role === 'assistant' && !o.content) continue;
        out.push(o);
    }
    return out;
}

/** Makes a long conversation fit: old tool results go first, then the oldest turns. */
function fit(messages, max = MAX_CHARS) {
    const out = messages.map((m) => ({ ...m }));
    let total = out.reduce((n, m) => n + size(m), 0);
    const tools = out.filter((m) => m.role === 'tool');
    for (const m of tools.slice(0, -KEEP_TOOLS)) {
        if (total <= max) break;
        total -= size(m);
        m.content = '[old result removed to save space: call the tool again if needed]';
        total += size(m);
    }
    while (total > max) {
        const next = out.findIndex((m, i) => i > 0 && m.role === 'user');
        if (next < 0) break;   // only the current turn is left
        for (const m of out.splice(0, next)) total -= size(m);
    }
    return out;
}

/**
 * @param {object} t api, conv ({messages, model}), system (text), agent (tools on; `host.tools` = another list than DEFINITIONS), effort, host (tools.js), signal,
 *   on: { text, reasoning, message(m), tool({id, name, args}) }
 */
async function turn({ api, conv, system, agent, effort, host, signal, on }) {
    const add = (m) => { conv.messages.push(m); on.message(m); };
    let tools = agent ? host.tools || DEFINITIONS : undefined;
    for (let step = 0; step < MAX_STEPS; step++) {
        const messages = [{ role: 'system', content: system }, ...fit(toApi(conv.messages))];
        let text = '';
        let r;
        try {
            r = await api.chat({ model: conv.model, messages, tools, effort }, { onText: (s) => { text += s; on.text(s); }, onReasoning: on.reasoning, signal });
        } catch (err) {
            if (tools && err instanceof ApiError && err.status === 400 && /tool/i.test(err.message)) { tools = undefined; continue; }   // model without tools
            if (text) add({ role: 'assistant', content: text, model: conv.model });   // keep what was already on screen
            throw err;
        }
        const m = { role: 'assistant', content: r.content, model: conv.model };
        if (r.toolCalls.length) m.tool_calls = r.toolCalls.map((c) => ({ id: c.id, type: 'function', function: { name: c.name, arguments: c.args } }));
        add(m);
        if (!r.toolCalls.length) return;
        for (const c of r.toolCalls) {
            let args = null;
            try { args = JSON.parse(c.args); } catch { /* told to the model by execute() */ }
            on.tool({ id: c.id, name: c.name, args });
            add({ role: 'tool', tool_call_id: c.id, name: c.name, content: await execute(c.name, args, host, signal) });
        }
    }
    throw new Error(`Stopped after ${MAX_STEPS} steps.`);
}

/** Code of an answer that should be only code: models often wrap it in a fence anyway. */
function onlyCode(answer) {
    const m = /^\s*(`{3,}|~{3,})[^\n]*\n([\s\S]*?)\n?\1\s*$/.exec(answer);
    return m ? m[2] : answer.replace(/^\n+|\s+$/g, '');
}

module.exports = { turn, fit, toApi, onlyCode };
