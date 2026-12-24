"use strict";
/* CAMRA Client — « Crashs et drivers » (/crash, /debogueur, /driver) : lire un fichier de crash, un programme arrêté dans x64dbg ou
   WinDbg, compiler et vérifier un driver. Tout se fait sur ce PC et sans tokens (Dump.cs, Debugger.cs, DriverKit.cs) ; ce qui part au
   modèle est le texte affiché, modifiable, et seulement quand on clique. Textes traduits : i18n-debug.js. */

const debugPhrase = p => I18N.f(p.t, ...p.a);
const DEBUG_SURE = { high: "Piste solide", medium: "Piste probable", low: "Piste faible" };
const DEBUG_MAX = 80e6; // fichier déposé dans la fenêtre : il passe par la mémoire de la page

/* Une question, une seule réponse : en mode Chat, dans une nouvelle conversation, pour ne payer qu'un appel. */
async function debugAsk(title, question, text) {
  if (!S.settings.hasKey) return showWelcome();
  try {
    const s = await rpc("session.create", { cwd: curCwd(), model: ctxModel(), mode: "chat" });
    S.sessions.set(s.id, s); S.tabs.push(s.id);
    await rpc("session.update", { id: s.id, title });
    if (S.view !== "chat" && S.view !== "home") closeSettings(true);
    await activate(s.id);
    S.running.add(s.id); updateComposer(); renderTabs();
    try { await rpc("chat.send", { id: s.id, text: `${question}\n\n\`\`\`\n${text}\n\`\`\``, images: [] }); }
    catch (e) { S.running.delete(s.id); updateComposer(); renderTabs(); throw e; }
    return true;
  } catch (e) { toast(e.message, "err"); }
}

/* Le texte exact qui partira, modifiable, puis le bouton. */
function debugSend(text, title, question, close) {
  const area = h("textarea", { class: "mono dbg-text", spellcheck: "false", "aria-label": I18N.t("Texte envoyé à Camra") });
  area.value = text;
  const go = h("button", { class: "btn primary", onclick: async () => {
    go.disabled = true;
    if (await debugAsk(title, I18N.t(question), area.value.trim())) close(); else go.disabled = false;
  } }, "Demander à Camra");
  return h("div", { class: "dbg-send" }, h("h4", {}, "Demander une explication à Camra"),
    h("p", {}, "Seul ce texte est envoyé, jamais le fichier. Ton nom d'utilisateur et celui du PC sont retirés. Tu peux le modifier. Une question utilise des tokens."),
    area, h("div", { class: "btns" }, go));
}

