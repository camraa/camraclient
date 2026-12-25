"use strict";
/* CAMRA Client — tous les fichiers créés, modifiés ou déplacés par l'agent, tous projets réunis (FileHistory.cs). Rien de plus n'est
   enregistré : la liste vient des modifications déjà gardées pour chaque conversation (onglet « Modifications »). */

const FH_KINDS = [["", "Tout"], ["new", "Créés"], ["edit", "Modifiés"], ["move", "Déplacés"], ["undone", "Annulés"]];
const FH_KIND = { new: "créé", edit: "modifié", move: "déplacé", undone: "annulé" };
const FH_BINARY = /\.(docx|xlsx|pptx|pdf|png|jpe?g|gif|webp|bmp|ico|zip|exe|dll)$/i;
const historyOpen = (c, reveal) => rpc("history.open", { conversation: c.conversation, change: c.id, reveal }).catch(e => toast(e.message, "err"));

function openFileHistory(project = null) {
  let kind = "", q = "", asked = 0, timer = 0, shown = 0, day = "";
  const chips = h("div", { class: "it-chips", role: "group", "aria-label": "Type de modification" });
  const list = h("div", { class: "it-list" }), state = h("p", { class: "muted", role: "status" });
  const more = h("button", { class: "btn sm hidden", onclick: () => load(true) }, "Afficher plus");
  const search = h("input", { type: "text", placeholder: "Chercher un fichier ou une conversation", oninput: () => { clearTimeout(timer); timer = setTimeout(() => { q = search.value.trim(); load(); }, 200); } });
  const pick = h("select", { "aria-label": "Projet", onchange: () => { project = pick.value === "*" ? null : pick.value.slice(1); load(); } });

  const drawChips = () => chips.replaceChildren(...FH_KINDS.map(([k, name]) => h("button", { class: "lib-chip", "aria-pressed": String(kind === k), onclick: () => { kind = k; load(); } }, name)));
  function drawProjects(all) {
    const same = p => project !== null && p.toLowerCase() === project.toLowerCase();
    const names = all.map(p => baseName(p.path));
    pick.replaceChildren(h("option", { value: "*" }, "Tous les projets"),
      ...all.map((p, i) => h("option", { value: "=" + p.path, title: p.path, class: p.path ? "raw" : "" }, p.path ? `${names.indexOf(names[i]) === names.lastIndexOf(names[i]) ? names[i] : p.path} (${p.count})` : I18N.f("Hors projet ({X})", p.count))));
    const now = all.find(p => same(p.path));
    if (project !== null && !now) pick.append(h("option", { value: "=" + project, class: project ? "raw" : "" }, project ? `${baseName(project)} (0)` : I18N.f("Hors projet ({X})", 0)));
    pick.value = project === null ? "*" : "=" + (now ? now.path : project);
  }
  async function load(next) {
    const n = ++asked;
    drawChips();
    if (!next) { shown = 0; day = ""; state.textContent = I18N.t("Chargement…"); state.hidden = false; }
    let r;
    try { r = await rpc("history.list", { kind, q, project, offset: shown }); } catch (e) { if (n === asked) state.textContent = I18N.t(e.message); return; }
    if (n !== asked) return;
    drawProjects(r.projects);
    shown += r.files.length;
    state.textContent = shown ? "" : I18N.t(q || kind || project !== null ? "Rien ne correspond." : "Rien pour le moment. Les fichiers créés ou modifiés par l'agent arriveront ici.");
    state.hidden = !!shown;
    const rows = r.files.flatMap(f => {
      const d = fileDay(f.at), head = d === day ? [] : [h("div", { class: "fh-day" }, d)];
      day = d;
      return [...head, row(f)];
    });
    if (next) list.append(...rows); else { list.replaceChildren(...rows); list.scrollTop = 0; }
    more.classList.toggle("hidden", !r.more);
  }
  const talk = async c => {
    close();
    if (c.dropped) return activate(c.conversation);      // its messages were removed: nothing to scroll to
    await openAt(c.conversation, c.index - 1);
  };
  function row(f) {
    const last = f.changes[0], box = h("div", { class: "fh-changes", hidden: true });
    const where = [f.project ? baseName(f.project) : "", f.rel].filter(Boolean).join(" › ");
    const toggle = h("button", { class: "btn sm", "aria-expanded": "false", onclick: () => {
      if (!box.childElementCount) box.append(...f.changes.map(c => change(f, c)), ...(f.count > f.changes.length ? [h("p", { class: "muted" }, I18N.f("Et {X} plus ancienne{s}.", f.count - f.changes.length))] : []));
      box.hidden = !box.hidden;
      toggle.setAttribute("aria-expanded", String(!box.hidden));
    } }, I18N.f("{X} modification{s}", f.count));
    const note = [f.copy ? "Fait dans une copie du projet" : "", !f.exists && f.kind !== "undone" ? "N'est plus à cet endroit" : ""].filter(Boolean);
    return h("div", { class: "fh-file" },
      h("div", { class: "it-row" },
        h("span", { class: "fh-kind fh-" + f.kind }, FH_KIND[f.kind]),
        h("div", { class: "it-main" }, h("strong", { class: "raw", title: f.path }, f.name), h("span", { class: "muted raw" }, where),
          ...note.map(t => h("span", { class: "muted" }, t))),
        h("div", { class: "it-acts" },
          f.exists && f.opens ? h("button", { class: "btn sm", "aria-label": I18N.t("Ouvrir") + " : " + f.name, onclick: () => historyOpen(last, false) }, "Ouvrir") : null,
          f.exists ? h("button", { class: "btn sm", "aria-label": I18N.t("Afficher dans le dossier") + " : " + f.name, onclick: () => historyOpen(last, true) }, "Afficher dans le dossier") : null,
          toggle)),
      box);
  }
  function change(f, c) {
    const box = h("div", {});
    const diff = c.what === "move" || c.gone || FH_BINARY.test(f.name) ? null : h("button", { class: "btn sm", "aria-expanded": "false", onclick: async () => {
      if (box.childElementCount) { box.replaceChildren(); diff.setAttribute("aria-expanded", "false"); return; }
      diff.disabled = true;
      try {
        const d = await rpc("changes.diff", { id: c.conversation, changeId: c.id });
        box.replaceChildren(...(d.changed ? [h("p", { class: "muted" }, "Ce fichier a changé depuis, ou n'est plus là : la comparaison se fait avec son état actuel.")] : []), renderDiff(d).el);
        diff.setAttribute("aria-expanded", "true");
      } catch (e) { toast(e.message, "err"); }
      diff.disabled = false;
    } }, "Comparer");
    return h("div", { class: "fh-change" },
      h("div", { class: "fh-line" },
        h("span", { class: "fh-when" }, new Date(c.at).toLocaleString(I18N.locale, { dateStyle: "short", timeStyle: "short" })),
        h("span", {}, c.reverted ? FH_KIND.undone : c.what === "edit" && c.tool !== "edit_file" ? "réécrit" : FH_KIND[c.what]),
        h("button", { class: "fh-talk raw", title: I18N.t("Voir la conversation"), onclick: () => talk(c) }, c.title || I18N.t("Conversation")),
        diff),
      c.from ? h("span", { class: "muted raw fh-from" }, c.from + " →") : null,
      box);
  }
  const dialog = h("div", { class: "dialog it-dialog", role: "dialog", "aria-label": "Fichiers modifiés par l'agent" },
    h("h3", {}, "Fichiers modifiés par l'agent"),
    h("p", {}, "Dans toutes tes conversations et tous tes projets. Les fichiers touchés par une commande ne sont pas suivis, et supprimer une conversation retire ses fichiers de cette liste."),
    h("div", { class: "fh-find" }, search, pick), chips, state, list, more, h("div", { class: "btns" }, h("button", { class: "btn", onclick: () => close() }, "Fermer")));
  dialog.addEventListener("keydown", e => { if (e.key === "Escape") close(); });
  const close = modal(dialog);
  load();
  setTimeout(() => search.focus(), 10);
}
function fileDay(ts) {
  const d = new Date(ts), from = n => { const x = new Date(); x.setHours(0, 0, 0, 0); x.setDate(x.getDate() - n); return x; };
  return d >= from(0) ? I18N.t("Aujourd'hui") : d >= from(1) ? I18N.t("Hier") : d.toLocaleDateString(I18N.locale, { dateStyle: "long" });
}

