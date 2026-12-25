"use strict";
/* CAMRA Client — UI */

const $ = (s, r = document) => r.querySelector(s);
const $$ = (s, r = document) => [...r.querySelectorAll(s)];
const h = (tag, attrs = {}, ...kids) => {
  const el = document.createElement(tag);
  for (const [k, v] of Object.entries(attrs || {})) {
    if (v == null || v === false) continue;
    if (k === "class") el.className = v;
    else if (k === "html") el.innerHTML = v;
    else if (k.startsWith("on")) el.addEventListener(k.slice(2), v);
    else el.setAttribute(k, v === true ? "" : v);
  }
  for (const k of kids.flat()) if (k != null && k !== false) el.append(k.nodeType ? k : document.createTextNode(k));
  return el;
};
const esc = MD.esc;
const ICON_X = '<svg viewBox="0 0 24 24"><path d="M6 6l12 12M18 6 6 18" stroke="currentColor" stroke-width="2" stroke-linecap="round"/></svg>';

/* ------------------------------------------------------------------ RPC */
const host = window.chrome && window.chrome.webview;
let rpcSeq = 0;
const pending = new Map();
const listeners = {};
function rpc(method, params = {}) {
  if (!host) return Mock.call(method, params);
  return new Promise((resolve, reject) => {
    const id = ++rpcSeq;
    pending.set(id, { resolve, reject });
    host.postMessage({ id, method, params });
  });
}
function on(ev, fn) { (listeners[ev] ||= []).push(fn); }
function dispatch(msg) {
  if (msg.event) { (listeners[msg.event] || []).forEach(f => { try { f(msg.data); } catch (e) { console.error(e); } }); return; }
  const p = pending.get(msg.id);
  if (!p) return;
  pending.delete(msg.id);
  msg.error ? p.reject(new Error(msg.error)) : p.resolve(msg.result);
}
if (host) host.addEventListener("message", e => dispatch(e.data));

/* ------------------------------------------------------------------ state */
const S = {
  version: "", settings: {}, sessions: new Map(), tabs: [], active: "new",
  cur: null,            // full session object of active chat
  running: new Set(),
  models: [], modelsLoaded: false, account: null,
  draft: { model: "", mode: "agent", effort: "default", cwd: "" },
  attachments: [],      // {name, image?, text?}
  live: null,           // streaming state {sessionId, text, reasoning, el}
  view: "home",
};

function toast(text, kind = "") {
  const t = h("div", { class: "toast " + kind }, text);
  $("#toasts").append(t);
  setTimeout(() => t.remove(), kind === "err" ? 7000 : 3500);
}
// "6,80" everywhere but in English and Chinese
const fixed = (n, d) => ["en", "zh"].includes(I18N.lang) ? n.toFixed(d) : n.toFixed(d).replace(".", ",");
const fmtNum = n => n >= 1e9 ? fixed(n / 1e9, 2) + " " + ({ fr: "Md", de: "Mrd", it: "Mld", ru: "млрд" }[I18N.lang] || "B") : n >= 1e6 ? fixed(n / 1e6, 2) + " M" : n >= 1e4 ? fixed(n / 1e3, 1) + " k" : String(Math.round(n));
const timeAgo = ts => {
  const d = (Date.now() - ts) / 1000;
  if (d < 60) return I18N.t("à l'instant");
  if (d < 3600) return Math.floor(d / 60) + " min";
  if (d < 86400) return Math.floor(d / 3600) + " h";
  if (d < 86400 * 7) return Math.floor(d / 86400) + " " + ({ fr: "j", de: "T", it: "g", zh: "天", ru: "д" }[I18N.lang] || "d");
  return new Date(ts).toLocaleDateString(I18N.locale);
};
/* camra.fr customer area: /panel?tab=… */
const SITE_TABS = { overview: "/panel?tab=overview", packs: "/panel?tab=subscriptions", keys: "/panel?tab=keys", logs: "/panel?tab=logs", setup: "/panel?tab=setup", wallet: "/panel?tab=wallet", profile: "/panel?tab=profile", support: "/panel?tab=support", login: "/login" };
const site = tab => rpc("site.open", { path: SITE_TABS[tab] || tab || "/panel" }).catch(e => toast(e.message, "err"));
const siteMenuItems = () => [
  { header: "Espace client camra.fr" },
  { label: "Acheter des tokens", run: () => site("packs") },
  { label: "Mes clés API", run: () => site("keys") },
  { label: "Consommation", run: () => site("logs") },
  { label: "Portefeuille", run: () => site("wallet") },
  { label: "Exercices de reverse ↗", run: () => site("/exercices/") },
  { label: "Support", run: () => site("support") },
];
const baseName = p => (p || "").replace(/[\\/]+$/, "").split(/[\\/]/).pop() || p;

/* ------------------------------------------------------------------ init */
async function init() {
  const r = await rpc("init");
  S.version = r.version;
  S.settings = r.settings;
  // only Camra's models are sold since 15/12/2026: an older default (gpt-…, claude-…) moves to camra-gpt
  if (!Models.sold(S.settings.defaultModel)) saveSettings({ defaultModel: Models.DEFAULT });
  S.home = r.home;
  S.windows = r.windows;
  r.sessions.forEach(s => S.sessions.set(s.id, s));
  S.draft = { model: S.settings.defaultModel, mode: S.settings.defaultMode, effort: S.settings.effort, cwd: S.settings.lastCwd || "" };
  S.tabs = (S.settings.openTabs || []).filter(id => S.sessions.has(id));
  applyAppearance();
  mountComposer("home");
  bindGlobal();
  renderTabs();
  const start = S.settings.activeTab && S.tabs.includes(S.settings.activeTab) ? S.settings.activeTab : "new";
  await activate(start);
  Bg.start();
  refreshAccount();
  loadModels();
  if (!S.settings.hasKey) setTimeout(showWelcome, 300);
}

function persistTabs() {
  S.settings.openTabs = S.tabs.slice();
  S.settings.activeTab = S.active === "new" ? "" : S.active;
  rpc("settings.save", { openTabs: S.settings.openTabs, activeTab: S.settings.activeTab }).catch(() => {});
}

async function saveSettings(patch) {
  Object.assign(S.settings, patch);
  try { S.settings = await rpc("settings.save", patch); } catch (e) { toast(e.message, "err"); }
  applyAppearance();
}

function applyAppearance() {
  const st = S.settings;
  const { bg } = Themes.apply(st);
  if (bg !== st.windowColor) { st.windowColor = bg; rpc("window.theme", { color: bg }).catch(() => {}); }   // title bar, and the window before the page is there
  document.body.classList.toggle("tl-narrow", st.timelineWidth === "narrow");
  document.body.classList.toggle("tl-wide", st.timelineWidth === "wide");
  const ta = $("#input"); if (ta) ta.spellcheck = !!st.spellCheck;
  Bg.mode = st.background || "grid";
  if (st.layout === "side") { $("#sidebar").classList.remove("hidden"); renderSidebar(); }
}

/* ------------------------------------------------------------------ account / models */
function findBalance(o, depth = 0) {
  if (!o || typeof o !== "object" || depth > 4) return null;
  const keys = Object.keys(o);
  // /v1/account: { remaining_tokens, "…Tokens": { remaining } }. The object is the balance Camra's models use;
  // remaining_tokens is the old Regular balance, 0 for a customer who only bought today's packs.
  for (const k of keys) if (/tokens$/i.test(k) && o[k] && typeof o[k].remaining === "number") return { key: k, value: o[k].remaining };
  const pref = ["remaining_tokens", "tokens_remaining", "token_balance", "balance", "remaining", "available", "credits", "tokens"];
  for (const k of pref) if (typeof o[k] === "number") return { key: k, value: o[k] };
  for (const k of keys) if (typeof o[k] === "number" && /balance|remain|credit|avail|left/i.test(k)) return { key: k, value: o[k] };
  for (const k of keys) { const r = findBalance(o[k], depth + 1); if (r) return r; }
  return null;
}
async function refreshAccount() {
  const pill = $("#balance-pill"), txt = $("#balance-text");
  $("#btn-account").title = S.settings.linkedName ? "Compte : " + S.settings.linkedName : "Compte";
  if (!S.settings.hasKey) { pill.className = "balance-pill bad"; txt.textContent = "Se connecter"; return; }
  try {
    S.account = await rpc("account.get");
    const b = findBalance(S.account);
    pill.className = "balance-pill ok";
    txt.textContent = b ? fmtNum(b.value) + " tokens" : "Connecté";
  } catch (e) {
    pill.className = "balance-pill bad";
    txt.textContent = /401|403/.test(e.message) ? "Clé invalide" : "Hors ligne";
  }
}
async function loadModels() {
  try {
    const r = await rpc("models.list");
    const list = Array.isArray(r) ? r : (r && (r.data || r.models)) || [];
    S.models = Models.normalize(list);
    S.modelsLoaded = true;
  } catch {
    S.models = Models.normalize(Models.FALLBACK);
    S.modelsLoaded = false;
  }
  updateComposer();
}

/* ------------------------------------------------------------------ tabs */
function renderTabs() {
  const nav = $("#tabs");
  nav.innerHTML = "";
  const mk = (id, title, letter) => {
    const el = h("div", { class: "tab" + (S.active === id ? " active" : "") + (S.running.has(id) ? " running" : ""), title, "data-id": id },
      h("span", { class: "badge" }, letter), h("span", { class: "t" }, title),
      h("button", { class: "x", html: ICON_X, title: "Fermer", onclick: e => { e.stopPropagation(); closeTab(id); } }));
    el.addEventListener("click", () => activate(id));
    el.addEventListener("auxclick", e => { if (e.button === 1) closeTab(id); });
    el.addEventListener("contextmenu", e => { e.preventDefault(); if (id !== "new") sessionMenu(id, e.clientX, e.clientY); });
    nav.append(el);
  };
  for (const id of S.tabs) {
    const s = S.sessions.get(id);
    if (s) mk(id, s.title, (s.cwd ? baseName(s.cwd) : s.title || "C")[0].toUpperCase());
  }
  if (S.active === "new" || !S.tabs.length) mk("new", "Nouvelle conversation", "+");
  const a = nav.querySelector(".tab.active");
  if (a) a.scrollIntoView({ block: "nearest", inline: "nearest" });
}

async function activate(id) {
  if (S.view === "settings") closeSettings(true);
  S.active = id;
  S.attachments = [];
  if (id === "new") {
    S.cur = null;
    showView("home");
    mountComposer("home");
    renderHome();
  } else {
    if (!S.tabs.includes(id)) S.tabs.push(id);
    showView("chat");
    mountComposer("chat");
    try { S.cur = await rpc("session.get", { id }); }
    catch (e) { toast(e.message, "err"); S.tabs = S.tabs.filter(t => t !== id); return activate("new"); }
    if (S.cur.running) S.running.add(id); else S.running.delete(id);
    renderTimeline();
  }
  renderTabs();
  renderSidebar();
  updateComposer();
  persistTabs();
  rpc("window.title", { title: id === "new" ? "CAMRA" : `${S.sessions.get(id)?.title || ""} — CAMRA` }).catch(() => {});
  setTimeout(() => $("#input")?.focus(), 30);
}

function closeTab(id) {
  if (id === "new") { if (S.tabs.length) activate(S.tabs[S.tabs.length - 1]); return; }
  const idx = S.tabs.indexOf(id);
  S.tabs = S.tabs.filter(t => t !== id);
  if (S.active === id) activate(S.tabs[Math.min(idx, S.tabs.length - 1)] || "new");
  else { renderTabs(); persistTabs(); }
}

function newTab() { activate("new"); }

/* ------------------------------------------------------------------ views */
function showView(v) {
  S.view = v;
  for (const id of ["home", "chat", "settings"]) $("#" + id).classList.toggle("hidden", id !== v);
}

function renderHome() {
  const cwd = S.draft.cwd;
  $("#home-project-name").textContent = cwd ? baseName(cwd) : "Choisir un dossier de projet";
  $("#home-project-path").textContent = cwd || "";
  const box = $("#home-recent");
  box.innerHTML = "";
  const recent = [...S.sessions.values()].filter(s => !s.archived && !s.private && inSpace(s.id)).sort((a, b) => b.updatedAt - a.updatedAt).slice(0, 6);
  if (recent.length) {
    box.append(h("div", { class: "home-label" }, "Récentes"));
    for (const s of recent)
      box.append(h("button", { class: "recent-card", onclick: () => activate(s.id) },
        h("div", { class: "t" }, s.title), h("div", { class: "m" }, `${Models.pretty(s.model)} · ${s.cwd ? baseName(s.cwd) + " · " : ""}${timeAgo(s.updatedAt)}`)));
  }
}

