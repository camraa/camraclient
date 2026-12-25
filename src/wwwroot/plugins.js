"use strict";
/* CAMRA Client — plugins : commandes, skills, agents, serveurs MCP et hooks installés ensemble (Plugins.cs, docs/PLUGINS.md).
   Rien ne s'installe sans l'écran « pluginDialog », qui montre chaque commande et chaque adresse. Textes traduits : i18n-plugins.js. */

S.pluginCatalog = [];
async function refreshPlugins() { try { S.pluginCatalog = await rpc("plugins.catalog") || []; } catch { } }

const pluginTitle = p => { const c = S.pluginCatalog.find(x => x.from === p.from); return c ? I18N.t(c.title) : p.name; };

/* Shows what was read, and installs it if it is accepted. */
async function installPlugin(p) {
  const v = await pluginDialog(p);
  if (!v) { await rpc("plugins.cancel", { token: p.token }); return false; }
  S.settings = await rpc("plugins.install", { token: p.token, ...v }) || S.settings;
  toast(I18N.f("Plugin {X} installé.", pluginTitle(p)), "ok");
  await Promise.all([refreshPlugins(), refreshMcp()]);
  renderExtOrSettings();
  return true;
}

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
    await installPlugin(p);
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
        (p.commands || []).length ? h("h4", {}, "Commandes") : null, ...(p.commands || []).map(x => text("/" + x.name, x, x.content)),
        p.skills.length ? h("h4", {}, "Skills") : null, ...p.skills.map(x => text("$" + x.name, x, x.content)),
        p.agents.length ? h("h4", {}, "Agents (ils peuvent seulement lire)") : null, ...p.agents.map(x => text(x.name, x, x.prompt)),
        p.ignoredHooks ? h("p", { class: "muted" }, "Ce plugin a aussi des hooks écrits pour un autre logiciel : ils ne sont pas repris.") : null,
        p.ours || !(p.skills.length + (p.commands || []).length + p.agents.length + servers.length) ? null : h("p", { class: "muted" }, "Quand l'agent utilise ce plugin, chaque action demande ton accord, même si tu acceptes tout d'habitude.")),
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
  add(h("h2", {}, "Plugins"), h("p", { class: "sub", style: "color:var(--muted);margin:0 0 14px" }, "Des commandes, des skills, des agents, des serveurs MCP et des hooks installés ensemble. Tu vois chaque commande avant d'accepter."),
    h("div", { class: "x-bar" },
      h("button", { class: "btn sm primary", onclick: () => openPluginEditor() }, "Créer un plugin"),
      h("button", { class: "btn sm", onclick: async () => { const u = await promptDialog("Installer depuis GitHub", "Lien d'un dépôt public, ou d'un dossier de ce dépôt.", "https://github.com/"); if (u && u.trim()) addPlugin(u.trim()); } }, "Depuis GitHub"),
      h("button", { class: "btn sm", onclick: async () => { const f = await rpc("dialog.folder", {}).catch(e => (toast(e.message, "err"), null)); if (f) addPlugin(f); } }, "Depuis un dossier"),
      h("button", { class: "btn sm", onclick: () => rpc("open.external", { url: "https://github.com/camraa/camraclient/blob/main/docs/PLUGINS.md" }).catch(e => toast(e.message, "err")) }, "Documentation ↗")));
  const act = async (method, body) => {
    try { S.settings = await rpc(method, body) || S.settings; } catch (e) { toast(e.message, "err"); }
    await Promise.all([refreshPlugins(), refreshMcp()]);
    renderExtOrSettings();
  };
  for (const p of list) {
    const cat = S.pluginCatalog.find(c => c.from === p.from);
    const newer = cat && cat.version !== p.version, online = p.from.startsWith("http");
    const mine = isMine(p);
    const parts = [...pluginCommands().filter(c => c.plugin === p.id).map(c => h("button", { class: "btn sm", title: c.d, onclick: () => typeCommand(c.n) }, h("span", { class: "raw" }, c.n))),
      ...p.skills.map(x => h("button", { class: "btn sm", title: x.description, onclick: () => insertSkill(x.name) }, h("span", { class: "raw" }, "$" + x.name))),
      ...p.agents.map(x => h("button", { class: "btn sm", title: x.description, onclick: () => useAgent(x.name) }, h("span", { class: "raw" }, x.name)))];
    add(h("div", { class: "skill-card" },
      h("div", { class: "top" }, ico("plugins"), h("b", cat ? {} : { class: "raw" }, cat ? cat.title : p.name), h("span", { class: "badge raw" }, p.version ? "v" + p.version : "plugin"), sw(p.enabled, v => act("plugins.enable", { id: p.id, on: v }))),
      h("p", cat ? {} : { class: "raw" }, p.description),
      cat || mine ? null : h("p", { class: "raw", style: "font-size:12px;overflow-wrap:anywhere" }, p.from),
      parts.length ? h("div", { class: "x-bar" }, ...parts) : null,
      h("div", { class: "acts" },
        p.hooks.length ? h("button", { class: "btn sm", onclick: () => openExtensions("hooks") }, I18N.f("Hooks : {X}", p.hooks.filter(k => k.enabled).length)) : null,
        p.servers.length ? h("button", { class: "btn sm", onclick: () => openExtensions("mcp") }, I18N.f("Serveurs MCP : {X}", p.servers.length)) : null,
        mine ? h("button", { class: "btn sm", onclick: () => openPluginEditor(p.id) }, "Modifier") : null,
        mine ? h("button", { class: "btn sm", title: "Pour le partager : mets ce dossier sur GitHub", onclick: () => rpc("open.folder", { path: p.from }).catch(e => toast(e.message, "err")) }, "Ouvrir le dossier") : null,
        newer || !cat ? h("button", { class: "btn sm" + (newer ? " primary" : ""), onclick: () => addPlugin(p.from) }, online || cat ? "Mettre à jour" : "Relire le dossier") : null,
        h("button", { class: "btn sm danger", onclick: async () => { if (await confirmDialog("Retirer ce plugin ?", I18N.t("Ses skills, agents, hooks et serveurs MCP partent avec lui.") + (mine ? " " + I18N.t("Tu l'as écrit ici : ses fichiers sont supprimés aussi.") : ""), "Retirer")) act("plugins.remove", { id: p.id }); } }, "Retirer"))));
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
/* ------------------------------------------------------------------ the commands of the plugins, next to those of the app */
function pluginCommands() {
  const taken = new Set(COMMANDS.flatMap(c => [c.n, COMMANDS_EN[c.n]]));
  return (S.settings.plugins || []).filter(p => p.enabled).flatMap(p => (p.commands || []).map(c => {
    let n = "/" + c.name;
    if (taken.has(n)) n = `/${p.name}-${c.name}`;
    if (taken.has(n)) return null;
    taken.add(n);
    return { n, d: c.description || I18N.f("Commande du plugin {X}", p.name), content: c.content, plugin: p.id };
  }).filter(Boolean));
}
function typeCommand(n) {
  if (S.view === "extensions" || S.view === "settings") closeSettings();
  setTimeout(() => { const ta = $("#input"); if (ta) { ta.value = n + " "; ta.focus(); ta.dispatchEvent(new Event("input")); } }, 30);
}
/* Sent like a skill: what was typed is shown, the text of the command is folded under it. */
async function sendPluginCommand(c, arg) {
  if (!S.settings.hasKey) return showWelcome();
  const typed = c.n + (arg ? " " + arg : "");
  const body = c.content.includes("$ARGUMENTS") ? c.content.replaceAll("$ARGUMENTS", () => arg) : c.content + (arg ? "\n\n" + arg : "");
  let id;
  try {
    id = await ensureSession();
    if (S.running.has(id)) throw new Error(I18N.t("Une réponse est en cours."));
    S.running.add(id); updateComposer(); renderTabs();
    try { await rpc("chat.send", { id, text: `${typed}\n\n[Skill « ${c.n.slice(1)} »]\n${body}`, images: [] }); }
    catch (e) { S.running.delete(id); updateComposer(); renderTabs(); throw e; }
  } catch (e) { notSent(e, typed); }
}

/* ------------------------------------------------------------------ writing one's own plugin: the files are made by Plugins.Write */
const isMine = p => /[\\/]my-plugins[\\/][^\\/]+$/.test(p.from);
async function openPluginEditor(id = "") {
  let src = { name: "", description: "", commands: [], skills: [], mcp: "" };
  if (id) try { src = await rpc("plugins.source", { id }); } catch (e) { return toast(e.message, "err"); }
  const field = (label, el, note) => h("div", { class: "field" }, h("label", {}, label), el, note ? h("p", { class: "muted", style: "font-size:12px;margin:5px 0 0" }, note) : null);
  const name = h("input", { type: "text", maxlength: "40", placeholder: "mes-outils", spellcheck: "false" }), desc = h("input", { type: "text", maxlength: "300", placeholder: "À quoi il sert" });
  const mcp = h("textarea", { class: "mono", rows: "4", spellcheck: "false", placeholder: '{ "mcpServers": { "github": { "command": "npx", "args": ["-y", "…"] } } }' });
  name.value = src.name || ""; desc.value = src.description || ""; mcp.value = src.mcp || "";
  /* one block for each command or skill */
  const group = (items, sign, add, hint) => {
    const list = h("div", {}), rows = new Set();
    const row = x => {
      const n = h("input", { type: "text", class: "mono", maxlength: "40", placeholder: sign + "nom", spellcheck: "false", "aria-label": I18N.t("Nom") }), d = h("input", { type: "text", maxlength: "200", placeholder: "Description", "aria-label": I18N.t("Description") }), c = h("textarea", { rows: "4", placeholder: hint, "aria-label": I18N.t("Instructions") });
      n.value = x.name ? sign + x.name : ""; d.value = x.description || ""; c.value = x.content || "";
      const r = { read: () => ({ name: n.value.trim().replace(/^[/$]/, ""), description: d.value.trim(), content: c.value.trim() }), n };
      const el = h("div", { class: "plug-item" }, h("div", { class: "plug-row" }, n, d, h("button", { class: "icon-btn sm", title: "Retirer", html: ICON_X, onclick: () => { rows.delete(r); el.remove(); } })), c);
      rows.add(r); list.append(el);
      return n;
    };
    items.forEach(row);
    return { el: h("div", {}, list, h("button", { class: "btn sm", onclick: () => row({}).focus() }, add)), read: () => [...rows].map(r => r.read()).filter(r => r.name || r.content) };
  };
  const commands = group(src.commands || [], "/", "+ Ajouter une commande", "Ce que l'agent doit faire. $ARGUMENTS est remplacé par ce que tu écris après la commande.");
  const skills = group(src.skills || [], "$", "+ Ajouter un skill", "Les instructions, que l'agent lit quand il en a besoin.");
  const go = h("button", { class: "btn primary" }, "Vérifier et installer");
  go.onclick = async () => {
    const plugin = { name: name.value.trim(), description: desc.value.trim(), commands: commands.read(), skills: skills.read(), mcp: mcp.value.trim() };
    if (!plugin.name) { name.focus(); return toast("Donne un nom au plugin (lettres, chiffres et tirets).", "err"); }
    if (!id && !plugin.commands.length && !plugin.skills.length && !plugin.mcp) return toast("Ajoute au moins une commande, un skill ou un serveur MCP.", "err");
    go.disabled = true;
    try { if (await installPlugin(await rpc("plugins.write", { id, plugin }))) return close(); } catch (e) { toast(e.message, "err"); }
    go.disabled = false;
  };
  const close = modal(h("div", { class: "dialog plug" }, h("h3", {}, id ? "Modifier le plugin" : "Créer un plugin"),
    h("div", { class: "plug-body" }, h("div", { class: "field-row" }, field("Nom", name), field("Description", desc)),
      h("h4", {}, "Commandes"), commands.el, h("h4", {}, "Skills"), skills.el, h("h4", {}, "Serveurs MCP"), field("Configuration (JSON)", mcp, "Le même format que mcp.json. Rien ne démarre avant ton accord, à l'étape suivante.")),
    h("div", { class: "btns" }, h("button", { class: "btn", onclick: () => close() }, "Annuler"), go)));
  setTimeout(() => name.focus(), 20);
}

COMMANDS.push({ n: "/plugins", d: "Créer, installer et gérer ses plugins : commandes, skills, agents, serveurs MCP et hooks" });
const _runCommandPlugins = runCommand;
runCommand = async function (cmd, arg) {
  if (cmd === "/plugins") return openExtensions("plugins");
  const own = pluginCommands().find(c => c.n === cmd);
  return own ? sendPluginCommand(own, arg) : _runCommandPlugins(cmd, arg);
};
