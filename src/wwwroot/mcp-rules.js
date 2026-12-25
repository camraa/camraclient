"use strict";
/* CAMRA Client — outils MCP autorisés pour de bon dans un projet (McpRules.cs), sous chaque serveur. Textes traduits : i18n-goal.js. */
let ruleCwd = null, mcpRules = null, rulesAsked = false;   // the project shown, and its rules

/* a copy made for an agent has the rules of its project */
const projectCwd = () => (S.cur && (S.sessions.get(S.cur.id) || S.cur).worktreeRoot) || curCwd();
async function loadMcpRules() {
  if (ruleCwd == null) ruleCwd = projectCwd() || projList()[0]?.path || "";
  try { mcpRules = await rpc("mcp.rules", { cwd: ruleCwd }); } catch { mcpRules = null; }
}
async function mcpAllow(server, tools, on, cwd = ruleCwd) {
  try { mcpRules = await rpc("mcp.allow", { cwd, server, tools, on, for: ruleCwd }) || mcpRules; } catch (e) { toast(e.message, "err"); }
  renderExtOrSettings();
}

function mcpRuleBlock(cfg) {
  const rule = mcpRules?.servers?.[cfg.name], tools = S.mcp.find(x => x.name === cfg.name)?.tools || [];
  if (!ruleCwd || !rule || !(tools.length || rule.allowed.length)) return null;
  if (rule.foreign) return h("div", { class: "mcp-rules" }, h("p", { class: "muted" }, "Ce serveur vient d'un plugin écrit par une autre personne : chaque appel demande ton accord."));
  const known = [...new Set([...tools, ...rule.allowed])], on = known.filter(t => rule.allowed.includes(t)).length;
  const all = async () => {
    if (await confirmDialog("Autoriser tous ces outils ?", I18N.f("Les {X} outils actuels de {X} ne demanderont plus ton accord dans {X}. Un outil ajouté plus tard demandera encore.", tools.length, cfg.name, ruleCwd), "Tout autoriser")) mcpAllow(cfg.name, null, true);
  };
  return h("div", { class: "mcp-rules" },
    h("div", { class: "head" }, h("b", {}, I18N.f("Sans demander dans ce projet : {X} sur {X}", on, known.length)),
      tools.some(t => !rule.allowed.includes(t)) ? h("button", { class: "btn sm", onclick: all }, "Tout autoriser") : null,
      on ? h("button", { class: "btn sm danger", onclick: () => mcpAllow(cfg.name, null, false) }, "Tout retirer") : null),
    h("details", { open: mcpOpen.has(cfg.name), ontoggle: e => e.target.open ? mcpOpen.add(cfg.name) : mcpOpen.delete(cfg.name) }, h("summary", { class: "muted", style: "cursor:pointer" }, "Choisir outil par outil"),
      ...known.map(t => h("div", { class: "rule" }, h("code", {}, t), sw(rule.allowed.includes(t), v => mcpAllow(cfg.name, [t], v))))));
}
const mcpOpen = new Set();

const _mcpCardsRules = mcpCards;
mcpCards = function (container) {
  if (!mcpRules && !rulesAsked) { rulesAsked = true; loadMcpRules().then(renderExtOrSettings); }   // opened from the settings
  const box = h("div", {});
  _mcpCardsRules(box);
  const servers = S.settings.mcpServers || [], projects = projList().map(p => p.path);
  if (ruleCwd && !projects.includes(ruleCwd)) projects.unshift(ruleCwd);
  if (servers.length) {
    for (const card of box.querySelectorAll(".skill-card")) {
      const cfg = card.querySelector(".mcp-status") && servers.find(s => s.name === card.querySelector(".top b")?.textContent), b = cfg && mcpRuleBlock(cfg);
      if (b) card.append(b);
    }
    if (projects.length) container.append(h("div", { class: "mcp-project" }, h("span", {}, "Autorisations permanentes pour le projet"), sel(ruleCwd, projects.map(p => [p, p]), async v => { ruleCwd = v; await loadMcpRules(); renderExtOrSettings(); })));
  }
  container.append(...box.childNodes);
  const others = mcpRules?.others || [];
  if (others.length) container.append(h("h4", { style: "margin:24px 0 8px" }, "Autorisations dans d'autres projets"), h("div", { class: "card", style: "padding:0 14px" }, ...others.map(o => h("div", { class: "tool-row" }, h("span", { class: "ic" }, "⚡"),
    h("div", { style: "flex:1;min-width:0;overflow-wrap:anywhere" }, h("b", { class: "raw" }, o.server), h("span", {}, I18N.f("{X} outil(s) dans {X}", o.tools, o.cwd))), h("button", { class: "btn sm danger", onclick: () => mcpAllow(o.server, null, false, o.cwd) }, "Retirer")))));
};
const _openExtensionsRules = openExtensions;
openExtensions = function (tab) {
  _openExtensionsRules(tab);
  if (extTab !== "mcp") return;
  ruleCwd = null;
  loadMcpRules().then(() => { if (S.view === "extensions" && extTab === "mcp") renderExtensions(); });
};

/* browser preview (outside the app) */
const _mockCallRules = Mock.call;
Mock.call = async function (m, p) {
  if (m !== "mcp.rules" && m !== "mcp.allow") return _mockCallRules.call(this, m, p);
  this.rules = this.rules || [];
  const tools = this.mcpTools || {};
  if (m === "mcp.allow") {
    this.rules = this.rules.filter(r => !(r.cwd === p.cwd && r.server === p.server && (!p.tools || p.tools.includes(r.tool))));
    if (p.on) this.rules.push(...(p.tools || tools[p.server] || []).map(tool => ({ cwd: p.cwd, server: p.server, tool })));
  }
  const cwd = p.for || p.cwd, other = this.rules.filter(r => r.cwd !== cwd);
  return { servers: Object.fromEntries((this.settings.mcpServers || []).map(c => [c.name, { foreign: false, allowed: this.rules.filter(r => r.cwd === cwd && r.server === c.name).map(r => r.tool) }])),
    others: [...new Set(other.map(r => r.cwd + "|" + r.server))].map(k => ({ cwd: k.split("|")[0], server: k.split("|")[1], tools: other.filter(r => r.cwd + "|" + r.server === k).length })) };
};
