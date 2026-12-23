"use strict";
/* CAMRA Client — v0.3 modules: top-up, usage dashboard, model comparison, parallel agents (git worktrees),
   plan mode, project rules (CAMRA.md), git panel, web preview, voice dictation, scheduled tasks,
   conversation sharing, prompt templates, installer. Loaded after app2.js. */

const wait = ms => new Promise(r => setTimeout(r, ms));
const rateOf = id => (Models.RATES && Models.RATES[id] != null ? Models.RATES[id] : 1);
const allModels = () => (S.models.length ? S.models : Models.normalize(Models.FALLBACK)).filter(m => !(S.settings.hiddenModels || []).includes(m.id));
const fmtDur = ms => ms < 1000 ? ms + " ms" : (ms / 1000).toFixed(1) + " s";
const dayKey = d => d.getFullYear() + "-" + String(d.getMonth() + 1).padStart(2, "0") + "-" + String(d.getDate()).padStart(2, "0");

/* menu listing every model by family; onPick(id) */
function modelPickerItems(onPick, exclude = []) {
  const ms = allModels();
  return Models.FAMILY_ORDER.map(fam => {
    const list = ms.filter(m => m.family === fam && !exclude.includes(m.id));
    return list.length ? { label: fam, sub: list.map(m => ({ label: m.name, key: m.rate != null ? "×" + m.rate : "", run: () => onPick(m.id) })) } : null;
  }).filter(Boolean);
}

/* ------------------------------------------------------------------ views */
showView = function (v) {
  S.view = v;
  for (const id of ["home", "chat", "settings", "extensions", "compare"]) $("#" + id).classList.toggle("hidden", id !== v);
};
const _closeSettings3 = closeSettings;
closeSettings = function (silent) {
  if (S.view === "compare") {
    showView(S.prevView === "chat" && S.cur ? "chat" : "home");
    if (!silent) { mountComposer(S.cur ? "chat" : "home"); if (!S.cur) renderHome(); updateComposer(); }
    return;
  }
  return _closeSettings3(silent);
};

/* ------------------------------------------------------------------ 1. top-up from the app */
const TopUp = { until: 0, before: null, timer: 0 };
function watchTopUp() {
  const b = findBalance(S.account);
  TopUp.before = b ? b.value : null;
  TopUp.until = Date.now() + 15 * 60 * 1000;
  clearInterval(TopUp.timer);
  TopUp.timer = setInterval(checkTopUp, 15000);
  toast("Termine le paiement sur camra.fr : le solde se mettra à jour ici automatiquement.");
}
async function checkTopUp() {
  if (!TopUp.until) return;
  if (Date.now() > TopUp.until) { clearInterval(TopUp.timer); TopUp.until = 0; return; }
  await refreshAccount();
  const b = findBalance(S.account);
  if (b && TopUp.before != null && b.value > TopUp.before) {
    const added = b.value - TopUp.before;
    clearInterval(TopUp.timer); TopUp.until = 0;
    toast(`Solde rechargé : +${fmtTok(added)} tokens ✓`, "ok");
    playSound("chime");
    rpc("app.notify", { title: "CAMRA — solde rechargé", text: `+${fmtTok(added)} tokens. Nouveau solde : ${fmtTok(b.value)}.` }).catch(() => {});
  }
}
window.addEventListener("focus", () => { if (TopUp.until) checkTopUp(); });
const _rpc = rpc;
rpc = function (method, params = {}) {
  if (method === "site.open" && /subscriptions|wallet|packs/.test(params.path || "")) {
    params = { ...params, path: params.path + (params.path.includes("?") ? "&" : "?") + "from=app" };
    setTimeout(watchTopUp, 0);
  }
  return _rpc(method, params);
};

/* ------------------------------------------------------------------ 2. usage dashboard */
async function renderUsagePage(page) {
  page.append(h("h2", {}, "Consommation"), h("p", { class: "sub" }, "Calculée à partir de tes conversations sur ce PC (tokens × multiplicateur du modèle). Le détail officiel reste sur camra.fr."));
  const box = h("div", {}, h("div", { class: "muted" }, "Calcul…"));
  page.append(box);
  let data;
  try { data = await rpc("stats.usage"); } catch (e) { box.innerHTML = ""; box.append(h("div", { class: "muted" }, e.message)); return; }
  box.innerHTML = "";
  const rows = data.rows.map(r => ({ ...r, bal: (r.prompt + r.completion) * rateOf(r.model) }));
  const today = new Date();
  const days = [];
  for (let i = 29; i >= 0; i--) { const d = new Date(today); d.setDate(d.getDate() - i); days.push(dayKey(d)); }
  const byDay = Object.fromEntries(days.map(d => [d, 0]));
  rows.forEach(r => { if (r.day in byDay) byDay[r.day] += r.bal; });
  const sum = n => days.slice(-n).reduce((a, d) => a + byDay[d], 0);
  const avg7 = sum(7) / 7;
  const bal = findBalance(S.account);
  const left = bal && avg7 > 0 ? Math.floor(bal.value / avg7) : null;
  const tile = (label, value, sub) => h("div", { class: "kpi" }, h("div", { class: "l" }, label), h("div", { class: "v" }, value), sub ? h("div", { class: "s" }, sub) : null);
  box.append(h("div", { class: "kpis" },
    tile("Aujourd'hui", fmtTok(byDay[days[29]]), "tokens de solde"),
    tile("7 derniers jours", fmtTok(sum(7)), `≈ ${fmtTok(avg7)} / jour`),
    tile("30 derniers jours", fmtTok(sum(30)), `${rows.filter(r => r.day >= days[0]).reduce((a, r) => a + r.calls, 0)} réponses`),
    tile("Autonomie estimée", left == null ? "—" : left > 365 ? "> 1 an" : left + " j", bal ? `solde ${fmtTok(bal.value)}` : "solde inconnu")));

  // bar chart, 30 days
  const max = Math.max(1, ...days.map(d => byDay[d]));
  const W = 720, H = 180, bw = W / days.length;
  const svg = [`<svg viewBox="0 0 ${W} ${H + 22}" class="usage-chart" role="img" aria-label="Consommation par jour">`];
  for (const f of [0.5, 1]) svg.push(`<line x1="0" x2="${W}" y1="${H - (H - 8) * f}" y2="${H - (H - 8) * f}" class="grid"/><text x="2" y="${H - (H - 8) * f + 12}" class="ax" text-anchor="start">${esc(fmtTok(max * f))}</text>`);
  days.forEach((d, i) => {
    const v = byDay[d], hgt = v / max * (H - 8);
    svg.push(`<rect x="${i * bw + 2}" y="${H - hgt}" width="${bw - 4}" height="${Math.max(hgt, v > 0 ? 2 : 0)}" rx="3" class="ub${i === 29 ? " today" : ""}"><title>${d} : ${Math.round(v).toLocaleString(I18N.locale)} tokens</title></rect>`);
    if (i % 5 === 4 || i === 29) svg.push(`<text x="${i * bw + bw / 2}" y="${H + 16}" class="ax" text-anchor="middle">${d.slice(8)}/${d.slice(5, 7)}</text>`);
  });
  svg.push("</svg>");
  box.append(h("h4", {}, "30 derniers jours"), h("div", { class: "card chart-card", html: svg.join("") }));

  // by model
  const byModel = {};
  rows.filter(r => r.day >= days[0]).forEach(r => { const m = byModel[r.model] ||= { bal: 0, tok: 0, calls: 0 }; m.bal += r.bal; m.tok += r.prompt + r.completion; m.calls += r.calls; });
  const models = Object.entries(byModel).sort((a, b) => b[1].bal - a[1].bal);
  const total = models.reduce((a, [, m]) => a + m.bal, 0) || 1;
  const mcard = h("div", { class: "card" });
  if (!models.length) mcard.append(h("div", { class: "row" }, h("div", { class: "lbl muted" }, "Aucune consommation enregistrée sur les 30 derniers jours.")));
  for (const [id, m] of models)
    mcard.append(h("div", { class: "row" }, h("div", { class: "lbl" }, h("b", {}, Models.pretty(id)), h("span", {}, `${m.calls} réponses · ${fmtTok(m.tok)} tokens traités · ×${rateOf(id)}`),
      h("div", { class: "bar", style: "margin-top:6px" }, h("i", { style: `width:${(m.bal / total * 100).toFixed(1)}%` }))), h("b", {}, fmtTok(m.bal))));
  box.append(h("h4", {}, "Par modèle (30 jours)"), mcard);

  // top conversations
  const bySess = {};
  rows.forEach(r => { bySess[r.session] = (bySess[r.session] || 0) + r.bal; });
  const top = Object.entries(bySess).sort((a, b) => b[1] - a[1]).slice(0, 10);
  const scard = h("div", { class: "card" });
  for (const [id, v] of top)
    scard.append(h("div", { class: "row", style: "cursor:pointer", onclick: () => { closeSettings(true); activate(id); } }, h("div", { class: "lbl" }, h("b", {}, data.titles[id] || id)), h("b", {}, fmtTok(v))));
  if (top.length) box.append(h("h4", {}, "Conversations les plus coûteuses"), scard);
  box.append(h("div", { style: "margin-top:14px;display:flex;gap:8px" },
    h("button", { class: "btn primary", onclick: () => site("packs") }, "Recharger mon solde ↗"),
    h("button", { class: "btn", onclick: () => site("logs") }, "Historique officiel ↗")));
}

