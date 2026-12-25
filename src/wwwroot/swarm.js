"use strict";
/* CAMRA Client — /swarm (Swarm.cs) : un coordinateur, deux agents en parallèle et un vérificateur. Textes traduits : i18n-goal.js. */

function openSwarm(prefill) {
  if (!S.settings.hasKey) return showWelcome();
  const ms = allModels(), cur = ctxModel(), ta = $("#input"), who = { lead: cur, worker: cur, audit: cur };
  let folder = curCwd(), asked = 0;
  const task = h("textarea", { rows: "5", placeholder: "Une tâche qui se découpe en deux. Ex. : ajoute un mode sombre, et traduis l'interface en anglais." });
  task.value = prefill || (ta ? ta.value.trim() : "");
  const folderEl = h("div", { class: "muted raw", style: "font:12px var(--mono);overflow-wrap:anywhere" }, folder || I18N.t("Aucun dossier choisi"));
  const free = h("input", { type: "checkbox" }), go = h("button", { class: "btn primary", disabled: true }, "Lancer l'équipe");
  free.checked = true;
  const cost = jobCost(() => { go.disabled = !cost?.ready(); }), cap = capField("swarm", () => price());
  const tight = h("p", { class: "muted job-note hidden" }, "Ce plafond est bas pour une équipe : elle s'arrêtera sans doute avant la fin.");
  const price = async () => {
    const n = ++asked;
    try {
      const r = await rpc("swarm.info", who);
      if (n !== asked || !r) return;
      const sum = k => ["lead", "worker", "audit"].reduce((t, x) => t + r[x][k] * rateOf(who[x]), 0);
      const low = sum("low"), short = !!cap.value && cap.value < low;
      tight.classList.toggle("hidden", !short);
      cost.set(short ? { max: cap.value, one: cap.value } : { low, max: cap.of(sum("max")) });
    } catch (e) { if (n === asked) cost.set(null, e.message); }
  };
  const model = key => sel(who[key], ms.map(m => [m.id, `${m.name} ×${m.rate ?? "?"}`]), v => { who[key] = v; price(); });
  const images = S.attachments.filter(a => a.image).map(a => a.image), files = S.attachments.filter(a => a.text != null);
  go.onclick = async () => {
    if (!task.value.trim()) { task.focus(); return toast("Écris la tâche.", "err"); }
    if (!folder) return toast("Choisis le dossier du projet.", "err");
    const st = await rpc("git.status", { cwd: folder }).catch(() => null);
    if (st?.repo && st.files.length && !(await confirmDialog("Des modifications ne sont pas committées", "Les agents partent du dernier commit : ils ne verront pas tes modifications en cours.", "Lancer quand même"))) return;
    go.disabled = true; go.textContent = "Création de la copie…";
    const text = task.value.trim() + files.map(f => `\n\nFichier joint : ${f.path || f.name}\n\`\`\`\n${f.text}\n\`\`\``).join("");
    try {
      const s = await rpc("swarm.start", { cwd: folder, text, images, files: free.checked, cap: cap.value, ...who });
      close();
      if (ta) { ta.value = ""; ta.dispatchEvent(new Event("input")); }
      S.attachments = []; renderAttachments();
      S.sessions.set(s.id, s); S.running.add(s.id);
      if (!S.tabs.includes(s.id)) S.tabs.push(s.id);
      await activate(s.id);
    } catch (e) {
      toast(e.message, "err");
      go.disabled = false; go.textContent = "Lancer l'équipe";
      if (/pas un dépôt git|aucun commit/i.test(e.message) && await confirmDialog("Initialiser git ?", "Créer un dépôt git dans ce dossier avec un premier commit de l'état actuel ?", "Initialiser")) {
        try { toast(await rpc("git.init", { cwd: folder }), "ok"); } catch (e2) { toast(e2.message, "err"); }
      }
    }
  };
  const close = modal(h("div", { class: "dialog guided-dialog" }, h("h3", {}, "Lancer une équipe"),
    h("p", {}, "Un coordinateur découpe la tâche, deux agents travaillent en même temps, puis un vérificateur relit tout. Ton projet ne change que quand tu fusionnes le résultat."),
    guidedField("Tâche", task), files.length + images.length ? h("p", { class: "muted" }, I18N.f("{X} fichier(s) ou photo(s) joint(s)", files.length + images.length)) : null,
    guidedField("Projet (dépôt git)", h("div", { style: "display:flex;gap:8px;align-items:center" }, folderEl,
      h("button", { class: "btn sm", onclick: async () => { const p = await rpc("dialog.folder", { initial: folder || S.home }); if (p) { folder = p; folderEl.textContent = p; } } }, "Changer"))),
    h("div", { class: "swarm-models" }, guidedField("Coordinateur", model("lead")), guidedField("Les deux agents", model("worker")), guidedField("Vérificateur", model("audit"))),
    cap.el, tight,
    h("label", { class: "chk" }, free, " ", h("span", {}, "Modifier les fichiers de leurs copies sans demander")), h("p", { class: "muted job-note" }, "Les commandes demandent toujours ton accord, sauf celles que tu as déjà autorisées."),
    ...cost.el, h("div", { class: "btns" }, h("button", { class: "btn", onclick: () => close() }, "Annuler"), go)));
  setTimeout(() => task.focus(), 20);
  cost.set(null); price();
}