function openDebug(tab = "crash", file) {
  if ($(".dbg-dialog")) return;
  const TABS = [["crash", "Crashs"], ["debugger", "Débogueur"], ["driver", "Drivers"]];
  const body = h("div", { class: "dbg-body" });
  const bar = h("div", { class: "dbg-tabs", role: "tablist" });
  const dlg = h("div", { class: "dialog dbg-dialog", role: "dialog", "aria-label": I18N.t("Crashs et drivers") },
    h("div", { class: "im-top" }, h("h3", {}, "Crashs et drivers"), h("button", { class: "icon-btn sm", title: "Fermer", onclick: () => close() }, "✕")), bar, body);
  const close = modal(dlg);
  let st = null, turn = 0;
  const wait = text => body.replaceChildren(h("p", { class: "im-state", role: "status" }, text), h("progress", { style: "width:100%" }));
  const fail = e => h("p", { class: "dbg-err", role: "alert" }, e.message || String(e));
  /* une réponse arrivée après un changement d'onglet est ignorée */
  const load = async (text, fn, show, back) => {
    const mine = ++turn;
    wait(text);
    try { const r = await fn(); if (mine === turn && dlg.isConnected) show(r); }
    catch (e) { if (mine === turn && dlg.isConnected) { back(); body.prepend(fail(e)); } }
  };
  const status = () => load("Lecture…", async () => st = await rpc("debug.status", { cwd: curCwd() }) || {}, () => VIEWS[tab](), () => body.replaceChildren());
  const pick = id => {
    tab = id;
    bar.replaceChildren(...TABS.map(([k, l]) => h("button", { role: "tab", "aria-selected": String(k === tab), class: k === tab ? "active" : "", onclick: () => { if (k !== tab || !st) { pick(k); st ? (turn++, VIEWS[k]()) : status(); } } }, l)));
  };

  const VIEWS = {
    crash() {
      const list = st.dumps?.files || [];
      const drop = h("button", { class: "im-drop", onclick: async () => {
        try { const path = await rpc("debug.pick", {}); if (path) open({ path }); } catch (e) { toast(e.message, "err"); }
      } }, h("b", {}, "Choisir un fichier .dmp"), h("span", { class: "muted" }, "ou dépose-le ici"));
      drop.addEventListener("dragover", e => { e.preventDefault(); e.stopPropagation(); drop.classList.add("over"); });
      drop.addEventListener("dragleave", () => drop.classList.remove("over"));
      drop.addEventListener("drop", e => { e.preventDefault(); e.stopPropagation(); drop.classList.remove("over"); if (e.dataTransfer.files[0]) openFile(e.dataTransfer.files[0]); });
      const row = f => h("button", { class: "dbg-file", onclick: () => open({ path: f.path }) }, h("span", { class: "dbg-kind" + (f.blue ? " blue" : "") }, f.blue ? "Écran bleu" : "Programme"), h("b", { class: "raw" }, f.name), h("span", { class: "muted raw" }, f.date));
      body.replaceChildren(...[
        h("p", {}, "CAMRA lit le fichier sur ce PC et donne la cause probable. C'est gratuit et rien n'est envoyé."), drop,
        st.dumps?.locked ? h("div", { class: "dbg-lock" }, h("p", {}, "Windows réserve ses fichiers d'écran bleu aux administrateurs. CAMRA peut en faire une copie : Windows te demandera ton accord."),
          h("button", { class: "btn", onclick: () => load("Copie des fichiers…", () => rpc("debug.unlock", {}), r => { st.dumps = r; VIEWS.crash(); }, VIEWS.crash) }, "Copier les écrans bleus")) : null,
        list.length ? h("div", { class: "dbg-list" }, ...list.map(row)) : st.windows && !st.dumps?.locked ? h("p", { class: "muted" }, "Aucun crash enregistré sur ce PC.") : null].filter(Boolean));
    },

    debugger() {
      const list = st.targets || [];
      body.replaceChildren(...[
        h("p", {}, "Mets ton programme en pause dans x64dbg, WinDbg ou Visual Studio. CAMRA lit ses registres, sa pile et le code autour de l'arrêt, sans rien modifier."),
        !st.windows ? h("p", { class: "dbg-err" }, "Cette partie demande Windows.") : !st.cdb ? h("div", { class: "dbg-lock" }, h("p", {}, "Il faut WinDbg, l'outil gratuit de Microsoft, même si tu utilises x64dbg : c'est lui qui lit le programme."),
          h("button", { class: "btn", onclick: () => rpc("open.external", { url: "https://learn.microsoft.com/windows-hardware/drivers/debugger/" }) }, "Installer WinDbg")) : null,
        ...(st.cdb ? list.map(t => h("div", { class: "dbg-target" }, h("div", {}, h("b", { class: "raw" }, t.name), h("span", { class: "muted raw" }, `PID ${t.pid}${t.tool ? " · " + t.tool : ""}${t.tid ? " · thread " + t.tid : ""}`)),
          h("button", { class: "btn primary", onclick: async () => {
            if (await confirmDialog("Lire ce programme ?", I18N.f("{X} sera figé quelques secondes pendant la lecture, puis rendu au débogueur. WinDbg télécharge les symboles de Windows chez Microsoft.", t.name), "Lire"))
              load("Lecture du programme… La première fois peut prendre une minute.", () => rpc("debug.process", { pid: t.pid, tid: t.tid }), text => read(t, text), VIEWS.debugger);
          } }, "Lire"))) : []),
        st.windows && st.cdb && !list.length ? h("p", { class: "muted" }, "Aucun programme ouvert dans un débogueur pour l'instant.") : null,
        st.windows && st.cdb ? h("div", { class: "btns" }, h("button", { class: "btn", onclick: status }, "Actualiser")) : null].filter(Boolean));
    },

    driver() {
      const d = st.driver || {}, projects = d.projects || [];
      const ok = (good, text, fix) => h("li", { class: good ? "ok" : "bad" }, h("span", {}, text), good || !fix ? null : h("span", { class: "muted" }, fix));
      const proj = h("select", { "aria-label": I18N.t("Projet") }, ...projects.map(p => h("option", { value: p, class: "raw" }, p)));
      const conf = h("select", { "aria-label": I18N.t("Configuration") }, ...["Debug", "Release"].map(x => h("option", { value: x, class: "raw" }, x)));
      const plat = h("select", { "aria-label": I18N.t("Plateforme") }, ...["x64", "ARM64"].map(x => h("option", { value: x, class: "raw" }, x)));
      const deep = h("input", { type: "checkbox" });
      const go = h("button", { class: "btn primary", onclick: () => load("Compilation en cours…", () => rpc("driver.build", { cwd: curCwd(), project: proj.value, configuration: conf.value, platform: plat.value, analysis: deep.checked }), built, VIEWS.driver) }, "Compiler et vérifier");
      go.disabled = !projects.length || !d.vs;
      const ready = st.windows ? h("ul", { class: "dbg-check" }, ok(d.vs, "Visual Studio avec C++", "Gratuit : édition Community, ou les Build Tools."), ok(!!d.wdk, d.wdk ? I18N.f("WDK {X}", d.wdk) : "WDK, le kit de Microsoft pour les drivers", "Gratuit, à installer dans la même version que le SDK Windows."), ok(d.link, "WDK relié à Visual Studio", "Ajoute le composant « Windows Driver Kit » dans Visual Studio Installer.")) : h("p", { class: "dbg-err" }, "Cette partie demande Windows.");
      body.replaceChildren(...[
        h("p", {}, "Compile un driver, explique les erreurs et relit les points sensibles. CAMRA ne charge et ne signe jamais de driver."), ready,
        st.windows && (!d.vs || !d.wdk || !d.link) ? h("button", { class: "btn", style: "align-self:flex-start", onclick: () => rpc("open.external", { url: "https://learn.microsoft.com/windows-hardware/drivers/download-the-wdk" }) }, "Installer le WDK") : null,
        projects.length ? h("div", { class: "dbg-build" }, proj, conf, plat, h("label", { class: "chk" }, deep, h("span", {}, "Analyse de code (plus long)")), go)
          : h("p", { class: "muted" }, curCwd() ? "Aucun projet de driver (.vcxproj du WDK) dans le dossier ouvert." : "Choisis d'abord un dossier de projet."),
        verifier()].filter(Boolean));
    },
  };

  /* Driver Verifier peut empêcher Windows de démarrer : les commandes sont montrées, jamais lancées. */
  function verifier() {
    const name = h("input", { type: "text", class: "mono", spellcheck: "false", placeholder: "mondriver.sys", "aria-label": I18N.t("Fichier du driver") });
    const lines = h("div", { class: "dbg-cmds" });
    const draw = () => {
      const f = /^[\w.\-]{1,60}\.sys$/i.test(name.value.trim()) ? name.value.trim() : "mondriver.sys";
      lines.replaceChildren(...[["Activer pour ce driver seulement, puis redémarrer", `verifier /standard /driver ${f}`], ["Voir ce qu'il a trouvé", "verifier /query"], ["Désactiver, puis redémarrer", "verifier /reset"]].map(([t, c]) =>
        h("div", {}, h("span", {}, t), h("code", { class: "raw" }, c), h("button", { class: "btn sm", onclick: async () => { await rpc("clipboard.set", { text: c }); toast("Copié", "ok"); } }, "Copier"))));
    };
    name.oninput = draw; draw();
    return h("details", { class: "dbg-verifier" }, h("summary", {}, "Vérification officielle : Driver Verifier"),
      h("p", { class: "dbg-warn" }, "À faire sur une machine virtuelle ou un PC de test : au moindre défaut, Windows affiche un écran bleu, parfois dès le démarrage. Dans ce cas, démarre en mode sans échec et lance la commande de désactivation."),
      h("p", {}, "Commandes à coller dans un terminal administrateur. Après un écran bleu, ouvre le fichier dans l'onglet Crashs."), name, lines);
  }

  const back = () => h("button", { class: "btn sm dbg-back", onclick: () => { turn++; VIEWS[tab](); } }, "← Retour");

  function openFile(f) {
    if (f.size > DEBUG_MAX) return toast("Fichier trop gros pour être déposé : utilise « Choisir un fichier .dmp ».", "err");
    load("Lecture du fichier…", () => new Promise((ok, no) => { const r = new FileReader(); r.onload = () => ok(r.result); r.onerror = () => no(r.error); r.readAsDataURL(f); }).then(data => rpc("debug.open", { name: f.name, data })), report, () => st ? VIEWS.crash() : body.replaceChildren());
  }
  const open = p => load("Lecture du fichier…", () => rpc("debug.open", p), report, () => VIEWS.crash());

  function report(r) {
    const facts = [r.kernel ? I18N.t("Écran bleu") : r.process, r.date, r.name ? `${r.name} (${r.code})` : r.code, r.uptime != null ? I18N.f("PC allumé depuis {X} h {X} min", Math.floor(r.uptime / 60), r.uptime % 60) : ""].filter(Boolean);
    const extra = h("div");
    const send = (text, more) => debugSend(text, I18N.f("Crash : {X}", r.suspect || r.name || r.file), more ? "Explique cette analyse WinDbg : la cause la plus probable, ce qui la confirme ou non, et quoi faire, étape par étape." : "Explique ce crash : la cause la plus probable, ce qui la confirme ou non, et quoi faire, étape par étape. Dis-le si les indices ne suffisent pas.", close);
    const box = h("div", {}, send(r.excerpt));
    const deep = st?.cdb ? h("button", { class: "btn sm", onclick: async e => {
      const b = e.currentTarget; b.disabled = true; b.textContent = I18N.t("Analyse WinDbg en cours… Elle peut prendre quelques minutes.");
      try { const text = await rpc("debug.analyze", { path: r.path }); if (!box.isConnected) return; b.remove(); extra.replaceChildren(h("h4", {}, "Analyse WinDbg"), h("pre", { class: "raw dbg-pre" }, text)); box.replaceChildren(send(r.excerpt.split("\n\n")[0] + "\n\n" + text, true)); }
      catch (x) { b.disabled = false; b.textContent = I18N.t("Analyser avec WinDbg"); toast(x.message, "err"); }
    } }, "Analyser avec WinDbg") : null;
    body.replaceChildren(back(),
      h("div", { class: "dbg-report" }, h("p", { class: "dbg-facts raw" }, facts.join(" · ")), h("p", { class: "dbg-cause" }, debugPhrase(r.cause)), h("span", { class: "dbg-sure " + r.confidence }, DEBUG_SURE[r.confidence]),
        r.advice.length ? h("ol", {}, ...r.advice.map(a => h("li", {}, debugPhrase(a)))) : null),
      ...(deep ? [h("div", { class: "dbg-deep" }, deep, h("span", { class: "muted" }, "Plus précis : télécharge les symboles de Windows chez Microsoft."))] : []), extra, box);
  }

  function read(t, text) {
    body.replaceChildren(back(), debugSend(text, I18N.f("Débogage : {X}", t.name), "Voici l'état d'un programme en pause dans mon débogueur. Explique ce qu'il est en train de faire, ce qui a pu l'arrêter là, et quoi regarder ensuite.", close));
  }

  function built(r) {
    const line = i => h("li", { class: i.error ? "bad" : "" }, h("b", { class: "raw" }, `${i.code} ${i.file}${i.line ? ":" + i.line : ""}`), h("span", { class: "raw" }, i.message), i.hint ? h("span", { class: "dbg-hint" }, i.hint) : null);
    const title = r.timeout ? "Compilation arrêtée après 15 minutes" : r.ok ? "✓ Compilation réussie" : "✗ Compilation échouée";
    const fix = h("button", { class: "btn primary", onclick: async () => {
      close();
      if (S.view !== "chat" && S.view !== "home") closeSettings(true);
      if (ctxMode() !== "agent") await setMode("agent");
      const ta = $("#input");
      if (ta) { ta.value = `${I18N.t("Corrige les problèmes de ce driver, sans changer son comportement, puis compile-le de nouveau pour vérifier.")}\n\n${r.text}`; ta.focus(); ta.dispatchEvent(new Event("input")); }
    } }, "Corriger avec l'agent");
    body.replaceChildren(...[back(), h("p", { class: "dbg-cause " + (r.ok ? "ok" : "fail") }, title), h("p", { class: "dbg-facts" }, I18N.f("{X} erreur(s), {X} avertissement(s)", r.errors, r.warnings)),
      r.issues.length ? h("ul", { class: "dbg-issues" }, ...r.issues.map(line)) : !r.ok ? h("pre", { class: "raw dbg-pre" }, r.text) : null,
      r.review.length ? h("h4", {}, "Points à relire dans le code") : null,
      r.review.length ? h("ul", { class: "dbg-issues" }, ...r.review.map(x => h("li", {}, x.file ? h("b", { class: "raw" }, `${x.file}:${x.line}`) : null, h("span", {}, x.text)))) : null,
      r.issues.length || r.review.length || !r.ok ? h("div", { class: "btns" }, h("span", { class: "muted", style: "margin-right:auto" }, "La demande est préparée dans le champ de saisie, tu peux la relire avant de l'envoyer."), fix) : null].filter(Boolean));
  }

  pick(tab);
  if (file) { rpc("debug.status", { cwd: curCwd() }).then(r => { st = r || {}; }).catch(() => { st = {}; }).then(() => openFile(file)); wait("Lecture du fichier…"); }
  else status();
}

