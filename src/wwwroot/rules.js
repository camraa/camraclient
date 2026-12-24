"use strict";
/* CAMRA Client — banc d'essai des règles YARA et Sigma, sur des fichiers choisis par l'utilisateur : ceux à détecter et des
   fichiers sains, pour voir aussi les fausses alertes. Tout tourne sur ce PC : YARA dans yara.js, Sigma dans Sigma.cs. */

const RULES = { kind: "yara", text: { yara: "", sigma: "" }, bad: { yara: [], sigma: [] }, good: { yara: [], sigma: [] } };   // gardé tant que l'app est ouverte
const RULE_LANG = { yara: "yara", yar: "yara", yarax: "yara", sigma: "sigma" };
const ruleKind = (lang, code) => RULE_LANG[(lang || "").toLowerCase()] || (/^ya?ml$/i.test(lang || "") && /^detection:/m.test(code) && /^logsource:/m.test(code) ? "sigma" : null);
const ruleBytes = b64 => { const s = atob(b64), a = new Uint8Array(s.length); for (let i = 0; i < s.length; i++) a[i] = s.charCodeAt(i); return a; };

/* { error } si la règle est fausse, sinon { warnings, files: { id: { hit, detail, error } } } */
async function testRules(kind, text, files, step) {
  const res = { warnings: [], files: {} };
  if (kind === "sigma") {
    const r = await rpc("detect.sigma", { text, ids: files.map(f => f.id) });
    if (r.error) return { error: I18N.t(r.error) };
    for (const f of r.files) {
      const detail = f.matches ? [I18N.f("Événements trouvés : {X} sur {X}", f.matches, f.events), ...f.shown.slice(0, 3).map(x => `${x.line} : ${x.text}`)] : [I18N.f("Événements lus : {X}", f.events)];
      if (f.events && !f.concerned) detail.push(I18N.f("Ce journal ne correspond pas à la source de la règle ({X}).", r.rules.map(x => x.source).join(", ")));
      else if (f.events && f.unknown === f.events) detail.push(I18N.t("Source du journal inconnue : la règle a été essayée quand même."));
      if (f.cut) detail.push(I18N.t("Journal très long : seul le début a été lu."));
      res.files[f.id] = { hit: f.matches > 0, detail, error: f.error };
    }
    return res;
  }
  const c = await YARA.compile(text);
  if (c.rule) return { error: c.rule.join("\n\n") };
  res.warnings = c.warnings;
  for (const [i, f] of files.entries()) {
    step(i + 1, files.length);
    try {
      const m = await YARA.scan(ruleBytes(await rpc("detect.bytes", { id: f.id })));
      res.files[f.id] = { hit: m.length > 0, detail: m.map(x => x.identifier + (x.patterns.some(p => p.matches.length) ? " : " + x.patterns.flatMap(p => p.matches.slice(0, 3).map(o => `${p.identifier} 0x${o.offset.toString(16)}`)).slice(0, 8).join(", ") : "")) };
    } catch (e) {
      res.files[f.id] = { error: e.message };
      if (/30 secondes/.test(e.message)) { const again = await YARA.compile(text); if (again.rule) throw e; }   // le worker a été arrêté
    }
  }
  return res;
}

