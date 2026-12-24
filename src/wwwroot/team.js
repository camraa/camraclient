"use strict";
/* CAMRA Client — ce qu'une équipe partage : les conversations que ses membres ont choisi de montrer, lues ici et continuées dans
   une copie à soi. Rien n'est partagé par défaut ; à chaque lecture, le site vérifie que les deux personnes sont encore dans l'équipe.
   Les projets partagés sont dans spaces.js. API : bridge « spaces.call » → camra.fr/api/team/shared* (camra-api, team-share.js).
   La copie est créée sur le PC (Import.cs, source « team ») : elle suit les règles d'un texte écrit par quelqu'un d'autre (Spaces.Foreign). */

const Team = { team: null, items: [], asked: 0 };   // team : { name, people } ou null ; items : { id, title, by, mine, source, space, can_remove, updated }
const TEAM_ERRORS = {
  ERR_SHARE_EMPTY: "Rien à partager : attends une première réponse.",
  ERR_SHARE_TOO_BIG: "Trop long pour être partagé (1 Mo max).",
  ERR_SHARE_FULL: "Trop de conversations partagées avec l'équipe : retires-en quelques-unes.",
  ERR_TEAM_NOT_FOUND: "Tu ne fais partie d'aucune équipe.",
  ERR_NOT_FOUND: "Ce n'est plus partagé avec toi.",
};
const teamErr = e => toast(I18N.t(TEAM_ERRORS[e && e.message] || (e && e.message) || "Erreur"), "err");
const teamApi = (path, body) => rpc("spaces.call", { path: "/api/team/shared" + path, ...(body ? { body } : {}) });
const teamDate = d => new Date(d).toLocaleString(I18N.locale, { dateStyle: "medium", timeStyle: "short" });
const teamBy = s => s.mine ? I18N.t("par toi") : I18N.f("par {X}", s.by);

async function loadTeam() {
  const n = ++Team.asked;
  let r = {};
  // hors ligne, ou site pas encore à jour : on garde la dernière liste
  if (S.settings.hasKey) { try { r = await teamApi("") || {}; } catch { return; } }
  if (n !== Team.asked) return;
  Team.team = r.team || null;
  Team.items = r.items || [];
  drawTeamButton();
  if (S.view === "settings" && setPage === "spaces") renderSettings();
}
function drawTeamButton() {
  let b = $("#side-team");
  if (!b) { b = h("button", { id: "side-team", class: "btn sm", onclick: () => openTeam() }); $("#side-space").after(b); }
  b.classList.toggle("hidden", !Team.items.length);
  b.replaceChildren(h("span", { "aria-hidden": "true" }, "👥"), h("span", {}, "Partagé dans l'équipe"), h("small", { class: "muted raw" }, String(Team.items.length)));
}

/* ------------------------------------------------------------------ liste et lecture */
const teamRows = (list, before) => list.map(s => h("div", { class: "mem-row" },
  h("button", { class: "sp-link raw", onclick: () => { before && before(); readTeam(s.id); } }, s.title || I18N.t("Conversation")),
  h("small", { class: "muted raw" }, teamBy(s) + " · " + timeAgo(new Date(s.updated).getTime()))));
