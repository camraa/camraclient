"use strict";
/* CAMRA Client — parcours guidés (Guided.cs) : reproduire un bug par un test puis le corriger, traduire du code en comparant
   les deux versions. Le coût estimé et le solde sont affichés avant de lancer. Textes traduits : i18n-guided.js. */

/* ------------------------------------------------------------------ result of each check, under its tool */
function guidedState(g) {
  const bug = g.kind === "bug", over = !!g.over || g.try >= g.max;
  const text = {
    reproduced: "✓ Bug reproduit : le test échoue comme prévu",
    passes: I18N.f("Le test passe : bug pas encore reproduit (essai {X} sur {X})", g.try, g.max),
    other: I18N.f("Le test échoue pour une autre raison (essai {X} sur {X})", g.try, g.max),
    timeout: I18N.f("Le test ne se termine pas (essai {X} sur {X})", g.try, g.max),
    fixed: "✓ Bug corrigé : le test qui échouait passe maintenant",
    broken: g.over ? I18N.f("✗ Bug toujours là après {X} corrections", g.max) : I18N.f("✗ Bug toujours là : l'agent corrige ({X} sur {X})", g.try, g.max),
    changed: "✗ Le test qui prouve le bug a été modifié : il ne compte plus",
    same: I18N.f("✓ Même réponse sur les {X} cas", g.total),
    differ: I18N.f("✗ {X} cas identiques sur {X}", g.ok, g.total),
    none: "Traduction pas encore comparée à l'original",
    invalid: bug ? "Test non lancé" : "Comparaison impossible",
  }[g.state] || g.state;
  const good = ["reproduced", "fixed", "same"].includes(g.state);
  return h("div", { class: "test-state guided-state " + (good ? "ok" : "fail") }, h("b", {}, text),
    g.proof ? h("code", {}, g.proof) : null,
    g.why ? h("span", { class: "raw" }, g.why) : null,
    g.edited ? h("span", {}, I18N.f("Fichiers : {X}", g.edited.join(", "))) : null,
    g.dropped ? h("span", { class: "warn" }, I18N.f("Cas retirés alors qu'ils différaient, à vérifier : {X}", g.dropped.join(", "))) : null,
    !bug && over && !good ? h("span", {}, "Nombre d'essais atteint") : null,
    g.diffs ? h("details", {}, h("summary", {}, "Voir les différences"), h("table", {},
      h("thead", {}, h("tr", {}, ["Cas", "Original", "Traduction"].map(t => h("th", {}, t)))),
      h("tbody", {}, g.diffs.map(d => h("tr", { class: "raw" }, h("td", {}, d.name, d.input ? h("pre", {}, d.input) : null), h("td", {}, h("pre", {}, d.original)), h("td", {}, h("pre", {}, d.translated))))))) : null);
}
const _appendMessageGuided = appendMessage;
appendMessage = function (m, index, animate = true) {
  _appendMessageGuided(m, index, animate);
  if (m && m.role === "tool" && m.guided) S.toolEls.get(m.tool_call_id)?.after(guidedState(m.guided));
};

/* the commands and the cases, as they will run */
const guidedText = (name, a) => name === "check_bug_test" ? a.command || "" : `${a.original || ""}\n${a.translated || ""}` + ((a.cases || []).length ? "\n\n" + a.cases.map(c => `• ${c.name || ""} : ${[...(c.args || []), c.input || ""].filter(Boolean).join(" ")}`).join("\n") : "");
const _toolSummaryGuided = toolSummary;
toolSummary = function (n, a) { return n === "check_bug_test" ? a.command || "" : n === "compare_versions" ? [a.original, a.translated].filter(Boolean).join(" ⇄ ") : _toolSummaryGuided(n, a); };
const _toolDetailGuided = toolDetail;
toolDetail = function (n, a) { return n === "compare_versions" ? guidedText(n, a) : _toolDetailGuided(n, a); };
const _approvalCardGuided = approvalCard;
approvalCard = function (d) {
  if (d.name !== "check_bug_test" && d.name !== "compare_versions") return _approvalCardGuided(d);
  const card = _approvalCardGuided({ ...d, name: "run_command", args: { command: guidedText(d.name, d.args) }, rules: [] });
  card.querySelector(".h").textContent = d.name === "check_bug_test" ? "CAMRA veut lancer le test qui reproduit le bug :" : "CAMRA veut lancer les deux programmes sur ces cas, pour les comparer :";
  return card;
};

