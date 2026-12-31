"use strict";
/* CAMRA Client — agent plus autonome : plan à valider (Plan.cs), agents en parallèle (ParallelAgents.cs),
   commit et pull request (GitPublish.cs), tâches créées par l'agent (Schedule.cs).
   Textes traduits : i18n-autonomy.js. La petite fenêtre du raccourci global est à part : quick.html. */

/* ------------------------------------------------------------------ plan to approve */
/* The plan stays in the conversation, where the agent submitted it. */
function planBlock(tc) {
  let plan = "";
  try { plan = String(JSON.parse(tc.function.arguments || "{}").plan || ""); } catch { }
  return h("section", { class: "plan-box" }, h("div", { class: "h" }, "Plan proposé"), h("div", { class: "body md", html: MD.render(plan) }));
}
/* Under it: the decision to take (while the agent waits)… */
function planCard(d) {
  const text = h("textarea", { class: "plan-edit", spellcheck: "false" });
  text.value = d.plan;
  const note = h("input", { type: "text", maxlength: "4000", placeholder: "Changements à demander…" });
  const ask = h("button", { class: "btn" }, "Demander");
  const answer = async a => {
    for (const b of card.querySelectorAll("button,input,textarea")) b.disabled = true;
    try { await rpc("tool.plan", { id: d.sessionId, callId: d.callId, answer: a }); }
    catch (e) { for (const b of card.querySelectorAll("button,input,textarea")) b.disabled = false; toast(e.message, "err"); }
  };
  const approve = decision => {
    if (!text.value.trim()) return toast("Le plan est vide.", "err");
    answer({ decision, plan: text.value.trim() === d.plan.trim() ? d.plan : text.value.trim() });
  };
  const revise = () => note.value.trim() ? answer({ decision: "revise", note: note.value.trim() }) : note.focus();
  ask.onclick = revise;
  note.addEventListener("keydown", e => { if (e.key === "Enter" && !e.isComposing) { e.preventDefault(); revise(); } });
  const edit = h("button", { class: "btn", "aria-expanded": "false" }, "Corriger le plan");
  edit.onclick = () => {
    const open = card.classList.toggle("editing");
    edit.setAttribute("aria-expanded", String(open));
    if (open) { text.style.height = Math.min(text.scrollHeight + 4, 420) + "px"; text.focus(); }
    scrollBottom(true);
  };
  const card = h("div", { class: "question plan-ask" }, h("div", { class: "h" }, "L'agent attend ton accord avant de commencer"), text,
    h("div", { class: "btns" },
      h("button", { class: "btn primary", onclick: () => approve("approve") }, "Valider et lancer"),
      h("button", { class: "btn", title: "Les commandes demanderont toujours ton accord.", onclick: () => approve("approve_edits") }, "Valider, fichiers sans demander"),
      edit),
    h("div", { class: "plan-note" }, note, ask));
  return card;
}
/* …or the decision taken. */
function planDecision(p) {
  const ok = p.decision === "approve";
  return h("div", { class: "asked" }, h("div", {}, h("b", {}, ok ? (p.edited ? "✓ Plan validé avec tes corrections" : "✓ Plan validé") : "Changements demandés"),
    p.note ? h("span", { class: "raw q" }, p.note) : null,
    ok && p.edited ? h("details", {}, h("summary", { class: "muted" }, "Voir la version validée"), h("div", { class: "body md", html: MD.render(p.text) })) : null));
}
on("tool.plan", d => {
  Pending.set(d.sessionId, { ev: "tool.plan", d });
  S.waiting.add(d.sessionId);
  const s = S.sessions.get(d.sessionId);
  notifyEvent("permission", "CAMRA — un plan à valider", s ? s.title : "");
  renderSidebar(); updateStatus();
  if (S.cur && S.cur.id === d.sessionId) addCard(planCard(d));
  else toast("Une conversation attend ta réponse.");
});
const _appendMessagePlan = appendMessage;
appendMessage = function (m, index, animate = true) {
  if (!(m && m.role === "tool" && m.plan && m.plan.decision)) return _appendMessagePlan(m, index, animate);
  const el = h("div", { class: "msg assistant" }, planDecision(m.plan));
  if (!animate) el.style.animation = "none";
  const live = $("#live");
  live ? $("#timeline").insertBefore(el, live) : $("#timeline").append(el);
};