function openTeam() {
  const close = modal(h("div", { class: "dialog", style: "width:min(620px,94vw)" }, h("h3", {}, "Partagé dans l'équipe"),
    h("div", { class: "card sp-list", style: "max-height:60vh;overflow:auto" }, ...teamRows(Team.items, () => close())),
    h("div", { class: "btns" }, h("button", { class: "btn", onclick: () => close() }, "Fermer"))));
}
async function stopTeamShare(s) {
  if (!s.mine && !(await confirmDialog("Ne plus partager", I18N.f("Retirer ce que {X} a partagé avec l'équipe ?", s.by), "Ne plus partager"))) return false;
  await teamApi("/delete", { id: s.id });
  toast("Ce n'est plus partagé avec l'équipe.", "ok");
  await loadTeam();
  return true;
}
const teamLeft = m => [m.files && I18N.f("{X} fichier(s) non partagé(s)", m.files), m.images && I18N.f("{X} image(s) non partagée(s)", m.images)].filter(Boolean).join(" · ");
async function readTeam(id) {
  let s;
  try { s = await teamApi("/" + id); } catch (e) { teamErr(e); loadTeam(); return; }
  const act = (label, cls, run) => {
    const b = h("button", { class: cls }, label);
    b.onclick = async () => { b.disabled = true; try { if (await run() !== false) close(); } catch (e) { teamErr(e); if (e.message === "ERR_NOT_FOUND") { close(); loadTeam(); } } b.disabled = false; };
    return b;
  };
  const close = modal(h("div", { class: "dialog tm-read" }, h("h3", { class: "raw" }, s.title || I18N.t("Conversation")),
    h("p", {}, I18N.f(...(s.mine
      ? ["Voici ce que ton équipe voit (version : {X}). Tes messages suivants n'y sont pas tant que tu ne mets pas le partage à jour.", teamDate(s.updated)]
      : ["Partagé par {X} (version : {X}). Tu peux continuer dans une copie à toi : l'original ne change pas et personne ne voit ta copie.", s.by, teamDate(s.updated)]))),
    h("div", { class: "tm-list" }, ...s.messages.map(m => {
      const body = h("div", { class: "md raw" });
      if (m.role === "user") { body.classList.add("tm-ask"); body.textContent = m.text; } else mdBody(body, m.text);
      return h("div", { class: "tm-msg " + (m.role === "user" ? "tm-user" : "tm-answer") }, m.text ? body : null, teamLeft(m) ? h("small", { class: "muted raw" }, "📎 " + teamLeft(m)) : null);
    })),
    h("div", { class: "btns" }, s.can_remove ? act("Ne plus partager", "btn danger", () => stopTeamShare(s)) : null,
      h("button", { class: "btn", onclick: () => close() }, "Fermer"), act("Continuer dans ma copie", "btn primary", () => copyTeam(id)))));
}
/* relue au moment de copier : si le partage vient d'être coupé, il n'y a pas de copie */
async function copyTeam(share) {
  const s = await teamApi("/" + share), now = Date.now();
  const left = m => [m.files && `${m.files} fichier(s)`, m.images && `${m.images} image(s)`].filter(Boolean).join(" et ");
  const id = [...crypto.getRandomValues(new Uint8Array(6))].map(b => b.toString(16).padStart(2, "0")).join("");
  const r = await rpc("session.import", { from: "team", sessions: [{ id, title: s.title, createdAt: now, updatedAt: now,
    messages: s.messages.map(m => ({ role: m.role, model: m.model, ts: now, content: [m.text, left(m) && `(${left(m)} du message d'origine, non partagés)`].filter(Boolean).join("\n\n") })) }] });
  if (!r.sessions.length) throw new Error("ERR_SHARE_EMPTY");
  for (const x of r.sessions) S.sessions.set(x.id, x);
  if (s.space && spaceById(s.space)) {
    try { await spacesApi("/move", { conversation: id, space: s.space }); spaceById(s.space).conversations.push(id); }
    catch (e) { toast(I18N.t("La conversation n'a pas été mise dans le projet :") + " " + spaceErr(e), "err"); }
  }
  renderSidebar();
  toast("Copie créée : elle n'est visible que par toi.", "ok");
  await activate(id);
}

/* ------------------------------------------------------------------ dans la fenêtre « Partager la conversation » (app3.js) */
function teamShareBox(s, messages) {
  if (!Team.team) return null;
  const box = h("div", {});
  const btn = (label, cls, run) => { const b = h("button", { class: cls }, label); b.onclick = async () => { b.disabled = true; try { await run(); } catch (e) { teamErr(e); } b.disabled = false; draw(); }; return b; };
  const share = said => async () => { await teamApi("", { source: s.id, title: s.title, model: s.model, messages: messages() }); await loadTeam(); toast(said, "ok"); };
  const draw = () => {
    const at = Team.items.find(x => x.mine && x.source === s.id);
    box.replaceChildren(...(at ? [h("p", {}, I18N.f("Partagé avec l'équipe, version : {X}", teamDate(at.updated))),
      h("div", { style: "display:flex;gap:8px;flex-wrap:wrap" }, btn("Mettre à jour", "btn", share("L'équipe voit maintenant la dernière version.")), btn("Ne plus partager", "btn danger", () => stopTeamShare(at)))]
      : [btn("Partager avec l'équipe", "btn primary", share("Partagé avec l'équipe."))]));
  };
  draw();
  return h("section", { class: "tm-share" }, h("h4", {}, I18N.f("Avec ton équipe « {X} »", Team.team.name)),
    h("p", {}, "Seuls les membres de l'équipe peuvent la lire et la continuer dans leur propre copie. Les fichiers joints, les images et les étapes de l'agent ne sont pas partagés."),
    box, h("h4", {}, "Par lien public"));
}

/* ------------------------------------------------------------------ branchement : la liste suit celle des projets */
const _loadSpacesTeam = loadSpaces;
loadSpaces = function () { loadTeam(); return _loadSpacesTeam(); };
