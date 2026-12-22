"use strict";
/* CAMRA Client — v0.15 : mémoire entre conversations et skills automatiques (Réglages → Mémoire).
   Les souvenirs et les deux interrupteurs sont ceux du compte camra.fr, donc les mêmes que dans CAMRA Web.
   L'agent les lit et les écrit lui-même (AccountAi.cs) ; ici on voit tout, on corrige, on supprime ou on coupe. */

const memoryApi = (path, body) => rpc("memory.call", body === undefined ? { path } : { path, body });
const MEMORY_ERRORS = {
  ERR_MEMORY_EMPTY: "Écris d'abord ce que CAMRA doit retenir.",
  ERR_MEMORY_LONG: "400 caractères au plus.",
  ERR_MEMORY_SECRET: "Cela ressemble à un mot de passe ou une clé : CAMRA ne le retient pas.",
  ERR_MEMORY_LIMIT: "Mémoire pleine : supprime d'abord un souvenir.",
  ERR_NOT_FOUND: "Souvenir introuvable.",
};
const memoryErr = e => I18N.t(MEMORY_ERRORS[e && e.message] || (e && e.message) || "Erreur");

function memoryPage(page) {
  page.append(h("h2", {}, "Mémoire"), h("p", { class: "sub" }, "Ce que CAMRA retient d'une conversation à l'autre, ici et dans CAMRA Web. Tu peux tout modifier ou supprimer."));
  if (!S.settings.hasKey) { page.append(h("p", { class: "muted" }, "Connecte l'app à ton compte camra.fr pour utiliser la mémoire.")); return; }
  const box = h("div", {}, h("p", { class: "muted" }, "Chargement…"));
  page.append(box);
  const load = async () => {
    let m;
    try { m = await memoryApi("/api/memory"); } catch (e) { box.replaceChildren(h("p", { style: "color:var(--err)" }, memoryErr(e))); return; }
    const act = async (path, body) => { try { await memoryApi(path, body); await load(); return true; } catch (e) { toast(memoryErr(e), "err"); return false; } };
    const input = h("input", { type: "text", maxlength: "400", placeholder: "Ex. : je code en C++ sous Windows" });
    const add = async () => { if (await act("/api/memory", { content: input.value })) $(".mem-add input", box)?.focus(); };
    input.addEventListener("keydown", e => { if (e.key === "Enter") add(); });
    box.replaceChildren(
      h("div", { class: "card" },
        row("Mémoire activée", "Désactivée, rien n'est lu, retenu ni envoyé au modèle.", sw(m.memory, v => act("/api/memory/prefs", { memory: v }))),
        row("Skills automatiques", "CAMRA choisit lui-même le bon skill, sans taper $.", sw(m.auto_skills, v => act("/api/memory/prefs", { auto_skills: v })))),
      h("div", { class: "mem-add" }, input, h("button", { class: "btn", onclick: add }, "Ajouter")),
      m.items.length
        ? h("div", { class: "card", style: "padding:0 14px" }, ...m.items.map(it => h("div", { class: "mem-row" }, h("span", { class: "md" }, it.content),
            h("button", { class: "btn sm", onclick: async () => { const v = await promptDialog("Modifier le souvenir", "", it.content); if (v != null && v.trim() !== it.content) act("/api/memory", { id: it.id, content: v }); } }, "Modifier"),
            h("button", { class: "btn sm danger", onclick: () => act("/api/memory/delete", { id: it.id }) }, "Supprimer"))))
        : h("p", { class: "muted" }, "Aucun souvenir pour l'instant."),
      ...(m.items.length ? [h("div", { style: "margin-top:12px" }, h("button", { class: "btn danger", onclick: async () => {
        if (await confirmDialog("Tout oublier ?", "Tous les souvenirs seront supprimés, ici et dans CAMRA Web.", "Tout oublier")) act("/api/memory/delete", { all: true });
      } }, "Tout oublier"))] : []));
  };
  load();
}
const _renderSettings10 = window.renderSettings;
window.renderSettings = function () {
  _renderSettings10();
  if (setPage === "memory") memoryPage($("#set-body .set-page"));
};

/* the app's own skills, in the interface language, for the agent's index */
let builtinSent = "";
function sendBuiltinSkills() {
  const lang = S.settings.language || "fr";
  if (lang === builtinSent) return;
  builtinSent = lang;
  rpc("skills.builtin", { items: BUILTIN_SKILLS.map(b => ({ name: b.name, description: I18N.t(b.description), content: I18N.t(b.content), builtin: true })) }).catch(() => { builtinSent = ""; });
}
const _applyAppearance10 = applyAppearance;
applyAppearance = function () { _applyAppearance10(); sendBuiltinSkills(); };
const _init10 = init;
init = async function () { await _init10(); sendBuiltinSkills(); };
