"use strict";
/* Translations of the app (src/wwwroot/i18n*.js), without a browser: node --test tests/i18n/i18n.test.js */
const test = require("node:test"), assert = require("node:assert"), fs = require("node:fs"), path = require("node:path");
const dir = path.join(__dirname, "../../src/wwwroot");
const read = f => fs.readFileSync(path.join(dir, f), "utf8").replace('"use strict";', "");
const files = [...read("index.html").matchAll(/src="(i18n[^"]*\.js)"/g)].map(m => m[1]);
const LANGS = ["en", "es", "de", "pt", "it", "zh", "ru"];

const entries = [];
const label = { nodeType: 3, nodeValue: "Installer", parentElement: { closest: () => null } };
const doc = { documentElement: {}, body: label };
const I18N = new Function("document", "MutationObserver", "record", files.map(read).join("\n;")
  .replace("function add(dict, studied) {", "function add(dict, studied) { record(dict);") + "\n;return I18N;")(doc, class { observe() {} }, d => entries.push(...Object.entries(d)));

test("every file of translations is loaded by the page", () => {
  assert.deepEqual(fs.readdirSync(dir).filter(f => /^i18n.*\.js$/.test(f)).sort(), [...files].sort());
});

test("update and status bar texts are translated whole, in every language", () => {
  const seen = ["Téléchargement de la mise à jour… 100 %", "⬆ Mise à jour 0.20.1", "Version 0.20.1 disponible", "CAMRA GPT · Équilibré", "CAMRA GPT · Rapide", "CAMRA GPT · Approfondi", "Écrire ou mettre à jour la documentation (README, guide, doc d'API, runbook)", "Précis (large-v3-turbo), 575 Mo", "Aperçu — Claude Code",
    "Vérification impossible : Vérification des mises à jour impossible (camra.fr : HTTP 502 ; raw.githubusercontent.com : HTTP 404)."];
  for (const l of LANGS) {
    I18N.set(l);
    for (const s of seen) {
      assert.notEqual(I18N.tr(s), s, `${l}: ${s}`);
      assert.doesNotMatch(I18N.tr(s), /mise |jour|Équilibré|Approfondi$|Vérification/, `${l}: ${I18N.tr(s)}`);
    }
  }
  I18N.set("en");
  assert.equal(I18N.tr(seen[0]), "Downloading the update… 100%");
  assert.equal(I18N.tr(seen[1]), "⬆ Update 0.20.1");
});

test("a vague template never translates one word of a sentence", () => {
  I18N.set("en");
  for (const s of ["Rendez-vous à demain", "Un fichier posé sur le bureau", "Explique le C++ pas à pas", "La clé est invalide", "le chat dort"]) assert.equal(I18N.tr(s), s);
  assert.equal(I18N.tr("il y a 5 min"), "5 min ago");
  assert.equal(I18N.tr("3 sur 9"), "3 of 9");
});

test("each template is translated by its own entry, not by a vaguer one", () => {
  I18N.set("en");
  const wrong = [];
  for (const [key] of entries) {
    if (!key.includes("{X}") || /\{(?!X\})/.test(key)) continue;
    let i = 0;
    const vals = Array.from({ length: 9 }, (_, n) => String(n + 2));
    const want = I18N.f(key, ...vals).trim();
    const text = key.trim().replace(/\{X\}/g, () => vals[i++]);
    if (want !== text && I18N.tr(text).trim() !== want) wrong.push(`${text} => ${I18N.tr(text)} (expected ${want})`);
  }
  assert.deepEqual(wrong, []);
});

test("the entries of i18n-messages.js have the 7 languages, with the same values", () => {
  const dict = {};
  new Function("I18N", read("i18n-messages.js"))({ add: d => Object.assign(dict, d) });
  const count = s => s.split("{X}").length;
  for (const [k, v] of Object.entries(dict)) {
    assert.equal(v.length, 7, k);
    for (const t of v) assert.equal(count(t), count(k), `${k} => ${t}`);
  }
});

test("changing the language starts again from the French text", () => {
  I18N.set("en"); assert.equal(label.nodeValue, "Install");
  I18N.set("de"); assert.equal(label.nodeValue, "Installieren");
  I18N.set("fr"); assert.equal(label.nodeValue, "Installer");
});
