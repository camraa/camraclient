"use strict";
/* CAMRA Client — /goal (Goal.cs) : un objectif que l'agent poursuit seul, avec pause et reprise. /todo (Ask.cs) : la liste de tâches
   de la conversation, modifiable à la main. Textes traduits : i18n-goal.js. */

/* ------------------------------------------------------------------ price and balance, for the jobs that call the model many times */
/* price() → {low?, max, one} in tokens of the balance, or null. Returns {el, ready}: ready() = false when it cannot be started. */
function jobCost(changed) {
  const cost = h("div", { class: "guided-cost" }), warn = h("div", { class: "guided-warn" });
  let price = null, balance = null, error = "";
  const short = () => price && balance != null && balance < (price.low ?? price.one);
  const draw = () => {
    cost.replaceChildren(...(price ? [
      h("b", {}, price.low ? I18N.f("Environ {X} tokens de ton solde pour une petite tâche, {X} au plus", guidedTokens(price.low), guidedTokens(price.max)) : I18N.f("Au plus {X} tokens de ton solde, souvent bien moins", guidedTokens(price.max))),
      h("span", { class: "muted" }, "Chaque appel au modèle est facturé, même court."),
      balance != null ? h("span", { class: "muted" }, I18N.f("Il te reste {X} tokens.", fmtNum(balance))) : ""] : [h("span", { class: "muted" }, error || "Le coût estimé s'affiche ici.")]));
    warn.replaceChildren(short() ? h("p", { class: "bad" }, h("span", {}, "Ton solde ne suffit pas."), " ", h("button", { class: "btn sm", onclick: () => site("packs") }, "Acheter des tokens ↗"))
      : price && balance != null && balance < price.max ? h("p", {}, "Ton solde peut s'arrêter en cours de route.") : "");
    changed();
  };
  rpc("account.get").then(a => { const b = findBalance(a); if (b) { balance = Math.max(0, b.value); draw(); } }).catch(() => { });
  return { el: [cost, warn], ready: () => !!price && !short(), set: (p, e = "") => { price = p; error = e; draw(); } };
}

/* ------------------------------------------------------------------ /goal */
const goalOf = id => S.sessions.get(id)?.goal;
const goalWhy = g => ({ budget: I18N.f("Plafond de {X} tokens atteint", capNum(g.cap || 0)), limit: I18N.f("Limite de {X} appels atteinte", g.max), idle: "L'agent s'est arrêté plusieurs fois sans avancer", error: "Arrêté par une erreur" }[g.why] || "");

async function goalSend(method, id, body) {
  S.running.add(id); updateComposer(); renderTabs();
  try {
    const r = await rpc(method, { id, ...body });
    if (r?.tooWide) toast("Ce dossier est trop large : chaque fichier demandera ton accord.");
    return true;
  } catch (e) {
    S.running.delete(id); updateComposer(); renderTabs(); renderGoal();
    toast(e.message, "err");
    return false;
  }
}