/* ------------------------------------------------------------------ 3. model comparison */
const CMP = { models: [], runId: null, cols: new Map(), text: "" };
function openCompare(text) {
  if (S.view !== "compare" && S.view !== "settings" && S.view !== "extensions") S.prevView = S.view;
  showView("compare");
  if (!CMP.models.length) {
    const cur = ctxModel();
    const others = allModels().filter(m => m.id !== cur);
    const pick = [cur];
    for (const m of others.slice(0, 2)) pick.push(m.id); // the other Camra models
    CMP.models = pick.filter(Boolean);
  }
  if (text) $("#cmp-text").value = text;
  renderCmpModels();
  setTimeout(() => $("#cmp-text").focus(), 30);
}
function renderCmpModels() {
  const box = $("#cmp-models");
  box.innerHTML = "";
  CMP.models.forEach((id, i) => box.append(h("span", { class: "chip" }, Models.pretty(id), h("small", {}, "×" + rateOf(id)),
    h("button", { html: "×", title: "Retirer", onclick: () => { CMP.models.splice(i, 1); renderCmpModels(); } }))));
  if (CMP.models.length < 4) box.append(h("button", { class: "chip add", onclick: e => { const r = e.currentTarget.getBoundingClientRect(); showMenu(r.left, r.bottom + 4, modelPickerItems(id => { CMP.models.push(id); renderCmpModels(); }, CMP.models)); } }, "+ Modèle"));
}
async function runCompare() {
  const text = $("#cmp-text").value.trim();
  if (!text) return toast("Écris une question à comparer.");
  if (CMP.models.length < 2) return toast("Choisis au moins deux modèles.");
  if (!S.settings.hasKey) return showWelcome();
  CMP.text = text;
  const grid = $("#cmp-grid");
  grid.innerHTML = "";
  grid.style.setProperty("--cols", CMP.models.length);
  CMP.cols = new Map();
  for (const id of CMP.models) {
    const body = h("div", { class: "md cmp-body" }, h("span", { class: "typing" }, h("i"), h("i"), h("i")));
    const foot = h("div", { class: "cmp-foot" }, "En attente…");
    const col = h("div", { class: "cmp-col" }, h("div", { class: "cmp-col-h" }, h("b", {}, Models.pretty(id)), h("span", { class: "muted" }, Models.family(id) + " · ×" + rateOf(id))), body, foot);
    grid.append(col);
    CMP.cols.set(id, { body, foot, col, text: "", raf: 0 });
  }
  $("#cmp-run").disabled = true; $("#cmp-stop").disabled = false;
  CMP.runId = null; CMP.pending = true;
  try { const id = await rpc("compare.start", { models: CMP.models, text }); CMP.runId = id; CMP.pending = false; }
  catch (e) { toast(e.message, "err"); $("#cmp-run").disabled = false; $("#cmp-stop").disabled = true; }
}
const cmpMine = d => { if (CMP.pending && !CMP.runId) { CMP.runId = d.runId; CMP.pending = false; } return d.runId === CMP.runId; };
on("cmp.delta", d => {
  if (!cmpMine(d)) return;
  const c = CMP.cols.get(d.model); if (!c) return;
  c.text += d.text;
  if (!c.raf) c.raf = requestAnimationFrame(() => { c.raf = 0; c.body.innerHTML = MD.render(c.text); });
  c.foot.textContent = "Réponse en cours…";
});
on("cmp.done", d => {
  if (!cmpMine(d)) return;
  const c = CMP.cols.get(d.model); if (!c) return;
  c.done = true;
  if (d.error) { c.body.innerHTML = ""; c.body.append(h("div", { class: "notice", style: "color:var(--err)" }, "⚠ " + d.error)); c.foot.textContent = fmtDur(d.ms); }
  else {
    c.text = d.content || c.text;
    c.body.innerHTML = MD.render(c.text);
    const tok = (d.prompt || 0) + (d.completion || 0);
    c.foot.innerHTML = "";
    c.foot.append(h("span", {}, `${fmtDur(d.ms)}${d.firstMs >= 0 ? " · 1er mot " + fmtDur(d.firstMs) : ""}`),
      h("span", {}, tok ? `${fmtTok(tok)} tokens · ≈ ${fmtTok(tok * rateOf(d.model))} de solde` : "usage non communiqué"),
      h("button", { class: "btn sm", onclick: () => continueWith(d) }, "Continuer avec ce modèle"));
  }
  if ([...CMP.cols.values()].every(x => x.done)) { $("#cmp-run").disabled = false; $("#cmp-stop").disabled = true; refreshAccount(); }
});
// the question and this answer become a conversation: nothing is asked again
async function continueWith(d) {
  let sum;
  try { sum = await rpc("compare.keep", { model: d.model, text: CMP.text, answer: CMP.cols.get(d.model).text, prompt: d.prompt || 0, completion: d.completion || 0, cwd: S.draft.cwd }); }
  catch (e) { return toast(e.message, "err"); }
  S.sessions.set(sum.id, sum);
  closeSettings(true);
  await joinSpace(sum.id);
  await activate(sum.id);
}

/* ------------------------------------------------------------------ 5. parallel agents */
function openParallel(prefill) {
  const cwd = curCwd();
  const ms = allModels();
  const cur = ctxModel();
  const picks = [cur, ...ms.filter(m => m.id !== cur).slice(0, 1).map(m => m.id)];
  const task = h("textarea", { placeholder: "La tâche à confier à chaque agent (ex. : ajoute un mode sombre à la page d'accueil)" });
  task.value = prefill || "";
  const folder = h("div", { class: "muted", style: "font:12px var(--mono)" }, cwd || "Aucun dossier choisi");
  let folderPath = cwd;
  const rows = h("div", {});
  const render = () => {
    rows.innerHTML = "";
    picks.forEach((id, i) => rows.append(h("div", { class: "par-row" }, h("span", { class: "n" }, `Agent ${i + 1}`),
      sel(id, ms.map(m => [m.id, `${m.name} (${m.family}) ×${m.rate ?? "?"}`]), v => { picks[i] = v; }),
      picks.length > 2 ? h("button", { class: "btn sm", onclick: () => { picks.splice(i, 1); render(); } }, "Retirer") : null)));
    if (picks.length < 4) rows.append(h("button", { class: "btn sm", onclick: () => { picks.push(cur); render(); } }, "+ Ajouter un agent"));
  };
  render();
  const go = h("button", { class: "btn primary" }, "Lancer les agents");
  const dlg = h("div", { class: "dialog", style: "width:min(680px,94vw)" },
    h("h3", {}, "Agents en parallèle"),
    h("p", {}, "Chaque agent travaille sur la même tâche dans sa propre copie du projet (git worktree, branche séparée). Compare les résultats, garde le meilleur : il est fusionné dans ton projet, les autres copies sont supprimées."),
    h("div", { class: "field" }, h("label", {}, "Projet (dépôt git)"), h("div", { style: "display:flex;gap:8px;align-items:center" }, folder,
      h("button", { class: "btn sm", onclick: async () => { const p = await rpc("dialog.folder", { initial: folderPath || S.home }); if (p) { folderPath = p; folder.textContent = p; } } }, "Changer"))),
    h("div", { class: "field" }, h("label", {}, "Tâche"), task),
    h("div", { class: "field" }, h("label", {}, "Agents"), rows),
    h("div", { class: "btns" }, h("button", { class: "btn", onclick: () => close() }, "Annuler"), go));
  const close = modal(dlg);
  go.onclick = async () => {
    if (!folderPath) return toast("Choisis le dossier du projet.", "err");
    if (!task.value.trim()) return toast("Écris la tâche.", "err");
    if (!S.settings.hasKey) return showWelcome();
    go.disabled = true; go.textContent = "Création des copies…";
    try {
      const created = await rpc("parallel.start", { cwd: folderPath, text: task.value.trim(), models: picks });
      close();
      for (const sum of created) { S.sessions.set(sum.id, sum); if (!S.tabs.includes(sum.id)) S.tabs.push(sum.id); S.running.add(sum.id); }
      await activate(created[0].id);
      toast(`${created.length} agents lancés en parallèle`, "ok");
    } catch (e) {
      toast(e.message, "err");
      go.disabled = false; go.textContent = "Lancer les agents";
      if (/pas un dépôt git|aucun commit/i.test(e.message) && await confirmDialog("Initialiser git ?", "Créer un dépôt git dans ce dossier avec un premier commit de l'état actuel ?", "Initialiser")) {
        try { toast(await rpc("git.init", { cwd: folderPath }), "ok"); } catch (e2) { toast(e2.message, "err"); }
      }
    }
  };
  setTimeout(() => task.focus(), 20);
}
async function keepWorktree(s) {
  const siblings = [...S.sessions.values()].filter(x => x.id !== s.id && x.worktree && x.worktreeRoot === s.worktreeRoot && !x.archived);
  if (!(await confirmDialog("Garder cette version ?", `Les modifications de « ${s.title} » (branche ${s.worktreeBranch}) seront committées puis fusionnées dans ${s.worktreeRoot}.` + (siblings.length ? ` Les ${siblings.length} autre(s) copie(s) seront supprimées.` : ""), "Fusionner"))) return;
  try {
    await rpc("worktree.keep", { id: s.id });
    for (const o of siblings) await rpc("worktree.discard", { id: o.id }).catch(() => {});
    await rpc("worktree.discard", { id: s.id, deleteBranch: true }); // already merged
    for (const o of siblings) if (S.tabs.includes(o.id)) closeTab(o.id);
    closeTab(s.id);
    toast("Version fusionnée dans ton projet ✓", "ok");
  } catch (e) { toast(e.message, "err"); }
}
async function discardWorktree(s) {
  if (!(await confirmDialog("Abandonner cette version ?", `La copie de travail et la branche ${s.worktreeBranch} seront supprimées. La conversation est archivée.`, "Abandonner"))) return;
  try { await rpc("worktree.discard", { id: s.id }); closeTab(s.id); toast("Copie supprimée", "ok"); } catch (e) { toast(e.message, "err"); }
}

/* chat header: share + parallel-agent actions */
const _renderHead = renderHead;
renderHead = function () {
  _renderHead();
  const head = $("#timeline .chat-head");
  if (!head || !S.cur) return;
  const sum = S.sessions.get(S.cur.id) || S.cur;
  const extra = [];
  if (sum.worktree) {
    extra.push(h("span", { class: "wt-badge", title: sum.worktree }, "⑂ " + sum.worktreeBranch),
      h("button", { class: "btn sm primary", onclick: () => keepWorktree(sum) }, "Garder cette version"),
      h("button", { class: "btn sm", onclick: () => { toggleRightPanel(true); setRpTab("git"); } }, "Voir le diff"),
      h("button", { class: "btn sm", onclick: () => discardWorktree(sum) }, "Abandonner"));
  }
  if (sum.taskId) extra.push(h("span", { class: "wt-badge" }, "⏰ tâche programmée"));
  extra.push(h("button", { class: "icon-btn sm", title: "Partager / exporter", html: '<svg viewBox="0 0 24 24"><path d="M12 15V3M7 8l5-5 5 5M5 13v6a2 2 0 0 0 2 2h10a2 2 0 0 0 2-2v-6" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"/></svg>', onclick: () => openShare() }));
  const cwdBtn = head.querySelector(".cwd");
  extra.forEach(x => head.insertBefore(x, cwdBtn));
};

