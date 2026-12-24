"use strict";
/* CAMRA Client — utilisation des logiciels du PC (Pc.cs, PcWindows.cs) : demandes d'autorisation et réglage.
   Comme pour le navigateur, une demande montre le vrai nom du bouton et du logiciel, pas ce que le modèle en dit. */

const PC_ASK = {
  start: "L'agent veut lancer ce logiciel et lire sa fenêtre :",
  read: "L'agent veut lire les fenêtres de ce logiciel :",
  click: "L'agent veut cliquer ici :",
  type: "L'agent veut écrire dans ce champ :",
  submit: "L'agent veut écrire dans ce champ et valider :",
  key: "L'agent veut presser cette touche :",
};
const _approvalCardPc = approvalCard;
approvalCard = function (d) {
  const b = d.browser;
  if (!b?.app) return _approvalCardPc(d);
  const decide = decision => { rpc("tool.approve", { id: d.sessionId, callId: d.callId, decision }); card.remove(); };
  const first = b.kind === "app";
  const card = h("div", { class: "approval" },
    h("div", { class: "h" }, h("span", {}, PC_ASK[b.action] || PC_ASK.read), " ", h("b", { class: "raw" }, b.host)),
    b.kind === "sensitive" ? h("p", { class: "ask-note warn" }, "Cette action peut envoyer, payer, supprimer ou changer un réglage. Vérifie-la dans la fenêtre du logiciel.") : null,
    first ? h("p", { class: "ask-note" }, "Ce que la fenêtre affiche est envoyé au modèle. Ferme d'abord ce qui doit rester privé.") : null,
    b.detail !== b.host ? h("pre", { class: "raw" }, b.detail) : null,
    h("div", { class: "btns" },
      h("button", { class: "btn primary", onclick: () => decide("allow") }, first ? "Autoriser la lecture" : "Autoriser"),
      d.once || b.kind === "sensitive" ? null : h("button", { class: "btn", title: I18N.t("Pour cette conversation. Envoyer, payer ou supprimer sera toujours demandé."), onclick: () => decide("always") }, first ? "Autoriser aussi les clics et la saisie" : "Toujours autoriser dans ce logiciel"),
      h("button", { class: "btn danger", onclick: () => decide("deny") }, "Refuser")));
  return card;
};

const _toolSummaryPc = toolSummary;
toolSummary = function (n, a) {
  if (n === "pc_open" || n === "pc_read") return a.app || "";
  if (n === "pc_click") return `[${a.ref}]`;
  if (n === "pc_type") return `[${a.ref}] ${a.text || ""}`;
  if (n === "pc_key") return a.keys || "";
  if (n === "pc_apps") return "";
  return _toolSummaryPc(n, a);
};

const _prefExtrasPc = prefExtras;
prefExtras = function () {
  _prefExtrasPc();
  const cards = $$("#set-body .set-page .card"), last = cards[cards.length - 1];
  if (!last || !S.settings.pcAvailable) return;
  last.append(row("Utiliser les logiciels du PC", "En mode Agent ou Travail, CAMRA peut lire les fenêtres de tes logiciels, cliquer et écrire dedans. Chaque logiciel demande ton accord, et Ctrl+Alt+Échap arrête tout. Les navigateurs, les terminaux et les gestionnaires de mots de passe sont exclus. Chaque action consomme des tokens.",
    sw(S.settings.pcControl, async v => { await saveSettings({ pcControl: v }); renderSettings(); })));
};
