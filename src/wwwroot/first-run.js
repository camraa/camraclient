"use strict";
/* CAMRA Client — guide of the first launch: the account, a folder, a first try. Each step can be left, and the guide starts again where it stopped
   (settings.firstRun). It replaces the welcome window, which stays for an app whose key was removed later. */

const Guide = { close: null, step: "", link: "", code: "", url: "", busy: false, error: "", paste: false, folder: null };
const GUIDE_STEPS = [["key", "Compte"], ["folder", "Dossier"], ["try", "Premier essai"]];

/* what is worth asking first: something to read, something to make */
const FIRST_TRIES = [
  { id: "explain", icon: "🔎", title: "Découvrir ce dossier", sub: "Camra lit les fichiers et t'explique ce qu'ils font. Rien n'est modifié.",
    text: "Regarde les fichiers de ce dossier et explique-moi simplement, en quelques phrases, ce qu'il contient et à quoi il sert. Ne modifie rien." },
  { id: "page", icon: "🎨", title: "Créer une petite page web", sub: "Camra te demande ton accord avant d'écrire le fichier.",
    text: "Crée dans ce dossier un seul fichier, bienvenue.html : une jolie page web qui affiche l'heure en grand et me souhaite la bienvenue. Tout dans ce fichier, sans rien télécharger. Dis-moi ensuite comment l'ouvrir." },
];

const _showWelcome = showWelcome;
showWelcome = function () { S.settings.firstRun === "done" || !S.settings.firstRun && S.sessions.size ? _showWelcome() : openGuide("key"); };

/* at the start of the app: an unfinished guide goes on (an app already used has no guide to finish) */
function resumeGuide() {
  if (S.settings.hasKey && ["folder", "try"].includes(S.settings.firstRun)) openGuide(S.settings.firstRun);
}
const _initGuide = init;
init = async function () { await _initGuide(); resumeGuide(); };

function openGuide(step) {
  if (Guide.close) return;
  Object.assign(Guide, { step, link: "", error: "", busy: false, paste: false, folder: null });
  const box = h("div", { class: "dialog welcome first-run", role: "dialog", "aria-modal": "true", "aria-labelledby": "first-run-title", tabindex: "-1" });
  const ov = h("div", { class: "overlay" }, box);
  // Escape comes as a click made by the app (app2.js). A real click beside the window does nothing: it would be too easy to lose the guide.
  ov.addEventListener("mousedown", e => { if (e.target === ov && !e.isTrusted) leaveGuide(); });
  const before = document.activeElement;
  Guide.close = () => { Guide.close = null; ov.remove(); before?.isConnected && before.focus(); };
  $("#modal-root").append(ov);
  drawGuide();
  if (step !== "key") lookGuide(S.draft.cwd);
}

function cancelGuideLink() {
  if (!Guide.link) return;
  if (linkState?.id === Guide.link) { linkState = null; rpc("link.cancel").catch(() => {}); }
  Guide.link = "";
}
/* Without a key the guide comes back at the next start, like the welcome window did. With one, the customer has what is needed: not again. */
function leaveGuide() {
  cancelGuideLink();
  Guide.close?.();
  if (S.settings.hasKey) saveSettings({ firstRun: "done" });
}
function guideTo(step) {
  Object.assign(Guide, { step, error: "", busy: false });
  saveSettings({ firstRun: step });
  drawGuide();
}
async function lookGuide(path) {
  if (!path) return;
  const f = await rpc("welcome.look", { path }).catch(() => null);
  if (f && !Guide.folder) { Guide.folder = f; drawGuide(); }
}