/* ------------------------------------------------------------------ where the job is, above the conversation */
const guidedOf = id => S.sessions.get(id)?.guided;
function renderGuided() {
  let bar = $("#guided-bar");
  if (!bar) $("#chat").prepend(bar = h("div", { id: "guided-bar", class: "hidden" }));
  const id = S.cur?.id, g = id && guidedOf(id);
  bar.classList.toggle("hidden", !g);
  if (!g) return bar.replaceChildren();
  const bug = g.kind === "bug", done = g.phase === "done", fixing = g.phase === "fix" || done;
  const steps = bug ? [["Reproduire", fixing, !fixing], ["Corriger", done, fixing && !done]] : [["Traduire et comparer", done, !done]];
  const quit = h("button", { class: "btn sm", title: "La conversation continue normalement, sans test ni verrou" }, "Quitter le parcours");
  quit.disabled = S.running.has(id);
  quit.onclick = async () => { try { await rpc("guided.stop", { id }); } catch (e) { toast(e.message, "err"); } };
  bar.replaceChildren(h("b", {}, bug ? "Reproduire un bug" : "Traduire du code"),
    bug ? "" : h("span", { class: "raw what" }, `${g.source} → ${g.target}`),
    ...steps.map(([label, ok, on]) => h("span", { class: "step" + (ok ? " ok" : on ? " on" : "") }, (ok ? "✓ " : "") + I18N.t(label))),
    h("span", { class: "spacer" }),
    g.calls ? h("span", { class: "muted" }, g.calls === 1 ? I18N.f("1 appel au modèle sur {X}", g.max) : I18N.f("{X} appels au modèle sur {X}", g.calls, g.max)) : "", quit);
}
on("guided.state", d => { const s = S.sessions.get(d.sessionId); if (s) s.guided = d.guided; if (S.cur?.id === d.sessionId) renderGuided(); });
// the summary has no count of calls: it is only kept while the answer is being written
on("session.updated", s => { if (S.cur?.id === s.id) renderGuided(); });
for (const ev of ["turn.start", "turn.end"]) on(ev, d => { if (S.cur?.id === d.sessionId) renderGuided(); });
const _renderTimelineGuided = renderTimeline;
renderTimeline = function () { _renderTimelineGuided(); renderGuided(); };

/* ------------------------------------------------------------------ dialogs */
const guidedField = (label, el) => h("div", { class: "field" }, h("label", {}, label), el);
const guidedTokens = n => fmtNum(Math.round(n / 10000) * 10000);

/* Checks that a job can start here, and returns its folder. */
function guidedFolder() {
  if (!S.settings.hasKey) return void showWelcome();
  if (S.cur && S.running.has(S.cur.id)) return void toast("Une réponse est en cours.", "err");
  const s = S.cur && S.sessions.get(S.cur.id);
  if (s && (s.private || s.work)) return void toast("Pas dans une conversation privée ni en mode Travail : ouvre une nouvelle conversation.", "err");
  if (!curCwd()) return void toast("Choisis d'abord un dossier de projet.", "err");
  return curCwd();
}

/* The common part: price, balance, warnings and start. ask() → {job, text} or null when something is missing. */
function guidedDialog(title, intro, fields, first, kind, query, ask) {
  const cwd = curCwd(), model = ctxModel(), rate = Models.RATES[model] || 4.2;
  const images = kind === "bug" ? S.attachments.filter(a => a.image).map(a => a.image) : [];
  const cost = h("div", { class: "guided-cost" }), warn = h("div", { class: "guided-warn" }), go = h("button", { class: "btn primary", disabled: true }, "Lancer");
  let price = null, balance = null, asked = 0, timer = 0, info = {};
  const draw = () => {
    const e = price && { low: price.low * rate, high: price.high * rate, max: price.max * rate };
    cost.replaceChildren(...(e ? [h("b", {}, I18N.f("Environ {X} à {X} tokens de ton solde", guidedTokens(e.low), guidedTokens(e.high))),
      h("span", { class: "muted" }, I18N.f("Au plus {X}, l'agent s'arrête après {X} appels au modèle.", guidedTokens(e.max), price.calls)),
      balance != null ? h("span", { class: "muted" }, I18N.f("Il te reste {X} tokens.", fmtNum(balance))) : ""] : [h("span", { class: "muted" }, info.error || "Le coût estimé s'affiche ici.")]));
    const short = e && balance != null && balance < e.low, tight = e && balance != null && !short && balance < e.high;
    warn.replaceChildren(...[
      short && h("p", { class: "bad" }, h("span", {}, "Ton solde ne suffit pas."), " ", h("button", { class: "btn sm", onclick: () => site("packs") }, "Acheter des tokens ↗")),
      tight && h("p", {}, "Ton solde peut s'arrêter en cours de route."),
      info.missing && h("p", {}, I18N.f("Introuvable sur ce PC : {X}. Installe-le avant, sinon la traduction ne pourra pas être testée.", info.missing)),
      price?.big && h("p", {}, "C'est beaucoup de code pour une seule fois : traduis plutôt un fichier ou un module à la fois."),
    ].filter(Boolean));
    go.disabled = !e || !!short;   // never started without its price
  };
  const refresh = async () => {
    const n = ++asked, q = query();
    price = null; info = {};
    if (q) try {
      const r = await rpc("guided.info", { id: S.cur?.id || "", cwd, model, kind, ...q });
      if (n !== asked) return;
      info = { missing: r.missing }; price = r.estimate;
    } catch (e) { if (n !== asked) return; info = { error: e.message }; }
    draw();
  };
  const later = () => { go.disabled = true; clearTimeout(timer); timer = setTimeout(refresh, 400); };
  go.onclick = async () => {
    const a = ask();
    if (!a) return;
    go.disabled = true;
    let id;
    try {
      id = await ensureSession();
      S.running.add(id); updateComposer(); renderTabs();
      await rpc("guided.start", { id, ...a, images });
    } catch (e) {
      if (id) { S.running.delete(id); updateComposer(); renderTabs(); }
      go.disabled = false;
      return toast(e.message, "err");
    }
    if (kind === "bug") { S.attachments = []; renderAttachments(); }
    close();
  };
  const close = modal(h("div", { class: "dialog guided-dialog" }, h("h3", {}, title), h("p", {}, intro), ...fields, cost, warn,
    h("div", { class: "btns" }, h("button", { class: "btn", onclick: () => close() }, "Annuler"), go)));
  setTimeout(() => first.focus(), 20);
  draw(); refresh();
  rpc("account.get").then(a => { const b = findBalance(a); if (b) { balance = Math.max(0, b.value); draw(); } }).catch(() => { });
  return later;
}

