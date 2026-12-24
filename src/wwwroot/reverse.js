"use strict";
/* CAMRA Client — mode Reverse (Reverse.cs) : étudier un programme sans jamais le lancer. Rapport, fonctions, comparaison de deux
   versions, schéma d'un format, projet d'analyse gardé sur le PC, rapport Word ou PDF. Tout est calculé ici : le modèle n'est appelé
   que si la personne envoie le message préparé par « Expliquer avec CAMRA ».
   Les textes d'un programme sont affichés comme du texte (classe raw : ni HTML, ni traduction). Textes traduits : i18n-reverse.js. */

const RV_FILE = /\.(exe|dll|sys|ocx|scr|cpl|drv|efi|elf|so|dylib|bin)$/i;
const Rv = { on: false, tabs: [], close: null, body: null, foot: null, seg: null, report: null, project: null, at: "" };
const rv = (method, params) => rpc("reverse." + method, params);
const raw = (tag, text, cls = "") => h(tag, { class: ("raw " + cls).trim() }, text == null ? "" : String(text));
const rvErr = e => toast(I18N.t(e.message), "err");
const rvSize = n => n < 1024 ? I18N.f("{X} o", n) : n < 1048576 ? I18N.f("{X} Ko", Math.round(n / 1024)) : I18N.f("{X} Mo", (n / 1048576).toLocaleString(I18N.locale, { maximumFractionDigits: 1 }));
const rvItems = key => (Rv.project && Array.isArray(Rv.project[key]) ? Rv.project[key] : []);
const rvTable = (heads, rows) => h("div", { class: "rv-scroll" }, h("table", { class: "rv-table" }, h("thead", {}, h("tr", {}, ...heads.map(x => h("th", {}, x)))), h("tbody", {}, ...rows)));

/* ------------------------------------------------------------------ choisir un fichier */
async function rvPick(count = 1) {
  const paths = await rpc("reverse.pick", { initial: S.cur?.cwd || S.draft.cwd }).catch(e => { rvErr(e); return []; });
  return (paths || []).slice(0, count);
}
/* Un fichier déposé : Windows donne son chemin à l'application, jamais à la page. Ailleurs, il est copié par morceaux dans le dossier de CAMRA. */
async function rvDropped(files) {
  if (host?.postMessageWithAdditionalObjects) {
    try {
      const paths = await new Promise((resolve, reject) => {
        const id = ++rpcSeq;
        pending.set(id, { resolve, reject });
        host.postMessageWithAdditionalObjects({ id, method: "reverse.drop", params: {} }, files);
      });
      if (paths?.length && paths.every(Boolean)) return paths;
    } catch { /* copie, comme ailleurs */ }
  }
  const res = [];
  for (const f of files) {
    if (f.size > 256e6) throw new Error("Fichier trop gros (256 Mo max).");
    const id = crypto.randomUUID().replace(/-/g, "");
    for (let at = 0, step = 3e6; at === 0 || at < f.size; at += step)
      res[res.length - (at ? 1 : 0)] = await rv("upload", { id, name: f.name, data: toB64(new Uint8Array(await f.slice(at, at + step).arrayBuffer())), last: at + step >= f.size });
  }
  return res;
}
async function rvOpenDropped(files) {
  try {
    const paths = await rvDropped(files.slice(0, 2));
    if (paths.length > 1) await openDiff(paths[0], paths[1]); else if (paths[0]) await openReverse(paths[0]);
  } catch (e) { rvErr(e); }
}

/* ------------------------------------------------------------------ la fenêtre */
function rvWindow(title, sub) {
  Rv.close?.();
  Rv.body = h("div", { class: "rv-body" });
  Rv.foot = h("div", { class: "rv-foot" });
  Rv.seg = h("div", { class: "seg", role: "tablist" });
  const box = h("div", { class: "dialog rv", role: "dialog", "aria-modal": "true", "aria-label": "Reverse" },
    h("div", { class: "rv-head" }, h("div", { class: "t" }, title, sub),
      h("button", { class: "btn sm", onclick: async () => { const [p] = await rvPick(); if (p) openReverse(p); } }, "Ouvrir un fichier"),
      h("button", { class: "icon-btn", title: "Fermer", "aria-label": I18N.t("Fermer"), html: ICON_X, onclick: () => Rv.close() })),
    Rv.seg, Rv.body, Rv.foot);
  const close = modal(box, () => { if (Rv.close === close) Object.assign(Rv, { close: null, at: "" }); if (S.view === "home" && Rv.on) renderHome(); });
  Rv.close = close;
  box.addEventListener("dragover", e => e.preventDefault());
  box.addEventListener("drop", e => { e.preventDefault(); if (e.dataTransfer.files.length) rvOpenDropped([...e.dataTransfer.files]); });
  Rv.body.append(h("div", { class: "rv-wait" }, "Lecture du fichier…"));
  return close;
}
document.addEventListener("keydown", e => { if (e.key === "Escape" && Rv.close && $("#modal-root").lastElementChild?.contains(Rv.body)) { e.stopPropagation(); Rv.close(); } }, true);

