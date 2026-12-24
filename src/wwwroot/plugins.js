"use strict";
/* CAMRA Client — plugins : skills, agents, serveurs MCP et hooks installés ensemble (Plugins.cs, docs/PLUGINS.md).
   Rien ne s'installe sans l'écran « pluginDialog », qui montre chaque commande et chaque adresse. Textes traduits : i18n-plugins.js. */

S.pluginCatalog = [];
async function refreshPlugins() { try { S.pluginCatalog = await rpc("plugins.catalog") || []; } catch { } }

const pluginTitle = p => { const c = S.pluginCatalog.find(x => x.from === p.from); return c ? I18N.t(c.title) : p.name; };

async function addPlugin(from) {
  if (addPlugin.busy) return;
  addPlugin.busy = true;
  if (from.startsWith("http")) toast("Lecture du plugin…");
  try {
    let p = await rpc("plugins.read", { from });
    if (p.choices) {
      const folder = await pluginChoice(p.choices);
      if (folder == null) { await rpc("plugins.cancel", { token: p.token }); return; }
      p = await rpc("plugins.choose", { token: p.token, folder });
    }
    const v = await pluginDialog(p);
    if (!v) { await rpc("plugins.cancel", { token: p.token }); return; }
    S.settings = await rpc("plugins.install", { token: p.token, ...v }) || S.settings;
    toast(I18N.f("Plugin {X} installé.", pluginTitle(p)), "ok");
    await Promise.all([refreshPlugins(), refreshMcp()]);
    renderExtOrSettings();
  } catch (e) { toast(e.message, "err"); }
  finally { addPlugin.busy = false; }
}

function pluginChoice(list) {
  return new Promise(res => {
    let done = false;
    const finish = v => { if (done) return; done = true; close(); res(v); };
    const close = modal(h("div", { class: "dialog plug" }, h("h3", {}, "Quel plugin ?"), h("p", {}, "Ce dépôt en contient plusieurs."),
      h("div", { class: "plug-body" }, ...list.map(x => h("button", { class: "mi raw", style: "width:100%", onclick: () => finish(x) }, x))),
      h("div", { class: "btns" }, h("button", { class: "btn", onclick: () => finish(null) }, "Annuler"))), () => finish(null));
  });
}

