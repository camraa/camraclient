"use strict";
/* CAMRA Client — sécurité du projet (Security.cs) : audit du code (Audit.cs) et dépendances vulnérables (Vulns.cs).
   La première analyse et tout ce qui touche aux dépendances se font sans modèle, donc sans tokens. L'audit par le modèle montre son
   prix avant de partir. Textes traduits : i18n-security.js. */

const SEC_LEVEL = { critical: "Critique", high: "Haute", moderate: "Moyenne", low: "Basse", "": "Non précisée" };
const SEC_RULE = {
  "secret-file": "Fichier de secrets enregistré dans git", "private-key": "Clé privée dans le code", "cloud-key": "Clé d'accès à un service dans le code", "discord-token": "Token de bot Discord dans le code",
  "discord-webhook": "Webhook Discord dans le code", "url-password": "Mot de passe dans une adresse", password: "Mot de passe ou clé écrit dans le code",
  sql: "Requête SQL construite avec du texte", command: "Commande système construite avec du texte", eval: "Texte exécuté comme du code", deserialize: "Lecture de données qui peut exécuter du code", xss: "HTML affiché sans filtre",
  tls: "Vérification du certificat HTTPS coupée", jwt: "Jeton de connexion mal vérifié", "weak-hash": "Hachage trop faible (MD5, SHA-1)", "weak-cipher": "Chiffrement dépassé", random: "Hasard prévisible pour un secret",
  path: "Chemin de fichier choisi par un visiteur", ssrf: "Adresse appelée choisie par un visiteur", redirect: "Redirection choisie par un visiteur", cors: "API ouverte à tous les sites", debug: "Mode débogage activé",
  cookie: "Cookie mal protégé", "c-buffer": "Copie sans limite de taille", ioctl: "Commande de pilote ouverte à tous ou sans contrôle", rights: "Fichier modifiable par tous",
};
const SEC_LANG = { fr: "français", en: "anglais", es: "espagnol", de: "allemand", pt: "portugais", it: "italien", zh: "chinois simplifié", ru: "russe" };
const secLevel = s => h("span", { class: "sec-lv " + (s || "none") }, SEC_LEVEL[s] || SEC_LEVEL[""]);
const secCount = (list, key = "severity") => ["critical", "high", "moderate", "low", ""].map(s => [s, list.filter(x => (x[key] || "") === s).length]).filter(x => x[1])
  .map(([s, n]) => h("span", { class: "sec-n" }, secLevel(s), h("b", {}, String(n))));
const secStep = d => d.step === "found" ? I18N.f("{X} faille{s} trouvée{s}…", Number(d.text)) : d.step === "osv" ? I18N.f("{X} paquets comparés à la base de failles…", Number(d.text))
  : d.step === "before" ? I18N.f("Tests avant la modification : {X}", d.text) : d.step === "after" ? I18N.f("Tests après la modification : {X}", d.text)
  : d.step === "edit" ? I18N.f("Modification de {X}", d.text) : d.step === "command" ? "> " + d.text : I18N.t("Camra lit le code…");
let secShow = null;      // what shows the current step
on("security.step", d => { if (secShow && secShow.cwd === d.cwd) secShow.el.textContent = secStep(d); });

/* A long piece of work: its step and a stop button, in place of the content of the box. */
async function secBusy(box, cwd, text, run) {
  const label = h("span", { class: "raw" }, I18N.t(text));
  const stop = h("button", { class: "btn sm", onclick: () => { stop.disabled = true; rpc("security.stop", { cwd }).catch(() => { }); } }, "Arrêter");
  box.replaceChildren(h("div", { class: "sec-busy" }, h("i"), label, stop));
  const mine = secShow = { cwd, el: label };
  try { return await run(); } finally { if (secShow === mine) secShow = null; }
}
const secWorking = cwd => [...S.sessions.values()].some(s => S.running.has(s.id) && s.cwd === cwd);

/* A request ready to send: the user reads it, and sees the price, before it goes. */
async function secAsk(text, cwd) {
  if (S.view !== "chat" && S.view !== "home") closeSettings(true);
  if (curCwd() !== cwd) { await activate("new"); S.draft.cwd = cwd; renderHome(); }
  if (ctxMode() !== "agent") await setMode("agent");
  const ta = $("#input");
  if (ta) { ta.value = text; ta.focus(); ta.dispatchEvent(new Event("input")); }
}

