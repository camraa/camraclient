"use strict";
/* CAMRA Client — v0.2 modules: menu bar, skills/extensions, panels, terminal, status bar,
   background activity, inbox layout, @/$ autocomplete, effort picker, notifications & sounds,
   editable shortcuts, full settings, export, updates. Loaded after app.js and overrides some of its functions. */

/* ------------------------------------------------------------------ small helpers */
const SKILL_NAME = /^[a-z0-9][a-z0-9_-]{0,39}$/i;
const fmtTok = n => (n || 0) >= 1e6 ? fixed(n / 1e6, 2) + " M" : (n || 0) >= 1e3 ? fixed(n / 1e3, 1) + " k" : String(Math.round(n || 0));
const curCwd = () => (S.cur ? S.cur.cwd : S.draft.cwd) || "";
const isInbox = () => S.settings.layout === "inbox";
S.procs = new Map();          // background processes {id, command, cwd, sessionId, source, start}
S.waiting = new Set();        // sessions waiting for an approval
S.update = null;              // update.check result
S.mcp = [];                   // mcp.status
S.integrations = null;

const BUILTIN_SKILLS = [
  { name: "review", description: "Relecture de code : bugs, sécurité, lisibilité", content: "Fais une revue de code rigoureuse des fichiers concernés. Classe les problèmes par gravité (bloquant, important, mineur), explique chaque problème en une phrase et propose un correctif précis. Ne modifie rien sans me demander.", builtin: true },
  { name: "tests", description: "Écrire des tests pour le code ciblé", content: "Écris des tests automatisés pour le code ciblé en suivant le framework de test déjà utilisé dans le projet. Couvre les cas normaux, les cas limites et les erreurs. Lance les tests et corrige jusqu'à ce qu'ils passent.", builtin: true },
  { name: "explain", description: "Expliquer simplement un fichier ou un concept", content: "Explique clairement et simplement, avec un exemple concret, comme à un développeur qui découvre ce code. Termine par un résumé en 3 points.", builtin: true },
  { name: "commit", description: "Préparer un message de commit", content: "Regarde les modifications en cours (git status, git diff) et propose un message de commit concis au format conventionnel (feat:, fix:, refactor:…), avec un corps qui explique le pourquoi. Ne commite pas sans mon accord.", builtin: true },
  { name: "fix", description: "Trouver et corriger un bug", content: "Reproduis le problème, trouve la cause racine (pas seulement le symptôme), corrige-la avec le changement le plus petit possible, puis vérifie que c'est réglé.", builtin: true },
];
let allSkills = () => {   // app9.js adds the skills of the camra.fr account
  const user = S.settings.skills || [];
  const names = new Set(user.map(s => s.name.toLowerCase()));
  return [...user, ...BUILTIN_SKILLS.filter(b => !names.has(b.name)).map(b => ({ ...b, description: I18N.t(b.description), content: I18N.t(b.content) }))];
};

/* ------------------------------------------------------------------ view switching (adds "extensions") */
showView = function (v) {
  S.view = v;
  for (const id of ["home", "chat", "settings", "extensions"]) $("#" + id).classList.toggle("hidden", id !== v);
};
const _closeSettings = closeSettings;
closeSettings = function (silent) {
  if (S.view === "extensions") {
    showView(S.prevView === "chat" && S.cur ? "chat" : "home");
    if (!silent) { mountComposer(S.cur ? "chat" : "home"); if (!S.cur) renderHome(); updateComposer(); }
    return;
  }
  return _closeSettings(silent);
};

/* ------------------------------------------------------------------ appearance */
const _applyAppearance = applyAppearance;
applyAppearance = function () {
  _applyAppearance();
  const st = S.settings, root = document.documentElement.style, b = document.body.classList;
  b.toggle("layout-inbox", isInbox());
  if (isInbox()) $("#sidebar").classList.remove("hidden");
  b.toggle("no-statusbar", st.showStatusBar === false);
  st.uiFont ? root.setProperty("--ui-font", st.uiFont + ", var(--font)") : root.removeProperty("--ui-font");
  st.codeFont ? root.setProperty("--code-font", st.codeFont + ", var(--mono)") : root.removeProperty("--code-font");
  const rm = st.reduceMotion === "on" || (st.reduceMotion !== "off" && matchMedia("(prefers-reduced-motion: reduce)").matches);
  b.toggle("reduce-motion", rm);
  if (rm) Bg.mode = "none";
  if (typeof I18N !== "undefined") I18N.set(st.language || "fr");
  updateStatus();
};

/* ------------------------------------------------------------------ sidebar: status dots + inbox */
const _renderSidebar = renderSidebar;
function sessionState(id) {
  if (S.waiting.has(id)) return "ask";
  if (S.running.has(id)) return "run";
  const s = S.sessions.get(id);
  return s && s.unread && S.active !== id ? "unread" : "";
}
renderSidebar = function () {
  if (!isInbox()) {
    _renderSidebar();
    $$("#side-list .side-item").forEach(el => el.classList.remove("v2"));
    return;
  }
  const sb = $("#sidebar");
  if (sb.classList.contains("hidden")) return;
  const q = $("#side-filter").value.toLowerCase();
  const arch = $("#side-archived").checked;
  const list = $("#side-list");
  list.innerHTML = "";
  const items = sideItems(q, arch);
  const groups = [["ask", "Attend ta réponse"], ["run", "En cours"], ["unread", "Non lues"], ["", "Boîte de réception"]];
  for (const [state, label] of groups) {
    const g = items.filter(s => sessionState(s.id) === state);
    if (!g.length) continue;
    list.append(h("div", { class: "side-group" }, `${label} · ${g.length}`));
    for (const s of g) {
      const el = h("div", { class: "side-item" + (S.active === s.id ? " active" : "") },
        h("div", { class: "row1" }, state ? h("span", { class: "inbox-state " + state }) : null, h("div", { class: "t" }, s.title)),
        h("div", { class: "m" }, `${Models.pretty(s.model)}${s.cwd ? " · " + baseName(s.cwd) : ""} · ${timeAgo(s.updatedAt)}`));
      el.onclick = () => activate(s.id);
      el.oncontextmenu = e => { e.preventDefault(); sessionMenu(s.id, e.clientX, e.clientY); };
      list.append(el, ...sideExtras(el, s));
    }
  }
  if (!items.length) list.append(h("div", { class: "empty" }, arch ? "Aucune conversation archivée" : "Aucune conversation"));
};

/* clear unread when a conversation is opened */
const _activate = activate;
activate = async function (id) {
  await _activate(id);
  const s = S.sessions.get(id);
  if (s && s.unread) { s.unread = false; rpc("session.update", { id, unread: false }).then(sum => { S.sessions.set(id, sum); renderSidebar(); }).catch(() => {}); }
  renderActivity(); updateStatus();
  if (!$("#rightpanel").classList.contains("hidden")) renderChanges();
};

/* ------------------------------------------------------------------ composer: effort picker, activity, @ and $ */
const _updateComposer = updateComposer;
updateComposer = function () {
  _updateComposer();
  if (!$("#composer")) return;
  $("#pick-mode-label").textContent = ctxMode() === "agent" ? "Agent" : "Chat";
  const eff = ctxEffort() || "default";
  $("#pick-effort-label").textContent = effortLabel(eff);
  $("#pick-effort").classList.toggle("on", eff !== "default");
  updateStatus();
};
const effortItems = () => {
  const eff = ctxEffort() || "default";
  return ["default", "low", "medium", "high"].map(e => ({ label: effortLabel(e), check: eff === e, key: { default: "", low: "low", medium: "medium", high: "high" }[e], run: () => setMode(null, e) }));
};

const _mountComposer = mountComposer;
mountComposer = function (where) {
  _mountComposer(where);
  const c = $("#composer");
  if (c && !c.dataset.v2) { c.dataset.v2 = "1"; enhanceComposer(c); }
  renderActivity();
};

function enhanceComposer(c) {
  const ta = $("#input", c), pop = $("#mention-pop", c);
  $("#pick-effort", c).onclick = e => {
    const r = e.currentTarget.getBoundingClientRect();
    showMenu(r.left, r.top, [{ header: "Effort de raisonnement" }, ...effortItems()], "up");
  };
  let items = [], selIdx = 0, tok = null, seq = 0;
  const close = () => { pop.classList.add("hidden"); items = []; tok = null; };
  const current = () => {
    const before = ta.value.slice(0, ta.selectionStart);
    const m = before.match(/(^|\s)([@$])([^\s@$]*)$/);
    return m ? { kind: m[2], q: m[3], start: before.length - m[3].length - 1, end: ta.selectionStart } : null;
  };
  const render = () => {
    pop.innerHTML = "";
    if (!items.length) {
      if (tok && tok.kind === "@" && !curCwd()) { pop.append(h("div", { class: "mh" }, "Choisis d'abord un dossier de projet pour mentionner des fichiers.")); pop.classList.remove("hidden"); return; }
      return pop.classList.add("hidden");
    }
    pop.append(h("div", { class: "mh" }, tok.kind === "@" ? "Fichiers du projet" : "Skills"));
    items.forEach((it, i) => {
      const el = h("div", { class: "mention-item" + (i === selIdx ? " sel" : "") }, h("span", { class: "n" }, it.label), it.desc ? h("span", { class: "d" }, it.desc) : null);
      el.onmousedown = e => { e.preventDefault(); pick(i); };
      pop.append(el);
    });
    pop.classList.remove("hidden");
    pop.querySelector(".sel")?.scrollIntoView({ block: "nearest" });
  };
  const pick = i => {
    const it = items[i], t = tok;
    if (!it || !t) return;
    const ins = t.kind + it.value + " ";
    ta.value = ta.value.slice(0, t.start) + ins + ta.value.slice(t.end);
    const pos = t.start + ins.length;
    ta.setSelectionRange(pos, pos);
    close();
    ta.dispatchEvent(new Event("input"));
    ta.focus();
  };
  const refresh = async () => {
    tok = current();
    if (!tok) return close();
    const my = ++seq;
    if (tok.kind === "$") {
      const q = tok.q.toLowerCase();
      items = allSkills().filter(s => !q || s.name.toLowerCase().includes(q)).map(s => ({ label: "$" + s.name, value: s.name, desc: s.description }));
    } else {
      const cwd = curCwd();
      if (!cwd) { items = []; return render(); }
      try {
        const r = await rpc("files.list", { cwd, query: tok.q });
        if (my !== seq) return;
        items = (r || []).map(p => ({ label: p, value: p.includes(" ") ? `"${p}"` : p }));
      } catch { items = []; }
    }
    selIdx = 0;
    render();
  };
  let timer = 0;
  ta.addEventListener("input", () => { clearTimeout(timer); timer = setTimeout(refresh, 90); });
  ta.addEventListener("click", () => { clearTimeout(timer); timer = setTimeout(refresh, 90); });
  ta.addEventListener("blur", () => setTimeout(close, 150));
  c.addEventListener("keydown", e => {
    if (e.target !== ta || pop.classList.contains("hidden") || !items.length) return;
    if (e.key === "ArrowDown") { selIdx = (selIdx + 1) % items.length; render(); }
    else if (e.key === "ArrowUp") { selIdx = (selIdx - 1 + items.length) % items.length; render(); }
    else if (e.key === "Tab" || (e.key === "Enter" && !e.shiftKey)) pick(selIdx);
    else if (e.key === "Escape") close();
    else return;
    e.preventDefault(); e.stopPropagation();
  }, true);
}

/* expand @file mentions and $skills on submit */
const _submit = submit;
submit = async function () {
  const ta = $("#input");
  const text = ta.value;
  if (!text.trim() || /^\s*[!/]/.test(text)) return _submit();
  const skills = allSkills();
  const used = [];
  text.replace(/(^|\s)\$([a-z0-9_-]+)/gi, (m, p, name) => { const s = skills.find(x => x.name.toLowerCase() === name.toLowerCase()); if (s && s.content && !used.includes(s)) used.push(s); return m; });
  const paths = [];
  text.replace(/(^|\s)@(?:"([^"]+)"|([^\s"]+))/g, (m, p, q, b) => { const v = q || b; if (v && !paths.includes(v)) paths.push(v); return m; });
  const cwd = curCwd();
  if (paths.length && cwd) {
    try {
      const got = await rpc("files.read", { cwd, paths });
      for (const p of paths) if (got[p] && !S.attachments.some(a => a.path === p)) S.attachments.push({ name: baseName(p), path: p, text: got[p] });
    } catch (e) { toast(e.message, "err"); }
  }
  if (used.length)
    ta.value = text + "\n\n" + used.map(s => `[Skill « ${s.name} »]\n${s.content}`).join("\n\n");
  return _submit();
};

