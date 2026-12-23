"use strict";
/* CAMRA Client — retrouver et classer ses conversations : dossiers, épingles, favoris, recherche dans les messages, branches, export.
   Dossiers, épingles et favoris sont ceux du compte, les mêmes que dans CAMRA Web (bridge « library.call » → camra-api, library.js).
   Sans compte, seule l'épingle marche : elle est gardée dans la conversation, comme avant. Un dossier range seulement ;
   un projet (spaces.js) ajoute des consignes et des fichiers. La recherche se fait sur ce PC (Search.cs). */

const Lib = { ready: false, folders: [], marks: new Map(), view: null, asked: 0, at: 0, key: null };   // view : null, "fav" ou l'id d'un dossier
const LIB_ERRORS = {
  ERR_FOLDER_NAME: "Donne un nom au dossier (60 caractères au plus).",
  ERR_FOLDER_LIMIT: "100 dossiers au plus : supprimes-en un d'abord.",
  ERR_LIBRARY_FULL: "Trop de conversations classées : retires-en quelques-unes.",
  ERR_NOT_FOUND: "Ce dossier n'existe plus.",
};
const libErr = e => toast(I18N.t(LIB_ERRORS[e && e.message] || (e && e.message) || "Erreur"), "err");
const libApi = (path, body) => rpc("library.call", { path: "/api/library" + path, ...(body ? { body } : {}) });
const markOf = id => Lib.marks.get(id) || { folder: null, pinned: false, favorite: false };
const isPinned = s => Lib.ready ? markOf(s.id).pinned : !!s.pinned;

function libUse(r) {
  Lib.folders = r.folders || [];
  Lib.marks = new Map((r.marks || []).map(m => [m.id, m]));
  Lib.ready = true;
  if (Lib.view && Lib.view !== "fav" && !Lib.folders.some(f => f.id === Lib.view)) Lib.view = null;
}
async function loadLibrary() {
  const n = ++Lib.asked, key = S.settings.hasKey ? S.settings.keyMasked || "" : "", kept = "camra.library";
  if (key !== Lib.key) {                                               // un autre compte, ou plus de compte
    Object.assign(Lib, { key, ready: false, folders: [], marks: new Map(), view: null });
    try { const c = JSON.parse(localStorage.getItem(kept) || "null"); if (key && c && c.key === key) libUse(c); } catch { }
  }
  if (key) {
    let r;
    try { r = await libApi(""); } catch { r = null; }                  // hors ligne : la dernière liste connue
    if (n !== Lib.asked) return;
    if (r) {
      Lib.at = Date.now();
      libUse(r);
      await sendOldPins(key);
      if (n !== Lib.asked) return;
      try { localStorage.setItem(kept, JSON.stringify({ key, folders: Lib.folders, marks: [...Lib.marks.values()] })); } catch { }
    }
  }
  renderSidebar();
}
// les épingles posées avant les dossiers partent une fois sur le compte
async function sendOldPins(key) {
  const flag = "camra.pinsSent." + key;
  if (localStorage.getItem(flag)) return;
  for (const s of S.sessions.values()) {
    if (!s.pinned || markOf(s.id).pinned) continue;
    try { await libApi("/mark", { conversation: s.id, pinned: true }); } catch { return; }      // la prochaine fois
    Lib.marks.set(s.id, { ...markOf(s.id), id: s.id, pinned: true });
  }
  localStorage.setItem(flag, "1");
}
// affiché tout de suite, repris si le site refuse
async function setMark(id, change) {
  const before = Lib.marks.get(id);
  Lib.asked++;                                                         // une liste demandée avant ce changement est périmée
  Lib.marks.set(id, { ...markOf(id), id, ...change });
  renderSidebar();
  try { await libApi("/mark", { conversation: id, ...change }); }
  catch (e) { if (before) Lib.marks.set(id, before); else Lib.marks.delete(id); renderSidebar(); libErr(e); }
}
function togglePin(id) {
  const s = S.sessions.get(id);
  return Lib.ready ? setMark(id, { pinned: !isPinned(s) }) : updateSession(id, { pinned: !s.pinned });
}

