"use strict";
/* CAMRA Client — assistants du compte camra.fr, les mêmes que dans CAMRA Web : un rôle, des messages de départ et des fichiers,
   que l'on peut partager par lien. L'assistant choisi à l'accueil répond dans les nouvelles conversations ; le site ajoute ses
   consignes à chaque tour (Spaces.cs). Celui d'une autre personne s'ajoute par son lien, après lecture de ses consignes : l'agent
   demande alors l'accord avant chaque action et ne voit pas la mémoire (Agent.cs).
   API : bridge « spaces.call » → camra.fr/api/assistants* (camra-api, assistants.js) ; fichiers par /api/spaces/file*, comme les projets. */

S.assistants = [];         // { id, mine, name, icon, description, instructions, starters, files, conversations, share }
S.assistant = null;        // celui des prochaines conversations
let assistantsAsked = 0, assistantsAt = 0, assistantsBusy = false;
let assistantOpen = null;  // affiché dans Réglages → Assistants

const ASSISTANT_ERRORS = {
  ERR_ASSISTANT_NAME: "Donne un nom à l'assistant (60 caractères au plus).",
  ERR_ASSISTANT_EMPTY: "Écris ses consignes : ce qu'il doit faire et comment.",
  ERR_ASSISTANT_LONG: "Trop long : 8 000 caractères au plus pour les consignes, 300 pour la description.",
  ERR_ASSISTANT_STARTERS: "4 messages de départ au plus, 300 caractères chacun.",
  ERR_ASSISTANT_LIMIT: "Trop d'assistants : supprimes-en un d'abord.",
  ERR_ASSISTANT_GONE: "Cet assistant n'existe pas ou n'est plus partagé.",
};
const assistantErr = e => ASSISTANT_ERRORS[e && e.message] ? I18N.t(ASSISTANT_ERRORS[e.message]) : spaceErr(e);
const accountApi = (path, body) => rpc("spaces.call", body === undefined ? { path } : { path, body });
const assistantById = id => S.assistants.find(a => a.id === id) || null;
const assistantOf = conversation => S.assistants.find(a => a.conversations.includes(conversation)) || null;
const assistantIcon = a => a.icon || "🤖";
const assistantLabel = a => assistantIcon(a) + " " + a.name;

async function loadAssistants() {
  const n = ++assistantsAsked;
  let r = { items: [] };
  if (S.settings.hasKey) { try { r = await accountApi("/api/assistants"); } catch { return; } }   // hors ligne : on garde la dernière liste
  if (n !== assistantsAsked || !r) return;
  assistantsAt = Date.now();
  S.assistants = r.items || [];
  if (S.assistant && !assistantById(S.assistant)) S.assistant = null;
  drawAssistants();
}
function drawAssistants() {
  if (S.view === "home") renderHome();
  if (S.view === "chat" && S.cur) renderHead();
  if (S.view === "settings" && setPage === "assistants") renderSettings();
}
function chooseAssistant(id) { S.assistant = id; drawAssistants(); }
function startWithAssistant(id) { closeSettings(true); S.assistant = id; activate("new"); }

/* Avant le premier message : l'agent demande au site ce que l'assistant ajoute quand son tour commence. */
async function joinAssistant(conversation) {
  const id = S.assistant;
  if (!id) return;
  try { await accountApi("/api/assistants/use", { conversation, assistant: id }); assistantById(id)?.conversations.push(conversation); }
  catch (e) { toast(I18N.t("La conversation continue sans l'assistant :") + " " + assistantErr(e), "err"); }
}