/* ------------------------------------------------------------------ background activity */
function renderActivity() {
  const box = $("#activity");
  if (!box) return;
  box.innerHTML = "";
  const now = Date.now();
  for (const p of S.procs.values()) {
    const sec = Math.max(0, Math.round((now - p.start) / 1000));
    const el = h("div", { class: "act", title: `${p.command}\n${p.cwd || ""}` },
      h("span", { class: "spin" }),
      h("span", { class: "c" }, p.command),
      h("span", { class: "e" }, sec < 60 ? sec + " s" : Math.floor(sec / 60) + " min " + (sec % 60) + " s"),
      h("button", { title: "Arrêter", html: ICON_X, onclick: () => rpc("proc.kill", { id: p.id }).catch(e => toast(e.message, "err")) }));
    box.append(el);
  }
  updateStatus();
}
on("proc.start", d => { S.procs.set(d.id, d); renderActivity(); });
on("proc.end", d => { S.procs.delete(d.id); renderActivity(); });
setInterval(() => { if (S.procs.size) renderActivity(); }, 1000);

/* ------------------------------------------------------------------ status bar */
function updateStatus() {
  if (!$("#statusbar")) return;
  const all = [...S.sessions.values()].filter(s => !s.archived && !s.private);
  const run = S.running.size, wait = S.waiting.size;
  $("#sb-sessions").textContent = I18N.f("{X} conversation{s}", all.length) + (run ? " · " + I18N.f("{X} en cours", run) : "") + (wait ? " · " + I18N.f("{X} en attente", wait) : "");
  const act = $("#sb-activity");
  act.classList.toggle("hidden", !S.procs.size);
  act.textContent = `● ${S.procs.size} processus en arrière-plan`;
  const cost = Models.costOf(S.cur);
  $("#sb-cost").textContent = cost >= 1 ? `≈ ${fmtTok(cost)} tokens de solde` : "";
  $("#sb-cost").title = "Consommation estimée de cette conversation (tokens × multiplicateur du modèle)";
  const ci = ctxInfo();
  $("#sb-ctx").textContent = ci && ci.tok ? `Contexte ${ci.pct}%` : "";
  $("#sb-ctx").title = ci ? `${ci.tok} / ${S.settings.contextLimit || 200000} tokens` : "";
  const m = ctxModel();
  $("#sb-model-name").textContent = m ? `${Models.pretty(m)}${(ctxEffort() || "default") !== "default" ? " · " + effortLabel(ctxEffort()) : ""}` : "";
  $("#sb-model .dot").style.background = S.settings.hasKey ? "var(--ok)" : "var(--err)";
  const up = $("#sb-update");
  up.classList.toggle("hidden", !(S.update && S.update.available && !S.update.failed));
  if (S.update && S.update.available) up.textContent = `⬆ Mise à jour ${S.update.latest}`;
  $("#sb-terminal").classList.toggle("on", !$("#terminal").classList.contains("hidden"));
}
on("session.updated", () => updateStatus());
on("msg.append", () => updateStatus());
on("turn.end", d => {
  if (S.cur && S.cur.id === d.sessionId) { S.cur.promptTokens = d.promptTokens; S.cur.completionTokens = d.completionTokens; updateStatus(); }
});
$("#sb-cost").onclick = () => openSettings("usage");
$("#balance-topup").onclick = () => site("packs");

/* ------------------------------------------------------------------ terminal panel */
const Term = { history: [], hi: 0, cwd: "", busy: false };
function termCwd() { return Term.cwd || curCwd() || S.home || ""; }
function toggleTerminal(force) {
  const t = $("#terminal");
  const show = force != null ? force : t.classList.contains("hidden");
  t.classList.toggle("hidden", !show);
  if (show) { $("#term-cwd").textContent = termCwd(); setTimeout(() => $("#term-input").focus(), 20); }
  if (S.settings.terminalOpen !== show) saveSettings({ terminalOpen: show });
  updateStatus();
}
function termPrint(text, cls) {
  const out = $("#term-out");
  out.append(cls ? h("span", { class: cls }, text) : document.createTextNode(text));
  if (out.textContent.length > 400000) out.textContent = out.textContent.slice(-300000);
  out.scrollTop = out.scrollHeight;
}
async function termRun(cmd) {
  cmd = cmd.trim();
  if (!cmd) return;
  Term.history.push(cmd); Term.hi = Term.history.length;
  if (/^(cls|clear)$/i.test(cmd)) { $("#term-out").textContent = ""; return; }
  const cwd = termCwd();
  termPrint(`PS ${cwd}> ${cmd}\n`, "cmd");
  const cd = cmd.match(/^(?:cd|set-location|sl|chdir)\s+(.+)$/i);
  Term.busy = true;
  try {
    if (cd) {
      const r = await rpc("terminal.run", { cwd, command: `Set-Location -LiteralPath ${JSON.stringify(cd[1].replace(/^["']|["']$/g, ""))}; (Get-Location).Path` });
      const lines = String(r || "").split(/\r?\n/).map(l => l.trim()).filter(Boolean);
      const line = lines.reverse().find(l => /^[a-zA-Z]:\\/.test(l) || l.startsWith("\\\\")) || "";
      if (line) { Term.cwd = line; $("#term-cwd").textContent = line; }
      else termPrint(String(r) + "\n");
    } else {
      const r = await rpc("terminal.run", { cwd, command: cmd });
      termPrint(String(r == null ? "" : r).replace(/\s+$/, "").replace(/\n?\[code de sortie 0\]$/, "") + "\n");
    }
  } catch (e) { termPrint(e.message + "\n"); }
  Term.busy = false;
}
function bindTerminal() {
  const inp = $("#term-input");
  inp.addEventListener("keydown", e => {
    if (e.key === "Enter") { const v = inp.value; inp.value = ""; termRun(v); }
    else if (e.key === "ArrowUp") { e.preventDefault(); Term.hi = Math.max(0, Term.hi - 1); inp.value = Term.history[Term.hi] || ""; }
    else if (e.key === "ArrowDown") { e.preventDefault(); Term.hi = Math.min(Term.history.length, Term.hi + 1); inp.value = Term.history[Term.hi] || ""; }
    else if (e.key === "Escape") toggleTerminal(false);
  });
  $("#term-close").onclick = () => toggleTerminal(false);
  $("#term-clear").onclick = () => { $("#term-out").textContent = ""; };
  $("#term-wt").onclick = () => rpc("terminal.open", { cwd: termCwd() });
  $("#term-cd").onclick = async () => {
    const p = await rpc("dialog.folder", { initial: termCwd() });
    if (p) { Term.cwd = p; $("#term-cwd").textContent = p; }
  };
  $("#sb-terminal").onclick = () => toggleTerminal();
}

/* ------------------------------------------------------------------ right panel: files & changes */
function toggleRightPanel(force) {
  const p = $("#rightpanel");
  const show = force != null ? force : p.classList.contains("hidden");
  p.classList.toggle("hidden", !show);
  if (show) renderChanges();
}
function lineDiff(a, b) {
  const A = a.split(/\r?\n/), B = b.split(/\r?\n/);
  let s = 0; while (s < A.length && s < B.length && A[s] === B[s]) s++;
  let ea = A.length, eb = B.length;
  while (ea > s && eb > s && A[ea - 1] === B[eb - 1]) { ea--; eb--; }
  const a2 = A.slice(s, ea), b2 = B.slice(s, eb);
  const out = [];
  for (let i = 0; i < s; i++) out.push([" ", A[i]]);
  if (a2.length * b2.length > 4e6) { a2.forEach(x => out.push(["-", x])); b2.forEach(x => out.push(["+", x])); }
  else {
    const n = a2.length, m = b2.length;
    const dp = Array.from({ length: n + 1 }, () => new Uint32Array(m + 1));
    for (let i = n - 1; i >= 0; i--) for (let j = m - 1; j >= 0; j--) dp[i][j] = a2[i] === b2[j] ? dp[i + 1][j + 1] + 1 : Math.max(dp[i + 1][j], dp[i][j + 1]);
    let i = 0, j = 0;
    while (i < n && j < m) {
      if (a2[i] === b2[j]) { out.push([" ", a2[i]]); i++; j++; }
      else if (dp[i + 1][j] >= dp[i][j + 1]) out.push(["-", a2[i++]]);
      else out.push(["+", b2[j++]]);
    }
    while (i < n) out.push(["-", a2[i++]]);
    while (j < m) out.push(["+", b2[j++]]);
  }
  for (let i = ea; i < A.length; i++) out.push([" ", A[i]]);
  return out;
}
function renderDiff(d) {
  const lines = lineDiff(d.existed ? d.before : "", d.after);
  const pre = h("div", { class: "diff" });
  const keep = new Uint8Array(lines.length);
  lines.forEach((l, i) => { if (l[0] !== " ") for (let k = Math.max(0, i - 3); k <= Math.min(lines.length - 1, i + 3); k++) keep[k] = 1; });
  let skipped = 0, add = 0, del = 0;
  lines.forEach((l, i) => {
    if (l[0] === "+") add++; if (l[0] === "-") del++;
    if (!keep[i]) { skipped++; return; }
    if (skipped) { pre.append(h("div", { class: "gap" }, `⋯ ${skipped} lignes inchangées`)); skipped = 0; }
    pre.append(h("div", { class: l[0] === "+" ? "add" : l[0] === "-" ? "del" : "ctx" }, l[0] + " " + l[1]));
  });
  if (skipped) pre.append(h("div", { class: "gap" }, `⋯ ${skipped} lignes inchangées`));
  if (!add && !del) pre.append(h("div", { class: "gap" }, "Aucune différence"));
  return { el: pre, add, del };
}
async function renderChanges() {
  const body = $("#rp-body");
  if (!body || $("#rightpanel").classList.contains("hidden")) return;
  body.innerHTML = "";
  if (!S.cur) { body.append(h("div", { class: "empty" }, "Ouvre une conversation pour voir les fichiers modifiés par l'agent.")); return; }
  let list = [];
  try { list = await rpc("changes.list", { id: S.cur.id }) || []; } catch (e) { body.append(h("div", { class: "empty" }, e.message)); return; }
  if (rpTab !== "changes") return;   // another tab was opened meanwhile
  body.innerHTML = "";
  if (!list.length) { body.append(h("div", { class: "empty" }, "L'agent n'a encore modifié aucun fichier dans cette conversation.")); return; }
  const active = list.filter(c => !c.reverted);
  body.append(h("div", { class: "mh", style: "padding:4px 4px 10px;color:var(--muted);font-size:12px" },
    `${new Set(active.map(c => c.path)).size} fichier(s) modifié(s) · ${active.length} modification(s)`));
  for (const c of [...list].reverse()) {
    const rel = S.cur.cwd && c.path.toLowerCase().startsWith(S.cur.cwd.toLowerCase()) ? c.path.slice(S.cur.cwd.length).replace(/^[\\/]/, "") : c.path;
    const stat = h("span", { class: "stat" });
    const card = h("div", { class: "chg" + (c.reverted ? " rev" : "") });
    const head = h("div", { class: "chg-h", title: c.path },
      h("span", { class: "t" }, c.from ? "déplacé" : c.existed ? (c.tool === "edit_file" ? "modifié" : "réécrit") : "créé"),
      h("span", { class: "p" }, rel), stat, h("span", { class: "muted", style: "font-size:11px" }, timeAgo(c.ts)));
    let open = false, box = null;
    head.onclick = async () => {
      open = !open;
      if (!open) { box?.remove(); box = null; return; }
      box = h("div", {});
      card.append(box);
      try {
        const d = await rpc("changes.diff", { id: S.cur.id, changeId: c.id });
        const r = d.from ? { add: 0, del: 0, el: h("div", { class: "diff raw" }, h("div", { class: "del" }, "- " + d.from), h("div", { class: "add" }, "+ " + d.path)) } : renderDiff(d);
        if (!d.from) stat.innerHTML = `<span class="a">+${r.add}</span> <span class="d">−${r.del}</span>`;
        box.append(r.el, h("div", { class: "chg-actions" },
          h("button", { class: "btn sm", onclick: () => historyOpen({ conversation: S.cur.id, id: c.id }, false) }, "Ouvrir"),
          c.reverted ? h("span", { class: "muted", style: "font-size:12px;align-self:center" }, "Annulée") :
            h("button", { class: "btn sm danger", onclick: () => revertFrom(c, list) }, "Annuler à partir d'ici")));
      } catch (e) { box.append(h("div", { class: "empty" }, e.message)); }
    };
    card.append(head);
    body.append(card);
  }
}
async function revertFrom(c, list) {
  const later = list.filter(x => !x.reverted && x.ts >= c.ts);
  const files = new Set(later.map(x => x.path)).size;
  if (!(await confirmDialog("Annuler ces modifications ?", `${later.length} modification(s) sur ${files} fichier(s) faites par l'agent depuis celle-ci seront annulées. Les fichiers reviennent à leur état d'avant.`, "Annuler les modifications"))) return;
  try {
    const n = await rpc("changes.revert", { id: S.cur.id, changeId: c.id });
    toast(`${n} modification(s) annulée(s)`, "ok");
  } catch (e) { toast(e.message, "err"); }
  renderChanges();
}
on("msg.append", d => {
  if (d.message && d.message.role === "tool" && S.cur && d.sessionId === S.cur.id) renderChanges();
});