function rvShow(tabs, id) {
  const now = tabs.find(t => t.id === id) || tabs[0];
  Rv.at = now.id;
  Rv.seg.classList.toggle("hidden", tabs.length < 2);
  Rv.seg.replaceChildren(...tabs.map(t => h("button", { role: "tab", "aria-selected": String(t === now), onclick: () => rvShow(tabs, t.id) }, t.label)));
  Rv.body.className = "rv-body";
  Rv.body.replaceChildren();
  Rv.body.scrollTop = 0;
  Promise.resolve(now.render(Rv.body, Rv.report)).catch(rvErr);
}
/* Un autre outil ajoute son onglet au rapport : CAMRA_REVERSE.addTab({ id, label, render(el, report) }) */
window.CAMRA_REVERSE = { addTab: t => Rv.tabs.push(t), open: p => openReverse(p), project: () => Rv.project, save: change => rvSave(change), ask: (...a) => rvAsk(...a) };

async function openReverse(path, tab) {
  const close = rvWindow(raw("h3", baseName(path)), raw("small", path));
  let r;
  try { r = await rv("open", { path }); } catch (e) { if (Rv.close === close) close(); return rvErr(e); }
  if (Rv.close !== close) return;
  Object.assign(Rv, { report: r.report, project: r.project });
  rvFoot(h("button", { class: "btn", onclick: () => rvCompare(path) }, "Comparer avec une autre version"),
    h("button", { class: "btn", onclick: () => rvExport("docx") }, "Rapport Word"), h("button", { class: "btn", onclick: () => rvExport("pdf") }, "Rapport PDF"),
    rvAskButton("Expliquer avec CAMRA", async () => ({ name: Rv.report.name, text: await rv("summary", { path }) }),
      "Explique ce que fait ce programme d'après ce rapport : son rôle, ses parties importantes, ce qui est inhabituel, et les fonctions à regarder d'abord. Sépare ce qui est prouvé de ce qui est supposé, puis garde tes conclusions dans le projet d'analyse."));
  rvShow(rvTabs(), tab);
}
const rvTabs = () => [
  { id: "overview", label: "Aperçu", render: rvOverview },
  ...(Rv.report.kind === "pe" ? [{ id: "functions", label: "Fonctions", render: rvFunctions }] : []),
  { id: "strings", label: "Chaînes", render: el => rvRows(el, "strings", ["Position", "Section", "Codage", "Texte"]) },
  ...(Rv.report.kind === "pe" ? [{ id: "imports", label: "Imports", render: el => rvRows(el, "imports", ["Bibliothèque", "Fonction"]) }] : []),
  ...(Rv.report.exportCount ? [{ id: "exports", label: "Exports", render: el => rvRows(el, "exports", ["Adresse", "Numéro", "Nom", "Renvoi"]) }] : []),
  { id: "format", label: "Format", render: el => rvFormat(el, [Rv.report.path]) },
  ...Rv.tabs,
  { id: "project", label: "Projet", render: rvProject },
];
function rvFoot(...buttons) { Rv.foot.replaceChildren(h("span", { class: "muted" }, "Lu sur ce PC, jamais lancé. Rien n'est envoyé sans ton accord."), ...buttons); }

/* Prépare une conversation : la personne relit et envoie elle-même, car chaque message coûte des tokens. */
function rvAskButton(label, attach, question) {
  const b = h("button", { class: "btn primary" }, label);
  b.onclick = async () => { b.disabled = true; try { await rvAsk(await attach(), question); } catch (e) { rvErr(e); } b.disabled = false; };
  return b;
}
async function rvAsk(file, question) {
  Rv.close?.();
  Rv.on = false;
  Work.on = false;
  await activate("new");
  if (ctxMode() === "chat") await setMode("agent");
  S.attachments = [file];
  renderAttachments();
  const ta = $("#input");
  ta.value = I18N.t(question);
  ta.dispatchEvent(new Event("input"));
  ta.focus();
  toast("Relis, puis envoie quand tu veux.");
}

