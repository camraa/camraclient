"use strict";
/* CAMRA Client — plafond de dépense (Budget.cs) : le choix du montant, partagé par /goal, /swarm et les réglages. Textes traduits : i18n-budget.js. */
const CAP_MIN = 0.5;   // millions, like Budget.Min
const capTyped = n => n ? (n / 1e6).toLocaleString(I18N.locale, { maximumFractionDigits: 6, useGrouping: false }) : "";   // as the person writes it: 2,5
const capNum = n => (n / 1e6).toLocaleString(I18N.locale, { maximumFractionDigits: 2 }) + " M";

/* Amounts in tokens of the balance, 0 = no limit. changed(amount) is only called with an amount that can be used. */
function capPicker(value, changed) {
  const known = [0, 1e6, 3e6, 10e6, 30e6], other = h("input", { type: "text", inputmode: "decimal", class: "cap-other", "aria-label": I18N.t("Montant en millions de tokens") }), unit = h("span", { class: "muted" }, "millions de tokens");
  const pick = sel(known.includes(value) ? String(value) : "other", [...known.map(n => [String(n), n ? I18N.f("{X} tokens", capNum(n)) : "Aucun plafond"]), ["other", "Autre montant…"]], v => {
    show();
    if (v === "other") return other.focus();
    changed(value = +v);
  });
  const show = () => [other, unit].forEach(e => e.classList.toggle("hidden", pick.value !== "other"));
  other.value = capTyped(value);
  other.onchange = () => {
    const n = parseFloat(other.value.replace(",", "."));
    if (!(n >= CAP_MIN && n <= 10000)) { other.value = capTyped(value); return toast(I18N.f("Le plafond doit être d'au moins {X} tokens.", capNum(CAP_MIN * 1e6)), "err"); }
    changed(value = Math.round(n * 1e6));
  };
  show();
  return h("div", { class: "cap-pick" }, pick, other, unit);
}

/* In a dialog that starts a job: the last choice comes back. */
function capField(key, changed) {
  const name = "camra.cap." + key;
  let value = Math.max(0, +localStorage.getItem(name) || 0);
  const el = guidedField("Plafond de dépense", capPicker(value, v => { value = v; localStorage.setItem(name, v); changed(); }));
  return { el, get value() { return value; }, of: tokens => value ? Math.min(value, tokens) : tokens };
}

/* What a job has spent so far, for its bar. */
const capSpent = g => !g.spent ? "" : g.cap ? I18N.f("≈ {X} tokens dépensés sur {X}", capNum(g.spent), capNum(g.cap)) : I18N.f("≈ {X} tokens dépensés", capNum(g.spent));

/* settings, page Context */
function budgetSettings(row) {
  const st = S.settings;
  return h("div", { class: "card cap-card" },
    row("Plafond par message", "L'agent s'arrête avant de dépenser plus pour une seule demande, et te propose de continuer. /goal et /swarm ont leur propre plafond, à choisir au lancement.", capPicker(st.messageCap || 0, v => saveSettings({ messageCap: v }))));
}
const summaryLevels = [["35000", "Tôt : le moins cher"], ["60000", "Équilibré (conseillé)"], ["100000", "Plus tard : plus de détails"], ["0", "Le plus tard possible : le plus cher"]];