function secTests(t, cwd) {
  if (!t) return h("p", { class: "muted" }, "Aucun test trouvé dans ce projet : vérifie toi-même que tout marche encore.");
  if (t.after) return h("div", { class: "test-state ok" }, h("b", {}, "✓ Tests réussis"));
  return h("div", {},
    h("div", { class: "test-state fail" }, h("b", {}, t.before ? "✗ Les tests échouent depuis cette modification" : "Les tests échouaient déjà avant cette modification")),
    h("details", { class: "sec-out" }, h("summary", {}, "Voir la sortie"), h("pre", { class: "raw" }, t.output)),
    t.before ? h("button", { class: "btn sm", onclick: () => { $$("#modal-root .overlay").forEach(x => x.remove()); secAsk(I18N.f("Après des corrections de sécurité, les tests du projet ({X}) échouent. Trouve la cause et corrige-la sans remettre les failles.", t.command) + "\n\n```\n" + t.output.slice(-6000) + "\n```", cwd); } }, "Demander à l'agent de corriger") : null);
}

/* ------------------------------------------------------------------ window */
function openSecurity(tab = "code") {
  const cwd = curCwd();
  if (!cwd) return toast("Choisis d'abord un dossier de projet.", "err");
  const body = h("div", { class: "sec-body" }), views = {};
  const tabs = [["code", "Code"], ["deps", "Dépendances"]].map(([id, label]) => {
    const b = h("button", { type: "button", role: "tab", onclick: () => show(id) }, label);
    return [b, id];
  });
  function show(id) {
    tabs.forEach(([b, x]) => b.setAttribute("aria-selected", String(x === id)));
    if (!views[id]) { views[id] = h("div"); (id === "code" ? secCode : secDeps)(views[id], cwd, () => close()); }
    body.replaceChildren(views[id]);
  }
  const close = modal(h("div", { class: "dialog sec-dialog" },
    h("div", { class: "sec-head" }, h("h3", {}, "Sécurité du projet"), h("button", { class: "icon-btn sm", title: "Fermer", onclick: () => close() }, "✕")),
    h("p", { class: "raw mono" }, cwd), h("div", { class: "seg", role: "tablist" }, ...tabs.map(t => t[0])), body));
  show(tab);
}