function openGoal(text) {
  if (!guidedFolder()) return;
  const ta = $("#input"), model = ctxModel(), old = S.cur && goalOf(S.cur.id);
  const box = h("textarea", { rows: "6", maxlength: "8000", placeholder: "Le résultat attendu, et comment savoir que c'est fini. Ex. : migrer le site vers Vite, tous les tests passent." });
  box.value = text || (ta ? ta.value.trim() : "");
  const files = S.attachments.filter(a => a.text != null), images = S.attachments.filter(a => a.image).map(a => a.image);
  const free = h("input", { type: "checkbox" }), go = h("button", { class: "btn primary", disabled: true }, "Lancer");
  let max = 30, info = null;
  const cost = jobCost(() => { go.disabled = !cost?.ready(); }), cap = capField("goal", () => show());
  const tabs = [30, 60, 120].map(n => { const b = h("button", { type: "button", role: "tab" }, I18N.f("{X} appels", n)); b.onclick = () => { max = n; show(); }; return [b, n]; });
  const show = () => {
    tabs.forEach(([b, n]) => b.setAttribute("aria-selected", String(n === max)));
    if (info) cost.set({ max: cap.of(info[max] * rateOf(model)), one: info[max] / max * rateOf(model) });
  };
  go.onclick = async () => {
    const goal = box.value.trim();
    if (!goal) { box.focus(); return toast("Écris l'objectif.", "err"); }
    if (old && old.state !== "done" && !(await confirmDialog("Remplacer l'objectif ?", old.text, "Remplacer"))) return;
    go.disabled = true;
    let id;
    try { id = await ensureSession(); } catch (e) { go.disabled = false; return toast(e.message, "err"); }
    const joined = files.map(f => `\n\nFichier joint : ${f.path || f.name}\n\`\`\`\n${f.text}\n\`\`\``).join("");
    if (!(await goalSend("goal.start", id, { goal, max, cap: cap.value, files: free.checked, text: I18N.t("Objectif :") + "\n" + goal + joined, images }))) { go.disabled = false; return; }
    if (ta) { ta.value = ""; ta.dispatchEvent(new Event("input")); }
    S.attachments = []; renderAttachments();
    close();
  };
  const close = modal(h("div", { class: "dialog guided-dialog" }, h("h3", {}, "Donner un objectif"),
    h("p", {}, "L'agent travaille seul jusqu'à ce que l'objectif soit atteint, ou qu'il ait besoin de toi. Tu peux le mettre en pause et le reprendre quand tu veux."),
    guidedField("L'objectif", box), S.attachments.length ? h("p", { class: "muted" }, I18N.f("{X} fichier(s) ou photo(s) joint(s)", S.attachments.length)) : null,
    h("div", { class: "field" }, h("label", {}, "Pause automatique après"), h("div", { class: "seg", role: "tablist" }, ...tabs.map(t => t[0]))),
    cap.el,
    h("label", { class: "chk" }, free, " ", h("span", {}, "Modifier les fichiers du projet sans demander")), h("p", { class: "muted job-note" }, "Les commandes demandent toujours ton accord, sauf celles que tu as déjà autorisées."),
    ...cost.el, h("div", { class: "btns" }, h("button", { class: "btn", onclick: () => close() }, "Annuler"), go)));
  setTimeout(() => box.focus(), 20);
  cost.set(null); show();
  rpc("goal.info", { id: S.cur?.id || "", model }).then(r => { info = r; show(); }).catch(e => cost.set(null, e.message));
}

async function resumeGoal(id) {
  const g = goalOf(id);
  if (!g || S.running.has(id)) return;
  if (!S.settings.hasKey) return showWelcome();
  if (g.calls >= g.max) {
    const info = await rpc("goal.info", { id, model: ctxModel() }).catch(() => null);
    if (!(await confirmDialog("Continuer l'objectif ?", I18N.f("L'agent pourra encore faire {X} appels au modèle, soit au plus {X} tokens de ton solde.", g.max, info ? guidedTokens(info[g.max] * rateOf(ctxModel())) : "?"), "Reprendre"))) return;
  }
  else if (g.why === "budget" && !(await confirmDialog("Continuer l'objectif ?", I18N.f("L'agent pourra encore dépenser {X} tokens de ton solde.", capNum(g.cap)), "Reprendre"))) return;
  await goalSend("goal.resume", id, { text: I18N.t("Reprends l'objectif là où tu en étais.") });
}

/* above the conversation */
function renderGoal() {
  let bar = $("#goal-bar");
  if (!bar) $("#chat").prepend(bar = h("div", { id: "goal-bar", class: "job-bar hidden" }));
  const id = S.cur?.id, g = id && goalOf(id);
  bar.classList.toggle("hidden", !g);
  if (!g) return bar.replaceChildren();
  const running = S.running.has(id), state = running && g.state === "active" ? "active" : g.state === "active" ? "paused" : g.state;
  const btn = (label, cls, fn, title) => h("button", { class: "btn sm " + cls, title, onclick: fn }, label);
  const clear = async ask => {
    if (ask && !(await confirmDialog("Abandonner l'objectif ?", "La conversation et les fichiers restent tels quels.", "Abandonner"))) return;
    try { await rpc("goal.clear", { id }); } catch (e) { toast(e.message, "err"); }
  };
  bar.replaceChildren(h("span", { class: "step " + (state === "done" ? "ok" : state === "active" ? "on" : "wait") }, { active: "En cours", paused: "En pause", blocked: "A besoin de toi", done: "✓ Atteint" }[state]),
    h("b", { class: "raw what", title: g.text }, g.text.split("\n")[0]),
    state === "paused" && g.why ? h("span", { class: "muted" }, goalWhy(g)) : state === "blocked" ? h("span", { class: "muted" }, "Réponds-lui et il reprend.") : "",
    h("span", { class: "spacer" }), g.calls ? h("span", { class: "muted" }, g.calls === 1 ? I18N.f("1 appel au modèle sur {X}", g.max) : I18N.f("{X} appels au modèle sur {X}", g.calls, g.max)) : "",
    g.spent ? h("span", { class: "muted" }, capSpent(g)) : "",
    ...(state === "done" ? [btn("Fermer", "", () => clear(false))]
      : running ? [btn("Pause", "", () => rpc("chat.stop", { id }))]
        : [state === "paused" ? btn("Reprendre", "primary", () => resumeGoal(id)) : "", btn("Abandonner", "", () => clear(true))]));
}
on("goal.state", d => { const s = S.sessions.get(d.sessionId); if (s) s.goal = d.goal; if (S.cur?.id === d.sessionId) renderGoal(); });
on("session.updated", s => { if (S.cur?.id === s.id) renderGoal(); });
for (const ev of ["turn.start", "turn.end"]) on(ev, d => { if (S.cur?.id === d.sessionId) renderGoal(); });
const _renderTimelineGoal = renderTimeline;
renderTimeline = function () { _renderTimelineGoal(); renderGoal(); };