/* ------------------------------------------------------------------ fenêtres */
function editAssistant(a) {
  return new Promise(res => {
    const put = (el, v) => { el.value = v || ""; return el; };
    const icon = put(h("input", { type: "text", maxlength: "16", placeholder: "🤖", title: "Émoji", style: "width:60px;flex:none;text-align:center" }), a?.icon);
    const name = put(h("input", { type: "text", maxlength: "60", placeholder: "Ex. : Prof de C++", style: "flex:1" }), a?.name);
    const desc = put(h("input", { type: "text", maxlength: "300", placeholder: "Ce qu'il fait et pour qui" }), a?.description);
    const instr = put(h("textarea", { maxlength: "8000", style: "min-height:150px", placeholder: "Ex. : tu es un prof patient. Pose des questions pour guider, ne donne la solution que si on la demande deux fois." }), a?.instructions);
    const starters = put(h("textarea", { style: "min-height:76px", placeholder: I18N.t("Interroge-moi sur les pointeurs") + "\n" + I18N.t("Relis mon exercice") }), a?.starters.join("\n"));
    let done = false;
    const finish = v => { if (done) return; done = true; close(); res(v); };
    const save = h("button", { class: "btn primary", onclick: async () => {
      save.disabled = true;
      try {
        const r = await accountApi("/api/assistants", { ...(a ? { id: a.id } : {}), icon: icon.value, name: name.value, description: desc.value, instructions: instr.value, starters: starters.value.split("\n") });
        await loadAssistants();
        finish(r.id);
      } catch (e) { save.disabled = false; toast(assistantErr(e), "err"); }
    } }, "Enregistrer");
    const close = modal(h("div", { class: "dialog as-form" }, h("h3", {}, a ? "Modifier l'assistant" : "Nouvel assistant"),
      a?.share ? h("p", {}, "Cet assistant est partagé : tes changements s'appliquent aussitôt pour tous ceux qui l'utilisent.") : null,
      h("div", { class: "field" }, h("label", {}, "Nom"), h("div", { style: "display:flex;gap:8px" }, icon, name)),
      h("div", { class: "field" }, h("label", {}, "En une phrase"), desc),
      h("div", { class: "field" }, h("label", {}, "Consignes"), instr),
      h("div", { class: "field" }, h("label", {}, "Pour commencer"), starters, h("small", { class: "muted" }, "Un message par ligne, 4 au plus. Ils s'affichent en boutons.")),
      h("div", { class: "btns" }, h("button", { class: "btn", onclick: () => finish(null) }, "Annuler"), save)), () => finish(null));
    setTimeout(() => name.focus(), 10);
  });
}

// le lien : un seul par assistant, toujours sur sa version actuelle
function shareAssistant(id) {
  const box = h("div", { style: "margin-top:12px" });
  const copy = url => { rpc("clipboard.set", { text: url }); toast("Lien copié ✓", "ok"); };
  const draw = () => {
    const a = assistantById(id);
    if (!a) return;
    const set = on => async e => {
      e.currentTarget.disabled = true;
      try { a.share = (await accountApi("/api/assistants/share", { id, on })).share; if (on) copy(a.share.url); else toast("Le lien ne fonctionne plus.", "ok"); } catch (x) { toast(assistantErr(x), "err"); }
      drawAssistants();
      draw();
    };
    if (!a.share) return box.replaceChildren(h("button", { class: "btn primary", onclick: set(true) }, "Créer un lien public"));
    box.replaceChildren(
      h("div", { class: "key-input" }, h("input", { type: "text", value: a.share.url, readonly: true, onfocus: e => e.target.select() }),
        h("button", { class: "btn primary", onclick: () => copy(a.share.url) }, "Copier"), h("button", { class: "btn", onclick: () => rpc("open.external", { url: a.share.url }) }, "Ouvrir ↗")),
      h("p", {}, I18N.f("{X} vue(s)", a.share.views)),
      h("button", { class: "btn danger", onclick: set(false) }, "Ne plus partager"));
  };
  const close = modal(h("div", { class: "dialog", style: "width:min(560px,94vw)" }, h("h3", {}, "Partager l'assistant"),
    h("p", {}, "Toute personne qui a le lien peut lire ses consignes et l'utiliser avec son propre compte Camra. Elle paie ses messages, et tu ne vois pas ses conversations."),
    h("p", {}, "Ses fichiers ne sont pas affichés, mais l'assistant peut en citer le contenu : n'y laisse ni mot de passe, ni clé, ni donnée personnelle."),
    box, h("div", { class: "btns" }, h("button", { class: "btn", onclick: () => close() }, "Fermer"))));
  draw();
}

// ajoute l'assistant de quelqu'un : ses consignes sont montrées d'abord
function addAssistant() {
  const input = h("input", { type: "text", placeholder: "https://camra.fr/s/?id=…", spellcheck: "false" });
  const box = h("div", { style: "margin-top:12px" });
  const look = async () => {
    const id = /(?:^|[?&]id=)([A-Za-z0-9_-]{16})$/.exec(input.value.trim())?.[1];
    let s = null, err = "ERR_ASSISTANT_GONE";
    if (id) { try { s = await accountApi("/api/app/share/" + id); } catch (e) { if (!/NOT_FOUND/.test(e.message)) err = e.message; } }
    if (!s?.assistant) return box.replaceChildren(h("p", { style: "color:var(--err)" }, assistantErr({ message: err })));
    const a = s.assistant;
    const add = h("button", { class: "btn primary", onclick: async () => {
      add.disabled = true;
      try {
        const r = await accountApi("/api/assistants/add", { share: id });
        close();
        await loadAssistants();
        assistantOpen = r.id;
        openSettings("assistants");
      } catch (e) { add.disabled = false; toast(assistantErr(e), "err"); }
    } }, "Ajouter à mes assistants");
    box.replaceChildren(h("h4", { class: "raw" }, (a.icon || "🤖") + " " + s.title), a.description ? h("p", { class: "raw" }, a.description) : "",
      h("div", { class: "card sp-instr raw" }, a.instructions),
      h("p", {}, "Écrit par une autre personne, qui peut le modifier à tout moment. Lis ses consignes et ne lui confie rien de sensible."),
      h("p", {}, "Dans l'app, il demande ton accord avant chaque action et ne voit pas ta mémoire."), add);
  };
  input.addEventListener("keydown", e => { if (e.key === "Enter") look(); });
  const close = modal(h("div", { class: "dialog as-form" }, h("h3", {}, "Ajouter depuis un lien"),
    h("div", { class: "key-input" }, input, h("button", { class: "btn", onclick: look }, "Voir")), box,
    h("div", { class: "btns" }, h("button", { class: "btn", onclick: () => close() }, "Fermer"))));
  setTimeout(() => input.focus(), 10);
}

