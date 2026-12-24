"use strict";
/* CAMRA Client — v0.12 : skills du compte camra.fr.
   - Skills officiels (publiés depuis l'admin de camra.fr) et skills perso du compte : les mêmes que dans CAMRA Web.
   - Seul l'index (nom + description) est chargé, au démarrage puis toutes les 30 min. Le contenu d'un skill n'est
     téléchargé qu'au moment où le message qui le cite ($nom) est envoyé : rien n'est ajouté au contexte de base.
   - Un skill peut déclarer les serveurs MCP dont il a besoin : la page Skills montre s'ils sont connectés et
     l'envoi prévient s'il en manque.
   - Import d'un SKILL.md depuis un lien GitHub (ou collé), et bibliothèques connues.
   Priorité des noms : skill de cet appareil > skill perso du compte > skill officiel > skill d'un plugin (plugins.js) > skill intégré.
   - Skills de la boutique (camra.fr/boutique/) : ajoutés et retirés, jamais modifiés ici. Ils viennent d'une autre personne :
     l'agent demande l'accord avant chaque action dans la conversation qui en cite un (Spaces.cs).
   API : bridge « skills.call » → camra.fr/api/skills* avec la clé liée (SiteClient.Skills). */

S.acctSkills = [];            // index du compte : { name, description, mcp, scope: "mine" | "official" | "shop", shop, updated }
S.skillCache = {};            // name -> { content, updated } (contenu téléchargé)
let skillsLoadedAt = 0;

const SKILL_ERRORS = {
  ERR_SKILL_NAME: "Nom invalide : lettres, chiffres, - et _ (40 au plus).",
  ERR_SKILL_EMPTY: "Le skill est vide.",
  ERR_SKILL_TOO_LONG: "Skill trop long (60 000 caractères au plus).",
  ERR_SKILL_URL: "Lien non pris en charge : utilise un lien GitHub (dossier ou SKILL.md).",
  ERR_SKILL_FETCH: "Impossible de lire un SKILL.md à cette adresse.",
  ERR_SKILL_LIMIT: "Limite de 100 skills atteinte sur ton compte.",
  ERR_NOT_FOUND: "Skill introuvable.",
};
const skillErr = e => I18N.t(SKILL_ERRORS[e && e.message] || (e && e.message) || "Erreur");
const skillsApi = (path, body) => rpc("skills.call", body === undefined ? { path } : { path, body });

async function loadAcctSkills(force) {
  if (!S.settings.hasKey) { S.acctSkills = []; return; }
  if (!force && Date.now() - skillsLoadedAt < 30 * 60_000) return;
  try {
    const r = await skillsApi("/api/skills?shared=1");
    S.acctSkills = (r && r.items) || [];
    skillsLoadedAt = Date.now();
    for (const [n, c] of Object.entries(S.skillCache)) {
      const it = S.acctSkills.find(s => s.name === n);
      if (!it || it.updated !== c.updated) delete S.skillCache[n];
    }
  } catch { /* hors ligne : on garde la dernière liste */ }
}

const _allSkills2 = allSkills;
allSkills = () => {
  const base = _allSkills2();                                   // skills de cet appareil + intégrés
  const local = new Set((S.settings.skills || []).map(s => s.name.toLowerCase()));
  const acct = S.acctSkills.filter(s => !local.has(s.name)).map(s => ({
    name: s.name, description: s.description, mcp: s.mcp || [], scope: s.scope, shop: s.shop, account: true,
    content: S.skillCache[s.name] ? S.skillCache[s.name].content : undefined,
  }));
  const names = new Set(acct.map(s => s.name));
  return [...base.filter(s => !(s.builtin && names.has(s.name.toLowerCase()))), ...acct].sort((a, b) => a.name.localeCompare(b.name));
};

