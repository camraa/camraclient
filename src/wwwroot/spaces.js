"use strict";
/* CAMRA Client — projets du compte camra.fr, les mêmes que dans CAMRA Web : consignes, fichiers et conversations.
   À ne pas confondre avec les dossiers dans lesquels l'agent travaille (Réglages → Dossiers).
   Le projet choisi (accueil ou historique) filtre les conversations et reçoit les nouvelles. À chaque tour, l'agent demande
   au site ce que le projet ajoute (Spaces.cs). API : bridge « spaces.call » → camra.fr/api/spaces* (camra-api, spaces.js). */

// { id, name, instructions, files: [{ id, name, size }], conversations: [id], et pour l'équipe : mine, by, team: null | "read" | "edit", can_edit, can_stop, touched }
S.spaces = [];
S.space = null;            // projet choisi
let spaceLimits = { inline: 40000, file: 200000 }, spacesAsked = 0, spacesAt = 0, spacesBusy = false;
let spaceOpen = null;      // projet affiché dans Réglages → Projets

const SPACE_ERRORS = {
  ERR_SPACE_NAME: "Donne un nom au projet (80 caractères au plus).",
  ERR_SPACE_LONG: "Consignes trop longues : 8 000 caractères au plus.",
  ERR_SPACE_LIMIT: "50 projets au plus : supprimes-en un d'abord.",
  ERR_SPACE_FILES: "30 fichiers au plus par projet.",
  ERR_SPACE_FULL: "Le projet est plein : supprime un fichier d'abord.",
  ERR_SPACE_FILE: "Ce fichier ne contient pas de texte.",
  ERR_NOT_FOUND: "Ce projet n'existe plus.",
  ERR_SPACE_READ_ONLY: "Tu peux utiliser ce projet, pas le modifier.",
  ERR_SPACE_CHANGED: "Quelqu'un a modifié les consignes entre-temps. Copie ton texte, ferme cette fenêtre et rouvre-la pour voir la nouvelle version.",
  ERR_TEAM_NOT_FOUND: "Tu ne fais partie d'aucune équipe.",
};
const spaceIcon = p => p && p.team ? "👥" : "📁";
const canEditSpace = p => p.can_edit !== false;   // absent : réponse d'un site plus ancien, sans partage
const spaceErr = e => I18N.t(SPACE_ERRORS[e && e.message] || (e && e.message) || "Erreur");
const spacesApi = (path, body) => rpc("spaces.call", body === undefined ? { path: "/api/spaces" + path } : { path: "/api/spaces" + path, body });
const spaceById = id => S.spaces.find(p => p.id === id) || null;
const spaceOf = conversation => S.spaces.find(p => p.conversations.includes(conversation)) || null;
const inSpace = id => !S.space || !!spaceById(S.space)?.conversations.includes(id);

async function loadSpaces() {
  const n = ++spacesAsked;
  let r = { items: [] };
  if (S.settings.hasKey) { try { r = await spacesApi("?team=1"); } catch { return; } }   // hors ligne : on garde la dernière liste
  if (n !== spacesAsked || !r) return;
  spacesAt = Date.now();
  S.spaces = r.items || [];
  Object.assign(spaceLimits, r.limits);
  if (S.space && !spaceById(S.space)) S.space = null;
  drawSpaces();
}
function drawSpaces() {
  drawSpaceFilter();
  renderSidebar();
  if (S.view === "home") renderHome();
  if (S.view === "chat" && S.cur) renderHead();
  if (S.view === "settings" && setPage === "spaces") renderSettings();
}
function chooseSpace(id) {
  S.space = id;
  // l'agent reprend le dossier de la dernière conversation du projet
  const last = id && [...S.sessions.values()].filter(s => inSpace(s.id) && s.cwd && !s.worktree).sort((a, b) => b.updatedAt - a.updatedAt)[0];
  if (last) S.draft.cwd = last.cwd;
  drawSpaces();
}