/* ------------------------------------------------------------------ Réglages → Assistants */
function assistantsPage(page) {
  const a = assistantById(assistantOpen);
  if (!S.settings.hasKey || !a) {
    page.append(h("h2", {}, "Assistants"), h("p", { class: "sub" }, "Un rôle avec ses consignes, ses messages de départ et ses fichiers, commun à l'application et à CAMRA Web. Tu peux le partager par un lien."));
    if (!S.settings.hasKey) { page.append(h("p", { class: "muted" }, "Connecte l'app à ton compte camra.fr pour utiliser les assistants.")); return; }
    page.append(S.assistants.length ? h("div", { class: "card sp-list" }, ...S.assistants.map(x => h("div", { class: "mem-row" },
      h("button", { class: "sp-link raw", title: x.description, onclick: () => { assistantOpen = x.id; renderSettings(); } }, assistantLabel(x)),
      x.mine ? null : h("small", { class: "muted" }, "Par une autre personne"),
      h("button", { class: "btn sm primary", onclick: () => startWithAssistant(x.id) }, "Nouvelle conversation"))))
      : h("p", { class: "muted" }, "Aucun assistant pour l'instant."),
    h("div", { style: "margin-top:12px;display:flex;gap:8px;flex-wrap:wrap" },
      h("button", { class: "btn primary", onclick: async () => { const id = await editAssistant(null); if (id) { assistantOpen = id; renderSettings(); } } }, "Nouvel assistant"),
      h("button", { class: "btn", onclick: addAssistant }, "Ajouter depuis un lien"),
      h("button", { class: "btn", onclick: () => openShop("?kind=assistant") }, "Boutique ↗")));
    return;
  }
  const size = a.files.reduce((n, f) => n + f.size, 0), tok = n => fmtNum(Math.max(1, Math.round(n / 4)));
  const input = h("input", { type: "file", multiple: true, style: "display:none" });
  input.onchange = async () => {
    const list = [...input.files];
    input.value = "";
    if (!list.length) return;
    assistantsBusy = true;
    drawAssistants();
    await addSpaceFiles(a.id, list);
    assistantsBusy = false;
    await loadAssistants();
    drawAssistants();
  };
  const add = h("button", { class: "btn sm", onclick: () => input.click() }, assistantsBusy ? "Lecture du fichier…" : "Ajouter des fichiers");
  add.disabled = assistantsBusy;
  const convs = a.conversations.map(id => S.sessions.get(id)).filter(Boolean).sort((x, y) => y.updatedAt - x.updatedAt);
  page.append(...[
    h("button", { class: "btn sm", onclick: () => { assistantOpen = null; renderSettings(); } }, "← Assistants"),
    h("div", { class: "sp-head" }, h("h2", { class: "raw", style: "flex:1;margin:0" }, assistantLabel(a)),
      a.mine ? h("button", { class: "btn", onclick: () => shareAssistant(a.id) }, a.share ? "Lien de partage" : "Partager") : null,
      h("button", { class: "btn primary", onclick: () => startWithAssistant(a.id) }, "Nouvelle conversation")),
    a.description ? h("p", { class: "sub raw" }, a.description) : null,
    a.mine ? null : h("p", { class: "muted" }, "Créé par une autre personne. Il demande ton accord avant chaque action et ne voit pas ta mémoire Camra."),
    a.shop ? h("p", {}, h("button", { class: "btn sm", onclick: () => openShop("?id=" + a.shop) }, "Voir dans la boutique ↗")) : null,
    h("div", { class: "sp-head" }, h("h4", {}, "Consignes"), a.mine ? h("button", { class: "btn sm", onclick: () => editAssistant(a) }, "Modifier") : null),
    h("div", { class: "card sp-instr raw" }, a.instructions),
    a.starters.length ? h("div", { class: "sp-head" }, h("h4", {}, "Pour commencer")) : null,
    a.starters.length ? h("div", { class: "card sp-list" }, ...a.starters.map(x => h("div", { class: "mem-row" }, h("span", { class: "raw" }, x)))) : null,
    a.mine || a.files.length ? h("div", { class: "sp-head" }, h("h4", {}, "Fichiers"), a.mine ? add : null, input) : null,
    a.files.length ? h("div", { class: "card sp-list" }, ...a.files.map(f => h("div", { class: "mem-row" }, h("span", { class: "raw" }, f.name), h("small", { class: "muted" }, `≈ ${tok(f.size)} tokens`),
      a.mine ? h("button", { class: "btn sm danger", onclick: async e => { e.currentTarget.disabled = true; try { await accountApi("/api/spaces/file/delete", { space: a.id, id: f.id }); } catch (x) { toast(assistantErr(x), "err"); } loadAssistants(); } }, "Supprimer") : null)))
      : a.mine ? h("p", { class: "muted" }, "PDF, Word, Excel, PowerPoint ou texte. Seul le texte est gardé.") : null,
    a.files.length ? h("p", { class: "muted", style: "font-size:12px" }, size <= spaceLimits.inline ? I18N.f("Envoyés en entier avec chaque message (≈ {X} tokens).", tok(size)) : "CAMRA cherche et lit seulement les passages utiles.") : null,
    convs.length ? h("div", { class: "sp-head" }, h("h4", {}, "Conversations")) : null,
    convs.length ? h("div", { class: "card sp-list" }, ...convs.slice(0, 50).map(s => h("div", { class: "mem-row" }, h("button", { class: "sp-link raw", onclick: () => { closeSettings(true); activate(s.id); } }, s.title), h("small", { class: "muted" }, timeAgo(s.updatedAt))))) : null,
    h("div", { style: "margin-top:24px" }, h("button", { class: "btn danger", onclick: async () => {
      const ok = a.mine ? await confirmDialog("Supprimer l'assistant ?", "Ses consignes, ses fichiers et son lien de partage seront supprimés, ici et dans CAMRA Web. Tes conversations sont gardées.", "Supprimer")
        : await confirmDialog("Retirer cet assistant ?", "Tes conversations sont gardées, mais continueront sans lui.", "Retirer");
      if (!ok) return;
      try { await accountApi("/api/assistants/delete", { id: a.id }); } catch (e) { return toast(assistantErr(e), "err"); }
      assistantOpen = null;
      await loadAssistants();
    } }, a.mine ? "Supprimer l'assistant" : "Retirer de ma liste"))].filter(Boolean));
}

