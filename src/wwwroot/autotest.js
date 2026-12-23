"use strict";
/* CAMRA Client — « Tester et corriger seul » : après une modification, CAMRA lance les tests du projet et l'agent corrige
   (AutoTest.cs). Ici : le résultat sous chaque lancement, /tests et le réglage. Textes traduits : i18n-autotest.js. */

function testState(t) {
  const text = t.state === "ok" ? "✓ Tests réussis" : t.state === "timeout" ? "Tests arrêtés : ils dépassent 10 minutes" :
    !t.auto ? "✗ Tests en échec" : t.fix > t.max ? I18N.f("✗ Tests toujours en échec après {X} corrections", t.max) : I18N.f("✗ Tests en échec : l'agent corrige ({X} sur {X})", t.fix, t.max);
  return h("div", { class: "test-state " + t.state }, h("b", {}, text),
    (t.edited || []).length ? h("span", {}, I18N.f("Tests modifiés pendant la correction, à relire : {X}", t.edited.join(", "))) : null);
}
const _appendMessageTests = appendMessage;
appendMessage = function (m, index, animate = true) {
  _appendMessageTests(m, index, animate);
  if (m && m.role === "tool" && m.tests) S.toolEls.get(m.tool_call_id)?.after(testState(m.tests));
};

async function openTests() {
  const cwd = curCwd();
  if (!cwd) return toast("Choisis d'abord un dossier de projet.", "err");
  let r;
  try { r = await rpc("tests.get", { cwd }); } catch (e) { return toast(e.message, "err"); }
  const cmd = h("input", { type: "text", class: "mono", spellcheck: "false", placeholder: r.detected || "npm test" });
  cmd.value = r.command;
  const on = h("input", { type: "checkbox" });
  on.checked = !r.off;
  const save = async () => {
    try { S.settings = await rpc("tests.save", { cwd, command: cmd.value.trim(), off: !on.checked }) || S.settings; close(); return true; }
    catch (e) { toast(e.message, "err"); return false; }
  };
  const close = modal(h("div", { class: "dialog", style: "width:min(560px,94vw)" },
    h("h3", {}, "Tests du projet"), h("p", { class: "raw" }, cwd),
    h("p", {}, "Quand l'agent a modifié du code, CAMRA lance cette commande. Si des tests échouent, l'agent corrige et CAMRA les relance, 3 corrections au plus."),
    S.settings.autoTest === false ? h("p", {}, "« Tester et corriger seul » est coupé dans Réglages → Préférences.") : null,
    h("div", { class: "field" }, h("label", {}, "Commande"), cmd,
      h("p", { class: "muted", style: "font-size:12px;margin-top:6px" }, r.detected ? I18N.f("Vide = commande détectée : {X}", r.detected) : "Aucun test détecté dans ce projet : écris la commande à lancer.")),
    h("label", { class: "chk" }, on, " Tester ce projet après chaque modification"),
    h("div", { class: "btns" },
      h("button", { class: "btn", style: "margin-right:auto", onclick: async () => {
        if (S.cur && S.running.has(S.cur.id)) return toast("Une réponse est déjà en cours.", "err");
        const command = cmd.value.trim() || r.detected;
        if (!command) return cmd.focus();
        if (!(await save())) return;
        if (S.view !== "chat" && S.view !== "home") closeSettings(true);
        if (ctxMode() !== "agent") await setMode("agent");
        const ta = $("#input");
        if (ta) { ta.value = I18N.f("Lance les tests du projet ({X}) et corrige ce qui échoue.", command); ta.focus(); ta.dispatchEvent(new Event("input")); }
      } }, "Corriger les tests maintenant"),
      h("button", { class: "btn", onclick: () => close() }, "Annuler"),
      h("button", { class: "btn primary", onclick: save }, "Enregistrer"))));
  setTimeout(() => cmd.focus(), 20);
}
COMMANDS.push({ n: "/tests", d: "Choisir comment tester ce projet, ou corriger ses tests" });
const _runCommandTests = runCommand;
runCommand = async function (cmd, arg) { return cmd === "/tests" ? openTests() : _runCommandTests(cmd, arg); };

const _prefExtrasTests = prefExtras;
prefExtras = function () {
  _prefExtrasTests();
  const last = $$("#set-body .set-page .card").at(-1);
  if (last) last.append(row("Tester et corriger seul", "Après une modification, CAMRA lance les tests du projet et l'agent corrige ce qui échoue. Commande de chaque projet : /tests", sw(S.settings.autoTest !== false, v => saveSettings({ autoTest: v }))));
};