/* ------------------------------------------------------------------ aperçu */
const RV_PROTECT = { aslr: "ASLR", dep: "DEP", cfg: "CFG", seh: "SEH", highentropy: "ASLR 64 bits" };
const RV_TYPE = { exe: "Programme", dll: "Bibliothèque", driver: "Pilote" };
function rvFacts(r) {
  const date = r.reproducible ? "Remplacée par une empreinte" : r.timestamp ? new Date(r.timestamp * 1000).toLocaleString(I18N.locale, { timeZone: "UTC" }) + " UTC" : "Aucune";
  const g = r.signature;
  return [
    ["Type", r.kind === "pe" ? [I18N.t(RV_TYPE[r.type]), r.arch, r.subsystem, r.dotNet ? r.dotNet.framework || ".NET" : ""].filter(Boolean).join(" · ") : r.kind || I18N.t("Inconnu")],
    ["Taille", rvSize(r.size)],
    ...(r.kind !== "pe" ? [] : [["Date de compilation", I18N.t(date)], ["Adresse de base", r.imageBase], ["Point d'entrée", r.entryPoint]]),
    g ? ["Signé par", `${g.subject} (${g.issuer})`] : null,
    ...Object.entries({ ProductName: "Produit", FileDescription: "Description", FileVersion: "Version", CompanyName: "Éditeur", OriginalFilename: "Nom d'origine" }).map(([k, l]) => r.version[k] ? [l, r.version[k]] : null),
    r.dotNet?.assembly ? ["Assembly", r.dotNet.assembly] : null, r.level ? ["Droits demandés", r.level] : null, r.pdb ? ["PDB", r.pdb] : null,
    r.overlay ? ["Données ajoutées à la fin", `${rvSize(r.overlay.size)}, ${I18N.t("entropie")} ${r.overlay.entropy}`] : null,
    r.tls.length ? ["Code avant le point d'entrée (TLS)", r.tls.join(", ")] : null,
    ["SHA-256", r.sha256], ["SHA-1", r.sha1], ["MD5", r.md5], r.imphash ? ["Imphash", r.imphash] : null,
  ].filter(Boolean);
}
function rvSigned(r) {
  const g = r.signature;
  return !g ? ["warn", "Pas de signature dans le fichier"] : g.intact === false ? ["bad", "Modifié après sa signature"] : g.trusted === false ? ["bad", "Signature refusée par Windows"] : g.trusted ? ["ok", "Signature acceptée par Windows"] : ["ok", "Signature intacte"];
}
function rvOverview(el, r) {
  const badges = [];
  if (r.kind === "pe") {
    const [cls, text] = rvSigned(r);
    badges.push(h("span", { class: "rv-badge " + cls }, text), ...Object.entries(RV_PROTECT).filter(([k]) => k in r.protections).map(([k, l]) => h("span", { class: "rv-badge " + (r.protections[k] ? "ok" : "warn") }, h("span", { class: "raw" }, l + " "), r.protections[k] ? "actif" : "absent")));
  }
  if (r.entropy > 7.2) badges.push(h("span", { class: "rv-badge warn" }, "Contenu compressé ou chiffré"));
  el.append(...[badges.length ? h("div", { class: "rv-badges" }, ...badges) : null,
    ...r.warnings.map(w => h("p", { style: "color:var(--warn)" }, w)),
    h("dl", { class: "rv-facts" }, ...rvFacts(r).flatMap(([k, v]) => [h("dt", {}, k), raw("dd", v, /^(0x|[0-9a-f]{32})/.test(v) ? "m" : "")])),
    h("h4", {}, "Entropie du début à la fin ", h("small", {}, "8 = compressé ou chiffré")),
    h("div", { class: "rv-map", role: "img", "aria-label": I18N.f("Entropie moyenne : {X} sur 8", r.entropy) }, ...r.entropyMap.map(v => h("i", { class: v > 7.2 ? "hi" : null, style: `height:${Math.max(3, v / 8 * 100)}%`, title: String(v) })))].filter(Boolean));
  if (r.sections.length) el.append(h("h4", {}, "Sections"), rvTable(["Nom", "Adresse", "Taille", "En mémoire", "Droits", "Entropie"], r.sections.map(s => h("tr", {}, raw("td", s.name, "m"), raw("td", "0x" + s.rva.toString(16), "m"), h("td", { class: "n raw" }, rvSize(s.size)), h("td", { class: "n raw" }, rvSize(s.virtualSize)), raw("td", s.flags, "m"), h("td", { class: "n raw" }, s.entropy)))));
  if (r.notable.length) el.append(h("h4", {}, "Chaînes les plus parlantes"), rvTable(["Position", "Texte"], r.notable.slice(0, 40).map(s => h("tr", {}, raw("td", "0x" + s.offset.toString(16), "m"), raw("td", s.text, "m")))));
  if (r.resources.length) {
    const by = new Map();
    for (const x of r.resources) { const b = by.get(x.type) || { n: 0, size: 0 }; b.n++; b.size += x.size; by.set(x.type, b); }
    el.append(h("h4", {}, "Ressources"), rvTable(["Type", "Nombre", "Taille"], [...by].map(([k, b]) => h("tr", {}, h("td", {}, k), h("td", { class: "n raw" }, b.n), h("td", { class: "n raw" }, rvSize(b.size))))));
  }
}

/* ------------------------------------------------------------------ listes */
function rvRows(el, what, heads) {
  const q = h("input", { type: "text", placeholder: "Filtrer (texte ou expression régulière)", "aria-label": I18N.t("Filtrer (texte ou expression régulière)") }), count = h("span", { class: "muted" });
  const body = h("tbody"), more = h("button", { class: "btn rv-more hidden" }, "Afficher la suite");
  let asked = 0, shown = 0;
  const load = async reset => {
    const n = ++asked;
    const r = await rv("rows", { path: Rv.report.path, what, filter: q.value.trim(), skip: reset ? 0 : shown, take: 300 }).catch(e => { rvErr(e); return null; });
    if (n !== asked || !r) return;
    if (reset) { body.replaceChildren(); shown = 0; }
    body.append(...r.rows.map(x => h("tr", {}, ...x.map(v => raw("td", v, "m")))));
    shown += r.rows.length;
    count.textContent = I18N.f("{X} sur {X}", fmtNum(shown), fmtNum(r.total));
    more.classList.toggle("hidden", shown >= r.total);
  };
  let timer;
  q.oninput = () => { clearTimeout(timer); timer = setTimeout(() => load(true), 250); };
  more.onclick = () => load(false);
  el.append(h("div", { class: "rv-find" }, q, count), h("div", { class: "rv-scroll" }, h("table", { class: "rv-table" }, h("thead", {}, h("tr", {}, ...heads.map(x => h("th", {}, x)))), body)), more);
  if (what === "strings" && Rv.report.stringsCut) el.append(h("p", { class: "muted" }, "Fichier très bavard : seules les premières chaînes sont listées."));
  return load(true);
}

