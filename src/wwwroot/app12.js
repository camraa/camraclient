"use strict";
/* CAMRA Client — v0.17 : artifacts. Une page, une mini-app ou un dessin écrit par le modèle s'ouvre dans le panneau de droite.
   Le rendu est commun avec CAMRA Web (artifacts.js) ; le code ne tourne que dans artifact.html, un cadre isolé sans réseau
   ni accès à l'app (Program.cs bloque aussi toute navigation de ce cadre). */

const ART_TEXT = {
  html: "Page interactive", svg: "Dessin", open: "Ouvrir", writing: "Écriture… {X} ko", cut: "incomplet", preview: "Aperçu", code: "Code",
  version: "Version", reload: "Relancer", full: "Plein écran", close: "Fermer", copy: "Copier le code", save: "Télécharger", share: "Partager par lien",
  fix: "Demander la correction", error: "Erreur : {X}",
  failed: "L'aperçu ne s'est pas affiché. Le code reste disponible dans l'onglet Code.",
  fixText: "Corrige l'artifact « {X} ». {X}",
  // the AI and the data of an artifact, changes made by hand (artifact-edit.js)
  erase: "Effacer les données gardées",
  eraseAsk: "Effacer tout ce que cet artifact a gardé ? Il repartira de zéro.",
  dataOff: "Les données de cet artifact ne sont pas gardées pour le moment.",
  dataFailed: "Les dernières données de cet artifact n'ont pas pu être gardées.",
  aiAsk: "Cet artifact veut utiliser l'IA. Chaque réponse est payée avec tes tokens. L'autoriser pour {X} questions ?",
  aiNo: "Refuser",
  aiYes: "Autoriser",
  aiStop: "Arrêter",
  aiBusy: "L'IA répond à l'artifact…",
  aiUsed: "Réponses de l'IA : {X} · {X} tokens",
  aiBad: "Cette question ne peut pas être envoyée à l'IA.",
  aiRefused: "L'utilisateur n'a pas autorisé l'IA.",
  aiFailed: "L'IA n'a pas répondu.",
  edit: "Modifier",
  manual: "modifié à la main",
  editSave: "Enregistrer",
  editCancel: "Annuler",
  editLose: "Abandonner tes modifications ?",
  editFailed: "Tes modifications n'ont pas pu être enregistrées.",
  edStyle: "Style du texte",
  edText: "Texte",
  edTitle: "Titre",
  edSub: "Sous-titre",
  edSub2: "Petit titre",
  edBold: "Gras",
  edItalic: "Italique",
  edList: "Liste à puces",
  edNum: "Liste numérotée",
  edQuote: "Citation",
  edTable: "Insérer un tableau",
  edUndo: "Annuler la dernière action",
  edRedo: "Rétablir",
  edRow: "Ajouter une ligne",
  edDelRow: "Supprimer la ligne",
  edCol: "Ajouter une colonne",
  edDelCol: "Supprimer la colonne",
  edSheet: "Ajouter une feuille",
  edSheetN: "Feuille {X}",
  edCell: "Contenu de la cellule",
  edMore: "Afficher plus de lignes",
  edBlocks: "Graphiques gardés tels quels : {X}",
  edKept: "Bloc gardé tel quel",
  edChart: "Graphique gardé tel quel",
  edSlide: "Diapo {X}",
  edAddSlide: "Ajouter une diapo après",
  edDelSlide: "Supprimer la diapo",
  edDelSlideAsk: "Supprimer la diapo {X} ?",
  edUp: "Monter la diapo",
  edDown: "Descendre la diapo",
};
const lastAnswer = () => msgText(S.cur?.messages.filter(m => m && m.role === "assistant" && !m.error).pop()?.content);

const _renderRightPanel12 = renderRightPanel;
renderRightPanel = function () {
  if (rpTab === "artifact" && !CAMRA_ARTIFACTS.current()) return setRpTab("changes");   // tab remembered from the last start
  const on = rpTab === "artifact";
  $("#rp-art").hidden = !on;
  $("#rp-body").classList.toggle("hidden", on);
  _renderRightPanel12();
  if (on) $("#rightpanel").classList.add("wide");
};
const _toggleRightPanel12 = toggleRightPanel;
toggleRightPanel = async function (force) {
  const shown = !$("#rightpanel").classList.contains("hidden");
  if (shown && !force && CAMRA_ARTIFACTS.editing() && !(await CAMRA_ARTIFACTS.canLeave())) return;
  _toggleRightPanel12(force);
  if ($("#rightpanel").classList.contains("hidden")) CAMRA_ARTIFACTS.close();   // stops its code
};