/* ------------------------------------------------------------------ scheduled tasks */
const DAY_KEYS = ["sunday", "monday", "tuesday", "wednesday", "thursday", "friday", "saturday"];
const dayName = (d, style = "long") => new Date(2023, 0, 1 + d).toLocaleDateString(I18N.locale, { weekday: style });   // 1/1/2023 is a Sunday
/* The schedule in words, already in the interface language. */
function taskWhen(t) {
  if (t.kind === "interval") return I18N.f("Toutes les {X} h", t.everyHours);
  if (t.kind === "once") return I18N.f("Le {X} à {X}", t.date ? new Date(t.date + "T00:00").toLocaleDateString(I18N.locale, { day: "numeric", month: "long", year: "numeric" }) : "—", t.time);
  if (t.kind === "weekly") return I18N.f("Chaque {X} à {X}", [...(t.days || [])].sort((a, b) => (a || 7) - (b || 7)).map(d => dayName(d)).join(", ") || "—", t.time);
  return I18N.f(t.kind === "weekdays" ? "Du lundi au vendredi à {X}" : "Tous les jours à {X}", t.time);
}
/* The same, from the arguments of schedule_task. */
const toolTask = a => ({ kind: a.kind, time: a.time || "", date: a.date || "", everyHours: a.every_hours, days: (Array.isArray(a.days) ? a.days : []).map(d => DAY_KEYS.indexOf(String(d).toLowerCase())).filter(d => d >= 0) });
const toolTaskText = a => `${a.name || ""}\n${taskWhen(toolTask(a))}\n\n${a.prompt || ""}`;

function dayPicker(days, change) {
  return h("div", { class: "day-pick", role: "group" }, ...[1, 2, 3, 4, 5, 6, 0].map(d => {
    const b = h("button", { type: "button", class: "raw", "aria-pressed": String(days.includes(d)), title: dayName(d) }, dayName(d, "short").replace(".", ""));
    b.onclick = () => { days = days.includes(d) ? days.filter(x => x !== d) : [...days, d]; b.setAttribute("aria-pressed", String(days.includes(d))); change(days); };
    return b;
  }));
}
/* The runs of a task: each one is a conversation. */
function taskRuns(t, e) {
  const r = e.currentTarget.getBoundingClientRect();
  const runs = [...S.sessions.values()].filter(s => s.taskId === t.id).sort((a, b) => b.createdAt - a.createdAt).slice(0, 15);
  showMenu(r.left, r.bottom + 4, [{ header: "Exécutions" }, ...runs.map(s => ({
    label: new Date(s.createdAt).toLocaleString(I18N.locale, { weekday: "short", day: "numeric", month: "short", hour: "2-digit", minute: "2-digit" }) + (S.waiting.has(s.id) ? " · " + I18N.t("attend ta réponse") : S.running.has(s.id) ? " · " + I18N.t("en cours") : s.unread ? " ●" : ""),
    run: () => { closeSettings(true); activate(s.id); } }))]);
}
/* The two settings that let tasks run all day, in one click. */
function backgroundCard() {
  const b = h("button", { class: "btn sm primary" }, "Activer");
  b.onclick = async () => {
    b.disabled = true;
    try { await saveSettings({ closeToTray: true }); S.settings.autoStart = await rpc("install.autostart", { on: true }); toast("CAMRA reste prêt en arrière-plan ✓", "ok"); renderSettings(); }
    catch (e) { toast(e.message, "err"); b.disabled = false; }
  };
  return h("div", { class: "card bg-card" }, h("span", {}, "Les tâches ne tournent que si CAMRA est ouvert et le PC allumé. Active le lancement avec Windows et la fermeture dans la zone de notification pour ne rien manquer."), b);
}