async function skillContent(name) {
  const it = S.acctSkills.find(s => s.name === name);
  if (S.skillCache[name] && (!it || S.skillCache[name].updated === it.updated)) return S.skillCache[name].content;
  const r = await skillsApi("/api/skills/item/" + encodeURIComponent(name) + "?shared=1");
  S.skillCache[name] = { content: r.content, updated: r.updated };
  return r.content;
}

const mcpConnected = name => (S.settings.mcpServers || []).some(s => s.enabled && s.name.toLowerCase() === String(name).toLowerCase());

/* l'envoi : télécharge le contenu des skills du compte cités, puis app2 les ajoute au message */
const _submit9 = submit;
submit = async function () {
  const ta = $("#input");
  const text = ta ? ta.value : "";
  if (text.trim() && !/^\s*[!/]/.test(text) && /(^|\s)\$[a-z0-9]/i.test(text)) {
    const names = [];
    text.replace(/(^|\s)\$([a-z0-9_-]+)/gi, (m, p, n) => { n = n.toLowerCase(); if (!names.includes(n)) names.push(n); return m; });
    const local = new Set((S.settings.skills || []).map(s => s.name.toLowerCase()));
    const missing = [];
    for (const n of names.slice(0, 5)) {
      const it = S.acctSkills.find(s => s.name === n);
      if (!it || local.has(n)) continue;
      try { await skillContent(n); } catch (e) { toast(I18N.f("Skill ${X} indisponible : ", n) + skillErr(e), "err"); }
      for (const m of it.mcp || []) if (!mcpConnected(m) && !missing.includes(m)) missing.push(m);
    }
    if (missing.length) toast(I18N.f("Ce skill utilise un serveur MCP pas encore connecté : {X}. Extensions → MCP pour l'ajouter.", missing.join(", ")), "err");
  }
  return _submit9();
};

/* ------------------------------------------------------------------ fenêtres : modifier, importer, bibliothèques */
function skillEditDialog(skill, { title, note } = {}) {
  return new Promise(res => {
    const name = h("input", { type: "text", value: skill ? skill.name : "", placeholder: "ex. driver-kmdf" });
    const desc = h("input", { type: "text", value: skill ? skill.description || "" : "", placeholder: I18N.t("Une ligne qui explique quand l'utiliser") });
    const mcp = h("input", { type: "text", value: skill && skill.mcp ? skill.mcp.join(", ") : "", placeholder: I18N.t("ex. github (facultatif)") });
    const body = h("textarea", { placeholder: I18N.t("Les instructions envoyées au modèle quand tu tapes $nom"), style: "min-height:220px;font:12.5px var(--mono)" });
    body.value = skill ? skill.content || "" : "";
    let done = false;
    const finish = v => { if (done) return; done = true; close(); res(v); };
    const ok = () => {
      const n = name.value.trim().replace(/^\$/, "").toLowerCase();
      if (!SKILL_NAME.test(n)) return toast("Nom invalide : lettres, chiffres, - et _ uniquement.", "err");
      if (!body.value.trim()) return toast("Le contenu du skill est vide.", "err");
      finish({ name: n, description: desc.value.trim(), content: body.value.trim(), mcp: mcp.value.split(/[,\s]+/).filter(Boolean), source: skill && skill.source || undefined });
    };
    const dlg = h("div", { class: "dialog", style: "width:min(680px,94vw)" }, h("h3", {}, title || (skill ? "Modifier le skill" : "Nouveau skill")),
      h("p", {}, note || "Un skill est un bloc d'instructions réutilisable. Tape $nom dans le champ de saisie pour l'ajouter à ton message."),
      skill && skill.source ? h("p", { class: "muted", style: "font-size:12px" }, I18N.t("Importé depuis") + " " + skill.source) : null,
      skill && skill.truncated ? h("p", { style: "color:var(--err);font-size:12px" }, "Contenu coupé à 60 000 caractères : vérifie la fin.") : null,
      h("div", { class: "field" }, h("label", {}, "Nom"), name),
      h("div", { class: "field" }, h("label", {}, "Description"), desc),
      h("div", { class: "field" }, h("label", {}, "Instructions"), body),
      h("div", { class: "field" }, h("label", {}, "Serveurs MCP nécessaires"), mcp),
      h("div", { class: "btns" }, h("button", { class: "btn", onclick: () => finish(null) }, "Annuler"), h("button", { class: "btn primary", onclick: ok }, "Enregistrer")));
    const close = modal(dlg, () => finish(null));
    setTimeout(() => (skill ? body : name).focus(), 10);
  });
}

