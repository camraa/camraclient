"use strict";
/* CAMRA Client — v0.9 : menu Extensions (MCP, Plugins, Skills), fichier mcp.json, connexion en un clic.
   Un clic sur « Connecter … » ouvre une nouvelle conversation Agent avec la demande de configuration déjà
   collée : l'agent lit la doc du serveur, vérifie les prérequis et écrit l'entrée dans mcp.json.
   Le fichier est relu automatiquement ; l'interrupteur MCP de l'app décide si le serveur tourne. */

S.mcpInfo = null; // { path, dir, error, bun, chrome }
async function refreshMcpInfo() { try { S.mcpInfo = await rpc("mcp.config"); } catch { } return S.mcpInfo; }

/* ------------------------------------------------------------------ catalogue (onglet Plugins) */
// Servers offered in one click (Plugins tab). Empty since 16/12/2026: the cheat-forum entry contradicted the usage rules
// (CGU art. 9); REA is offered by app8.js. Entry: { id, name, desc, repo, needs: [], match: server => bool, prompt: path => text }.
// With a url: a remote server, added and signed in to in one click. client = the service wants its own client id.
const remoteItem = (id, name, desc, url, repo, more = {}) => ({ id, name, desc, url, repo, needs: [], match: s => s.url === url, ...more });
const GOOGLE_HELP = "https://developers.google.com/workspace/guides/configure-mcp-servers";
const GOOGLE = "https://www.googleapis.com/auth/";
const SLACK_HELP = "https://docs.slack.dev/ai/slack-mcp-server/";
const SLACK_SCOPE = "search:read.public search:read.private search:read.im search:read.mpim search:read.users channels:history groups:history im:history mpim:history users:read chat:write";
// v1self: Google's address for apps without "form elicitation", like this one. Entries added before (v1) are still recognized
const googleMatch = url => s => s.url === url || s.url === url.replace("/v1self", "/v1");
const MCP_CATALOG = [
  remoteItem("notion", "Notion", "Chercher, lire et écrire dans tes pages et bases Notion.", "https://mcp.notion.com/mcp", "https://developers.notion.com/docs/mcp"),
  remoteItem("linear", "Linear", "Lire et créer des tickets, projets et commentaires.", "https://mcp.linear.app/mcp", "https://linear.app/docs/mcp"),
  remoteItem("atlassian", "Atlassian", "Jira et Confluence : tickets et pages.", "https://mcp.atlassian.com/v1/mcp/authv2", "https://support.atlassian.com/atlassian-rovo-mcp-server/"),
  remoteItem("canva", "Canva", "Chercher, créer et exporter des designs.", "https://mcp.canva.com/mcp", "https://www.canva.dev/docs/connect/canva-mcp-server-setup/"),
  remoteItem("gmail", "Gmail", "Lire tes e-mails et préparer des brouillons.", "https://gmailmcp.googleapis.com/mcp/v1self", GOOGLE_HELP, { client: true, match: googleMatch("https://gmailmcp.googleapis.com/mcp/v1self"), scope: GOOGLE + "gmail.readonly " + GOOGLE + "gmail.compose" }),
  remoteItem("google-drive", "Google Drive", "Chercher et lire tes fichiers Drive, en créer de nouveaux.", "https://drivemcp.googleapis.com/mcp/v1self", GOOGLE_HELP, { client: true, match: googleMatch("https://drivemcp.googleapis.com/mcp/v1self"), scope: GOOGLE + "drive.readonly " + GOOGLE + "drive.file" }),
  remoteItem("slack", "Slack", "Chercher et lire tes messages, en envoyer avec ton accord.", "https://mcp.slack.com/mcp", SLACK_HELP, { client: true, scope: SLACK_SCOPE }),
];
const genericMcpPrompt = path => [
  "Aide-moi à connecter ce serveur MCP à CAMRA : [lien du dépôt ou nom du paquet].",
  "Lis d'abord sa documentation d'installation actuelle. Vérifie les prérequis (runtime, navigateur, clés) et explique ce qui manque.",
  `Ajoute une entrée stdio locale sous "mcpServers" dans le fichier de configuration MCP de CAMRA (${path}), avec la commande et les arguments documentés (chemin absolu de l'exécutable si besoin).`,
  "Garde tous les serveurs existants et leurs réglages ; si une entrée pour ce serveur existe déjà, inspecte-la au lieu d'en ajouter une deuxième.",
  "Ne mets aucun mot de passe, jeton ou cookie dans cette conversation ni dans le fichier : s'il en faut, dis-moi où les saisir moi-même.",
  "N'ajoute pas de champ enabled : l'activation se fait avec l'interrupteur de CAMRA (Extensions > MCP).",
].map(s => I18N.t(s)).join(" ");