/* ce que le plugin fera, avant de l'accepter. Résultat : { hooks: [positions], servers: [noms], values } ou null */
function pluginDialog(p) {
  return new Promise(res => {
    const box = () => { const c = h("input", { type: "checkbox" }); c.checked = true; return c; };
    const hooks = p.hooks.map(k => ({ k, c: box() })), servers = p.servers.map(k => ({ k, c: box(), needs: k.needs.map(n => [n, h("input", { type: "password", autocomplete: "off" })]) }));
    let done = false;
    const finish = v => { if (done) return; done = true; close(); res(v); };
    const pairs = o => Object.entries(o).map(([k, v]) => `${k}=${v}`).join("\n");
    const text = (title, x, body) => h("details", { class: "plug-item" }, h("summary", {}, h("b", { class: "raw" }, title), " ", h("span", { class: "muted raw" }, x.description)), h("pre", { class: "hook-cmd" }, body));
    const ok = () => {
      const on = servers.filter(s => s.c.checked), values = {};
      for (const s of on) for (const [n, i] of s.needs) { if (!i.value.trim()) { i.focus(); return toast(I18N.f("Il manque une valeur : {X}", n), "err"); } values[n] = i.value.trim(); }
      finish({ hooks: hooks.flatMap((x, i) => x.c.checked ? [i] : []), servers: on.map(s => s.k.name), values });
    };
    const runs = hooks.length + servers.length;
    const close = modal(h("div", { class: "dialog plug" },
      h("h3", {}, I18N.f(p.update != null ? "Mettre à jour « {X} »" : "Installer « {X} »", pluginTitle(p))),
      h("div", { class: "plug-body" },
        p.description ? h("p", {}, p.description) : null,
        h("p", { class: "muted raw", style: "font-size:12px;overflow-wrap:anywhere" }, [p.version && "v" + p.version, p.author, p.ours ? "" : p.from].filter(Boolean).join(" · ")),
        p.ours ? null : h("p", { class: "plug-warn" }, "Camra n'a pas vérifié ce plugin. N'accepte que les commandes que tu comprends, d'un auteur en qui tu as confiance."),
        hooks.length ? h("h4", {}, "Se lancera tout seul sur ton PC, sans te redemander") : null,
        ...hooks.map(({ k, c }) => h("div", { class: "plug-item" }, h("label", { class: "chk" }, c, h("b", { class: "raw" }, k.name), ...hookBadges(k)), h("pre", { class: "hook-cmd" }, k.command))),
        servers.length ? h("h4", {}, "Serveurs MCP ajoutés") : null,
        ...servers.map(({ k, c, needs }) => h("div", { class: "plug-item" },
          h("label", { class: "chk" }, c, h("b", { class: "raw" }, k.name), h("span", { class: "badge" }, k.url ? "en ligne" : "programme sur ton PC")),
          h("pre", { class: "hook-cmd" }, [k.url || [k.command, ...k.args].map(a => /\s/.test(a) ? JSON.stringify(a) : a).join(" "), pairs(k.env), pairs(k.headers)].filter(Boolean).join("\n")),
          ...needs.map(([n, i]) => h("div", { class: "field" }, h("label", { class: "raw" }, n), i)),
          needs.length ? h("p", { class: "muted", style: "font-size:12px" }, "Gardé sur ce PC, dans mcp.json.") : null)),
        p.skills.length ? h("h4", {}, "Skills") : null, ...p.skills.map(x => text("$" + x.name, x, x.content)),
        p.agents.length ? h("h4", {}, "Agents (ils peuvent seulement lire)") : null, ...p.agents.map(x => text(x.name, x, x.prompt)),
        p.ignoredHooks ? h("p", { class: "muted" }, "Ce plugin a aussi des hooks écrits pour un autre logiciel : ils ne sont pas repris.") : null,
        p.ours || !(p.skills.length + p.agents.length + servers.length) ? null : h("p", { class: "muted" }, "Quand l'agent utilise ce plugin, chaque action demande ton accord, même si tu acceptes tout d'habitude.")),
      h("div", { class: "btns" },
        p.page ? h("button", { class: "btn", style: "margin-right:auto", onclick: () => rpc("open.external", { url: p.page }).catch(e => toast(e.message, "err")) }, "Lire les fichiers ↗")
          : p.ours ? null : h("button", { class: "btn", style: "margin-right:auto", onclick: () => rpc("open.folder", { path: p.from }).catch(e => toast(e.message, "err")) }, "Ouvrir le dossier"),
        h("button", { class: "btn", onclick: () => finish(null) }, "Annuler"),
        h("button", { class: "btn primary", onclick: ok }, runs ? "Accepter et installer" : "Installer"))), () => finish(null));
  });
}

function useAgent(name) {
  if (S.view === "extensions" || S.view === "settings") closeSettings();
  setTimeout(() => { const ta = $("#input"); if (ta) { ta.value = I18N.f("Confie à l'agent {X} : ", name); ta.focus(); ta.dispatchEvent(new Event("input")); } }, 30);
}

