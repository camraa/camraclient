"use strict";
/* CAMRA Client — mode Travail (Work.cs), pour ceux qui ne codent pas : un but, un dossier, et l'agent rend les fichiers finis.
   L'accueil a deux onglets, Conversation et Travail. Une conversation de travail est une conversation Agent (ou Plan, tant que les
   étapes ne sont pas validées) marquée « work » : les étapes, les questions et l'annulation sont celles de l'agent. */

const WORK_IDEAS = [
  ["Ranger ce dossier", "Range les fichiers de ce dossier dans des sous-dossiers clairs, par sujet et par année. Donne un nom lisible à ceux qui n'en ont pas."],
  ["Résumer mes documents", "Lis tous les documents de ce dossier et écris un résumé de deux pages : l'essentiel de chacun, puis ce qu'il faut retenir."],
  ["Factures en tableau", "Lis les factures de ce dossier et rassemble-les dans un tableau : date, fournisseur, numéro, montant hors taxes, TVA, total. Ajoute les totaux par mois."],
  ["Préparer une présentation", "À partir des documents de ce dossier, prépare une présentation de dix diapositives avec un message clair par diapositive."],
];
const Work = { on: false, plan: localStorage.getItem("camra.workPlan") !== "0", files: localStorage.getItem("camra.workFiles") === "1", goal: "", cwd: "" };
const isWork = id => !!(S.sessions.get(id)?.work ?? (S.cur?.id === id && S.cur.work));

/* ------------------------------------------------------------------ home */
function workForm() {
  const goal = h("textarea", { id: "work-goal", rows: "4", placeholder: "Ex. : lis les devis de ce dossier et fais-moi un tableau qui les compare" });
  goal.value = Work.goal;
  goal.oninput = () => { Work.goal = goal.value; };
  const name = h("b"), path = h("small", { class: "raw" }), pick = h("button", { class: "work-folder" }, h("span", { class: "i" }, "📁"), h("span", {}, name, path), h("span", { class: "ch" }, "Changer"));
  const folder = p => {
    Work.cwd = p;
    name.textContent = p ? baseName(p) : "Choisir un dossier";
    name.classList.toggle("raw", !!p);
    path.textContent = p || "";
  };
  folder(Work.cwd || S.draft.cwd || "");
  pick.onclick = async () => { const p = await rpc("dialog.folder", { initial: Work.cwd || S.home }); if (p) folder(p); };
  const option = (key, label, sub, store) => {
    const box = h("input", { type: "checkbox" });
    box.checked = Work[key];
    box.onchange = () => { Work[key] = box.checked; localStorage.setItem(store, box.checked ? "1" : "0"); };
    return h("label", { class: "work-opt" }, box, h("span", {}, h("b", {}, label), h("small", {}, sub)));
  };
  const go = h("button", { class: "btn primary" }, "Lancer le travail");
  go.onclick = () => startWork(go);
  goal.addEventListener("keydown", e => { if (e.key === "Enter" && e.ctrlKey && !e.isComposing) { e.preventDefault(); startWork(go); } });
  return h("div", { class: "work-form" },
    h("label", { class: "work-l", for: "work-goal" }, "Que veux-tu obtenir ?"), goal,
    h("div", { class: "work-ideas" }, ...WORK_IDEAS.map(([label, text]) => h("button", { class: "tpl", onclick: () => { goal.value = Work.goal = I18N.t(text); goal.focus(); } }, label))),
    h("div", { class: "work-l" }, "Dans quel dossier ?"), pick,
    option("plan", "Me montrer les étapes avant de commencer", "Tu les valides ou tu les corriges, puis CAMRA se met au travail.", "camra.workPlan"),
    option("files", "Créer, modifier et ranger les fichiers de ce dossier sans me demander", "Tu peux tout annuler ensuite. Rien n'est supprimé, et une commande demande toujours ton accord.", "camra.workFiles"),
    h("div", { class: "work-go" }, go));
}