/* ------------------------------------------------------------------ conversations d'un projet */
async function joinSpace(id) {
  const sp = S.space;
  if (!sp) return;
  try { await spacesApi("/move", { conversation: id, space: sp }); spaceById(sp)?.conversations.push(id); }
  catch (e) { toast(I18N.t("La conversation n'a pas été mise dans le projet :") + " " + spaceErr(e), "err"); }
}
async function setSpaceOf(id, space) {
  try { await spacesApi("/move", { conversation: id, space }); toast("Conversation déplacée.", "ok"); } catch (e) { toast(spaceErr(e), "err"); }
  await loadSpaces();
}
function moveToSpace(id) {
  const now = spaceOf(id)?.id || null;
  const pick = to => { close(); if (to !== now) setSpaceOf(id, to); };
  const line = (to, name, raw) => h("div", { class: "mem-row" }, h("button", { class: "sp-link" + (raw ? " raw" : ""), "aria-pressed": String(to === now), onclick: () => pick(to) }, name), to === now ? h("b", {}, "✓") : null);
  const close = modal(h("div", { class: "dialog" }, h("h3", {}, "Mettre dans un projet"),
    h("div", { class: "card sp-list", style: "max-height:50vh;overflow:auto" }, line(null, "Aucun projet"), ...S.spaces.map(p => line(p.id, (p.team ? "👥 " : "") + p.name, true))),
    h("div", { class: "btns" }, h("button", { class: "btn", onclick: () => close() }, "Annuler"),
      h("button", { class: "btn primary", onclick: async () => { close(); const n = await editSpace(null); if (n) setSpaceOf(id, n); } }, "Nouveau projet"))));
}

/* ------------------------------------------------------------------ fenêtre : nom et consignes. Rend l'id, ou null */
function editSpace(p) {
  return new Promise(res => {
    const name = h("input", { type: "text", maxlength: "80", placeholder: "Ex. : Refonte de mon site" });
    const instr = h("textarea", { maxlength: "8000", style: "min-height:180px", placeholder: "Ex. : réponds en français, code en C++20, commente peu." });
    name.value = p ? p.name : "";
    instr.value = p ? p.instructions : "";
    let done = false;
    const finish = v => { if (done) return; done = true; close(); res(v); };
    const save = h("button", { class: "btn primary", onclick: async () => {
      save.disabled = true;
      try {
        const r = await spacesApi("", { ...(p ? { id: p.id, was: p.instructions } : {}), name: name.value, instructions: instr.value });
        await loadSpaces();
        finish(r.id);
      } catch (e) { save.disabled = false; toast(spaceErr(e), "err"); }
    } }, "Enregistrer");
    const close = modal(h("div", { class: "dialog", style: "width:min(620px,92vw)" }, h("h3", {}, p ? "Modifier le projet" : "Nouveau projet"),
      h("p", {}, "CAMRA suit les consignes dans chaque conversation du projet, ici et dans CAMRA Web."),
      h("div", { class: "field" }, h("label", {}, "Nom"), name),
      h("div", { class: "field" }, h("label", {}, "Consignes"), instr),
      h("div", { class: "btns" }, h("button", { class: "btn", onclick: () => finish(null) }, "Annuler"), save)), () => finish(null));
    setTimeout(() => name.focus(), 10);
  });
}

/* ------------------------------------------------------------------ fichiers : seul le texte part sur le compte */
const readAs = (f, how) => new Promise((ok, ko) => { const r = new FileReader(); r.onload = () => ok(r.result); r.onerror = () => ko(new Error("Fichier illisible.")); r[how](f); });
async function spaceFileText(f) {
  if (f.size > (DOC_FILE.test(f.name) ? 30e6 : 5e6)) throw new Error("Fichier trop gros.");
  if (DOC_FILE.test(f.name)) return rpc("doc.extract", { name: f.name, data: await readAs(f, "readAsDataURL") });
  const text = await readAs(f, "readAsText");
  if (text.slice(0, 8000).includes("\0")) throw new Error("Format non lisible : PDF, Word, Excel, PowerPoint ou texte.");
  return { text, truncated: false };
}
async function addSpaceFiles(id, files) {
  spacesBusy = true;
  drawSpaces();
  for (const f of files) {
    try {
      const { text, truncated } = await spaceFileText(f);
      await spacesApi("/file", { space: id, name: f.name, text: text.slice(0, spaceLimits.file) });
      if (truncated || text.length > spaceLimits.file) toast(I18N.f("« {X} » est trop long : seul le début a été ajouté.", f.name));
    } catch (e) {
      toast(`${f.name} : ${spaceErr(e)}`, "err");
      if (["ERR_SPACE_FILES", "ERR_NOT_FOUND", "ERR_SPACE_READ_ONLY"].includes(e.message)) break;
    }
  }
  spacesBusy = false;
  await loadSpaces();
  drawSpaces();
}