/* ------------------------------------------------------------------ 6. plan mode */
const _updateComposer3 = updateComposer;
updateComposer = function () {
  _updateComposer3();
  if ($("#composer") && ctxMode() === "plan") $("#pick-mode-label").textContent = "Plan";
};
openModeMenu = function (anchor) {
  const r = anchor.getBoundingClientRect();
  const mode = ctxMode();
  showMenu(r.left, r.top, [
    { header: "Mode" },
    { label: "Agent — fichiers, recherche et shell", check: mode === "agent", run: () => setMode("agent") },
    { label: "Plan — explore puis propose un plan, sans rien modifier", check: mode === "plan", run: () => setMode("plan") },
    { label: "Chat — conversation simple", check: mode === "chat", run: () => setMode("chat") },
    "-",
    { label: "Effort de raisonnement", sub: effortItems() },
    { label: "Instructions personnalisées…", run: editInstructions },
    { label: "Règles du projet (CAMRA.md)…", run: editRules },
  ], "up");
};
function addPlanBar() {
  $$(".plan-bar").forEach(x => x.remove());
  if (!S.cur || S.cur.mode !== "plan" || S.running.has(S.cur.id)) return;
  const last = (S.cur.messages || []).filter(m => m.role !== "tool").pop();
  if (!last || last.role !== "assistant" || last.error || !last.content) return;
  $("#timeline").append(h("div", { class: "plan-bar" },
    h("span", {}, "Le plan te convient ?"),
    h("button", { class: "btn primary", onclick: executePlan }, "Exécuter ce plan (mode Agent)"),
    h("button", { class: "btn", onclick: () => { const ta = $("#input"); ta.value = "Modifie le plan : "; ta.focus(); } }, "Demander des changements")));
  scrollBottom();
}
async function executePlan() {
  $$(".plan-bar").forEach(x => x.remove());
  await setMode("agent");
  const ta = $("#input");
  ta.value = I18N.t("Le plan est validé. Exécute-le étape par étape, puis vérifie ton travail (build, tests) et résume ce qui a été fait.");
  submit();
}
const _renderTimeline = renderTimeline;
renderTimeline = function () { _renderTimeline(); addPlanBar(); };
on("turn.end", d => { if (S.cur && d.sessionId === S.cur.id) setTimeout(addPlanBar, 50); });

/* ------------------------------------------------------------------ 7. project rules (CAMRA.md) */
async function editRules() {
  const cwd = curCwd();
  if (!cwd) return toast("Choisis d'abord un dossier de projet.", "err");
  let r;
  try { r = await rpc("rules.get", { cwd }); } catch (e) { return toast(e.message, "err"); }
  const ta = h("textarea", { style: "min-height:320px;font:12.5px var(--mono)", placeholder: "# Règles du projet\n\n- Stack : …\n- Commandes : npm test, npm run build\n- Conventions : …" });
  ta.value = r.content;
  const dlg = h("div", { class: "dialog", style: "width:min(760px,94vw)" },
    h("h3", {}, "Règles du projet"),
    h("p", {}, `${r.exists ? r.path : "Nouveau fichier : " + r.path} — lu automatiquement par l'agent dans ce dossier (modes Agent et Plan). CAMRA.md, AGENTS.md ou CLAUDE.md sont reconnus.`),
    ta,
    h("div", { class: "btns" },
      h("button", { class: "btn", style: "margin-right:auto", onclick: () => { close(); initRules(); } }, "Générer avec l'agent"),
      h("button", { class: "btn", onclick: () => close() }, "Annuler"),
      h("button", { class: "btn primary", onclick: async () => { try { await rpc("rules.save", { cwd, path: r.path, content: ta.value }); toast("Règles enregistrées", "ok"); close(); } catch (e) { toast(e.message, "err"); } } }, "Enregistrer")));
  const close = modal(dlg);
  setTimeout(() => ta.focus(), 20);
}
async function initRules() {
  if (!curCwd()) return toast("Choisis d'abord un dossier de projet.", "err");
  if (S.view !== "chat" && S.view !== "home") closeSettings(true);
  if (ctxMode() !== "agent") await setMode("agent");
  const ta = $("#input");
  ta.value = I18N.t("Analyse ce projet (structure, langage, framework, commandes de build/test/lancement, conventions de code) puis écris un fichier CAMRA.md à la racine : un guide court et concret pour un agent IA qui va travailler sur ce projet. Ne modifie aucun autre fichier.");
  submit();
}

/* ------------------------------------------------------------------ 8 & 10. right panel: changes / git / preview */
let rpTab = localStorage.getItem("camra.rpTab") || "changes";
function setRpTab(t) {
  rpTab = t;
  localStorage.setItem("camra.rpTab", t);
  $$("#rp-tabs button").forEach(b => b.classList.toggle("active", b.dataset.tab === t));
  renderRightPanel();
}
const _renderChanges = renderChanges;
renderChanges = function () { if (rpTab === "changes") return _renderChanges(); if (rpTab === "git" && !$("#rightpanel").classList.contains("hidden")) return renderGit(); };
function renderRightPanel() {
  if ($("#rightpanel").classList.contains("hidden")) return;
  $("#rightpanel").classList.toggle("wide", rpTab === "preview");
  if (rpTab === "changes") return _renderChanges();
  if (rpTab === "git") return renderGit();
  if (rpTab === "preview") return renderPreview();
}
toggleRightPanel = function (force) {
  const p = $("#rightpanel");
  const show = force != null ? force : p.classList.contains("hidden");
  p.classList.toggle("hidden", !show);
  if (show) setRpTab(rpTab);
};

function renderUnified(text) {
  const box = h("div", { class: "diff" });
  const lines = text.split("\n");
  let n = 0;
  for (const l of lines) {
    if (++n > 4000) { box.append(h("div", { class: "gap" }, `⋯ ${lines.length - 4000} lignes de plus`)); break; }
    if (l.startsWith("diff --git")) box.append(h("div", { class: "fh" }, l.replace(/^diff --git a\/(.*?) b\/.*$/, "$1")));
    else if (/^(index |new file|deleted file|similarity|rename |--- |\+\+\+ )/.test(l)) continue;
    else if (l.startsWith("@@")) box.append(h("div", { class: "gap" }, l));
    else if (l.startsWith("+")) box.append(h("div", { class: "add" }, l));
    else if (l.startsWith("-")) box.append(h("div", { class: "del" }, l));
    else box.append(h("div", { class: "ctx" }, l));
  }
  if (!text.trim()) box.append(h("div", { class: "gap" }, "Aucune différence"));
  return box;
}
async function renderGit() {
  const body = $("#rp-body");
  const cwd = curCwd();
  body.innerHTML = "";
  if (!cwd) { body.append(h("div", { class: "empty" }, "Choisis un dossier de projet pour voir son état git.")); return; }
  let st;
  try { st = await rpc("git.status", { cwd }); } catch (e) { body.append(h("div", { class: "empty" }, e.message)); return; }
  if (rpTab !== "git") return;
  body.innerHTML = "";
  if (!st.repo) {
    body.append(h("div", { class: "empty" }, "Ce dossier n'est pas un dépôt git.", h("div", { style: "margin-top:10px" },
      h("button", { class: "btn primary", onclick: async () => { try { toast(await rpc("git.init", { cwd }), "ok"); renderGit(); } catch (e) { toast(e.message, "err"); } } }, "Initialiser un dépôt git"))));
    return;
  }
  const branchBtn = h("button", { class: "btn sm", title: "Changer de branche" }, "⑂ " + (st.branch || "?"));
  branchBtn.onclick = async e => {
    const r = e.currentTarget.getBoundingClientRect();
    let branches = [];
    try { branches = await rpc("git.branches", { cwd }); } catch { }
    showMenu(r.left, r.bottom + 4, [
      { label: "Nouvelle branche…", run: async () => { const n = await promptDialog("Nouvelle branche", "Créée à partir de la branche actuelle, avec tes modifications en cours.", ""); if (n && n.trim()) { try { await rpc("git.branch", { cwd, name: n.trim().replace(/\s+/g, "-"), create: true }); toast("Branche créée", "ok"); renderGit(); } catch (e2) { toast(e2.message, "err"); } } } },
      "-", { header: "Branches" },
      ...branches.map(b => ({ label: b, check: b === st.branch, run: async () => { try { await rpc("git.branch", { cwd, name: b }); renderGit(); } catch (e2) { toast(e2.message, "err"); } } })),
    ]);
  };
  body.append(h("div", { class: "git-head" }, branchBtn, st.tracking ? h("span", { class: "muted", style: "font-size:11.5px" }, "→ " + st.tracking) : null, h("span", { class: "spacer" }),
    h("button", { class: "btn sm", onclick: renderGit, title: "Actualiser" }, "⟳")));
  const files = st.files || [];
  const list = h("div", { class: "git-files" });
  if (!files.length) list.append(h("div", { class: "muted", style: "padding:8px 4px;font-size:12.5px" }, "Aucune modification en cours."));
  for (const f of files) {
    const xy = f.xy.trim() || "M";
    const kind = xy.includes("?") ? "new" : xy.includes("D") ? "del" : xy.includes("A") ? "new" : "mod";
    const row = h("div", { class: "git-file" }, h("span", { class: "st " + kind }, { new: "A", del: "D", mod: "M" }[kind]), h("span", { class: "p" }, f.path));
    let open = null;
    row.onclick = async () => {
      if (open) { open.remove(); open = null; return; }
      open = h("div", {}, h("div", { class: "muted", style: "padding:6px" }, "…"));
      row.after(open);
      try { const d = await rpc("git.diff", { cwd, path: f.path }); open.innerHTML = ""; open.append(renderUnified(d)); } catch (e) { open.textContent = e.message; }
    };
    list.append(row);
  }
  body.append(h("div", { class: "mh", style: "padding:10px 4px 6px;color:var(--muted);font-size:12px" }, `${files.length} fichier(s) modifié(s)`), list);
  if (files.length) {
    const msg = h("textarea", { class: "git-msg", placeholder: "Message de commit" });
    const gen = h("button", { class: "btn sm" }, "✨ Générer");
    gen.onclick = async () => {
      gen.disabled = true; gen.textContent = "Rédaction…";
      try { msg.value = await rpc("git.message", { cwd, model: ctxModel() }); } catch (e) { toast(e.message, "err"); }
      gen.disabled = false; gen.textContent = "✨ Générer";
    };
    const commit = h("button", { class: "btn sm primary" }, "Committer tout");
    commit.onclick = async () => {
      if (!msg.value.trim()) return toast("Écris ou génère un message de commit.", "err");
      commit.disabled = true;
      try { await rpc("git.commit", { cwd, message: msg.value }); toast("Commit créé ✓", "ok"); renderGit(); } catch (e) { toast(e.message, "err"); commit.disabled = false; }
    };
    body.append(h("div", { class: "git-commit" }, msg, h("div", { style: "display:flex;gap:6px" }, gen, h("span", { class: "spacer" }),
      h("button", { class: "btn sm", onclick: async () => { const d = await rpc("git.diff", { cwd }); modal(h("div", { class: "dialog", style: "width:min(900px,95vw)" }, h("h3", {}, "Diff complet"), h("div", { style: "max-height:65vh;overflow:auto" }, renderUnified(d)))); } }, "Tout le diff"), commit)));
  }
  if ((st.commits || []).length) {
    const c = h("div", { class: "git-log" });
    for (const k of st.commits) c.append(h("div", {}, h("code", {}, k.hash), " ", k.subject, h("span", { class: "muted" }, " · " + k.when)));
    body.append(h("div", { class: "mh", style: "padding:12px 4px 6px;color:var(--muted);font-size:12px" }, "Derniers commits"), c);
  }
}

