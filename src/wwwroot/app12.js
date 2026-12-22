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
toggleRightPanel = function (force) {
  _toggleRightPanel12(force);
  if ($("#rightpanel").classList.contains("hidden")) CAMRA_ARTIFACTS.close();   // stops its code
};

// another conversation, or the home page: its artifact goes with it
let artSession = null;
const artLeave = () => { if ((S.cur?.id || null) !== artSession) { artSession = S.cur?.id || null; CAMRA_ARTIFACTS.close(); } };
const _renderTimeline12 = renderTimeline;
renderTimeline = function () { artLeave(); _renderTimeline12(); };
const _renderHome12 = renderHome;
renderHome = function () { artLeave(); _renderHome12(); };
on("turn.end", d => { if (S.cur && d.sessionId === S.cur.id && !d.error) CAMRA_ARTIFACTS.finished(lastAnswer()); });

CAMRA_ARTIFACTS.attach({
  host: $("#rp-art"), src: "artifact.html",
  t: (k, v) => I18N.f(ART_TEXT[k], ...Object.values(v || {})),
  copy: text => { navigator.clipboard.writeText(text); toast("Copié", "ok"); },
  texts: () => (S.cur?.messages || []).filter(m => m && m.role === "assistant" && !m.error).map(m => msgText(m.content)),
  save: async (name, text) => { try { const p = await rpc("artifact.save", { name, text }); if (p) toast("Exporté : " + p, "ok"); } catch (e) { toast(e.message, "err"); } },
  onShare: art => openShare(art),
  onToggle: on => {
    $('#rp-tabs [data-tab="artifact"]').classList.toggle("hidden", !on);
    if (on) { $("#rightpanel").classList.remove("hidden"); setRpTab("artifact"); }
    else if (rpTab === "artifact") { $("#rightpanel").classList.add("hidden"); setRpTab("changes"); }
  },
  onFix: (art, error) => { const i = $("#input"); i.value = I18N.f(ART_TEXT.fixText, art.title, error); i.dispatchEvent(new Event("input", { bubbles: true })); i.focus(); },
});
