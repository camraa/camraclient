"use strict";
/* CAMRA Client — styles d'écriture et conversation privée, les mêmes que dans CAMRA Web.
   Styles : bridge « styles.call » → camra.fr/api/styles* (camra-api, styles.js) ; l'agent ajoute la consigne (Styles.cs).
   Conversation privée : gardée en mémoire par l'app (Store.cs, Session.Private), jamais écrite ni synchronisée, mode Chat, sans mémoire. */

/* ------------------------------------------------------------------ styles */
const STYLE_NAMES = { concise: ["Court", "L'essentiel, sans détour"], explain: ["Pédagogue", "Explique pas à pas, avec des exemples"], formal: ["Pro", "Ton soigné, prêt à envoyer"] };
const STYLE_ERRORS = {
  ERR_STYLE_EMPTY: "Écris un nom et une consigne.",
  ERR_STYLE_LONG: "40 caractères au plus pour le nom et 3 000 pour la consigne.",
  ERR_STYLE_LIMIT: "30 styles au plus : supprimes-en un d'abord.",
};
const styleErr = e => I18N.t(STYLE_ERRORS[e && e.message] || (e && e.message) || "Erreur");
S.styles = null;            // { presets: [{ id, text }], mine: [{ id, name, text }] } ; null = pas de compte, ou site sans styles
const styleApi = (path, body) => rpc("styles.call", body === undefined ? { path } : { path, body });
async function loadStyles() {
  if (S.settings.hasKey) { try { S.styles = await styleApi("/api/styles") || S.styles; } catch { /* hors ligne : on garde la dernière liste */ } }
  updateComposer();
}
const styleExists = id => !!S.styles && [...S.styles.presets, ...S.styles.mine].some(s => s.id === id);
// un style supprimé depuis = le style normal, comme pour l'agent
const ctxStyle = () => { const id = (S.cur ? S.cur.style : S.settings.style) || ""; return styleExists(id) ? id : ""; };
const styleName = id => STYLE_NAMES[id] ? I18N.t(STYLE_NAMES[id][0]) : S.styles?.mine.find(s => s.id === id)?.name || I18N.t("Style normal");
async function setStyle(id) {
  saveSettings({ style: id });                       // le dernier choisi sert aux nouvelles conversations
  if (S.cur) await updateSession(S.cur.id, { style: id });
  updateComposer();
}
function openStyleMenu(anchor) {
  const r = anchor.getBoundingClientRect(), now = ctxStyle();
  showMenu(r.left, r.top, [{ header: "Style d'écriture" },
    ...["", ...S.styles.presets.map(p => p.id), ...S.styles.mine.map(s => s.id)].map(id => ({ label: styleName(id), check: now === id, run: () => setStyle(id) })),
    "-", { label: "Gérer mes styles…", run: openStyles }], "up");
}
async function openStyles() {
  await loadStyles();
  if (!S.styles) return toast("Connecte l'app à ton compte camra.fr pour utiliser les styles.", "err");
  const list = h("div", { class: "card sp-list" }, ...S.styles.presets.map(p => h("div", { class: "mem-row st-row" }, h("span", {}, h("b", {}, STYLE_NAMES[p.id]?.[0] || p.id), h("small", {}, STYLE_NAMES[p.id]?.[1] || "")))),
    ...S.styles.mine.map(s => h("div", { class: "mem-row st-row" }, h("span", { class: "raw" }, h("b", {}, s.name), h("small", {}, s.text)),
      h("button", { class: "btn sm", onclick: () => { close(); editStyle(s); } }, "Modifier"),
      h("button", { class: "btn sm danger", onclick: async () => {
        if (!(await confirmDialog("Supprimer ce style ?", s.name, "Supprimer"))) return;
        try { await styleApi("/api/styles/delete", { id: s.id }); } catch (e) { return toast(styleErr(e), "err"); }
        close();
        openStyles();
      } }, "Supprimer"))));
  const close = modal(h("div", { class: "dialog as-form" }, h("h3", {}, "Styles d'écriture"),
    h("p", {}, "Le style choisit le ton et la longueur des réponses. Tes styles sont aussi dans CAMRA Web."), list,
    h("div", { class: "btns" }, h("button", { class: "btn", onclick: () => close() }, "Fermer"), h("button", { class: "btn primary", onclick: () => { close(); editStyle({}); } }, "Nouveau style"))));
}
function editStyle(s) {
  const name = h("input", { type: "text", maxlength: "40", placeholder: "Ex. : Mes e-mails" });
  const text = h("textarea", { maxlength: "3000", style: "min-height:160px", placeholder: "Ex. : phrases courtes, tutoiement, pas de listes. Ou colle un texte de toi et demande le même ton." });
  name.value = s.name || "";
  text.value = s.text || "";
  const save = h("button", { class: "btn primary", onclick: async () => {
    save.disabled = true;
    let r;
    try { r = await styleApi("/api/styles", { ...(s.id ? { id: s.id } : {}), name: name.value, text: text.value }); } catch (e) { save.disabled = false; return toast(styleErr(e), "err"); }
    close();
    if (s.id) return openStyles();
    await loadStyles();
    setStyle(r.id);                                  // un nouveau style sert tout de suite
  } }, "Enregistrer");
  const close = modal(h("div", { class: "dialog as-form" }, h("h3", {}, s.id ? "Modifier le style" : "Nouveau style"),
    h("div", { class: "field" }, h("label", {}, "Nom"), name),
    h("div", { class: "field" }, h("label", {}, "Comment Camra doit écrire"), text, h("small", { class: "muted" }, "Ce texte est envoyé au modèle avec chaque message qui utilise ce style.")),
    h("div", { class: "btns" }, h("button", { class: "btn", onclick: () => { close(); openStyles(); } }, "Retour"), save)));
  setTimeout(() => name.focus(), 10);
}