/* ------------------------------------------------------------------ sidebar */
function renderSidebar() {
  const sb = $("#sidebar");
  if (sb.classList.contains("hidden")) return;
  const q = $("#side-filter").value.toLowerCase();
  const arch = $("#side-archived").checked;
  const list = $("#side-list");
  list.innerHTML = "";
  const items = sideItems(q, arch);
  let group = null;
  for (const s of items) {
    const g = isPinned(s) ? "Épinglées" : groupOf(s.updatedAt);
    if (g !== group) { list.append(h("div", { class: "side-group" }, g)); group = g; }
    const el = h("div", { class: "side-item" + (S.active === s.id ? " active" : "") },
      h("div", { class: "t" }, (S.running.has(s.id) ? "● " : "") + s.title),
      h("div", { class: "m" }, `${Models.pretty(s.model)}${s.cwd ? " · " + baseName(s.cwd) : ""} · ${timeAgo(s.updatedAt)}`));
    el.onclick = () => activate(s.id);
    el.oncontextmenu = e => { e.preventDefault(); sessionMenu(s.id, e.clientX, e.clientY); };
    list.append(el, ...sideExtras(el, s));
  }
  if (!items.length) list.append(h("div", { class: "empty" }, arch ? "Aucune conversation archivée" : "Aucune conversation"));
}
function groupOf(ts) {
  const d = new Date(ts), now = new Date();
  const days = Math.round((new Date(now.toDateString()) - new Date(d.toDateString())) / 864e5);
  return days === 0 ? "Aujourd'hui" : days === 1 ? "Hier" : days < 7 ? "Cette semaine" : days < 31 ? "Ce mois-ci" : "Plus ancien";
}

function sessionMenu(id, x, y) {
  const s = S.sessions.get(id);
  if (!s) return;
  showMenu(x, y, [
    { label: "Renommer", run: () => renameSession(id) },
    { label: isPinned(s) ? "Désépingler" : "Épingler", run: () => togglePin(id) },
    ...libraryMenu(id),
    { label: s.archived ? "Désarchiver" : "Archiver", run: async () => { await updateSession(id, { archived: !s.archived }); if (!s.archived) closeTab(id); } },
    { label: "Ouvrir le dossier du projet", disabled: !s.cwd, run: () => rpc("open.folder", { path: s.cwd }) },
    { label: "Mettre dans un projet…", disabled: !S.settings.hasKey, run: () => moveToSpace(id) },
    { label: "Exporter", sub: exportItems(id) },
    "-",
    { label: "Supprimer", danger: true, run: () => deleteSession(id) },
  ]);
}
async function updateSession(id, patch) {
  try {
    const sum = await rpc("session.update", { id, ...patch });
    S.sessions.set(id, sum);
    if (S.cur && S.cur.id === id) Object.assign(S.cur, patch);
    renderTabs(); renderSidebar(); updateComposer();
    if (S.view === "chat" && S.cur?.id === id) renderHead();
  } catch (e) { toast(e.message, "err"); }
}
async function renameSession(id) {
  const s = S.sessions.get(id);
  const v = await promptDialog("Renommer la conversation", "", s.title);
  if (v != null && v.trim()) updateSession(id, { title: v.trim() });
}
async function deleteSession(id) {
  const s = S.sessions.get(id);
  if (!(await confirmDialog("Supprimer la conversation ?", `« ${s.title} » sera supprimée définitivement.`, "Supprimer"))) return;
  try { await rpc("session.delete", { id }); } catch (e) { return toast(e.message, "err"); }
  S.sessions.delete(id);
  closeTab(id);
  renderSidebar();
  if (S.view === "home") renderHome();
}

/* ------------------------------------------------------------------ composer */
function mountComposer(where) {
  let c = $("#composer");
  if (!c) {
    c = $("#tpl-composer").content.firstElementChild.cloneNode(true);
    bindComposer(c);
  }
  const slot = where === "home" ? $("#home-composer-slot") : $("#chat-composer-slot");
  if (c.parentElement !== slot) slot.append(c);
  renderAttachments();
}

function ctxModel() { return S.cur ? S.cur.model : S.draft.model; }
function ctxMode() { return S.cur ? S.cur.mode : S.draft.mode; }
function ctxEffort() { return S.cur ? S.cur.effort : S.draft.effort; }

function updateComposer() {
  if (!$("#composer")) return;
  const m = ctxModel();
  const fam = Models.family(m);
  $("#pick-model-label").innerHTML = `<span class="prov">${esc(fam)} / </span>${esc(Models.pretty(m))}`;
  const mode = ctxMode(), eff = ctxEffort();
  $("#pick-mode-label").textContent = (mode === "agent" ? "Agent" : "Chat") + (eff && eff !== "default" ? " · " + effortLabel(eff) : "");
  const running = S.cur && S.running.has(S.cur.id);
  $("#btn-send").classList.toggle("hidden", !!running);
  $("#btn-stop").classList.toggle("hidden", !running);
  updateCtxMeter();
}
const effortLabel = e => ({ low: "Rapide", medium: "Équilibré", high: "Approfondi", default: "Par défaut" }[e] || e);

// same estimate as Agent.Estimate: an image counts 1,500 tokens, whatever its size
function msgTokens(m) {
  if (!Array.isArray(m.content)) return JSON.stringify(m).length / 4;
  const text = m.content.filter(p => p.type !== "image_url");
  return JSON.stringify({ ...m, content: text }).length / 4 + (m.content.length - text.length) * 1500;
}
function ctxInfo() {
  if (!S.cur) return null;
  const n = (S.cur.messages || []).slice(S.cur.summaryUpTo || 0).reduce((t, m) => t + msgTokens(m), (S.cur.summary || "").length / 4);
  const tok = Math.round(n), lim = S.settings.contextLimit || 200000;
  return { tok, lim, pct: Math.min(100, Math.round(tok / lim * 100)) };
}
function updateCtxMeter() {
  const el = $("#ctx-meter");
  if (!el) return;
  if (!S.cur) { el.textContent = ""; return; }
  const { tok, lim, pct } = ctxInfo();
  el.textContent = tok > 0 ? `${fmtNum(tok)} · ${pct}%` : "";
  el.title = `Contexte estimé : ${tok} / ${lim} tokens`;
}

/* Commands with a French name have an English one, shown in every other language; both always work. */
const COMMANDS_EN = { "/debogueur": "/debugger", "/traduire": "/translate", "/importer": "/import", "/recherche": "/research", "/bibliotheque": "/library",
  "/securite": "/security", "/dependances": "/dependencies", "/regles": "/detection", "/travail": "/work", "/signaler": "/report" };
const commandName = n => I18N.lang === "fr" ? n : COMMANDS_EN[n] || n;
const commandId = n => Object.keys(COMMANDS_EN).find(k => COMMANDS_EN[k] === n) || n;
const allCommands = () => [...COMMANDS, ...pluginCommands()];   // plugins.js
const COMMANDS = [
  { n: "/new", d: "Nouvelle conversation" },
  { n: "/clear", d: "Vider la conversation actuelle" },
  { n: "/compact", d: "Créer un checkpoint (résumé) maintenant" },
  { n: "/model", d: "Changer de modèle" },
  { n: "/agent", d: "Passer en mode Agent (outils fichiers + shell)" },
  { n: "/chat", d: "Passer en mode Chat simple" },
  { n: "/instructions", d: "Modifier les instructions personnalisées" },
  { n: "/cwd", d: "Changer le dossier du projet" },
  { n: "/rename", d: "Renommer la conversation" },
  { n: "/settings", d: "Ouvrir les réglages" },
  { n: "/account", d: "Compte, clé API et solde" },
  { n: "/help", d: "Aide et raccourcis" },
];

function bindComposer(c) {
  const ta = $("#input", c);
  const autosize = () => { ta.style.height = "auto"; ta.style.height = Math.min(ta.scrollHeight, 260) + "px"; };
  let popSel = 0;
  const pop = $("#cmd-pop", c);
  const popItems = () => {
    const v = ta.value;
    if (!/^\/\S*$/.test(v)) return [];
    return allCommands().filter(x => commandName(x.n).startsWith(v.toLowerCase()) || x.n.startsWith(v.toLowerCase()));
  };
  const renderPop = () => {
    const items = popItems();
    pop.classList.toggle("hidden", !items.length);
    pop.innerHTML = "";
    popSel = Math.min(popSel, Math.max(0, items.length - 1));
    items.forEach((it, i) => {
      const el = h("div", { class: "cmd-item" + (i === popSel ? " sel" : "") }, h("span", { class: "n" }, commandName(it.n)), h("span", { class: "d" }, it.d));
      el.onmousedown = e => { e.preventDefault(); ta.value = commandName(it.n); pop.classList.add("hidden"); submit(); };
      pop.append(el);
    });
  };
  ta.addEventListener("input", () => { autosize(); renderPop(); });
  ta.addEventListener("keydown", e => {
    const items = popItems();
    if (!pop.classList.contains("hidden") && items.length) {
      if (e.key === "ArrowDown") { e.preventDefault(); popSel = (popSel + 1) % items.length; renderPop(); return; }
      if (e.key === "ArrowUp") { e.preventDefault(); popSel = (popSel - 1 + items.length) % items.length; renderPop(); return; }
      if (e.key === "Tab") { e.preventDefault(); ta.value = commandName(items[popSel].n) + " "; renderPop(); return; }
      if (e.key === "Enter" && !e.shiftKey) { e.preventDefault(); ta.value = commandName(items[popSel].n); pop.classList.add("hidden"); submit(); return; }
    }
    if (e.key === "Enter" && !e.shiftKey && !e.isComposing) { e.preventDefault(); submit(); }
    if (e.key === "Escape" && S.cur && S.running.has(S.cur.id)) rpc("chat.stop", { id: S.cur.id });
  });
  ta.addEventListener("blur", () => setTimeout(() => pop.classList.add("hidden"), 120));
  ta.addEventListener("paste", e => {
    const files = [...(e.clipboardData?.files || [])].filter(f => f.type.startsWith("image/") || DOC_FILE.test(f.name));
    if (!files.length) return;
    e.preventDefault();
    files.forEach(f => f.type.startsWith("image/") ? readImageFile(f) : readTextFile(f));
  });
  c.addEventListener("dragover", e => { e.preventDefault(); if (!$(".drop-hint", c)) c.append(h("div", { class: "drop-hint" }, "Déposer les fichiers ici")); });
  c.addEventListener("dragleave", e => { if (!c.contains(e.relatedTarget)) $(".drop-hint", c)?.remove(); });
  c.addEventListener("drop", e => {
    e.preventDefault(); $(".drop-hint", c)?.remove();
    [...e.dataTransfer.files].forEach(f => f.type.startsWith("image/") ? readImageFile(f) : readTextFile(f));
  });
  $("#btn-send", c).onclick = submit;
  $("#btn-stop", c).onclick = () => S.cur && rpc("chat.stop", { id: S.cur.id });
  $("#btn-plus", c).onclick = e => {
    const r = e.currentTarget.getBoundingClientRect();
    showMenu(r.left, r.top, [
      { label: "Images et fichiers", key: "Ctrl+U", run: () => pickFiles(false) },
      { label: "Bibliothèque de prompts", run: () => openPrompts() },
      { label: "Recherche approfondie", run: () => openResearch() },
      { label: "Analyser un programme", run: () => showReverse() },
      { label: "Donner un objectif", run: () => openGoal() },
      { label: "Lancer une équipe", run: () => openSwarm() },
      { label: "Reproduire un bug", run: () => openBug() },
      { label: "Traduire du code", run: () => openTranslate() },
      { label: "Commandes", key: "/", run: () => { ta.value = "/"; ta.focus(); renderPop(); } },
      { label: "Contexte (fichier du projet)", key: "@", run: () => pickFiles(false) },
      { label: "Sécurité du projet", run: () => openSecurity() },
      { label: "Commande shell", key: "!", run: () => { ta.value = "!"; ta.focus(); } },
    ], "up");
  };
  $("#pick-model", c).onclick = e => openModelMenu(e.currentTarget);
  $("#pick-mode", c).onclick = e => openModeMenu(e.currentTarget);
}