/* ------------------------------------------------------------------ dossiers */
function libraryMenu(id) {
  const m = markOf(id);
  return [
    { label: m.favorite ? "Retirer des favoris" : "Ajouter aux favoris", disabled: !Lib.ready, run: () => setMark(id, { favorite: !m.favorite }) },
    { label: "Mettre dans un dossier", disabled: !Lib.ready, sub: [
      ...(Lib.folders.length ? [{ label: "Aucun dossier", check: !m.folder, run: () => setMark(id, { folder: null }) }] : []),
      ...Lib.folders.map(f => ({ label: h("span", { class: "raw" }, f.name), check: m.folder === f.id, run: () => setMark(id, { folder: f.id }) })),
      { label: "Nouveau dossier…", run: async () => { const f = await editFolder(); if (f) setMark(id, { folder: f }); } }] },
  ];
}
async function editFolder(f) {
  const name = await promptDialog(f ? "Renommer le dossier" : "Nouveau dossier", "", f ? f.name : "");
  if (name == null || !name.trim()) return null;
  try { const r = await libApi("/folder", { ...(f ? { id: f.id } : {}), name: name.trim() }); await loadLibrary(); return r.id; }
  catch (e) { libErr(e); return null; }
}
async function removeFolder(f) {
  if (!(await confirmDialog("Supprimer le dossier ?", "Ses conversations sont gardées.", "Supprimer"))) return;
  try { await libApi("/folder/delete", { id: f.id }); } catch (e) { return libErr(e); }
  loadLibrary();
}
function drawLibrary() {
  const box = $("#side-lib"), fav = Lib.view === "fav" || [...Lib.marks.values()].some(m => m.favorite);
  box.classList.toggle("hidden", !Lib.ready || (!fav && !Lib.folders.length));
  const pick = (v, label, menu) => h("button", { class: "lib-chip" + (menu ? " raw" : ""), "aria-pressed": String(Lib.view === v), onclick: () => { Lib.view = Lib.view === v ? null : v; renderSidebar(); }, oncontextmenu: menu }, label);
  const f = Lib.folders.find(x => x.id === Lib.view);
  box.replaceChildren(...[fav ? pick("fav", "★ Favoris") : null,
    ...Lib.folders.map(x => pick(x.id, x.name, e => { e.preventDefault(); showMenu(e.clientX, e.clientY, [{ label: "Renommer", run: () => editFolder(x) }, { label: "Supprimer", danger: true, run: () => removeFolder(x) }]); })),
    f ? h("div", { class: "lib-acts" }, h("button", { onclick: () => editFolder(f) }, "Renommer"), h("button", { onclick: () => removeFolder(f) }, "Supprimer")) : null].filter(Boolean));
}