/* ------------------------------------------------------------------ Réglages → Projets */
function spacesPage(page) {
  const p = spaceById(spaceOpen);
  if (!S.settings.hasKey || !p) {
    page.append(h("h2", {}, "Projets"), h("p", { class: "sub" }, "Un espace avec ses consignes, ses fichiers et ses conversations, commun à l'application et à CAMRA Web."));
    if (!S.settings.hasKey) { page.append(h("p", { class: "muted" }, "Connecte l'app à ton compte camra.fr pour utiliser les projets.")); return; }
    if (S.spaces.length) page.append(h("div", { class: "card sp-list" }, ...S.spaces.map(x => h("div", { class: "mem-row" },
      h("button", { class: "sp-link raw", onclick: () => { spaceOpen = x.id; renderSettings(); } }, spaceIcon(x) + " " + x.name),
      h("button", { class: "btn sm primary", onclick: () => startInSpace(x.id) }, "Nouvelle conversation")))));
    else page.append(h("p", { class: "muted" }, "Aucun projet pour l'instant."));
    page.append(h("div", { style: "margin-top:12px" }, h("button", { class: "btn primary", onclick: async () => { const id = await editSpace(null); if (id) { spaceOpen = id; renderSettings(); } } }, "Nouveau projet")));
    return;
  }
  const size = p.files.reduce((n, f) => n + f.size, 0), tok = n => fmtNum(Math.max(1, Math.round(n / 4)));
  const input = h("input", { type: "file", multiple: true, style: "display:none" });
  input.onchange = () => { const list = [...input.files]; input.value = ""; if (list.length) addSpaceFiles(p.id, list); };
  const convs = p.conversations.map(id => S.sessions.get(id)).filter(Boolean).sort((a, b) => b.updatedAt - a.updatedAt);
  const add = h("button", { class: "btn sm", onclick: () => input.click() }, spacesBusy ? "Lecture du fichier…" : "Ajouter des fichiers");
  add.disabled = spacesBusy;
  const can = canEditSpace(p), shown = Team.items.filter(s => s.space === p.id);
  page.append(...[
    h("button", { class: "btn sm", onclick: () => { spaceOpen = null; renderSettings(); } }, "← Projets"),
    h("div", { class: "sp-head" }, h("h2", { class: "raw", style: "flex:1;margin:0" }, p.name), h("button", { class: "btn primary", onclick: () => startInSpace(p.id) }, "Nouvelle conversation")),
    spaceSharing(p),
    h("div", { class: "sp-head" }, h("h4", {}, "Consignes"), can ? h("button", { class: "btn sm", onclick: () => editSpace(p) }, "Modifier") : null),
    h("div", { class: "card sp-instr" + (p.instructions ? " raw" : " muted") }, p.instructions || "Aucune consigne pour l'instant."),
    h("div", { class: "sp-head" }, h("h4", {}, "Fichiers"), can ? add : null, input),
    p.files.length ? h("div", { class: "card sp-list" }, ...p.files.map(f => h("div", { class: "mem-row" }, h("span", { class: "raw" }, f.name), h("small", { class: "muted" }, `≈ ${tok(f.size)} tokens`),
      !can ? null : h("button", { class: "btn sm danger", onclick: async e => { e.currentTarget.disabled = true; try { await spacesApi("/file/delete", { space: p.id, id: f.id }); } catch (x) { toast(spaceErr(x), "err"); } loadSpaces(); } }, "Supprimer"))))
      : !can ? h("p", { class: "muted" }, "Aucun fichier.") : h("p", { class: "muted" }, "PDF, Word, Excel, PowerPoint ou texte. Seul le texte est gardé."),
    p.files.length ? h("p", { class: "muted", style: "font-size:12px" }, size <= spaceLimits.inline ? I18N.f("Envoyés en entier avec chaque message du projet (≈ {X} tokens).", tok(size)) : "CAMRA cherche et lit seulement les passages utiles.") : null,
    h("div", { class: "sp-head" }, h("h4", {}, "Conversations")),
    p.team ? h("p", { class: "muted" }, "Tes conversations dans ce projet restent privées : l'équipe ne voit que celles que tu partages.") : null,
    convs.length ? h("div", { class: "card sp-list" }, ...convs.slice(0, 50).map(s => h("div", { class: "mem-row" }, h("button", { class: "sp-link raw", onclick: () => { closeSettings(true); activate(s.id); } }, s.title), h("small", { class: "muted" }, timeAgo(s.updatedAt)))))
      : h("p", { class: "muted" }, "Aucune conversation"),
    ...(shown.length ? [h("div", { class: "sp-head" }, h("h4", {}, "Partagé dans l'équipe")), h("div", { class: "card sp-list" }, ...teamRows(shown))] : []),
    p.mine === false ? null : h("div", { style: "margin-top:24px" }, h("button", { class: "btn danger", onclick: async () => {
      if (!(await confirmDialog("Supprimer le projet ?", "Ses consignes et ses fichiers seront supprimés, ici et dans CAMRA Web. Ses conversations sont gardées.", "Supprimer"))) return;
      try { await spacesApi("/delete", { id: p.id }); } catch (e) { return toast(spaceErr(e), "err"); }
      spaceOpen = null;
      await loadSpaces();
    } }, "Supprimer le projet"))].filter(Boolean));
}
/* avec qui le projet est partagé : son propriétaire choisit, celui de l'équipe peut aussi arrêter */
function spaceSharing(p) {
  const put = async share => {
    try { await spacesApi("/team", { id: p.id, share }); toast(share ? "Projet partagé avec l'équipe." : "Le projet est redevenu privé.", "ok"); } catch (e) { toast(spaceErr(e), "err"); }
    await loadSpaces();
    drawSpaces();
  };
  const out = [], mine = p.mine !== false;
  if (mine && (Team.team || p.team)) {
    const name = Team.team?.name || "";
    const sel = h("select", { "aria-label": I18N.t("Qui y a accès") }, h("option", { value: "" }, "Moi seulement"),
      h("option", { value: "read" }, I18N.f("L'équipe {X} : utiliser", name)), h("option", { value: "edit" }, I18N.f("L'équipe {X} : utiliser et modifier", name)));
    sel.value = p.team || "";
    sel.onchange = () => { sel.disabled = true; put(sel.value || null); };
    out.push(h("label", { class: "tm-who" }, h("b", {}, "Qui y a accès"), sel));
  } else if (!mine) {
    out.push(h("p", {}, I18N.f(p.can_edit ? "Projet de {X}, partagé avec l'équipe. Tu peux modifier ses consignes et ses fichiers." : "Projet de {X}, partagé avec l'équipe. Tu peux l'utiliser, pas le modifier.", p.by)),
      h("p", { class: "muted" }, "Ces consignes viennent d'une autre personne : ici, CAMRA n'utilise pas ta mémoire et, sur ton PC, demande ton accord avant chaque action."));
    if (p.can_stop) out.push(h("button", { class: "btn sm danger", onclick: async () => { if (await confirmDialog("Ne plus partager", I18N.f("Retirer ce que {X} a partagé avec l'équipe ?", p.by), "Ne plus partager")) put(null); } }, "Ne plus partager"));
  }
  // modifié par quelqu'un d'autre : limité tant que son propriétaire ne l'a pas relu
  if (mine && p.touched) out.push(h("p", {}, "Quelqu'un de l'équipe a modifié ce projet. Tant que tu n'as pas relu ses consignes, CAMRA n'y utilise pas ta mémoire et demande ton accord avant chaque action sur ton PC."),
    h("button", { class: "btn sm", onclick: async e => {
      e.currentTarget.disabled = true;
      try { await spacesApi("", { id: p.id, name: p.name, instructions: p.instructions, was: p.instructions }); } catch (x) { toast(spaceErr(x), "err"); }
      loadSpaces();
    } }, "J'ai relu, c'est bon"));
  return out.length ? h("div", { class: "card tm-card" }, ...out) : null;
}
function startInSpace(id) { closeSettings(true); chooseSpace(id); activate("new"); }