/* ------------------------------------------------------------------ parallel agents */
function openParallel(prefill) {
  const ms = allModels(), cur = ctxModel();
  const other = ms.find(m => m.id !== cur)?.id || cur;
  let folder = curCwd(), split = false;
  const agents = [{ model: cur, text: "" }, { model: other, text: "" }];
  const task = h("textarea", { placeholder: "La tâche à confier à chaque agent (ex. : ajoute un mode sombre à la page d'accueil)" });
  task.value = prefill || "";
  const folderEl = h("div", { class: "muted raw", style: "font:12px var(--mono);overflow-wrap:anywhere" }, folder || I18N.t("Aucun dossier choisi"));
  const rows = h("div", { class: "par-list" }), info = h("p", { class: "par-info" }), taskField = h("div", { class: "field" }, h("label", {}, "Tâche"), task);
  const tabs = [["Une tâche par agent", true], ["La même tâche pour tous", false]].map(([label, v]) => {
    const b = h("button", { type: "button", role: "tab" }, label);
    b.onclick = () => { if (split === v) return; if (v && !agents[0].text) agents[0].text = task.value; split = v; render(); };
    return [b, v];
  });
  const render = () => {
    tabs.forEach(([b, v]) => b.setAttribute("aria-selected", String(split === v)));
    info.textContent = split ? "Chaque agent fait sa tâche dans sa propre copie du projet. Tu fusionnes ensuite chaque résultat, un par un."
      : "Chaque agent fait la même tâche dans sa propre copie du projet. Tu compares, tu gardes la meilleure version, et les autres copies sont supprimées.";
    taskField.classList.toggle("hidden", split);
    rows.replaceChildren(...agents.map((a, i) => {
      const text = h("textarea", { placeholder: "La tâche de cet agent", rows: "2" });
      text.value = a.text;
      text.oninput = () => a.text = text.value;
      return h("div", { class: "par-agent" }, h("div", { class: "par-row" }, h("span", { class: "n" }, `Agent ${i + 1}`),
        sel(a.model, ms.map(m => [m.id, `${m.name} ×${m.rate ?? "?"}`]), v => { a.model = v; }),
        agents.length > 2 ? h("button", { class: "btn sm", onclick: () => { agents.splice(i, 1); render(); } }, "Retirer") : null), split ? text : null);
    }), agents.length < 4 ? h("button", { class: "btn sm", onclick: () => { agents.push({ model: cur, text: "" }); render(); } }, "+ Ajouter un agent") : "");
  };
  render();
  const go = h("button", { class: "btn primary" }, "Lancer les agents");
  const close = modal(h("div", { class: "dialog", style: "width:min(680px,94vw);max-height:90vh;overflow:auto" },
    h("h3", {}, "Agents en parallèle"), h("div", { class: "seg", role: "tablist" }, ...tabs.map(t => t[0])), info,
    h("div", { class: "field" }, h("label", {}, "Projet (dépôt git)"), h("div", { style: "display:flex;gap:8px;align-items:center" }, folderEl,
      h("button", { class: "btn sm", onclick: async () => { const p = await rpc("dialog.folder", { initial: folder || S.home }); if (p) { folder = p; folderEl.textContent = p; } } }, "Changer"))),
    taskField, h("div", { class: "field" }, h("label", {}, "Agents"), rows),
    h("div", { class: "btns" }, h("button", { class: "btn", onclick: () => close() }, "Annuler"), go)));
  go.onclick = async () => {
    if (!folder) return toast("Choisis le dossier du projet.", "err");
    if (split ? agents.some(a => !a.text.trim()) : !task.value.trim()) return toast(split ? "Écris la tâche de chaque agent." : "Écris la tâche.", "err");
    if (!S.settings.hasKey) return showWelcome();
    const st = await rpc("git.status", { cwd: folder }).catch(() => null);
    if (st?.repo && st.files.length && !(await confirmDialog("Des modifications ne sont pas committées", "Les agents partent du dernier commit : ils ne verront pas tes modifications en cours.", "Lancer quand même"))) return;
    go.disabled = true; go.textContent = "Création des copies…";
    try {
      const created = await rpc("parallel.start", split ? { cwd: folder, agents: agents.map(a => ({ model: a.model, text: a.text.trim() })) } : { cwd: folder, text: task.value.trim(), models: agents.map(a => a.model) });
      close();
      for (const sum of created) { S.sessions.set(sum.id, sum); if (!S.tabs.includes(sum.id)) S.tabs.push(sum.id); S.running.add(sum.id); }
      await activate(created[0].id);
      toast(`${created.length} agents lancés en parallèle`, "ok");
    } catch (e) {
      toast(e.message, "err");
      go.disabled = false; go.textContent = "Lancer les agents";
      if (/pas un dépôt git|aucun commit/i.test(e.message) && await confirmDialog("Initialiser git ?", "Créer un dépôt git dans ce dossier avec un premier commit de l'état actuel ?", "Initialiser")) {
        try { toast(await rpc("git.init", { cwd: folder }), "ok"); } catch (e2) { toast(e2.message, "err"); }
      }
    }
  };
  setTimeout(() => task.focus(), 20);
}