/* ------------------------------------------------------------------ conversation privée */
const isPrivate = id => !!S.sessions.get(id)?.private;
const inPrivate = () => S.cur ? !!S.cur.private : !!S.draft?.private;
const PRIVATE_ICON = '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round"><path d="M3 11h18M6 11l1.5-6h9L18 11"/><circle cx="7.5" cy="16" r="3"/><circle cx="16.5" cy="16" r="3"/><path d="M10.5 15.5q1.5-1 3 0"/></svg>';
function setDraftPrivate(on) {
  S.draft.private = on;
  updateComposer();
  $("#input")?.focus();
}
async function newPrivate() {
  await activate("new");
  if (S.active === "new") setDraftPrivate(true);
}
function drawPrivate() {
  const on = inPrivate();
  document.body.classList.toggle("private-draft", on && !S.cur);
  $("#chat").classList.toggle("private", on);
  $("#composer").classList.toggle("private", on);
  $("#pick-mode").classList.toggle("hidden", on);
  $("#btn-private").classList.toggle("hidden", !!S.cur);
  $("#btn-private").classList.toggle("on", on);
  $("#btn-private").setAttribute("aria-pressed", String(on));
  $("#private-bar").classList.toggle("hidden", !on);
}

const _updateComposerSt = updateComposer;
updateComposer = function () {
  _updateComposerSt();
  if (!$("#composer") || !$("#pick-style")) return;
  const id = ctxStyle();
  $("#pick-style").classList.toggle("hidden", !S.styles);
  $("#pick-style").classList.toggle("on", !!id);
  $("#pick-style-label").textContent = styleName(id);
  drawPrivate();
};
const _mountComposerSt = mountComposer;
mountComposer = function (where) {
  _mountComposerSt(where);
  const c = $("#composer");
  if ($("#pick-style")) return;
  $("#pick-effort", c).after(h("button", { class: "pick hidden", id: "pick-style", title: "Style d'écriture", onclick: e => openStyleMenu(e.currentTarget) },
    h("span", { id: "pick-style-label", class: "raw" }), $("#pick-effort svg", c).cloneNode(true)));
  $("#pick-mode", c).after(h("button", { class: "icon-btn sm", id: "btn-private", "aria-pressed": "false", title: "Conversation privée : rien n'est enregistré", html: PRIVATE_ICON, onclick: () => setDraftPrivate(!S.draft.private) }));
  c.prepend(h("div", { class: "private-bar hidden", id: "private-bar" }, h("span", {}, "Conversation privée : rien n'est enregistré par Camra."),
    h("button", { class: "link", onclick: () => S.cur ? closeTab(S.cur.id) : setDraftPrivate(false) }, "Fermer")));
  $("#home-composer-slot").before(h("div", { id: "home-private" }, h("i", { html: PRIVATE_ICON }), h("h2", {}, "Conversation privée"),
    h("p", {}, "Camra n'enregistre pas cette conversation : elle n'est ni écrite sur ce PC, ni synchronisée avec ton compte, et la mémoire n'est ni lue ni complétée. Elle disparaît quand tu fermes son onglet ou l'app."),
    h("p", { class: "muted" }, "Ce qui reste visible : tes messages sont envoyés au fournisseur du modèle, qui les reçoit pour te répondre. Il peut les garder selon ses propres règles, que Camra ne contrôle pas : n'écris rien que tu ne lui confierais pas. Les tokens sont décomptés comme d'habitude.")));
};

