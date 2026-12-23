"use strict";
/* CAMRA Client — bibliothèque de prompts, la même que dans CAMRA Web : des prompts prêts à l'emploi et ceux du compte.
   Un prompt est seulement placé dans la zone de message, sa première partie à compléter (« … ») sélectionnée ; rien n'est envoyé.
   API : bridge « spaces.call » → camra.fr/api/prompts* (camra-api, prompts.js). */

const PROMPT_CATS = { all: "Tous", mine: "Les miens", code: "Code", security: "Sécurité", write: "Écrire", learn: "Apprendre", work: "Travail" };
const PROMPT_ERRORS = {
  ERR_PROMPT_EMPTY: "Il faut un titre et un texte.",
  ERR_PROMPT_LONG: "Trop long : 80 caractères pour le titre, 8 000 pour le texte.",
  ERR_PROMPT_LIMIT: "200 prompts au plus : supprimes-en un d'abord.",
};
const promptErr = e => I18N.t(PROMPT_ERRORS[e && e.message] || (e && e.message) || "Erreur");
let promptCat = "all";

function insertPrompt(text) {
  const ta = $("#input");
  if (!ta) return;
  ta.value = text;
  ta.dispatchEvent(new Event("input"));
  ta.focus();
  const i = text.indexOf("«"), j = text.indexOf("»", i);
  if (i >= 0 && j > i) ta.setSelectionRange(i, j + 1);
}
useTemplate = tp => insertPrompt(I18N.t(tp.p));

async function openPrompts() {
  if (!S.settings.hasKey) return toast("Connecte l'app à ton compte camra.fr pour utiliser la bibliothèque de prompts.", "err");
  const search = h("input", { type: "text", placeholder: "Rechercher un prompt" });
  const tabs = h("div", { class: "pr-cats" }), list = h("div", { class: "card sp-list pr-list" }, h("p", { class: "muted" }, "Chargement…"));
  const close = modal(h("div", { class: "dialog as-form" }, h("h3", {}, "Bibliothèque de prompts"),
    h("p", {}, "Choisis un prompt : il se place dans ton message, tu complètes les parties entre « » puis tu envoies."),
    h("div", { class: "key-input" }, search, h("button", { class: "btn", onclick: () => { close(); editPrompt({ text: $("#input")?.value || "" }); } }, "Nouveau prompt")),
    tabs, list, h("div", { class: "btns" }, h("button", { class: "btn", onclick: () => close() }, "Fermer"))));
  setTimeout(() => search.focus(), 10);
  let data;
  try { data = await accountApi("/api/prompts?lang=" + I18N.lang); } catch (e) { list.replaceChildren(h("p", { class: "muted" }, promptErr(e))); return; }
  const all = [...data.mine.map(p => ({ ...p, cat: "mine", icon: "⭐" })), ...data.library];
  const flat = s => s.normalize("NFD").replace(/[\u0300-\u036f]/g, "").toLowerCase();
  const draw = () => {
    tabs.replaceChildren(...Object.entries(PROMPT_CATS).map(([c, label]) => h("button", { class: "btn sm" + (c === promptCat ? " primary" : ""), "aria-pressed": String(c === promptCat), onclick: () => { promptCat = c; draw(); } }, label)));
    const words = flat(search.value).split(/\s+/).filter(Boolean);
    const shown = all.filter(p => (promptCat === "all" || p.cat === promptCat) && words.every(w => flat(p.title + " " + p.text).includes(w)));
    list.replaceChildren(...(shown.length ? shown.map(p => h("div", { class: "mem-row" },
      h("button", { class: "pr-use raw", onclick: () => { close(); insertPrompt(p.text); } }, h("i", {}, p.icon), h("b", {}, p.title), h("small", {}, p.text)),
      p.cat === "mine" ? h("button", { class: "btn sm", onclick: () => { close(); editPrompt(p); } }, "Modifier") : null,
      p.cat === "mine" ? h("button", { class: "btn sm danger", onclick: async () => {
        if (!(await confirmDialog("Supprimer ce prompt ?", p.title, "Supprimer"))) return;
        try { await accountApi("/api/prompts/mine/delete", { id: p.id }); all.splice(all.indexOf(p), 1); draw(); } catch (e) { toast(promptErr(e), "err"); }
      } }, "Supprimer") : null))
      : [h("p", { class: "muted" }, promptCat === "mine" && !words.length ? "Aucun prompt à toi pour l'instant. « Nouveau prompt » reprend le message que tu es en train d'écrire." : "Aucun prompt trouvé.")]));
  };
  search.addEventListener("input", draw);
  draw();
}

function editPrompt(p) {
  const title = h("input", { type: "text", maxlength: "80", placeholder: "Ex. : Point du jour" });
  const text = h("textarea", { maxlength: "8000", style: "min-height:180px", placeholder: "Résume ma journée : «ce que j'ai fait»" });
  title.value = p.title || "";
  text.value = p.text || "";
  const save = h("button", { class: "btn primary", onclick: async () => {
    save.disabled = true;
    try { await accountApi("/api/prompts/mine", { ...(p.id ? { id: p.id } : {}), title: title.value, text: text.value }); } catch (e) { save.disabled = false; return toast(promptErr(e), "err"); }
    promptCat = "mine";
    close();
    openPrompts();
  } }, "Enregistrer");
  const close = modal(h("div", { class: "dialog as-form" }, h("h3", {}, p.id ? "Modifier le prompt" : "Nouveau prompt"),
    h("div", { class: "field" }, h("label", {}, "Titre"), title),
    h("div", { class: "field" }, h("label", {}, "Texte"), text, h("small", { class: "muted" }, "Mets entre « » ce qui change à chaque fois.")),
    h("div", { class: "btns" }, h("button", { class: "btn", onclick: () => { close(); openPrompts(); } }, "Retour"), save)));
  setTimeout(() => title.focus(), 10);
}

/* accueil : à la suite des modèles */
const _renderTemplatesPr = renderTemplates;
renderTemplates = function () {
  _renderTemplatesPr();
  $("#home-templates .tpl-grid")?.append(h("button", { class: "tpl alt", onclick: openPrompts }, h("span", { class: "i" }, "📚"), "Bibliothèque de prompts"));
};