function renderPlugins(inner) {
  const list = S.settings.plugins || [], first = inner.firstChild;
  const add = (...x) => inner.insertBefore(h("div", {}, ...x), first);
  add(h("h2", {}, "Plugins"), h("p", { class: "sub", style: "color:var(--muted);margin:0 0 14px" }, "Des skills, des agents, des serveurs MCP et des hooks installés ensemble. Tu vois chaque commande avant d'accepter."),
    h("div", { class: "x-bar" },
      h("button", { class: "btn sm primary", onclick: async () => { const u = await promptDialog("Installer depuis GitHub", "Lien d'un dépôt public, ou d'un dossier de ce dépôt.", "https://github.com/"); if (u && u.trim()) addPlugin(u.trim()); } }, "Depuis GitHub"),
      h("button", { class: "btn sm", onclick: async () => { const f = await rpc("dialog.folder", {}).catch(e => (toast(e.message, "err"), null)); if (f) addPlugin(f); } }, "Depuis un dossier"),
      h("button", { class: "btn sm", onclick: () => rpc("open.external", { url: "https://github.com/camraa/camraclient/blob/main/docs/PLUGINS.md" }).catch(e => toast(e.message, "err")) }, "Écrire un plugin ↗")));
  const act = async (method, body) => {
    try { S.settings = await rpc(method, body) || S.settings; } catch (e) { toast(e.message, "err"); }
    await Promise.all([refreshPlugins(), refreshMcp()]);
    renderExtOrSettings();
  };
  for (const p of list) {
    const cat = S.pluginCatalog.find(c => c.from === p.from);
    const newer = cat && cat.version !== p.version, online = p.from.startsWith("http");
    const parts = [...p.skills.map(x => h("button", { class: "btn sm", title: x.description, onclick: () => insertSkill(x.name) }, h("span", { class: "raw" }, "$" + x.name))),
      ...p.agents.map(x => h("button", { class: "btn sm", title: x.description, onclick: () => useAgent(x.name) }, h("span", { class: "raw" }, x.name)))];
    add(h("div", { class: "skill-card" },
      h("div", { class: "top" }, ico("plugins"), h("b", cat ? {} : { class: "raw" }, cat ? cat.title : p.name), h("span", { class: "badge raw" }, p.version ? "v" + p.version : "plugin"), sw(p.enabled, v => act("plugins.enable", { id: p.id, on: v }))),
      h("p", cat ? {} : { class: "raw" }, p.description),
      cat ? null : h("p", { class: "raw", style: "font-size:12px;overflow-wrap:anywhere" }, p.from),
      parts.length ? h("div", { class: "x-bar" }, ...parts) : null,
      h("div", { class: "acts" },
        p.hooks.length ? h("button", { class: "btn sm", onclick: () => openExtensions("hooks") }, I18N.f("Hooks : {X}", p.hooks.filter(k => k.enabled).length)) : null,
        p.servers.length ? h("button", { class: "btn sm", onclick: () => openExtensions("mcp") }, I18N.f("Serveurs MCP : {X}", p.servers.length)) : null,
        newer || !cat ? h("button", { class: "btn sm" + (newer ? " primary" : ""), onclick: () => addPlugin(p.from) }, online || cat ? "Mettre à jour" : "Relire le dossier") : null,
        h("button", { class: "btn sm danger", onclick: async () => { if (await confirmDialog("Retirer ce plugin ?", I18N.t("Ses skills, agents, hooks et serveurs MCP partent avec lui."), "Retirer")) act("plugins.remove", { id: p.id }); } }, "Retirer"))));
  }
  const rest = S.pluginCatalog.filter(c => c.installed == null);
  if (rest.length) add(h("p", { class: "plug-group" }, "Faits par Camra"));
  for (const c of rest) add(h("div", { class: "skill-card" }, h("div", { class: "top" }, ico("plugins"), h("b", {}, c.title)), h("p", {}, c.description),
    h("div", { class: "acts" }, h("button", { class: "btn sm primary", onclick: () => addPlugin(c.from) }, "Installer"))));
  add(h("div", { style: "height:22px" }));
}
const _renderExtensionsPlugins = renderExtensions;
renderExtensions = function () {
  _renderExtensionsPlugins();
  if (extTab === "plugins") renderPlugins($("#ext-body .ext-inner"));
};
const _openExtensionsPlugins = openExtensions;
openExtensions = function (tab) {
  _openExtensionsPlugins(tab);
  if (extTab === "plugins") refreshPlugins().then(() => { if (S.view === "extensions") renderExtensions(); });
};

/* les skills des plugins, avec $nom comme les autres */
const _allSkillsPlugins = allSkills;
allSkills = () => {
  const base = _allSkillsPlugins(), taken = new Set(base.filter(s => !s.builtin).map(s => s.name.toLowerCase()));
  const more = (S.settings.plugins || []).filter(p => p.enabled).flatMap(p => p.skills)
    .filter(s => !taken.has(s.name) && taken.add(s.name)).map(s => ({ name: s.name, description: s.description, content: s.content, mcp: [], scope: "plugin", account: true }));
  const names = new Set(more.map(s => s.name));
  return [...base.filter(s => !(s.builtin && names.has(s.name.toLowerCase()))), ...more].sort((a, b) => a.name.localeCompare(b.name));
};

const _pluginSubItems = pluginSubItems;
pluginSubItems = function () {
  const mine = (S.settings.plugins || []).map(p => h("div", { class: "mi x-row" }, ico("plugins"), h("span", { class: "x-name raw" }, pluginTitle(p)),
    sw(p.enabled, async v => { try { S.settings = await rpc("plugins.enable", { id: p.id, on: v }) || S.settings; } catch (e) { toast(e.message, "err"); } })));
  return [...mine, h("button", { class: "mi", onclick: () => { closeMenus(); openExtensions("plugins"); } }, ico("plus"), "Installer un plugin"), h("div", { class: "sep" }), ..._pluginSubItems()];
};
COMMANDS.push({ n: "/plugins", d: "Installer des skills, agents, serveurs MCP et hooks en une fois" });
const _runCommandPlugins = runCommand;
runCommand = async function (cmd, arg) { return cmd === "/plugins" ? openExtensions("plugins") : _runCommandPlugins(cmd, arg); };