const _ensureSessionSt = ensureSession;
ensureSession = async function () {
  if (S.cur) return S.cur.id;
  const style = ctxStyle();
  if (!S.draft.private) {
    const id = await _ensureSessionSt();
    if (style) await updateSession(id, { style });
    return id;
  }
  const sum = await rpc("session.create", { cwd: "", model: S.draft.model, mode: "chat", private: true, style });     // ni projet, ni assistant, ni dossier
  S.sessions.set(sum.id, sum);
  if (S.draft.effort !== "default") await rpc("session.update", { id: sum.id, effort: S.draft.effort });
  S.draft.private = false;
  S.tabs.push(sum.id);
  await activate(sum.id);
  return sum.id;
};
const _activateSt = activate;
activate = async function (id) {
  if (id !== "new" && S.draft) S.draft.private = false;
  return _activateSt(id);
};
// l'onglet est le seul accès à la conversation : le fermer l'efface
const _closeTabSt = closeTab;
closeTab = async function (id) {
  if (isPrivate(id)) {
    if (!(await confirmDialog("Fermer la conversation privée ?", "Ses messages seront perdus, Camra n'en garde aucune copie.", "Fermer"))) return;
    try { await rpc("session.delete", { id }); } catch (e) { return toast(e.message, "err"); }
    S.sessions.delete(id);
  }
  return _closeTabSt(id);
};
persistTabs = function () {
  S.settings.openTabs = S.tabs.filter(id => !isPrivate(id));
  S.settings.activeTab = S.active === "new" || isPrivate(S.active) ? "" : S.active;
  rpc("settings.save", { openTabs: S.settings.openTabs, activeTab: S.settings.activeTab }).catch(() => {});
};
const _sessionMenuSt = sessionMenu;
sessionMenu = function (id, x, y) {
  if (!isPrivate(id)) return _sessionMenuSt(id, x, y);
  showMenu(x, y, [{ label: "Exporter", sub: exportItems(id) }, "-", { label: "Fermer", danger: true, run: () => closeTab(id) }]);
};
const _openShareSt = openShare;
openShare = function (...a) {
  if (S.cur?.private) return toast("Une conversation privée ne se partage pas. Pour en garder une copie : clic droit sur l'onglet, puis Exporter.", "err");
  return _openShareSt(...a);
};
COMMANDS.push({ n: "/private", d: "Nouvelle conversation privée, jamais enregistrée" }, { n: "/style", d: "Styles d'écriture" });
const _runCommandSt = runCommand;
runCommand = async function (cmd, arg) {
  if (cmd === "/private") return newPrivate();
  if (cmd === "/style") return openStyles();
  return _runCommandSt(cmd, arg);
};
const _initSt = init;
init = async function () {
  await _initSt();
  loadStyles();
};