/* Nouvelle conversation Agent, dossier = dossier de config MCP, demande collée dans le champ de saisie. */
async function startMcpSetup(prompt, selectText) {
  closeMenus();
  const info = S.mcpInfo || await refreshMcpInfo();
  if (!info) return toast("Fichier de configuration MCP introuvable.", "err");
  await activate("new");
  S.draft.mode = "agent";
  S.draft.cwd = info.dir;
  renderHome();
  updateComposer();
  const ta = $("#input");
  if (!ta) return;
  ta.value = prompt(info.path);
  ta.dispatchEvent(new Event("input"));
  ta.focus();
  if (selectText) { const i = ta.value.indexOf(selectText); if (i >= 0) ta.setSelectionRange(i, i + selectText.length); }
  else ta.setSelectionRange(ta.value.length, ta.value.length);
  ta.scrollTop = 0;
}
async function connectCatalog(item) {
  if (!item.url) return startMcpSetup(item.prompt);
  closeMenus();
  const servers = S.settings.mcpServers || [];
  let name = item.id;
  for (let i = 2; servers.some(s => s.name === name); i++) name = item.id + "-" + i;
  const client = item.client ? await clientFields(item) : null;
  if (item.client && !client) return;
  await saveSettings({ mcpServers: [...servers, { name, command: "", args: [], env: {}, url: item.url, headers: {}, scope: item.scope || "", enabled: true }] });
  try { if (client) await rpc("mcp.client", { name, ...client }); } catch (e) { return toast(I18N.t(e.message), "err"); }
  openExtensions("mcp");
  await mcpLogin(name);
}
/* services that don't let an app register itself (Google): the user creates the client id there and pastes it here */
function clientFields(item) {
  return new Promise(res => {
    const id = h("input", { type: "text" }), secret = h("input", { type: "password" });
    let done = false;
    const finish = v => { if (done) return; done = true; close(); res(v); };
    const google = item && item.repo === GOOGLE_HELP, slack = item && item.repo === SLACK_HELP;
    const page = (url, label) => h("button", { class: "btn sm", onclick: () => rpc("open.external", { url }).catch(e => toast(e.message, "err")) }, label);
    const dlg = h("div", { class: "dialog", style: "width:min(620px,92vw)" }, h("h3", {}, "Identifiant client"),
      google ? h("ol", { class: "sub", style: "padding-left:18px;line-height:1.6" },
        h("li", {}, "Ouvre le guide de Google et crée un projet Google Cloud (gratuit)."),
        h("li", {}, "Active les API indiquées pour ce service, puis configure l'écran de consentement et publie l'application. Sinon, ajoute ton adresse aux utilisateurs de test : Google te déconnectera tous les 7 jours."),
        h("li", {}, "Crée un identifiant OAuth de type « Application de bureau », coche l'usage par un agent IA (« Use this client for an AI-powered agent ») et colle-le ici. Google prévient que l'application n'est pas validée : c'est la tienne."))
        : slack ? h("ol", { class: "sub", style: "padding-left:18px;line-height:1.6" },
          h("li", {}, "Crée une application « From scratch » dans ton espace Slack, si tu en as le droit."),
          h("li", {}, "Dans « Agents », active « Slack Model Context Protocol (MCP) Server »."),
          h("li", {}, "Dans « OAuth & Permissions », ajoute http://127.0.0.1 à « Redirect URLs », puis ces autorisations à « User Token Scopes » :", h("div", { style: "font-family:var(--mono);font-size:12px;user-select:text" }, SLACK_SCOPE)),
          h("li", {}, "Copie ici le « Client ID » et le « Client Secret » de la page « Basic Information »."))
        : h("p", {}, "À remplir seulement si le service demande de créer une application chez lui (type « bureau » ou « native »). Laisse vide pour l'enregistrement automatique."),
      google ? h("div", { class: "x-bar" }, page(GOOGLE_HELP, "Ouvrir le guide Google")) : null,
      slack ? h("div", { class: "x-bar" }, page("https://api.slack.com/apps", "Ouvrir mes applications Slack")) : null,
      h("div", { class: "field" }, h("label", {}, "ID client"), id),
      h("div", { class: "field" }, h("label", {}, "Code secret (s'il y en a un)"), secret),
      h("p", { class: "muted", style: "font-size:12px" }, "Gardé chiffré sur ce PC, jamais dans mcp.json."),
      h("div", { class: "btns" }, h("button", { class: "btn", onclick: () => finish(null) }, "Annuler"),
        h("button", { class: "btn primary", onclick: () => { if ((google || slack) && !id.value.trim()) return toast("Colle l'ID client.", "err"); finish({ clientId: id.value.trim(), clientSecret: secret.value.trim() }); } }, "Continuer")));
    const close = modal(dlg, () => finish(null));
    setTimeout(() => id.focus(), 10);
  });
}
async function mcpClientDialog(name) {
  const cfg = (S.settings.mcpServers || []).find(s => s.name === name);
  const v = await clientFields(MCP_CATALOG.find(i => cfg && i.match(cfg)));
  if (!v) return;
  try { await rpc("mcp.client", { name, ...v }); mcpLogin(name); } catch (e) { toast(I18N.t(e.message), "err"); }
}
const addServerWithAgent = () => startMcpSetup(genericMcpPrompt, I18N.t("[lien du dépôt ou nom du paquet]"));
async function openMcpFile(folder) {
  closeMenus();
  try { await rpc("mcp.config.open", { folder: !!folder }); } catch (e) { toast(e.message, "err"); }
}
async function reloadMcpFile() {
  try {
    const r = await rpc("mcp.config.reload");
    S.mcpInfo = r.info; S.settings = r.settings;
    await refreshMcp();
    toast(r.info.error ? r.info.error : "mcp.json relu.", r.info.error ? "err" : undefined);
    renderExtOrSettings();
  } catch (e) { toast(e.message, "err"); }
}
async function toggleMcp(name, on) {
  const servers = (S.settings.mcpServers || []).map(s => s.name === name ? { ...s, enabled: on } : s);
  await saveSettings({ mcpServers: servers });
  rpc("mcp.restart", { name }).then(st => { S.mcp = st || S.mcp; }).catch(e => toast(e.message, "err"));
}