/* ------------------------------------------------------------------ historique : tri, filtre et recherche dans les messages */
const Find = { q: "", items: new Map(), timer: 0 };
function findSoon(q) {
  clearTimeout(Find.timer);
  Object.assign(Find, { q, items: new Map() });
  if (q.length < 2) return;
  Find.timer = setTimeout(async () => {
    let r;
    try { r = await rpc("search.sessions", { q }); } catch (e) { return toast(e.message, "err"); }
    if (Find.q !== q || !r) return;
    Find.items = new Map(r.items.map(x => [x.id, x]));
    renderSidebar();
  }, 250);
}
function sideItems(q, arch) {
  drawLibrary();
  if (Find.q !== q.trim()) findSoon(q.trim());
  const inView = id => !Lib.view || (Lib.view === "fav" ? markOf(id).favorite : markOf(id).folder === Lib.view);
  const all = [...S.sessions.values()].filter(s => !s.private && !!s.archived === arch && inSpace(s.id) && inView(s.id)
    && (!q || s.title.toLowerCase().includes(q) || (s.cwd || "").toLowerCase().includes(q) || Find.items.has(s.id)))
    .sort((a, b) => (isPinned(b) - isPinned(a)) || (b.updatedAt - a.updatedAt));
  const view = JSON.stringify([q, arch, Lib.view, $("#side-space")?.value]);
  if (view !== Side.view) Object.assign(Side, { view, rows: SIDE_ROWS });
  Side.more = all.length - Side.rows;
  return all.slice(0, Side.rows);
}
// un import peut amener des milliers de conversations : les plus anciennes s'affichent sur demande
const SIDE_ROWS = 200, Side = { view: "", rows: SIDE_ROWS, more: 0 };
const _renderSidebarLib = renderSidebar;
renderSidebar = function () {
  Side.more = 0;
  _renderSidebarLib();
  if (Side.more > 0) $("#side-list").append(h("button", { class: "btn sm lib-older", onclick: () => { Side.rows += SIDE_ROWS; renderSidebar(); } }, I18N.f("Afficher les plus anciennes ({X})", Side.more)));
};
// l'étoile sur la ligne, et sous elle les passages trouvés
function sideExtras(el, s) {
  if (markOf(s.id).favorite) el.querySelector(".t").prepend(h("span", { class: "lib-star", title: "Favori" }, "★ "));
  return (Find.items.get(s.id)?.hits || []).map(x => h("button", { class: "lib-hit raw", onclick: () => openAt(s.id, x.index) }, x.parts.map(([text, found]) => found ? h("mark", {}, text) : text.replace(/\*\*|`/g, ""))));
}
async function openAt(id, index) {
  await activate(id);
  const el = $$("#timeline [data-at]").find(x => Number(x.dataset.at) >= index);   // une étape sans bulle est suivie de sa réponse
  if (!el) return;
  el.scrollIntoView({ block: "start" });
  el.classList.add("lib-flash");
  setTimeout(() => el.classList.remove("lib-flash"), 2000);
}

/* ------------------------------------------------------------------ branches : l'original ne change pas (« Revenir ici », lui, coupe la conversation) */
const FILE_BLOCK = /(?:^|\n\n)Fichier joint : ([^\n]+)\n```\n([\s\S]*?)\n```(?=\n\nFichier joint : |\n\n\[Skill «|\s*$)/g;
function questionOf(m) {
  const files = [], images = Array.isArray(m.content) ? m.content.filter(p => p.type === "image_url").map(p => p.image_url.url) : [];
  const text = msgText(m.content).replace(/\n\n\[Skill «[\s\S]*$/, "").replace(FILE_BLOCK, (_, name, body) => { files.push({ name, text: body }); return ""; }).trim();
  return { text, files, images };
}
async function branchAt(index, edit) {
  const from = S.cur, q = edit ? questionOf(from.messages[index]) : null;
  let sum;
  try { sum = await rpc("session.branch", { id: from.id, index, edit }); } catch (e) { return toast(e.message, "err"); }
  S.sessions.set(sum.id, sum);
  const folder = markOf(from.id).folder, space = spaceOf(from.id);
  if (folder) setMark(sum.id, { folder });
  if (space) { try { await spacesApi("/move", { conversation: sum.id, space: space.id }); space.conversations.push(sum.id); } catch (e) { toast(spaceErr(e), "err"); } }
  await activate(sum.id);
  const ta = $("#input");
  if (q && ta) {
    S.attachments = [...q.images.map((image, i) => ({ name: `image-${i + 1}.png`, image })), ...q.files];
    renderAttachments();
    ta.value = q.text;
    ta.dispatchEvent(new Event("input"));
  }
  ta?.focus();
  toast("Nouvelle branche : la conversation d'origine n'a pas changé.", "ok");
}
const _appendMessageLib = appendMessage;
appendMessage = function (m, index, animate) {
  const tl = $("#timeline"), last = () => { const live = $("#live"); return live && live.parentElement === tl ? live.previousElementSibling : tl.lastElementChild; };
  const before = last();
  _appendMessageLib(m, index, animate);
  const el = last();
  if (!el || el === before || typeof index !== "number") return;
  el.dataset.at = String(index);
  if (m.role === "user" && !m.shell) (el.firstElementChild || el).append(h("div", { class: "rw-row" }, $(".rewind", el), h("button", { class: "rewind", title: "Réécrire ce message dans une nouvelle conversation, sans toucher à celle-ci", onclick: () => branchAt(index, true) }, "⑂ Modifier dans une branche")));
  else if (m.role === "assistant" && !m.error && !(m.tool_calls || []).length) $(".meta", el)?.append(h("button", { title: "Nouvelle conversation qui garde tout jusqu'ici, sans toucher à celle-ci", onclick: () => branchAt(index + 1, false) }, "⑂ Repartir d'ici"));
};
const _renderHeadLib = renderHead;
renderHead = function () {
  _renderHeadLib();
  const from = S.cur && S.sessions.get(S.cur.branchOf), at = $("#timeline .chat-head .cwd");
  if (from && at) at.before(h("button", { class: "sp-badge raw", title: I18N.t("Ouvrir la conversation d'origine"), onclick: () => activate(from.id) }, "⑂ " + from.title));
};

/* ------------------------------------------------------------------ export */
const exportItems = id => [
  { label: "Exporter en PDF…", run: () => exportAs(id, "pdf") },
  { label: "Exporter en Word…", run: () => exportAs(id, "docx") },
  { label: "Exporter en Markdown…", run: () => exportAs(id, "md") },
];
const questionHtml = m => { const q = questionOf(m), names = [...q.files.map(f => f.name), ...q.images.map(() => I18N.t("image jointe"))]; return `<p style="white-space:pre-wrap;margin:0">${esc(q.text)}</p>` + (names.length ? `<p>📎 ${esc(names.join(", "))}</p>` : ""); };
// questions et réponses, sans les étapes de l'agent
function toDocx(s) {
  const node = html => { const t = document.createElement("template"); t.innerHTML = html; return t.content; };   // un modèle ne charge et n'exécute rien
  const items = (s.messages || []).filter(m => !m.error && !m.shell && msgText(m.content).trim() + (m.role === "user" ? questionOf(m).images.join("") : "") && (m.role === "user" || m.role === "assistant"))
    .map(m => m.role === "user" ? { who: I18N.t("Question"), node: node(questionHtml(m)) } : { who: Models.pretty(m.model || s.model), node: node(MD.render(msgText(m.content))) });
  return CAMRA_DOCX({ title: s.title, sub: Models.pretty(s.model) + " · " + new Date().toLocaleDateString(I18N.locale), items });
}
async function exportAs(id, ext) {
  try {
    const s = S.cur && S.cur.id === id ? S.cur : await rpc("session.get", { id });
    let data;
    if (ext === "docx") { const bytes = toDocx(s); data = ""; for (let i = 0; i < bytes.length; i += 32768) data += String.fromCharCode(...bytes.subarray(i, i + 32768)); data = btoa(data); }
    const p = await rpc("session.export", { id, ext, ...(data ? { data } : { markdown: ext === "pdf" ? toHtml(s, true) : toMarkdown(s) }) });
    if (p) toast("Exporté : " + p, "ok");
  } catch (e) { toast(e.message, "err"); }
}

/* ------------------------------------------------------------------ branchement */
const _initLib = init;
init = async function () {
  await _initLib();
  loadLibrary();
  // changés dans CAMRA Web ou sur un autre PC
  window.addEventListener("focus", () => { if (Date.now() - Lib.at > 60_000) loadLibrary(); });
};
const _refreshAccountLib = refreshAccount;
refreshAccount = function (...a) {
  if (Lib.key !== null && (S.settings.hasKey ? S.settings.keyMasked || "" : "") !== Lib.key) loadLibrary();
  return _refreshAccountLib(...a);
};
on("sync.status", d => { if (d && d.pulled) loadLibrary(); });