/* ------------------------------------------------------------------ notifications & sounds */
let audioCtx = null;
function playSound(name) {
  if (!name || name === "none") return;
  try {
    audioCtx ||= new AudioContext();
    const ctx = audioCtx, t0 = ctx.currentTime;
    const notes = { chime: [[880, 0, .16], [1318.5, .12, .28]], blip: [[1046.5, 0, .09], [1046.5, .12, .09]], nope: [[392, 0, .14], [293.7, .13, .22]], pop: [[660, 0, .07]] }[name] || [];
    for (const [f, at, dur] of notes) {
      const o = ctx.createOscillator(), g = ctx.createGain();
      o.type = name === "nope" ? "triangle" : "sine";
      o.frequency.value = f;
      g.gain.setValueAtTime(0.0001, t0 + at);
      g.gain.exponentialRampToValueAtTime(0.18, t0 + at + 0.012);
      g.gain.exponentialRampToValueAtTime(0.0001, t0 + at + dur);
      o.connect(g).connect(ctx.destination);
      o.start(t0 + at); o.stop(t0 + at + dur + 0.02);
    }
  } catch { }
}
function notifyEvent(kind, title, text) {
  const st = S.settings;
  if ((st.notify || {})[kind] === false) return;
  playSound((st.sounds || {})[kind]);
  if (!document.hasFocus()) rpc("app.notify", { title, text }).catch(() => {});
}
on("turn.end", d => {
  S.waiting.delete(d.sessionId);
  const s = S.sessions.get(d.sessionId);
  if (d.error && d.error !== "Arrêté.") notifyEvent("error", "CAMRA — erreur", `${s ? s.title + " : " : ""}${d.error}`);
  else if (!d.error) notifyEvent("agent", "CAMRA — réponse prête", s ? s.title : "La réponse est terminée.");
  renderSidebar(); updateStatus();
});
on("tool.approval", d => {
  S.waiting.add(d.sessionId);
  const s = S.sessions.get(d.sessionId);
  notifyEvent("permission", "CAMRA — autorisation demandée", `${s ? s.title + " : " : ""}l'agent attend ta permission.`);
  renderSidebar(); updateStatus();
});
on("tool.running", d => { S.waiting.delete(d.sessionId); renderSidebar(); updateStatus(); });
on("session.prepared", d => { if (S.cur && d.sessionId === S.cur.id) { S.cur.prepUpTo = d.upTo; } });
on("app.quickask", () => {
  closeSettings(true);
  activate("new").then(() => setTimeout(() => $("#input")?.focus(), 60));
});

/* ------------------------------------------------------------------ balance alert */
const _refreshAccount = refreshAccount;
let lowAlerted = false;
/* the balance right after the last top-up: the alert is at 10 % of it, as on camra.fr. Small rises are tokens the API had
   reserved for an answer and gives back. */
function balanceRef(value) {
  const key = S.settings.keyMasked || "";
  let r = null;
  try { r = JSON.parse(localStorage.getItem("camra.balRef")); } catch { }
  if (!r || r.key !== key) r = { key, ref: value, last: value };
  r = { key, ref: value - r.last >= 1e7 ? value : Math.max(r.ref, value), last: value };
  localStorage.setItem("camra.balRef", JSON.stringify(r));
  return r.ref;
}
refreshAccount = async function () {
  await _refreshAccount();
  const b = findBalance(S.account), lim = S.settings.lowBalanceAlert || 0;
  const ref = b ? balanceRef(b.value) : 0;
  const low = !!(b && lim > 0 && (b.value < lim || b.value <= ref * 0.1));
  $("#balance-topup").classList.toggle("hidden", !low);
  $("#balance-pill").classList.toggle("low", low);
  if (low && !lowAlerted) {
    lowAlerted = true;
    const t = h("div", { class: "toast err" }, `Solde bas : ${fmtTok(b.value)} tokens restants. `, h("a", { href: "#", style: "color:inherit;text-decoration:underline", onclick: e => { e.preventDefault(); site("packs"); } }, "Recharger ↗"));
    $("#toasts").append(t); setTimeout(() => t.remove(), 12000);
    rpc("app.notify", { title: "CAMRA — solde bas", text: `Il reste ${fmtTok(b.value)} tokens sur ton compte.` }).catch(() => {});
  }
  if (!low) lowAlerted = false;
  updateStatus();
};

/* ------------------------------------------------------------------ export */
function toMarkdown(s) {
  const lines = [`# ${s.title}`, "", `- Modèle : ${Models.pretty(s.model)} (\`${s.model}\`)`, `- Mode : ${s.mode}`];
  if (s.cwd) lines.push(`- Dossier : \`${s.cwd}\``);
  lines.push(`- Exporté le : ${new Date().toLocaleString(I18N.locale)}`, "");
  if (s.summary) lines.push("> **Checkpoint** — " + s.summary.replace(/\n/g, "\n> "), "");
  for (const m of s.messages || []) {
    if (m.role === "user") lines.push("## Toi", "", msgText(m.content), "");
    else if (m.role === "assistant") {
      if (m.content) lines.push(`## ${Models.pretty(m.model || s.model)}`, "", msgText(m.content), "");
      for (const tc of m.tool_calls || []) {
        let args = tc.function?.arguments || "";
        try { args = JSON.stringify(JSON.parse(args), null, 2); } catch { }
        lines.push(`<details><summary>Outil : ${tc.function?.name}</summary>`, "", "```json", args, "```", "</details>", "");
      }
    } else if (m.role === "tool") {
      const t = String(m.content || "");
      lines.push("<details><summary>Résultat</summary>", "", "```", t.length > 4000 ? t.slice(0, 4000) + "\n…" : t, "```", "</details>", "");
    }
  }
  return lines.join("\n");
}
async function exportCurrent() {
  if (!S.cur) return toast("Ouvre une conversation à exporter.");
  try { const p = await rpc("session.export", { id: S.cur.id, markdown: toMarkdown(await withCharts(S.cur, "plain")) }); if (p) toast("Exporté : " + p, "ok"); }
  catch (e) { toast(e.message, "err"); }
}

/* ------------------------------------------------------------------ updates */
async function checkUpdate(manual) {
  if (S.updateBusy) return;
  const show = () => { if (S.view === "settings" && setPage === "about") renderSettings(); };
  S.updateBusy = true;
  if (manual) show(); // the button says that it is working
  try {
    S.update = await rpc("update.check");
    S.updateError = "";
    if (manual) toast(S.update.available ? `Version ${S.update.latest} disponible` : "CAMRA est à jour ✓", S.update.available ? "" : "ok");
  } catch (e) {
    S.updateError = e.message;
    if (manual) toast("Vérification impossible : " + e.message, "err");
  }
  S.updateBusy = false;
  updateStatus();
  show();
}
// what is new, in the interface language: French, or English for every other language (nothing when it was not written)
const updateNotes = () => (S.update && (I18N.lang === "fr" ? S.update.notes : S.update.notes_en)) || "";
async function installUpdate() {
  if (!S.update || !S.update.available) return checkUpdate(true);
  if (!(await confirmDialog(`Installer la version ${S.update.latest} ?`, (updateNotes() ? updateNotes() + "\n\n" : "") + I18N.t("CAMRA va se relancer. Les réponses en cours seront arrêtées."), "Installer et relancer"))) return;
  const t = h("div", { class: "toast" }, "Téléchargement de la mise à jour… 0 %");
  $("#toasts").append(t);
  const off = p => { t.textContent = `Téléchargement de la mise à jour… ${Math.round(p * 100)} %`; };
  (listeners["update.progress"] ||= []).push(off);
  try { await rpc("update.install"); }
  catch (e) { t.remove(); toast("Mise à jour échouée : " + e.message, "err"); }
  listeners["update.progress"] = (listeners["update.progress"] || []).filter(f => f !== off);
}

/* ------------------------------------------------------------------ zoom / window */
async function setZoom(z) {
  z = Math.round(Math.min(2, Math.max(0.5, z)) * 10) / 10;
  await rpc("window.zoom", { zoom: z });
  saveSettings({ zoom: z });
  toast(`Zoom ${Math.round(z * 100)} %`);
}

/* ------------------------------------------------------------------ shortcuts */
const ACTIONS = [
  { id: "newChat", label: "Nouvelle conversation", def: "Ctrl+N", run: () => newTab() },
  { id: "closeTab", label: "Fermer l'onglet", def: "Ctrl+W", run: () => closeTab(S.active) },
  { id: "nextTab", label: "Onglet suivant", def: "Ctrl+Tab", run: () => cycleTab(1) },
  { id: "prevTab", label: "Onglet précédent", def: "Ctrl+Shift+Tab", run: () => cycleTab(-1) },
  { id: "search", label: "Rechercher", def: "Ctrl+K", run: () => openPalette() },
  { id: "sidebar", label: "Historique", def: "Ctrl+B", run: () => toggleSidebar() },
  { id: "panel", label: "Fichiers & modifications", def: "Ctrl+Alt+B", run: () => toggleRightPanel() },
  { id: "terminal", label: "Terminal", def: "Ctrl+`", run: () => toggleTerminal() },
  { id: "skills", label: "Skills & extensions", def: "Ctrl+Shift+K", run: () => openExtensions() },
  { id: "settings", label: "Réglages", def: "Ctrl+,", run: () => S.view === "settings" ? closeSettings() : openSettings() },
  { id: "model", label: "Changer de modèle", def: "Ctrl+Shift+M", run: () => $("#pick-model") && openModelMenu($("#pick-model")) },
  { id: "mode", label: "Basculer Agent / Chat", def: "Ctrl+.", run: () => setMode(ctxMode() === "agent" ? "chat" : "agent") },
  { id: "focus", label: "Aller au champ de saisie", def: "Ctrl+L", run: () => $("#input")?.focus() },
  { id: "attach", label: "Joindre des fichiers", def: "Ctrl+U", run: () => pickFiles(false) },
  { id: "export", label: "Exporter en Markdown", def: "Ctrl+Shift+E", run: exportCurrent },
  { id: "zoomIn", label: "Zoom avant", def: "Ctrl+=", run: () => setZoom((S.settings.zoom || 1) + 0.1) },
  { id: "zoomOut", label: "Zoom arrière", def: "Ctrl+-", run: () => setZoom((S.settings.zoom || 1) - 0.1) },
  { id: "zoomReset", label: "Zoom par défaut", def: "Ctrl+0", run: () => setZoom(1) },
  { id: "fullscreen", label: "Plein écran", def: "F11", run: () => rpc("window.fullscreen") },
  { id: "devtools", label: "Outils de développement", def: "Ctrl+Shift+I", run: () => rpc("devtools") },
];
const keyOf = id => { const a = ACTIONS.find(x => x.id === id); const o = (S.settings.shortcuts || {})[id]; return o != null ? o : a ? a.def : ""; };
function comboOf(e) {
  let k = e.key;
  if (["Control", "Shift", "Alt", "Meta"].includes(k)) return "";
  if (k === " ") k = "Space";
  else if (k === "+") k = "=";
  else if (k.length === 1) k = k.toUpperCase();
  if (e.code === "Backquote") k = "`";
  if (/^Digit\d$/.test(e.code) && e.shiftKey) k = e.code.slice(5);
  return [e.ctrlKey && "Ctrl", e.altKey && "Alt", e.shiftKey && "Shift", k].filter(Boolean).join("+");
}
function cycleTab(dir) {
  const ids = S.tabs.length ? S.tabs : [];
  if (!ids.length) return;
  const i = ids.indexOf(S.active);
  activate(ids[(i + dir + ids.length) % ids.length]);
}
let recording = null;
document.addEventListener("keydown", e => {
  if (recording) {
    e.preventDefault(); e.stopPropagation();
    if (e.key === "Escape") { recording.done(null); return; }
    const c = comboOf(e);
    if (c) recording.done(c);
    return;
  }
  const c = comboOf(e);
  if (!c) return;
  if (e.key === "Escape" && $(".overlay")) { $(".overlay").dispatchEvent(new MouseEvent("mousedown", { bubbles: true })); return; }
  if (e.key === "Escape" && S.view === "settings") { closeSettings(); return; }
  if (e.key === "Escape" && S.view === "extensions") { closeSettings(); return; }
  if (/^Ctrl\+[1-9]$/.test(c)) { const id = S.tabs[+c.slice(-1) - 1]; if (id) { e.preventDefault(); activate(id); } return; }
  for (const a of ACTIONS) {
    const k = keyOf(a.id);
    if (k && k === c) { e.preventDefault(); a.run(); return; }
  }
}, true);