/* Le fichier a changé (agent, éditeur…) : nouvelle liste de serveurs. */
on("mcp.config", st => {
  if (st) S.settings = st;
  refreshMcpInfo();
  refreshMcp().then(() => { renderExtOrSettings(); refreshExtMenu(); });
});
on("mcp.status", () => refreshExtMenu());

/* ------------------------------------------------------------------ menu Extensions (bouton de la barre du haut) */
const ICONS = {
  mcp: '<svg viewBox="0 0 24 24"><path d="M5 12.5 12.5 5a2.5 2.5 0 0 1 3.5 3.5L9.5 15M12 15.5l5-5a2.5 2.5 0 0 1 3.5 3.5l-6.5 6.5M8 9l6.5-6.5" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"/></svg>',
  plugins: '<svg viewBox="0 0 24 24"><path d="m12 3 8 4.5v9L12 21l-8-4.5v-9zM4 7.5l8 4.5 8-4.5M12 12v9" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linejoin="round"/></svg>',
  skills: '<svg viewBox="0 0 24 24"><path d="M6 4h9l3 3v13H6zM9 10h6M9 13.5h6M9 17h4" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linejoin="round" stroke-linecap="round"/></svg>',
  plus: '<svg viewBox="0 0 24 24"><path d="M12 5v14M5 12h14" stroke="currentColor" stroke-width="1.7" stroke-linecap="round"/></svg>',
  gear: '<svg viewBox="0 0 24 24"><circle cx="12" cy="12" r="3" fill="none" stroke="currentColor" stroke-width="1.6"/><path d="M12 3.5v2.2M12 18.3v2.2M3.5 12h2.2M18.3 12h2.2M6 6l1.6 1.6M16.4 16.4 18 18M6 18l1.6-1.6M16.4 7.6 18 6" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"/></svg>',
  spark: '<svg viewBox="0 0 24 24"><path d="M12 3v4M12 17v4M3 12h4M17 12h4M6.5 6.5l2.5 2.5M15 15l2.5 2.5M6.5 17.5 9 15M15 9l2.5-2.5" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"/></svg>',
  list: '<svg viewBox="0 0 24 24"><path d="M8 7h11M8 12h11M8 17h11M4.5 7h.01M4.5 12h.01M4.5 17h.01" stroke="currentColor" stroke-width="1.8" stroke-linecap="round"/></svg>',
};
const ico = k => h("span", { class: "x-ic", html: ICONS[k] });