/* ------------------------------------------------------------------ fonctions */
const rvLine = (a, text) => {
  const at = text.indexOf("    ; ");
  return [a ? h("span", { class: "a" }, a.padEnd(10)) : null, at < 0 ? text : text.slice(0, at), at < 0 ? null : h("span", { class: "c" }, text.slice(at))];
};
function rvFunctions(el) {
  el.classList.add("split");
  const q = h("input", { type: "text", placeholder: "Nom, texte ou import utilisé", "aria-label": I18N.t("Nom, texte ou import utilisé") }), list = h("div", { class: "rv-list" }), side = h("div", { class: "rv-col" }, h("div", { class: "rv-wait" }, "Choisis une fonction pour lire son code."));
  el.append(h("div", { class: "rv-col" }, h("div", { class: "rv-find" }, q), list), side);
  let asked = 0;
  const load = async () => {
    const n = ++asked;
    const r = await rv("rows", { path: Rv.report.path, what: "functions", filter: q.value.trim(), take: 400 });
    if (n !== asked) return;
    list.replaceChildren(h("div", { class: "h" }, r.note || I18N.f("{X} fonction{s}, les plus grandes d'abord", r.total)),
      ...r.rows.map(([rva, name, size, uses]) => h("button", { "data-rva": rva, onclick: e => { for (const b of $$("[aria-current]", list)) b.removeAttribute("aria-current"); e.currentTarget.setAttribute("aria-current", "true"); show(rva, e.currentTarget); } }, raw("b", name), raw("small", [rva, rvSize(+size), uses].filter(Boolean).join(" · ")))));
  };
  const show = async (rva, button) => {
    const f = await rv("code", { path: Rv.report.path, address: rva });
    const mine = rvItems("functions").find(x => x.file === Rv.report.sha256 && x.rva === f.rva) || {};
    const name = h("input", { type: "text", spellcheck: "false", placeholder: f.name, "aria-label": I18N.t("Nouveau nom") }), about = h("input", { type: "text", placeholder: "Ce qu'elle fait", "aria-label": I18N.t("Ce qu'elle fait") });
    name.value = mine.name || "";
    about.value = mine.comment || "";
    const state = h("select", { "aria-label": I18N.t("Avancement") }, ...[["", "Non étudiée"], ["todo", "À étudier"], ["doing", "En cours"], ["done", "Comprise"]].map(([v, l]) => h("option", { value: v }, l)));
    state.value = mine.status || "";
    const save = async () => {
      if (!await rvSave({ function: { rva: f.rva, name: name.value.trim(), comment: about.value.trim(), original: f.name, ...(state.value ? { status: state.value } : {}) } })) return;
      if (button) $("b", button).textContent = name.value.trim() || f.name;
    };
    name.onchange = about.onchange = state.onchange = save;
    side.replaceChildren(h("div", { class: "rv-name" }, name, about, state), h("pre", { class: "rv-code" }, ...f.lines.map(([a, t]) => h("div", {}, ...rvLine(a, t)))));
  };
  let timer;
  q.oninput = () => { clearTimeout(timer); timer = setTimeout(() => load().catch(rvErr), 250); };
  return load();
}

/* ------------------------------------------------------------------ projet d'analyse */
async function rvSave(change) {
  try { Rv.project = await rv("project.set", { path: Rv.report.path, ...change }); return true; } catch (e) { rvErr(e); return false; }
}
function rvProject(el) {
  const p = Rv.project || {}, again = () => rvShow(rvTabs(), "project");
  const summary = h("textarea", { placeholder: "Ce que tu as compris. Repris au début du rapport Word ou PDF." });
  summary.value = p.summary || "";
  summary.onchange = () => rvSave({ summary: summary.value });
  const add = (what, hint) => {
    const i = h("input", { type: "text", placeholder: hint });
    const go = async () => { if (i.value.trim() && await rvSave({ [what]: { text: i.value.trim() } })) again(); };
    i.addEventListener("keydown", e => { if (e.key === "Enter" && !e.isComposing) go(); });
    return h("div", { class: "rv-add" }, i, h("button", { class: "btn", style: "height:34px", onclick: go }, "Ajouter"));
  };
  const drop = (list, id) => h("button", { class: "icon-btn sm", title: "Supprimer", "aria-label": I18N.t("Supprimer"), html: ICON_X, onclick: async () => { if (await rvSave({ remove: { list, id } })) again(); } });
  const md = t => h("div", { class: "md raw", html: MD.render(String(t || "")) });
  const tasks = rvItems("tasks"), functions = rvItems("functions").filter(f => f.name || f.comment || f.status), structures = rvItems("structures");
  el.append(h("p", { class: "muted" }, "Gardé sur ce PC. CAMRA ne remplace jamais un nom que tu as donné."),
    h("h4", {}, "Conclusions"), summary,
    h("h4", {}, "Avancement ", tasks.length ? h("small", { class: "raw" }, `${tasks.filter(t => t.done).length} / ${tasks.length}`) : null),
    ...tasks.map(t => { const c = h("input", { type: "checkbox", "aria-label": t.text }); c.checked = !!t.done; c.onchange = async () => { if (await rvSave({ task: { id: t.id, text: t.text, done: c.checked } })) again(); }; return h("div", { class: "rv-note" + (t.done ? " done" : "") }, c, raw("span", t.text, "txt"), drop("tasks", t.id)); }),
    add("task", "Ce qu'il reste à comprendre"),
    h("h4", {}, "Notes"), ...rvItems("notes").map(n => h("div", { class: "rv-note" }, n.rva ? raw("small", n.rva, "muted") : null, md(n.text), drop("notes", n.id))), add("note", "Nouvelle note"));
  if (functions.length) el.append(h("h4", {}, "Fonctions étudiées"), rvTable(["Adresse", "Nom", "Ce qu'elle fait", "Avancement"], functions.map(f => h("tr", {}, raw("td", f.rva, "m"), raw("td", f.name || f.original, "m"), raw("td", f.comment), h("td", {}, { todo: "À étudier", doing: "En cours", done: "Comprise" }[f.status] || "")))));
  if (structures.length) el.append(h("h4", {}, "Structures"), ...structures.map(s => h("div", { class: "rv-note" }, h("div", { class: "txt raw" }, h("b", {}, s.name || s.id), h("div", { class: "muted" }, s.description || "")), h("button", { class: "btn sm", onclick: () => rvShow(rvTabs(), "format") }, "Ouvrir"), drop("structures", s.id))));
  for (const s of rvSections()) el.append(h("h4", { class: "raw" }, s.title), md(s.markdown));
  if (Rv.project) el.append(h("div", { style: "margin-top:26px" }, h("button", { class: "btn danger", onclick: async () => {
    if (!await confirmDialog("Supprimer ce projet d'analyse ?", "Tes noms, notes et conclusions sur ce fichier seront perdus. Le fichier lui-même n'est pas touché.", "Supprimer")) return;
    try { await rv("project.delete", { id: Rv.report.sha256 }); Rv.project = null; again(); } catch (e) { rvErr(e); }
  } }, "Supprimer le projet d'analyse")));
}
const rvSections = () => Object.values(Rv.project?.sections || {}).filter(s => s && s.markdown).sort((a, b) => (a.order || 0) - (b.order || 0));
on("reverse.saved", async id => { // l'agent, pendant que la fenêtre est ouverte
  if (!Rv.close || Rv.report?.sha256 !== id) return;
  Rv.project = await rv("project", { id }).catch(() => Rv.project);
  if (Rv.at === "project") rvShow(rvTabs(), "project");
});

