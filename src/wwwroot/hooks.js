"use strict";
/* CAMRA Client — hooks : une commande de l'utilisateur lancée avant ou après les actions de l'agent, ou à la fin (Hooks.cs).
   Page Extensions → Hooks, et ce que chaque hook a fait sous l'action. Textes traduits : i18n-plugins.js. */

const HOOK_WHEN = { before: "avant", after: "après", end: "à la fin" };
const HOOK_ON = { all: "toutes les actions", files: "fichiers écrits", commands: "commandes", mcp: "outils MCP", browser: "navigateur" };
const hookBadges = k => [h("span", { class: "badge" }, HOOK_WHEN[k.when]), k.when === "end" ? null : h("span", { class: "badge" }, HOOK_ON[k.on]),
  k.files && k.on === "files" && k.when !== "end" ? h("span", { class: "badge raw" }, k.files) : null].filter(Boolean);

const HOOK_EXAMPLES = [
  { name: "Mettre en forme avec Prettier", when: "after", on: "files", files: "*.js, *.ts, *.jsx, *.tsx, *.css, *.html", here: true,
    win: "npx.cmd --no-install prettier --write $env:CAMRA_FILE", unix: 'npx --no-install prettier --write "$CAMRA_FILE"' },
  { name: "Interdire un dossier", when: "before", on: "files", files: "vendor/*", here: true, win: "Write-Output 'Dossier vendor : ne pas modifier.'; exit 1", unix: "echo 'Dossier vendor : ne pas modifier.'; exit 1" },
  { name: "Garder un journal des actions", when: "after", on: "all", files: "",
    win: 'Add-Content "$HOME\\camra-journal.txt" "$(Get-Date -Format s) $env:CAMRA_TOOL $env:CAMRA_DETAIL"', unix: 'echo "$(date +%FT%T) $CAMRA_TOOL $CAMRA_DETAIL" >> ~/camra-journal.txt' },
];

function hookDialog(hook) {
  return new Promise(res => {
    const cwd = curCwd() || "";
    const name = h("input", { type: "text" }), files = h("input", { type: "text", class: "mono", spellcheck: "false", placeholder: "*.cs, src/*.js" });
    const cmd = h("textarea", { class: "mono", spellcheck: "false", style: "min-height:110px;font:12.5px var(--mono)" });
    const time = h("input", { type: "number", min: "1", max: "600" });
    const when = sel("after", [["before", "Avant l'action (peut la refuser)"], ["after", "Après l'action"], ["end", "Quand l'agent a fini"]], () => show());
    const on = sel("all", [["all", "Toutes les actions"], ["files", "Écrire ou modifier un fichier"], ["commands", "Exécuter une commande"], ["mcp", "Utiliser un outil MCP"], ["browser", "Agir dans le navigateur"]], () => show());
    const folders = [...new Set([hook && hook.cwd, cwd].filter(Boolean))];
    const where = sel("", [["", "Tous les projets"], ...folders.map(f => [f, f])], () => {});
    const fill = k => { name.value = k.name || ""; when.value = k.when || "after"; on.value = k.on || "all"; files.value = k.files || ""; cmd.value = k.command || ""; time.value = k.timeout || 60; where.value = k.cwd || ""; show(); };
    const field = (l, c, note) => h("div", { class: "field" }, h("label", {}, l), c, note ? h("p", { class: "muted", style: "font-size:12px;margin-top:6px" }, note) : null);
    const onF = field("Quelle action", on), filesF = field("Seulement ces fichiers (vide = tous)", files), out = h("div", { class: "hook-out" });
    const show = () => { onF.classList.toggle("hidden", when.value === "end"); filesF.classList.toggle("hidden", when.value === "end" || on.value !== "files"); };
    const value = () => ({ ...(hook || {}), name: name.value.trim(), when: when.value, on: on.value, files: files.value.trim(), command: cmd.value.trim(), cwd: where.value, timeout: Math.min(600, Math.max(1, +time.value || 60)), enabled: hook ? hook.enabled : true });
    let done = false, trying = false;
    const finish = v => { if (done) return; done = true; close(); res(v); };
    const check = v => { const e = !v.name ? "Donne un nom au hook." : !v.command ? "Écris la commande à lancer." : ""; if (e) toast(e, "err"); return !e; };
    const test = async () => {
      const v = value();
      if (trying || !check(v)) return;
      const file = v.when !== "end" && v.on === "files" ? await promptDialog("Essayer sur quel fichier ?", "Le hook se lance pour de vrai sur ce fichier du projet.", "") : "";
      if (file == null) return;
      trying = true;
      out.className = "hook-out"; out.replaceChildren(I18N.t("Le hook tourne…"));
      try {
        const r = await rpc("hooks.try", { hook: v, cwd: v.cwd || cwd, file });
        out.classList.add(r.ok ? "ok" : "fail");
        out.replaceChildren(h("b", {}, r.ok ? "✓ Réussi" : v.when === "before" ? "✗ L'action serait refusée" : "✗ Échec"), ...(r.text ? [h("pre", { class: "hook-cmd" }, r.text)] : []));
      } catch (e) { out.replaceChildren(); toast(e.message, "err"); }
      trying = false;
    };
    const dlg = h("div", { class: "dialog plug" }, h("h3", {}, hook ? "Modifier le hook" : "Nouveau hook"),
      h("div", { class: "plug-body" },
        hook ? null : h("div", { class: "x-bar" }, h("span", { class: "muted", style: "align-self:center;font-size:12px" }, "Exemples :"),
          ...HOOK_EXAMPLES.map(x => h("button", { class: "btn sm", onclick: () => fill({ ...x, name: I18N.t(x.name), command: S.windows ? x.win : x.unix, cwd: x.here ? cwd : "" }) }, x.name))),
        field("Nom", name), h("div", { class: "hook-two" }, field("Moment", when), onF), filesF,
        field("Commande", cmd, "La commande lit CAMRA_FILE (le fichier), CAMRA_DETAIL (la commande ou l'adresse), CAMRA_TOOL et CAMRA_PROJECT dans ses variables d'environnement."),
        h("div", { class: "hook-two" }, field("Où", where), field("Durée maximale (secondes)", time)),
        h("p", { class: "plug-warn" }, "Une fois enregistrée, cette commande se lance sans te redemander, avec tes droits."), out),
      h("div", { class: "btns" }, h("button", { class: "btn", style: "margin-right:auto", onclick: test }, "Essayer"),
        h("button", { class: "btn", onclick: () => finish(null) }, "Annuler"), h("button", { class: "btn primary", onclick: () => { const v = value(); if (check(v)) finish(v); } }, "Enregistrer")));
    fill(hook || {});
    const close = modal(dlg, () => finish(null));
    setTimeout(() => name.focus(), 10);
  });
}