let extMenu = null; // { root, sub, which }
function extStatus(name) { return (S.mcp || []).find(x => x.name === name) || { status: "stopped", tools: [] }; }

function mcpSubItems() {
  const servers = S.settings.mcpServers || [];
  const box = [];
  for (const cfg of servers) {
    const st = extStatus(cfg.name);
    const cls = !cfg.enabled ? "off" : st.status;
    const tip = !cfg.enabled ? "Désactivé" : { ready: `Prêt · ${st.tools.length} outil(s)`, starting: "Démarrage…", error: st.error || "Erreur", auth: "Connexion nécessaire", stopped: "Démarre au prochain message en mode Agent" }[st.status] || st.status;
    if (cfg.enabled && st.status === "auth") {
      box.push(h("div", { class: "mi x-row", title: tip }, h("span", { class: "x-dot auth" }), h("span", { class: "x-name" }, cfg.name),
        h("button", { class: "btn sm", onclick: () => { closeMenus(); openExtensions("mcp"); mcpLogin(cfg.name); } }, "Se connecter"), sw(true, v => toggleMcp(cfg.name, v))));
      continue;
    }
    box.push(h("div", { class: "mi x-row", title: tip },
      h("span", { class: "x-dot " + cls }), h("span", { class: "x-name" }, cfg.name),
      sw(cfg.enabled, v => toggleMcp(cfg.name, v))));
  }
  if (servers.length) box.push(h("div", { class: "sep" }));
  box.push(h("button", { class: "mi", onclick: () => { closeMenus(); openExtensions("plugins"); } }, ico("plus"), "Connecter un service (Notion, Gmail…)"));
  box.push(h("button", { class: "mi", onclick: addServerWithAgent }, ico("plus"), "Ajouter un serveur avec CAMRA"));
  box.push(h("button", { class: "mi", onclick: () => openMcpFile(false) }, ico("gear"), "Fichier de configuration"));
  box.push(h("button", { class: "mi", onclick: () => { closeMenus(); openExtensions("mcp"); } }, ico("list"), "Gérer les serveurs MCP"));
  return box;
}
function pluginSubItems() {
  const servers = S.settings.mcpServers || [];
  const box = [h("div", { class: "mh" }, "Catalogue")];
  for (const item of MCP_CATALOG) {
    const have = servers.find(item.match);
    box.push(h("button", { class: "mi x-plugin", title: item.desc, onclick: () => { if (have) { closeMenus(); openExtensions("mcp"); } else connectCatalog(item); } },
      ico("spark"), h("span", { class: "x-name" }, item.name), h("span", { class: "k" }, have ? (have.enabled ? "activé" : "installé") : "Connecter")));
  }
  box.push(h("div", { class: "sep" }), h("button", { class: "mi", onclick: () => { closeMenus(); openExtensions("plugins"); } }, ico("list"), "Voir le catalogue"));
  return box;
}
function skillSubItems() {
  const box = [];
  for (const sk of allSkills()) box.push(h("button", { class: "mi", title: sk.description || "", onclick: () => { closeMenus(); insertSkill(sk.name); } }, h("span", { class: "x-name", style: "font-family:var(--mono)" }, "$" + sk.name)));
  box.push(h("div", { class: "sep" }), h("button", { class: "mi", onclick: async () => {
    closeMenus();
    const v = await skillDialog(null);
    if (!v) return;
    const user = S.settings.skills || [];
    if (user.some(s => s.name.toLowerCase() === v.name.toLowerCase())) return toast("Un skill porte déjà ce nom.", "err");
    await saveSettings({ skills: [...user, v] });
    toast(I18N.f("Skill ${X} ajouté.", v.name));
  } }, ico("plus"), "Nouveau skill"), h("button", { class: "mi", onclick: () => { closeMenus(); openExtensions("skills"); } }, ico("list"), "Gérer les skills"));
  return box;
}
function insertSkill(name) {
  if (S.view === "extensions" || S.view === "settings") closeSettings();
  setTimeout(() => { const ta = $("#input"); if (ta) { ta.value = (ta.value ? ta.value.replace(/\s*$/, " ") : "") + "$" + name + " "; ta.focus(); ta.dispatchEvent(new Event("input")); } }, 30);
}