/* what the agent said about it */
const _appendMessageGoal = appendMessage;
appendMessage = function (m, index, animate = true) {
  if (!(m && m.role === "tool" && m.goal)) return _appendMessageGoal(m, index, animate);
  const g = m.goal;
  const el = h("div", { class: "msg assistant" }, g.state === "continue" ? h("div", { class: "notice" }, "L'objectif n'est pas encore atteint : l'agent continue")
    : h("section", { class: "job-end " + g.state }, h("div", { class: "h" }, g.state === "done" ? "✓ Objectif atteint" : "L'agent a besoin de toi pour continuer"), h("div", { class: "body md", html: MD.render(g.note || "") })));
  if (!animate) el.style.animation = "none";
  const live = $("#live");
  live ? $("#timeline").insertBefore(el, live) : $("#timeline").append(el);
};

/* ------------------------------------------------------------------ /todo */
const TODO_MAX = 20;
const todoItems = () => (S.cur && lastTasks(S.cur.messages || [])?.items || []).map(t => ({ ...t }));

async function saveTodo(tasks) {
  const id = await ensureSession();
  const r = await rpc("todo.save", { id, tasks });
  if (S.cur?.id !== id || !r) return;
  S.cur.messages.splice(r.index, S.cur.messages.length, ...r.messages);
  tasksOpen = true;
  renderTasks();
}
/* "/todo relire le README" adds it at once */
async function addTodo(title) {
  if (S.cur && S.running.has(S.cur.id)) return toast("Attends la fin de la réponse pour modifier la liste.", "err");
  const items = todoItems();
  if (items.length >= TODO_MAX) return toast(I18N.f("{X} tâches au plus.", TODO_MAX), "err");
  try { await saveTodo([...items, { title: title.slice(0, 200), status: "pending" }]); } catch (e) { toast(e.message, "err"); }
}
function openTodo() {
  if (S.cur && S.running.has(S.cur.id)) return toast("Attends la fin de la réponse pour modifier la liste.", "err");
  let items = todoItems();
  const list = h("div", { class: "todo-list" }), input = h("input", { type: "text", maxlength: "200", placeholder: "Nouvelle tâche, puis Entrée" }), next = { pending: "in_progress", in_progress: "done", done: "pending" };
  const icon = (label, title, off, fn) => { const b = h("button", { class: "icon-btn sm", title }, label); b.disabled = off; b.onclick = fn; return b; };
  const move = (i, to) => { items.splice(to, 0, items.splice(i, 1)[0]); draw(); };
  const draw = () => list.replaceChildren(...(items.length ? items.map((t, i) => {
    const text = h("input", { type: "text", maxlength: "200", "aria-label": I18N.t("Tâche") });
    text.value = t.title;
    text.oninput = () => { t.title = text.value; };
    const mark = h("button", { class: "todo-mark " + t.status, title: TASK_STATE[t.status] }, TASK_MARK[t.status]);
    mark.onclick = () => { t.status = next[t.status]; draw(); };
    return h("div", { class: "todo-row" }, mark, text, icon("↑", "Monter", !i, () => move(i, i - 1)), icon("↓", "Descendre", i === items.length - 1, () => move(i, i + 1)), icon("✕", "Retirer", false, () => { items.splice(i, 1); draw(); }));
  }) : [h("p", { class: "muted" }, "Aucune tâche pour l'instant.")]));
  const add = () => {
    const title = input.value.trim();
    if (!title) return;
    if (items.length >= TODO_MAX) return toast(I18N.f("{X} tâches au plus.", TODO_MAX), "err");
    items.push({ title, status: "pending" }); input.value = ""; draw();
    list.scrollTop = list.scrollHeight;
  };
  input.addEventListener("keydown", e => { if (e.key === "Enter" && !e.isComposing) { e.preventDefault(); add(); } });
  const save = h("button", { class: "btn primary" }, "Enregistrer");
  save.onclick = async () => {
    add();
    save.disabled = true;
    try { await saveTodo(items.filter(t => t.title.trim())); close(); } catch (e) { toast(e.message, "err"); save.disabled = false; }
  };
  const close = modal(h("div", { class: "dialog todo-dialog" }, h("h3", {}, "Liste de tâches"), h("p", {}, "Elle reste avec cette conversation. L'agent la suit et la met à jour."), list,
    h("div", { class: "todo-add" }, input, h("button", { class: "btn", onclick: () => { add(); input.focus(); } }, "Ajouter")),
    h("div", { class: "btns" }, h("button", { class: "btn", onclick: () => close() }, "Annuler"), save)));
  draw();
  setTimeout(() => input.focus(), 20);
}