// another conversation, or the home page: its artifact goes with it
let artSession = null;   // closed first: what it keeps is written under the conversation it belongs to
const artLeave = () => { if ((S.cur?.id || null) !== artSession) { CAMRA_ARTIFACTS.close(); artSession = S.cur?.id || null; } };
// a document being changed by hand is not dropped without asking
const artStays = async () => {
  if (!CAMRA_ARTIFACTS.editing()) return false;
  if (!(await CAMRA_ARTIFACTS.canLeave())) return true;
  CAMRA_ARTIFACTS.close();
  return false;
};
const _activate12 = activate;
activate = async function (id) { if (id !== S.active && await artStays()) return; return _activate12(id); };
const _closeTab12 = closeTab;
closeTab = async function (id) { if (id === S.active && await artStays()) return; return _closeTab12(id); };
const _renderTimeline12 = renderTimeline;
renderTimeline = function () { artLeave(); _renderTimeline12(); };
const _renderHome12 = renderHome;
renderHome = function () { artLeave(); _renderHome12(); };
on("turn.end", d => { if (S.cur && d.sessionId === S.cur.id && !d.error) CAMRA_ARTIFACTS.finished(lastAnswer()); });

const artKey = art => `camra.art.${artSession}.${art.id}`;
const artAsks = new Map();   // questions of an artifact being answered → where the text goes
on("artifact.delta", d => artAsks.get(d.ask)?.(d.text));

CAMRA_ARTIFACTS.attach({
  host: $("#rp-art"), src: "artifact.html",
  t: (k, v) => I18N.f(ART_TEXT[k], ...Object.values(v || {})),
  copy: text => { navigator.clipboard.writeText(text); toast("Copié", "ok"); },
  texts: () => (S.cur?.messages || []).filter(m => m && !m.error && !m.shell && (m.role === "assistant" || m.role === "user" && CAMRA_ARTIFACTS.isManual(msgText(m.content)))).map(m => msgText(m.content)),
  confirm: text => confirmDialog(text, "", "Continuer"),
  number: fmtNum,
  // kept on the account, the same in CAMRA Web; without an account, on this PC; for a private conversation, nowhere
  load: async art => S.cur?.private ? {} : S.settings.hasKey ? (await rpc("artifact.data", { conversation: artSession, ref: art.id })).data : JSON.parse(localStorage.getItem(artKey(art)) || "{}"),
  store: async (art, data) => {
    if (S.cur?.private) return;
    if (S.settings.hasKey) await rpc("artifact.data", { conversation: artSession, ref: art.id, data });
    else if (Object.keys(data).length) localStorage.setItem(artKey(art), JSON.stringify(data));
    else localStorage.removeItem(artKey(art));
  },
  ask: async (q, onText, signal) => {
    const ask = crypto.randomUUID();
    artAsks.set(ask, onText);
    signal.addEventListener("abort", () => rpc("artifact.stop", { ask }).catch(() => {}));
    try {
      const r = await rpc("artifact.ask", { ask, model: S.cur?.model || "", system: q.system, messages: q.messages });
      return { text: r.text, cost: Math.round(r.tokens * (Models.RATES[r.model] || 1)) };
    } catch (e) { throw new Error(I18N.t(e.message)); } finally { artAsks.delete(ask); }
  },
  ready: async () => S.settings.hasKey ? null : { text: I18N.t("Cet artifact utilise l'IA : connecte d'abord l'app à ton compte dans les réglages.") },
  onSave: async art => {
    const c = S.cur;
    if (!c || c.id !== artSession) throw new Error(I18N.t(ART_TEXT.editFailed));
    let r;
    try { r = await rpc("artifact.edit", { id: c.id, artifact: art }); } catch (e) { throw new Error(I18N.t(e.message)); }
    c.messages = [...c.messages.slice(0, r.index), r.message];
    if (S.cur === c) { renderTimeline(); scrollBottom(true); }
  },
  save: async (name, text) => { try { const p = await rpc("artifact.save", { name, text }); if (p) toast("Exporté : " + p, "ok"); } catch (e) { toast(e.message, "err"); } },
  onShare: art => openShare(art),
  onToggle: on => {
    $('#rp-tabs [data-tab="artifact"]').classList.toggle("hidden", !on);
    if (on) { $("#rightpanel").classList.remove("hidden"); setRpTab("artifact"); }
    else if (rpTab === "artifact") { $("#rightpanel").classList.add("hidden"); setRpTab("changes"); }
  },
  onFix: (art, error) => { const i = $("#input"); i.value = I18N.f(ART_TEXT.fixText, art.title, error); i.dispatchEvent(new Event("input", { bubbles: true })); i.focus(); },
});