$("#side-files").onclick = () => openFileHistory();
COMMANDS.push({ n: "/fichiers", d: "Voir les fichiers créés ou modifiés par l'agent, tous projets" });
COMMANDS_EN["/fichiers"] = "/files";
const _runCommandFiles = runCommand;
runCommand = async function (cmd, arg) { return cmd === "/fichiers" ? openFileHistory() : _runCommandFiles(cmd, arg); };

const _renderChangesFiles = renderChanges;
renderChanges = async function () {
  await _renderChangesFiles();
  const body = $("#rp-body");
  if (!body || rpTab !== "changes" || $(".fh-all", body)) return;
  body.append(h("button", { class: "btn sm fh-all", onclick: () => openFileHistory() }, "Voir les fichiers de tous les projets"));
};

/* preview in a browser */
const _mockCallFiles = Mock.call;
Mock.call = async function (m, p) {
  if (m === "history.open") return true;
  if (m === "changes.diff") return { path: "", before: "<h1>Accueil</h1>\n<p>Bonjour</p>", after: "<h1>Accueil</h1>\n<p>Bienvenue</p>\n<a href=\"/prix\">Prix</a>", existed: true, changed: p.changeId === "c1" };
  if (m !== "history.list") return _mockCallFiles.call(this, m, p);
  const now = Date.now(), H = 3600000, site = "C:\\Users\\demo\\Projets\\site", bot = "C:\\Users\\demo\\Projets\\bot-discord";
  const c = (id, title, what, ago, x) => ({ conversation: "s1", title, id, what, tool: "edit_file", at: now - ago * H, index: 1, from: "", reverted: false, dropped: false, gone: false, ...x });
  const f = (project, rel, kind, changes, x) => ({ path: (project || "C:\\Users\\demo\\Documents") + "\\" + rel, name: baseName(rel), project, rel, kind, copy: false, exists: true, opens: /\.(html|md|docx)$/.test(rel), at: changes[0].at, count: changes.length, changes, ...x });
  const all = [
    f(site, "index.html", "edit", [c("c1", "Refaire la page d'accueil", "edit", .1), c("c2", "Refaire la page d'accueil", "edit", .4, { tool: "write_file" }), c("c3", "Corriger le menu", "edit", 80)]),
    f(bot, "src\\commandes\\meteo.js", "new", [c("c4", "Commande météo", "edit", .6), c("c5", "Commande météo", "new", .7)]),
    f(site, "docs\\2026\\devis.docx", "move", [c("c6", "Ranger les documents", "move", 1, { from: site + "\\devis.docx" })]),
    f(site, "src\\score.js", "new", [c("c7", "[1] Tableau des scores", "new", 26)], { copy: true }),
    f(bot, "config.json", "undone", [c("c8", "Changer le préfixe", "edit", 27, { reverted: true })]),
    f("", "notes.md", "new", [c("c9", "Résumé de réunion", "new", 100)], { exists: false }),
  ].filter(x => (!p.kind || x.kind === p.kind) && (!p.q || (x.path + x.changes.map(y => y.title)).toLowerCase().includes(p.q.toLowerCase())));
  return { files: all.filter(x => p.project == null || x.project === p.project), more: false, projects: [bot, site, ""].map(path => ({ path, count: all.filter(x => x.project === path).length })).filter(x => x.count) };
};