async function saveToAccount(v) {
  try {
    const r = await skillsApi("/api/skills/mine", { name: v.name, description: v.description, content: v.content, mcp: v.mcp || [], source: v.source });
    delete S.skillCache[r.name];
    await loadAcctSkills(true);
    toast(I18N.f("Skill ${X} enregistré sur ton compte.", r.name), "ok");
    return true;
  } catch (e) { toast(skillErr(e), "err"); return false; }
}
async function saveLocal(v, replaceName) {
  const user = (S.settings.skills || []).filter(s => s.name !== replaceName && s.name !== v.name);
  await saveSettings({ skills: [...user, { name: v.name, description: v.description, content: v.content, builtin: false }] });
  toast(I18N.f("Skill ${X} ajouté.", v.name), "ok");
}
async function newSkill(prefill) {
  const v = await skillEditDialog(prefill || null, prefill ? { title: "Vérifie le skill importé" } : {});
  if (!v) return;
  if (S.settings.hasKey) await saveToAccount(v); else await saveLocal(v);
  renderExtensions();
}

function importDialog(prefillUrl) {
  if (!S.settings.hasKey) return toast("Connecte l'app à ton compte camra.fr pour importer des skills.", "err");
  const url = h("input", { type: "text", value: prefillUrl || "", placeholder: "https://github.com/…/skills/mon-skill" });
  const text = h("textarea", { placeholder: I18N.t("…ou colle ici le contenu d'un SKILL.md"), style: "min-height:140px;font:12.5px var(--mono)" });
  let busy = false;
  const read = async () => {
    if (busy) return;
    busy = true;
    try {
      const p = await skillsApi("/api/skills/import", text.value.trim() ? { text: text.value } : { url: url.value.trim() });
      close();
      newSkill(p);
    } catch (e) { busy = false; toast(skillErr(e), "err"); }
  };
  const dlg = h("div", { class: "dialog", style: "width:min(620px,92vw)" }, h("h3", {}, "Importer un skill"),
    h("p", {}, "Lien GitHub vers un dossier ou un SKILL.md. Le skill est affiché avant d'être ajouté ; seules les instructions sont importées, pas les scripts joints."),
    h("div", { class: "field" }, h("label", {}, "Lien GitHub"), url),
    h("div", { class: "field" }, h("label", {}, "Contenu"), text),
    h("div", { class: "btns" }, h("button", { class: "btn", onclick: () => close() }, "Annuler"), h("button", { class: "btn primary", onclick: read }, "Lire le skill")));
  const close = modal(dlg);
  if (prefillUrl) read(); else setTimeout(() => url.focus(), 10);
}