/* ------------------------------------------------------------------ where the team is, above the conversation of the coordinator */
function renderSwarm() {
  let bar = $("#swarm-bar");
  if (!bar) $("#chat").prepend(bar = h("div", { id: "swarm-bar", class: "job-bar hidden" }));
  const s = S.cur && S.sessions.get(S.cur.id), w = s?.swarm, show = w?.role === "lead" && !!s.worktree;
  bar.classList.toggle("hidden", !show);
  if (!show) return bar.replaceChildren();
  const running = S.running.has(s.id), at = ["split", "work", "check", "done"].indexOf(w.phase);
  const steps = ["Découper", "Travailler à deux", "Réunir et vérifier"];
  bar.replaceChildren(h("b", {}, "Équipe"), ...steps.map((label, i) => h("span", { class: "step" + (i < at ? " ok" : i === at && running ? " on" : "") }, (i < at ? "✓ " : "") + I18N.t(label))),
    h("span", { class: "muted" }, w.phase === "done" ? "Regarde le diff, puis fusionne-le dans ton projet." : running ? "" : w.hit ? I18N.f("Plafond de {X} tokens atteint", capNum(w.cap)) : w.phase === "split" ? "Écris un message pour relancer l'équipe." : "Écris un message pour continuer."),
    h("span", { class: "spacer" }), w.spent ? h("span", { class: "muted" }, capSpent(w)) : "");
}
on("swarm.state", d => { const s = S.sessions.get(d.sessionId); if (s) s.swarm = d.swarm; if (S.cur?.id === d.sessionId) { renderSwarm(); renderAgents(); } });
on("session.updated", s => { if (S.cur?.id === s.id) renderSwarm(); });
for (const ev of ["turn.start", "turn.end"]) on(ev, d => { if (S.cur?.id === d.sessionId) renderSwarm(); });
const _renderTimelineSwarm = renderTimeline;
renderTimeline = function () { _renderTimelineSwarm(); renderSwarm(); };

const _appendMessageSwarm = appendMessage;
appendMessage = function (m, index, animate = true) {
  _appendMessageSwarm(m, index, animate);
  if (!(m && m.role === "tool" && m.audit)) return;
  const a = m.audit;
  S.toolEls.get(m.tool_call_id)?.after(h("section", { class: "job-end " + (a.ok ? "done" : "blocked") },
    h("div", { class: "h" }, a.ok ? "✓ Vérifié : aucun problème trouvé" : a.last ? "Des problèmes restent peut-être : lis le résumé avant de fusionner" : "Problèmes trouvés : le coordinateur corrige"),
    a.ok ? null : h("details", {}, h("summary", {}, "Voir le rapport"), h("div", { class: "body md", html: MD.render(a.report || "") }))));
};