COMMANDS.push(
  { n: "/goal", d: "Donner un objectif : l'agent travaille seul jusqu'au bout" },
  { n: "/todo", d: "Liste de tâches de la conversation" });
const _runCommandGoal = runCommand;
runCommand = async function (cmd, arg) { return cmd === "/goal" ? openGoal(arg) : cmd === "/todo" ? (arg ? addTodo(arg.replace(/\s+/g, " ")) : openTodo()) : _runCommandGoal(cmd, arg); };

/* browser preview (outside the app) */
const _mockCallGoal = Mock.call;
Mock.call = async function (m, p) {
  const s = this.sessions[p?.id];
  if (m === "goal.info") return { 30: 4100000, 60: 8900000, 120: 20500000 };
  if (m === "goal.clear") { s.goal = null; dispatch({ event: "session.updated", data: s }); return true; }
  if (m === "todo.save") {
    const messages = [{ role: "assistant", content: "", byUser: true, tool_calls: [{ id: "todo_" + Date.now(), type: "function", function: { name: "update_tasks", arguments: JSON.stringify({ tasks: p.tasks }) } }] }, { role: "tool", name: "update_tasks", byUser: true, content: "" }];
    return { index: s.messages.length, messages };
  }
  if (m !== "goal.start" && m !== "goal.resume") return _mockCallGoal.call(this, m, p);
  const push = message => { s.messages.push(message); dispatch({ event: "msg.append", data: { sessionId: s.id, index: s.messages.length - 1, message } }); };
  const tool = (id, name, args, content, more) => { push({ role: "assistant", content: "", model: s.model, tool_calls: [{ id, type: "function", function: { name, arguments: JSON.stringify(args) } }] }); push({ role: "tool", tool_call_id: id, name, content, ...more }); };
  const state = g => dispatch({ event: "goal.state", data: { sessionId: s.id, goal: s.goal = { ...s.goal, ...g } } });
  if (m === "goal.start") { s.goal = { text: p.goal, why: "", note: "", calls: 0, max: p.max, cap: p.cap, spent: 0 }; s.title = p.goal.slice(0, 40); }
  push({ role: "user", content: p.text });
  state({ state: "active", why: "", calls: s.goal.calls + 6, spent: p.cap ? p.cap * 0.94 : 920000 });
  dispatch({ event: "turn.start", data: { sessionId: s.id } });
  if (m === "goal.start") {
    tool("o1", "read_file", { path: "src/panier.ts" }, "…");
    tool("o2", "edit_file", { path: "src/panier.ts", old_string: "a", new_string: "b" }, "Modifié : src/panier.ts");
    state({ state: "paused", why: p.cap ? "budget" : "" });
  } else {
    const note = "Le panier est migré et ses 14 tests passent.\n\n- `src/panier.ts` : calcul de la remise\n- `src/panier.test.ts` : 3 cas ajoutés";
    tool("o3", "update_goal", { status: "done", note }, "Objectif annoncé comme atteint.", { goal: { state: "done", note } });
    state({ state: "done", note });
  }
  dispatch({ event: "turn.end", data: { sessionId: s.id } });
  return {};
};