async function librariesDialog() {
  if (!S.settings.hasKey) return toast("Connecte l'app à ton compte camra.fr pour importer des skills.", "err");
  const list = h("div", {}, h("p", { class: "muted" }, "Chargement…"));
  const dlg = h("div", { class: "dialog", style: "width:min(620px,92vw);max-height:80vh;overflow:auto" }, h("h3", {}, "Bibliothèques de skills"),
    h("p", {}, "Des skills publiés sur GitHub au format SKILL.md."), list,
    h("div", { class: "btns" }, h("button", { class: "btn", onclick: () => close() }, "Fermer")));
  const close = modal(dlg);
  const showLibs = async () => {
    let libs = [];
    try { libs = (await skillsApi("/api/skills/libraries")).libraries || []; } catch (e) { list.replaceChildren(h("p", { style: "color:var(--err)" }, skillErr(e))); return; }
    list.replaceChildren(...libs.map(l => h("div", { class: "skill-card" },
      h("div", { class: "top" }, h("b", {}, l.name)), h("p", {}, l.desc),
      h("div", { class: "acts" }, h("button", { class: "btn sm primary", onclick: () => showLib(l) }, "Parcourir"),
        h("button", { class: "btn sm", onclick: () => rpc("open.external", { url: l.url }).catch(e => toast(e.message, "err")) }, "GitHub")))));
  };
  const showLib = async l => {
    list.replaceChildren(h("p", { class: "muted" }, "Chargement…"));
    let items = null;
    try { items = (await skillsApi("/api/skills/library/" + encodeURIComponent(l.id))).items || []; } catch { items = null; }
    const back = h("button", { class: "btn sm", onclick: showLibs }, "← Bibliothèques");
    if (!items || !items.length) return list.replaceChildren(back, h("p", { class: "muted" }, "Bibliothèque indisponible pour l'instant, réessaie plus tard."));
    list.replaceChildren(h("div", { class: "x-bar" }, back, h("b", { style: "align-self:center" }, l.name)),
      ...items.map(it => h("div", { class: "skill-card", style: "display:flex;align-items:center;gap:10px;padding:10px 14px" },
        h("b", { style: "font-family:var(--mono);flex:1" }, it.name),
        h("button", { class: "btn sm primary", onclick: () => { close(); importDialog(it.url); } }, "Importer"))));
  };
  showLibs();
}