COMMANDS.push({ n: "/swarm", d: "Confier une tâche à une équipe : coordinateur, deux agents et vérificateur" });
const _runCommandSwarm = runCommand;
runCommand = async function (cmd, arg) { return cmd === "/swarm" ? openSwarm(arg) : _runCommandSwarm(cmd, arg); };

/* browser preview (outside the app) */
const _mockCallSwarm = Mock.call;
Mock.call = async function (m, p) {
  if (m === "swarm.info") return { lead: { low: 610000, max: 3600000 }, worker: { low: 1450000, max: 7100000 }, audit: { low: 360000, max: 3400000 } };
  if (m === "parallel.status" && this.team) return this.team;
  if (m !== "swarm.start") return _mockCallSwarm.call(this, m, p);
  const s = await this.call("session.create", { model: p.lead, mode: "agent", cwd: p.cwd }), root = p.cwd;
  const copy = (id, title, more) => ({ ...s, id, title, worktree: root + "\\.camra-worktrees\\" + id, worktreeRoot: root, worktreeBranch: "camra/" + id, parallelId: "eq", parallelSplit: true, ...more });
  const workers = ["Mode sombre", "Interface en anglais"].map((t, i) => copy("agent" + (i + 1), `[${i + 1}] ${t}`, { running: true, files: 3, added: 84 + 61 * i, removed: 12 }));
  Object.assign(s, copy(s.id, "⚑ " + p.text.slice(0, 40), { swarm: { role: "lead", phase: "split", workers: [] } }));
  this.team = [{ ...s, running: true, files: 0 }, ...workers];
  for (const w of workers) this.sessions[w.id] = w;
  const push = message => { s.messages.push(message); dispatch({ event: "msg.append", data: { sessionId: s.id, index: s.messages.length - 1, message } }); };
  const call = (id, name, args) => push({ role: "assistant", content: "", model: s.model, tool_calls: [{ id, type: "function", function: { name, arguments: JSON.stringify(args) } }] });
  const phase = x => dispatch({ event: "swarm.state", data: { sessionId: s.id, swarm: { ...s.swarm, phase: x } } });
  this.step = n => {
    if (n === 1) { call("w1", "start_workers", { tasks: [{ title: "Mode sombre", instructions: "…" }, { title: "Interface en anglais", instructions: "…" }] }); phase("work"); }
    if (n === 2) {
      push({ role: "tool", tool_call_id: "w1", name: "start_workers", content: "Les deux agents ont terminé." });
      this.team = [this.team[0]]; phase("check");
      call("w2", "audit_changes", {});
      push({ role: "tool", tool_call_id: "w2", name: "audit_changes", content: "…", audit: { ok: false, report: "**`src/theme.css`, ligne 42** : le texte des boutons reste noir en mode sombre.\n\nVERDICT : À CORRIGER" } });
      call("w3", "edit_file", { path: "src/theme.css", old_string: "a", new_string: "b" });
      push({ role: "tool", tool_call_id: "w3", name: "edit_file", content: "Modifié : src/theme.css" });
      call("w4", "audit_changes", {});
      push({ role: "tool", tool_call_id: "w4", name: "audit_changes", content: "…", audit: { ok: true, report: "VERDICT : OK" } });
      phase("done");
      dispatch({ event: "turn.end", data: { sessionId: s.id } });
    }
  };
  s.messages.push({ role: "user", content: p.text });
  setTimeout(() => { dispatch({ event: "turn.start", data: { sessionId: s.id } }); this.step(1); }, 300);
  return s;
};