/* The other versions of the same task, removed once one is kept. Agents with their own task are never touched. */
const rivals = s => s.parallelSplit ? [] : [...S.sessions.values()].filter(x => x.id !== s.id && x.worktree && x.worktreeRoot === s.worktreeRoot && (x.parallelId || "") === (s.parallelId || "") && !x.archived);
async function keepWorktree(s) {
  const others = rivals(s);
  if (!(await confirmDialog(s.parallelSplit ? "Fusionner ce travail ?" : "Garder cette version ?",
    I18N.f("Les modifications de « {X} » (branche {X}) seront committées puis fusionnées dans {X}.", s.title, s.worktreeBranch, s.worktreeRoot) + (others.length ? " " + I18N.f("Les autres copies ({X}) seront supprimées.", others.length) : ""), "Fusionner"))) return;
  let left;
  try { left = await rpc("worktree.keep", { id: s.id }); }
  catch (e) {
    if (!/^Conflit pendant la fusion/.test(e.message)) return toast(e.message, "err");
    const branch = (await rpc("git.status", { cwd: s.worktreeRoot }).catch(() => null))?.branch;
    if (!branch || !(await confirmDialog("Conflit avec le projet", "Le projet a changé aux mêmes endroits. Rien n'a été modifié. L'agent peut régler le conflit dans sa copie, puis tu réessaies.", "Demander à l'agent"))) return;
    return rpc("chat.send", { id: s.id, text: I18N.f("Ton travail est en conflit avec la branche « {X} » du projet. Committe ce que tu as fait, lance « git merge {X} » dans ta copie, règle les conflits en gardant les deux intentions, vérifie que tout marche, puis committe la fusion.", branch, branch) }).catch(e2 => toast(e2.message, "err"));
  }
  try {
    for (const o of others) await rpc("worktree.discard", { id: o.id }).catch(() => {});
    await rpc("worktree.discard", { id: s.id, deleteBranch: true }); // already merged
  } catch (e) { toast(e.message, "err"); }
  for (const o of others) if (S.tabs.includes(o.id)) closeTab(o.id);
  closeTab(s.id);
  toast("Travail fusionné dans ton projet ✓", "ok");
  if (left) toast(left);
}
async function agentDiff(id) {
  try {
    const d = await rpc("parallel.diff", { id });
    modal(h("div", { class: "dialog", style: "width:min(900px,95vw)" }, h("h3", {}, "Tout ce que cet agent a changé"), h("div", { style: "max-height:70vh;overflow:auto" }, renderUnified(d || ""))));
  } catch (e) { toast(e.message, "err"); }
}