function readImageFile(f) {
  if (f.size > 15e6) return toast("Image trop lourde (15 Mo max)", "err");
  const r = new FileReader();
  r.onload = () => { S.attachments.push({ name: f.name || "image.png", image: r.result }); renderAttachments(); };
  r.readAsDataURL(f);
}
const DOC_FILE = /\.(pdf|docx|docm|xlsx|xlsm|pptx|pptm)$/i;
function readTextFile(f) {
  if (CAMRA_TABLES.RE_FILE.test(f.name) && f.size <= 30e6) return f.arrayBuffer().then(b => attachTable(f.name, b)).then(renderAttachments);
  if (DOC_FILE.test(f.name)) {
    if (f.size > 30e6) return toast("Fichier trop gros (30 Mo max).", "err");
    const d = new FileReader();
    d.onload = async () => {
      try {
        const r = await rpc("doc.extract", { name: f.name, data: d.result });
        S.attachments.push({ name: f.name, text: r.text, truncated: r.truncated });
        renderAttachments();
      } catch (e) { toast(`${f.name} : ${I18N.t(e.message)}`, "err"); }
    };
    d.readAsDataURL(f);
    return;
  }
  if (f.size > 1e6) return toast("Fichier trop gros (1 Mo max)", "err");
  const r = new FileReader();
  r.onload = () => { S.attachments.push({ name: f.name, text: r.result }); renderAttachments(); };
  r.readAsText(f);
}
async function pickFiles(images) {
  try {
    const files = await rpc("dialog.files", { images, initial: S.cur?.cwd || S.draft.cwd });
    for (const f of files) {
      if (f.error) toast(`${f.name} : ${I18N.t(f.error)}`, "err");
      else if (f.data) await attachTable(f.name, fromB64(f.data), f.path);
      else S.attachments.push(f);
    }
    renderAttachments();
  } catch (e) { toast(e.message, "err"); }
}
function renderAttachments() {
  const box = $("#attachments");
  if (!box) return;
  box.innerHTML = "";
  S.attachments.forEach((a, i) => {
    box.append(h("div", { class: "att", title: a.path || a.name },
      a.image ? h("img", { src: a.image }) : h("span", {}, "📄"),
      h("span", {}, a.name),
      a.rows ? h("span", { class: "muted" }, I18N.f("{X} lignes", fmtNum(a.rows)) + " ·") : null,
      a.text != null ? h("span", { class: "muted" }, `≈ ${fmtNum(Math.round(a.text.length / 4))} tokens`) : null,
      a.truncated ? h("span", { style: "color:var(--amber)", title: "Seul le début du fichier est envoyé" }, "coupé") : null,
      h("button", { html: "×", onclick: () => { S.attachments.splice(i, 1); renderAttachments(); } })));
  });
}

async function submit() {
  const ta = $("#input");
  let text = ta.value.trim();
  if (!text && !S.attachments.length) return;
  if (S.cur && S.running.has(S.cur.id)) return toast("Une réponse est en cours — Échap pour arrêter.");

  // slash commands
  if (/^\/\w+/.test(text) && !S.attachments.length) {
    const cmd = text.split(/\s/, 1)[0], arg = text.slice(cmd.length).trim();   // a goal can have several lines
    ta.value = ""; ta.dispatchEvent(new Event("input"));
    return runCommand(commandId(cmd.toLowerCase()), arg);
  }

  if (!S.settings.hasKey) return showWelcome();

  // shell
  if (text.startsWith("!") && !S.attachments.length) {
    const cmd = text.slice(1).trim();
    if (!cmd) return;
    ta.value = ""; ta.dispatchEvent(new Event("input"));
    let id;
    try { id = await ensureSession(); } catch (e) { return notSent(e, text); }
    try { await rpc("shell.run", { id, command: cmd }); } catch (e) { toast(e.message, "err"); }
    return;
  }

  const typed = text, joined = S.attachments;
  const images = S.attachments.filter(a => a.image).map(a => a.image);
  const files = S.attachments.filter(a => a.text != null);
  if (files.length)
    text += "\n\n" + files.map(f => `Fichier joint : ${f.path || f.name}\n\`\`\`\n${f.text}\n\`\`\``).join("\n\n");
  ta.value = ""; ta.dispatchEvent(new Event("input"));
  S.attachments = []; renderAttachments();
  let id;
  try {
    id = await ensureSession();
    S.running.add(id);
    updateComposer(); renderTabs();
    await rpc("chat.send", { id, text, images });
  } catch (e) {
    S.running.delete(id); updateComposer(); renderTabs();
    notSent(e, typed, joined);
  }
}

/* the message did not leave: it goes back in the field, without the skills added to it (they are added again), unless something else was typed */
function notSent(e, text, attachments = []) {
  const ta = $("#input");
  if (!ta.value.trim() && !S.attachments.length) {
    ta.value = text.split("\n\n[Skill «")[0]; ta.dispatchEvent(new Event("input"));
    S.attachments = attachments; renderAttachments();
  }
  toast(e.message, "err");
}

/* after an answer cut by its length, or a job stopped by the limit of steps */
async function continueAnswer() {
  const id = S.cur?.id;
  if (!id || S.running.has(id)) return;
  $$(".cut-go").forEach(b => b.remove());
  try {
    S.running.add(id); updateComposer(); renderTabs();
    await rpc("chat.send", { id, text: I18N.t("Continue exactement là où tu t'es arrêté."), images: [] });
  } catch (e) {
    S.running.delete(id); updateComposer(); renderTabs();
    toast(e.message, "err");
  }
}

async function ensureSession() {
  if (S.cur) return S.cur.id;
  const sum = await rpc("session.create", { cwd: S.draft.cwd, model: S.draft.model, mode: S.draft.mode });
  S.sessions.set(sum.id, sum);
  await Promise.all([joinSpace(sum.id), joinAssistant(sum.id)]);   // before the first message: the agent asks for them when its turn starts
  if (S.draft.effort !== "default") await rpc("session.update", { id: sum.id, effort: S.draft.effort });
  S.tabs.push(sum.id);
  await activate(sum.id);
  return sum.id;
}

async function runCommand(cmd, arg) {
  switch (cmd) {
    case "/new": return newTab();
    case "/clear":
      if (!S.cur) return;
      try { await rpc("session.clear", { id: S.cur.id }); S.cur = await rpc("session.get", { id: S.cur.id }); renderTimeline(); } catch (e) { toast(e.message, "err"); }
      return;
    case "/compact":
      if (!S.cur) return;
      toast("Création du checkpoint…");
      try { const ok = await rpc("session.compact", { id: S.cur.id }); if (!ok) toast("Rien à résumer pour l'instant."); } catch (e) { toast(e.message, "err"); }
      return;
    case "/model": return openModelMenu($("#pick-model"));
    case "/agent": case "/chat": return setMode(cmd.slice(1));
    case "/instructions": return editInstructions();
    case "/cwd": return pickFolder();
    case "/rename": return S.cur && renameSession(S.cur.id);
    case "/settings": return openSettings();
    case "/account": return openSettings("account");
    case "/help": return openSettings("shortcuts");
    default: toast("Commande inconnue : " + cmd, "err");
  }
}

async function setModel(id) {
  if (S.cur) await updateSession(S.cur.id, { model: id });
  else { S.draft.model = id; saveSettings({ defaultModel: id }); }
  updateComposer();
}
async function setMode(mode, effort) {
  if (S.cur) await updateSession(S.cur.id, effort != null ? { effort } : { mode });
  else {
    if (effort != null) S.draft.effort = effort; else S.draft.mode = mode;
    saveSettings(effort != null ? { effort } : { defaultMode: mode });
  }
  updateComposer();
}
async function pickFolder() {
  const p = await rpc("dialog.folder", { initial: S.cur?.cwd || S.draft.cwd || S.home });
  if (!p) return;
  if (S.cur) updateSession(S.cur.id, { cwd: p });
  else { S.draft.cwd = p; saveSettings({ lastCwd: p }); renderHome(); }
}
async function editInstructions() {
  const v = await promptDialog("Instructions personnalisées", "Ajoutées au début de chaque conversation (ton style, ta stack, tes règles…).", S.settings.customInstructions || "", true);
  if (v != null) { await saveSettings({ customInstructions: v }); toast("Instructions enregistrées", "ok"); }
}

/* ------------------------------------------------------------------ menus */
function closeMenus() { $("#menus").innerHTML = ""; }
function placeMenu(m, x, y, dir) {
  $("#menus").append(m);
  const r = m.getBoundingClientRect();
  let left = Math.min(x, innerWidth - r.width - 8), top = dir === "up" ? y - r.height - 6 : y;
  if (top + r.height > innerHeight - 8) top = innerHeight - r.height - 8;
  m.style.left = Math.max(8, left) + "px"; m.style.top = Math.max(8, top) + "px";
}
let menuSeq = 0;
function showSubMenu(x, y, items, parent) {
  const m = buildMenu(items);
  m.classList.add("sub");
  m.dataset.parent = parent.dataset.id;
  $("#menus").append(m);
  const r = m.getBoundingClientRect();
  if (x + r.width > innerWidth - 8) x = parent.getBoundingClientRect().left - r.width - 2;
  m.style.left = Math.max(8, x) + "px";
  m.style.top = Math.max(8, Math.min(y, innerHeight - r.height - 8)) + "px";
}
function showMenu(x, y, items, dir) {
  closeMenus();
  placeMenu(buildMenu(items), x, y, dir);
}
function buildMenu(items) {
  const m = h("div", { class: "menu", "data-id": String(++menuSeq) });
  for (const it of items) {
    if (it === "-") { m.append(h("div", { class: "sep" })); continue; }
    if (it.header) { m.append(h("div", { class: "mh" }, it.header)); continue; }
    const btn = h("button", {
      class: "mi", disabled: it.disabled, style: it.danger ? "color:var(--err)" : (it.disabled ? "opacity:.4" : null),
      onclick: () => { if (it.sub) return; closeMenus(); it.run && it.run(); }
    }, it.check != null ? h("span", { style: "width:14px;color:var(--accent)" }, it.check ? "✓" : "") : null, it.label,
      it.key ? h("span", { class: "k" }, it.key) : null, it.sub ? h("span", { class: "chev" }, "›") : null);
    if (it.sub) {
      const open = () => {
        $$(".menu.sub").forEach(x => { if (x.dataset.parent === m.dataset.id) x.remove(); });
        const r = btn.getBoundingClientRect();
        showSubMenu(r.right + 2, r.top - 6, it.sub, m);
      };
      btn.addEventListener("mouseenter", open);
      btn.addEventListener("click", open);
    } else btn.addEventListener("mouseenter", () => $$(".menu.sub").forEach(x => { if (x.dataset.parent === m.dataset.id) x.remove(); }));
    m.append(btn);
  }
  return m;
}