/* ------------------------------------------------------------------ menu bar (File / Edit / View / Go / Window / Help) */
const K = id => keyOf(id) || null;
async function pasteInto() {
  const el = document.activeElement;
  if (!el || !("value" in el)) return;
  try {
    const t = await navigator.clipboard.readText();
    const s = el.selectionStart, en = el.selectionEnd;
    el.value = el.value.slice(0, s) + t + el.value.slice(en);
    el.setSelectionRange(s + t.length, s + t.length);
    el.dispatchEvent(new Event("input"));
  } catch { toast("Utilise Ctrl+V pour coller."); }
}
function appMenu() {
  const recent = [...S.sessions.values()].filter(s => !s.archived && !s.private).sort((a, b) => b.updatedAt - a.updatedAt).slice(0, 8);
  return [
    { header: "CAMRA" },
    { label: "Fichier", sub: [
      { label: "Nouvelle conversation", key: K("newChat"), run: newTab },
      { label: "Ouvrir un dossier de projet…", run: pickFolder },
      { label: "Joindre des fichiers…", key: K("attach"), run: () => pickFiles(false) },
      "-",
      { label: "Exporter en Markdown…", key: K("export"), disabled: !S.cur, run: exportCurrent },
      { label: "Exporter en Word…", disabled: !S.cur, run: () => exportAs(S.cur.id, "docx") },
      { label: "Exporter en PDF…", disabled: !S.cur, run: () => exportAs(S.cur.id, "pdf") },
      { label: "Ouvrir le dossier des données", run: () => rpc("open.folder", {}) },
      "-",
      { label: "Réglages", key: K("settings"), run: () => openSettings() },
      "-",
      { label: "Quitter", key: "Alt+F4", run: () => rpc("app.quit") },
    ] },
    { label: "Édition", sub: [
      { label: "Annuler", key: "Ctrl+Z", run: () => document.execCommand("undo") },
      { label: "Rétablir", key: "Ctrl+Y", run: () => document.execCommand("redo") },
      "-",
      { label: "Couper", key: "Ctrl+X", run: () => document.execCommand("cut") },
      { label: "Copier", key: "Ctrl+C", run: () => document.execCommand("copy") },
      { label: "Coller", key: "Ctrl+V", run: pasteInto },
      { label: "Tout sélectionner", key: "Ctrl+A", run: () => document.execCommand("selectAll") },
      "-",
      { label: "Rechercher…", key: K("search"), run: openPalette },
      { label: "Instructions personnalisées…", run: editInstructions },
    ] },
    { label: "Affichage", sub: [
      { label: "Historique", key: K("sidebar"), check: !$("#sidebar").classList.contains("hidden"), run: toggleSidebar },
      { label: "Fichiers & modifications", key: K("panel"), check: !$("#rightpanel").classList.contains("hidden"), run: () => toggleRightPanel() },
      { label: "Terminal", key: K("terminal"), check: !$("#terminal").classList.contains("hidden"), run: () => toggleTerminal() },
      { label: "Barre d'état", check: S.settings.showStatusBar !== false, run: () => saveSettings({ showStatusBar: S.settings.showStatusBar === false }) },
      "-",
      { label: "Disposition", sub: [["top", "Onglets en haut"], ["side", "Onglets + historique"], ["inbox", "Boîte de réception"]].map(([v, l]) => ({ label: l, check: (S.settings.layout || "top") === v, run: () => setLayout(v) })) },
      "-",
      { label: "Zoom avant", key: K("zoomIn"), run: () => setZoom((S.settings.zoom || 1) + 0.1) },
      { label: "Zoom arrière", key: K("zoomOut"), run: () => setZoom((S.settings.zoom || 1) - 0.1) },
      { label: "Zoom par défaut", key: K("zoomReset"), run: () => setZoom(1) },
      { label: "Plein écran", key: K("fullscreen"), run: () => rpc("window.fullscreen") },
    ] },
    { label: "Aller à", sub: [
      { label: "Onglet suivant", key: K("nextTab"), run: () => cycleTab(1) },
      { label: "Onglet précédent", key: K("prevTab"), run: () => cycleTab(-1) },
      "-",
      { label: "Skills & extensions", key: K("skills"), run: () => openExtensions() },
      { label: "Modèles", run: () => openSettings("models") },
      { label: "Fournisseurs & compte", run: () => openSettings("account") },
      { label: "Projets", run: () => openSettings("spaces") },
      { label: "Assistants", run: () => openSettings("assistants") },
      { label: "Reverse", run: () => showReverse() },
      ...(recent.length ? ["-", { header: "Conversations récentes" }, ...recent.map(s => ({ label: s.title.length > 40 ? s.title.slice(0, 38) + "…" : s.title, run: () => activate(s.id) }))] : []),
    ] },
    { label: "Fenêtre", sub: [
      { label: "Réduire", run: () => rpc("window.minimize") },
      { label: "Toujours au premier plan", run: async () => { const on = await rpc("window.topmost"); toast(on ? "Toujours au premier plan" : "Premier plan désactivé"); } },
      { label: "Fermer l'onglet", key: K("closeTab"), run: () => closeTab(S.active) },
      "-",
      { label: "Outils de développement", key: K("devtools"), run: () => rpc("devtools") },
    ] },
    { label: "Aide", sub: [
      { label: "Raccourcis clavier", run: () => openSettings("shortcuts") },
      { label: "Configurer Claude Code, Codex…", run: () => openSettings("account") },
      { label: "Documentation ↗", run: () => site("setup") },
      { label: "Support ↗", run: () => site("support") },
      { label: "Signaler un bug", run: () => openReport() },
      "-",
      { label: "Rechercher des mises à jour", run: () => checkUpdate(true) },
      { label: "À propos de CAMRA", run: () => openSettings("about") },
    ] },
    "-",
    { label: "Espace client camra.fr", sub: siteMenuItems().filter(x => !x.header) },
  ];
}
function setLayout(v) {
  saveSettings({ layout: v });
  $("#sidebar").classList.toggle("hidden", v === "top");
  renderSidebar();
  if (S.view === "settings") renderSettings();
}

/* ------------------------------------------------------------------ extensions view (skills, tools, MCP) */
let extTab = "skills";
function openExtensions(tab) {
  if (tab) extTab = tab;
  if (S.view !== "extensions" && S.view !== "settings") S.prevView = S.view;
  showView("extensions");
  $$("#ext-tabs button[data-tab]").forEach(b => b.classList.toggle("active", b.dataset.tab === extTab));
  renderExtensions();
}
async function saveSkills(list) { await saveSettings({ skills: list }); renderExtensions(); }
function skillDialog(skill) {
  return new Promise(res => {
    const name = h("input", { type: "text", value: skill ? skill.name : "", placeholder: "ex. migration" });
    const desc = h("input", { type: "text", value: skill ? skill.description : "", placeholder: "Une ligne qui explique quand l'utiliser" });
    const body = h("textarea", { placeholder: "Les instructions envoyées au modèle quand tu tapes $nom" });
    body.value = skill ? skill.content : "";
    let done = false;
    const finish = v => { if (done) return; done = true; close(); res(v); };
    const ok = () => {
      const n = name.value.trim().replace(/^\$/, "");
      if (!SKILL_NAME.test(n)) return toast("Nom invalide : lettres, chiffres, - et _ uniquement.", "err");
      if (!body.value.trim()) return toast("Le contenu du skill est vide.", "err");
      finish({ name: n, description: desc.value.trim(), content: body.value.trim(), builtin: false });
    };
    const dlg = h("div", { class: "dialog", style: "width:min(620px,92vw)" }, h("h3", {}, skill ? "Modifier le skill" : "Nouveau skill"),
      h("p", {}, "Un skill est un bloc d'instructions réutilisable. Tape $nom dans le champ de saisie pour l'ajouter à ton message."),
      h("div", { class: "field" }, h("label", {}, "Nom"), name),
      h("div", { class: "field" }, h("label", {}, "Description"), desc),
      h("div", { class: "field" }, h("label", {}, "Instructions"), body),
      h("div", { class: "btns" }, h("button", { class: "btn", onclick: () => finish(null) }, "Annuler"), h("button", { class: "btn primary", onclick: ok }, "Enregistrer")));
    const close = modal(dlg, () => finish(null));
    setTimeout(() => name.focus(), 10);
  });
}
function mcpDialog(cfg) {
  return new Promise(res => {
    let remote = !!(cfg && cfg.url);
    const pairs = (o, sep) => Object.entries(o || {}).map(([k, v]) => k + sep + v).join("\n");
    const unpair = (text, sep) => { const o = {}; text.split(/\r?\n/).forEach(l => { const i = l.indexOf(sep); if (i > 0) o[l.slice(0, i).trim()] = l.slice(i + 1).trim(); }); return o; };
    const name = h("input", { type: "text", value: cfg ? cfg.name : "", placeholder: "ex. github" });
    const cmd = h("input", { type: "text", value: cfg ? cfg.command : "", placeholder: "ex. npx" });
    const args = h("input", { type: "text", value: cfg ? (cfg.args || []).map(a => /\s/.test(a) ? JSON.stringify(a) : a).join(" ") : "", placeholder: "ex. -y @modelcontextprotocol/server-filesystem C:\\Projets" });
    const env = h("textarea", { placeholder: "CLE=valeur (une par ligne)" });
    env.value = cfg ? pairs(cfg.env, "=") : "";
    const url = h("input", { type: "text", value: cfg ? cfg.url || "" : "", placeholder: "https://mcp.exemple.com/mcp" });
    const headers = h("textarea", { placeholder: "Authorization: Bearer … (une par ligne)" });
    headers.value = cfg ? pairs(cfg.headers, ": ") : "";
    let done = false;
    const finish = v => { if (done) return; done = true; close(); res(v); };
    const parseArgs = s => (s.match(/"([^"]*)"|\S+/g) || []).map(x => x.startsWith('"') ? x.slice(1, -1) : x);
    const ok = () => {
      const n = name.value.trim();
      if (!/^[a-z0-9_-]{1,40}$/i.test(n)) return toast("Nom invalide : lettres, chiffres, - et _ uniquement.", "err");
      const base = { name: n, command: "", args: [], env: {}, url: "", headers: {}, scope: cfg ? cfg.scope || "" : "", enabled: cfg ? cfg.enabled : true };
      if (remote) {
        const u = url.value.trim();
        if (!/^https:\/\/[^\s/]+/i.test(u) && !/^http:\/\/(localhost|127\.0\.0\.1)(:\d+)?(\/|$)/i.test(u)) return toast("Adresse invalide : elle doit commencer par https://", "err");
        return finish({ ...base, url: u, headers: unpair(headers.value, ":") });
      }
      if (!cmd.value.trim()) return toast("La commande est obligatoire.", "err");
      finish({ ...base, command: cmd.value.trim(), args: parseArgs(args.value), env: unpair(env.value, "="), scope: "" });
    };
    const field = (l, c) => h("div", { class: "field" }, h("label", {}, l), c);
    const local = h("div", {}, h("p", {}, "Un programme lancé sur ce PC. Ses outils deviennent disponibles pour l'agent, avec demande d'autorisation à chaque appel."),
      field("Commande", cmd), field("Arguments", args), field("Variables d'environnement", env));
    const web = h("div", {}, h("p", {}, "Un service en ligne. S'il demande un compte, tu te connectes ensuite dans ton navigateur avec « Se connecter »."),
      field("Adresse", url), field("En-têtes (facultatif)", headers));
    const tabs = [["Sur ce PC", false], ["En ligne", true]].map(([l, r]) => h("button", { class: "btn sm", onclick: () => { remote = r; show(); } }, l));
    const show = () => { local.classList.toggle("hidden", remote); web.classList.toggle("hidden", !remote); tabs.forEach((b, i) => b.classList.toggle("primary", !!i === remote)); };
    const dlg = h("div", { class: "dialog", style: "width:min(620px,92vw)" }, h("h3", {}, cfg ? "Modifier le serveur MCP" : "Ajouter un serveur MCP"),
      h("div", { class: "x-bar" }, ...tabs), field("Nom", name), local, web,
      h("div", { class: "btns" }, h("button", { class: "btn", onclick: () => finish(null) }, "Annuler"), h("button", { class: "btn primary", onclick: ok }, "Enregistrer")));
    show();
    const close = modal(dlg, () => finish(null));
    setTimeout(() => name.focus(), 10);
  });
}
/* sign-in to a remote server: the browser opens, the answer comes back to the app (McpAuth.cs) */
let mcpSigning = "";
async function mcpLogin(name) {
  mcpSigning = name;
  renderExtOrSettings();
  toast("Continue dans ton navigateur…");
  try { S.mcp = await rpc("mcp.login", { name }) || S.mcp; if ((S.mcp.find(x => x.name === name) || {}).status === "ready") toast(I18N.f("{X} est connecté.", name), "ok"); }
  catch (e) { if (mcpSigning === name) toast(I18N.t(e.message), "err"); }
  if (mcpSigning === name) mcpSigning = "";
  renderExtOrSettings();
}
async function refreshMcp() { try { S.mcp = await rpc("mcp.status") || []; } catch { S.mcp = []; } }
on("mcp.status", st => { S.mcp = st || []; if (S.view === "extensions" && extTab === "mcp") renderExtensions(); if (S.view === "settings" && setPage === "extensions") renderSettings(); });