/* ------------------------------------------------------------------ 1. the account */
async function guideLink() {
  Guide.busy = true; Guide.error = ""; drawGuide();
  try {
    const r = await rpc("link.start");
    if (!Guide.close) return void rpc("link.cancel").catch(() => {});   // left meanwhile
    Object.assign(Guide, { link: r.linkId, code: r.userCode || "", url: r.url });
    linkState = { id: r.linkId, close: () => {} };   // app.js takes the answer, then ours below
  } catch (e) { Guide.error = e.message; }
  Guide.busy = false; drawGuide();
}
on("link.status", d => {
  if (!Guide.link || d.linkId !== Guide.link) return;
  Guide.link = "";
  if (!Guide.close) return;
  d.status === "approved" ? guideTo("folder") : drawGuide();   // refused or too late: the message is a toast of app.js
});
async function guideKey(key) {
  if (!key.trim() || Guide.busy) return;
  Guide.busy = true; Guide.error = ""; drawGuide(key);
  try {
    await rpc("key.set", { key });
    S.settings = await rpc("settings.get");
    refreshAccount().then(() => Guide.step === "try" && Guide.close && drawGuide());
    loadModels();
    if (Guide.close) guideTo("folder");
  } catch (e) { Guide.busy = false; Guide.error = I18N.t("Clé refusée :") + " " + e.message; drawGuide(key); }
}
function guideAccount(typed) {
  if (Guide.link) return [
    h("p", {}, "Ton navigateur s'est ouvert sur camra.fr. Connecte-toi, vérifie que le code affiché est le même, puis choisis la clé API à utiliser dans l'application."),
    Guide.code ? h("div", { class: "link-code" }, Guide.code) : null,
    h("div", { class: "link-wait", role: "status" }, h("span", { class: "typing" }, h("i"), h("i"), h("i")), " En attente de la confirmation…"),
    h("div", { class: "btns" },
      h("button", { class: "btn", onclick: () => { cancelGuideLink(); drawGuide(); } }, "Retour"),
      h("button", { class: "btn", onclick: () => rpc("site.open", { path: Guide.url.replace(/^https?:\/\/[^/]+/, "") }).catch(e => toast(e.message, "err")) }, "Rouvrir la page"))];
  const field = h("input", { type: "password", id: "first-run-key", placeholder: "sk-…", autocomplete: "off", "aria-label": "Clé API", disabled: Guide.busy });
  field.value = typed || "";
  field.onkeydown = e => { if (e.key === "Enter") guideKey(field.value); };
  return [
    h("p", {}, "Relie l'application à ton compte camra.fr : elle utilise tes tokens et retrouve tes conversations sur tous tes appareils."),
    h("div", { class: "welcome-actions" },
      h("button", { class: "btn primary big", disabled: Guide.busy, onclick: guideLink }, "Se connecter avec camra.fr"),
      Guide.paste
        ? h("div", { class: "key-input" }, field, h("button", { class: "btn", disabled: Guide.busy, onclick: () => guideKey(field.value) }, Guide.busy ? "Vérification…" : "Valider"))
        : h("button", { class: "btn big", onclick: () => { Guide.paste = true; drawGuide(); $("#first-run-key")?.focus(); } }, "Coller une clé API")),
    h("p", { class: "first-run-note" }, h("span", {}, "Pas encore de compte ?"), " ", h("button", { class: "link", onclick: () => site("packs") }, "Le créer et choisir un pack ↗")),
    h("div", { class: "btns" }, h("button", { class: "btn ghost", onclick: leaveGuide }, "Plus tard"))];
}

/* ------------------------------------------------------------------ 2. the folder */
function guideUse(folder) {
  Guide.folder = folder;
  if (S.cur) newTab();
  S.draft.cwd = folder.path;
  saveSettings({ lastCwd: folder.path });
  if (S.view === "home") renderHome();
  guideTo("try");
}
async function guidePick(method) {
  if (Guide.busy) return;
  Guide.busy = true; Guide.error = "";
  try {
    if (method === "trial") return guideUse(await rpc("welcome.trial"));
    const path = await rpc("dialog.folder", { initial: S.draft.cwd || S.home });
    if (path) return guideUse(await rpc("welcome.look", { path }));
  } catch (e) { Guide.error = e.message; }
  finally { Guide.busy = false; }
  drawGuide();
}
const guideCard = (icon, title, sub, onclick) => h("button", { class: "first-run-card", onclick }, h("span", { class: "i", "aria-hidden": "true" }, icon), h("span", {}, h("b", {}, title), h("span", {}, sub)));
function guideFolder() {
  const last = S.draft.cwd;
  return [
    h("p", {}, "Choisis où Camra travaille. Il lit les fichiers de ce dossier, et te demande avant d'en modifier un ou de lancer une commande."),
    h("div", { class: "first-run-cards" },
      last ? guideCard("↩", baseName(last), last, () => guideUse(Guide.folder || { path: last, empty: false })) : null,
      guideCard("📁", "Choisir un dossier", "Un projet, des documents, du code…", () => guidePick("dialog")),
      guideCard("✨", "Créer un dossier d'essai", "Un dossier vide dans tes documents, pour découvrir sans risque", () => guidePick("trial"))),
    h("div", { class: "btns" }, h("button", { class: "btn ghost", onclick: () => { Guide.folder = null; guideTo("try"); } }, "Continuer sans dossier"))];
}

