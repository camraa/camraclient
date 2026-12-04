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
const fmtNum = n => n >= 1e9 ? (n / 1e9).toFixed(2) + " Md" : n >= 1e6 ? (n / 1e6).toFixed(2) + " M" : n >= 1e4 ? (n / 1e3).toFixed(1) + " k" : String(Math.round(n));
const timeAgo = ts => {
  const d = (Date.now() - ts) / 1000;
  if (d < 60) return "à l'instant";
  if (d < 3600) return Math.floor(d / 60) + " min";
  if (d < 86400) return Math.floor(d / 3600) + " h";
  if (d < 86400 * 7) return Math.floor(d / 86400) + " j";
  return new Date(ts).toLocaleDateString("fr-FR");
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
  { label: "Support", run: () => site("support") },
];
const baseName = p => (p || "").replace(/[\\/]+$/, "").split(/[\\/]/).pop() || p;

/* ------------------------------------------------------------------ init */
async function init() {
  const r = await rpc("init");
  S.version = r.version;
  S.settings = r.settings;
  S.home = r.home;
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
  document.documentElement.style.setProperty("--accent", st.accent || "#8b5cf6");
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
  const recent = [...S.sessions.values()].filter(s => !s.archived).sort((a, b) => b.updatedAt - a.updatedAt).slice(0, 6);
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
  const items = [...S.sessions.values()].filter(s => !!s.archived === arch && (!q || s.title.toLowerCase().includes(q) || (s.cwd || "").toLowerCase().includes(q)))
    .sort((a, b) => (b.pinned - a.pinned) || (b.updatedAt - a.updatedAt));
  let group = null;
  for (const s of items) {
    const g = s.pinned ? "Épinglées" : groupOf(s.updatedAt);
    if (g !== group) { list.append(h("div", { class: "side-group" }, g)); group = g; }
    const el = h("div", { class: "side-item" + (S.active === s.id ? " active" : "") },
      h("div", { class: "t" }, (S.running.has(s.id) ? "● " : "") + s.title),
      h("div", { class: "m" }, `${Models.pretty(s.model)}${s.cwd ? " · " + baseName(s.cwd) : ""} · ${timeAgo(s.updatedAt)}`));
    el.onclick = () => activate(s.id);
    el.oncontextmenu = e => { e.preventDefault(); sessionMenu(s.id, e.clientX, e.clientY); };
    list.append(el);
  }
  if (!items.length) list.append(h("div", { class: "empty" }, arch ? "Aucune conversation archivée" : "Aucune conversation"));
}
function groupOf(ts) {
  const d = new Date(ts), now = new Date();
  const days = Math.floor((new Date(now.toDateString()) - new Date(d.toDateString())) / 864e5);
  return days === 0 ? "Aujourd'hui" : days === 1 ? "Hier" : days < 7 ? "Cette semaine" : days < 31 ? "Ce mois-ci" : "Plus ancien";
}