const _renderSettingsSp = window.renderSettings;
window.renderSettings = function () {
  _renderSettingsSp();
  if (setPage === "spaces") spacesPage($("#set-body .set-page"));
};

/* ------------------------------------------------------------------ accueil, historique, en-tête de la conversation */
function drawSpaceFilter() {
  const sel = $("#side-space");
  sel.classList.toggle("hidden", !S.spaces.length);
  sel.replaceChildren(h("option", { value: "" }, "Tous les projets"), ...S.spaces.map(p => h("option", { value: p.id, class: "raw" }, (p.team ? "👥 " : "") + p.name)));
  sel.value = S.space || "";
  sel.onchange = () => chooseSpace(sel.value || null);
}
const _renderHomeSp = renderHome;
renderHome = function () {
  _renderHomeSp();
  let chip = $("#home-space");
  if (!chip) { chip = h("button", { class: "project-chip", id: "home-space" }); $("#home-project").after(chip); }
  chip.classList.toggle("hidden", !S.settings.hasKey);
  const p = spaceById(S.space);
  chip.replaceChildren(h("span", {}, spaceIcon(p)), p ? h("span", { class: "raw" }, p.name) : h("span", {}, "Aucun projet"));
  chip.onclick = () => {
    const r = chip.getBoundingClientRect();
    showMenu(r.left, r.bottom + 4, [
      { label: "Aucun projet", check: !p, run: () => chooseSpace(null) },
      ...S.spaces.slice(0, 12).map(x => ({ label: h("span", { class: "raw" }, x.name), check: x === p, run: () => chooseSpace(x.id) })),
      "-",
      { label: "Nouveau projet", run: async () => { const id = await editSpace(null); if (id) chooseSpace(id); } },
      p ? { label: "Consignes et fichiers", run: () => { spaceOpen = p.id; openSettings("spaces"); } } : { label: "Gérer les projets", run: () => { spaceOpen = null; openSettings("spaces"); } },
    ]);
  };
};
const _renderHeadSp = renderHead;
renderHead = function () {
  _renderHeadSp();
  const p = S.cur && spaceOf(S.cur.id), at = $("#timeline .chat-head .cwd");
  if (p && at) at.before(h("button", { class: "sp-badge raw", title: "Projet", onclick: () => { spaceOpen = p.id; openSettings("spaces"); } }, spaceIcon(p) + " " + p.name));
};

/* ------------------------------------------------------------------ branchement */
const _initSp = init;
init = async function () {
  await _initSp();
  loadSpaces();
  // changés dans CAMRA Web ou sur un autre PC
  window.addEventListener("focus", () => { if (Date.now() - spacesAt > 60_000) loadSpaces(); });
};
// clé changée ou retirée dans les réglages : ce sont les projets d'un autre compte
const _refreshAccountSp = refreshAccount;
let spacesKey = null;
refreshAccount = function (...a) {
  const k = S.settings.hasKey ? S.settings.keyMasked : "";
  if (spacesKey !== null && k !== spacesKey) loadSpaces();
  spacesKey = k;
  return _refreshAccountSp(...a);
};
on("link.status", d => { if (d && d.status === "approved") setTimeout(loadSpaces, 500); });
on("sync.status", d => { if (d && d.pulled) loadSpaces(); });