function openBug(text) {
  if (!guidedFolder()) return;
  const ta = $("#input");
  const box = h("textarea", { rows: "6", placeholder: "Ce que tu fais, ce qui se passe, ce qui devrait se passer. Colle le message d'erreur si tu en as un." });
  box.value = text || (ta ? ta.value.trim() : "");
  const files = S.attachments.filter(a => a.text != null);
  guidedDialog("Reproduire un bug", "L'agent écrit d'abord un test qui échoue à cause du bug. Il ne touche au programme qu'ensuite, jusqu'à ce que ce test passe.",
    [guidedField("Le bug", box), S.attachments.length ? h("p", { class: "muted" }, I18N.f("{X} fichier(s) ou photo(s) joint(s)", S.attachments.length)) : null].filter(Boolean), box, "bug", () => ({}), () => {
      const bug = box.value.trim();
      if (!bug) { box.focus(); toast("Décris le bug.", "err"); return null; }
      if (ta) { ta.value = ""; ta.dispatchEvent(new Event("input")); }
      return { job: { kind: "bug" }, text: I18N.t("Reproduis ce bug par un test, puis corrige-le :") + "\n\n" + bug + files.map(f => `\n\nFichier joint : ${f.path || f.name}\n\`\`\`\n${f.text}\n\`\`\``).join("") };
    });
}

function openTranslate(from) {
  const cwd = guidedFolder();
  if (!cwd) return;
  const list = h("datalist", { id: "guided-files" }), langs = h("datalist", { id: "guided-langs" });
  const source = h("input", { type: "text", class: "mono", list: "guided-files", spellcheck: "false", placeholder: "src/calcul.cpp" });
  const target = h("input", { type: "text", list: "guided-langs", placeholder: "Rust", maxlength: "60" });
  const dest = h("input", { type: "text", class: "mono", spellcheck: "false" });
  const note = h("input", { type: "text", maxlength: "2000", placeholder: "Ex. : sans bibliothèque externe" });
  source.value = from || "";
  let own = false, n = 0;
  const suggest = () => {
    if (own) return;
    const name = source.value.trim().replace(/[\\/]+$/, "").split(/[\\/]/).pop().replace(/\.\w+$/, ""), lang = target.value.trim().toLowerCase().replace("c++", "cpp").replace("c#", "csharp").replace(/[^a-z0-9]+/g, "-");
    dest.value = name && lang ? `${name}-${lang}` : "";
  };
  const files = async () => {
    const k = ++n, found = await rpc("files.list", { cwd, query: source.value.trim() }).catch(() => []) || [];
    if (k === n) list.replaceChildren(...[...new Set(found.flatMap(f => f.includes("/") ? [f, f.replace(/\/[^/]*$/, "")] : [f]))].slice(0, 40).map(f => h("option", { value: f })));
  };
  const later = guidedDialog("Traduire du code", "L'agent traduit, puis CAMRA lance les deux versions sur les mêmes cas et compare leurs réponses. L'original n'est jamais modifié.",
    [guidedField("Fichier ou dossier à traduire", source), h("div", { class: "field-row" }, guidedField("Vers", target), guidedField("Dossier de la traduction", dest)), guidedField("Consignes (facultatif)", note), list, langs], source, "translate",
    () => source.value.trim() ? { source: source.value.trim(), target: target.value.trim() } : null, () => {
      for (const el of [source, target, dest]) if (!el.value.trim()) { el.focus(); toast("Remplis ce champ.", "err"); return null; }
      const job = { kind: "translate", source: source.value.trim(), target: target.value.trim(), dest: dest.value.trim() };
      return { job, text: I18N.f("Traduis « {X} » vers {X}, dans « {X} », puis compare les deux versions.", job.source, job.target, job.dest) + (note.value.trim() ? "\n\n" + note.value.trim() : "") };
    });
  source.oninput = () => { suggest(); files(); later(); };
  target.oninput = () => { suggest(); later(); };
  dest.oninput = () => { own = !!dest.value.trim(); };
  files();
  rpc("guided.info", { cwd, kind: "translate" }).then(r => langs.replaceChildren(...(r?.languages || []).map(l => h("option", { value: l })))).catch(() => { });
}