function openExtMenu(anchor) {
  closeMenus();
  refreshMcpInfo();
  const r = anchor.getBoundingClientRect();
  const root = h("div", { class: "menu x-menu" });
  const enabled = (S.settings.mcpServers || []).filter(s => s.enabled).length;
  const rows = [["mcp", "MCP", enabled || ""], ["plugins", "Plugins", ""], ["skills", "Skills", allSkills().length]];
  root.append(h("div", { class: "mh" }, "Extensions"));
  for (const [k, label, n] of rows) {
    const b = h("button", { class: "mi", "data-k": k }, ico(k), label, h("span", { class: "k" }, String(n)), h("span", { class: "chev" }, "›"));
    b.addEventListener("mouseenter", () => openExtSub(k));
    b.addEventListener("click", () => openExtSub(k));
    root.append(b);
  }
  root.append(h("div", { class: "sep" }), h("button", { class: "mi", onclick: () => { closeMenus(); openExtensions(); } }, ico("list"), "Gérer les extensions", h("span", { class: "k" }, "Ctrl+Maj+K")));
  $("#menus").append(root);
  const w = root.getBoundingClientRect().width;
  root.style.left = Math.max(8, Math.min(r.right - w, innerWidth - w - 8)) + "px";
  root.style.top = (r.bottom + 6) + "px";
  extMenu = { root, sub: null, which: null };
}
function openExtSub(k, keep) {
  if (!extMenu || !extMenu.root.isConnected) return;
  if (extMenu.which === k && extMenu.sub && extMenu.sub.isConnected && !keep) return;
  extMenu.sub?.remove();
  $$(".menu.x-menu .mi[data-k]").forEach(b => b.classList.toggle("sel", b.dataset.k === k));
  const sub = h("div", { class: "menu sub x-sub" });
  sub.append(...(k === "mcp" ? mcpSubItems() : k === "plugins" ? pluginSubItems() : skillSubItems()));
  $("#menus").append(sub);
  const row = extMenu.root.querySelector(`.mi[data-k="${k}"]`).getBoundingClientRect();
  const sr = sub.getBoundingClientRect(), rr = extMenu.root.getBoundingClientRect();
  let left = rr.left - sr.width - 4;
  if (left < 8) left = Math.min(rr.right + 4, innerWidth - sr.width - 8);
  sub.style.left = left + "px";
  sub.style.top = Math.max(8, Math.min(row.top - 6, innerHeight - sr.height - 8)) + "px";
  extMenu.sub = sub; extMenu.which = k;
}
function refreshExtMenu() { if (extMenu && extMenu.root.isConnected && extMenu.which) openExtSub(extMenu.which, true); }