/* ------------------------------------------------------------------ format de fichier ou protocole */
async function rvFormat(el, paths) {
  const list = rvItems("structures");
  const clues = await rv("clues", { paths });
  const ask = rvAskButton("Demander le schéma à CAMRA", async () => ({ name: baseName(paths[0]), text: await rv("format.text", { paths }) }),
    "Trouve la structure de ces octets. Propose une description complète, enregistre-la dans le projet d'analyse avec analysis_save (paramètre structure), corrige-la jusqu'à ce que tout corresponde, puis explique chaque champ.");
  const out = h("div");
  const edit = h("textarea", { class: "raw", spellcheck: "false", style: "min-height:180px;font:12px/1.5 var(--mono)", "aria-label": I18N.t("Description") });
  const test = async quiet => {
    let structure;
    try { structure = JSON.parse(edit.value); } catch { return quiet ? null : toast("Cette description n'est pas du JSON valide.", "err"); }
    try { out.replaceChildren(...(await rv("structure", { paths, structure })).map(rvParsed)); return structure; } catch (e) { rvErr(e); return null; }
  };
  const load = s => { edit.value = JSON.stringify({ id: s.id, name: s.name, description: s.description, endian: s.endian || "le", fields: s.fields }, null, 1); return test(true); };
  el.append(h("div", { class: "rv-find" }, h("p", { class: "muted", style: "flex:1;margin:0" }, "Décris un format de fichier ou un message réseau : CAMRA vérifie la description sur les vrais octets."), ask),
    clues.fixed || clues.lengths.length ? h("ul", { class: "muted", style: "margin:0 0 12px;padding-left:18px" }, clues.fixed ? h("li", {}, "Octets identiques partout :", " ", raw("code", clues.fixed)) : null, ...clues.lengths.map(x => h("li", {}, "Longueur possible :", " ", h("span", {}, x)))) : null,
    ...(list.length ? [h("h4", {}, "Structures"), h("div", { class: "rv-acts", style: "justify-content:flex-start;margin:0 0 12px" }, ...list.map(s => h("button", { class: "btn sm raw", onclick: () => load(s) }, s.name || s.id)))] : []),
    out,
    h("details", { style: "margin:14px 0", ...(list.length ? {} : { open: true }) }, h("summary", {}, "Description"), edit, h("div", { class: "btns" }, h("button", { class: "btn", onclick: () => test() }, "Essayer"),
      h("button", { class: "btn primary", onclick: async () => { const s = await test(); if (s && await rvSave({ structure: s })) { toast("Structure enregistrée.", "ok"); if (Rv.at === "format") rvShow(rvTabs(), "format"); } } }, "Enregistrer"))),
    h("h4", {}, "Octets"), h("pre", { class: "rv-code", style: "padding:10px 14px" }, clues.dump));
  if (list.length) await load(list[list.length - 1]);
  else edit.value = JSON.stringify({ id: "header", name: "", endian: "le", fields: [{ name: "magic", type: "bytes", size: 4 }, { name: "length", type: "u32" }] }, null, 1);
}
function rvParsed(r) {
  const bytes = r.bytes.match(/../g) || [], owner = [];
  r.fields.forEach((f, i) => { for (let k = f.offset; k < f.offset + f.size && k < bytes.length; k++) owner[k] = i; });
  return h("div", { style: "margin-bottom:18px" },
    h("div", { class: "rv-badges" }, h("span", { class: "rv-badge " + (r.ok ? "ok" : "bad") }, r.ok ? "Tout correspond" : "Ne correspond pas encore"), h("span", { class: "rv-badge" }, I18N.f("{X} octets lus sur {X}", r.read, r.size))),
    r.error ? h("p", { style: "color:var(--err)" }, raw("span", r.error)) : null,
    h("div", { class: "rv-bytes" }, ...bytes.slice(0, 256).map((b, k) => { const f = r.fields[owner[k]]; return h("span", { class: "raw" + (f ? ` f${owner[k] % 6}${f.error ? " bad" : ""}` : ""), title: f ? f.path : null }, b); })),
    h("div", { style: "height:10px" }),
    rvTable(["Position", "Champ", "Valeur", "Description"], r.fields.slice(0, 200).map(f => h("tr", { class: f.error ? "bad" : null }, raw("td", f.offset, "m"), raw("td", f.path, "m"), raw("td", f.value + (f.error ? `  (${f.error})` : ""), "m"), raw("td", f.description)))));
}
/* Des messages réseau collés en hexadécimal, un par ligne */
function rvPaste() {
  const ta = h("textarea", { class: "raw", spellcheck: "false", style: "font:12px/1.5 var(--mono)", placeholder: "aa 05 01 68 69\naa 07 02 61 62 63 64" });
  const go = async () => {
    try { const path = await rv("messages", { hex: ta.value }); close(); await openReverse(path, "format"); } catch (e) { rvErr(e); }
  };
  const close = modal(h("div", { class: "dialog", style: "width:min(640px,94vw)" }, h("h3", {}, "Format ou protocole"),
    h("p", {}, "Colle des messages en hexadécimal, un par ligne. Dans Wireshark : clic droit, Copier, « en flux hexadécimal ». Plusieurs messages donnent un meilleur résultat."), ta,
    h("div", { class: "btns" }, h("button", { class: "btn", style: "margin-right:auto", onclick: async () => { const [p] = await rvPick(); if (p) { close(); openReverse(p, "format"); } } }, "Choisir un fichier"),
      h("button", { class: "btn", onclick: () => close() }, "Annuler"), h("button", { class: "btn primary", onclick: go }, "Analyser"))));
  setTimeout(() => ta.focus(), 20);
}