async function startWork(go) {
  if (!S.settings.hasKey) return showWelcome();
  if (!Work.goal.trim()) { $("#work-goal").focus(); return toast("Écris ce que tu veux obtenir.", "err"); }
  if (!Work.cwd) return toast("Choisis le dossier de travail.", "err");
  go.disabled = true;
  try {
    const { session, tooWide } = await rpc("work.start", { cwd: Work.cwd, model: S.draft.model, plan: Work.plan, files: Work.files });
    S.sessions.set(session.id, session);
    await joinSpace(session.id);
    if (tooWide) toast("Ce dossier contient trop de choses pour tout autoriser d'un coup : CAMRA te demandera pour chaque fichier.");
    S.tabs.push(session.id);
    await activate(session.id);
    const text = Work.goal.trim();
    await rpc("chat.send", { id: session.id, text });
    Work.goal = "";
  } catch (e) { toast(e.message, "err"); go.disabled = false; }
}

function showWork(on) {
  Work.on = on;
  if (S.view !== "home" || S.cur) newTab();
  renderHome();
  setTimeout(() => $(on ? "#work-goal" : "#input")?.focus(), 20);
}
const _renderHomeWork = renderHome;
renderHome = function () {
  _renderHomeWork();
  let tabs = $("#home-tabs");
  if (!tabs) {
    tabs = h("div", { id: "home-tabs", class: "seg", role: "tablist" }, ...[["Conversation", false], ["Travail", true]].map(([label, on]) => h("button", { role: "tab", "data-on": String(on), onclick: () => showWork(on) }, label)));
    $("#home-composer-slot").before(tabs, h("div", { id: "home-work" }));
  }
  for (const b of tabs.children) b.setAttribute("aria-selected", String(b.dataset.on === String(Work.on)));
  $("#home").classList.toggle("work", Work.on);
  $("#home-work").replaceChildren(Work.on ? workForm() : "");
};

/* ------------------------------------------------------------------ the mode, in the composer and the menus */
const _updateComposerWork = updateComposer;
updateComposer = function () {
  _updateComposerWork();
  if ($("#composer") && S.cur && isWork(S.cur.id) && ctxMode() === "agent") $("#pick-mode-label").textContent = "Travail";
};
const _setModeWork = setMode;
setMode = async function (mode, effort) {
  if (effort != null) return _setModeWork(mode, effort);
  if (!S.cur) return mode === "work" ? showWork(true) : _setModeWork(mode);
  // "Plan" keeps the work: its steps are shown first. "Agent" and "Chat" leave it
  await updateSession(S.cur.id, mode === "work" ? { mode: "agent", work: true } : mode === "plan" ? { mode } : { mode, work: false });
  updateComposer();
};
const _openModeMenuWork = openModeMenu;
openModeMenu = function (anchor) {
  _openModeMenuWork(anchor);
  const items = $$("#menus .menu .mi"), on = !!S.cur && isWork(S.cur.id) && ctxMode() === "agent";
  if (!items.length) return;
  const mi = h("button", { class: "mi", onclick: () => { closeMenus(); setMode("work"); } }, h("span", { style: "width:14px;color:var(--accent)" }, on ? "✓" : ""), "Travail — un but, un dossier, des fichiers finis");
  if (on) items[0].firstElementChild.textContent = "";
  const menu = items[0].parentElement, before = menu.offsetHeight;
  items[0].after(mi);
  menu.style.top = Math.max(8, menu.offsetTop - (menu.offsetHeight - before)) + "px";
};
COMMANDS.push({ n: "/travail", d: "Mode Travail : un but, un dossier, des fichiers finis" });
const _runCommandWork = runCommand;
runCommand = async function (cmd, arg) {
  if (cmd !== "/travail") return _runCommandWork(cmd, arg);
  if (arg) Work.goal = arg;
  showWork(true);
};
const _renderHeadWork = renderHead;
renderHead = function () {
  _renderHeadWork();
  const at = S.cur && isWork(S.cur.id) && $("#timeline .chat-head .cwd");
  if (at) at.before(h("span", { class: "wt-badge" }, "Travail"));
};