function mcpCards(container) {
  const servers = S.settings.mcpServers || [];
  if (!servers.length) container.append(h("div", { class: "skill-card" }, h("p", { style: "margin:0" }, "Aucun serveur MCP. Ajoute-en un pour donner de nouveaux outils à l'agent (GitHub, base de données, navigateur…).")));
  servers.forEach((cfg, i) => {
    const st = S.mcp.find(x => x.name === cfg.name) || { status: "stopped", tools: [] };
    const status = !cfg.enabled ? "désactivé" : { ready: "prêt", starting: "démarrage…", error: "erreur", auth: "connexion nécessaire", stopped: "arrêté (démarre au prochain message en mode Agent)" }[st.status] || st.status;
    container.append(h("div", { class: "skill-card" },
      h("div", { class: "top" }, h("b", {}, cfg.name), h("span", { class: "mcp-status " + (cfg.enabled ? st.status : "") }, h("i"), status), h("span", { class: "spacer" }),
        sw(cfg.enabled, async v => { servers[i].enabled = v; await saveSettings({ mcpServers: servers }); await rpc("mcp.restart", { name: cfg.name }).catch(() => {}); refreshMcp().then(renderExtOrSettings); })),
      h("p", {}, h("code", {}, cfg.url || [cfg.command, ...(cfg.args || [])].join(" "))),
      st.tools && st.tools.length ? h("p", {}, `${st.tools.length} outil(s) : ${st.tools.join(", ")}`) : null,
      st.error ? h("p", { style: "color:var(--err)" }, st.error) : null,
      h("div", { class: "acts" },
        cfg.url && cfg.enabled && mcpSigning === cfg.name ? h("button", { class: "btn sm", onclick: () => { mcpSigning = ""; rpc("mcp.login.cancel").catch(() => {}); renderExtOrSettings(); } }, "Annuler la connexion")
          : cfg.url && cfg.enabled && st.status === "auth" ? h("button", { class: "btn sm primary", onclick: () => mcpLogin(cfg.name) }, "Se connecter") : null,
        cfg.url && st.signedIn ? h("button", { class: "btn sm", onclick: async () => { S.mcp = await rpc("mcp.logout", { name: cfg.name }).catch(e => (toast(e.message, "err"), S.mcp)); renderExtOrSettings(); } }, "Se déconnecter") : null,
        cfg.url && !st.signedIn ? h("button", { class: "btn sm", onclick: () => mcpClientDialog(cfg.name) }, "Identifiant client") : null,
        h("button", { class: "btn sm", onclick: async () => { toast("Redémarrage de " + cfg.name + "…"); S.mcp = await rpc("mcp.restart", { name: cfg.name }).catch(e => (toast(e.message, "err"), S.mcp)); renderExtOrSettings(); } }, "Redémarrer"),
        h("button", { class: "btn sm", onclick: async () => { const v = await mcpDialog(cfg); if (v) { servers[i] = v; await saveSettings({ mcpServers: servers }); await rpc("mcp.restart", { name: v.name }).catch(() => {}); refreshMcp().then(renderExtOrSettings); } } }, "Modifier"),
        st.stderr ? h("button", { class: "btn sm", onclick: () => modal(h("div", { class: "dialog", style: "width:min(760px,94vw)" }, h("h3", {}, "Journal de " + cfg.name), h("pre", { style: "max-height:50vh;overflow:auto;font:12px var(--mono);white-space:pre-wrap" }, st.stderr))) }, "Journal") : null,
        h("button", { class: "btn sm danger", onclick: async () => { if (await confirmDialog("Supprimer ce serveur ?", cfg.name, "Supprimer")) { if (cfg.url) await rpc("mcp.logout", { name: cfg.name, all: true }).catch(() => {}); servers.splice(i, 1); await saveSettings({ mcpServers: servers }); await rpc("mcp.restart", { name: cfg.name }).catch(() => {}); refreshMcp().then(renderExtOrSettings); } } }, "Supprimer"))));
  });
  container.append(h("button", { class: "btn primary", onclick: async () => {
    const v = await mcpDialog(null);
    if (!v) return;
    if (servers.some(s => s.name === v.name)) return toast("Ce nom existe déjà.", "err");
    servers.push(v);
    await saveSettings({ mcpServers: servers });
    await rpc("mcp.restart", { name: v.name }).catch(() => {});
    refreshMcp().then(renderExtOrSettings);
  } }, "+ Ajouter un serveur MCP"));
}
function renderExtOrSettings() { if (S.view === "extensions") renderExtensions(); else if (S.view === "settings") renderSettings(); }

function renderExtensions() {
  const body = $("#ext-body");
  body.innerHTML = "";
  const inner = h("div", { class: "ext-inner" });
  body.append(inner);
  if (extTab === "skills") {
    const user = S.settings.skills || [];
    inner.append(h("h2", {}, "Skills"), h("p", { class: "sub" }, "Des instructions réutilisables. Tape $ dans le champ de saisie pour en insérer un."),
      h("div", { style: "margin-bottom:14px" }, h("button", { class: "btn primary", onclick: async () => {
        const v = await skillDialog(null);
        if (!v) return;
        if (user.some(s => s.name.toLowerCase() === v.name.toLowerCase())) return toast("Un skill porte déjà ce nom.", "err");
        saveSkills([...user, v]);
      } }, "+ Nouveau skill")));
    for (const sk of allSkills()) {
      const idx = user.findIndex(u => u.name === sk.name);
      inner.append(h("div", { class: "skill-card" },
        h("div", { class: "top" }, h("b", {}, "$" + sk.name), sk.builtin ? h("span", { class: "badge" }, "intégré") : h("span", { class: "badge" }, "perso")),
        h("p", {}, sk.description || ""),
        h("details", {}, h("summary", { class: "muted", style: "cursor:pointer;font-size:12px" }, "Voir les instructions"), h("pre", { style: "white-space:pre-wrap;font:12px var(--mono);color:var(--muted)" }, sk.content)),
        h("div", { class: "acts" },
          h("button", { class: "btn sm", onclick: () => { closeSettings(); setTimeout(() => { const ta = $("#input"); if (ta) { ta.value = (ta.value ? ta.value + " " : "") + "$" + sk.name + " "; ta.focus(); ta.dispatchEvent(new Event("input")); } }, 30); } }, "Utiliser"),
          h("button", { class: "btn sm", onclick: async () => { const v = await skillDialog(sk); if (!v) return; const list = user.slice(); if (idx >= 0) list[idx] = v; else list.push(v); saveSkills(list); } }, sk.builtin ? "Personnaliser" : "Modifier"),
          idx >= 0 ? h("button", { class: "btn sm danger", onclick: async () => { if (await confirmDialog("Supprimer ce skill ?", "$" + sk.name, "Supprimer")) saveSkills(user.filter((_, i) => i !== idx)); } }, BUILTIN_SKILLS.some(b => b.name === sk.name) ? "Rétablir l'original" : "Supprimer") : null)));
    }
  }
  if (extTab === "tools") {
    inner.append(h("h2", {}, "Outils de l'agent"), h("p", { class: "sub" }, "Ce que l'agent peut faire en mode Agent. Les actions qui modifient ton PC demandent ton autorisation (sauf si « Accepter automatiquement » est activé)."));
    const tools = [
      ["list_dir", "Lister un dossier", "Lecture seule", "ls"], ["read_file", "Lire un fichier", "Lecture seule", "rd"], ["search", "Chercher dans le projet", "Lecture seule", "/"],
      ["project_map", "Se repérer dans le code (plan des fichiers, définitions)", "Lecture seule", "⌖"],
      ["ask_user", "Te poser une question", "Attend ta réponse", "?"], ["update_tasks", "Tenir la liste des tâches", "Affichée au-dessus du champ de saisie", "✓"],
      ["submit_plan", "Présenter son plan", "En mode Plan · attend ton accord", "▤"], ["schedule_task", "Créer une tâche programmée", "Demande toujours l'autorisation", "⏰"],
      ...(S.settings.browserControl ? [["browser_open", "Piloter un navigateur à part", "Demande l'autorisation pour chaque site", "◎"]] : []),
      ...(S.settings.pcControl && S.settings.pcAvailable ? [["pc_open", "Utiliser les logiciels du PC", "Demande l'autorisation pour chaque logiciel", "▣"]] : []),
      ...(S.settings.debugTools !== false ? [["windows_debug", "Lire un crash ou un programme arrêté dans un débogueur", "Demande toujours l'autorisation", "!"]] : []),
      ["run_subagent", "Confier une recherche à un sous-agent", "Lecture seule", "⇉"],
      ["analyze_data", "Analyser un CSV ou un classeur Excel", "Lecture seule", "∑"], ["binary_report", "Analyser un programme sans le lancer", "Lecture seule", "01"], ["binary_diff", "Comparer deux versions d'un programme", "Lecture seule", "≠"], ["analysis_save", "Garder noms, notes et structures", "Dans le projet d'analyse", "✎"], ["create_document", "Créer un fichier Word, Excel, PowerPoint ou PDF", "Demande l'autorisation · annulable", "W"],
      ["write_file", "Écrire un fichier", "Demande l'autorisation · annulable", "wr"], ["edit_file", "Modifier un fichier", "Demande l'autorisation · annulable", "ed"], ["organize_files", "Déplacer et renommer des fichiers", "En mode Travail · annulable", "⇄"], ["run_command", "Lancer une commande PowerShell", "Demande l'autorisation", ">_"]];
    const card = h("div", { class: "card", style: "padding:0 14px" });
    for (const [id, l, d, ic] of tools) card.append(h("div", { class: "tool-row" }, h("span", { class: "ic" }, ic), h("div", {}, h("b", {}, l), h("span", {}, `${id} · ${I18N.t(d)}`))));
    for (const m of S.mcp) for (const t of m.tools || []) card.append(h("div", { class: "tool-row" }, h("span", { class: "ic" }, "⚡"), h("div", {}, h("b", {}, t), h("span", {}, `MCP ${m.name} · demande l'autorisation`))));
    inner.append(card);
    const rules = S.settings.commandRules || [];
    inner.append(h("h2", { style: "margin-top:26px" }, "Commandes toujours autorisées"), h("p", { class: "sub" }, "Ajoutées avec « Toujours autoriser » quand l'agent demande à lancer une commande. Elles ne valent que dans leur dossier, et jamais pour une demande venue de camra.fr."));
    if (!rules.length) inner.append(h("p", { class: "muted" }, "Aucune pour l'instant."));
    else inner.append(h("div", { class: "card", style: "padding:0 14px" }, ...rules.map((r, i) => h("div", { class: "tool-row" }, h("span", { class: "ic" }, ">_"),
      h("div", { style: "flex:1;min-width:0;overflow-wrap:anywhere" }, h("code", {}, r.rule), h("span", {}, r.cwd || S.home || "")),
      h("button", { class: "btn sm danger", onclick: async () => { await saveSettings({ commandRules: rules.filter((_, j) => j !== i) }); renderExtensions(); } }, "Retirer")))));
  }
  if (extTab === "mcp") {
    inner.append(h("h2", {}, "Serveurs MCP"), h("p", { class: "sub" }, "Model Context Protocol : branche des outils externes à l'agent."));
    mcpCards(inner);
  }
}