/* The team, above the conversation: who works, who waits, what each one changed. */
let agentsAsk = 0, agentsTimer = 0;
async function renderAgents() {
  const n = ++agentsAsk;
  let bar = $("#agents-bar");
  if (!bar) $("#chat").prepend(bar = h("div", { id: "agents-bar", class: "hidden" }));
  const cur = S.cur && S.sessions.get(S.cur.id);
  if (!cur?.parallelId || !cur.worktree) { bar.classList.add("hidden"); bar.replaceChildren(); return; }
  let list;
  try { list = await rpc("parallel.status", { group: cur.parallelId }) || []; } catch { return; }
  if (n !== agentsAsk || S.cur?.id !== cur.id) return;
  bar.classList.toggle("hidden", list.length < 2);
  bar.replaceChildren(...list.map(a => {
    const state = S.waiting.has(a.id) ? "wait" : a.running ? "run" : a.failed ? "fail" : "done";
    return h("div", { class: "agent-chip " + state + (a.id === cur.id ? " on" : "") },
      h("button", { class: "who", "aria-current": a.id === cur.id ? "true" : null, onclick: () => a.id !== cur.id && activate(a.id) }, h("i"), h("span", { class: "raw t", title: a.title }, a.title),
        h("small", {}, { wait: "Attend ta réponse", run: "Au travail", fail: "Erreur", done: "Terminé" }[state])),
      a.files ? h("button", { class: "stat", title: "Voir tout ce qu'il a changé", onclick: () => agentDiff(a.id) }, h("span", { class: "raw" }, h("b", { class: "add" }, "+" + a.added), " ", h("b", { class: "del" }, "−" + a.removed))) : null);
  }));
}
const agentsSoon = () => { clearTimeout(agentsTimer); agentsTimer = setTimeout(renderAgents, 400); };
const _renderTimelineAgents = renderTimeline;
renderTimeline = function () { _renderTimelineAgents(); renderAgents(); };
for (const ev of ["turn.start", "turn.end", "msg.append", "tool.approval", "tool.question", "tool.running"]) on(ev, d => { if (S.cur?.worktree && S.sessions.get(d.sessionId)?.parallelId) agentsSoon(); });

/* ------------------------------------------------------------------ commit, push, pull request */
const GIT_STEP = { branch: "Création de la branche…", commit: "Commit…", push: "Envoi…", pr: "Création de la pull request…" };
let gitStep = null; // what shows the current step
on("git.step", d => { if (gitStep) gitStep.textContent = GIT_STEP[d.step] || ""; });