/* ------------------------------------------------------------------ code */
async function secCode(box, cwd, close) {
  let r;
  try { r = await secBusy(box, cwd, "Lecture du projet sur ce PC…", () => rpc("security.scan", { cwd })); }
  catch (e) { return box.replaceChildren(h("p", {}, I18N.t(e.message)), h("button", { class: "btn", onclick: () => secCode(box, cwd, close) }, "Réessayer")); }
  const secrets = r.leads.filter(l => l.secret), others = r.leads.filter(l => !l.secret);
  const line = l => h("div", { class: "sec-row" }, secLevel(l.severity), h("div", {}, h("b", {}, SEC_RULE[l.rule] || l.rule), h("small", { class: "raw mono" }, l.file + (l.line ? ":" + l.line : "")), l.text ? h("code", { class: "raw" }, l.text) : null));
  const list = [];
  if (secrets.length) list.push(h("h4", {}, I18N.f("Secrets visibles ({X})", secrets.length)), h("p", { class: "muted" }, "Remplace chaque clé chez le service concerné, puis range la nouvelle hors du code (variable d'environnement). La retirer du code ne suffit pas : elle reste dans l'historique git."), ...secrets.map(line));
  if (others.length) list.push(h("h4", {}, I18N.f("Endroits à vérifier ({X})", others.length)), h("p", { class: "muted" }, "Trouvés par des règles simples : certains sont de fausses alertes. L'audit de Camra fait le tri."), ...others.map(line));
  if (r.total > r.leads.length) list.push(h("p", { class: "muted" }, I18N.f("… et {X} autres", r.total - r.leads.length)));
  if (!r.files) return box.replaceChildren(h("p", {}, "Aucun code reconnu dans ce dossier."), ...list);

  const model = ctxModel(), busy = h("div");
  let costs = null, balance = null;
  const saved = localStorage.getItem("camra.audit") === "full" ? "full" : "quick";
  const opts = [["quick", "Rapide", "Les parties les plus sensibles du code"], ["full", "Complet", "Trois fois plus de code, pour un gros projet"]].map(([id, name, sub]) => {
    const input = h("input", { type: "radio", name: "sec-depth", value: id, onchange: () => draw() }), cost = h("em", {}, "…"), files = h("small", {}, sub);
    input.checked = id === saved;
    return { id, input, cost, files, sub, el: h("label", { class: "sec-opt" }, input, h("span", {}, h("b", {}, name), files), cost) };
  });
  const left = h("p", { class: "muted hidden" }), low = h("div", { class: "sec-low hidden" }, h("span", {}, "Ton solde ne suffit pas pour cet audit."), h("button", { class: "btn sm", onclick: () => site("packs") }, "Acheter des tokens ↗"));
  const go = h("button", { class: "btn primary", onclick: start }, "Lancer l'audit");
  const depth = () => opts.find(o => o.input.checked).id;
  function draw() {
    for (const o of opts) {
      o.cost.textContent = costs ? I18N.f("≈ {X} tokens", fmtNum(costs[o.id].cost)) : "…";
      if (costs) o.files.textContent = I18N.t(o.sub) + " · " + I18N.f("{X} fichier{s} sur {X}", costs[o.id].files, r.files);
    }
    // a small project fits in the first choice: the second one would read, and cost, the same
    const same = costs && costs.full.cost === costs.quick.cost;
    opts[1].el.classList.toggle("hidden", !!same);
    if (same) opts[0].input.checked = true;
    left.classList.toggle("hidden", balance == null);
    if (balance != null) left.textContent = I18N.f("Il te reste {X} tokens.", fmtNum(balance));
    const lacking = !!costs && balance != null && costs[depth()].cost > balance;
    low.classList.toggle("hidden", !lacking);
    go.disabled = !costs || lacking;     // never started without its price
  }
  async function start() {
    if (!S.settings.hasKey) return showWelcome();
    const d = depth();
    localStorage.setItem("camra.audit", d);
    const labels = { title: "Audit de sécurité", secrets: "Secrets visibles dans le projet", secretsHelp: "Remplace chaque clé chez le service concerné, puis range la nouvelle hors du code (variable d'environnement). La retirer du code ne suffit pas : elle reste dans l'historique git.",
      fix: "Correctif", read: "Code lu : {X} fichiers sur {X}. Un audit automatique ne trouve pas tout.", ...SEC_LEVEL };
    for (const k of Object.keys(labels)) labels[k] = I18N.t(labels[k]);
    const name = I18N.f("Audit de sécurité : {X}", baseName(cwd));
    try {
      const sum = await secBusy(busy, cwd, "Camra lit le code…", () => { ask.classList.add("hidden"); return rpc("security.audit", { cwd, model, depth: d, language: SEC_LANG[I18N.lang] || SEC_LANG.fr, title: name, labels }); });
      S.sessions.set(sum.id, sum);
      if (!S.tabs.includes(sum.id)) S.tabs.push(sum.id);
      if (!document.body.contains(busy)) { renderSidebar(); renderTabs(); return toast("Audit de sécurité terminé : il est dans tes conversations.", "ok"); }
      close();
      await activate(sum.id);
    } catch (e) { toast(I18N.t(e.message), "err"); }
    busy.replaceChildren(); ask.classList.remove("hidden");
  }
  const ask = h("div", {}, h("div", { class: "sec-opts", role: "radiogroup" }, opts.map(o => o.el)), left, low,
    h("p", { class: "muted", style: "font-size:12px" }, "Coût estimé, pris sur ton solde. Des extraits du code partent au modèle, les secrets sont masqués."),
    h("div", { class: "btns" }, go));
  box.replaceChildren(
    r.leads.length ? h("div", { class: "sec-sum" }, ...secCount(r.leads)) : h("p", {}, I18N.f("Rien de suspect trouvé par les règles simples dans {X} fichiers.", r.files)),
    r.leads.length ? h("div", { class: "sec-list" }, ...list) : "",
    h("div", { class: "sec-ai" }, h("h4", {}, "Audit par Camra"), h("p", { class: "muted" }, "Camra vérifie ces endroits, cherche les failles que des règles ne voient pas et prépare les correctifs. Rien n'est modifié sans ton accord."), ask, busy));
  draw();
  rpc("security.estimate", { cwd, model }).then(x => {
    const rate = Models.RATES[model] || 4.2;
    costs = Object.fromEntries(Object.entries(x).map(([k, v]) => [k, { files: v.files, cost: Math.ceil(v.tokens * rate / 10000) * 10000 }]));
    draw();
  }).catch(e => toast(I18N.t(e.message), "err"));
  rpc("account.get").then(a => { const b = findBalance(a); if (b) { balance = Math.max(0, b.value); draw(); } }).catch(() => { });
}