function openModelMenu(anchor) {
  closeMenus();
  const r = anchor.getBoundingClientRect();
  const m = h("div", { class: "menu model-menu" });
  const input = h("input", { placeholder: "Rechercher un modèle" });
  const list = h("div", { class: "list" });
  m.append(h("div", { class: "search", html: '<svg viewBox="0 0 24 24"><circle cx="11" cy="11" r="6.5" fill="none" stroke="currentColor" stroke-width="1.8"/><path d="m16 16 4.5 4.5" stroke="currentColor" stroke-width="1.8"/></svg>' }, input), list);
  let sel = 0, flat = [];
  const cur = ctxModel();
  const row = mo => h("button", { class: "mi", onclick: () => { closeMenus(); setModel(mo.id); } },
    h("span", { class: "check" }, mo.id === cur ? "✓" : ""), h("b", {}, mo.name), h("span", { class: "prov" }, mo.family),
    mo.rate != null ? h("span", { class: "rate", title: "Multiplicateur de consommation" }, "×" + mo.rate) : null);
  const render = () => {
    const q = input.value.toLowerCase().trim();
    list.innerHTML = "";
    flat = [];
    const models = S.models.length ? S.models : Models.normalize(Models.FALLBACK);
    const match = mo => !q || mo.id.toLowerCase().includes(q) || mo.name.toLowerCase().includes(q) || mo.family.toLowerCase().includes(q);
    if (!q) {
      const rec = (S.settings.recentModels || []).map(id => models.find(x => x.id === id)).filter(Boolean).slice(0, 4);
      if (rec.length) { list.append(h("div", { class: "mh" }, "Récents")); rec.forEach(mo => { const el = row(mo); flat.push([el, mo]); list.append(el); }); }
    }
    for (const fam of Models.FAMILY_ORDER) {
      const ms = models.filter(mo => mo.family === fam && match(mo));
      if (!ms.length) continue;
      list.append(h("div", { class: "mh" }, fam));
      ms.forEach(mo => { const el = row(mo); flat.push([el, mo]); list.append(el); });
    }
    if (!flat.length) list.append(h("div", { class: "empty" }, "Aucun modèle"));
    if (!S.modelsLoaded) list.append(h("div", { class: "mh" }, "Liste hors ligne — ajoute ta clé pour la liste exacte."));
    sel = Math.min(sel, flat.length - 1);
    flat.forEach(([el], i) => el.classList.toggle("sel", i === sel));
  };
  input.oninput = () => { sel = 0; render(); };
  input.onkeydown = e => {
    if (e.key === "ArrowDown") { e.preventDefault(); sel = Math.min(sel + 1, flat.length - 1); render(); flat[sel]?.[0].scrollIntoView({ block: "nearest" }); }
    if (e.key === "ArrowUp") { e.preventDefault(); sel = Math.max(sel - 1, 0); render(); flat[sel]?.[0].scrollIntoView({ block: "nearest" }); }
    if (e.key === "Enter" && flat[sel]) { closeMenus(); setModel(flat[sel][1].id); }
    if (e.key === "Escape") closeMenus();
  };
  render();
  placeMenu(m, r.left - 40, r.top, "up");
  input.focus();
}

/* ------------------------------------------------------------------ timeline */
function renderHead() {
  const s = S.cur;
  let head = $("#timeline .chat-head");
  if (!head) return;
  head.innerHTML = "";
  const t = h("span", { class: "t", title: "Double-clic pour renommer" }, s.title);
  t.ondblclick = () => renameSession(s.id);
  head.append(t, h("span", { class: "spacer" }),
    h("button", { class: "cwd", title: s.cwd || "Aucun dossier", onclick: pickFolder, html: '<svg viewBox="0 0 24 24" style="width:14px;height:14px"><path d="M3 7a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z" fill="none" stroke="currentColor" stroke-width="1.7"/></svg>' }, s.cwd ? baseName(s.cwd) : "Aucun dossier"));
}

function renderTimeline() {
  const tl = $("#timeline");
  tl.innerHTML = "";
  tl.append(h("div", { class: "chat-head" }));
  renderHead();
  const s = S.cur;
  if (s.summary) {
    tl.append(h("details", { class: "checkpoint" }, h("summary", {}, `Checkpoint — ${s.summaryUpTo} messages résumés`), h("div", { class: "s" }, s.summary)));
  }
  S.toolEls = new Map();
  s.messages.forEach((m, i) => appendMessage(m, i, false));
  if (S.running.has(s.id)) ensureLive();
  scrollBottom(true);
}

function isNearBottom() { const w = $("#timeline-wrap"); return w.scrollHeight - w.scrollTop - w.clientHeight < 120; }
function scrollBottom(force) { const w = $("#timeline-wrap"); if (force || isNearBottom()) w.scrollTop = w.scrollHeight; }

function msgText(c) {
  if (typeof c === "string") return c;
  if (Array.isArray(c)) return c.filter(p => p.type === "text").map(p => p.text).join("\n");
  return "";
}