/* ------------------------------------------------------------------ page Extensions → Skills */
const SCOPE_LABEL = { mine: "mon compte", official: "officiel", shop: "boutique", plugin: "plugin" };
const openShop = query => rpc("site.open", { path: "/boutique/" + query }).catch(e => toast(e.message, "err"));
const _renderExtensions9 = renderExtensions;
renderExtensions = function () {
  if (extTab !== "skills") return _renderExtensions9();
  const body = $("#ext-body");
  body.innerHTML = "";
  const inner = h("div", { class: "ext-inner" });
  body.append(inner);
  const user = S.settings.skills || [];
  inner.append(...[h("h2", {}, "Skills"),
    h("p", { class: "sub" }, "Des instructions réutilisables. Tape $ dans le champ de saisie pour en insérer un. Seuls les skills cités dans un message sont envoyés au modèle."),
    h("div", { class: "x-bar" },
      h("button", { class: "btn sm primary", onclick: () => newSkill() }, "+ Nouveau skill"),
      h("button", { class: "btn sm", onclick: () => importDialog() }, "Importer"),
      h("button", { class: "btn sm", onclick: librariesDialog }, "Bibliothèques"),
      h("button", { class: "btn sm", onclick: () => site("/exercices/") }, "Exercices de reverse ↗"),
      h("button", { class: "btn sm", onclick: () => openShop("?kind=skill") }, "Boutique ↗"),
      S.settings.hasKey ? h("button", { class: "btn sm", onclick: async () => { await loadAcctSkills(true); renderExtensions(); } }, "Actualiser") : null),
    S.settings.hasKey ? null : h("p", { class: "sub" }, "Connecte l'app à ton compte camra.fr pour retrouver les skills officiels et tes skills de CAMRA Web.")].filter(Boolean));
  for (const sk of allSkills()) {
    const local = !sk.account && !sk.builtin;
    const idx = user.findIndex(u => u.name === sk.name);
    const badge = sk.builtin ? "intégré" : local ? "sur ce PC" : SCOPE_LABEL[sk.scope] || "";
    const mcp = (sk.mcp || []).map(m => h("span", { class: "badge " + (mcpConnected(m) ? "x-ok" : "x-miss"), title: I18N.t(mcpConnected(m) ? "Serveur MCP connecté" : "Serveur MCP pas encore connecté") }, (mcpConnected(m) ? "✓ " : "✕ ") + "MCP " + m));
    const preview = h("pre", { style: "white-space:pre-wrap;font:12px var(--mono);color:var(--muted)" }, sk.content || "");
    const det = h("details", {}, h("summary", { class: "muted", style: "cursor:pointer;font-size:12px" }, "Voir les instructions"), preview);
    if (sk.account && !sk.content) det.addEventListener("toggle", async () => { if (det.open && !preview.textContent) { try { preview.textContent = await skillContent(sk.name); } catch (e) { preview.textContent = skillErr(e); } } });
    const edit = async () => {
      let full = sk;
      if (sk.account) { try { full = { ...sk, content: await skillContent(sk.name) }; } catch (e) { return toast(skillErr(e), "err"); } }
      const custom = sk.builtin || sk.scope === "official";
      const v = await skillEditDialog(full, custom ? { title: "Personnaliser le skill", note: "Ta copie remplace l'original pour toi seulement. Supprime-la pour revenir à l'original." } : {});
      if (!v) return;
      if (local) await saveLocal(v, sk.name);
      else if (S.settings.hasKey) await saveToAccount(v);
      else await saveLocal(v);
      renderExtensions();
    };
    const del = async () => {
      if (!(await confirmDialog("Supprimer ce skill ?", "$" + sk.name, "Supprimer"))) return;
      if (local) { await saveSkills(user.filter((_, i) => i !== idx)); return; }
      try { await skillsApi("/api/skills/mine/delete", { name: sk.name }); delete S.skillCache[sk.name]; await loadAcctSkills(true); renderExtensions(); }
      catch (e) { toast(skillErr(e), "err"); }
    };
    const removeShop = async () => {
      try { await skillsApi("/api/shop/install", { id: sk.shop, on: false }); delete S.skillCache[sk.name]; await loadAcctSkills(true); renderExtensions(); }
      catch (e) { toast(skillErr(e), "err"); }
    };
    const upload = async () => { if (await saveToAccount({ ...sk, mcp: [] })) await saveSkills(user.filter((_, i) => i !== idx)); };
    inner.append(h("div", { class: "skill-card" },
      h("div", { class: "top" }, h("b", {}, "$" + sk.name), badge ? h("span", { class: "badge" }, badge) : null, ...mcp),
      h("p", {}, sk.description || ""),
      det,
      h("div", { class: "acts" },
        h("button", { class: "btn sm", onclick: () => insertSkill(sk.name) }, "Utiliser"),
        sk.scope === "shop" ? h("button", { class: "btn sm", onclick: () => openShop("?id=" + sk.shop) }, "Voir ↗") : sk.scope === "plugin" ? h("button", { class: "btn sm", onclick: () => openExtensions("plugins") }, "Voir le plugin") : h("button", { class: "btn sm", onclick: edit }, sk.builtin || sk.scope === "official" ? "Personnaliser" : "Modifier"),
        local && S.settings.hasKey ? h("button", { class: "btn sm", title: I18N.t("Le retrouver aussi dans CAMRA Web et sur tes autres PC"), onclick: upload }, "Mettre sur mon compte") : null,
        local || sk.scope === "mine" ? h("button", { class: "btn sm danger", onclick: del }, local && BUILTIN_SKILLS.some(b => b.name === sk.name) ? "Rétablir l'original" : "Supprimer") : null,
        sk.scope === "shop" ? h("button", { class: "btn sm danger", onclick: removeShop }, "Retirer") : null)));
  }
};

/* ------------------------------------------------------------------ branchement */
const _init9 = init;
init = async function () {
  await _init9();
  loadAcctSkills(true);
  setInterval(() => loadAcctSkills(), 30 * 60_000);
};
on("link.status", d => { if (d && d.status === "approved") setTimeout(() => loadAcctSkills(true), 500); });