/* ------------------------------------------------------------------ settings (full) */
const projList = () => {
  let list = [];
  try { list = JSON.parse(S.settings.projectsJson || "[]"); } catch { }
  for (const p of S.settings.recentProjects || []) if (!list.some(x => x.path.toLowerCase() === p.toLowerCase())) list.push({ path: p, name: baseName(p) });
  return list;
};
const saveProj = list => saveSettings({ projectsJson: JSON.stringify(list) });
const layoutPreview = v => ({
  top: '<div style="position:absolute;left:8px;top:8px;display:flex;gap:4px"><i style="width:18px;height:5px;background:var(--accent);border-radius:3px"></i><i style="width:18px;height:5px;background:color-mix(in srgb,var(--text) 18%,transparent);border-radius:3px"></i><i style="width:18px;height:5px;background:color-mix(in srgb,var(--text) 18%,transparent);border-radius:3px"></i></div><i style="position:absolute;left:20px;right:20px;bottom:10px;height:8px;background:color-mix(in srgb,var(--text) 10%,transparent);border-radius:4px"></i>',
  side: '<div style="position:absolute;left:8px;top:8px;bottom:8px;width:26px;display:flex;flex-direction:column;gap:4px"><i style="height:5px;background:var(--accent);border-radius:3px"></i><i style="height:5px;background:color-mix(in srgb,var(--text) 18%,transparent);border-radius:3px"></i><i style="height:5px;background:color-mix(in srgb,var(--text) 18%,transparent);border-radius:3px"></i></div><i style="position:absolute;left:44px;right:10px;bottom:10px;height:8px;background:color-mix(in srgb,var(--text) 10%,transparent);border-radius:4px"></i>',
  inbox: '<div style="position:absolute;left:8px;top:8px;bottom:8px;width:30px;display:flex;flex-direction:column;gap:4px"><i style="height:4px;width:12px;background:var(--amber);border-radius:3px"></i><i style="height:5px;background:var(--accent);border-radius:3px"></i><i style="height:4px;width:12px;background:var(--cyan);border-radius:3px"></i><i style="height:5px;background:color-mix(in srgb,var(--text) 18%,transparent);border-radius:3px"></i><i style="height:5px;background:color-mix(in srgb,var(--text) 18%,transparent);border-radius:3px"></i></div><i style="position:absolute;left:46px;right:10px;bottom:10px;height:8px;background:color-mix(in srgb,var(--text) 10%,transparent);border-radius:4px"></i>',
}[v]);
const LANGS = [["fr", "Français"], ["en", "English"], ["es", "Español"], ["de", "Deutsch"], ["pt", "Português"], ["it", "Italiano"], ["zh", "中文"], ["ru", "Русский"]];
const SOUNDS = [["chime", "Carillon"], ["blip", "Bip"], ["pop", "Pop"], ["nope", "Grave"], ["none", "Aucun"]];
const txt = (v, fn, ph, type) => { const i = h("input", { type: type || "text", value: v ?? "", placeholder: ph || "" }); i.onchange = () => fn(i.value); return i; };

