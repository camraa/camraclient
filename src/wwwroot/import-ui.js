"use strict";
/* CAMRA Client — importer ses conversations de ChatGPT ou de Claude : comment obtenir l'archive, choix, import.
   L'archive est lue ici (import.js, le même fichier que CAMRA Web). Les conversations choisies sont gardées sur ce PC (Import.cs),
   puis la synchronisation les envoie sur le compte. Avec un compte, elles vont aussi dans un dossier « ChatGPT » ou « Claude ». */
const IMPORT_NAMES = { chatgpt: "ChatGPT", claude: "Claude" };
const IMPORT_ROWS = 200, IMPORT_ACCOUNT = 200;                         // lignes affichées ; Mo gardés par le compte (camra-api, MAX_ACCOUNT)
const importNum = n => n.toLocaleString(I18N.locale);

function importChats() {
  if ($(".im-dialog")) return;
  let busy = false;
  const body = h("div", { class: "im-body" });
  const dlg = h("div", { class: "dialog im-dialog" }, h("div", { class: "im-top" }, h("h3", {}, "Importer mes conversations"), h("button", { class: "icon-btn sm", title: "Fermer", onclick: () => { if (!busy) close(); } }, "✕")), body);
  const close = modal(dlg, () => { });
  const open = () => dlg.isConnected;
  const waiting = text => { const line = h("p", { class: "im-state", role: "status" }, text), bar = h("progress", { max: 1 }); body.replaceChildren(line, bar); return (s, v) => { line.textContent = s; if (v != null) bar.value = v; }; };

  /* 1. l'archive */
  function choose(error) {
    const input = h("input", { type: "file", multiple: true, accept: ".zip,.json", style: "display:none", onchange: () => load([...input.files]) });
    const how = (name, steps, href) => h("div", { class: "card im-how" }, h("b", {}, name), h("p", {}, steps), h("button", { class: "btn sm", onclick: () => rpc("open.external", { url: href }) }, I18N.f("Ouvrir les paramètres de {X}", name)));
    const drop = h("button", { class: "im-drop", onclick: () => input.click() }, h("b", {}, "Choisir le fichier reçu"), h("span", { class: "muted" }, "Le .zip tel quel, un ou plusieurs"));
    drop.addEventListener("dragover", e => { e.preventDefault(); e.stopPropagation(); drop.classList.add("over"); });
    drop.addEventListener("dragleave", () => drop.classList.remove("over"));
    drop.addEventListener("drop", e => { e.preventDefault(); e.stopPropagation(); load([...e.dataTransfer.files]); });
    body.replaceChildren(...[error ? h("div", { class: "notice im-err", role: "alert" }, error) : null,
      h("p", {}, "Retrouve ici tes conversations ChatGPT et Claude, et continue-les avec Camra. L'import n'utilise pas de tokens."),
      h("div", { class: "im-hows" }, how("ChatGPT", "Paramètres → Gestion des données → Exporter les données. Tu reçois par e-mail un lien valable 24 h.", "https://chatgpt.com/#settings/DataControls"),
        how("Claude", "Sur ordinateur : Paramètres → Confidentialité → Exporter les données. Tu reçois par e-mail un lien valable 24 h.", "https://claude.ai/settings/data-privacy-controls")),
      drop, input, h("p", { class: "im-note" }, "Le fichier est lu sur ce PC. Les images ne sont pas importées. Si la synchronisation est activée, les conversations importées vont aussi sur ton compte camra.fr.")].filter(Boolean));
  }
  async function load(files) {
    if (!files.length) return;
    const say = waiting(I18N.f("Lecture du fichier… {X} conversation(s)", "0"));
    let found;
    try { found = await CAMRA_IMPORT(files, n => say(I18N.f("Lecture du fichier… {X} conversation(s)", importNum(n)))); }
    catch (e) { if (open()) choose(e.code === "none" ? "Aucune conversation dans ce fichier. Choisis le .zip reçu de ChatGPT ou de Claude." : "Ce fichier est illisible ou incomplet. Télécharge-le de nouveau, puis recommence."); return; }
    if (!open()) return;
    if (!found.items.length) return choose("Toutes les conversations de ce fichier sont vides ou trop longues.");
    pick(found);
  }

  /* 2. le choix */
  function pick(found) {
    const list = found.items.map(x => ({ ...x, on: true, here: S.sessions.has(x.session.id) }));
    const search = h("input", { type: "text", placeholder: "Rechercher" }), all = h("input", { type: "checkbox" }), allText = h("span"), rows = h("div", { class: "im-list" }), total = h("p", { class: "im-note", role: "status" });
    const folder = h("input", { type: "checkbox" }); folder.checked = Lib.ready;
    const go = h("button", { class: "btn primary", onclick: () => send(list.filter(x => x.on), folder.checked) });
    const seen = () => { const q = search.value.trim().toLowerCase(); return q ? list.filter(x => x.session.title.toLowerCase().includes(q)) : list; };
    const count = () => {
      const on = list.filter(x => x.on), now = seen(), mb = Math.max(.1, Math.round(on.reduce((n, x) => n + x.size, 0) / 104857.6) / 10);
      all.checked = now.length > 0 && now.every(x => x.on);
      all.indeterminate = !all.checked && now.some(x => x.on);
      allText.textContent = I18N.f("Tout sélectionner ({X})", importNum(now.length));
      total.textContent = I18N.f("{X} Mo", importNum(mb)) + (S.settings.hasKey && S.settings.syncEnabled !== false && mb > IMPORT_ACCOUNT ? " · " + I18N.t("Ton compte garde 200 Mo au plus : une partie restera seulement sur ce PC.") : "");
      go.disabled = !on.length;
      go.textContent = I18N.f("Importer ({X})", importNum(on.length));
    };
    const draw = () => {
      const now = seen();
      rows.replaceChildren(...now.slice(0, IMPORT_ROWS).map(x => {
        const box = h("input", { type: "checkbox", onchange: () => { x.on = box.checked; count(); } }); box.checked = x.on;
        return h("label", { class: "im-row" }, box, h("span", {}, h("b", { class: "raw" }, x.session.title),
          h("span", { class: "muted raw" }, [IMPORT_NAMES[x.from], new Date(x.session.updatedAt).toLocaleDateString(I18N.locale, { dateStyle: "medium" }), I18N.f("{X} message(s)", importNum(x.session.messages.length)), x.here ? I18N.t("déjà dans Camra") : ""].filter(Boolean).join(" · "))));
      }), ...(now.length > IMPORT_ROWS ? [h("p", { class: "im-note" }, I18N.f("Et {X} autre(s), à trouver avec la recherche.", importNum(now.length - IMPORT_ROWS)))] : []));
      count();
    };
    all.addEventListener("change", () => { for (const x of seen()) x.on = all.checked; draw(); });
    search.addEventListener("input", draw);
    const names = Object.keys(IMPORT_NAMES).filter(k => list.some(x => x.from === k)).map(k => IMPORT_NAMES[k]).join(" / ");
    const left = [found.big ? I18N.f("{X} conversation(s) trop longue(s) ne peuvent pas être importées.", found.big) : "", found.broken ? I18N.f("{X} conversation(s) illisible(s).", found.broken) : ""].filter(Boolean).join(" ");
    body.replaceChildren(...[list.length > 8 ? search : null, h("label", { class: "im-check" }, all, allText), rows, left ? h("p", { class: "im-note" }, left) : null,
      Lib.ready ? h("label", { class: "im-check" }, folder, h("span", {}, I18N.f("Ranger dans un dossier « {X} »", names))) : null, total, h("div", { class: "btns" }, go)].filter(Boolean));
    draw();
  }

  /* 3. l'import */
  async function send(list, inFolder) {
    const say = waiting(""), sum = { added: 0, updated: 0, kept: 0 }, stored = { chatgpt: [], claude: [] };
    const step = n => say(I18N.f("Import… {X} sur {X}", importNum(n), importNum(list.length)), n / list.length);
    let done = 0, error = null, unsorted = null;
    busy = true;
    step(0);
    try {
      for (const from of Object.keys(IMPORT_NAMES)) {
        const queue = list.filter(x => x.from === from);
        while (queue.length) {
          const part = [];
          for (let size = 0; queue.length && part.length < 50 && (!part.length || size + queue[0].size < 1.5e6);) { size += queue[0].size; part.push(queue.shift().session); }
          const r = await rpc("session.import", { from, sessions: part });
          for (const [id, what] of Object.entries(r.results)) { sum[what]++; stored[from].push(id); }
          for (const s of r.sessions) S.sessions.set(s.id, s);
          step(done += part.length);
        }
      }
    } catch (e) { error = e; }
    if (inFolder) try {
      for (const [from, ids] of Object.entries(stored)) {
        if (!ids.length) continue;
        const folder = Lib.folders.find(f => f.name === IMPORT_NAMES[from])?.id || (await libApi("/folder", { name: IMPORT_NAMES[from] })).id;
        for (let i = 0; i < ids.length; i += 200) await libApi("/file", { folder, conversations: ids.slice(i, i + 200) });
      }
    } catch (e) { unsorted = e; }
    busy = false;
    renderSidebar();
    if (inFolder) loadLibrary();
    if (S.settings.hasKey && S.settings.syncEnabled !== false) syncNow(true);
    if (error) toast(error.message, "err");
    if (!open()) return;
    body.replaceChildren(...[h("p", { class: "im-state", role: "status" }, I18N.f("{X} conversation(s) importée(s)", importNum(sum.added + sum.updated))),
      sum.kept ? h("p", { class: "im-note" }, I18N.f("{X} déjà dans Camra, laissée(s) telle(s) quelle(s).", importNum(sum.kept))) : null,
      error ? h("div", { class: "notice im-err", role: "alert" }, "L'import s'est arrêté avant la fin. Recommence avec le même fichier : rien ne sera en double.") : null,
      unsorted ? h("div", { class: "notice im-err", role: "alert" }, "Le dossier n'a pas pu être rempli : camra.fr ne répond pas. Les conversations sont bien importées.") : null,
      h("p", { class: "im-note" }, "Elles gardent leur date : retrouve-les dans l'historique ou avec la recherche."),
      h("div", { class: "btns" }, h("button", { class: "btn primary", onclick: close }, "Fermer"))].filter(Boolean));
  }
  choose();
}

/* menu Fichier, commande /importer et page Compte */
COMMANDS.push({ n: "/importer", d: "Importer ses conversations de ChatGPT ou de Claude" });
const _runCommandImport = runCommand;
runCommand = async function (cmd, arg) { if (cmd === "/importer") return importChats(); return _runCommandImport(cmd, arg); };
const _appMenuImport = appMenu;
appMenu = function () {
  const items = _appMenuImport();
  items.find(x => x && x.label === "Fichier")?.sub.splice(2, 0, { label: "Importer de ChatGPT ou Claude…", run: importChats });
  return items;
};
const _syncCardImport = syncCardEl;
syncCardEl = function () {
  const card = _syncCardImport();
  card.append(row("Importer de ChatGPT ou Claude", "Tes anciennes conversations, à partir du fichier que ces services t'envoient sur demande.", h("button", { class: "btn sm", onclick: importChats }, "Importer")));
  return card;
};