/* ------------------------------------------------------------------ page Extensions : onglet Plugins + outils MCP */
const _renderExtensions = renderExtensions;
renderExtensions = function () {
  _renderExtensions();
  const inner = $("#ext-body .ext-inner");
  if (!inner) return;
  const info = S.mcpInfo;
  if (extTab === "mcp") {
    const bar = h("div", { class: "x-bar" },
      h("button", { class: "btn sm", onclick: addServerWithAgent }, "Ajouter avec CAMRA"),
      h("button", { class: "btn sm", onclick: () => openMcpFile(false) }, "Ouvrir mcp.json"),
      h("button", { class: "btn sm", onclick: () => openMcpFile(true) }, "Ouvrir le dossier"),
      h("button", { class: "btn sm", onclick: reloadMcpFile }, "Relire le fichier"));
    const note = h("p", { class: "sub x-path" }, "Fichier de configuration : ", h("code", {}, info ? info.path : "…"),
      ". Même format que les autres clients MCP (", h("code", {}, "mcpServers"), "). Les serveurs ajoutés au fichier arrivent désactivés : l'interrupteur décide.");
    const sub = inner.querySelector(".sub");
    sub ? sub.after(note, bar) : inner.prepend(note, bar);
    if (info && info.error) bar.after(h("p", { style: "color:var(--err)" }, info.error));
  }
  if (extTab === "plugins") {
    const servers = S.settings.mcpServers || [];
    inner.append(h("h2", {}, "Services à connecter"), h("p", { class: "sub" }, "Des serveurs MCP prêts à connecter. « Connecter » l'ajoute et ouvre ton navigateur pour te connecter à ton compte. Chaque action de l'agent dans ces services demande ton autorisation."));
    for (const item of MCP_CATALOG) {
      const have = servers.find(item.match);
      const pre = info ? item.needs.map(n => {
        const ok = n === "Bun" ? info.bun : n === "Google Chrome" ? info.chrome : true;
        return h("span", { class: "badge " + (ok ? "x-ok" : "x-miss"), title: ok && typeof ok === "string" ? ok : "" }, (ok ? "✓ " : "✕ ") + n);
      }) : [];
      inner.append(h("div", { class: "skill-card" },
        h("div", { class: "top" }, ico("spark"), h("b", {}, item.name), h("span", { class: "badge" }, "MCP"), have ? h("span", { class: "badge x-ok" }, have.enabled ? "activé" : "installé") : null),
        h("p", {}, item.desc),
        pre.length ? h("p", { class: "x-pre" }, "Prérequis : ", ...pre) : null,
        h("div", { class: "acts" },
          have ? h("button", { class: "btn sm", onclick: () => openExtensions("mcp") }, "Voir dans MCP") : h("button", { class: "btn sm primary", onclick: () => connectCatalog(item) }, "Connecter"),
          h("button", { class: "btn sm", onclick: () => rpc("open.external", { url: item.repo }).catch(e => toast(e.message, "err")) }, item.url ? "Documentation" : "Dépôt"))));
    }
  }
};
// la liste des serveurs vient aussi du fichier : on relit les réglages quand la page MCP s'ouvre
const _openExtensions = openExtensions;
openExtensions = function (tab) {
  _openExtensions(tab);
  if (extTab === "mcp" || extTab === "plugins") refreshMcpInfo().then(() => { if (S.view === "extensions") renderExtensions(); });
};

/* ------------------------------------------------------------------ branchement */
const _init7 = init;
init = async function () {
  await _init7();
  bindExt();
};
function bindExt() {
  const btn = $("#btn-skills");
  if (btn) {
    btn.title = "Extensions (MCP, plugins, skills)";
    btn.onclick = e => { e.stopPropagation(); if ($(".menu.x-menu")) closeMenus(); else openExtMenu(btn); };
  }
  $$("#ext-tabs button[data-tab]").forEach(b => b.onclick = () => openExtensions(b.dataset.tab));
  refreshMcpInfo();
}