/* under the report: the fixes that can be applied */
function secFixes(m, index) {
  const s = S.cur, all = m.audit.findings, box = h("div", { class: "sec-fixes" });
  let states = all.map(() => "…"), result = null;
  const picked = new Set();
  let first = true;
  const draw = () => {
    if (first && states[0] !== "…") { first = false; states.forEach((x, i) => { if (x === "ready") picked.add(i); }); }
    const ready = states.filter(x => x === "ready").length, manual = all.filter((_, i) => states[i] === "manual");
    const go = h("button", { class: "btn primary", onclick: apply }, I18N.f("Appliquer {X} correctif{s}", picked.size));
    go.disabled = !picked.size;
    box.replaceChildren(h("h4", {}, "Correctifs proposés"),
      h("p", { class: "muted" }, "Relis chaque modification avant de l'appliquer. Camra lance ensuite les tests du projet, et tu peux tout annuler."),
      ...all.map((f, i) => {
        const c = h("input", { type: "checkbox", "aria-label": f.title });
        c.checked = picked.has(i); c.disabled = states[i] !== "ready";
        c.onchange = () => { c.checked ? picked.add(i) : picked.delete(i); draw(); };
        return h("div", { class: "sec-row fix" }, c, h("div", {}, h("div", { class: "sec-t" }, secLevel(f.severity), h("b", { class: "raw" }, f.title)), h("small", { class: "raw mono" }, `${f.file}:${f.line}`),
          f.old && states[i] !== "manual" ? h("details", { open: states[i] === "ready" && all.length < 4 }, h("summary", {}, "Voir la modification"), h("div", { class: "raw" }, renderUnified([...f.old.split("\n").map(x => "-" + x), ...(f.new ? f.new.split("\n") : []).map(x => "+" + x)].join("\n")))) : null),
          h("span", { class: "sec-st " + states[i] }, { ready: "", done: "✓ Appliqué", manual: "À faire à la main" }[states[i]] ?? ""));
      }),
      result ? h("div", { class: "sec-res" }, secTests(result.tests, s.cwd)) : "",
      h("div", { class: "btns" }, manual.length ? h("button", { class: "btn", onclick: () => secAsk(I18N.f("Corrige ces failles de l'audit de sécurité, une par une, avec le plus petit changement possible : {X}", manual.map(f => `\n- ${f.file}:${f.line} ${f.title}`).join("")), s.cwd) }, I18N.f("Confier {X} faille{s} à l'agent", manual.length)) : null, ready ? go : null));
  };
  const refresh = () => rpc("security.state", { id: s.id, index }).then(x => { states = x; states.forEach((v, i) => { if (v !== "ready") picked.delete(i); }); draw(); }).catch(() => { });
  async function apply() {
    if (secWorking(s.cwd)) return toast("L'agent travaille dans ce projet : attends la fin de sa réponse.", "err");
    try {
      result = await secBusy(box, s.cwd, "Application des correctifs…", () => rpc("security.apply", { id: s.id, index, picks: [...picked] }));
      states = result.states; picked.clear();
      if (result.applied) toast(I18N.f("{X} correctif{s} appliqué{s}", result.applied), "ok");
      if (S.cur === s) { renderUndo(); renderChanges(); }
    } catch (e) { toast(I18N.t(e.message), "err"); await refresh(); }
    draw();
  }
  draw(); refresh();
  box.refresh = refresh;
  return box;
}
const _appendMessageSec = appendMessage;
appendMessage = function (m, index, animate = true) {
  _appendMessageSec(m, index, animate);
  if (!m || !m.audit || !(m.audit.findings || []).length || !S.cur) return;
  const live = $("#live"), box = secFixes(m, index);
  live ? live.before(box) : $("#timeline").append(box);
};
// also called after an undo or a redo: the fixes can be applied again
const _renderChangesSec = renderChanges;
renderChanges = function (...a) { const r = _renderChangesSec(...a); for (const b of $$(".sec-fixes")) if (!b.querySelector(".sec-busy")) b.refresh?.(); return r; };