window.renderSettings = function () {
  const body = $("#set-body");
  body.innerHTML = "";
  const st = S.settings;
  const page = h("div", { class: "set-page" });
  body.append(page);
  const models = (S.models.length ? S.models : Models.normalize(Models.FALLBACK));
  const modelOpts = models.map(m => [m.id, `${m.name} (${m.family})`]);

  if (setPage === "preferences") {
    const layouts = h("div", { class: "layouts" });
    for (const [v, l] of [["top", "Onglets en haut"], ["side", "Onglets + historique"], ["inbox", "Boîte de réception"]]) {
      const b = h("button", { class: "layout-opt" + ((st.layout || "top") === v ? " sel" : "") }, h("div", { class: "pv", html: layoutPreview(v) }), h("div", { class: "l" }, l));
      b.onclick = () => setLayout(v);
      layouts.append(b);
    }
    const hk = h("button", { class: "btn kbd-btn" }, st.hotkey || "Ctrl+Alt+Space");
    hk.onclick = () => recordKey(hk, async c => { if (!/^(Ctrl|Alt|Shift)\+/.test(c)) return toast("Utilise au moins Ctrl ou Alt.", "err"); if (st.dictateAnywhere && c === st.dictateHotkey) return toast("Ce raccourci sert déjà à la dictée dans tous les logiciels.", "err"); await saveSettings({ hotkey: c }); const r = await rpc("window.hotkey"); toast(r === "ok" ? "Raccourci global : " + c : r === "taken" ? "Ce raccourci est déjà pris par une autre application." : "Raccourci invalide", r === "ok" ? "ok" : "err"); renderSettings(); });
    page.append(h("h2", {}, "Préférences"), h("p", { class: "sub" }, "Disposition, valeurs par défaut et comportement des conversations"),
      h("h4", {}, "Général"),
      h("div", { class: "card" },
        row("Disposition", "Comment passer d'une conversation à l'autre. La boîte de réception range les conversations par état (en attente, en cours, non lues).", layouts),
        row("Langue", "Langue de l'interface", sel(st.language || "fr", LANGS, v => saveSettings({ language: v }))),
        row("Accepter automatiquement les permissions", "L'agent écrit des fichiers et lance des commandes sans demander. À activer seulement si tu fais confiance au modèle.", sw(st.autoAccept, v => saveSettings({ autoAccept: v }))),
        row("Correcteur orthographique", "Souligne les fautes pendant la saisie", sw(st.spellCheck, v => saveSettings({ spellCheck: v }))),
        row("Barre d'état", "Modèle actif, contexte, coût et processus en bas de la fenêtre", sw(st.showStatusBar !== false, v => saveSettings({ showStatusBar: v })))),
      h("h4", {}, "Fenêtre et système"),
      h("div", { class: "card" },
        row("Fermer dans la zone de notification", "La croix cache la fenêtre au lieu de quitter. Les réponses continuent en arrière-plan.", sw(st.closeToTray, v => saveSettings({ closeToTray: v }))),
        row("Raccourci global", "Pose une question depuis n'importe quelle application : une petite fenêtre s'ouvre par-dessus, Échap la ferme", h("div", { style: "display:flex;gap:8px;align-items:center" }, sel(st.hotkeyAction || "quick", [["quick", "Petite fenêtre"], ["window", "CAMRA en entier"]], v => saveSettings({ hotkeyAction: v })), sw(st.hotkeyEnabled, async v => { await saveSettings({ hotkeyEnabled: v }); rpc("window.hotkey"); }), hk)),
        bubbleRow(st),
        row("Mises à jour automatiques", "Installe automatiquement les nouvelles versions à chaque lancement", sw(st.autoUpdate, v => saveSettings({ autoUpdate: v }))),
        row("Recevoir les nouvelles versions en premier", "Une nouvelle version sort d'abord pour une partie des clients, puis pour tous si elle marche bien. Active ceci pour faire partie des premiers.", sw(st.earlyUpdates, async v => { await saveSettings({ earlyUpdates: v }); checkUpdate(false); }))),
      h("h4", {}, "Nouvelles conversations"),
      h("div", { class: "card" },
        row("Modèle", "Utilisé pour toute nouvelle conversation", sel(st.defaultModel, modelOpts, v => { S.draft.model = v; saveSettings({ defaultModel: v }); updateComposer(); })),
        row("Mode", "Agent : accès aux fichiers et au shell. Plan : l'agent te soumet son plan avant d'agir. Chat : discussion simple.", sel(st.defaultMode, [["agent", "Agent"], ["plan", "Plan"], ["chat", "Chat"]], v => { S.draft.mode = v; saveSettings({ defaultMode: v }); })),
        row("Effort de raisonnement", "Pour les modèles qui le prennent en charge", sel(st.effort || "default", [["default", "Par défaut"], ["low", "Rapide"], ["medium", "Équilibré"], ["high", "Approfondi"]], v => { S.draft.effort = v; saveSettings({ effort: v }); })),
        h("div", { class: "row col" }, h("div", { class: "lbl" }, h("b", {}, "Instructions personnalisées"), h("span", {}, "Ajoutées au prompt système de chaque conversation.")),
          (() => { const t = h("textarea", { placeholder: "Ex. : Réponds en français, sois concis, utilise TypeScript…" }); t.value = st.customInstructions || ""; t.onchange = () => saveSettings({ customInstructions: t.value }); return t; })())),
      h("h4", {}, "Fil de discussion"),
      h("div", { class: "card" },
        row("Largeur du fil", "Plus étroit = plus facile à lire", sel(st.timelineWidth, [["narrow", "Étroit"], ["comfortable", "Confortable"], ["wide", "Large"]], v => saveSettings({ timelineWidth: v }))),
        row("Replier les longs messages", "Replie tes messages de plus de 12 lignes derrière « Lire la suite »", sw(st.collapseLong, v => saveSettings({ collapseLong: v })))));
  }

  if (setPage === "appearance") {
    const sws = h("div", { class: "swatches" });
    const ACCENTS = [["#8b5cf6", "Violet"], ["#22d3ee", "Cyan"], ["#f5a524", "Orange"], ["#34d399", "Vert"], ["#f472b6", "Rose"], ["#60a5fa", "Bleu"], ["#f87171", "Rouge"]];
    for (const [c, name] of ACCENTS) {
      const b = h("button", { class: "swatch" + (st.accent === c ? " sel" : ""), style: `background:${c}`, title: name, "aria-label": name, "aria-pressed": String(st.accent === c) });
      b.onclick = () => { saveSettings({ accent: c }); renderSettings(); };
      sws.append(b);
    }
    const own = !ACCENTS.some(([c]) => c === st.accent), any = h("input", { type: "color", value: own ? st.accent : Themes.ACCENT, title: "Autre couleur", "aria-label": "Autre couleur" });
    any.oninput = () => Themes.apply({ ...S.settings, accent: any.value });   // seen at once, kept when the choice is made
    any.onchange = () => { saveSettings({ accent: any.value }); renderSettings(); };
    sws.append(h("label", { class: "accent-any" + (own ? " sel" : ""), style: `--mine:${st.accent}` }, any));
    const pv = (id, inside) => h("span", { class: inside ? "" : "theme-pv", "data-theme": id }, ...[1, 2, 3, 4, 5, 6].map(n => h("i", { class: "p" + n })));
    const themes = h("div", { class: "themes", role: "radiogroup", "aria-label": "Thème" }, ...Themes.LIST.map(([id, name]) => {
      const on = (st.theme || "camra") === id;
      return h("button", { class: "theme-opt", role: "radio", "aria-checked": String(on), "data-id": id, onclick: () => { saveSettings({ theme: id }); renderSettings(); $(`.theme-opt[data-id="${id}"]`)?.focus(); } },
        id === "system" ? h("span", { class: "theme-pv both" }, pv("light", true), pv("camra", true)) : pv(id), h("span", {}, name));
    }));
    const zoom = h("div", { style: "display:flex;gap:6px;align-items:center" },
      h("button", { class: "btn sm", onclick: () => setZoom((st.zoom || 1) - 0.1).then(renderSettings) }, "−"),
      h("span", { style: "min-width:48px;text-align:center" }, Math.round((st.zoom || 1) * 100) + " %"),
      h("button", { class: "btn sm", onclick: () => setZoom((st.zoom || 1) + 0.1).then(renderSettings) }, "+"),
      h("button", { class: "btn sm", onclick: () => setZoom(1).then(renderSettings) }, "Réinitialiser"));
    page.append(h("h2", {}, "Apparence"), h("p", { class: "sub" }, "Couleurs, polices et animations"),
      h("div", { class: "card" },
        h("div", { class: "row col" }, h("div", { class: "lbl" }, h("b", {}, "Thème"), h("span", {}, "Couleurs de toute l'application, petite fenêtre et dictée comprises")), themes),
        row("Couleur d'accent", "Boutons, liens et repères. Une couleur trop peu lisible sur le thème est ajustée.", sws),
        row("Fond animé", "Affiché derrière l'écran d'accueil", sel(st.background, [["grid", "Grille lumineuse"], ["particles", "Constellation"], ["none", "Aucun"]], v => saveSettings({ background: v }))),
        row("Réduire les animations", "Désactive les transitions et le fond animé", sel(st.reduceMotion || "system", [["system", "Comme Windows"], ["on", "Oui"], ["off", "Non"]], v => saveSettings({ reduceMotion: v }))),
        row("Taille de l'interface", "Zoom de toute l'application", zoom)),
      h("h4", {}, "Polices"),
      h("div", { class: "card" },
        row("Police de l'interface", "Nom d'une police installée (vide = par défaut)", txt(st.uiFont, v => saveSettings({ uiFont: v.trim() }), "Segoe UI")),
        row("Police du code", "Pour les blocs de code, le terminal et les diffs", txt(st.codeFont, v => saveSettings({ codeFont: v.trim() }), "Cascadia Code"))));
  }

  if (setPage === "notifications") {
    const kinds = [["agent", "Réponse terminée", "Quand l'agent a fini de répondre"], ["permission", "Autorisation demandée", "Quand l'agent attend ta permission"], ["error", "Erreur", "Quand une réponse échoue"]];
    const card = h("div", { class: "card" });
    for (const [k, l, d] of kinds) {
      card.append(row(l, d, h("div", { style: "display:flex;gap:8px;align-items:center" },
        sel((st.sounds || {})[k] || "none", SOUNDS, v => { saveSettings({ sounds: { ...st.sounds, [k]: v } }); playSound(v); }),
        h("button", { class: "btn sm", title: "Écouter", onclick: () => playSound((S.settings.sounds || {})[k]) }, "▶"),
        sw((st.notify || {})[k] !== false, v => saveSettings({ notify: { ...st.notify, [k]: v } })))));
    }
    page.append(h("h2", {}, "Notifications"), h("p", { class: "sub" }, "Son joué à chaque événement, et notification Windows quand CAMRA n'est pas au premier plan"),
      card,
      h("h4", {}, "Solde"),
      h("div", { class: "card" },
        row("Alerte de solde bas", "Prévient à 10 % de ta dernière recharge, ou sous ce nombre de tokens (0 = jamais)", txt(st.lowBalanceAlert, v => saveSettings({ lowBalanceAlert: Math.max(0, parseInt(v.replace(/\D/g, "")) || 0) }), "100000")),
        row("Clignoter à la fin d'une réponse", "Fait clignoter la fenêtre dans la barre des tâches", sw(st.notifyOnDone, v => saveSettings({ notifyOnDone: v })))));
  }

  if (setPage === "shortcuts") {
    const card = h("div", { class: "card" });
    for (const a of ACTIONS) {
      const b = h("button", { class: "btn kbd-btn" }, keyOf(a.id) || "—");
      b.onclick = () => recordKey(b, c => {
        const clash = ACTIONS.find(x => x.id !== a.id && keyOf(x.id) === c);
        const sc = { ...(S.settings.shortcuts || {}), [a.id]: c };
        if (clash) sc[clash.id] = "";
        saveSettings({ shortcuts: sc }).then(renderSettings);
        if (clash) toast(`« ${clash.label} » n'a plus de raccourci.`);
      });
      const custom = (st.shortcuts || {})[a.id] != null;
      card.append(row(a.label, custom ? `Par défaut : ${a.def}` : null, h("div", { style: "display:flex;gap:6px" }, b,
        custom ? h("button", { class: "btn sm", title: "Rétablir", onclick: () => { const sc = { ...st.shortcuts }; delete sc[a.id]; saveSettings({ shortcuts: sc }).then(renderSettings); } }, "↺") : null)));
    }
    page.append(h("h2", {}, "Raccourcis"), h("p", { class: "sub" }, "Clique sur un raccourci puis appuie sur la nouvelle combinaison (Échap pour annuler)"),
      card,
      h("div", { style: "margin-top:10px" }, h("button", { class: "btn", onclick: () => saveSettings({ shortcuts: {} }).then(renderSettings) }, "Tout rétablir")),
      h("h4", {}, "Toujours actifs"),
      h("div", { class: "card" },
        row("Envoyer", null, h("span", {}, h("kbd", {}, "Entrée"))), row("Nouvelle ligne", null, h("span", {}, h("kbd", {}, "Maj"), h("kbd", {}, "Entrée"))),
        row("Arrêter la réponse", null, h("kbd", {}, "Échap")), row("Aller à l'onglet 1 à 9", null, h("span", {}, h("kbd", {}, "Ctrl"), h("kbd", {}, "1…9")))),
      h("h4", {}, "Dans le champ de saisie"),
      h("div", { class: "card" }, ...allCommands().map(c => h("div", { class: "row" }, h("div", { class: "lbl" }, h("b", { style: "font-family:var(--mono)" }, commandName(c.n)), h("span", {}, c.d)))),
        h("div", { class: "row" }, h("div", { class: "lbl" }, h("b", { style: "font-family:var(--mono)" }, "@fichier"), h("span", {}, "Joint le contenu d'un fichier du projet (autocomplétion)"))),
        h("div", { class: "row" }, h("div", { class: "lbl" }, h("b", { style: "font-family:var(--mono)" }, "$skill"), h("span", {}, "Ajoute les instructions d'un skill"))),
        h("div", { class: "row" }, h("div", { class: "lbl" }, h("b", { style: "font-family:var(--mono)" }, "!commande"), h("span", {}, "Exécute une commande PowerShell dans le dossier du projet et l'ajoute au contexte")))));
  }

  if (setPage === "account") renderAccountPage(page, st);

  if (setPage === "models") {
    const hidden = new Set(st.hiddenModels || []);
    const card = h("div", { class: "card", style: "padding:0" });
    for (const fam of Models.FAMILY_ORDER) {
      const ms = models.filter(x => x.family === fam);
      if (!ms.length) continue;
      const vis = ms.filter(m => !hidden.has(m.id)).length;
      const lines = h("div", {});
      const famRow = h("div", { class: "fam-row" }, h("b", { style: "flex:1" }, fam), h("span", { class: "count" }, `${vis}/${ms.length}`),
        sw(vis > 0, v => { ms.forEach(m => v ? hidden.delete(m.id) : hidden.add(m.id)); saveSettings({ hiddenModels: [...hidden] }).then(renderSettings); }));
      for (const m of ms)
        lines.append(h("div", { class: "model-line" }, h("span", {}, m.name), h("span", { class: "id" }, m.id), h("span", { class: "r" }, m.rate != null ? "×" + m.rate : "—"),
          sw(!hidden.has(m.id), v => { v ? hidden.delete(m.id) : hidden.add(m.id); saveSettings({ hiddenModels: [...hidden] }); })));
      card.append(famRow, lines);
    }
    page.append(h("h2", {}, "Modèles"), h("p", { class: "sub" }, `${models.length} modèles ${S.modelsLoaded ? "disponibles avec ta clé" : "(liste hors ligne)"}. Masque ceux que tu n'utilises pas : ils disparaissent du sélecteur. Le multiplicateur indique combien de tokens de ton solde sont consommés par token traité.`),
      card,
      h("div", { style: "margin-top:12px;display:flex;gap:8px" }, h("button", { class: "btn", onclick: async () => { await loadModels(); renderSettings(); } }, "Actualiser la liste"),
        h("button", { class: "btn", onclick: () => saveSettings({ hiddenModels: [] }).then(renderSettings) }, "Tout afficher")));
  }

  if (setPage === "extensions") {
    page.append(h("h2", {}, "Extensions"), h("p", { class: "sub" }, "Skills et serveurs MCP"),
      h("div", { class: "card" },
        row("Skills", I18N.f("{X} skill(s), dont {X} personnalisé(s)", allSkills().length, (st.skills || []).length), h("button", { class: "btn", onclick: () => openExtensions("skills") }, "Gérer")),
        row("Outils de l'agent", "Lecture, écriture, recherche, shell et outils MCP", h("button", { class: "btn", onclick: () => openExtensions("tools") }, "Voir"))),
      h("h4", {}, "Serveurs MCP"));
    const box = h("div", {});
    page.append(box);
    mcpCards(box);
  }

  if (setPage === "projects") {
    const list = projList();
    const card = h("div", { class: "card" });
    if (!list.length) card.append(h("div", { class: "row" }, h("div", { class: "lbl muted" }, "Aucun dossier. Ajoutes-en un pour y lancer des conversations.")));
    list.forEach((p, i) => {
      const count = [...S.sessions.values()].filter(s => (s.cwd || "").toLowerCase() === p.path.toLowerCase()).length;
      card.append(row(p.name || baseName(p.path), `${p.path} · ${count} conversation(s)`, h("div", { style: "display:flex;gap:6px;flex-wrap:wrap;justify-content:flex-end" },
        h("button", { class: "btn sm primary", onclick: () => { S.draft.cwd = p.path; saveSettings({ lastCwd: p.path }); closeSettings(true); activate("new"); } }, "Nouvelle conversation"),
        h("button", { class: "btn sm", onclick: () => rpc("open.folder", { path: p.path }) }, "Ouvrir"),
        h("button", { class: "btn sm", onclick: () => { Term.cwd = p.path; closeSettings(); toggleTerminal(true); } }, "Terminal"),
        h("button", { class: "btn sm", onclick: async () => { const v = await promptDialog("Renommer le dossier", p.path, p.name || baseName(p.path)); if (v && v.trim()) { list[i].name = v.trim(); saveProj(list).then(renderSettings); } } }, "Renommer"),
        h("button", { class: "btn sm danger", onclick: () => { list.splice(i, 1); saveSettings({ projectsJson: JSON.stringify(list), recentProjects: (st.recentProjects || []).filter(x => x.toLowerCase() !== p.path.toLowerCase()) }).then(renderSettings); } }, "Retirer"))));
    });
    page.append(h("h2", {}, "Dossiers"), h("p", { class: "sub" }, "Les dossiers dans lesquels l'agent travaille"),
      card,
      h("div", { style: "margin-top:12px" }, h("button", { class: "btn primary", onclick: async () => {
        const p = await rpc("dialog.folder", { initial: S.home });
        if (!p) return;
        if (!list.some(x => x.path.toLowerCase() === p.toLowerCase())) list.unshift({ path: p, name: baseName(p) });
        saveProj(list).then(renderSettings);
      } }, "+ Ajouter un dossier")));
  }

  if (setPage === "server") {
    const out = h("div", { class: "muted", style: "font-size:12.5px" }, "");
    const test = async () => {
      out.textContent = "Test en cours…";
      const t0 = performance.now();
      try {
        const r = await rpc("models.list");
        const n = (Array.isArray(r) ? r : (r && (r.data || r.models)) || []).length;
        out.innerHTML = `<span style="color:var(--ok)">● En ligne</span> — ${Math.round(performance.now() - t0)} ms · ${n} modèle(s)`;
      } catch (e) { out.innerHTML = `<span style="color:var(--err)">● Injoignable</span> — ${esc(e.message)}`; }
    };
    page.append(h("h2", {}, "Serveur"), h("p", { class: "sub" }, "Adresse de l'API et du site"),
      h("div", { class: "card" },
        row("URL de l'API", "Compatible OpenAI (/v1). Ne change que si le support te le demande.", txt(st.baseUrl, async v => { await saveSettings({ baseUrl: v.trim() }); refreshAccount(); loadModels(); })),
        row("Adresse du site", "Utilisée pour la connexion et les liens de l'espace client", txt(st.siteUrl, v => saveSettings({ siteUrl: v.trim().replace(/\/+$/, "") }))),
        row("État", out, h("button", { class: "btn", onclick: test }, "Tester la connexion")),
        row("Valeurs par défaut", "https://api.camra.fr/v1 et https://camra.fr", h("button", { class: "btn", onclick: async () => { await saveSettings({ baseUrl: "https://api.camra.fr/v1", siteUrl: "https://camra.fr" }); renderSettings(); refreshAccount(); loadModels(); } }, "Rétablir"))));
    test();
  }

  if (setPage === "context") {
    const num = (v, fn, ph) => { const i = h("input", { type: "text", value: v ?? "", placeholder: ph || "" }); i.onchange = () => fn(i.value); return i; };
    page.append(h("h2", {}, "Contexte de conversation"), h("p", { class: "sub" }, "Gestion automatique des longues conversations"), budgetSettings(row),
      h("div", { class: "card" },
        row("Résumé automatique", "Chaque message renvoie toute la conversation, et tu la paies à chaque fois. Un résumé remplace le début dès que ça coûte moins cher. Tes messages d'origine restent visibles.", sw(st.autoCompact, async v => { await saveSettings({ autoCompact: v }); renderSettings(); })),
        st.autoCompact ? row("Quand résumer", "Plus c'est tôt, moins chaque message coûte, mais l'agent garde moins de détails du début.", sel(String(st.summaryAt ?? 60000), summaryLevels, async v => { await saveSettings({ summaryAt: +v }); renderSettings(); })) : null,
        st.autoCompact && st.summaryAt === 0 ? row("Préparation en arrière-plan", "Prépare le prochain checkpoint à l'avance (à 70 % du contexte) pour que la compaction soit instantanée. Consomme un peu plus de tokens.", sw(st.bgPrepare, v => saveSettings({ bgPrepare: v }))) : null,
        row("Limite de contexte", "Taille de contexte supposée du modèle, en tokens", num(st.contextLimit, v => saveSettings({ contextLimit: parseInt(v) || 200000 }))),
        row("Tokens conservés", "Budget des messages récents gardés à côté d'un checkpoint (15 000 par défaut)", num(st.retainedTokens, v => saveSettings({ retainedTokens: parseInt(v) || 15000 }))),
        row("Réserve de contexte", "Vide = 15 %. Nombre de tokens (16000) ou pourcentage (15%)", num(st.contextReserve, v => saveSettings({ contextReserve: v.trim() }), "Défaut")),
        row("Modèle de résumé", "Quel modèle écrit les checkpoints", sel(st.summaryModel || "", [["", "Modèle de la conversation"], ...modelOpts], v => saveSettings({ summaryModel: v })))));
  }

  if (setPage === "about") {
    const u = S.update;
    page.append(h("h2", {}, "À propos"), h("p", { class: "sub" }, "CAMRA Client"),
      h("div", { class: "card" },
        row("Version", S.updateError ? "Vérification impossible : " + S.updateError : u ? (u.available ? I18N.f(u.failed ? "La version {X} ne s'est pas ouverte correctement sur cet ordinateur" : "Version {X} disponible", u.latest) + (updateNotes() ? " — " + updateNotes() : "") : "À jour") : null,
          h("div", { style: "display:flex;gap:8px;align-items:center" }, h("span", { class: "muted" }, S.version),
            u && u.available ? h("button", { class: "btn primary", onclick: installUpdate }, u.failed ? "Réessayer" : "Installer") : h("button", { class: "btn", disabled: !!S.updateBusy, onclick: () => checkUpdate(true) }, S.updateBusy ? "Vérification…" : "Rechercher"))),
        row("Données locales", "Conversations, réglages et historique des modifications", h("button", { class: "btn", onclick: () => rpc("open.folder", {}) }, "Ouvrir le dossier")),
        row("Outils de développement", "Inspecter l'interface", h("button", { class: "btn", onclick: () => rpc("devtools") }, "Ouvrir")),
        row("Code source", "github.com/camraa/camraclient", h("button", { class: "btn", onclick: () => rpc("open.external", { url: "https://github.com/camraa/camraclient" }) }, "GitHub ↗")),
        row("Site", null, h("button", { class: "btn", onclick: () => site("/") }, "camra.fr ↗"))));
  }

  const q = $("#set-search").value.toLowerCase().trim();
  if (q) $$(".row", page).forEach(r => r.classList.toggle("hidden", !r.textContent.toLowerCase().includes(q)));
};