/* ------------------------------------------------------------------ cards */
const WORK_SIZE = n => n < 1024 ? I18N.f("{X} o", n) : n < 1048576 ? I18N.f("{X} Ko", Math.round(n / 1024)) : I18N.f("{X} Mo", (n / 1048576).toLocaleString(I18N.locale, { maximumFractionDigits: 1 }));
const WORK_ICON = { docx: "W", odt: "W", rtf: "W", xlsx: "X", ods: "X", csv: "X", tsv: "X", pptx: "P", odp: "P", pdf: "PDF", md: "TXT", txt: "TXT", png: "IMG", jpg: "IMG", jpeg: "IMG", webp: "IMG", gif: "IMG" };
function deliveredCard(files) {
  const open = (f, reveal) => rpc("work.open", { id: S.cur.id, path: f.path, reveal }).catch(e => toast(e.message, "err"));
  return h("div", { class: "work-files" }, h("div", { class: "h" }, files.length > 1 ? "Tes fichiers sont prêts" : "Ton fichier est prêt"),
    ...files.map(f => {
      const icon = WORK_ICON[f.name.split(".").pop().toLowerCase()] || "";
      return h("div", { class: "work-file" }, h("span", { class: "k raw" + (icon ? " k-" + icon.toLowerCase() : "") }, icon || "•"),
        h("div", { class: "n" }, h("b", { class: "raw" }, f.name), h("small", { class: "raw" }, [f.note, WORK_SIZE(f.size)].filter(Boolean).join(" · "))),
        h("button", { class: "btn sm primary", onclick: () => open(f, false) }, "Ouvrir"),
        h("button", { class: "btn sm", onclick: () => open(f, true) }, "Afficher dans le dossier"));
    }));
}
const _appendMessageWork = appendMessage;
appendMessage = function (m, index, animate = true) {
  _appendMessageWork(m, index, animate);
  if (!(m && m.role === "tool" && Array.isArray(m.files) && m.files.length)) return;
  const el = h("div", { class: "msg assistant" }, deliveredCard(m.files));
  if (!animate) el.style.animation = "none";
  const live = $("#live");
  live ? $("#timeline").insertBefore(el, live) : $("#timeline").append(el);
};

const movesText = a => (Array.isArray(a.moves) ? a.moves : []).map(m => `${m.from}  →  ${m.to}`).join("\n");
const _toolSummaryWork = toolSummary;
toolSummary = function (n, a) {
  if (n === "organize_files") return I18N.f("{X} fichier{s}", (a.moves || []).length);
  if (n === "deliver_files") return (Array.isArray(a.files) ? a.files : []).map(f => baseName(f.path || "")).join(", ");
  if (n === "run_command" && a.why) return a.why;
  return _toolSummaryWork(n, a);
};
const _toolDetailWork = toolDetail;
toolDetail = (n, a) => n === "organize_files" ? movesText(a) : n === "run_command" && a.why ? a.command || "" : _toolDetailWork(n, a);

const _approvalCardWork = approvalCard;
approvalCard = function (d) {
  const card = _approvalCardWork(d);
  if (d.name === "organize_files") {
    card.querySelector(".h").textContent = "CAMRA veut déplacer ou renommer ces fichiers :";
    card.querySelector("pre").textContent = movesText(d.args);
  }
  // written by the model: a help to understand, the command itself stays under it
  if (d.name === "run_command" && d.args.why && !d.tests)
    card.querySelector(".h").after(h("p", { class: "ask-note" }, h("span", {}, "Son explication :"), " ", h("span", { class: "raw" }, String(d.args.why).slice(0, 400))));
  return card;
};
const _planCardWork = planCard;
planCard = function (d) {
  const card = _planCardWork(d);
  // the question of the files was answered at the start, for this folder only
  if (isWork(d.sessionId)) { card.querySelector(".h").textContent = "Ces étapes te conviennent ?"; card.querySelectorAll(".btns .btn")[1].remove(); }
  return card;
};