/* the text of an answer; an artifact in it becomes a card that opens it in the right panel (artifacts.js) */
// said: what the user wrote before it, where its charts find their files (docs.js)
function mdBody(body, text, writing, said) {
  if (!CAMRA_ARTIFACTS.has(text) && !/(```|~~~)[ \t]*chart/.test(text)) { body.innerHTML = MD.render(text); return body; }
  body.innerHTML = "";
  for (const p of CAMRA_ARTIFACTS.parse(text)) {
    if (p.art) body.append(CAMRA_ARTIFACTS.card(p.art, writing));
    else body.append(...CAMRA_DOCS.rich(p.text, mdNode, said));
  }
  return body;
}
function appendMessage(m, index, animate = true) {
  const tl = $("#timeline");
  let el;
  if (m.role === "user") {
    if (m.shell) {
      el = h("div", { class: "msg user shell" }, h("div", { class: "bubble" }, "> " + m.shell + "\n" + (m.shellOutput || "")));
    } else if (CAMRA_ARTIFACTS.isManual(msgText(m.content))) {   // a document changed by hand (app12.js)
      el = h("div", { class: "msg user" }, CAMRA_ARTIFACTS.card(CAMRA_ARTIFACTS.manual(msgText(m.content))));
    } else {
      const full = msgText(m.content);
      // skills cités ($nom) : leurs instructions sont repliées sous le message
      const cut = full.indexOf("\n\n[Skill «");
      const text = cut > 0 ? full.slice(0, cut) : full;
      const names = cut > 0 ? [...full.slice(cut).matchAll(/\[Skill « ([^»]+) »\]/g)].map(x => "$" + x[1].trim()) : [];
      const imgs = Array.isArray(m.content) ? m.content.filter(p => p.type === "image_url").map(p => h("img", { src: p.image_url.url })) : [];
      const bubble = h("div", { class: "bubble" }, imgs.length ? h("div", { class: "imgs" }, imgs) : null, text);
      const sk = names.length ? h("details", { class: "skill-used" }, h("summary", {}, I18N.f("Skills : {X}", names.join(", "))), h("pre", {}, full.slice(cut + 2))) : null;
      el = h("div", { class: "msg user" }, h("div", {}, bubble, sk));
      if (S.settings.collapseLong && text.split("\n").length > 12) {
        bubble.classList.add("collapsed");
        bubble.parentElement.append(h("button", { class: "more", onclick: e => { bubble.classList.remove("collapsed"); e.target.remove(); } }, "Lire la suite"));
      }
    }
  } else if (m.role === "assistant") {
    if (m.error) {
      const cta = /^429|solde|limite/i.test(m.error) ? h("button", { class: "btn primary", onclick: () => site("packs") }, "Acheter des tokens ↗")
        : /^40[13]/.test(m.error) ? h("button", { class: "btn", onclick: () => S.settings.linkedName ? startLink() : openSettings("account") }, "Reconnecter mon compte") : null;
      el = h("div", { class: "msg assistant error" }, h("div", { class: "body" }, "⚠ " + m.error, cta ? h("div", { style: "margin-top:10px" }, cta) : null));
    } else {
      el = h("div", { class: "msg assistant" });
      if (m.reasoning) el.append(h("details", { class: "reasoning" }, h("summary", {}, "Raisonnement"), h("div", { class: "r" }, m.reasoning)));
      if (m.content) el.append(mdBody(h("div", { class: "body md" }), m.content, false, saidIn(S.cur?.messages.slice(0, index))));
      if (m.interrupted) el.append(h("div", { class: "notice" }, "Réponse interrompue"));
      $$(".cut-go").forEach(b => b.remove());   // only the last answer can go on
      if (m.cut && !(m.tool_calls || []).length) el.append(h("div", { class: "notice" },
        m.cut === "length" ? h("span", {}, "Réponse coupée : elle était trop longue") : null,
        index === S.cur?.messages.length - 1 ? h("button", { class: "btn sm cut-go", onclick: continueAnswer }, "Continuer") : null,
        m.cut === "budget" && S.sessions.get(S.cur?.id)?.swarm?.role !== "lead" ? h("button", { class: "btn sm", onclick: () => openSettings("context") }, "Modifier le plafond") : null));
      for (const tc of m.tool_calls || []) {
        if (tc.function.name === "update_tasks" || tc.function.name === "ask_user" || tc.function.name === "update_goal") continue; // shown by app11.js and goal.js
        if (tc.function.name === "submit_plan") { el.append(planBlock(tc)); continue; }   // autonomy.js
        let args = {};
        try { args = JSON.parse(tc.function.arguments || "{}"); } catch { }
        const d = h("details", { class: "tool run" },
          h("summary", {}, h("span", { class: "st" }), h("span", { class: "tn" }, toolLabel(tc.function.name)), h("span", { class: "ts" }, toolSummary(tc.function.name, args))),
          h("pre", {}, toolDetail(tc.function.name, args)));
        S.toolEls.set(tc.id, d);
        el.append(d);
      }
      if (!el.children.length) return;
      if (m.content && !(m.tool_calls || []).length) {
        el.append(h("div", { class: "meta" },
          h("span", {}, Models.pretty(m.model || "")),
          m.usage ? h("span", {}, `${fmtNum(m.usage.prompt)} → ${fmtNum(m.usage.completion)} tokens` + (Models.RATES[m.model] ? ` · ≈ ${fmtNum((m.usage.prompt + m.usage.completion) * Models.RATES[m.model])} du solde` : "")) : null,
          h("button", { onclick: () => { navigator.clipboard.writeText(m.content); toast("Copié", "ok"); } }, "Copier")));
      }
    }
  } else if (m.role === "tool") {
    const d = S.toolEls.get(m.tool_call_id);
    const fail = /^(Erreur|L'utilisateur a refusé)/.test(m.content || "") || /\[code de sortie [1-9]/.test((m.content || "").split("\n\n[Hook « ")[0]);
    if (d) {
      d.classList.remove("run");
      d.classList.add(fail ? "fail" : "done");
      const pre = d.querySelector("pre");
      pre.textContent = (pre.textContent ? pre.textContent + "\n\n— Résultat —\n" : "") + m.content;
    }
    return;
  }
  if (!el) return;
  if (!animate) el.style.animation = "none";
  const live = $("#live");
  if (live) tl.insertBefore(el, live); else tl.append(el);
}

const toolLabel = n => ({ check_bug_test: "Test du bug", compare_versions: "Comparer les versions", create_document: "Créer un document", analyze_data: "Analyser des données", list_dir: "Lister", read_file: "Lire", write_file: "Écrire", edit_file: "Modifier", search: "Chercher", run_command: "Shell", web_search: "Web", web_fetch: "Page web", project_map: "Carte du projet",
  run_subagent: "Sous-agent", remember: "Mémoire", forget: "Oublier", use_skill: "Skill", search_project_files: "Chercher dans le projet", read_project_file: "Fichier du projet", ask_user: "Question", update_tasks: "Liste de tâches", start_workers: "Répartir le travail", audit_changes: "Vérification", command_output: "Suite de la commande", browser_open: "Navigateur", organize_files: "Ranger", deliver_files: "Fichiers prêts", pc_apps: "Logiciels ouverts", pc_open: "Ouvrir un logiciel", pc_read: "Lire la fenêtre", pc_click: "Cliquer", pc_type: "Écrire dans la fenêtre", pc_key: "Presser une touche", browser_read: "Lire la page", browser_click: "Cliquer", browser_type: "Écrire dans la page", stop_command: "Arrêter la commande", schedule_task: "Tâche programmée", submit_plan: "Plan", binary_report: "Analyser un programme", binary_read: "Lire un programme", binary_diff: "Comparer deux versions", analysis_save: "Garder dans le projet d'analyse", windows_debug: "Crash et débogage" }[n] || n);
function toolSummary(n, a) {
  if (n === "run_command") return (a.background ? "⏳ " : "") + (a.command || "");
  if (n === "run_subagent") return a.title || a.task || "";
  if (n === "remember") return a.content || "";
  if (n === "use_skill") return "$" + (a.name || "");
  if (n === "schedule_task") return a.name || "";
  if (n === "start_workers") return (Array.isArray(a.tasks) ? a.tasks : []).map(t => t?.title || "").filter(Boolean).join(" · ");
  if (n === "audit_changes") return "";
  if (n === "forget" || n === "command_output" || n === "stop_command") return String(a.id || "");
  if (n === "web_search" || n === "search_project_files") return a.query || "";
  if (n === "read_project_file") return a.name || "";
  if (n === "web_fetch" || n === "browser_open") return a.url || "";
  if (n === "browser_click") return `[${a.ref}]`;
  if (n === "browser_type") return `[${a.ref}] ${a.text || ""}`;
  if (n === "browser_read") return "";
  if (n === "windows_debug") return a.dump || (a.pid != null ? "PID " + a.pid : a.build || "");
  if (n === "search") return `${a.pattern || ""}${a.path ? "  dans " + a.path : ""}`;
  if (n === "binary_diff") return `${baseName(a.old)} → ${baseName(a.new)}`;
  if (n === "project_map") return [a.symbol, a.path].filter(Boolean).join("  dans ") || ".";
  return a.path || ".";
}
function toolDetail(n, a) {
  if (n === "write_file") return `${a.path}\n\n${(a.content || "").slice(0, 4000)}${(a.content || "").length > 4000 ? "\n…" : ""}`;
  if (n === "create_document") return `${a.path}\n\n${(a.content || "").slice(0, 4000)}${(a.content || "").length > 4000 ? "\n…" : ""}`;
  if (n === "analyze_data") return a.queries ? JSON.stringify(a.queries, null, 2) : "";
  if (n === "run_subagent") return a.task || "";
  if (n === "start_workers") return (Array.isArray(a.tasks) ? a.tasks : []).map(t => `${t?.title || ""}\n${t?.instructions || ""}`).join("\n\n");
  if (n === "schedule_task") return toolTaskText(a);
  if (n === "edit_file") return `${a.path}\n\n- ${(a.old_string || "").split("\n").join("\n- ")}\n+ ${(a.new_string || "").split("\n").join("\n+ ")}`;
  return "";
}

function ensureLive() {
  let live = $("#live");
  if (!live) {
    live = h("div", { class: "msg assistant", id: "live" },
      h("details", { class: "reasoning hidden", open: true }, h("summary", {}, "Réflexion…"), h("div", { class: "r" })),
      h("div", { class: "body md" }), h("div", { class: "typing" }, h("i"), h("i"), h("i")));
    $("#timeline").append(live);
    S.live = { text: "", reasoning: "", raf: 0 };
  }
  return live;
}
function renderLive() {
  const live = $("#live");
  if (!live || !S.live) return;
  S.live.raf = 0;
  const body = live.querySelector(".body");
  mdBody(body, S.live.text, true);
  body.classList.toggle("caret", !!S.live.text);
  live.querySelector(".typing").classList.toggle("hidden", !!S.live.text);
  if (S.live.reasoning) {
    const r = live.querySelector(".reasoning");
    r.classList.remove("hidden");
    const rr = r.querySelector(".r"); rr.textContent = S.live.reasoning; rr.scrollTop = rr.scrollHeight;
  }
  scrollBottom();
}
function scheduleLive() { if (S.live && !S.live.raf) S.live.raf = requestAnimationFrame(renderLive); }
function resetLive() {
  const live = $("#live");
  if (!live) return;
  live.remove();
  S.live = null;
}

/* ------------------------------------------------------------------ events */
on("msg.delta", d => {
  if (!S.cur || d.sessionId !== S.cur.id) return;
  ensureLive(); S.live.text += d.text; scheduleLive();
});
on("msg.reasoning", d => {
  if (!S.cur || d.sessionId !== S.cur.id) return;
  ensureLive(); S.live.reasoning += d.text; scheduleLive();
});
on("msg.append", d => {
  if (!S.cur || d.sessionId !== S.cur.id) return;
  S.cur.messages[d.index] = d.message;
  if (d.message.role === "assistant") { resetLive(); }
  appendMessage(d.message, d.index, true);
  if (d.message.role === "tool" && S.running.has(S.cur.id)) ensureLive();
  if (d.message.role === "user" && S.running.has(S.cur.id)) ensureLive();
  updateCtxMeter();
  scrollBottom(d.message.role === "user");
});
on("turn.start", d => {
  S.running.add(d.sessionId);
  renderTabs(); renderSidebar();
  if (S.cur && d.sessionId === S.cur.id) { ensureLive(); scrollBottom(true); updateComposer(); }
});
on("turn.end", d => {
  S.running.delete(d.sessionId);
  renderTabs(); renderSidebar();
  if (S.cur && d.sessionId === S.cur.id) {
    resetLive();
    $$(".approval").forEach(a => a.remove());
    $$(".tool.run").forEach(t => { t.classList.remove("run"); t.classList.add("fail"); });
    updateComposer();
  }
  if (d.error === "Arrêté.") toast("Réponse arrêtée.");
  if (S.settings.notifyOnDone && !document.hasFocus()) rpc("notify").catch(() => {});
  refreshAccount();
});
on("session.updated", sum => {
  S.sessions.set(sum.id, sum);
  if (S.cur && S.cur.id === sum.id) {
    S.cur.title = sum.title; S.cur.mode = sum.mode; S.cur.work = sum.work; S.cur.model = sum.model; S.cur.cwd = sum.cwd; renderHead(); updateComposer();
    rpc("window.title", { title: `${sum.title} — CAMRA` }).catch(() => {});
  }
  // the sync can announce hundreds of them at once: draw once
  clearTimeout(S.drawing);
  S.drawing = setTimeout(() => { renderTabs(); renderSidebar(); }, 30);
});
on("session.compacted", d => {
  if (S.cur && d.sessionId === S.cur.id) {
    S.cur.summary = d.summary; S.cur.summaryUpTo = d.upTo;
    const tl = $("#timeline");
    const old = $(".checkpoint", tl); if (old) old.remove();
    const cp = h("details", { class: "checkpoint" }, h("summary", {}, `Checkpoint — ${d.upTo} messages résumés`), h("div", { class: "s" }, d.summary));
    tl.insertBefore(cp, tl.children[1] || null);
    updateCtxMeter();
    toast(d.saved ? I18N.f("Conversation résumée : environ {X} tokens de solde en moins à chaque message", fmtNum(d.saved)) : "Checkpoint créé", "ok");
  }
});
on("notice", d => {
  if (S.cur && d.sessionId === S.cur.id) {
    const n = h("div", { class: "notice" }, d.text);
    const live = $("#live");
    live ? $("#timeline").insertBefore(n, live) : $("#timeline").append(n);
    scrollBottom();
  }
});
on("tool.running", d => {
  if (!S.cur || d.sessionId !== S.cur.id) return;
  $$(".approval").forEach(a => a.remove());
});
/* what a sub-agent is doing, on its own line */
on("tool.progress", d => {
  if (!S.cur || d.sessionId !== S.cur.id) return;
  const el = S.toolEls && S.toolEls.get(d.callId);
  if (el && el.classList.contains("run")) el.querySelector(".ts").textContent = `${I18N.t(toolLabel(d.name))} : ${d.text || ""}`;
});
function approvalCard(d) {
  const decide = (decision, rule) => { rpc("tool.approve", { id: d.sessionId, callId: d.callId, decision, rule }); card.remove(); };
  // a command is only ever allowed for good as itself, or as "npm run *" (Permissions.cs), in this folder
  const always = d.once ? [] : d.name === "schedule_task" ? [] : d.name === "run_command"
    ? (d.rules || []).map(r => h("button", { class: "btn", title: I18N.t("Valable dans ce dossier. À retirer dans Extensions → Outils."), onclick: () => decide("always", r) }, h("span", {}, "Toujours autoriser"), " ", h("code", {}, r.length > 60 ? r.slice(0, 60) + "…" : r)))
    : [h("button", { class: "btn", onclick: () => decide("always") }, d.project ? "Toujours dans cette conversation" : `Toujours autoriser « ${d.site || toolLabel(d.name)} » ici`)];
  const detail = d.name === "schedule_task" ? toolTaskText(d.args) : d.name === "run_command" ? d.args.command : d.name === "write_file" || d.name === "create_document" ? `${d.args.path}\n\n${d.args.content || ""}` :
    d.name === "edit_file" ? `${d.args.path}\n\n- ${d.args.old_string}\n+ ${d.args.new_string}` : d.name === "web_fetch" ? d.args.url : JSON.stringify(d.args, null, 2);
  const card = h("div", { class: "approval" },
    h("div", { class: "h" }, d.tests ? "CAMRA veut lancer les tests du projet pour vérifier ce travail :" : d.name === "schedule_task" ? "L'agent veut créer cette tâche programmée :" : d.name === "run_command" ? (d.args.background ? "L'agent veut lancer cette commande et la laisser tourner :" : "L'agent veut exécuter cette commande :") : d.name === "web_fetch" ? "L'agent veut ouvrir cette page. Le site reçoit toute l'adresse :" : d.name.startsWith("mcp__") || d.name === "web_search" ? "L'agent veut utiliser cet outil :" : d.name === "create_document" ? "L'agent veut créer ce document :" : d.name === "write_file" ? "L'agent veut écrire ce fichier :" : "L'agent veut modifier ce fichier :"),
    d.project ? h("p", { style: "margin:0 0 6px" }, h("code", {}, d.name.replace(/^mcp__/, "").replace("__", " · "))) : null,
    h("pre", {}, detail),
    d.once ? h("p", { class: "muted" }, "Un assistant, un skill ou un plugin écrit par une autre personne sert ici : chaque action demande ton accord.") : null,
    h("div", { class: "btns" },
      h("button", { class: "btn primary", onclick: () => decide("allow") }, "Autoriser"),
      ...always,
      d.project ? h("button", { class: "btn", title: I18N.f("Valable dans {X}. À retirer dans Extensions → MCP.", d.project), onclick: () => decide("project") }, "Toujours dans ce projet") : null,
      h("button", { class: "btn danger", onclick: () => decide("deny") }, "Refuser")));
  return card;
}
on("tool.approval", d => {
  if (!S.cur || d.sessionId !== S.cur.id) { toast("Une conversation attend ton autorisation."); return; }
  const card = approvalCard(d);
  const live = $("#live");
  live ? $("#timeline").insertBefore(card, live) : $("#timeline").append(card);
  scrollBottom(true);
  if (!document.hasFocus()) rpc("notify").catch(() => {});
});

/* ------------------------------------------------------------------ dialogs */
function modal(content, onClose) {
  const ov = h("div", { class: "overlay" }, content);
  ov.addEventListener("mousedown", e => { if (e.target === ov) close(); });
  const close = () => { ov.remove(); onClose && onClose(); };
  $("#modal-root").append(ov);
  return close;
}
function promptDialog(title, sub, value = "", multiline = false) {
  return new Promise(res => {
    const field = multiline ? h("textarea", {}) : h("input", { type: "text" });
    field.value = value;
    let done = false;
    const finish = v => { if (done) return; done = true; close(); res(v); };
    const dlg = h("div", { class: "dialog" }, h("h3", {}, title), sub ? h("p", {}, sub) : null, field,
      h("div", { class: "btns" }, h("button", { class: "btn", onclick: () => finish(null) }, "Annuler"), h("button", { class: "btn primary", onclick: () => finish(field.value) }, "Enregistrer")));
    field.addEventListener("keydown", e => { if (e.key === "Enter" && (!multiline || e.ctrlKey)) finish(field.value); if (e.key === "Escape") finish(null); });
    const close = modal(dlg, () => finish(null));
    setTimeout(() => { field.focus(); field.select?.(); }, 10);
  });
}
function confirmDialog(title, sub, ok = "Confirmer") {
  return new Promise(res => {
    let done = false;
    const finish = v => { if (done) return; done = true; close(); res(v); };
    const dlg = h("div", { class: "dialog" }, h("h3", {}, title), h("p", {}, sub),
      h("div", { class: "btns" }, h("button", { class: "btn", onclick: () => finish(false) }, "Annuler"), h("button", { class: "btn primary", onclick: () => finish(true) }, ok)));
    const close = modal(dlg, () => finish(false));
  });
}
function openPalette() {
  const input = h("input", { placeholder: "Rechercher des conversations, commandes…" });
  const list = h("div", { class: "list" });
  let sel = 0, items = [], found = [], timer = 0;
  const render = () => {
    const q = input.value.toLowerCase().trim();
    list.innerHTML = "";
    const sess = [...S.sessions.values()].filter(s => !s.private && (!q || s.title.toLowerCase().includes(q) || (s.cwd || "").toLowerCase().includes(q)))
      .sort((a, b) => b.updatedAt - a.updatedAt).slice(0, 30)
      .map(s => ({ t: s.title, m: `${Models.pretty(s.model)}${s.cwd ? " · " + s.cwd : ""} · ${timeAgo(s.updatedAt)}${s.archived ? " · archivée" : ""}`, run: () => activate(s.id) }));
    const cmds = allCommands().filter(c => q && (c.n.includes(q) || commandName(c.n).includes(q) || c.d.toLowerCase().includes(q) || I18N.t(c.d).toLowerCase().includes(q))).map(c => ({ t: commandName(c.n), m: c.d, run: () => runCommand(c.n, "") }));
    items = [...cmds, ...sess, ...found];
    sel = Math.min(sel, Math.max(0, items.length - 1));
    items.forEach((it, i) => {
      const el = h("div", { class: "pi" + (i === sel ? " sel" : "") }, h("span", { class: "t" }, it.t), h("span", { class: "m" }, it.m));
      el.onclick = () => { close(); it.run(); };
      list.append(el);
    });
    if (!items.length) list.append(h("div", { class: "empty" }, "Aucun résultat"));
  };
  input.oninput = () => {
    sel = 0; found = []; render();
    clearTimeout(timer);
    const q = input.value.trim();
    if (q.length < 2) return;
    timer = setTimeout(async () => {                                  // then the messages themselves
      const r = await rpc("search.sessions", { q }).catch(() => null);
      if (!r || input.value.trim() !== q) return;
      found = r.items.filter(x => x.hits.length).map(x => ({ t: x.title, m: x.hits[0].parts.map(p => p[0]).join(""), run: () => openAt(x.id, x.hits[0].index) }));
      render();
    }, 250);
  };
  input.onkeydown = e => {
    if (e.key === "ArrowDown") { e.preventDefault(); sel = Math.min(sel + 1, items.length - 1); render(); }
    if (e.key === "ArrowUp") { e.preventDefault(); sel = Math.max(sel - 1, 0); render(); }
    if (e.key === "Enter" && items[sel]) { close(); items[sel].run(); }
    if (e.key === "Escape") close();
  };
  const close = modal(h("div", { class: "palette" }, input, list));
  render();
  setTimeout(() => input.focus(), 10);
}

/* ------------------------------------------------------------------ camra.fr account link */
let linkState = null; // { id, close }
async function startLink() {
  if (linkState) linkState.close();
  let r;
  try { r = await rpc("link.start"); }
  catch (e) { toast(e.message, "err"); return; }
  const dlg = h("div", { class: "dialog" },
    h("h3", {}, "Connexion à camra.fr"),
    h("p", {}, "Ton navigateur s'est ouvert sur camra.fr. Connecte-toi, vérifie que le code affiché est le même, puis choisis la clé API à utiliser dans l'application."),
    r.userCode ? h("div", { class: "link-code" }, r.userCode) : null,
    h("div", { class: "link-wait" }, h("span", { class: "typing" }, h("i"), h("i"), h("i")), " En attente de la confirmation…"),
    h("div", { class: "btns" },
      h("button", { class: "btn", onclick: () => rpc("site.open", { path: r.url.replace(/^https?:\/\/[^/]+/, "") }) }, "Rouvrir la page"),
      h("button", { class: "btn", onclick: () => { rpc("link.cancel"); close(); } }, "Annuler")));
  const close = modal(dlg, () => { if (linkState && linkState.id === r.linkId) { rpc("link.cancel"); linkState = null; } });
  linkState = { id: r.linkId, close: () => { linkState = null; close(); } };
}
on("link.status", async d => {
  if (!linkState || d.linkId !== linkState.id) return;
  const st = linkState; linkState = null; st.close();
  if (d.status === "approved") {
    S.settings = d.settings;
    toast(`Connecté${S.settings.linkedName ? " : " + S.settings.linkedName : ""} ✓`, "ok");
    await refreshAccount(); await loadModels();
    if (S.view === "settings") renderSettings();
  } else if (d.status === "denied") toast("Connexion refusée sur camra.fr.", "err");
  else if (d.status === "expired") toast("Le code a expiré, recommence.", "err");
  else if (d.status === "error") toast("Connexion impossible : " + (d.error || "erreur inconnue"), "err");
});

function showWelcome() {
  if (S.settings.hasKey) return;
  const dlg = h("div", { class: "dialog welcome" },
    h("div", { class: "brand-mark", style: "width:44px;height:44px;margin:0 0 14px" }),
    h("h3", {}, "Bienvenue sur CAMRA"),
    h("p", {}, "Relie l'application à ton compte pour utiliser tes tokens et retrouver tes conversations sur tous tes appareils. Pas encore de compte ? Crée-le et achète un pack sur camra.fr."),
    h("div", { class: "welcome-actions" },
      h("button", { class: "btn primary big", onclick: () => { close(); startLink(); } }, "Se connecter avec camra.fr"),
      h("button", { class: "btn big", onclick: () => { close(); openSettings("account"); setTimeout(() => $("#key-input")?.focus(), 50); } }, "Coller une clé API"),
      h("button", { class: "btn ghost", onclick: () => { close(); site("packs"); } }, "Acheter des tokens ↗")));
  const close = modal(dlg);
}

/* ------------------------------------------------------------------ settings */
let setPage = "preferences";
function openSettings(page) {
  if (page) setPage = page;
  S.prevView = S.view === "settings" ? S.prevView : S.view;
  showView("settings");
  $$(".set-links button").forEach(b => b.classList.toggle("active", b.dataset.page === setPage));
  renderSettings();
}
function closeSettings(silent) {
  if (S.view !== "settings") return;
  showView(S.prevView === "chat" && S.cur ? "chat" : "home");
  if (!silent) { mountComposer(S.cur ? "chat" : "home"); if (!S.cur) renderHome(); updateComposer(); }
}

const sw = (on, fn) => { const b = h("button", { class: "switch" + (on ? " on" : "") }); b.onclick = () => { b.classList.toggle("on"); fn(b.classList.contains("on")); }; return b; };
let row = (title, sub, control) => h("div", { class: "row" }, h("div", { class: "lbl" }, h("b", {}, title), sub ? h("span", {}, sub) : null), control);
let sel = (value, opts, fn) => { const s = h("select", {}); for (const [v, l] of opts) s.append(h("option", { value: v, selected: v === value }, l)); s.onchange = () => fn(s.value); return s; };

/* renderSettings: see app2.js */

/* ------------------------------------------------------------------ global bindings */
function bindGlobal() {
  Themes.onSystem(() => applyAppearance());
  $("#btn-newtab").onclick = newTab;
  $("#btn-settings").onclick = () => S.view === "settings" ? closeSettings() : openSettings();
  $("#btn-account").onclick = () => openSettings("account");
  $("#btn-models").onclick = () => openSettings("models");
  $("#balance-pill").onclick = e => {
    const r = e.currentTarget.getBoundingClientRect();
    if (!S.settings.hasKey) return showWelcome();
    const b = findBalance(S.account);
    showMenu(r.left, r.bottom + 4, [
      { header: b ? `Solde : ${b.value.toLocaleString(I18N.locale)} tokens` : "Solde indisponible" },
      { label: "Actualiser le solde", run: refreshAccount },
      "-", ...siteMenuItems(), "-",
      { label: "Compte & clé API", run: () => openSettings("account") },
    ]);
  };
  $("#btn-search").onclick = openPalette;
  $("#btn-sidebar").onclick = toggleSidebar;
  $("#btn-menu").onclick = e => {
    const r = e.currentTarget.getBoundingClientRect();
    showMenu(r.left, r.bottom + 4, [
      { header: "CAMRA" },
      { label: "Nouvelle conversation", key: "Ctrl+N", run: newTab },
      { label: "Rechercher", key: "Ctrl+K", run: openPalette },
      { label: "Historique", key: "Ctrl+B", run: toggleSidebar },
      { label: "Bibliothèque", run: () => openItems() },
      { label: "Fichiers modifiés par l'agent", run: () => openFileHistory() },
      "-",
      { label: "Réglages", key: "Ctrl+,", run: () => openSettings() },
      { label: "Compte & clé API", run: () => openSettings("account") },
      { label: "Dossier des données", run: () => rpc("open.folder", {}) },
      "-",
      ...siteMenuItems(),
      "-",
      { label: "Outils de développement", run: () => rpc("devtools") },
    ]);
  };
  $("#home-project").onclick = e => {
    const r = e.currentTarget.getBoundingClientRect();
    const rec = (S.settings.recentProjects || []).slice(0, 6);
    showMenu(r.left, r.bottom + 4, [
      { label: "Choisir un dossier…", run: pickFolder },
      { label: "Aucun dossier", run: () => { S.draft.cwd = ""; saveSettings({ lastCwd: "" }); renderHome(); } },
      ...(rec.length ? ["-", { header: "Récents" }, ...rec.map(p => ({ label: baseName(p), key: p.length > 34 ? "…" + p.slice(-32) : p, run: () => { S.draft.cwd = p; saveSettings({ lastCwd: p }); renderHome(); } }))] : []),
    ]);
  };
  $("#set-back").onclick = () => closeSettings();
  $$(".set-links button").forEach(b => b.onclick = () => { setPage = b.dataset.page; $$(".set-links button").forEach(x => x.classList.toggle("active", x === b)); renderSettings(); });
  $("#set-search").oninput = renderSettings;
  $("#side-filter").oninput = renderSidebar;
  $("#side-archived").onchange = renderSidebar;
  document.addEventListener("mousedown", e => { if (!e.target.closest(".menu")) closeMenus(); });
  document.addEventListener("click", e => {
    const cp = e.target.closest("[data-copy]");
    if (cp) { const code = cp.closest(".codeblock").querySelector("code").innerText; navigator.clipboard.writeText(code); cp.textContent = "Copié ✓"; setTimeout(() => cp.textContent = "Copier", 1500); }
    const a = e.target.closest("a[href^='http']");
    if (a) { e.preventDefault(); rpc("open.external", { url: a.href }); }
  });
  window.addEventListener("focus", () => { if (Date.now() - (S.lastAcct || 0) > 60000) { S.lastAcct = Date.now(); refreshAccount(); } });
}
function toggleSidebar() {
  const sb = $("#sidebar");
  sb.classList.toggle("hidden");
  renderSidebar();
  if (!sb.classList.contains("hidden")) $("#side-filter").focus();
}

/* ------------------------------------------------------------------ background */
const Bg = {
  mode: "grid", t: 0, pts: null,
  start() {
    const c = $("#bg"), ctx = c.getContext("2d");
    const resize = () => { c.width = innerWidth * devicePixelRatio; c.height = innerHeight * devicePixelRatio; this.pts = null; };
    addEventListener("resize", resize); resize();
    const reduce = matchMedia("(prefers-reduced-motion: reduce)").matches;
    const frame = () => {
      this.t += 1;
      const visible = S.view === "home";
      if (!visible || this.mode === "none") { ctx.clearRect(0, 0, c.width, c.height); c.style.opacity = 0; }
      else { c.style.opacity = 1; this.mode === "particles" ? this.particles(ctx, c) : this.grid(ctx, c); }
      if (!reduce) setTimeout(() => requestAnimationFrame(frame), 33);
    };
    frame();
  },
  grid(ctx, c) {
    const light = Themes.isLight(Themes.now.bg), back = Themes.rgb(Themes.now.bg);
    const d = devicePixelRatio, W = c.width, H = c.height, cell = 56 * d, t = this.t / 60;
    const [r, g, b] = Themes.rgb(Themes.now.accent);
    ctx.clearRect(0, 0, W, H);
    // halo
    const gr = ctx.createRadialGradient(W / 2, H * 0.42, 0, W / 2, H * 0.42, Math.max(W, H) * 0.55);
    gr.addColorStop(0, `rgba(${r},${g},${b},0.13)`); gr.addColorStop(1, `rgba(${r},${g},${b},0)`);
    ctx.fillStyle = gr; ctx.fillRect(0, 0, W, H);
    // grid lines
    ctx.strokeStyle = `rgba(${Themes.rgb(Themes.now.text)},${light ? 0.06 : 0.035})`; ctx.lineWidth = 1;
    ctx.beginPath();
    for (let x = (W / 2) % cell; x < W; x += cell) { ctx.moveTo(x, 0); ctx.lineTo(x, H); }
    for (let y = (H / 2) % cell; y < H; y += cell) { ctx.moveTo(0, y); ctx.lineTo(W, y); }
    ctx.stroke();
    // glowing cells
    const cols = Math.ceil(W / cell), rows = Math.ceil(H / cell);
    for (let i = 0; i < 26; i++) {
      const seed = Math.sin(i * 91.7) * 43758.5;
      const cx = Math.floor((seed - Math.floor(seed)) * cols), cy = Math.floor((Math.sin(i * 12.9) * 0.5 + 0.5) * rows);
      const a = Math.max(0, Math.sin(t * 0.7 + i * 1.3)) ** 3 * 0.22;
      if (a < 0.01) continue;
      ctx.fillStyle = `rgba(${r},${g},${b},${a})`;
      ctx.fillRect((W / 2) % cell + (cx - 1) * cell + 1, (H / 2) % cell + (cy - 1) * cell + 1, cell - 2, cell - 2);
    }
    // scanning beam
    const sy = ((t * 0.08) % 1.4 - 0.2) * H;
    const beam = ctx.createLinearGradient(0, sy - 80 * d, 0, sy + 80 * d);
    beam.addColorStop(0, `rgba(${r},${g},${b},0)`); beam.addColorStop(0.5, `rgba(${r},${g},${b},0.05)`); beam.addColorStop(1, `rgba(${r},${g},${b},0)`);
    ctx.fillStyle = beam; ctx.fillRect(0, sy - 80 * d, W, 160 * d);
    // vignette
    const vg = ctx.createRadialGradient(W / 2, H / 2, Math.min(W, H) * 0.3, W / 2, H / 2, Math.max(W, H) * 0.75);
    vg.addColorStop(0, `rgba(${back},0)`); vg.addColorStop(1, `rgba(${back},0.9)`);
    ctx.fillStyle = vg; ctx.fillRect(0, 0, W, H);
  },
  particles(ctx, c) {
    const d = devicePixelRatio, W = c.width, H = c.height;
    const [r, g, b] = Themes.rgb(Themes.now.accent);
    if (!this.pts) this.pts = Array.from({ length: 90 }, () => ({ x: Math.random() * W, y: Math.random() * H, vx: (Math.random() - .5) * .3 * d, vy: (Math.random() - .5) * .3 * d }));
    ctx.clearRect(0, 0, W, H);
    const max = 130 * d;
    for (const p of this.pts) { p.x = (p.x + p.vx + W) % W; p.y = (p.y + p.vy + H) % H; }
    for (let i = 0; i < this.pts.length; i++) for (let j = i + 1; j < this.pts.length; j++) {
      const a = this.pts[i], bb = this.pts[j], dist = Math.hypot(a.x - bb.x, a.y - bb.y);
      if (dist < max) { ctx.strokeStyle = `rgba(${r},${g},${b},${(1 - dist / max) * 0.16})`; ctx.beginPath(); ctx.moveTo(a.x, a.y); ctx.lineTo(bb.x, bb.y); ctx.stroke(); }
    }
    ctx.fillStyle = `rgba(${r},${g},${b},0.5)`;
    for (const p of this.pts) { ctx.beginPath(); ctx.arc(p.x, p.y, 1.6 * d, 0, 7); ctx.fill(); }
  },
};

/* skills of the camra.fr account, for the browser preview */
const MockSkills = {
  items: { "driver-kmdf": { name: "driver-kmdf", description: "Écrire un pilote KMDF propre", content: "# Pilote KMDF\nSuis le modèle KMDF, gère chaque IRQL…", mcp: ["github"], scope: "official", updated: 1 } },
  call(path, body) {
    const it = Object.values(this.items);
    if (path === "/api/skills?shared=1") return { items: it.map(({ content, ...x }) => x) };
    if (path === "/api/shop/install") { for (const [n, s] of Object.entries(this.items)) if (s.shop === body.id) delete this.items[n]; return { success: true }; }
    if (path.startsWith("/api/skills/item/")) { const s = this.items[path.slice(17).replace("?shared=1", "")]; if (!s) throw new Error("ERR_NOT_FOUND"); return s; }
    if (path === "/api/skills/mine") { this.items[body.name] = { ...body, scope: "mine", updated: Date.now() }; return { success: true, name: body.name }; }
    if (path === "/api/skills/mine/delete") { delete this.items[body.name]; return { success: true }; }
    if (path === "/api/skills/import") return { name: "pdf", description: "Lire et remplir des PDF", content: "# PDF\nUtilise pypdf…", mcp: [], source: body.url || null, valid: true };
    if (path === "/api/skills/libraries") return { libraries: [{ id: "demo", name: "demo/skills", desc: "Bibliothèque de démonstration", url: "https://github.com/demo/skills" }] };
    if (path.startsWith("/api/skills/library/")) return { items: [{ name: "pdf", url: "https://github.com/demo/skills/tree/HEAD/skills/pdf" }] };
    return null;
  },
};

const MockMemory = {
  st: { memory: true, auto_skills: true, max: 100, items: [{ id: 1, content: "Code en C++ sous Windows", updated: 1 }, { id: 2, content: "Préfère les réponses courtes", updated: 2 }] },
  call(path, b) {
    const s = this.st;
    if (path === "/api/memory" && !b) return JSON.parse(JSON.stringify(s));
    if (path === "/api/memory/prefs") { Object.assign(s, b); return s; }
    if (path === "/api/memory/delete") { s.items = b.all ? [] : s.items.filter(x => x.id !== b.id); return { success: true }; }
    const id = b.id || Date.now();
    s.items = [{ id, content: b.content, updated: id }, ...s.items.filter(x => x.id !== id)];
    return { success: true, id, content: b.content };
  },
};

const MockTeam = {   // GET /api/team/shared*, see team.js
  team: { name: "Studio Nova", people: 3 },
  items: [{ id: "0123456789ab", title: "Plan du lancement", by: "Léa", mine: false, space: "def", can_remove: false, updated: new Date().toISOString(), model: "camra-arion",
    messages: [{ role: "user", text: "Fais un plan de lancement sur 2 semaines.", files: 1 }, { role: "assistant", text: "**Semaine 1** : finir la page et la vidéo.\n\n**Semaine 2** : prévenir les clients, puis publier.", model: "camra-arion" }] }],
  call(path, b) {
    const id = path.split("/")[4], s = this.items.find(x => x.id === (b?.id || id));
    if (!b) { if (id && !s) throw new Error("ERR_NOT_FOUND"); return JSON.parse(JSON.stringify(id ? s : { team: this.team, items: this.items })); }
    if (id === "delete") { this.items = this.items.filter(x => x !== s); return { success: true }; }
    const old = this.items.find(x => x.source === b.source), v = { ...b, by: "camra", mine: true, can_remove: true, space: null, updated: new Date().toISOString(), messages: b.messages.map(m => ({ role: m.role, text: msgText(m.content), model: m.model })) };
    if (old) Object.assign(old, v); else this.items.unshift({ ...v, id: Date.now().toString(16).padStart(12, "0") });
    return { id: (old || this.items[0]).id };
  },
};
const MockSpaces = {
  items: [{ id: "abc", name: "Refonte de camra.fr", instructions: "Réponds en français.\nGarde le violet de la charte.", updated: 1, files: [{ id: 1, name: "charte.md", size: 1500 }], conversations: [], mine: true, by: "camra", team: null, can_edit: true, can_stop: true, touched: false },
    { id: "def", name: "Lancement", instructions: "Ton simple, phrases courtes.", updated: 1, files: [{ id: 2, name: "calendrier.xlsx", size: 2400 }], conversations: [], mine: false, by: "Léa", team: "read", can_edit: false, can_stop: false, touched: false }],
  call(path, b) {
    const sp = this.items.find(x => x.id === (b && (b.space || b.id)));
    if (!b) return JSON.parse(JSON.stringify({ items: this.items, limits: { inline: 40000, file: 200000 } }));
    if (path === "/api/spaces") { if (sp) Object.assign(sp, b); else this.items.unshift({ id: b.id = "p" + Date.now(), name: b.name, instructions: b.instructions, files: [], conversations: [], mine: true, team: null, can_edit: true }); return { success: true, id: b.id, name: b.name }; }
    if (path === "/api/spaces/team") sp.team = b.share;
    if (path === "/api/spaces/delete") this.items = this.items.filter(x => x !== sp);
    if (path === "/api/spaces/file") sp.files.push({ id: Date.now(), name: b.name, size: b.text.length });
    if (path === "/api/spaces/file/delete") sp.files = sp.files.filter(f => f.id !== b.id);
    if (path === "/api/spaces/move") { for (const x of this.items) x.conversations = x.conversations.filter(c => c !== b.conversation); if (sp) sp.conversations.push(b.conversation); }
    return { success: true };
  },
};

const MockAccount = {
  assistants: [
    { id: "as1", mine: true, name: "Prof de C++", icon: "🎓", description: "Explique le C++ pas à pas, avec des exercices", instructions: "Tu es un professeur de C++ patient.\nPose des questions pour guider, ne donne la solution que si on la demande deux fois.", starters: ["Interroge-moi sur les pointeurs", "Relis mon exercice"], files: [{ id: 1, name: "cours.md", size: 5200 }], conversations: [], share: null },
    { id: "as2", mine: false, name: "Relecteur de README", icon: "📖", description: "Rend un README clair", instructions: "Relis le README et propose une version plus claire.", starters: ["Relis ce README"], files: [], conversations: [], share: null },
  ],
  mine: [{ id: 1, title: "Point du jour", text: "Résume ma journée : «ce que j'ai fait»" }],
  library: [{ id: "explain", cat: "code", icon: "💻", title: "Expliquer du code", text: "Explique ce que fait ce code : d'abord en deux phrases, puis bloc par bloc.\n\n«colle ton code»" },
    { id: "mail", cat: "write", icon: "✉️", title: "Écrire un e-mail", text: "Écris un e-mail à «destinataire» pour «objet»." }],
  call(path, b) {
    const a = this.assistants.find(x => x.id === (b && (b.space || b.id || b.assistant)));
    const id = b?.id || "n" + Date.now();
    if (path.startsWith("/api/prompts?")) return JSON.parse(JSON.stringify({ library: this.library, mine: this.mine }));
    if (path === "/api/prompts/mine") this.mine = [{ id, title: b.title, text: b.text }, ...this.mine.filter(x => x.id !== id)];
    if (path === "/api/prompts/mine/delete") this.mine = this.mine.filter(x => x.id !== b.id);
    if (path.startsWith("/api/app/share/")) return { kind: "assistant", title: "Coach sportif", assistant: { icon: "🏃", description: "Prépare un trail", instructions: "Tu es un coach de trail.", starters: ["Prépare mes 100 km"], files: 0 } };
    if (path === "/api/assistants" && !b) return JSON.parse(JSON.stringify({ items: this.assistants, limits: {} }));
    if (path === "/api/assistants") { const v = { ...b, starters: b.starters.filter(Boolean) }; if (a) Object.assign(a, v); else this.assistants.unshift({ files: [], conversations: [], share: null, mine: true, ...v, id }); }
    if (path === "/api/assistants/add") this.assistants.unshift({ id, mine: false, name: "Coach sportif", icon: "🏃", description: "Prépare un trail", instructions: "Tu es un coach de trail.", starters: ["Prépare mes 100 km"], files: [], conversations: [], share: null });
    if (path === "/api/assistants/delete") this.assistants = this.assistants.filter(x => x !== a);
    if (path === "/api/assistants/share") return { share: a.share = b.on ? { id: "abcdefghijklmnop", url: "https://camra.fr/s/?id=abcdefghijklmnop", views: 0 } : null };
    if (path === "/api/assistants/use" && a) a.conversations.push(b.conversation);
    return { success: true, id };
  },
};

const MockLibrary = {
  folders: [], marks: {},
  call(path, b) {
    if (!b) return JSON.parse(JSON.stringify({ folders: this.folders, marks: Object.values(this.marks), limits: { folders: 100, name: 60 } }));
    if (path === "/api/library/folder") { const f = this.folders.find(x => x.id === b.id); if (f) f.name = b.name; else this.folders.push({ id: b.id = "f" + Date.now(), name: b.name }); return { success: true, id: b.id }; }
    if (path === "/api/library/folder/delete") { this.folders = this.folders.filter(f => f.id !== b.id); for (const m of Object.values(this.marks)) if (m.folder === b.id) m.folder = null; }
    if (path === "/api/library/file") for (const id of b.conversations) this.marks[id] = { id, pinned: false, favorite: false, ...this.marks[id], folder: this.marks[id]?.folder || b.folder };
    if (path === "/api/library/mark") { const { conversation: id, ...c } = b; this.marks[id] = { id, folder: null, pinned: false, favorite: false, ...this.marks[id], ...c }; }
    return { success: true };
  },
};

const MockStyles = {
  mine: [{ id: "u1", name: "Mes e-mails", text: "Phrases courtes, tutoiement, pas de listes." }],
  call(path, b) {
    if (!b) return JSON.parse(JSON.stringify({ presets: ["concise", "explain", "formal"].map(id => ({ id, text: "…" })), mine: this.mine, max: 30 }));
    if (path.endsWith("/delete")) { this.mine = this.mine.filter(s => s.id !== b.id); return { success: true }; }
    const id = b.id || "u" + (this.mine.length + 2), i = this.mine.findIndex(s => s.id === id);
    this.mine.splice(i < 0 ? this.mine.length : i, 1, { ...b, id });
    return { success: true, id };
  },
};

/* ------------------------------------------------------------------ browser mock (UI preview outside the app) */
const Mock = {
  sessions: {}, items: [],
  settings: { pcAvailable: true, baseUrl: "https://api.camra.fr/v1", defaultModel: "camra-gpt", defaultMode: "agent", effort: "default", customInstructions: "", autoAccept: false, spellCheck: true, collapseLong: true, layout: "top", accent: "#8b5cf6", theme: "camra", background: "grid", timelineWidth: "comfortable", autoCompact: true, summaryAt: 60000, messageCap: 0, contextLimit: 200000, retainedTokens: 15000, contextReserve: "", summaryModel: "", notifyOnDone: true, lastCwd: "C:\\Users\\demo\\Projets\\site", recentModels: [], recentProjects: [], openTabs: [], activeTab: "", hasKey: true, keyMasked: "sk-cam…1234" },
  async call(m, p) {
    const now = Date.now();
    switch (m) {
      case "init": return { version: "preview", settings: this.settings, sessions: Object.values(this.sessions), home: "C:\\Users\\demo", windows: true };
      case "settings.get": return this.settings;
      case "settings.save": Object.assign(this.settings, p); return this.settings;
      case "account.get": return { name: "demo", remaining_tokens: 0, camraTokens: { limit: 120000000, used: 73000000, reserved: 0, remaining: 47000000 } };
      case "link.start": setTimeout(() => dispatch({ event: "link.status", data: { linkId: "m", status: "approved", settings: Object.assign(this.settings, { hasKey: true, linkedName: "demo", linkedKeyName: "PC" }) } }), 1500); return { linkId: "m", userCode: "ABCD-1234", url: "https://camra.fr/app/link" };
      case "spaces.call": if (p.path.startsWith("/api/team/")) return MockTeam.call(p.path, p.body); return (p.path.startsWith("/api/spaces") && !MockAccount.assistants.some(a => a.id === p.body?.space) ? MockSpaces : MockAccount).call(p.path, p.body);
      case "styles.call": return MockStyles.call(p.path, p.body);
      case "memory.call": return MockMemory.call(p.path, p.body);
      case "mcp.login": await new Promise(r => setTimeout(r, 800)); this.signed = { ...this.signed, [p.name]: true }; return this.call("mcp.status", {});
      case "mcp.logout": this.signed = { ...this.signed, [p.name]: false }; return this.call("mcp.status", {});
      case "doc.extract": return { text: "Texte de " + p.name, truncated: false };
      case "skills.call": return MockSkills.call(p.path, p.body);
      case "site.open": return true;
      case "share.list": return { shares: Object.values(this.shares || {}).filter(x => x.source === p.id) };
      case "share.create": { const ref = p.artifact?.id || "", id = p.id + "-" + (ref || "conversation"), url = "https://camra.fr/s/?id=" + id; this.sharedLast = p; this.shares = { ...this.shares, [id]: { id, url, ref, source: p.id, kind: ref ? "artifact" : "conversation", views: 0, created_at: new Date().toISOString() } }; return { id, url }; }
      case "share.delete": delete this.shares[p.id]; return { success: true };
      case "mcp.config": return { path: "C:\\Users\\demo\\.config\\camra\\mcp.json", dir: "C:\\Users\\demo\\.config\\camra", error: "", bun: "C:\\Users\\demo\\.bun\\bin\\bunx.exe", chrome: "" };
      case "mcp.status": case "mcp.restart": return (this.settings.mcpServers || []).map(c => ({ name: c.name, enabled: c.enabled, remote: !!c.url, signedIn: !!(this.signed || {})[c.name], status: !c.enabled ? "stopped" : c.url && !(this.signed || {})[c.name] ? "auth" : "ready", error: "", tools: c.enabled && !(c.url && !(this.signed || {})[c.name]) ? ["check_login", "search_forum", "get_thread"] : [], stderr: "" }));
      case "models.list": return { data: Models.FALLBACK.map(id => ({ id })) };
      case "session.create": { const s = { id: "s" + now, title: p.private ? "Conversation privée" : "New conversation", private: !!p.private, style: p.style || "", model: p.model, mode: p.mode, cwd: p.cwd, effort: "default", messages: [], summary: "", summaryUpTo: 0, updatedAt: now, createdAt: now }; this.sessions[s.id] = s; return s; }
      case "session.get": return this.sessions[p.id];
      case "work.start": { const s = await this.call("session.create", { model: p.model, mode: p.plan ? "plan" : "agent", cwd: p.cwd }); s.work = true; return { session: s, tooWide: false }; }
      case "session.update": Object.assign(this.sessions[p.id], p); return this.sessions[p.id];
      case "library.call": return MockLibrary.call(p.path, p.body);
      case "items.list": return { items: [...this.items, ...(p.extra || [])].filter(x => (!p.kind || x.k === p.kind) && (!p.q || (x.name + " " + x.title).toLowerCase().includes(p.q.toLowerCase()))), more: false };
      case "items.get": return p.kind === "img" ? { url: "icon.png" } : { name: "notes.md", text: "# Notes" };
      case "artifact.data": { const k = p.conversation + "/" + p.ref; this.kept = this.kept || {}; if (p.data) { this.kept[k] = p.data; return { success: true }; } return { data: this.kept[k] || {} }; }
      case "artifact.ask": await new Promise(r => setTimeout(r, 400)); dispatch({ event: "artifact.delta", data: { ask: p.ask, text: "Réponse à : " } }); return { text: "Réponse à : " + p.messages[p.messages.length - 1].content, model: "camra-gpt", tokens: 1200 };
      case "artifact.edit": { const s = this.sessions[p.id], a = p.artifact, last = s.messages[s.messages.length - 1], text = "[Modifié à la main]\n````artifact type=" + a.type + ' id="' + a.id + '" title="' + a.title + '"\n' + a.code + "\n````"; if (last && CAMRA_ARTIFACTS.isManual(msgText(last.content))) s.messages.pop(); const message = { role: "user", content: text, ts: now }; s.messages.push(message); return { index: s.messages.length - 1, message }; }
      case "session.delete": delete this.sessions[p.id]; return true;
      case "session.import": { const r = { results: {}, sessions: [] }; for (const s of p.sessions) { const old = this.sessions[s.id]; r.results[s.id] = old ? "kept" : "added"; if (!old) r.sessions.push(this.sessions[s.id] = { mode: "chat", model: "camra-gpt", cwd: "", effort: "default", summary: "", summaryUpTo: 0, ...s }); } return r; }
      case "session.branch": { const s = this.sessions[p.id], b = { ...s, id: "s" + now, branchOf: s.id, title: p.index ? "⑂ " + s.title.replace(/^⑂ /, "") : "New conversation", messages: s.messages.slice(0, p.index), updatedAt: now }; this.sessions[b.id] = b; return b; }
      case "session.export": this.exported = p; return "C:\\Users\\demo\\essai." + p.ext;
      case "search.sessions": return { items: Object.values(this.sessions).flatMap(s => {
        const hits = s.messages.flatMap((m, index) => { const text = msgText(m.content), at = text.toLowerCase().indexOf(p.q.toLowerCase()), end = at + p.q.length; return at < 0 ? [] : [{ index, parts: [[text.slice(Math.max(0, at - 50), at), false], [text.slice(at, end), true], [text.slice(end, at + 120), false]] }]; }).slice(0, 2);
        return hits.length ? [{ id: s.id, title: s.title, hits }] : []; }) };
      case "compare.start": p.models.forEach((model, i) => setTimeout(() => dispatch({ event: "cmp.done", data: { runId: "r", model, content: "Réponse de **" + model + "**.", ms: 1200 + i * 400, firstMs: 300, prompt: 40, completion: 60 } }), 200 * (i + 1))); return "r";
      case "compare.keep": { const s = { id: "s" + now, title: p.text.slice(0, 48), model: p.model, mode: "agent", cwd: p.cwd, effort: "default", messages: [{ role: "user", content: p.text }, { role: "assistant", content: p.answer, model: p.model, usage: { prompt: p.prompt, completion: p.completion } }], summary: "", summaryUpTo: 0, updatedAt: now, createdAt: now }; this.sessions[s.id] = s; return s; }
      case "session.list": return Object.values(this.sessions);
      case "chat.send": {
        const s = this.sessions[p.id];
        const um = { role: "user", content: p.text };
        s.messages.push(um); if (!s.private) s.title = p.text.slice(0, 40);
        dispatch({ event: "msg.append", data: { sessionId: s.id, index: s.messages.length - 1, message: um } });
        dispatch({ event: "turn.start", data: { sessionId: s.id } });
        const reply = "Voici un **aperçu** de l'interface (mode navigateur).\n\n```js\nconst api = \"https://api.camra.fr/v1\";\nconsole.log(api);\n```\n\n- Point 1\n- Point 2";
        let i = 0;
        const tick = () => {
          if (i < reply.length) { dispatch({ event: "msg.delta", data: { sessionId: s.id, text: reply.slice(i, i + 6) } }); i += 6; setTimeout(tick, 30); return; }
          const am = { role: "assistant", content: reply, model: s.model, usage: { prompt: 812, completion: 64 } };
          s.messages.push(am);
          dispatch({ event: "msg.append", data: { sessionId: s.id, index: s.messages.length - 1, message: am } });
          dispatch({ event: "turn.end", data: { sessionId: s.id } });
        };
        setTimeout(tick, 300);
        return true;
      }
      case "dialog.folder": return "C:\\Users\\demo\\Projets\\site";
      case "welcome.look": return { path: p.path, empty: false };
      case "welcome.trial": return { path: "C:\\Users\\demo\\Documents\\Camra\\Premier essai", empty: true };
      default: return null;
    }
  },
};