COMMANDS.push(
  { n: "/bug", d: "Décrire un bug : l'agent le reproduit par un test, puis le corrige" },
  { n: "/traduire", d: "Traduire du code dans un autre langage, avec des tests qui comparent les deux" });
const _runCommandGuided = runCommand;
runCommand = async function (cmd, arg) { return cmd === "/bug" ? openBug(arg) : cmd === "/traduire" ? openTranslate(arg) : _runCommandGuided(cmd, arg); };

/* browser preview (outside the app) */
const _mockCallGuided = Mock.call;
Mock.call = async function (m, p) {
  if (m === "guided.info") return { languages: ["Rust", "Go", "C++", "Python"], missing: p.target === "Go" ? "go" : "", estimate: p.kind === "bug" ? { low: 315000, high: 1170000, max: 2125000, calls: 30, big: false } : p.source ? { low: 420000, high: 1500000, max: 3100000, calls: 40, big: false } : null };
  if (m === "guided.stop") { this.sessions[p.id].guided = null; dispatch({ event: "session.updated", data: this.sessions[p.id] }); return true; }
  if (m !== "guided.start") return _mockCallGuided.call(this, m, p);
  const s = this.sessions[p.id], bug = p.job.kind === "bug", id = s.id;
  const push = message => { s.messages.push(message); dispatch({ event: "msg.append", data: { sessionId: id, index: s.messages.length - 1, message } }); };
  const step = (n, name, args, content, guided) => { push({ role: "assistant", content: "", model: s.model, tool_calls: [{ id: "g" + n, type: "function", function: { name, arguments: JSON.stringify(args) } }] }); push({ role: "tool", tool_call_id: "g" + n, name, content, guided: guided && { kind: p.job.kind, ...guided } }); };
  const state = (phase, calls) => dispatch({ event: "guided.state", data: { sessionId: id, guided: s.guided = { ...p.job, phase, calls, max: bug ? 30 : 40 } } });
  s.title = p.text.slice(0, 40);
  push({ role: "user", content: p.text });
  dispatch({ event: "turn.start", data: { sessionId: id } });
  if (bug) {
    const c = { command: "npx vitest run tests/panier.bug.test.ts" };
    state("test", 3);
    step(1, "write_file", { path: "tests/panier.bug.test.ts", content: "…" }, "Écrit : tests/panier.bug.test.ts");
    step(2, "check_bug_test", c, "expected 18 but received 20\n[code de sortie 1]", { state: "reproduced", proof: "expected 18 but received 20" });
    state("fix", 6);
    step(3, "edit_file", { path: "src/panier.ts", old_string: "total", new_string: "total - remise" }, "Modifié : src/panier.ts");
    step(4, "check_bug_test", c, "1 passed\n[code de sortie 0]", { state: "fixed" });
    push({ role: "assistant", model: s.model, content: "La remise était calculée après l'arrondi. Elle s'applique maintenant avant, dans `src/panier.ts`." });
  } else {
    const c = { original: "./calcul.exe", translated: "./calcul-rust/target/release/calcul.exe" };
    step(1, "compare_versions", c, "2 cas sur 12 diffèrent.", { state: "differ", ok: 10, total: 12, try: 1, max: 5, diffs: [{ name: "division par zéro", input: "4 / 0", original: "erreur [code de sortie 2]", translated: "(rien) [code de sortie 101]" }, { name: "négatif", input: "-7 / 2", original: "-3", translated: "-4" }] });
    step(2, "edit_file", { path: "calcul-rust/src/main.rs", old_string: "div_euclid", new_string: "/" }, "Modifié : calcul-rust/src/main.rs");
    step(3, "compare_versions", c, "Même réponse", { state: "same", ok: 12, total: 12 });
  }
  state("done", bug ? 8 : 11);
  dispatch({ event: "turn.end", data: { sessionId: id } });
  return true;
};
