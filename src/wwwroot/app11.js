"use strict";
/* CAMRA Client — v0.16 : questions à choix (ask_user) et liste de tâches (update_tasks), voir Ask.cs.
   - Une question reste affichée dans sa conversation jusqu'à la réponse, même après un changement d'onglet
     (idem pour les demandes d'autorisation). Elle peut aussi être répondue sur camra.fr/app/ : la carte disparaît alors ici.
   - La liste affichée au-dessus du champ de saisie est toujours celle du dernier appel à update_tasks. */

/* ------------------------------------------------------------------ what each conversation waits for */
const Pending = new Map();   // session id -> { ev, d }
const isAnswerTo = d => { const p = Pending.get(d.sessionId); return p && p.ev !== "tool.approval" && d.message && d.message.role === "tool" && d.message.tool_call_id === p.d.callId; };
function clearPending(sid) { Pending.delete(sid); S.waiting.delete(sid); renderSidebar(); updateStatus(); }

on("tool.approval", d => Pending.set(d.sessionId, { ev: "tool.approval", d }));
on("tool.running", d => { if (Pending.get(d.sessionId)?.d.callId === d.callId) Pending.delete(d.sessionId); });
on("tool.question", d => {
  Pending.set(d.sessionId, { ev: "tool.question", d });
  S.waiting.add(d.sessionId);
  const s = S.sessions.get(d.sessionId);
  notifyEvent("permission", "CAMRA — une question pour toi", `${s ? s.title + " : " : ""}${d.questions[0].question}`);
  renderSidebar(); updateStatus();
  if (S.cur && S.cur.id === d.sessionId) addCard(questionCard(d));
  else toast("Une conversation attend ta réponse.");
});
on("msg.append", d => {
  if (isAnswerTo(d)) { clearPending(d.sessionId); $$(".question").forEach(x => x.remove()); }
  if (S.cur && d.sessionId === S.cur.id) renderTasks();
});
on("turn.start", d => { if (S.cur && d.sessionId === S.cur.id) renderTasks(); });
on("turn.end", d => {
  Pending.delete(d.sessionId);
  if (S.cur && d.sessionId === S.cur.id) { $$(".question").forEach(x => x.remove()); renderTasks(); }
});

function addCard(card) {
  const live = $("#live");
  live ? $("#timeline").insertBefore(card, live) : $("#timeline").append(card);
  scrollBottom(true);
  if (card.offsetHeight > $("#timeline-wrap").clientHeight) card.scrollIntoView({ block: "start" }); // several questions: read from the first one
}

/* ------------------------------------------------------------------ questions */
function questionCard(d) {
  const picked = d.questions.map(() => new Set());
  const send = h("button", { class: "btn primary" }, "Envoyer");
  const own = [];
  const ready = () => d.questions.every((q, i) => picked[i].size || own[i].value.trim());
  const refresh = () => { send.disabled = !ready(); };
  const answer = async answers => {
    for (const b of card.querySelectorAll("button,input")) b.disabled = true;
    try { await rpc("tool.answer", { id: d.sessionId, callId: d.callId, answers }); }
    catch (e) { for (const b of card.querySelectorAll("button,input")) b.disabled = false; toast(e.message, "err"); }
  };
  const submitAll = () => { if (ready()) answer(d.questions.map((q, i) => ({ choices: [...picked[i]], text: own[i].value.trim() }))); };
  const blocks = d.questions.map((q, i) => {
    const opts = q.options.map((o, n) => {
      const b = h("button", { class: "q-opt", type: "button", role: q.multiple ? "checkbox" : "radio", "aria-checked": "false" },
        h("i", { class: "q-mark" + (q.multiple ? " sq" : "") }), h("span", { class: "raw" }, h("b", {}, o.label), o.description ? h("small", {}, o.description) : null));
      b.onclick = () => {
        const on = picked[i].has(n);
        if (!q.multiple) { picked[i].clear(); own[i].value = ""; }
        on ? picked[i].delete(n) : picked[i].add(n);
        paint();
      };
      return b;
    });
    const paint = () => { opts.forEach((b, n) => b.setAttribute("aria-checked", String(picked[i].has(n)))); refresh(); };
    own[i] = h("input", { type: "text", maxlength: "2000", placeholder: q.options.length ? "Autre réponse…" : "Ta réponse…" });
    own[i].addEventListener("input", () => { if (!q.multiple && own[i].value.trim()) picked[i].clear(); paint(); });
    own[i].addEventListener("keydown", e => { if (e.key === "Enter" && !e.isComposing) { e.preventDefault(); submitAll(); } });
    return h("div", { class: "q-block", role: q.multiple ? "group" : "radiogroup", "aria-label": q.question },
      h("div", { class: "q-title raw" }, q.question), q.multiple ? h("div", { class: "q-hint" }, "Plusieurs choix possibles") : null, ...opts, own[i]);
  });
  send.onclick = submitAll;
  const card = h("div", { class: "question" }, h("div", { class: "h" }, d.questions.length > 1 ? "L'agent a des questions" : "L'agent a une question"), ...blocks,
    h("div", { class: "btns" }, send, h("button", { class: "btn", title: "L'agent choisira lui-même", onclick: () => answer(null) }, "Passer")));
  refresh();
  return card;
}