/* ------------------------------------------------------------------ dependencies */
function secDeps(box, cwd) {
  const intro = () => box.replaceChildren(
    h("p", {}, "Camra compare les paquets du projet à osv.dev, la base publique des failles connues, tenue à jour par GitHub, Python, Rust et Go. Aucun token n'est utilisé."),
    h("p", { class: "muted" }, "Seuls les noms et les versions des paquets publics sont envoyés à osv.dev, jamais ton code."),
    h("div", { class: "btns" }, h("button", { class: "btn primary", onclick: check }, "Vérifier les dépendances")));
  async function check() {
    let r;
    try { r = await secBusy(box, cwd, "Lecture des dépendances…", () => rpc("security.deps", { cwd })); }
    catch (e) { toast(I18N.t(e.message), "err"); return intro(); }
    result(r);
  }
  function notes(r) {
    return [r.noLock.length ? h("p", { class: "muted" }, I18N.f("Versions inconnues, non vérifié : {X}. Installe d'abord les dépendances pour créer le fichier de verrouillage.", r.noLock.slice(0, 5).join(", "))) : null,
      r.loose ? h("p", { class: "muted" }, I18N.f("{X} paquet{s} sans version exacte, non vérifié{s}.", r.loose)) : null,
      r.private ? h("p", { class: "muted" }, I18N.f("{X} paquet{s} d'un dépôt privé, non envoyé{s} et non vérifié{s}.", r.private)) : null];
  }
  function result(r) {
    if (!r.files.length) return box.replaceChildren(h("p", {}, "Aucun fichier de dépendances reconnu dans ce projet."), ...notes(r).filter(Boolean));
    const again = h("button", { class: "btn", onclick: check }, "Vérifier à nouveau");
    if (!r.items.length) return box.replaceChildren(h("p", { class: "sec-good" }, I18N.f("✓ Aucune faille connue dans {X} paquets.", r.count)), ...notes(r).filter(Boolean), h("div", { class: "btns" }, again));
    const picks = new Set(r.items.map((x, i) => x.manual || x.major ? -1 : i).filter(i => i >= 0));
    const plan = h("div", { class: "sec-plan" }), go = h("button", { class: "btn primary", onclick: update }, "Mettre à jour et tester");
    let n = 0;
    const show = async () => {
      const mine = ++n;
      go.disabled = true;
      if (!picks.size) return plan.replaceChildren(h("p", { class: "muted" }, "Coche les paquets à mettre à jour."));
      try {
        const steps = await rpc("security.plan", { cwd, picks: [...picks] });
        if (mine !== n) return;
        plan.replaceChildren(h("h4", {}, "Ce que Camra va faire"), h("pre", { class: "raw" }, steps.map(s => s.command ? (s.dir ? s.dir + "/  " : "") + "> " + s.command : `${s.file} : ${s.edits.join(", ")}`).join("\n")));
        go.disabled = !steps.length;
      } catch (e) { toast(I18N.t(e.message), "err"); }
    };
    const why = x => ({ nofix: "Pas encore de version corrigée", indirect: "Amené par un autre paquet : mets d'abord celui-ci à jour", format: "À mettre à jour à la main" }[x.manual]);
    const row = (x, i) => {
      const c = h("input", { type: "checkbox", "aria-label": x.name });
      c.checked = picks.has(i); c.disabled = !!x.manual;
      c.onchange = () => { c.checked ? picks.add(i) : picks.delete(i); show(); };
      return h("div", { class: "sec-row fix" }, c, h("div", {},
        h("div", { class: "sec-t" }, secLevel(x.severity), h("b", { class: "raw" }, x.name), h("span", { class: "raw mono" }, x.target ? `${x.version} → ${x.target}` : x.version)),
        h("small", {}, h("span", { class: "raw mono" }, x.file), x.direct ? null : h("span", {}, "paquet indirect"), x.dev ? h("span", {}, "développement seulement") : null),
        x.manual ? h("small", { class: "sec-why" }, why(x)) : x.major ? h("small", { class: "sec-why" }, "Grosse mise à jour : ton code devra peut-être changer") : null,
        h("details", {}, h("summary", {}, I18N.f("{X} faille{s}", x.holes.length)), x.holes.map(v => h("div", { class: "sec-hole" }, secLevel(v.severity), h("a", { href: "#", class: "raw", onclick: e => { e.preventDefault(); rpc("open.external", { url: "https://osv.dev/vulnerability/" + encodeURIComponent(v.id) }); } }, v.cve || v.id), h("span", { class: "raw" }, v.summary))))));
    };
    const major = r.items.filter(x => x.manual || x.major);
    box.replaceChildren(h("div", { class: "sec-sum" }, h("b", {}, I18N.f("{X} paquet{s} à risque sur {X}", new Set(r.items.map(x => x.name + "@" + x.version)).size, r.count)), ...secCount(r.items)),
      h("div", { class: "sec-list" }, ...r.items.map(row)), ...notes(r).filter(Boolean), plan,
      h("p", { class: "muted", style: "font-size:12px" }, "Les tests du projet tournent avant et après. Tu peux ensuite tout annuler."),
      h("div", { class: "btns" }, major.length ? h("button", { class: "btn", style: "margin-right:auto", onclick: () => { $$("#modal-root .overlay").forEach(x => x.remove()); secAsk(I18N.f("Ces dépendances ont des failles connues et ne peuvent pas être mises à jour simplement. Pour chacune, trouve la mise à jour la plus sûre, adapte le code si besoin et lance les tests : {X}", major.map(x => `\n- ${x.name} ${x.version}${x.target ? " → " + x.target : ""} (${x.file}) ${x.holes.map(v => v.cve || v.id).slice(0, 4).join(", ")}`).join("")), cwd); } }, "Confier les cas difficiles à l'agent") : null, again, go));
    show();
    async function update() {
      if (secWorking(cwd)) return toast("L'agent travaille dans ce projet : attends la fin de sa réponse.", "err");
      let d;
      try { d = await secBusy(box, cwd, "Mise à jour…", () => rpc("security.update", { cwd, picks: [...picks] })); }
      catch (e) { toast(I18N.t(e.message), "err"); return check(); }
      box.replaceChildren(d.done.length ? h("div", {}, h("h4", {}, I18N.f("Mis à jour ({X})", d.done.length)), h("pre", { class: "raw" }, d.done.join("\n"))) : "",
        d.left.length ? h("div", {}, h("h4", {}, I18N.f("Pas mis à jour ({X})", d.left.length)), h("p", { class: "muted" }, "Un autre paquet demande encore l'ancienne version, ou la commande a échoué."), h("pre", { class: "raw" }, d.left.join("\n"))) : "",
        d.changed ? secTests(d.tests, cwd) : "", d.log ? h("details", { class: "sec-out" }, h("summary", {}, "Voir la sortie"), h("pre", { class: "raw" }, d.log)) : "",
        h("div", { class: "btns" }, d.changed ? h("button", { class: "btn", style: "margin-right:auto", onclick: undo }, "Annuler les mises à jour") : null, again));
    }
    async function undo() {
      try {
        const u = await secBusy(box, cwd, "Retour aux anciennes versions…", () => rpc("security.undo", { cwd }));
        toast(u.ok ? "Fichiers remis comme avant ✓" : "Fichiers remis comme avant, mais la réinstallation a échoué : installe les dépendances toi-même.", u.ok ? "ok" : "err");
      } catch (e) { toast(I18N.t(e.message), "err"); }
      check();
    }
  }
  intro();
}

COMMANDS.push(
  { n: "/securite", d: "Audit de sécurité du projet, avec les correctifs" },
  { n: "/dependances", d: "Trouver et mettre à jour les dépendances vulnérables" });
const _runCommandSec = runCommand;
runCommand = async function (cmd, arg) { return cmd === "/securite" ? openSecurity("code") : cmd === "/dependances" ? openSecurity("deps") : _runCommandSec(cmd, arg); };