async function saveHooks(list) { await saveSettings({ hooks: list }); renderExtOrSettings(); }

function renderHooks(inner) {
  const hooks = S.settings.hooks || [], plugins = (S.settings.plugins || []).filter(p => p.enabled && p.hooks.length);
  const change = (i, v) => saveHooks(hooks.map((x, j) => j === i ? v : x));
  inner.append(h("h2", {}, "Hooks"),
    h("p", { class: "sub" }, "Une commande à toi, lancée avant ou après chaque action de l'agent : mettre en forme, vérifier, interdire, noter."),
    h("div", { class: "x-bar" }, h("button", { class: "btn sm primary", onclick: async () => { const v = await hookDialog(); if (v) saveHooks([...hooks, v]); } }, "+ Nouveau hook")));
  if (!hooks.length && !plugins.length) inner.append(h("div", { class: "skill-card" }, h("p", { style: "margin:0" }, "Aucun hook pour l'instant.")));
  hooks.forEach((k, i) => inner.append(h("div", { class: "skill-card" },
    h("div", { class: "top" }, h("b", { class: "raw" }, k.name), ...hookBadges(k), sw(k.enabled, v => change(i, { ...k, enabled: v }))),
    k.cwd ? h("p", { class: "raw" }, k.cwd) : null, h("pre", { class: "hook-cmd" }, k.command),
    h("div", { class: "acts" }, h("button", { class: "btn sm", onclick: async () => { const v = await hookDialog(k); if (v) change(i, v); } }, "Modifier"),
      h("button", { class: "btn sm danger", onclick: async () => { if (await confirmDialog("Supprimer ce hook ?", k.name, "Supprimer")) saveHooks(hooks.filter((_, j) => j !== i)); } }, "Supprimer")))));
  for (const p of plugins) for (const k of p.hooks) inner.append(h("div", { class: "skill-card" },
    h("div", { class: "top" }, h("b", { class: "raw" }, k.name), h("span", { class: "badge raw" }, "plugin " + p.name), ...hookBadges(k), sw(k.enabled, async v => {
      try { S.settings = await rpc("plugins.hook", { id: p.id, hook: k.id, on: v }) || S.settings; } catch (e) { toast(e.message, "err"); }
    })), h("pre", { class: "hook-cmd" }, k.command)));
}

const _renderExtensionsHooks = renderExtensions;
renderExtensions = function () {
  _renderExtensionsHooks();
  if (extTab === "hooks") renderHooks($("#ext-body .ext-inner"));
};

/* ------------------------------------------------------------------ dans la conversation */
function hookRuns(runs) {
  const bad = runs.filter(r => !r.ok).length, names = runs.map(r => r.name).join(", ");
  const title = h("summary", bad ? { class: "fail" } : {}, I18N.f(bad ? "✗ Hooks : {X}" : "✓ Hooks : {X}", names));
  return h("details", { class: "hook-runs" }, title, h("pre", { class: "hook-cmd" }, runs.map(r => (r.ok ? "✓ " : "✗ ") + r.name + (r.plugin ? ` (${r.plugin})` : "") + (r.text ? "\n" + r.text : "")).join("\n\n")));
}
const _appendMessageHooks = appendMessage;
appendMessage = function (m, index, animate = true) {
  _appendMessageHooks(m, index, animate);
  if (m && m.role === "tool" && m.hooks) S.toolEls.get(m.tool_call_id)?.after(hookRuns(m.hooks));
  if (m && m.hooksEnd) showHooksEnd(m.hooksEnd);
};
function showHooksEnd(runs) {
  const el = hookRuns(runs), live = $("#live");
  live ? $("#timeline").insertBefore(el, live) : $("#timeline").append(el);
}
on("hooks.end", d => {
  if (!S.cur || d.sessionId !== S.cur.id) return;
  if (S.cur.messages && S.cur.messages[d.index]) S.cur.messages[d.index].hooksEnd = d.hooks;
  showHooksEnd(d.hooks);
  scrollBottom();
});
COMMANDS.push({ n: "/hooks", d: "Lancer tes commandes avant ou après les actions de l'agent" });
const _runCommandHooks = runCommand;
runCommand = async function (cmd, arg) { return cmd === "/hooks" ? openExtensions("hooks") : _runCommandHooks(cmd, arg); };