/* The bottom of the Git panel. */
function gitActions(cwd, st, info) {
  const n = (st.files || []).length;
  const msg = h("textarea", { class: "git-msg", placeholder: "Message de commit (vide = écrit par CAMRA)" });
  const busy = (b, label, run) => async () => {
    const all = box.querySelectorAll("button");
    all.forEach(x => x.disabled = true); b.textContent = label; gitStep = b;
    try { if (await run()) return renderGit(); } catch (e) { toast(e.message, "err"); }
    gitStep = null;
    all.forEach(x => x.disabled = false); b.textContent = b.dataset.label;
  };
  const btn = (label, cls, wait, run) => { const b = h("button", { class: "btn sm " + cls, "data-label": label }, label); b.onclick = busy(b, wait, run); return b; };
  const write = async () => { if (!msg.value.trim()) msg.value = await rpc("git.message", { cwd, model: ctxModel() }) || ""; return msg.value.trim(); };
  const include = secretsBox(info?.secrets);
  const push = async () => {
    if (info?.branch && info.branch === info.base && !(await confirmDialog("Envoyer directement ?", I18N.f("Les commits partent sur « {X} », la branche principale, sans pull request.", info.branch), "Envoyer"))) return false;
    if (n && !(await write())) return false;
    await rpc("git.publish", { cwd, message: msg.value, push: true, secrets: include.on() });
    toast("Envoyé ✓", "ok");
    return true;
  };
  const box = h("div", { class: "git-commit" }, n ? msg : null, n ? include.el : null,
    n ? h("div", { class: "git-btns" },
      btn("✨ Générer", "", "Rédaction…", async () => { msg.value = ""; await write(); }),
      h("button", { class: "btn sm", onclick: async () => { const d = await rpc("git.diff", { cwd }); modal(h("div", { class: "dialog", style: "width:min(900px,95vw)" }, h("h3", {}, "Diff complet"), h("div", { style: "max-height:65vh;overflow:auto" }, renderUnified(d || "")))); } }, "Tout le diff"),
      h("span", { class: "spacer" }),
      btn("Committer", "primary", "Commit…", async () => { if (!(await write())) return false; await rpc("git.publish", { cwd, message: msg.value, secrets: include.on() }); toast("Commit créé ✓", "ok"); return true; })) : null,
    info?.remote && (n || info.ahead || info.aheadOfBase) ? h("div", { class: "git-btns" },
      n || info.ahead ? btn(n ? "Committer et envoyer" : I18N.f("Envoyer {X} commit{s}", info.ahead), "", "Envoi…", push) : null,
      h("span", { class: "spacer" }),
      h("button", { class: "btn sm", onclick: () => openPullRequest(cwd, msg.value) }, "Pull request…")) : null);
  return box.childElementCount ? box : null;
}
/* New files that look like secrets stay out, unless ticked. */
function secretsBox(list) {
  const c = h("input", { type: "checkbox" });
  return { on: () => c.checked, el: (list || []).length ? h("div", { class: "secrets" }, h("div", {}, "⚠ ", h("span", {}, "Laissés de côté, ils peuvent contenir des secrets :"), " ", h("code", {}, list.slice(0, 5).join(", ") + (list.length > 5 ? "…" : ""))), h("label", { class: "chk" }, c, " Les inclure quand même")) : null };
}