/* A new version is only kept once its page says that it is ready (UpdateGuard.cs). */
async function started() {
  const r = await rpc("app.started").catch(e => console.error(e));
  if (!r?.failed) return;
  const dlg = h("div", { class: "dialog" }, h("h3", {}, I18N.f("CAMRA est revenue à la version {X}", S.version)),
    h("p", {}, I18N.f("La version {X} ne s'ouvrait pas correctement sur cet ordinateur. Tes conversations sont toujours là, et la version suivante s'installera d'elle-même.", r.failed)),
    h("div", { class: "btns" }, h("button", { class: "btn primary", onclick: () => close() }, "OK")));
  const close = modal(dlg);
}
/* Without the answer to "init" nothing on the page works: say so, and leave a way out, instead of a window that looks frozen. */
function startProblem(detail) {
  $("#start-problem")?.remove();
  if (!S.settings.language) I18N.set((navigator.language || "fr").slice(0, 2)); // the settings did not come
  document.body.append(h("div", { id: "start-problem", role: "alert" },
    h("b", {}, "CAMRA n'a pas fini de démarrer"),
    h("p", {}, detail),
    h("button", { class: "btn primary", onclick: () => location.reload() }, "Réessayer")));
}
document.addEventListener("DOMContentLoaded", () => {
  const slow = setTimeout(() => startProblem("Le programme ne répond pas. Réessaie, ou ferme CAMRA et relance-la."), 10_000);
  init().then(() => { $("#start-problem")?.remove(); started(); }, e => { console.error(e); startProblem("Erreur au démarrage : " + e.message); }).finally(() => clearTimeout(slow));
});