function renderPreview() {
  const body = $("#rp-body");
  body.innerHTML = "";
  const url = h("input", { type: "text", class: "pv-url", value: S.settings.previewUrl || "http://localhost:3000", spellcheck: "false" });
  const frame = h("iframe", { class: "pv-frame", sandbox: "allow-scripts allow-same-origin allow-forms allow-popups allow-modals allow-downloads", referrerpolicy: "no-referrer" });
  const go = () => {
    let u = url.value.trim();
    if (!/^https?:\/\//.test(u)) u = "http://" + u;
    url.value = u;
    frame.src = u;
    if (u !== S.settings.previewUrl) saveSettings({ previewUrl: u });
  };
  url.onkeydown = e => { if (e.key === "Enter") go(); };
  const detect = h("button", { class: "btn sm", title: "Chercher les serveurs locaux" }, "Détecter");
  detect.onclick = async e => {
    const r = e.currentTarget.getBoundingClientRect();
    const found = await rpc("preview.detect").catch(() => []);
    if (!found.length) return toast("Aucun serveur local trouvé (ports 3000, 5173, 8080…). Lance ton serveur de dev.");
    showMenu(r.left, r.bottom + 4, found.map(f => ({ label: f, run: () => { url.value = f; go(); } })));
  };
  body.append(h("div", { class: "pv-bar" },
    h("button", { class: "icon-btn sm", title: "Recharger", onclick: () => { try { frame.contentWindow.location.reload(); } catch { frame.src = frame.src; } } }, "⟳"),
    url, detect,
    h("button", { class: "icon-btn sm", title: "Ouvrir dans le navigateur", onclick: () => rpc("open.external", { url: url.value }) }, "↗")),
    frame,
    h("div", { class: "pv-hint" }, "Aperçu d'un site local (serveur de développement). Les sites externes qui interdisent l'affichage intégré s'ouvrent avec ↗."));
  go();
}
function bindRightPanel() {
  $$("#rp-tabs button").forEach(b => b.onclick = () => setRpTab(b.dataset.tab));
  const p = $("#rightpanel"), handle = $("#rp-resize");
  const saved = +localStorage.getItem("camra.rpWidth");
  if (saved) p.style.width = saved + "px";
  handle.addEventListener("mousedown", e => {
    e.preventDefault();
    document.body.classList.add("resizing");
    const move = ev => { const w = Math.min(innerWidth - 420, Math.max(300, innerWidth - ev.clientX)); p.style.width = w + "px"; };
    const up = () => { document.body.classList.remove("resizing"); removeEventListener("mousemove", move); removeEventListener("mouseup", up); localStorage.setItem("camra.rpWidth", parseInt(p.style.width)); };
    addEventListener("mousemove", move); addEventListener("mouseup", up);
  });
}

/* ------------------------------------------------------------------ 11. voice dictation
   Live dictation: the words appear in the field while you speak. The audio is kept at 16 kHz mono;
   about every 0.6 s the current phrase is transcribed again with a fast pass and shown, and when you
   pause the phrase is transcribed once more with full accuracy and kept. The microphone can be chosen
   (Réglages → Dictée vocale, or right-click on the mic button). */
const DICT_RATE = 16000, DICT_MAX_SEC = 300, DICT_PAUSE = 0.7, DICT_MAX_SEG = 25, DICT_TICK = 300;
const Dict = { on: false, busy: false, ctx: null, stream: null, node: null, src: null, rate: 48000, t0: 0, viaKey: false, total: 0 };
const dictLive = () => localStorage.getItem("camra.dictLive") !== "0";

/* --- microphone choice. "" = the Windows default device. The label is kept too, because a device id can change
   when the mic is plugged into another USB port. */
const micPref = () => ({ id: localStorage.getItem("camra.dictMic") || "", label: localStorage.getItem("camra.dictMicLabel") || "" });
function setMicPref(id, label) {
  localStorage.setItem("camra.dictMic", id || "");
  localStorage.setItem("camra.dictMicLabel", id ? label || "" : "");
}
async function micList(askPermission) {
  const md = navigator.mediaDevices;
  if (!md?.enumerateDevices) return [];
  let mics = (await md.enumerateDevices()).filter(d => d.kind === "audioinput");
  // names are only given once the page has used a mic: open one for a moment to get them
  if (askPermission && mics.length && !mics.some(m => m.label)) {
    try { (await md.getUserMedia({ audio: true })).getTracks().forEach(t => t.stop()); } catch { }
    mics = (await md.enumerateDevices()).filter(d => d.kind === "audioinput");
  }
  // "default" and "communications" are aliases of a real device: the list shows the real ones only
  return mics.filter(m => m.deviceId && m.deviceId !== "default" && m.deviceId !== "communications")
    .map((m, i) => ({ id: m.deviceId, label: m.label || I18N.f("Micro {X}", i + 1) }));
}
async function micFind() {
  const p = micPref();
  if (!p.id) return null;
  const mics = await micList(false).catch(() => []);
  const m = mics.find(x => x.id === p.id) || (p.label && mics.find(x => x.label === p.label));
  if (m && m.id !== p.id) setMicPref(m.id, m.label);
  return m || { missing: true, label: p.label };
}
async function dictOpenStream() {
  const base = { channelCount: 1, echoCancellation: true, noiseSuppression: true, autoGainControl: true };
  const m = await micFind();
  if (m && m.missing) toast(I18N.f("Micro « {X} » introuvable : micro par défaut de Windows utilisé.", m.label || "?"));
  if (m && !m.missing) {
    try { return await navigator.mediaDevices.getUserMedia({ audio: { ...base, deviceId: { exact: m.id } } }); }
    catch (e) { if (e.name === "NotAllowedError") throw e; toast(I18N.f("Micro « {X} » inaccessible : micro par défaut de Windows utilisé.", m.label)); }
  }
  return navigator.mediaDevices.getUserMedia({ audio: base });
}
async function micMenu(x, y) {
  const mics = await micList(true).catch(() => []);
  const cur = (await micFind()) || { id: "" };
  const pick = async (id, label) => {
    setMicPref(id, label);
    toast(id ? I18N.f("Micro : {X}", label) : I18N.t("Micro : par défaut de Windows"));
    if (Dict.on) await dictSwitchStream();
    if (S.view === "settings" && setPage === "dictation") renderSettings();
  };
  showMenu(x, y, [
    { header: "Micro pour la dictée" },
    { label: "Par défaut de Windows", check: !cur.id || cur.missing, run: () => pick("", "") },
    ...mics.map(m => ({ label: m.label, check: m.id === cur.id, run: () => pick(m.id, m.label) })),
    "-",
    { label: "Réglages de la dictée…", run: () => { openSettings("dictation"); } },
  ], "up");
}

/* --- capture: 16 kHz buffer + a simple voice detector (adaptive noise floor) */
function dictReset() {
  Object.assign(Dict, { pcm: new Float32Array(DICT_RATE * 30), len: 0, pos: 0, next: 0, acc: 0, cnt: 0,
    segStart: 0, lastVoice: -1, segVoice: false, anyVoice: false, noise: 0.002,
    committed: "", partial: "", lastPartial: 0, job: null, pending: false, total: 0 });
}
function dictPush(d) {
  const ratio = Dict.rate / DICT_RATE;
  if (Dict.len + d.length / ratio + 2 > Dict.pcm.length) {
    const n = new Float32Array(Dict.pcm.length * 2); n.set(Dict.pcm.subarray(0, Dict.len)); Dict.pcm = n;
  }
  if (!Dict.next) Dict.next = ratio;
  for (let i = 0; i < d.length; i++) {
    Dict.acc += d[i]; Dict.cnt++; Dict.pos++;
    if (Dict.pos >= Dict.next) { Dict.pcm[Dict.len++] = Dict.acc / Dict.cnt; Dict.acc = 0; Dict.cnt = 0; Dict.next += ratio; }
  }
  Dict.total += d.length;
  let s = 0; for (let i = 0; i < d.length; i += 4) s += d[i] * d[i];
  const rms = Math.sqrt(s / (d.length / 4));
  // the floor follows the room noise: quickly down, slowly up
  Dict.noise = rms < Dict.noise ? Dict.noise * 0.8 + rms * 0.2 : Dict.noise * 0.995 + rms * 0.005;
  Dict.noise = Math.min(0.03, Math.max(0.0004, Dict.noise));
  if (rms > Math.max(0.006, Dict.noise * 2.5)) { Dict.lastVoice = Dict.len; Dict.segVoice = true; Dict.anyVoice = true; }
  return Math.min(1, rms * 5);
}
function dictBindStream() {
  Dict.ctx = new AudioContext();
  Dict.rate = Dict.ctx.sampleRate;
  Dict.next = 0; Dict.pos = 0; Dict.acc = 0; Dict.cnt = 0;
  Dict.src = Dict.ctx.createMediaStreamSource(Dict.stream);
  Dict.node = Dict.ctx.createScriptProcessor(4096, 1, 1);
  Dict.node.onaudioprocess = e => {
    if (!Dict.on) return;
    const lvl = dictPush(e.inputBuffer.getChannelData(0));
    Dict.levels && (Dict.levels.push(lvl), Dict.levels.length > 400 && Dict.levels.splice(0, 200));
    const btn = $("#btn-mic");
    btn && btn.style.setProperty("--lvl", lvl.toFixed(2));
    Dict.onLevel && Dict.onLevel(lvl);
    if (Dict.len / DICT_RATE > DICT_MAX_SEC) dictStop(false);
  };
  Dict.src.connect(Dict.node); Dict.node.connect(Dict.ctx.destination);
  const tr = Dict.stream.getAudioTracks()[0];
  if (tr) tr.onended = () => { if (Dict.on && Dict.stream?.getAudioTracks()[0] === tr) { toast("Le micro a été débranché.", "err"); dictStop(false); } };
}
function dictCloseStream() {
  try { Dict.src.disconnect(); Dict.node.disconnect(); } catch { }
  Dict.stream && Dict.stream.getTracks().forEach(t => { t.onended = null; t.stop(); });
  Dict.ctx && Dict.ctx.close().catch(() => {});
  Dict.stream = Dict.ctx = Dict.src = Dict.node = null;
}
async function dictSwitchStream() {
  try {
    const s = await dictOpenStream();
    if (!Dict.on) { s.getTracks().forEach(t => t.stop()); return; }
    dictCloseStream();
    Dict.stream = s;
    dictBindStream();
  } catch (e) { toast(I18N.t("Micro inaccessible :") + " " + e.message, "err"); }
}

/* --- where the text goes: the message field (default) or the test box of Réglages → Dictée vocale */
function dictText() {
  return [Dict.committed, Dict.partial].map(x => (x || "").trim()).filter(Boolean).join(" ");
}
function dictShow(final) {
  const text = dictText();
  if (Dict.target) { Dict.target.textContent = text || I18N.t("Parle…"); Dict.target.classList.toggle("live", !final); return; }
  const ta = $("#input");
  if (!ta || !Dict.base) return;
  const { before, after } = Dict.base;
  const ins = text ? (before && !/\s$/.test(before) ? " " : "") + text + (after && !/^\s/.test(after) ? " " : "") : "";
  ta.value = before + ins + after;
  const pos = before.length + ins.length;
  ta.setSelectionRange(pos, pos);
  ta.dispatchEvent(new Event("input"));
  ta.scrollTop = ta.scrollHeight;
}
function wavFrom(samples) {
  const buf = new ArrayBuffer(44 + samples.length * 2), v = new DataView(buf);
  const w = (p, s) => { for (let i = 0; i < s.length; i++) v.setUint8(p + i, s.charCodeAt(i)); };
  w(0, "RIFF"); v.setUint32(4, 36 + samples.length * 2, true); w(8, "WAVE"); w(12, "fmt ");
  v.setUint32(16, 16, true); v.setUint16(20, 1, true); v.setUint16(22, 1, true); v.setUint32(24, DICT_RATE, true);
  v.setUint32(28, DICT_RATE * 2, true); v.setUint16(32, 2, true); v.setUint16(34, 16, true); w(36, "data"); v.setUint32(40, samples.length * 2, true);
  const pcm = new Int16Array(buf, 44);
  for (let i = 0; i < samples.length; i++) { const s = Math.max(-1, Math.min(1, samples[i])); pcm[i] = s < 0 ? s * 0x8000 : s * 0x7fff; }
  return new Blob([buf], { type: "audio/wav" });
}
const blobToDataUrl = b => new Promise((res, rej) => { const r = new FileReader(); r.onload = () => res(r.result); r.onerror = rej; r.readAsDataURL(b); });
async function dictTranscribe(start, end, partial) {
  const wav = await blobToDataUrl(wavFrom(Dict.pcm.slice(start, end)));
  const r = await rpc("dictation.transcribe", { wav, partial, prompt: Dict.committed.slice(-200) });
  if (r.pending && !Dict.pending) { Dict.pending = true; }
  if (r.engine === "windows" && r.localError && !Dict.warned) { Dict.warned = true; toast(I18N.f("Transcription faite par Windows (Whisper : {X}).", r.localError), ""); }
  return (r.text || "").trim();
}
// one transcription at a time: either a live preview of the current phrase, or the final pass of a finished phrase
function dictStep() {
  if (!Dict.on || Dict.job || !dictLive()) return;
  const R = DICT_RATE, now = Dict.len, segLen = (now - Dict.segStart) / R;
  if (!Dict.segVoice) {
    if (segLen > 2) Dict.segStart = Math.max(Dict.segStart, now - Math.round(R * 0.3)); // drop silence, keep a short lead-in
    return;
  }
  const silence = (now - Math.max(Dict.lastVoice, Dict.segStart)) / R;
  if ((silence >= DICT_PAUSE && segLen > 1) || segLen >= DICT_MAX_SEG) {
    const start = Dict.segStart;
    Dict.segStart = now; Dict.segVoice = false; Dict.lastPartial = now;
    Dict.job = dictTranscribe(start, now, false)
      .then(t => { if (t) Dict.committed = (Dict.committed + " " + t).trim(); Dict.partial = ""; })
      .catch(e => toast(e.message, "err"))
      .finally(() => { Dict.job = null; if (Dict.on) dictShow(false); });
    return;
  }
  if (now - Dict.lastPartial < R * 0.5) return; // wait for more audio
  Dict.lastPartial = now;
  const seg = Dict.segStart;
  Dict.job = dictTranscribe(seg, now, true)
    .then(t => { if (Dict.on && seg === Dict.segStart) { Dict.partial = t; dictShow(false); } })
    .catch(() => {})
    .finally(() => { Dict.job = null; });
}

/* --- recording strip in the composer while dictating: live waveform, timer, what the keys do */
function dictBar(show) {
  cancelAnimationFrame(Dict.raf);
  $("#dict-bar")?.remove();
  Dict.levels = null;
  if (!show) return;
  const comp = $("#composer"), bar = comp && comp.querySelector(".composer-bar");
  if (!bar) return;
  const cv = h("canvas", { class: "dict-wave", height: "28" });
  const time = h("span", { class: "dict-time" }, "0:00");
  const state = h("span", { class: "dict-state" }, I18N.t("Écoute… Entrée pour envoyer, Échap pour annuler"));
  comp.insertBefore(h("div", { class: "dict-bar", id: "dict-bar" }, h("span", { class: "dict-dot" }), time, cv, state), bar);
  Dict.levels = [];
  const draw = () => {
    if (!Dict.levels) return;
    const w = cv.clientWidth, H = 28, dpr = devicePixelRatio || 1;
    if (cv.width !== Math.round(w * dpr)) { cv.width = Math.round(w * dpr); cv.height = Math.round(H * dpr); }
    const g = cv.getContext("2d");
    g.setTransform(dpr, 0, 0, dpr, 0, 0);
    g.clearRect(0, 0, w, H);
    g.fillStyle = getComputedStyle(cv).color;
    const step = 4, n = Math.floor(w / step), L = Dict.levels;
    for (let i = 0; i < n; i++) {
      const v = L[L.length - n + i] ?? 0;
      const bh = Math.max(2, Math.min(H, v * H * 1.6));
      g.fillRect(i * step, (H - bh) / 2, 2, bh);
    }
    const sec = Math.floor((Dict.len || 0) / DICT_RATE);
    time.textContent = Math.floor(sec / 60) + ":" + String(sec % 60).padStart(2, "0");
    Dict.raf = requestAnimationFrame(draw);
  };
  Dict.raf = requestAnimationFrame(draw);
}
function dictBarState(kind) {
  const b = $("#dict-bar");
  if (!b) return;
  b.classList.toggle("busy", kind === "busy");
  const st = b.querySelector(".dict-state");
  if (st && kind === "busy") st.textContent = I18N.t("Transcription…");
}

async function dictStart(viaKey, target) {
  if (Dict.on || Dict.busy) return;
  if (!target && (!$("#composer") || !$("#composer").offsetParent)) { closeSettings(); await wait(50); }
  dictReset();
  try {
    Dict.stream = await dictOpenStream();
  } catch (e) {
    toast(I18N.t("Micro inaccessible :") + " " + (e.name === "NotAllowedError" ? I18N.t("accès refusé (Paramètres Windows > Confidentialité > Microphone).") : e.message), "err");
    return;
  }
  Dict.target = target || null;
  Dict.on = true; Dict.t0 = Date.now(); Dict.viaKey = viaKey;
  dictBindStream();
  const ta = $("#input");
  if (!target && ta) {
    const s = ta.selectionStart ?? ta.value.length, e = ta.selectionEnd ?? ta.value.length;
    Dict.base = { before: ta.value.slice(0, s), after: ta.value.slice(e), orig: ta.value };
    ta.readOnly = true; // the field shows the live text: typing at the same time would be overwritten
  }
  Dict.timer = setInterval(dictStep, DICT_TICK);
  if (!target) dictBar(true);
  // load the Whisper model while the user starts speaking: the first live words come faster
  rpc("dictation.warmup").catch(() => {});
  const btn = $("#btn-mic");
  btn && btn.classList.add("rec");
  document.body.classList.add("dictating");
  playSound("pop");
  const eng = S.settings.dictationEngine || "auto";
  if ((eng === "auto" || eng === "local") && !Dict.modelOk) {
    rpc("dictation.engines").then(st => {
      if (st && st.local && !st.local.installed) toast(I18N.f("Premier usage : téléchargement du modèle de dictée ({X} Mo, une seule fois)…", st.local.sizeMb));
      else if (st && st.local) Dict.modelOk = true;
    }).catch(() => {});
  }
}
function dictRelease() {
  const ta = $("#input");
  if (ta) { ta.readOnly = false; if (!Dict.target) ta.focus(); }
}
async function dictStop(cancel) {
  if (!Dict.on) return;
  Dict.on = false;
  clearInterval(Dict.timer);
  const btn = $("#btn-mic");
  btn && btn.classList.remove("rec");
  document.body.classList.remove("dictating");
  dictCloseStream();
  dictBarState(cancel ? null : "busy");
  const restore = () => { if (!Dict.target && Dict.base) { const ta = $("#input"); if (ta) { ta.value = Dict.base.orig; ta.dispatchEvent(new Event("input")); } } };
  if (cancel) { restore(); dictBar(false); dictRelease(); return; }
  if (Dict.len / DICT_RATE < 0.5 && !Dict.committed) {
    restore(); dictBar(false); dictRelease();
    return toast("Enregistrement trop court — maintiens Ctrl+Shift+Espace ou clique sur le micro pour parler.");
  }
  Dict.busy = true;
  btn && btn.classList.add("busy");
  try {
    if (Dict.job) await Dict.job.catch(() => {});
    if (!dictLive() || !Dict.anyVoice) {
      // live preview off, or nothing loud enough for the detector: transcribe the whole recording once
      Dict.committed = await dictTranscribe(0, Dict.len, false);
    } else if (Dict.len - Dict.segStart > DICT_RATE * 0.2 && (Dict.segVoice || Dict.partial)) {
      const t = await dictTranscribe(Dict.segStart, Dict.len, false);
      if (t) Dict.committed = (Dict.committed + " " + t).trim();
    }
    Dict.partial = "";
    if (!Dict.committed) { restore(); toast("Je n'ai rien entendu. Parle plus près du micro ?"); }
    else {
      dictShow(true);
      if (!Dict.target && (Dict.sendAfter || localStorage.getItem("camra.dictSend") === "1")) { Dict.sendAfter = false; dictBar(false); dictRelease(); submit(); }
    }
  } catch (e) { toast(e.message, "err"); }
  Dict.busy = false;
  Dict.sendAfter = false;
  Dict.pcm = new Float32Array(0);
  dictBar(false);
  btn && btn.classList.remove("busy");
  dictRelease();
}
function dictToggle(viaKey) { Dict.on ? dictStop(false) : dictStart(viaKey); }
// window capture runs before the document-level shortcut handler: remember whether this keydown is an auto-repeat
window.addEventListener("keydown", e => { Dict.repeat = e.repeat; }, true);
ACTIONS.push({ id: "dictate", label: "Dictée vocale (maintenir ou appuyer)", def: "Ctrl+Shift+Space", run: () => { if (!Dict.repeat) dictToggle(true); } });
document.addEventListener("keyup", e => {
  // push-to-talk: releasing the shortcut after holding it > 0.6 s stops the recording
  if (Dict.on && Dict.viaKey && (e.key === " " || e.key === "Control" || e.key === "Shift") && Date.now() - Dict.t0 > 600) dictStop(false);
}, true);
window.addEventListener("keydown", e => {
  if (e.key === "Escape" && Dict.on) { e.stopPropagation(); dictStop(true); toast("Dictée annulée"); }
  // Enter while dictating: finish the transcription, then send (instead of sending half a sentence)
  if (e.key === "Enter" && !e.shiftKey && !e.isComposing && Dict.on && !Dict.target && e.target === $("#input")) {
    e.preventDefault(); e.stopPropagation(); Dict.sendAfter = true; dictStop(false);
  }
}, true);
document.addEventListener("click", e => {
  if (Dict.on && !Dict.target && e.target.closest && e.target.closest("#btn-send")) { e.preventDefault(); e.stopPropagation(); Dict.sendAfter = true; dictStop(false); }
}, true);
// right-click on the mic button: choose the microphone
document.addEventListener("contextmenu", e => {
  const b = e.target.closest && e.target.closest("#btn-mic");
  if (!b) return;
  e.preventDefault();
  const r = b.getBoundingClientRect();
  micMenu(r.left, r.top - 4);
});
// a mic plugged in or out: refresh the list on the dictation page
navigator.mediaDevices?.addEventListener?.("devicechange", () => { if (S.view === "settings" && setPage === "dictation" && !Dict.on) renderSettings(); });

// model download progress (first dictation, or the button in Settings → Dictée vocale)
on("dictation.progress", p => {
  const pct = Math.round(p * 100);
  const el = $("#dict-dl");
  if (el) el.textContent = pct >= 100 ? I18N.t("Modèle installé.") : I18N.f("Téléchargement… {X} %", pct);
  const btn = $("#btn-mic");
  if (btn) btn.title = pct >= 100 ? I18N.t("Dictée vocale (clic droit : choisir le micro)") : I18N.f("Téléchargement du modèle de dictée… {X} %", pct);
  if (pct >= 100) Dict.modelOk = true;
});

async function renderDictationPage(page) {
  const st = S.settings;
  const engines = await rpc("dictation.engines").catch(() => ({ windows: [] }));
  const mics = await micList(true).catch(() => []);
  const cur = await micFind();
  const micSel = sel(cur && !cur.missing ? cur.id : "", [["", "Par défaut de Windows"], ...mics.map(m => [m.id, m.label])], v => {
    const m = mics.find(x => x.id === v);
    setMicPref(v, m ? m.label : "");
  });
  const meter = h("div", { class: "dict-meter" }, h("i", {}));
  const test = h("button", { class: "btn" }, "Tester le micro");
  const out = h("div", { class: "dict-test" }, "");
  test.onclick = async () => {
    if (Dict.on) { await dictStop(false); return; }
    Dict.onLevel = l => { meter.firstChild.style.width = Math.round(l * 100) + "%"; };
    out.textContent = I18N.t("Parle…");
    test.textContent = I18N.t("Arrêter");
    await dictStart(false, out);
    const t = setInterval(() => { if (!Dict.on && !Dict.busy) { clearInterval(t); Dict.onLevel = null; meter.firstChild.style.width = "0"; test.textContent = I18N.t("Tester le micro"); } }, 200);
  };
  page.append(h("h2", {}, "Dictée vocale"), h("p", { class: "sub" }, "Parle au lieu de taper : clique sur le micro du champ de saisie, ou maintiens Ctrl+Shift+Espace pendant que tu parles (Échap pour annuler)."),
    h("div", { class: "card" },
      row("Micro", mics.length ? "Clic droit sur le bouton micro pour en changer rapidement." : "Aucun micro détecté. Branche-en un, la liste se met à jour toute seule.", micSel),
      row("Transcription en direct", "Affiche les mots pendant que tu parles, puis corrige la phrase à chaque pause. Désactivé : le texte arrive quand tu arrêtes.", sw(dictLive(), v => localStorage.setItem("camra.dictLive", v ? "1" : "0"))),
      row("Moteur de transcription", "Automatique : Whisper sur ton PC (gratuit, hors ligne, rien n'est envoyé), puis la reconnaissance vocale de Windows en secours.",
        sel(st.dictationEngine || "auto", [["auto", "Automatique"], ["local", "Whisper local uniquement"], ["windows", "Windows uniquement"]], v => { saveSettings({ dictationEngine: v }).then(renderSettings); })),
      row("Modèle Whisper", "Téléchargé une seule fois. « small » suffit pour le français ; « large-v3-turbo » est plus précis mais plus lent sur un petit PC.",
        sel(st.whisperModel || "small", (engines.local?.models || []).map(m => [m.id, m.label + (m.installed ? " ✓" : "")]), v => { Dict.modelOk = false; saveSettings({ whisperModel: v }).then(renderSettings); })),
      row("État du modèle", h("span", { id: "dict-dl" }, engines.local?.installed ? "Installé." : I18N.f("Pas encore téléchargé ({X} Mo).", engines.local?.sizeMb ?? "?")),
        engines.local?.installed ? h("span", {}) : (() => {
          const b = h("button", { class: "btn" }, "Télécharger maintenant");
          b.onclick = async () => { b.disabled = true; try { await rpc("dictation.download"); Dict.modelOk = true; renderSettings(); } catch (e) { toast(e.message, "err"); b.disabled = false; } };
          return b;
        })()),
      row("Langue parlée", "Par défaut : la langue de l'interface", sel(st.dictationLang || "", [["", "Langue de l'interface"], ...LANGS], v => saveSettings({ dictationLang: v }))),
      row("Envoyer automatiquement", "Envoie le message dès que la transcription est terminée", sw(localStorage.getItem("camra.dictSend") === "1", v => localStorage.setItem("camra.dictSend", v ? "1" : "0"))),
      row("Raccourci", "Modifiable dans Réglages → Raccourcis", h("kbd", {}, keyOf("dictate") || "—")),
      row("Reconnaissance Windows (secours)", engines.windows.length ? engines.windows.join(", ") : "Aucune langue installée : Paramètres > Heure et langue > Langue > options de la langue > Reconnaissance vocale.", h("span", {})),
      row("Essai", h("div", { style: "display:flex;flex-direction:column;gap:6px;min-width:0" }, meter, out), test)));
}

/* ------------------------------------------------------------------ 12. scheduled tasks */
let tasksCache = null;
on("tasks.updated", d => { tasksCache = d.tasks; if (S.view === "settings" && setPage === "tasks") renderSettings(); });
const KIND_LABEL = { daily: "Tous les jours", weekdays: "Du lundi au vendredi", interval: "Toutes les N heures" };
function taskWhen(t) { return t.kind === "interval" ? `Toutes les ${t.everyHours} h` : `${KIND_LABEL[t.kind] || t.kind} à ${t.time}`; }
function taskDialog(t) {
  return new Promise(res => {
    const ms = allModels();
    const v = t ? { ...t } : { id: "", name: "", prompt: "", cwd: curCwd(), model: S.settings.defaultModel, mode: "agent", kind: "daily", time: "08:00", everyHours: 4, enabled: true, autoApprove: false };
    const name = h("input", { type: "text", value: v.name, placeholder: "ex. Résumé des logs du matin" });
    const prompt = h("textarea", { placeholder: "Ce que l'agent doit faire à chaque exécution" }); prompt.value = v.prompt;
    const cwdLbl = h("span", { class: "muted", style: "font:12px var(--mono)" }, v.cwd || "Aucun dossier");
    const time = h("input", { type: "time", value: v.time, style: "width:120px" });
    const hours = h("input", { type: "number", min: "1", max: "168", value: v.everyHours, style: "width:90px" });
    const timeRow = h("div", { class: "field" }, h("label", {}, "Heure"), time);
    const hoursRow = h("div", { class: "field" }, h("label", {}, "Intervalle (heures)"), hours);
    const sync = () => { timeRow.style.display = v.kind === "interval" ? "none" : ""; hoursRow.style.display = v.kind === "interval" ? "" : "none"; };
    const auto = h("input", { type: "checkbox" }); auto.checked = !!v.autoApprove;
    let done = false;
    const finish = r => { if (done) return; done = true; close(); res(r); };
    const dlg = h("div", { class: "dialog", style: "width:min(640px,94vw)" }, h("h3", {}, t ? "Modifier la tâche" : "Nouvelle tâche programmée"),
      h("p", {}, "La tâche s'exécute pendant que CAMRA est ouvert (même réduit dans la zone de notification). Chaque exécution crée une conversation."),
      h("div", { class: "field" }, h("label", {}, "Nom"), name),
      h("div", { class: "field" }, h("label", {}, "Instructions"), prompt),
      h("div", { class: "field" }, h("label", {}, "Dossier du projet"), h("div", { style: "display:flex;gap:8px;align-items:center" }, cwdLbl,
        h("button", { class: "btn sm", onclick: async () => { const p = await rpc("dialog.folder", { initial: v.cwd || S.home }); if (p) { v.cwd = p; cwdLbl.textContent = p; } } }, "Choisir"))),
      h("div", { class: "field-row" },
        h("div", { class: "field" }, h("label", {}, "Modèle"), sel(v.model, ms.map(m => [m.id, `${m.name} (${m.family})`]), x => v.model = x)),
        h("div", { class: "field" }, h("label", {}, "Mode"), sel(v.mode, [["agent", "Agent"], ["plan", "Plan"], ["chat", "Chat"]], x => v.mode = x))),
      h("div", { class: "field-row" },
        h("div", { class: "field" }, h("label", {}, "Fréquence"), sel(v.kind, Object.entries(KIND_LABEL), x => { v.kind = x; sync(); })),
        timeRow, hoursRow),
      h("label", { class: "chk", style: "margin:6px 0 4px" }, auto, " Autoriser l'agent à écrire et lancer des commandes sans demander (sinon il attendra ton autorisation)"),
      h("div", { class: "btns" }, h("button", { class: "btn", onclick: () => finish(null) }, "Annuler"), h("button", { class: "btn primary", onclick: () => {
        if (!prompt.value.trim()) return toast("Écris les instructions de la tâche.", "err");
        finish({ ...v, name: name.value.trim() || prompt.value.trim().slice(0, 40), prompt: prompt.value.trim(), time: time.value || "08:00", everyHours: Math.max(1, parseInt(hours.value) || 4), autoApprove: auto.checked });
      } }, "Enregistrer")));
    sync();
    const close = modal(dlg, () => finish(null));
    setTimeout(() => name.focus(), 20);
  });
}
async function saveTasks(list) {
  try { const r = await rpc("tasks.save", { tasks: list }); tasksCache = r.tasks; } catch (e) { toast(e.message, "err"); }
  renderSettings();
}
async function renderTasksPage(page) {
  if (!tasksCache) { try { tasksCache = (await rpc("tasks.list")).tasks; } catch { tasksCache = []; } }
  const list = tasksCache.map(t => ({ ...t }));
  const strip = t => { const { next, ...rest } = t; return rest; };
  page.append(h("h2", {}, "Tâches programmées"), h("p", { class: "sub" }, "Fais travailler l'agent tout seul : un résumé chaque matin, une vérification toutes les 4 heures…"));
  if (!S.settings.closeToTray || !S.settings.autoStart) page.append(h("div", { class: "card", style: "padding:12px 16px;margin-bottom:12px;font-size:12.5px;color:var(--amber)" },
    "Les tâches ne tournent que si CAMRA est ouvert. Conseil : active « Fermer dans la zone de notification » (Préférences) et « Lancer au démarrage de Windows » (À propos)."));
  const card = h("div", { class: "card" });
  if (!list.length) card.append(h("div", { class: "row" }, h("div", { class: "lbl muted" }, "Aucune tâche.")));
  list.forEach((t, i) => {
    const next = t.next ? new Date(t.next).toLocaleString(I18N.locale, { weekday: "short", hour: "2-digit", minute: "2-digit", day: "numeric", month: "short" }) : "—";
    const last = t.lastRun ? timeAgo(t.lastRun) : "jamais";
    card.append(row(t.name, `${taskWhen(t)} · ${Models.pretty(t.model || S.settings.defaultModel)} · ${t.mode}${t.cwd ? " · " + baseName(t.cwd) : ""} — prochaine : ${t.enabled ? next : "désactivée"} · dernière : ${last}`,
      h("div", { style: "display:flex;gap:6px;align-items:center;flex-wrap:wrap;justify-content:flex-end" },
        t.lastSession && S.sessions.has(t.lastSession) ? h("button", { class: "btn sm", onclick: () => { closeSettings(true); activate(t.lastSession); } }, "Dernier résultat") : null,
        h("button", { class: "btn sm", onclick: async () => { try { const id = await rpc("tasks.run", { id: t.id }); toast("Tâche lancée", "ok"); closeSettings(true); if (!S.tabs.includes(id)) S.tabs.push(id); activate(id); } catch (e) { toast(e.message, "err"); } } }, "Lancer"),
        h("button", { class: "btn sm", onclick: async () => { const v = await taskDialog(t); if (v) { list[i] = v; saveTasks(list.map(strip)); } } }, "Modifier"),
        h("button", { class: "btn sm danger", onclick: async () => { if (await confirmDialog("Supprimer la tâche ?", t.name, "Supprimer")) { list.splice(i, 1); saveTasks(list.map(strip)); } } }, "Supprimer"),
        sw(t.enabled, v => { list[i].enabled = v; saveTasks(list.map(strip)); }))));
  });
  page.append(card, h("div", { style: "margin-top:12px;display:flex;gap:8px;flex-wrap:wrap" },
    h("button", { class: "btn primary", onclick: async () => { const v = await taskDialog(null); if (v) { delete v.id; saveTasks([...list.map(strip), v]); } } }, "+ Nouvelle tâche"),
    ...[["Résumé quotidien du projet", "Fais le point sur ce projet : modifications git depuis hier, TODO restants, problèmes évidents. Résume en 10 lignes maximum.", "daily"],
      ["Vérification des tests", "Lance les tests du projet. S'ils échouent, explique pourquoi et propose un correctif (sans l'appliquer).", "interval"]].map(([n, p, k]) =>
      h("button", { class: "btn", onclick: async () => { const v = await taskDialog({ id: "", name: I18N.t(n), prompt: I18N.t(p), cwd: curCwd(), model: S.settings.defaultModel, mode: "agent", kind: k, time: "08:30", everyHours: 4, enabled: true, autoApprove: false }); if (v) { delete v.id; saveTasks([...list.map(strip), v]); } } }, "Modèle : " + n))));
}

/* ------------------------------------------------------------------ 13. share a conversation */
// paper: for a PDF, on white sheets, with only the names of the attached files
function toHtml(s, paper) {
  const css = "body{font:15px/1.6 -apple-system,Segoe UI,sans-serif;max-width:820px;margin:40px auto;padding:0 20px;color:#1d1b26;background:#fff}h1{font-size:22px}.meta{color:#777;font-size:13px;margin-bottom:28px}.m{margin:18px 0;padding:14px 18px;border-radius:12px}.u{background:#f1eefc}.a{background:#fafafa;border:1px solid #eee}.who{font-size:12px;font-weight:600;color:#7c5cdb;margin-bottom:6px}pre{background:#16141d;color:#eee;padding:12px;border-radius:8px;overflow:auto}code{font-family:Consolas,monospace;font-size:13px}table{border-collapse:collapse}td,th{border:1px solid #ddd;padding:4px 8px}.codeblock .bar,.codeblock button{display:none}footer{margin:40px 0;color:#999;font-size:12px;text-align:center}"
    + (paper ? "@page{size:A4}body{max-width:none;margin:0;padding:0}pre{white-space:pre-wrap;overflow-wrap:anywhere;background:#f4f3f7;color:#1d1b26}.a{border:0;background:none;padding:0}.who{break-after:avoid}tr,li{break-inside:avoid}.cb-head{display:none}" : "");
  const parts = [`<!doctype html><html lang="${I18N.lang}"><head><meta charset="utf-8">${paper ? `<meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; img-src data:">` : ""}<meta name="viewport" content="width=device-width,initial-scale=1"><title>${esc(s.title)}</title><style>${css}</style></head><body>`,
    `<h1>${esc(s.title)}</h1><div class="meta">${esc(Models.pretty(s.model))} · ${new Date().toLocaleDateString(I18N.locale)}</div>`];
  for (const m of s.messages || []) {
    if (m.role === "user" && !m.shell) parts.push(`<div class="m u"><div class="who">Question</div>${paper ? questionHtml(m) : MD.render(msgText(m.content).replace(/\n\n\[Skill «[\s\S]*$/, ""))}</div>`);
    else if (m.role === "assistant" && m.content) parts.push(`<div class="m a"><div class="who">${esc(Models.pretty(m.model || s.model))}</div>${MD.render(msgText(m.content))}</div>`);
  }
  parts.push(`<footer>Conversation créée avec CAMRA — camra.fr</footer></body></html>`);
  return parts.join("\n");
}
/* Public link (camra.fr/s/?id=…) to the open conversation, or to one of its artifacts. One link each: sharing again updates it.
   Only questions and answers leave the PC with it: no tool call, result, reasoning or image; the site also removes the files and skills. */
function openShare(art) {
  if (!art?.code) art = null;   // the menus and the header button call this without an artifact (or with their click event)
  if (!S.cur) return toast("Ouvre une conversation à partager.");
  const s = S.cur, box = h("div", { style: "margin-top:12px" });
  const messages = () => (s.messages || []).filter(m => m && (m.role === "user" || m.role === "assistant")).map(m => ({
    role: m.role, model: m.model, error: m.error, shell: m.shell,
    content: Array.isArray(m.content) ? m.content.map(p => p?.type === "image_url" ? { type: "image_url" } : p) : m.content }));
  const publish = () => rpc("share.create", { id: s.id, ...(art ? { title: art.title, artifact: { id: art.id, type: art.type, code: art.code } } : { messages: messages() }) });
  const btn = (label, cls, run) => {
    const b = h("button", { class: cls }, label);
    b.onclick = async () => { b.disabled = true; try { await run(); } catch (e) { toast(e.message, "err"); b.disabled = false; } };
    return b;
  };
  const copy = url => { rpc("clipboard.set", { text: url }); toast("Lien copié ✓", "ok"); };
  const draw = async () => {
    let l;
    try { l = ((await rpc("share.list", { id: s.id })).shares || []).find(x => art ? x.kind === "artifact" && x.ref === art.id : x.kind === "conversation"); }
    catch (e) { box.replaceChildren(h("p", { style: "color:var(--err)" }, e.message)); return; }
    if (!l) return box.replaceChildren(btn("Créer un lien public", "btn primary", async () => { copy((await publish()).url); await draw(); }));
    const inp = h("input", { type: "text", value: l.url, readonly: true, onfocus: e => e.target.select() });
    box.replaceChildren(
      h("div", { class: "key-input" }, inp, h("button", { class: "btn primary", onclick: () => copy(l.url) }, "Copier"), h("button", { class: "btn", onclick: () => rpc("open.external", { url: l.url }) }, "Ouvrir ↗")),
      h("p", {}, I18N.f("Publié : {X} · vues : {X}", new Date(l.updated_at || l.created_at).toLocaleString(I18N.locale, { dateStyle: "medium", timeStyle: "short" }), l.views)),
      h("div", { style: "display:flex;gap:8px;flex-wrap:wrap" },
        btn("Mettre à jour", "btn", async () => { await publish(); toast("Le lien montre maintenant la dernière version.", "ok"); await draw(); }),
        btn("Ne plus partager", "btn danger", async () => { await rpc("share.delete", { id: l.id }); toast("Le lien ne fonctionne plus.", "ok"); await draw(); })));
  };
  box.append(h("p", {}, "Chargement…"));
  const dlg = h("div", { class: "dialog", style: "width:min(560px,94vw)" }, h("h3", {}, art ? "Partager l'artifact" : "Partager la conversation"),
    h("p", {}, art ? "Toute personne qui a le lien peut utiliser cet artifact et voir son code, sans la conversation. C'est la version affichée qui est publiée."
      : "Le lien public montre tes questions, les réponses et les artifacts (sans les fichiers joints, commandes ni résultats d'outils). Toute personne qui a le lien peut la lire."),
    h("p", {}, "Vérifie qu'il n'y a ni mot de passe, ni clé API, ni donnée personnelle."),
    box,
    art ? null : h("div", { style: "display:flex;gap:8px;flex-wrap:wrap;margin-top:16px" },
      h("button", { class: "btn", onclick: async () => { try { const p = await rpc("session.export", { id: s.id, markdown: toHtml(s), ext: "html" }); if (p) toast("Exporté : " + p, "ok"); } catch (e) { toast(e.message, "err"); } } }, "Exporter en page web"),
      h("button", { class: "btn", onclick: () => exportAs(s.id, "pdf") }, "Exporter en PDF"),
      h("button", { class: "btn", onclick: () => exportAs(s.id, "docx") }, "Exporter en Word"),
      h("button", { class: "btn", onclick: exportCurrent }, "Exporter en Markdown"),
      h("button", { class: "btn", onclick: () => { rpc("clipboard.set", { text: toMarkdown(s) }); toast("Conversation copiée en Markdown ✓", "ok"); } }, "Copier en Markdown")),
    h("div", { class: "btns" }, h("button", { class: "btn", onclick: () => close() }, "Fermer")));
  const close = modal(dlg);
  draw();
}

/* ------------------------------------------------------------------ 14. prompt templates on the home screen */
const TEMPLATES = [
  { i: "💻", t: "Expliquer du code", p: "Explique-moi simplement ce que fait ce code, ligne par ligne si besoin :\n\n«colle ton code ici»" },
  { i: "✉️", t: "Écrire un e-mail", p: "Écris un e-mail «professionnel / amical» à «destinataire» pour «objet de l'e-mail». Points à inclure : «…»" },
  { i: "🌍", t: "Traduire", p: "Traduis ce texte en «anglais», en gardant le ton et la mise en forme :\n\n«texte»" },
  { i: "📝", t: "Corriger un texte", p: "Corrige l'orthographe, la grammaire et le style de ce texte, puis liste les principales corrections :\n\n«texte»" },
  { i: "📄", t: "Résumer un document", p: "Résume ce document en 5 points clés, puis donne les 3 actions à retenir :\n\n«colle le texte ou joins le fichier avec @»" },
  { i: "⚙️", t: "Créer un script", p: "Écris un script «PowerShell / Python» qui «décris la tâche». Explique comment le lancer." },
  { i: "🐞", t: "Corriger un bug", p: "$fix Le problème : «décris le bug». Il se produit quand «…»." },
  { i: "💡", t: "Trouver des idées", p: "Donne-moi 10 idées originales pour «sujet», classées de la plus simple à la plus ambitieuse." },
];
function useTemplate(tp) {
  const ta = $("#input");
  if (!ta) return;
  const p = I18N.t(tp.p);
  ta.value = p;
  ta.dispatchEvent(new Event("input"));
  ta.focus();
  const i = p.indexOf("«"), j = p.indexOf("»", i);
  if (i >= 0 && j > i) ta.setSelectionRange(i, j + 1);
}
function renderTemplates() {
  const box = $("#home-templates");
  if (!box) return;
  box.innerHTML = "";
  if (S.settings.hideTemplates) return;
  const grid = h("div", { class: "tpl-grid" });
  for (const tp of TEMPLATES) grid.append(h("button", { class: "tpl", onclick: () => useTemplate(tp) }, h("span", { class: "i" }, tp.i), tp.t));
  grid.append(h("button", { class: "tpl alt", onclick: () => openCompare($("#input")?.value.trim()) }, h("span", { class: "i" }, "⚖️"), "Comparer des modèles"),
    h("button", { class: "tpl alt", onclick: () => openParallel($("#input")?.value.trim()) }, h("span", { class: "i" }, "⑂"), "Agents en parallèle"));
  box.append(grid);
}
const _renderHome = renderHome;
renderHome = function () { _renderHome(); renderTemplates(); renderInstallBanner(); };

/* ------------------------------------------------------------------ 15. installer */
let installState = null;
async function renderInstallBanner() {
  const box = $("#home-banner");
  if (!box) return;
  box.innerHTML = "";
  if (!installState) { try { installState = await rpc("install.status"); } catch { return; } }
  const st = installState;
  if (st.installed || st.dev || S.settings.installDismissed) return;
  box.append(h("div", { class: "install-banner" },
    h("div", {}, h("b", {}, st.installedElsewhere ? "Mettre à jour CAMRA installé sur ce PC ?" : "Installer CAMRA sur ce PC ?"),
      h("div", { class: "muted", style: "font-size:12.5px" }, "Raccourci dans le menu Démarrer, désinstallation depuis les Paramètres Windows, mises à jour automatiques. Sans droits administrateur.")),
    h("span", { class: "spacer" }),
    h("button", { class: "btn primary", onclick: () => doInstall(true) }, st.installedElsewhere ? "Mettre à jour" : "Installer"),
    h("button", { class: "btn ghost", onclick: () => { saveSettings({ installDismissed: true }); box.innerHTML = ""; } }, "Plus tard")));
}
async function doInstall(desktop) {
  try {
    toast("Installation…");
    await rpc("install.run", { desktop });
    installState = await rpc("install.status").catch(() => installState);
    toast("CAMRA est installé ✓", "ok");
    renderInstallBanner();
  } catch (e) { toast("Installation impossible : " + e.message, "err"); }
}

/* ------------------------------------------------------------------ settings pages, menus, commands */
const _renderSettings3 = window.renderSettings;
window.renderSettings = function () {
  if (!["usage", "tasks", "dictation"].includes(setPage)) {
    _renderSettings3();
    if (setPage === "about") aboutExtras();
    if (setPage === "preferences") prefExtras();
    return;
  }
  const body = $("#set-body");
  body.innerHTML = "";
  const page = h("div", { class: "set-page" });
  body.append(page);
  const done = () => { const q = $("#set-search").value.toLowerCase().trim(); if (q) $$(".row", page).forEach(r => r.classList.toggle("hidden", !r.textContent.toLowerCase().includes(q))); };
  (setPage === "usage" ? renderUsagePage(page) : setPage === "tasks" ? renderTasksPage(page) : renderDictationPage(page)).then(done);
};
async function aboutExtras() {
  const page = $("#set-body .set-page");
  if (!page) return;
  const st = await rpc("install.status").catch(() => null);
  if (!st || setPage !== "about") return;
  installState = st;
  page.append(h("h4", {}, "Installation"), h("div", { class: "card" },
    row(st.installed ? "Installé sur ce PC" : st.dev ? "Version de développement" : "Non installé", st.installed ? st.dir : "Installe CAMRA pour avoir un raccourci dans le menu Démarrer et une désinstallation propre.",
      st.installed ? h("button", { class: "btn", onclick: () => doInstall(true) }, "Créer un raccourci sur le Bureau") : h("button", { class: "btn primary", disabled: st.dev, onclick: () => doInstall(true) }, "Installer")),
    row("Lancer au démarrage de Windows", "CAMRA démarre réduit dans la zone de notification (utile pour les tâches programmées)",
      sw(st.autostart, async v => { try { const on = await rpc("install.autostart", { on: v }); S.settings.autoStart = on; } catch (e) { toast(e.message, "err"); } })),
    row("Désinstaller", "Paramètres Windows > Applications > CAMRA > Désinstaller", h("span", {}))));
}
function prefExtras() {
  const page = $("#set-body .set-page");
  if (!page) return;
  const cards = $$(".card", page);
  const last = cards[cards.length - 1];
  if (last) last.append(row("Modèles de demandes sur l'accueil", "Raccourcis « Expliquer du code », « Écrire un e-mail »… sous le champ de saisie", sw(!S.settings.hideTemplates, v => { saveSettings({ hideTemplates: !v }); renderTemplates(); })),
    row("Outils web pour l'agent", "Recherche web et lecture de pages en modes Agent et Plan", sw(S.settings.webTools, v => saveSettings({ webTools: v }))),
    row("Demander avant d'aller sur le web", "Pour chaque recherche aussi. L'ouverture d'une page est déjà demandée, une fois par site.", sw(S.settings.webApproval, v => saveSettings({ webApproval: v }))));
}

const _appMenu = appMenu;
appMenu = function () {
  const items = _appMenu();
  const file = items.find(x => x && x.label === "Fichier");
  if (file) file.sub.splice(3, 0,
    { label: "Comparer des modèles…", run: () => openCompare() },
    { label: "Agents en parallèle…", run: () => openParallel() },
    { label: "Partager la conversation…", disabled: !S.cur, run: openShare },
    { label: "Règles du projet (CAMRA.md)…", run: editRules });
  const go = items.find(x => x && x.label === "Aller à");
  if (go) go.sub.splice(3, 0,
    { label: "Consommation", run: () => openSettings("usage") },
    { label: "Tâches programmées", run: () => openSettings("tasks") },
    { label: "Panneau Git", run: () => { toggleRightPanel(true); setRpTab("git"); } },
    { label: "Aperçu web", run: () => { toggleRightPanel(true); setRpTab("preview"); } });
  const edit = items.find(x => x && x.label === "Édition");
  if (edit) edit.sub.push("-", { label: "Dictée vocale", key: keyOf("dictate"), run: () => dictToggle(false) });
  return items;
};

COMMANDS.push(
  { n: "/plan", d: "Passer en mode Plan (explore et propose, sans modifier)" },
  { n: "/rules", d: "Modifier les règles du projet (CAMRA.md)" },
  { n: "/init", d: "Demander à l'agent d'écrire le CAMRA.md du projet" },
  { n: "/compare", d: "Comparer des modèles sur une même question" },
  { n: "/parallel", d: "Lancer plusieurs agents en parallèle (git worktrees)" },
  { n: "/share", d: "Partager ou exporter la conversation" },
  { n: "/usage", d: "Tableau de consommation" },
  { n: "/tasks", d: "Tâches programmées" },
  { n: "/git", d: "Panneau Git (statut, diff, commit)" },
  { n: "/preview", d: "Aperçu d'un site local" },
);
const _runCommand = runCommand;
runCommand = async function (cmd, arg) {
  switch (cmd) {
    case "/plan": return setMode("plan");
    case "/rules": return editRules();
    case "/init": return initRules();
    case "/compare": return openCompare(arg);
    case "/parallel": return openParallel(arg);
    case "/share": return openShare();
    case "/usage": return openSettings("usage");
    case "/tasks": return openSettings("tasks");
    case "/git": toggleRightPanel(true); return setRpTab("git");
    case "/preview": toggleRightPanel(true); return setRpTab("preview");
    default: return _runCommand(cmd, arg);
  }
};

/* ------------------------------------------------------------------ boot */
const _init3 = init;
init = async function () {
  await _init3();
  bindRightPanel();
  $("#cmp-back").onclick = () => closeSettings();
  $("#cmp-run").onclick = runCompare;
  $("#cmp-stop").onclick = () => CMP.runId && rpc("compare.stop", { runId: CMP.runId });
  $("#cmp-text").addEventListener("keydown", e => { if (e.key === "Enter" && (e.ctrlKey || !e.shiftKey)) { e.preventDefault(); runCompare(); } });
  document.addEventListener("click", e => { if (e.target.closest("#btn-mic")) { e.preventDefault(); dictToggle(false); } });
  if (S.view === "home") { renderTemplates(); renderInstallBanner(); }
};