async function openPullRequest(cwd, message = "") {
  if (!cwd) return toast("Choisis d'abord un dossier de projet.", "err");
  let info;
  try { info = await rpc("git.publishInfo", { cwd }); } catch (e) { return toast(e.message, "err"); }
  if (!info.remote) return toast("Ce projet n'a pas encore de dépôt distant. Crée-le sur GitHub, puis ajoute-le avec « git remote add origin … ».", "err");
  if (!info.changes && !info.aheadOfBase) return toast("Rien à proposer : aucune modification par rapport à la branche principale.");
  const fresh = !info.branch || info.branch === info.base;    // a new branch is needed
  const bases = info.bases?.length ? info.bases : [info.base || "main"];
  let base = info.base || bases[0];
  const field = (label, el) => h("div", { class: "field" }, h("label", {}, label), el);
  const branch = h("input", { type: "text", class: "mono", spellcheck: "false" });
  const commit = h("textarea", { rows: "3", style: "min-height:64px" }), title = h("input", { type: "text", maxlength: "200" }), body = h("textarea", { style: "min-height:150px" });
  commit.value = message;
  const include = secretsBox(info.secrets), wait = h("span", { class: "muted pr-wait" }, "CAMRA rédige…");
  const go = h("button", { class: "btn primary" }, "Créer la pull request");
  const form = h("div", {},
    h("div", { class: "field-row" }, field(fresh ? "Nouvelle branche" : "Branche", fresh ? branch : h("code", { class: "raw" }, info.branch)), field("Vers", sel(base, bases.map(b => [b, b]), v => { base = v; }))),
    info.changes ? field("Message de commit", commit) : null, info.changes ? include.el : null,
    field("Titre", title), field("Description", body));
  const btns = h("div", { class: "btns" }, wait, h("span", { class: "spacer" }), h("button", { class: "btn", onclick: () => close() }, "Annuler"), go);
  const dlg = h("div", { class: "dialog", style: "width:min(640px,94vw);max-height:92vh;overflow:auto" }, h("h3", {}, "Nouvelle pull request"), h("p", { class: "raw" }, info.repo || cwd), form, btns);
  const close = modal(dlg);
  const draft = async () => {
    wait.classList.remove("hidden");
    try {
      const d = await rpc("git.draft", { cwd, model: ctxModel(), base });
      if (d) for (const [el, v] of [[branch, d.branch], [commit, d.message], [title, d.title], [body, d.body]]) if (!el.value.trim()) el.value = v || "";
    } catch (e) { toast(e.message, "err"); }
    wait.classList.add("hidden");
  };
  go.onclick = async () => {
    if (fresh && !branch.value.trim()) return toast("Donne un nom à la branche.", "err");
    if (info.changes && !commit.value.trim()) return toast("Écris ou génère un message de commit.", "err");
    if (!title.value.trim()) return toast("Donne un titre à la pull request.", "err");
    dlg.querySelectorAll("button,input,textarea,select").forEach(x => x.disabled = true);
    gitStep = go;
    try {
      const r = await rpc("git.publish", { cwd, pr: true, base, branch: fresh ? branch.value.trim() : "", message: commit.value, title: title.value.trim(), body: body.value, secrets: include.on() });
      prDone(r);
    } catch (e) {
      toast(e.message, "err");
      dlg.querySelectorAll("button,input,textarea,select").forEach(x => x.disabled = false);
      go.textContent = "Réessayer";
      // what was done stays done: the next try goes on from there
      try { info = await rpc("git.publishInfo", { cwd }) || info; if (fresh && info.branch && info.branch !== info.base) branch.value = info.branch; } catch { }
    }
    gitStep = null;
    if (rpTab === "git" && !$("#rightpanel").classList.contains("hidden")) renderGit();
  };
  const prDone = r => {
    const url = r.url || r.open;
    if (!r.url && r.open) rpc("open.external", { url });
    form.replaceChildren(h("p", { class: "pr-done" }, r.existing ? "Une pull request existe déjà pour cette branche : tes commits y sont ajoutés." : r.url ? "La pull request est créée ✓" : r.open ? "La branche est envoyée. La page s'ouvre dans ton navigateur, déjà remplie : confirme pour créer la pull request." : "La branche est envoyée. Ouvre la pull request sur le site de ton dépôt."),
      url ? h("code", { class: "raw pr-url" }, r.url || new URL(url).origin + new URL(url).pathname) : "");
    btns.replaceChildren(h("button", { class: "btn", onclick: () => close() }, "Fermer"), url ? h("button", { class: "btn primary", onclick: () => rpc("open.external", { url }) }, "Ouvrir") : "");
  };
  draft();
}
async function quickCommit() {
  const cwd = curCwd();
  if (!cwd) return toast("Choisis d'abord un dossier de projet.", "err");
  try {
    const info = await rpc("git.publishInfo", { cwd });
    if (!info.changes) return toast("Rien à committer.");
    toast("CAMRA rédige le message de commit…");
    const message = await rpc("git.message", { cwd, model: ctxModel() });
    await rpc("git.publish", { cwd, message });
    toast(I18N.f("Commit créé : {X}", message.split("\n")[0]), "ok");
    if (rpTab === "git") renderRightPanel();
  } catch (e) { toast(e.message, "err"); }
}

COMMANDS.push(
  { n: "/commit", d: "Committer les modifications, avec un message écrit par CAMRA" },
  { n: "/pr", d: "Créer une pull request (branche, commit, envoi, description)" });
const _runCommandAuto = runCommand;
runCommand = async function (cmd, arg) {
  if (cmd === "/commit") return quickCommit();
  if (cmd === "/pr") return openPullRequest(curCwd());
  return _runCommandAuto(cmd, arg);
};

/* the quick window hands its conversation over (quick.js) */
on("app.open", async d => {
  closeSettings(true);
  if (!S.sessions.has(d.id)) for (const s of await rpc("session.list") || []) S.sessions.set(s.id, s);
  if (S.sessions.has(d.id)) activate(d.id);
});