const _renderSettingsAs = window.renderSettings;
window.renderSettings = function () {
  _renderSettingsAs();
  if (setPage === "assistants") assistantsPage($("#set-body .set-page"));
};

/* ------------------------------------------------------------------ accueil et en-tête de la conversation */
const _renderHomeAs = renderHome;
renderHome = function () {
  _renderHomeAs();
  let chip = $("#home-assistant");
  if (!chip) { chip = h("button", { class: "project-chip", id: "home-assistant" }); $("#home-space").after(chip); }
  chip.classList.toggle("hidden", !S.settings.hasKey);
  const a = assistantById(S.assistant);
  chip.replaceChildren(h("span", {}, a ? assistantIcon(a) : "🤖"), a ? h("span", { class: "raw" }, a.name) : h("span", {}, "Aucun assistant"));
  chip.onclick = () => {
    const r = chip.getBoundingClientRect();
    showMenu(r.left, r.bottom + 4, [
      { label: "Aucun assistant", check: !a, run: () => chooseAssistant(null) },
      ...S.assistants.slice(0, 12).map(x => ({ label: h("span", { class: "raw" }, assistantLabel(x)), check: x === a, run: () => chooseAssistant(x.id) })),
      "-",
      { label: "Nouvel assistant", run: async () => { const id = await editAssistant(null); if (id) chooseAssistant(id); } },
      { label: "Ajouter depuis un lien", run: addAssistant },
      { label: "Gérer les assistants", run: () => { assistantOpen = a ? a.id : null; openSettings("assistants"); } },
    ]);
  };
  // les messages de départ de l'assistant choisi remplacent les modèles de l'accueil
  if (a && a.starters.length) $("#home-templates").replaceChildren(h("div", { class: "tpl-grid" }, ...a.starters.map(x => h("button", { class: "tpl raw", onclick: () => insertPrompt(x) }, x))));
};
const _renderHeadAs = renderHead;
renderHead = function () {
  _renderHeadAs();
  const a = S.cur && assistantOf(S.cur.id), at = $("#timeline .chat-head .cwd");
  if (a && at) at.before(h("button", { class: "sp-badge raw", title: "Assistant", onclick: () => { assistantOpen = a.id; openSettings("assistants"); } }, assistantLabel(a)));
};

/* ------------------------------------------------------------------ branchement : aux mêmes moments que les projets */
const _loadSpacesAs = loadSpaces;
loadSpaces = function () { loadAssistants(); return _loadSpacesAs(); };