function openRules(kind, with_) {
  if (kind) RULES.kind = kind;
  if (with_) {
    if (with_.text != null) RULES.text[RULES.kind] = with_.text;
    if (with_.bad?.length) RULES.bad[RULES.kind] = with_.bad;
  }
  const box = h("div", { class: "dialog mw" });
  let last = null, busy = false;                // last : résultat du dernier essai de ce texte
  const close = modal(box, () => { if (busy) YARA.stop("Essai arrêté."); });

  const report = () => {
    const k = RULES.kind, out = [];
    if (last.error) return I18N.t("Erreur de la règle :") + "\n" + last.error;
    for (const [list, name] of [[RULES.bad[k], "À détecter"], [RULES.good[k], "Fichiers sains"]])
      for (const f of list) { const r = last.files[f.id]; if (r) out.push(`${I18N.t(name)} · ${f.name} : ${r.error ? r.error : r.hit ? I18N.t("détecté") + " (" + r.detail[0] + ")" : I18N.t("non détecté")}`); }
    return out.join("\n");
  };

  function draw() {
    const k = RULES.kind;
    const ta = h("textarea", { class: "rl-text", spellcheck: "false", "aria-label": "Règle", placeholder: k === "yara" ? "rule exemple { strings: $a = \"texte\" condition: $a }" : "title: …\nlogsource:\n  product: windows\n  category: process_creation\ndetection:\n  selection:\n    CommandLine|contains: ' -enc '\n  condition: selection" });
    ta.value = RULES.text[k];
    ta.oninput = () => { RULES.text[k] = ta.value; if (last) { last = null; state.replaceChildren(); state.className = "rl-state"; cols.replaceChildren(col("bad"), col("good")); fix.disabled = true; } };
    ta.onkeydown = e => { if (e.key === "Enter" && e.ctrlKey) { e.preventDefault(); run(); } };

    const col = side => {
      const list = RULES[side][k], bad = side === "bad";
      const add = async folder => {
        try { const r = await rpc("detect.pick", { folder }); if (!r) return; list.push(...r.filter(f => !list.some(x => x.path === f.path))); last = null; draw(); } catch (e) { toast(e.message, "err"); }
      };
      return h("div", { class: "rl-col" }, h("b", {}, bad ? "À détecter" : "Fichiers sains"),
        h("p", { class: "muted" }, k === "yara" ? (bad ? "La règle doit réagir sur chacun." : "Des fichiers ordinaires : la règle ne doit réagir sur aucun.") : (bad ? "Journaux qui contiennent l'attaque." : "Journaux d'un PC normal : la règle ne doit pas réagir.")),
        h("div", { class: "rl-files" }, ...list.map(f => {
          const r = last?.files?.[f.id];
          return h("div", { class: "rl-file" }, r ? h("span", { class: r.error ? "ko" : r.hit === bad ? "ok" : "ko" }, r.error ? "!" : r.hit === bad ? "✓" : "✗") : null,
            h("div", { class: "n" }, h("span", { class: "raw", title: f.path }, f.name),
              r ? h("small", {}, r.error || (r.hit ? (bad ? "détecté" : "fausse alerte") : (bad ? "non détecté" : "rien, comme prévu"))) : null,
              ...(r?.detail || []).map(d => h("small", { class: "raw" }, d))),
            h("button", { title: "Retirer", "aria-label": "Retirer", onclick: () => { list.splice(list.indexOf(f), 1); draw(); } }, "✕"));
        })),
        h("button", { class: "btn sm", onclick: () => add(false) }, "+ Fichiers"), " ", h("button", { class: "btn sm", onclick: () => add(true) }, "+ Dossier"));
    };

    async function run() {
      const files = [...RULES.bad[k], ...RULES.good[k]];
      if (busy) return;
      if (!ta.value.trim()) return ta.focus();
      busy = go.disabled = true;
      state.className = "rl-state";
      state.replaceChildren("Essai en cours…");
      try { last = await testRules(k, ta.value, files, (i, n) => state.replaceChildren(I18N.f("Fichier {X} sur {X}…", i, n))); }
      catch (e) { last = null; state.className = "rl-state ko"; state.replaceChildren(e.message); }
      busy = go.disabled = false;
      if (!last || !box.isConnected) return;
      cols.replaceChildren(col("bad"), col("good"));
      verdict();
    }
    function verdict() {
      const n = side => RULES[side][k].filter(f => last.files?.[f.id]?.hit).length, bad = RULES.bad[k].length, good = RULES.good[k].length;
      const errors = last.files && Object.values(last.files).some(r => r.error);
      const right = !last.error && !errors && n("bad") === bad && n("good") === 0;
      state.className = "rl-state " + (right ? "ok" : "ko");
      state.replaceChildren(last.error ? h("b", {}, "La règle contient une erreur.") : !bad && !good ? h("b", {}, "✓ La règle est correcte. Ajoute des fichiers pour l'essayer.") :
        h("b", {}, I18N.f("Détectés : {X} sur {X} · Fausses alertes : {X} sur {X}", n("bad"), bad, n("good"), good)),
        last.error ? h("pre", { class: "raw" }, last.error) : "",
        last.warnings?.length ? h("details", {}, h("summary", {}, "Conseils du moteur YARA"), h("pre", { class: "raw" }, last.warnings.slice(0, 10).join("\n\n"))) : "",
        right && bad && !good ? h("p", { class: "muted", style: "margin:4px 0 0" }, "Ajoute des fichiers sains pour vérifier qu'elle ne réagit pas partout.") : "");
      fix.disabled = right;
    }

    const lang = k === "yara" ? "YARA" : "Sigma";
    const go = h("button", { class: "btn primary", onclick: run }, "Tester");
    const fix = h("button", { class: "btn", disabled: true, onclick: () => {
      close();
      mwAsk(I18N.f("Corrige cette règle {X} de détection. Rends la règle complète dans un seul bloc de code, puis une phrase sur ce que tu as changé.", lang) + "\n\n```" + k + "\n" + ta.value.trim() + "\n```" + mwData(I18N.t("Résultat de l'essai :") + "\n" + report()));
    } }, "Corriger avec Camra");
    const state = h("div", { class: "rl-state", role: "status" });
    const cols = h("div", { class: "rl-cols" }, col("bad"), col("good"));
    box.replaceChildren(h("h3", {}, "Règles de détection"), h("p", {}, "Écris une règle, puis essaie-la sur tes fichiers. Ils sont lus sur ce PC, jamais lancés ni envoyés."),
      h("div", { class: "mw-body" },
        h("div", { class: "rl-tabs", role: "tablist" }, ...["yara", "sigma"].map(x => h("button", { role: "tab", "aria-selected": String(x === k), onclick: () => { if (busy) return; RULES.kind = x; last = null; draw(); } }, x === "yara" ? "YARA · fichiers" : "Sigma · journaux"))),
        ta, cols, state),
      h("div", { class: "btns" },
        h("button", { class: "btn", style: "margin-right:auto", onclick: () => close() }, "Fermer"),
        h("button", { class: "btn", onclick: async () => {
          const need = await promptDialog(I18N.f("Écrire une règle {X} avec Camra", lang), "Décris ce que la règle doit détecter. Un seul message sera préparé, à relire avant l'envoi.", "", true);
          if (!need || !need.trim()) return;
          close();
          mwAsk(I18N.f("Écris une règle {X} de détection, précise, avec peu de fausses alertes. Rends la règle complète dans un seul bloc de code marqué « {X} », puis explique-la en trois phrases.", lang, k) + "\n\n" + I18N.t("À détecter :") + " " + need.trim());
        } }, "Écrire avec Camra"), fix,
        h("button", { class: "btn", onclick: async () => { if (!ta.value.trim()) return ta.focus(); try { if (await rpc("detect.save", { text: ta.value, kind: k })) toast("Règle enregistrée ✓", "ok"); } catch (e) { toast(e.message, "err"); } } }, "Enregistrer"), go));
    if (last) verdict();
  }
  draw();
}

/* « Tester » sur les règles écrites dans une réponse */
document.addEventListener("click", e => {
  const b = e.target.closest("[data-rule]");
  if (b) openRules(b.dataset.rule, { text: b.closest(".codeblock").querySelector("code").innerText });
});
const _mdBodyRules = mdBody;
mdBody = function (body, text, writing) {
  const r = _mdBodyRules(body, text, writing);
  if (!writing) for (const cb of $$(".codeblock", body)) {
    const kind = ruleKind($(".cb-head span", cb)?.textContent, $("code", cb).textContent);
    if (kind) $(".cb-head", cb).insertBefore(h("button", { "data-rule": kind, style: "margin-left:auto;margin-right:8px" }, "Tester la règle"), $("[data-copy]", cb));
  }
  return r;
};

COMMANDS.push({ n: "/regles", d: "Écrire et tester des règles de détection YARA et Sigma" });
const _runCommandRules = runCommand;
runCommand = async function (cmd, arg) { return cmd === "/regles" ? openRules() : _runCommandRules(cmd, arg); };