function recordKey(btn, done) {
  const prev = btn.textContent;
  btn.textContent = "Appuie sur les touches…";
  btn.classList.add("rec");
  recording = { done: c => { recording = null; btn.classList.remove("rec"); btn.textContent = prev; if (c) done(c); } };
}

function renderAccountPage(page, st) {
  const linked = st.linkedName || st.linkedKeyName;
  const b = findBalance(S.account);
  const camra = h("div", { class: "prov-card" },
    h("div", { class: "top" }, st.linkedAvatar ? h("img", { src: st.linkedAvatar, class: "avatar" }) : h("div", { class: "brand-mark", style: "width:26px;height:26px;margin:0" }),
      h("b", {}, "CAMRA"), h("span", { class: "pill " + (st.hasKey ? "ok" : "warn") }, st.hasKey ? (linked ? "connecté" : "clé manuelle") : "non connecté")),
    h("p", {}, st.hasKey ? `${st.linkedName ? st.linkedName + " · " : ""}${I18N.f("clé {X}", st.linkedKeyName || st.keyMasked)}` : "Connecte ton compte camra.fr pour utiliser tes tokens."),
    b ? h("div", {}, h("div", { style: "font-size:20px;font-weight:600" }, b.value.toLocaleString(I18N.locale)), h("div", { class: "muted", style: "font-size:12px" }, "tokens restants")) : null,
    h("div", { style: "display:flex;gap:6px;flex-wrap:wrap" },
      linked
        ? h("button", { class: "btn sm danger", onclick: async () => { if (await confirmDialog("Délier ce PC ?", "La clé API sera supprimée de cet ordinateur. Elle reste active sur ton compte.", "Délier")) { S.settings = await rpc("link.unlink"); refreshAccount(); renderSettings(); } } }, "Délier")
        : h("button", { class: "btn sm primary", onclick: startLink }, "Se connecter"),
      h("button", { class: "btn sm", onclick: () => site("packs") }, "Recharger ↗")));
  const grid = h("div", { class: "prov-grid" }, camra);
  const integ = h("div", { class: "prov-grid" }, h("div", { class: "muted" }, "Chargement…"));
  page.append(h("h2", {}, "Fournisseurs & compte"), h("p", { class: "sub" }, "Ton compte CAMRA et les outils de code qui peuvent l'utiliser. La clé est chiffrée sur ce PC (Windows DPAPI)."),
    grid,
    h("h4", {}, "Outils connectés"),
    h("p", { class: "muted", style: "margin:-4px 0 12px;font-size:12.5px" }, "Configure en un clic Claude Code, Codex ou les outils compatibles OpenAI pour qu'ils utilisent ta clé CAMRA. Une sauvegarde est faite avant chaque modification."),
    integ);
  const loadInteg = async () => {
    try { S.integrations = await rpc("integrations.status"); } catch (e) { integ.innerHTML = ""; integ.append(h("div", { class: "muted" }, e.message)); return; }
    integ.innerHTML = "";
    for (const it of S.integrations) {
      integ.append(h("div", { class: "prov-card" },
        h("div", { class: "top" }, h("b", {}, it.name), h("span", { class: "pill " + (it.configured ? "ok" : "") }, it.configured ? "configuré" : it.installed ? "installé" : "non installé")),
        h("p", {}, it.detail),
        h("div", { class: "muted", style: "font:11px var(--mono);overflow:hidden;text-overflow:ellipsis;white-space:nowrap", title: it.file }, it.file),
        h("div", { style: "display:flex;gap:6px;flex-wrap:wrap" },
          h("button", { class: "btn sm", onclick: async () => { try { const p = await rpc("integrations.preview", { target: it.id }); modal(h("div", { class: "dialog", style: "width:min(720px,94vw)" }, h("h3", {}, "Aperçu — " + it.name), h("p", {}, "Ce qui sera écrit (la clé est masquée) :"), h("pre", { style: "max-height:50vh;overflow:auto;font:12px var(--mono);white-space:pre-wrap;background:var(--bg);border:1px solid var(--line);border-radius:8px;padding:10px" }, p))); } catch (e) { toast(e.message, "err"); } } }, "Aperçu"),
          h("button", { class: "btn sm primary", disabled: !st.hasKey, onclick: async () => {
            if (!(await confirmDialog(`Configurer ${it.name} ?`, it.detail, "Configurer"))) return;
            try { S.integrations = await rpc("integrations.apply", { target: it.id }); toast(`${it.name} utilise maintenant CAMRA ✓`, "ok"); loadInteg(); } catch (e) { toast(e.message, "err"); }
          } }, it.configured ? "Réappliquer" : "Configurer"),
          it.configured ? h("button", { class: "btn sm", onclick: async () => { try { await rpc("integrations.remove", { target: it.id }); toast("Configuration retirée", "ok"); loadInteg(); } catch (e) { toast(e.message, "err"); } } }, "Retirer") : null)));
    }
  };
  loadInteg();

  const keyIn = h("input", { type: "password", id: "key-input", placeholder: st.hasKey ? `Clé enregistrée : ${st.keyMasked}` : "sk-…", autocomplete: "off" });
  const save = h("button", { class: "btn primary" }, "Enregistrer");
  save.onclick = async () => {
    save.disabled = true; save.textContent = "Vérification…";
    try {
      await rpc("key.set", { key: keyIn.value });
      S.settings = await rpc("settings.get");
      toast(keyIn.value ? "Clé API enregistrée" : "Clé supprimée", "ok");
      keyIn.value = "";
      await refreshAccount(); await loadModels();
      renderSettings();
    } catch (e) { toast("Clé refusée : " + e.message, "err"); }
    save.disabled = false; save.textContent = "Enregistrer";
  };
  keyIn.onkeydown = e => { if (e.key === "Enter") save.click(); };
  page.append(h("h4", {}, "Clé API manuelle"),
    h("div", { class: "card" },
      row("Clé API", st.hasKey ? "Une clé est enregistrée. Colle une nouvelle clé pour la remplacer, ou laisse vide et enregistre pour la supprimer." : "Colle la clé reçue dans ton espace client camra.fr.", h("div", { class: "key-input" }, keyIn, save)),
      row("Espace client", "Acheter des tokens, gérer tes clés, voir ta consommation", h("div", { style: "display:flex;gap:8px;flex-wrap:wrap;justify-content:flex-end" },
        h("button", { class: "btn", onclick: () => site("keys") }, "Mes clés ↗"),
        h("button", { class: "btn", onclick: () => site("logs") }, "Consommation ↗")))));
  if (st.hasKey) {
    const info = h("div", {});
    page.append(h("h4", {}, "Détails du compte"), info);
    rpc("account.get").then(acc => {
      const kv = h("div", { class: "kv" });
      const line = (label, v) => { if (v != null && v !== "") kv.append(h("span", { class: "k" }, I18N.t(label)), h("span", {}, typeof v === "number" ? v.toLocaleString(I18N.locale) : String(v))); };
      const tokens = Object.values(acc || {}).find(v => v && typeof v === "object" && "remaining" in v) || { remaining: acc?.remaining_tokens }; // the balance has a name that changes: only its fields are shown
      line("Nom de la clé", acc?.name);
      line("Tokens achetés", tokens.limit);
      line("Tokens utilisés", tokens.used);
      line("Tokens réservés", tokens.reserved);
      line("Tokens restants", tokens.remaining);
      info.append(h("div", { class: "card" }, h("div", { class: "row" }, h("div", { class: "lbl" }, kv), h("button", { class: "btn", onclick: () => { refreshAccount().then(renderSettings); } }, "Actualiser"))));
    }).catch(e => info.append(h("div", { class: "card" }, h("div", { class: "row" }, h("div", { class: "lbl", style: "color:var(--err)" }, e.message)))));
  }
}

/* hidden models are removed from the picker */
const _openModelMenu = openModelMenu;
openModelMenu = function (anchor) {
  const hidden = new Set(S.settings.hiddenModels || []);
  const all = S.models;
  const cur = ctxModel();
  if (hidden.size) S.models = all.filter(m => !hidden.has(m.id) || m.id === cur);
  try { _openModelMenu(anchor); } finally { S.models = all; }
};

/* ------------------------------------------------------------------ boot */
function bindV2() {
  $("#btn-menu").onclick = e => { const r = e.currentTarget.getBoundingClientRect(); showMenu(r.left, r.bottom + 4, appMenu()); };
  $("#btn-skills").onclick = () => S.view === "extensions" ? closeSettings() : openExtensions();
  $("#btn-panels").onclick = e => {
    const r = e.currentTarget.getBoundingClientRect();
    showMenu(r.left - 160, r.bottom + 4, [
      { header: "Panneaux" },
      { label: "Fichiers & modifications", key: K("panel"), check: !$("#rightpanel").classList.contains("hidden"), run: () => toggleRightPanel() },
      { label: "Terminal", key: K("terminal"), check: !$("#terminal").classList.contains("hidden"), run: () => toggleTerminal() },
      { label: "Historique", key: K("sidebar"), check: !$("#sidebar").classList.contains("hidden"), run: toggleSidebar },
      { label: "Barre d'état", check: S.settings.showStatusBar !== false, run: () => saveSettings({ showStatusBar: S.settings.showStatusBar === false }) },
      "-",
      { header: `Activité en arrière-plan (${S.procs.size})` },
      ...(S.procs.size ? [...S.procs.values()].map(p => ({ label: (p.command.length > 46 ? p.command.slice(0, 44) + "…" : p.command), key: "arrêter", run: () => rpc("proc.kill", { id: p.id }) })) : [{ label: "Aucun processus", disabled: true }]),
    ]);
  };
  $("#rp-close").onclick = () => toggleRightPanel(false);
  $("#ext-back").onclick = () => closeSettings();
  $$("#ext-tabs button[data-tab]").forEach(b => b.onclick = () => openExtensions(b.dataset.tab));
  $("#sb-model").onclick = () => { const a = $("#pick-model"); if (a && a.offsetParent) openModelMenu(a); else openSettings("models"); };
  $("#sb-activity").onclick = e => $("#btn-panels").onclick({ currentTarget: $("#btn-panels") });
  $("#sb-update").onclick = installUpdate;
  bindTerminal();
}

/* hook into init: run after app.js init finished */
const _init = init;
init = async function () {
  await _init();
  bindV2();
  if (S.settings.terminalOpen) toggleTerminal(true);
  try { (await rpc("proc.list") || []).forEach(p => S.procs.set(p.id, p)); } catch { }
  renderActivity();
  refreshMcp();
  applyAppearance();
  renderSidebar();
  if (S.settings.autoUpdate) {
    setTimeout(() => checkUpdate(false), 4000);
    setTimeout(() => { if (S.updateError) checkUpdate(false); }, 5 * 60_000); // the connection was down at the start
    // left open for days (tray, autostart): look again every 6 h, the update itself is installed at the next start
    setInterval(() => { if (S.settings.autoUpdate) checkUpdate(false); }, 6 * 3600 * 1000);
  }
  setInterval(updateStatus, 5000);
};

/* keep the original "previous view" when jumping from extensions to settings */
const _openSettings = openSettings;
openSettings = function (page) {
  const from = S.view, prev = S.prevView;
  _openSettings(page);
  if (from === "extensions") S.prevView = prev;
};