/* ------------------------------------------------------------------ 3. the first try */
async function guideTry(t) {
  Guide.close?.();
  await saveSettings({ firstRun: "done" });
  await activate("new");
  S.draft.mode = "agent";
  updateComposer();
  const ta = $("#input");
  ta.value = I18N.t(t.text); ta.dispatchEvent(new Event("input"));
  submit();
}
function guideFirst() {
  const b = findBalance(S.account), none = b && b.value <= 0, tries = S.draft.cwd ? FIRST_TRIES.filter(t => t.id !== "explain" || !Guide.folder?.empty) : [];
  return [
    S.draft.cwd ? h("p", { class: "first-run-where" }, "Dossier :", " ", h("code", { title: S.draft.cwd }, baseName(S.draft.cwd)), " ", h("button", { class: "link", onclick: () => guideTo("folder") }, "Changer")) : null,
    none
      ? h("div", { class: "first-run-empty" }, h("p", {}, "Ton solde est vide : il faut un pack de tokens pour poser une question."),
        h("div", { class: "btns" }, h("button", { class: "btn", onclick: async () => { await refreshAccount(); if (Guide.close) drawGuide(); } }, "Actualiser le solde"), h("button", { class: "btn primary", onclick: () => site("packs") }, "Acheter des tokens ↗")))
      : [h("div", { class: "first-run-cards" }, ...tries.map(t => guideCard(t.icon, t.title, t.sub, () => guideTry(t))),
        guideCard("💬", "Poser ma propre question", "Écris ce que tu veux dans le champ de saisie.", async () => { leaveGuide(); await activate("new"); $("#input")?.focus(); })),
        tries.length ? h("p", { class: "first-run-note" }, "Un essai est une vraie demande : il utilise des tokens de ton solde, en général quelques dizaines de milliers.") : null],
    h("div", { class: "btns" }, h("button", { class: "btn ghost", onclick: leaveGuide }, "Terminer"))];
}

/* ------------------------------------------------------------------ drawing */
function drawGuide(typed) {
  const box = $(".first-run");
  if (!box) return;
  const at = GUIDE_STEPS.findIndex(([id]) => id === Guide.step);
  const title = { key: "Bienvenue sur CAMRA", folder: "Choisis ton dossier de travail", try: "Fais ton premier essai" }[Guide.step];
  box.replaceChildren(
    h("ol", { class: "first-run-steps" }, ...GUIDE_STEPS.map(([, name], i) => h("li", { class: i < at ? "done" : i === at ? "now" : "", "aria-current": i === at ? "step" : null }, h("span", { class: "n" }, i < at ? "✓" : String(i + 1)), h("span", {}, name)))),
    h("h3", { id: "first-run-title" }, title),
    ...(Guide.step === "key" ? guideAccount(typed) : Guide.step === "folder" ? guideFolder() : guideFirst()).flat().filter(Boolean));
  if (Guide.error) box.querySelector(".btns").before(h("p", { class: "first-run-error", role: "alert" }, Guide.error));
  if (!box.contains(document.activeElement)) box.focus({ preventScroll: true });
}

/* the balance arrives after the window: the last step depends on it */
const _refreshAccountGuide = refreshAccount;
refreshAccount = async function () { await _refreshAccountGuide(); if (Guide.close && Guide.step === "try") drawGuide(); };

/* Settings > About: see the guide again */
const _renderSettingsGuide = window.renderSettings;
window.renderSettings = function () {
  _renderSettingsGuide();
  if (setPage === "about") $("#set-body .set-page .card")?.append(row("Premier lancement", "Revoir le guide : compte, dossier, premier essai", h("button", { class: "btn", onclick: () => openGuide(S.settings.hasKey ? "folder" : "key") }, "Revoir le guide")));
};