/* ------------------------------------------------------------------ comparer deux versions */
function rvCompare(newer) {
  const side = { old: "", new: newer || "" };
  const pick = (key, label) => {
    const b = h("button", { class: "work-folder" }, h("span", {}, h("b", { class: side[key] ? "raw" : null }, side[key] ? baseName(side[key]) : "Choisir un fichier"), raw("small", side[key])), h("span", {}), h("span", { class: "ch" }, "Changer"));
    b.onclick = async () => { const [p] = await rvPick(); if (p) { side[key] = p; b.replaceWith(pick(key, label)); } };
    return b;
  };
  const close = modal(h("div", { class: "dialog" }, h("h3", {}, "Comparer deux versions"), h("p", {}, "Pour voir ce qu'une mise à jour a changé, par exemple une correction de sécurité."),
    h("div", { class: "field" }, h("label", {}, "Ancienne version"), pick("old")), h("div", { class: "field" }, h("label", {}, "Nouvelle version"), pick("new")),
    h("div", { class: "btns" }, h("button", { class: "btn", onclick: () => close() }, "Annuler"), h("button", { class: "btn primary", onclick: () => { if (!side.old || !side.new) return toast("Choisis les deux fichiers.", "err"); close(); openDiff(side.old, side.new); } }, "Comparer"))));
}
async function openDiff(old, neu) {
  const close = rvWindow(raw("h3", baseName(old) + " → " + baseName(neu)), h("small", {}, "Comparaison de deux versions"));
  let d, project;
  try { d = await rv("diff", { old, new: neu }); project = await rv("project", { id: d.new.sha256 }); } catch (e) { if (Rv.close === close) close(); return rvErr(e); }
  if (Rv.close !== close) return;
  Object.assign(Rv, { report: d.new, project });
  rvFoot(h("button", { class: "btn", onclick: () => openDiff(neu, old) }, "Inverser"),
    h("button", { class: "btn", onclick: async () => { if (await rvSave({ other: old, section: { key: "diff", title: I18N.t("Comparaison de deux versions"), markdown: rvDiffText(d) } })) toast("Comparaison gardée dans le projet : elle sera dans le rapport.", "ok"); } }, "Garder dans le projet"),
    h("button", { class: "btn", onclick: () => openReverse(neu) }, "Voir la nouvelle version"),
    rvAskButton("Expliquer les changements", async () => ({ name: baseName(neu), text: await rv("diff.text", { old, new: neu }) }),
      "Explique ce qui a changé entre ces deux versions, et surtout s'il y a une correction de sécurité : quel était le défaut, comment il est corrigé, et comment vérifier qu'on est protégé. Sépare ce qui est prouvé de ce qui est supposé."));
  rvShow([
    { id: "code", label: "Fonctions modifiées", render: el => {
      el.classList.add("split");
      const list = h("div", { class: "rv-list" }), side = h("div", { class: "rv-col" }, h("div", { class: "rv-wait" }, d.changed.length ? "Choisis une fonction pour voir ce qui a changé." : "Aucune fonction modifiée."));
      const show = async (x, b) => {
        for (const o of $$("[aria-current]", list)) o.removeAttribute("aria-current");
        b.setAttribute("aria-current", "true");
        const lines = await rv("diff.code", { old, new: neu, rva: x.new.rva, name: x.new.name });
        side.replaceChildren(h("pre", { class: "rv-code" }, ...lines.map(([m, a, c]) => h("div", { class: m === "+" ? "plus" : m === "-" ? "minus" : m === "~" ? "gap" : null }, h("span", { class: "a" }, (m === "~" ? " " : m) + " "), ...rvLine("", m === "-" ? a : c)))));
      };
      list.append(h("div", { class: "h" }, I18N.f("Identiques : {X}, modifiées : {X}, nouvelles : {X}, disparues : {X}", fmtNum(d.same), fmtNum(d.changedCount), fmtNum(d.addedCount), fmtNum(d.removedCount))), ...(d.note ? [h("div", { class: "h" }, d.note)] : []),
        ...d.changed.map(x => h("button", { onclick: e => show(x, e.currentTarget).catch(rvErr) }, raw("b", x.new.name), h("small", {}, I18N.f("ressemblance {X} %, {X} → {X} instructions", Math.round(x.likeness * 100), x.old.instructions, x.new.instructions)))));
      el.append(h("div", { class: "rv-col" }, list), side);
      const first = $("button", list);
      if (first) return show(d.changed[0], first);
    } },
    { id: "lists", label: "Ajouts et retraits", render: el => {
      const block = (title, items, n) => items.length ? el.append(h("h4", {}, title, " ", h("small", { class: "raw" }, fmtNum(n))), rvTable([], items.slice(0, 200).map(x => h("tr", {}, raw("td", x, "m"))))) : 0;
      block("Fonctions nouvelles", d.added.map(f => `${f.rva}  ${f.name}`), d.addedCount);
      block("Fonctions disparues", d.removed.map(f => `${f.rva}  ${f.name}`), d.removedCount);
      for (const l of d.lists) block(l.title, l.items, l.count);
      if (!el.childNodes.length) el.append(h("p", { class: "muted" }, "Rien d'ajouté ni de retiré."));
    } },
  ]);
}