/* the questions already answered, in the conversation */
function askedCard(asked) {
  return h("div", { class: "asked" }, ...asked.map(x => h("div", {}, h("span", { class: "raw q" }, x.q), x.a ? h("b", { class: "raw" }, x.a) : h("b", { class: "muted" }, "Sans réponse"))));
}

const _appendMessage11 = appendMessage;
appendMessage = function (m, index, animate = true) {
  if (m && m.role === "tool" && Array.isArray(m.asked)) {
    const el = h("div", { class: "msg assistant" }, askedCard(m.asked));
    if (!animate) el.style.animation = "none";
    const live = $("#live");
    live ? $("#timeline").insertBefore(el, live) : $("#timeline").append(el);
    return;
  }
  _appendMessage11(m, index, animate);
};

/* ------------------------------------------------------------------ list of tasks */
const TASK_MARK = { done: "✓", in_progress: "●", pending: "○" };
const TASK_STATE = { done: "Terminée", in_progress: "En cours", pending: "À faire" };
let tasksOpen = null;          // chosen by the user; null = open until everything is done
const tasksHidden = new Set(); // ids of the calls whose list was closed

/* The last list, and whether the user wrote something after it. */
function lastTasks(messages) {
  let later = false;
  for (let i = messages.length - 1; i >= 0; i--) {
    const m = messages[i];
    if (!m) continue;
    if (m.role === "user" && !m.shell) later = true;
    for (const c of [...(m.tool_calls || [])].reverse()) {
      if (c.function?.name !== "update_tasks") continue;
      try {
        let list = JSON.parse(c.function.arguments || "{}").tasks;
        if (typeof list === "string") list = JSON.parse(list);
        const items = list.map(t => typeof t === "string" ? { title: t } : t).filter(t => t && t.title).slice(0, 20)
          .map(t => ({ title: String(t.title), status: t.status === "completed" ? "done" : TASK_MARK[t.status] ? t.status : "pending" }));
        return { id: c.id, items, later };
      } catch { }
    }
  }
  return null;
}
function renderTasks() {
  const box = $("#tasklist");
  if (!box) return;
  const t = S.cur && lastTasks(S.cur.messages || []);
  const done = t ? t.items.filter(x => x.status === "done").length : 0;
  const all = !!t && done === t.items.length;
  const show = t && t.items.length && !tasksHidden.has(t.id) && !(all && t.later);
  box.classList.toggle("hidden", !show);
  if (!show) { box.replaceChildren(); return; }
  const running = S.running.has(S.cur.id);
  const now = t.items.find(x => x.status === "in_progress");
  const open = tasksOpen ?? !all;
  box.replaceChildren(
    h("div", { class: "tk-head" },
      h("button", { class: "tk-toggle", "aria-expanded": String(open), onclick: () => { tasksOpen = !open; renderTasks(); } },
        h("span", { class: "tk-chev" }, open ? "▾" : "▸"), h("b", {}, "Tâches"), h("span", { class: "tk-n" }, `${done}/${t.items.length}`),
        !open && now ? h("span", { class: "tk-now raw" }, now.title) : null),
      h("div", { class: "tk-bar" }, h("i", { style: `width:${Math.round(done / t.items.length * 100)}%` })),
      running ? null : h("button", { class: "icon-btn sm", title: "Modifier la liste", onclick: () => openTodo() }, "✎"),
      running ? null : h("button", { class: "icon-btn sm", title: "Masquer la liste", html: ICON_X, onclick: () => { tasksHidden.add(t.id); renderTasks(); } })),
    open ? h("ul", {}, ...t.items.map(x => h("li", { class: x.status + (running ? " live" : "") }, h("i", { title: TASK_STATE[x.status] }, TASK_MARK[x.status]), h("span", { class: "raw" }, x.title)))) : "");
}

const _renderTimeline11 = renderTimeline;
renderTimeline = function () {
  _renderTimeline11();
  tasksOpen = null;
  renderTasks();
  const p = S.cur && Pending.get(S.cur.id);
  if (p) addCard(p.ev === "tool.question" ? questionCard(p.d) : p.ev === "tool.plan" ? planCard(p.d) : approvalCard(p.d));
};