function sessionMenu(id, x, y) {
  const s = S.sessions.get(id);
  if (!s) return;
  showMenu(x, y, [
    { label: "Renommer", run: () => renameSession(id) },
    { label: s.pinned ? "Désépingler" : "Épingler", run: () => updateSession(id, { pinned: !s.pinned }) },
    { label: s.archived ? "Désarchiver" : "Archiver", run: async () => { await updateSession(id, { archived: !s.archived }); if (!s.archived) closeTab(id); } },
    { label: "Ouvrir le dossier du projet", disabled: !s.cwd, run: () => rpc("open.folder", { path: s.cwd }) },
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
  await rpc("session.delete", { id });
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

function updateCtxMeter() {
  const el = $("#ctx-meter");
  if (!el) return;
  if (!S.cur) { el.textContent = ""; return; }
  let chars = (S.cur.summary || "").length;
  const msgs = S.cur.messages || [];
  for (let i = S.cur.summaryUpTo || 0; i < msgs.length; i++) chars += JSON.stringify(msgs[i]).length;
  const tok = Math.round(chars / 4), lim = S.settings.contextLimit || 200000;
  const pct = Math.min(100, Math.round(tok / lim * 100));
  el.textContent = tok > 0 ? `${fmtNum(tok)} · ${pct}%` : "";
  el.title = `Contexte estimé : ${tok} / ${lim} tokens`;
}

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
    return COMMANDS.filter(x => x.n.startsWith(v.toLowerCase()));
  };
  const renderPop = () => {
    const items = popItems();
    pop.classList.toggle("hidden", !items.length);
    pop.innerHTML = "";
    popSel = Math.min(popSel, Math.max(0, items.length - 1));
    items.forEach((it, i) => {
      const el = h("div", { class: "cmd-item" + (i === popSel ? " sel" : "") }, h("span", { class: "n" }, it.n), h("span", { class: "d" }, it.d));
      el.onmousedown = e => { e.preventDefault(); ta.value = it.n; pop.classList.add("hidden"); submit(); };
      pop.append(el);
    });
  };
  ta.addEventListener("input", () => { autosize(); renderPop(); });
  ta.addEventListener("keydown", e => {
    const items = popItems();
    if (!pop.classList.contains("hidden") && items.length) {
      if (e.key === "ArrowDown") { e.preventDefault(); popSel = (popSel + 1) % items.length; renderPop(); return; }
      if (e.key === "ArrowUp") { e.preventDefault(); popSel = (popSel - 1 + items.length) % items.length; renderPop(); return; }
      if (e.key === "Tab") { e.preventDefault(); ta.value = items[popSel].n + " "; renderPop(); return; }
      if (e.key === "Enter" && !e.shiftKey) { e.preventDefault(); ta.value = items[popSel].n; pop.classList.add("hidden"); submit(); return; }
    }
    if (e.key === "Enter" && !e.shiftKey && !e.isComposing) { e.preventDefault(); submit(); }
    if (e.key === "Escape" && S.cur && S.running.has(S.cur.id)) rpc("chat.stop", { id: S.cur.id });
  });
  ta.addEventListener("blur", () => setTimeout(() => pop.classList.add("hidden"), 120));
  ta.addEventListener("paste", e => {
    const files = [...(e.clipboardData?.files || [])].filter(f => f.type.startsWith("image/"));
    if (!files.length) return;
    e.preventDefault();
    files.forEach(readImageFile);
  });
  c.addEventListener("dragover", e => { e.preventDefault(); if (!$(".drop-hint", c)) c.append(h("div", { class: "drop-hint" }, "Déposer les images ici")); });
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
      { label: "Commandes", key: "/", run: () => { ta.value = "/"; ta.focus(); renderPop(); } },
      { label: "Contexte (fichier du projet)", key: "@", run: () => pickFiles(false) },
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
function readTextFile(f) {
  if (f.size > 1e6) return toast("Fichier trop gros (1 Mo max)", "err");
  const r = new FileReader();
  r.onload = () => { S.attachments.push({ name: f.name, text: r.result }); renderAttachments(); };
  r.readAsText(f);
}
async function pickFiles(images) {
  try {
    const files = await rpc("dialog.files", { images, initial: S.cur?.cwd || S.draft.cwd });
    for (const f of files) {
      if (f.error) toast(`${f.name} : ${f.error}`, "err");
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
    const [cmd, ...rest] = text.split(/\s+/);
    const arg = rest.join(" ");
    ta.value = ""; ta.dispatchEvent(new Event("input"));
    return runCommand(cmd.toLowerCase(), arg);
  }

  if (!S.settings.hasKey) return showWelcome();

  // shell
  if (text.startsWith("!") && !S.attachments.length) {
    const cmd = text.slice(1).trim();
    if (!cmd) return;
    ta.value = ""; ta.dispatchEvent(new Event("input"));
    const id = await ensureSession();
    try { await rpc("shell.run", { id, command: cmd }); } catch (e) { toast(e.message, "err"); }
    return;
  }

  const images = S.attachments.filter(a => a.image).map(a => a.image);
  const files = S.attachments.filter(a => a.text != null);
  if (files.length)
    text += "\n\n" + files.map(f => `Fichier joint : ${f.path || f.name}\n\`\`\`\n${f.text}\n\`\`\``).join("\n\n");
  ta.value = ""; ta.dispatchEvent(new Event("input"));
  S.attachments = []; renderAttachments();
  const id = await ensureSession();
  try {
    S.running.add(id);
    updateComposer(); renderTabs();
    await rpc("chat.send", { id, text, images });
  } catch (e) {
    S.running.delete(id); updateComposer(); renderTabs();
    toast(e.message, "err");
  }
}

async function ensureSession() {
  if (S.cur) return S.cur.id;
  const sum = await rpc("session.create", { cwd: S.draft.cwd, model: S.draft.model, mode: S.draft.mode });
  S.sessions.set(sum.id, sum);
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
function showMenu(x, y, items, dir) {
  closeMenus();
  const m = h("div", { class: "menu" });
  for (const it of items) {
    if (it === "-") { m.append(h("div", { class: "sep" })); continue; }
    if (it.header) { m.append(h("div", { class: "mh" }, it.header)); continue; }
    m.append(h("button", {
      class: "mi", disabled: it.disabled, style: it.danger ? "color:var(--err)" : (it.disabled ? "opacity:.4" : null),
      onclick: () => { closeMenus(); it.run && it.run(); }
    }, it.check != null ? h("span", { style: "width:14px;color:var(--accent)" }, it.check ? "✓" : "") : null, it.label, it.key ? h("span", { class: "k" }, it.key) : null));
  }
  placeMenu(m, x, y, dir);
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

function openModeMenu(anchor) {
  const r = anchor.getBoundingClientRect();
  const mode = ctxMode(), eff = ctxEffort() || "default";
  showMenu(r.left, r.top, [
    { header: "Mode" },
    { label: "Agent — fichiers, recherche et shell", check: mode === "agent", run: () => setMode("agent") },
    { label: "Chat — conversation simple", check: mode === "chat", run: () => setMode("chat") },
    "-",
    { header: "Effort de raisonnement" },
    ...["default", "low", "medium", "high"].map(e => ({ label: effortLabel(e), check: eff === e, run: () => setMode(null, e) })),
    "-",
    { label: "Instructions personnalisées…", run: editInstructions },
  ], "up");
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

function appendMessage(m, index, animate = true) {
  const tl = $("#timeline");
  let el;
  if (m.role === "user") {
    if (m.shell) {
      el = h("div", { class: "msg user shell" }, h("div", { class: "bubble" }, "> " + m.shell + "\n" + (m.shellOutput || "")));
    } else {
      const text = msgText(m.content);
      const imgs = Array.isArray(m.content) ? m.content.filter(p => p.type === "image_url").map(p => h("img", { src: p.image_url.url })) : [];
      const bubble = h("div", { class: "bubble" }, imgs.length ? h("div", { class: "imgs" }, imgs) : null, text);
      el = h("div", { class: "msg user" }, h("div", {}, bubble));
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
      if (m.content) el.append(h("div", { class: "body md", html: MD.render(m.content) }));
      for (const tc of m.tool_calls || []) {
        let args = {};
        try { args = JSON.parse(tc.function.arguments || "{}"); } catch { }
        const d = h("details", { class: "tool run" },
          h("summary", {}, h("span", { class: "st" }), h("span", { class: "tn" }, toolLabel(tc.function.name)), h("span", { class: "ts" }, toolSummary(tc.function.name, args))),
          h("pre", {}, toolDetail(tc.function.name, args)));
        S.toolEls.set(tc.id, d);
        el.append(d);
      }
      if (m.content && !(m.tool_calls || []).length) {
        el.append(h("div", { class: "meta" },
          h("span", {}, Models.pretty(m.model || "")),
          m.usage ? h("span", {}, `${fmtNum(m.usage.prompt)} → ${fmtNum(m.usage.completion)} tokens`) : null,
          h("button", { onclick: () => { navigator.clipboard.writeText(m.content); toast("Copié", "ok"); } }, "Copier")));
      }
    }
  } else if (m.role === "tool") {
    const d = S.toolEls.get(m.tool_call_id);
    const fail = /^(Erreur|L'utilisateur a refusé)/.test(m.content || "") || /\[code de sortie [1-9]/.test(m.content || "");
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

const toolLabel = n => ({ list_dir: "Lister", read_file: "Lire", write_file: "Écrire", edit_file: "Modifier", search: "Chercher", run_command: "Shell" }[n] || n);
function toolSummary(n, a) {
  if (n === "run_command") return a.command || "";
  if (n === "search") return `${a.pattern || ""}${a.path ? "  dans " + a.path : ""}`;
  return a.path || ".";
}
function toolDetail(n, a) {
  if (n === "write_file") return `${a.path}\n\n${(a.content || "").slice(0, 4000)}${(a.content || "").length > 4000 ? "\n…" : ""}`;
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
  body.innerHTML = MD.render(S.live.text);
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
    S.cur.title = sum.title; S.cur.mode = sum.mode; S.cur.model = sum.model; S.cur.cwd = sum.cwd; renderHead(); updateComposer();
    rpc("window.title", { title: `${sum.title} — CAMRA` }).catch(() => {});
  }
  renderTabs(); renderSidebar();
});
on("session.compacted", d => {
  if (S.cur && d.sessionId === S.cur.id) {
    S.cur.summary = d.summary; S.cur.summaryUpTo = d.upTo;
    const tl = $("#timeline");
    const old = $(".checkpoint", tl); if (old) old.remove();
    const cp = h("details", { class: "checkpoint" }, h("summary", {}, `Checkpoint — ${d.upTo} messages résumés`), h("div", { class: "s" }, d.summary));
    tl.insertBefore(cp, tl.children[1] || null);
    updateCtxMeter();
    toast("Checkpoint créé", "ok");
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
on("tool.approval", d => {
  if (!S.cur || d.sessionId !== S.cur.id) { toast("Une conversation attend ton autorisation."); return; }
  const decide = decision => { rpc("tool.approve", { id: d.sessionId, callId: d.callId, decision }); card.remove(); };
  const detail = d.name === "run_command" ? d.args.command : d.name === "write_file" ? `${d.args.path}\n\n${(d.args.content || "").slice(0, 3000)}` :
    d.name === "edit_file" ? `${d.args.path}\n\n- ${d.args.old_string}\n+ ${d.args.new_string}` : JSON.stringify(d.args, null, 2);
  const card = h("div", { class: "approval" },
    h("div", { class: "h" }, d.name === "run_command" ? "L'agent veut exécuter cette commande :" : d.name === "write_file" ? "L'agent veut écrire ce fichier :" : "L'agent veut modifier ce fichier :"),
    h("pre", {}, detail),
    h("div", { class: "btns" },
      h("button", { class: "btn primary", onclick: () => decide("allow") }, "Autoriser"),
      h("button", { class: "btn", onclick: () => decide("always") }, `Toujours autoriser « ${toolLabel(d.name)} » ici`),
      h("button", { class: "btn danger", onclick: () => decide("deny") }, "Refuser")));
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
  let sel = 0, items = [];
  const render = () => {
    const q = input.value.toLowerCase().trim();
    list.innerHTML = "";
    const sess = [...S.sessions.values()].filter(s => !q || s.title.toLowerCase().includes(q) || (s.cwd || "").toLowerCase().includes(q))
      .sort((a, b) => b.updatedAt - a.updatedAt).slice(0, 30)
      .map(s => ({ t: s.title, m: `${Models.pretty(s.model)}${s.cwd ? " · " + s.cwd : ""} · ${timeAgo(s.updatedAt)}${s.archived ? " · archivée" : ""}`, run: () => activate(s.id) }));
    const cmds = COMMANDS.filter(c => q && (c.n.includes(q) || c.d.toLowerCase().includes(q))).map(c => ({ t: c.n, m: c.d, run: () => runCommand(c.n, "") }));
    items = [...cmds, ...sess];
    sel = Math.min(sel, Math.max(0, items.length - 1));
    items.forEach((it, i) => {
      const el = h("div", { class: "pi" + (i === sel ? " sel" : "") }, h("span", { class: "t" }, it.t), h("span", { class: "m" }, it.m));
      el.onclick = () => { close(); it.run(); };
      list.append(el);
    });
    if (!items.length) list.append(h("div", { class: "empty" }, "Aucun résultat"));
  };
  input.oninput = () => { sel = 0; render(); };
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
    h("p", {}, "Relie l'application à ton compte pour utiliser tes tokens. Pas encore de compte ? Crée-le et achète un pack sur camra.fr."),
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
const row = (title, sub, control) => h("div", { class: "row" }, h("div", { class: "lbl" }, h("b", {}, title), sub ? h("span", {}, sub) : null), control);
const sel = (value, opts, fn) => { const s = h("select", {}); for (const [v, l] of opts) s.append(h("option", { value: v, selected: v === value }, l)); s.onchange = () => fn(s.value); return s; };

function renderSettings() {
  const body = $("#set-body");
  body.innerHTML = "";
  const st = S.settings;
  const page = h("div", { class: "set-page" });
  body.append(page);
  const models = (S.models.length ? S.models : Models.normalize(Models.FALLBACK));
  const modelOpts = models.map(m => [m.id, `${m.name} (${m.family})`]);

  if (setPage === "preferences") {
    const layouts = h("div", { class: "layouts" });
    for (const [v, l] of [["top", "Onglets en haut"], ["side", "Onglets + historique"]]) {
      const b = h("button", { class: "layout-opt" + (st.layout === v ? " sel" : "") }, h("div", { class: "pv", html: v === "top"
        ? '<div style="position:absolute;left:8px;top:8px;display:flex;gap:4px"><i style="width:18px;height:5px;background:var(--accent);border-radius:3px"></i><i style="width:18px;height:5px;background:#3a3550;border-radius:3px"></i><i style="width:18px;height:5px;background:#3a3550;border-radius:3px"></i></div><i style="position:absolute;left:20px;right:20px;bottom:10px;height:8px;background:#2a2638;border-radius:4px"></i>'
        : '<div style="position:absolute;left:8px;top:8px;bottom:8px;width:26px;display:flex;flex-direction:column;gap:4px"><i style="height:5px;background:var(--accent);border-radius:3px"></i><i style="height:5px;background:#3a3550;border-radius:3px"></i><i style="height:5px;background:#3a3550;border-radius:3px"></i></div><i style="position:absolute;left:44px;right:10px;bottom:10px;height:8px;background:#2a2638;border-radius:4px"></i>' }), h("div", { class: "l" }, l));
      b.onclick = () => { saveSettings({ layout: v }); $("#sidebar").classList.toggle("hidden", v !== "side"); renderSidebar(); renderSettings(); };
      layouts.append(b);
    }
    page.append(h("h2", {}, "Préférences"), h("p", { class: "sub" }, "Disposition, valeurs par défaut et comportement des conversations"),
      h("h4", {}, "Général"),
      h("div", { class: "card" },
        row("Disposition", "Comment passer d'une conversation à l'autre", layouts),
        row("Accepter automatiquement les permissions", "L'agent écrit des fichiers et lance des commandes sans demander. À activer seulement si tu fais confiance au modèle.", sw(st.autoAccept, v => saveSettings({ autoAccept: v }))),
        row("Correcteur orthographique", "Souligne les fautes pendant la saisie", sw(st.spellCheck, v => saveSettings({ spellCheck: v }))),
        row("Notification de fin", "Fait clignoter la fenêtre quand une réponse se termine en arrière-plan", sw(st.notifyOnDone, v => saveSettings({ notifyOnDone: v })))),
      h("h4", {}, "Nouvelles conversations"),
      h("div", { class: "card" },
        row("Modèle", "Utilisé pour toute nouvelle conversation", sel(st.defaultModel, modelOpts, v => { S.draft.model = v; saveSettings({ defaultModel: v }); updateComposer(); })),
        row("Mode", "Agent : accès aux fichiers et au shell. Chat : discussion simple.", sel(st.defaultMode, [["agent", "Agent"], ["chat", "Chat"]], v => { S.draft.mode = v; saveSettings({ defaultMode: v }); })),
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
    for (const c of ["#8b5cf6", "#22d3ee", "#f5a524", "#34d399", "#f472b6", "#60a5fa", "#f87171"]) {
      const b = h("button", { class: "swatch" + (st.accent === c ? " sel" : ""), style: `background:${c}` });
      b.onclick = () => { saveSettings({ accent: c }); renderSettings(); };
      sws.append(b);
    }
    page.append(h("h2", {}, "Apparence"), h("p", { class: "sub" }, "Couleurs et fond animé"),
      h("div", { class: "card" },
        row("Couleur d'accent", null, sws),
        row("Fond animé", "Affiché derrière l'écran d'accueil", sel(st.background, [["grid", "Grille lumineuse"], ["particles", "Constellation"], ["none", "Aucun"]], v => saveSettings({ background: v })))));
  }

  if (setPage === "account") {
    const linked = st.linkedName || st.linkedKeyName;
    const linkCard = h("div", { class: "card" },
      row(linked ? `Connecté${st.linkedName ? " : " + st.linkedName : ""}` : "Compte camra.fr",
        linked ? `Clé utilisée : ${st.linkedKeyName || st.keyMasked}. Délier supprime la clé de ce PC.` : "Connecte-toi avec ton compte camra.fr : la clé API est récupérée automatiquement.",
        h("div", { style: "display:flex;gap:8px" },
          st.linkedAvatar ? h("img", { src: st.linkedAvatar, class: "avatar" }) : null,
          linked
            ? h("button", { class: "btn danger", onclick: async () => { if (await confirmDialog("Délier ce PC ?", "La clé API sera supprimée de cet ordinateur. Elle reste active sur ton compte.", "Délier")) { S.settings = await rpc("link.unlink"); refreshAccount(); renderSettings(); } } }, "Délier")
            : h("button", { class: "btn primary", onclick: startLink }, "Se connecter avec camra.fr"))),
      row("Espace client", "Acheter des tokens, gérer tes clés, voir ta consommation", h("div", { style: "display:flex;gap:8px;flex-wrap:wrap;justify-content:flex-end" },
        h("button", { class: "btn", onclick: () => site("packs") }, "Acheter des tokens ↗"),
        h("button", { class: "btn", onclick: () => site("keys") }, "Mes clés ↗"),
        h("button", { class: "btn", onclick: () => site("logs") }, "Consommation ↗"))));
    const keyIn = h("input", { type: "password", id: "key-input", placeholder: st.hasKey ? `Clé enregistrée : ${st.keyMasked}` : "sk-…", autocomplete: "off" });
    const save = h("button", { class: "btn primary" }, "Enregistrer");
    const info = h("div", {});
    save.onclick = async () => {
      save.disabled = true; save.textContent = "Vérification…";
      try {
        const r = await rpc("key.set", { key: keyIn.value });
        S.settings = await rpc("settings.get");
        toast(keyIn.value ? "Clé API enregistrée" : "Clé supprimée", "ok");
        keyIn.value = "";
        await refreshAccount(); await loadModels();
        renderSettings();
      } catch (e) { toast("Clé refusée : " + e.message, "err"); }
      save.disabled = false; save.textContent = "Enregistrer";
    };
    keyIn.onkeydown = e => { if (e.key === "Enter") save.click(); };
    const base = h("input", { type: "text", value: st.baseUrl });
    base.onchange = async () => { await saveSettings({ baseUrl: base.value.trim() }); refreshAccount(); loadModels(); };
    page.append(h("h2", {}, "Compte & clé API"), h("p", { class: "sub" }, "Ta clé CAMRA est chiffrée sur ce PC (Windows DPAPI) et n'est envoyée qu'à l'API CAMRA."),
      linkCard,
      h("h4", {}, "Clé API manuelle"),
      h("div", { class: "card" },
        row("Clé API", st.hasKey ? "Une clé est enregistrée. Colle une nouvelle clé pour la remplacer, ou laisse vide et enregistre pour la supprimer." : "Colle la clé reçue dans ton espace client camra.fr.", h("div", { class: "key-input" }, keyIn, save)),
        row("URL de l'API", "Ne change que si le support te le demande", base),
        row("Adresse du site", "Utilisée pour la connexion et les liens de l'espace client", (() => { const i = h("input", { type: "text", value: st.siteUrl }); i.onchange = () => saveSettings({ siteUrl: i.value.trim().replace(/\/+$/, "") }); return i; })())),
      h("h4", {}, "Solde"), info);
    if (st.hasKey) {
      info.append(h("div", { class: "card" }, h("div", { class: "row" }, h("div", { class: "lbl muted" }, "Chargement…"))));
      rpc("account.get").then(acc => {
        info.innerHTML = "";
        const kv = h("div", { class: "kv" });
        const flat = (o, p = "") => { for (const [k, v] of Object.entries(o || {})) { if (v && typeof v === "object" && !Array.isArray(v)) flat(v, p + k + "."); else kv.append(h("span", { class: "k" }, p + k), h("span", {}, typeof v === "number" ? v.toLocaleString("fr-FR") : String(v))); } };
        flat(acc);
        info.append(h("div", { class: "card" }, h("div", { class: "row" }, h("div", { class: "lbl" }, kv), h("button", { class: "btn", onclick: () => { refreshAccount(); renderSettings(); } }, "Actualiser"))));
      }).catch(e => { info.innerHTML = ""; info.append(h("div", { class: "card" }, h("div", { class: "row" }, h("div", { class: "lbl", style: "color:var(--err)" }, e.message)))); });
    } else info.append(h("div", { class: "card" }, h("div", { class: "row" }, h("div", { class: "lbl muted" }, "Ajoute une clé pour voir ton solde."))));
  }

  if (setPage === "models") {
    const tbl = h("table", { class: "models-table" }, h("tr", {}, h("th", {}, "Modèle"), h("th", {}, "Famille"), h("th", {}, "Identifiant"), h("th", { style: "text-align:right" }, "Consommation")));
    for (const fam of Models.FAMILY_ORDER) for (const m of models.filter(x => x.family === fam))
      tbl.append(h("tr", {}, h("td", {}, m.name), h("td", {}, h("span", { class: "fam" }, m.family)), h("td", { style: "font-family:var(--mono);font-size:12px;color:var(--muted)" }, m.id), h("td", { class: "r" }, m.rate != null ? "×" + m.rate : "—")));
    page.append(h("h2", {}, "Modèles"), h("p", { class: "sub" }, `${models.length} modèles ${S.modelsLoaded ? "disponibles avec ta clé" : "(liste hors ligne)"}. Le multiplicateur indique combien de tokens de ton solde sont consommés par token traité.`),
      h("div", { class: "card" }, tbl),
      h("div", { style: "margin-top:12px" }, h("button", { class: "btn", onclick: async () => { await loadModels(); renderSettings(); } }, "Actualiser la liste")));
  }

  if (setPage === "context") {
    const num = (v, fn, ph) => { const i = h("input", { type: "text", value: v ?? "", placeholder: ph || "" }); i.onchange = () => fn(i.value); return i; };
    page.append(h("h2", {}, "Contexte de conversation"), h("p", { class: "sub" }, "Gestion automatique des longues conversations"),
      h("div", { class: "card" },
        row("Compaction automatique", "Crée un checkpoint (résumé) quand la conversation approche de la limite de contexte. Tes messages d'origine restent visibles.", sw(st.autoCompact, v => saveSettings({ autoCompact: v }))),
        row("Limite de contexte", "Taille de contexte supposée du modèle, en tokens", num(st.contextLimit, v => saveSettings({ contextLimit: parseInt(v) || 200000 }))),
        row("Tokens conservés", "Budget des messages récents gardés à côté d'un checkpoint (15 000 par défaut)", num(st.retainedTokens, v => saveSettings({ retainedTokens: parseInt(v) || 15000 }))),
        row("Réserve de contexte", "Vide = 15 %. Nombre de tokens (16000) ou pourcentage (15%)", num(st.contextReserve, v => saveSettings({ contextReserve: v.trim() }), "Défaut")),
        row("Modèle de résumé", "Quel modèle écrit les checkpoints", sel(st.summaryModel || "", [["", "Modèle de la conversation"], ...modelOpts], v => saveSettings({ summaryModel: v })))));
  }

  if (setPage === "shortcuts") {
    const k = (keys, d) => h("div", { class: "row" }, h("div", { class: "lbl" }, h("b", {}, d)), h("span", {}, ...keys.map(x => h("kbd", {}, x))));
    page.append(h("h2", {}, "Raccourcis"), h("p", { class: "sub" }, "Clavier et commandes du champ de saisie"),
      h("div", { class: "card" },
        k(["Ctrl", "N"], "Nouvelle conversation"), k(["Ctrl", "W"], "Fermer l'onglet"), k(["Ctrl", "Tab"], "Onglet suivant"),
        k(["Ctrl", "K"], "Rechercher"), k(["Ctrl", "B"], "Historique"), k(["Ctrl", ","], "Réglages"), k(["Ctrl", "U"], "Joindre des fichiers"),
        k(["Entrée"], "Envoyer"), k(["Maj", "Entrée"], "Nouvelle ligne"), k(["Échap"], "Arrêter la réponse")),
      h("h4", {}, "Dans le champ de saisie"),
      h("div", { class: "card" }, ...COMMANDS.map(c => h("div", { class: "row" }, h("div", { class: "lbl" }, h("b", { style: "font-family:var(--mono)" }, c.n), h("span", {}, c.d)))),
        h("div", { class: "row" }, h("div", { class: "lbl" }, h("b", { style: "font-family:var(--mono)" }, "!commande"), h("span", {}, "Exécute une commande PowerShell dans le dossier du projet et l'ajoute au contexte")))));
  }

  if (setPage === "about") {
    page.append(h("h2", {}, "À propos"), h("p", { class: "sub" }, "CAMRA Client"),
      h("div", { class: "card" },
        row("Version", null, h("span", { class: "muted" }, S.version)),
        row("Données locales", "Conversations et réglages", h("button", { class: "btn", onclick: () => rpc("open.folder", {}) }, "Ouvrir le dossier")),
        row("Outils de développement", "Inspecter l'interface", h("button", { class: "btn", onclick: () => rpc("devtools") }, "Ouvrir")),
        row("Site", null, h("button", { class: "btn", onclick: () => site("/") }, "camra.fr ↗"))));
  }

  // search filter
  const q = $("#set-search").value.toLowerCase().trim();
  if (q) $$(".row", page).forEach(r => r.classList.toggle("hidden", !r.textContent.toLowerCase().includes(q)));
}

/* ------------------------------------------------------------------ global bindings */
function bindGlobal() {
  $("#btn-newtab").onclick = newTab;
  $("#btn-settings").onclick = () => S.view === "settings" ? closeSettings() : openSettings();
  $("#btn-account").onclick = () => openSettings("account");
  $("#btn-models").onclick = () => openSettings("models");
  $("#balance-pill").onclick = e => {
    const r = e.currentTarget.getBoundingClientRect();
    if (!S.settings.hasKey) return showWelcome();
    const b = findBalance(S.account);
    showMenu(r.left, r.bottom + 4, [
      { header: b ? `Solde : ${b.value.toLocaleString("fr-FR")} tokens` : "Solde indisponible" },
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
  window.addEventListener("keydown", e => {
    const k = e.key.toLowerCase();
    if (e.ctrlKey && k === "n") { e.preventDefault(); newTab(); }
    else if (e.ctrlKey && k === "k") { e.preventDefault(); openPalette(); }
    else if (e.ctrlKey && k === "b") { e.preventDefault(); toggleSidebar(); }
    else if (e.ctrlKey && k === ",") { e.preventDefault(); openSettings(); }
    else if (e.ctrlKey && k === "u") { e.preventDefault(); pickFiles(false); }
    else if (e.ctrlKey && k === "w") { e.preventDefault(); closeTab(S.active); }
    else if (e.ctrlKey && k === "tab") {
      e.preventDefault();
      const ids = S.tabs.length ? S.tabs : ["new"];
      const i = ids.indexOf(S.active);
      activate(ids[(i + (e.shiftKey ? -1 : 1) + ids.length) % ids.length]);
    }
    else if (k === "escape") { closeMenus(); if (S.view === "settings" && !$(".overlay")) closeSettings(); }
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
  accent() { return getComputedStyle(document.documentElement).getPropertyValue("--accent").trim() || "#8b5cf6"; },
  rgb(hex) { const n = parseInt(hex.replace("#", ""), 16); return [(n >> 16) & 255, (n >> 8) & 255, n & 255]; },
  grid(ctx, c) {
    const d = devicePixelRatio, W = c.width, H = c.height, cell = 56 * d, t = this.t / 60;
    const [r, g, b] = this.rgb(this.accent());
    ctx.clearRect(0, 0, W, H);
    // halo
    const gr = ctx.createRadialGradient(W / 2, H * 0.42, 0, W / 2, H * 0.42, Math.max(W, H) * 0.55);
    gr.addColorStop(0, `rgba(${r},${g},${b},0.13)`); gr.addColorStop(1, "rgba(0,0,0,0)");
    ctx.fillStyle = gr; ctx.fillRect(0, 0, W, H);
    // grid lines
    ctx.strokeStyle = "rgba(255,255,255,0.035)"; ctx.lineWidth = 1;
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
    beam.addColorStop(0, "rgba(0,0,0,0)"); beam.addColorStop(0.5, `rgba(${r},${g},${b},0.05)`); beam.addColorStop(1, "rgba(0,0,0,0)");
    ctx.fillStyle = beam; ctx.fillRect(0, sy - 80 * d, W, 160 * d);
    // vignette
    const vg = ctx.createRadialGradient(W / 2, H / 2, Math.min(W, H) * 0.3, W / 2, H / 2, Math.max(W, H) * 0.75);
    vg.addColorStop(0, "rgba(11,10,16,0)"); vg.addColorStop(1, "rgba(11,10,16,0.9)");
    ctx.fillStyle = vg; ctx.fillRect(0, 0, W, H);
  },
  particles(ctx, c) {
    const d = devicePixelRatio, W = c.width, H = c.height;
    const [r, g, b] = this.rgb(this.accent());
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

/* ------------------------------------------------------------------ browser mock (UI preview outside the app) */
const Mock = {
  sessions: {},
  settings: { baseUrl: "https://api.camra.fr/v1", defaultModel: "gpt-6.2-astra", defaultMode: "agent", effort: "default", customInstructions: "", autoAccept: false, spellCheck: true, collapseLong: true, layout: "top", accent: "#8b5cf6", background: "grid", timelineWidth: "comfortable", autoCompact: true, contextLimit: 200000, retainedTokens: 15000, contextReserve: "", summaryModel: "", notifyOnDone: true, lastCwd: "C:\\Users\\demo\\Projets\\site", recentModels: [], recentProjects: [], openTabs: [], activeTab: "", hasKey: true, keyMasked: "sk-cam…1234" },
  async call(m, p) {
    const now = Date.now();
    switch (m) {
      case "init": return { version: "preview", settings: this.settings, sessions: Object.values(this.sessions), home: "C:\\Users\\demo" };
      case "settings.get": return this.settings;
      case "settings.save": Object.assign(this.settings, p); return this.settings;
      case "account.get": return { object: "account", balance: 1250000, currency: "tokens" };
      case "link.start": setTimeout(() => dispatch({ event: "link.status", data: { linkId: "m", status: "approved", settings: Object.assign(this.settings, { hasKey: true, linkedName: "demo", linkedKeyName: "PC" }) } }), 1500); return { linkId: "m", userCode: "ABCD-1234", url: "https://camra.fr/app/link" };
      case "site.open": return true;
      case "models.list": return { data: Models.FALLBACK.map(id => ({ id })) };
      case "session.create": { const s = { id: "s" + now, title: "New conversation", model: p.model, mode: p.mode, cwd: p.cwd, effort: "default", messages: [], summary: "", summaryUpTo: 0, updatedAt: now, createdAt: now }; this.sessions[s.id] = s; return s; }
      case "session.get": return this.sessions[p.id];
      case "session.update": Object.assign(this.sessions[p.id], p); return this.sessions[p.id];
      case "session.list": return Object.values(this.sessions);
      case "chat.send": {
        const s = this.sessions[p.id];
        const um = { role: "user", content: p.text };
        s.messages.push(um); s.title = p.text.slice(0, 40);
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
      default: return null;
    }
  },
};

init().catch(e => { console.error(e); toast("Erreur au démarrage : " + e.message, "err"); });