/* ------------------------------------------------------------------ rapport Word ou PDF : le projet et le rapport, sans appel au modèle */
const rvCell = v => String(v ?? "").replace(/[\r\n]+/g, " ").replace(/([\\|*_`<>\[\]])/g, "\\$1");
const rvMono = v => "`" + String(v ?? "").replace(/[\r\n`|]+/g, " ") + "`";
const rvMdTable = (heads, rows) => `| ${heads.map(x => I18N.t(x)).join(" | ")} |\n|${heads.map(() => "---").join("|")}|\n${rows.map(r => `| ${r.join(" | ")} |`).join("\n")}\n\n`;
function rvDiffText(d) {
  let t = I18N.f("Ancienne version : {X}", rvMono(d.old.sha256)) + "\n\n" + I18N.f("Identiques : {X}, modifiées : {X}, nouvelles : {X}, disparues : {X}", d.same, d.changedCount, d.addedCount, d.removedCount) + "\n\n";
  if (d.changed.length) t += rvMdTable(["Fonctions modifiées", "Adresse", "Ressemblance"], d.changed.slice(0, 40).map(x => [rvMono(x.new.name), x.new.rva, Math.round(x.likeness * 100) + " %"]));
  for (const l of d.lists) t += `**${I18N.t(l.title)}** (${l.count})\n\n${l.items.slice(0, 30).map(x => "- " + rvMono(x)).join("\n")}\n\n`;
  return t;
}
function rvReportText() {
  const r = Rv.report, p = Rv.project || {}, H = t => `\n## ${I18N.t(t)}\n\n`;
  let t = `# ${I18N.f("Analyse de {X}", rvCell(r.name))}\n\n`;
  t += p.summary ? H("Conclusions") + p.summary.trim() + "\n" : "";
  t += H("Fichier étudié") + rvMdTable(["Élément", "Valeur"], [["Nom", r.name], ...rvFacts(r)].map(([k, v]) => [I18N.t(k), /^[0-9a-f]{32,}$/.test(v) ? rvMono(v) : rvCell(v)]));
  if (r.kind === "pe") {
    t += I18N.t(rvSigned(r)[1]) + ". " + Object.entries(RV_PROTECT).filter(([k]) => k in r.protections).map(([k, l]) => `${l} ${I18N.t(r.protections[k] ? "actif" : "absent")}`).join(", ") + ".\n";
    t += H("Sections") + rvMdTable(["Nom", "Adresse", "Taille", "Droits", "Entropie"], r.sections.map(s => [rvMono(s.name), "0x" + s.rva.toString(16), rvSize(s.size), s.flags, s.entropy]));
  }
  const fns = rvItems("functions").filter(f => f.name || f.comment), state = { todo: "À étudier", doing: "En cours", done: "Comprise" };
  if (fns.length) t += H("Fonctions étudiées") + rvMdTable(["Adresse", "Nom", "Ce qu'elle fait", "Avancement"], fns.map(f => [f.rva, rvMono(f.name || f.original), rvCell(f.comment), I18N.t(state[f.status] || "")]));
  for (const s of rvItems("structures")) {
    const rows = [];
    const walk = (fields, pre) => { for (const f of Array.isArray(fields) ? fields.slice(0, 200) : []) { rows.push([rvMono(pre + f.name), rvCell([f.type, f.size != null ? `(${f.size})` : "", f.count != null ? `× ${f.count}` : ""].join(" ").trim()), rvCell(f.value), rvCell(f.description)]); if (f.fields) walk(f.fields, pre + f.name + "."); } };
    walk(s.fields, "");
    t += `\n## ${I18N.t("Structure :")} ${rvCell(s.name || s.id)}\n\n${s.description ? rvCell(s.description) + "\n\n" : ""}` + rvMdTable(["Champ", "Type", "Valeur attendue", "Description"], rows);
  }
  if (rvItems("notes").length) t += H("Notes") + rvItems("notes").map(n => (n.rva ? `**${n.rva}** ` : "") + n.text).join("\n\n") + "\n";
  for (const s of rvSections()) t += `\n## ${rvCell(s.title)}\n\n${s.markdown}\n`;
  if (r.imports?.length) t += H("Imports") + rvMdTable(["Bibliothèque", "Fonctions"], r.imports.slice(0, 80).map(i => [rvMono(i.dll), rvCell(i.functions.slice(0, 40).join(", ") + (i.functions.length > 40 ? ` … +${i.functions.length - 40}` : ""))]));
  if (r.notable.length) t += H("Chaînes les plus parlantes") + rvMdTable(["Position", "Texte"], r.notable.map(s => ["0x" + s.offset.toString(16), rvMono(s.text.slice(0, 200))]));
  if (rvItems("tasks").length) t += H("Avancement") + rvItems("tasks").map(x => `- ${x.done ? "☑" : "☐"} ${rvCell(x.text)}`).join("\n") + "\n";
  return t + `\n---\n\n${I18N.t("Analyse statique faite avec CAMRA : le fichier n'a pas été lancé.")}\n`;
}
async function rvExport(type) {
  try {
    const title = I18N.f("Analyse de {X}", Rv.report.name);
    const { bytes } = await CAMRA_DOCS.make(type, title, rvReportText());
    const path = await rpc("docs.save", { name: `${title}.${type}`, data: toB64(bytes) });
    if (path) toast("Exporté : " + path, "ok");
  } catch (e) { rvErr(e); }
}

/* ------------------------------------------------------------------ accueil, menus, fichiers déposés dans une conversation */
function rvHome() {
  const drop = h("div", { class: "rv-drop" }, h("b", {}, "Dépose un programme ici"),
    h("p", {}, "Un .exe, un .dll ou tout autre fichier. CAMRA le lit sans jamais le lancer et rend un rapport, sans dépenser de tokens."),
    h("div", { class: "rv-acts" }, h("button", { class: "btn primary", onclick: async () => { const [p] = await rvPick(); if (p) openReverse(p); } }, "Choisir un fichier"),
      h("button", { class: "btn", onclick: () => rvCompare() }, "Comparer deux versions"), h("button", { class: "btn", onclick: rvPaste }, "Format ou protocole")));
  drop.addEventListener("dragover", e => { e.preventDefault(); drop.classList.add("over"); });
  drop.addEventListener("dragleave", e => { if (!drop.contains(e.relatedTarget)) drop.classList.remove("over"); });
  drop.addEventListener("drop", e => { e.preventDefault(); drop.classList.remove("over"); if (e.dataTransfer.files.length) rvOpenDropped([...e.dataTransfer.files]); });
  const recent = h("div");
  rv("projects").then(list => {
    if (!list?.length) return;
    recent.append(h("div", { class: "rv-recent" }, ...list.slice(0, 6).map(p => h("button", { onclick: () => openReverse(p.path, "project") }, raw("b", p.title),
      p.functions ? h("small", {}, I18N.f("{X} fonction{s}", p.functions)) : null, p.tasks ? raw("small", `${p.done} / ${p.tasks}`) : null, raw("small", timeAgo(p.updated))))));
  }).catch(() => {});
  return h("div", { class: "rv-home" }, drop, recent, h("p", { class: "muted", style: "text-align:center;font-size:12px" }, "Pour l'analyse, la défense, les CTF et les logiciels que tu as le droit d'étudier."));
}
function showReverse() {
  Work.on = false;
  Rv.on = true;
  if (S.view !== "home" || S.cur) newTab(); else renderHome();
}
const _showWorkRv = showWork;
showWork = function (on) { Rv.on = false; return _showWorkRv(on); };
const _renderHomeRv = renderHome;
renderHome = function () {
  _renderHomeRv();
  const tabs = $("#home-tabs");
  if (!$("[data-on=reverse]", tabs)) tabs.append(h("button", { role: "tab", "data-on": "reverse", onclick: showReverse }, "Reverse"));
  if (Rv.on) for (const b of tabs.children) b.setAttribute("aria-selected", String(b.dataset.on === "reverse"));
  $("#home").classList.toggle("rev", Rv.on);
  if (Rv.on) $("#home-work").replaceChildren(rvHome());
};
COMMANDS.push({ n: "/reverse", d: "Mode Reverse : étudier un programme sans le lancer" });
const _runCommandRv = runCommand;
runCommand = async function (cmd, arg) { return cmd === "/reverse" ? (arg ? openReverse(arg.replace(/^"|"$/g, "")) : showReverse()) : _runCommandRv(cmd, arg); };
const _readTextFileRv = readTextFile;
readTextFile = function (f) { return RV_FILE.test(f.name) ? rvOpenDropped([f]) : _readTextFileRv(f); };