/* ---- commandes, menu « + », fichier déposé */
COMMANDS.push({ n: "/crash", d: "Comprendre un écran bleu ou un crash (.dmp)" }, { n: "/debogueur", d: "Expliquer un programme arrêté dans x64dbg ou WinDbg" }, { n: "/driver", d: "Compiler et vérifier un driver Windows" });
const _runCommandDebug = runCommand;
runCommand = async function (cmd, arg) {
  const tab = { "/crash": "crash", "/debogueur": "debugger", "/driver": "driver" }[cmd];
  return tab ? openDebug(tab) : _runCommandDebug(cmd, arg);
};
const _readTextFileDebug = readTextFile;
readTextFile = function (f) { return /\.dmp$/i.test(f.name) ? openDebug("crash", f) : _readTextFileDebug(f); };

/* ---- demandes de l'agent : ce qui sera lu, puis le texte exact qui partirait */
const DEBUG_ASK = {
  send: ["L'agent veut lire ce résultat. Seul ce texte sera envoyé au modèle :", "Envoyer"],
  process: ["L'agent veut lire la mémoire de ce programme. Il sera figé quelques secondes, rien n'est modifié :", "Autoriser la lecture"],
  windbg: ["L'agent veut analyser ce fichier avec WinDbg, qui télécharge les symboles chez Microsoft :", "Autoriser"],
  build: ["L'agent veut compiler ce driver. La compilation exécute les étapes prévues par le projet :", "Autoriser"],
};
const _approvalCardDebug = approvalCard;
approvalCard = function (d) {
  if (d.browser?.kind !== "debug") return _approvalCardDebug(d);
  const [title, yes] = DEBUG_ASK[d.browser.action];
  const decide = decision => { rpc("tool.approve", { id: d.sessionId, callId: d.callId, decision }); card.remove(); };
  const card = h("div", { class: "approval" }, h("div", { class: "h" }, title), h("pre", { class: "raw" }, d.browser.detail),
    h("div", { class: "btns" }, h("button", { class: "btn primary", onclick: () => decide("allow") }, yes), h("button", { class: "btn danger", onclick: () => decide("deny") }, "Refuser")));
  return card;
};

const _prefExtrasDebug = prefExtras;
prefExtras = function () {
  _prefExtrasDebug();
  $$("#set-body .set-page .card").at(-1)?.append(row("Crashs et débogueur pour l'agent", "En mode Agent, CAMRA peut lire un fichier de crash ou un programme arrêté dans un débogueur. Chaque lecture et chaque envoi demandent ton accord. Sans l'agent : /crash, /debogueur, /driver",
    sw(S.settings.debugTools !== false, v => saveSettings({ debugTools: v }))));
};
