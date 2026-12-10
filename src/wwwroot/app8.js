"use strict";
/* CAMRA Client — v0.10 : analyse REA (moteur local de rétro-ingénierie, serveur MCP « rea »).
   Installation en un clic (Node privé si besoin + paquet rea-agents), entrée mcp.json aux chemins absolus,
   activation Off / Auto / Manuel et catégories d'analyse. Le côté C# est dans src/Rea.cs. */

S.rea = null;          // état renvoyé par rea.status
let reaSetup = false;  // panneau « Installer REA sur ce PC » ouvert
let reaProgress = "";  // étape en cours pendant l'installation
let reaCheck = null;   // résultat de « Vérifier »

const REA_FAMILIES = {
  "direct": "Désassemblage : procédures, assembleur, pseudo-code",
  "enhanced": "Décompilation avancée et graphe d'appels",
  "native": "Binaires natifs : PE, Mach-O, signatures, processus",
  "artifact": "Artefacts : archives, installeurs, paquets",
  "managed": ".NET et code managé",
  "firmware": "Firmware",
  "uefi": "Firmware UEFI",
  "android": "Applications Android",
  "pcap": "Captures réseau (pcap)",
  "flutter": "Flutter et Dart",
  "frida": "Instrumentation Frida",
  "apktool": "Ressources Android (Apktool)",
  "jeb": "Projets JEB",
  "adb": "Appareil Android (ADB)",
  "browser": "Pages et bundles web",
  "electron": "Applications Electron",
  "javascript-runtime": "Runtime JavaScript",
  "application": "Réglages et vues d'analyse",
  "session": "Session et preuves (ouvrir un binaire)",
};

/* aperçu navigateur (hors app) */
if (typeof Mock !== "undefined") {
  const fams = Object.entries({ direct: 43, enhanced: 16, native: 50, artifact: 33, managed: 9, firmware: 2, uefi: 3, android: 6, pcap: 2, flutter: 2, frida: 9, apktool: 2, jeb: 4, adb: 24, browser: 12, electron: 6, "javascript-runtime": 2, application: 36, session: 24 }).map(([id, tools]) => ({ id, tools }));
  const st = { version: "7.1.0", installed: false, installedVersion: "", registered: true, ours: false, node: "", privateNode: false, mode: "off", selected: ["session", "electron", "javascript-runtime", "managed", "application"], families: fams, installing: false, dir: "C:\\Users\\demo\\AppData\\Local\\CamraClient\\rea" };
  const call = Mock.call.bind(Mock);
  Mock.call = async function (m, p) {
    if (m === "rea.status") return { ...st };
    if (m === "rea.check") return { node: "C:\\Program Files\\nodejs\\node.exe", nodeVersion: "v20.11.0", nodeOk: false, installed: st.installed, installedVersion: st.installedVersion, runs: st.installed };
    if (m === "rea.mode") { st.mode = p.mode; st.selected = p.families; return { rea: { ...st } }; }
    if (m === "rea.install") { for (const x of ["Téléchargement de Node 24.24.0…", "Téléchargement de REA 7.1.0…", "Vérification…"]) { dispatch({ event: "rea.progress", data: x }); await new Promise(r => setTimeout(r, 400)); } Object.assign(st, { installed: true, installedVersion: "7.1.0", ours: true, privateNode: true }); return { rea: { ...st } }; }
    return call(m, p);
  };
}

async function refreshRea() { try { S.rea = await rpc("rea.status"); } catch { } return S.rea; }
function reaApplied(r) {
  if (!r) return;
  S.rea = r.rea; if (r.settings) S.settings = r.settings; if (r.mcp) S.mcp = r.mcp;
  renderExtOrSettings(); refreshExtMenu();
}
async function reaSetMode(mode, families) {
  try { reaApplied(await rpc("rea.mode", { mode, families: families || S.rea?.selected || [] })); }
  catch (e) { toast(e.message, "err"); }
}
async function reaInstall() {
  reaProgress = "Recherche de Node…";
  if (S.rea) S.rea = { ...S.rea, installing: true };
  renderExtOrSettings();
  try {
    reaApplied(await rpc("rea.install"));
    reaSetup = false;
    toast(I18N.f("REA {X} est installé.", S.rea.version));
  } catch (e) { toast(e.message, "err"); await refreshRea(); }
  reaProgress = "";
  renderExtOrSettings();
}
async function reaVerify() {
  reaCheck = { busy: true };
  renderExtOrSettings();
  try { reaCheck = await rpc("rea.check"); } catch (e) { reaCheck = { error: e.message }; }
  renderExtOrSettings();
}
on("rea.progress", m => { reaProgress = String(m || ""); const el = $(".rea-progress"); if (el) el.textContent = reaProgress; });

function reaState() {
  const r = S.rea;
  if (!r) return ["", "…"];
  if (r.installing) return ["starting", "Installation…"];
  if (!r.installed) return ["", "Installation requise"];
  const st = (S.mcp || []).find(x => x.name === "rea");
  if (r.mode === "off") return ["", "Désactivé"];
  if (!st) return ["stopped", "Prêt"];
  return [st.status, { ready: "Prêt", starting: "Démarrage…", error: "Erreur", stopped: "Prêt" }[st.status] || st.status];
}

function reaCard() {
  const r = S.rea;
  const [cls, label] = reaState();
  const st = (S.mcp || []).find(x => x.name === "rea");
  const mode = r?.mode || "off";
  const seg = h("div", { class: "rea-seg" }, ...[["off", "Off"], ["auto", "Auto"], ["manual", "Manuel"]].map(([m, l]) =>
    h("button", { class: mode === m ? "on" : "", disabled: !r || (!r.installed && m !== "off") || r.installing,
      title: !r?.installed && m !== "off" ? "Installe REA d'abord." : "", onclick: () => mode !== m && reaSetMode(m) }, l)));
  const modeText = { off: "Les outils REA ne sont pas proposés au modèle.", auto: "Le modèle charge seul les outils REA dont il a besoin (mode Agent).", manual: "Seules les catégories cochées sont proposées au modèle (mode Agent)." }[mode];

  const engine = !r ? "…" : r.installing ? "Installation en cours…"
    : r.installed ? h("span", {}, I18N.f("REA {X} installé", r.installedVersion || r.version), r.ours ? " · " : "", r.ours ? h("span", { style: "display:inline" }, r.privateNode ? "Node privé" : "Node du PC") : "")
    : "À installer une fois sur ce PC pour commencer.";
  const engineBtns = h("div", { class: "rea-btns" },
    r && !r.installing ? h("button", { class: "btn sm" + (r.installed ? "" : " primary"), onclick: () => { reaSetup = true; renderExtOrSettings(); } },
      r.installed ? (r.installedVersion && r.installedVersion !== r.version ? I18N.f("Mettre à jour en {X}", r.version) : "Réinstaller") : "Installer REA") : null,
    h("button", { class: "btn sm", disabled: !!reaCheck?.busy, onclick: reaVerify }, reaCheck?.busy ? "Vérification…" : "Vérifier"));

  const card = h("div", { class: "skill-card rea-card" },
    h("div", { class: "top" }, ico("spark"), h("b", {}, "Analyse REA"), h("span", { class: "mcp-status " + cls }, h("i"), label), h("span", { class: "spacer" }),
      h("button", { class: "btn sm ghost", onclick: () => rpc("open.external", { url: "https://github.com/morluto/rea" }).catch(e => toast(e.message, "err")) }, "Documentation")),
    h("p", {}, "Rétro-ingénierie locale pour l'agent : binaires, applications Electron et JavaScript, .NET, Android, firmware, captures réseau. L'analyse tourne sur ton PC."),
    h("div", { class: "rea-box" },
      h("div", { class: "rea-row" }, h("div", {}, h("b", {}, "Activation"), h("span", {}, modeText)), seg),
      h("div", { class: "rea-row" }, h("div", {}, h("b", {}, "Moteur local"), typeof engine === "string" ? h("span", {}, engine) : engine), engineBtns)));

  if (r?.installing || reaProgress) card.append(h("div", { class: "rea-setup" }, h("b", {}, "Installation de REA"), h("p", { class: "rea-progress" }, reaProgress || "…")));
  else if (reaSetup && r) card.append(h("div", { class: "rea-setup" },
    h("b", {}, "Installer REA sur ce PC"),
    h("p", {}, I18N.f("Télécharge REA {X} et ses dépendances dans les données de l'app ({X}). Un Node privé est ajouté si celui du PC manque ou est trop ancien. Les programmes d'analyse optionnels (Ghidra, IDA, JADX…) s'installent à part. REA reste désactivé jusqu'à ce que tu choisisses un mode.", r.version, r.dir)),
    r.registered && !r.ours ? h("p", { class: "rea-warn" }, "Une entrée « rea » existe déjà dans mcp.json : elle sera remplacée par celle-ci (chemins absolus, sans npx).") : null,
    h("div", { class: "rea-btns" }, h("button", { class: "btn sm primary", onclick: reaInstall }, I18N.f("Installer REA {X}", r.version)),
      h("button", { class: "btn sm", onclick: () => { reaSetup = false; renderExtOrSettings(); } }, "Annuler"))));

  if (reaCheck && !reaCheck.busy) {
    const c = reaCheck;
    const lines = c.error && c.node == null ? [h("li", { class: "bad" }, c.error)] : [
      h("li", { class: c.nodeOk ? "ok" : "bad" }, ...(c.node ? ["Node " + (c.nodeVersion || "?"), c.nodeOk ? null : h("span", { class: "muted" }, " · ", h("span", {}, "trop ancien pour REA (22.23.4, 24.22.1 ou 26.12.1 minimum)"))] : ["Node introuvable"])),
      h("li", { class: c.installed ? "ok" : "bad" }, c.installed ? I18N.f("REA {X} installé", c.installedVersion) : "REA n'est pas installé."),
      c.installed ? h("li", { class: c.runs ? "ok" : "bad" }, c.runs ? "REA démarre correctement." : I18N.f("REA ne démarre pas : {X}", c.error || "")) : null,
    ];
    card.append(h("ul", { class: "rea-check" }, ...lines));
  }
  if (st && st.status === "error" && mode !== "off") card.append(h("p", { style: "color:var(--err)" }, st.error),
    h("div", { class: "rea-btns" },
      h("button", { class: "btn sm", onclick: async () => { S.mcp = await rpc("mcp.restart", { name: "rea" }).catch(e => (toast(e.message, "err"), S.mcp)); renderExtOrSettings(); } }, "Redémarrer"),
      st.stderr ? h("button", { class: "btn sm", onclick: () => modal(h("div", { class: "dialog", style: "width:min(760px,94vw)" }, h("h3", {}, "Journal"), h("pre", { style: "max-height:50vh;overflow:auto;font:12px var(--mono);white-space:pre-wrap" }, st.stderr))) }, "Journal") : null));
  if (st && st.status === "ready" && mode !== "off") card.append(h("p", { class: "sub" }, I18N.f("{X} outil{s} REA disponible{s} pour l'agent.", st.tools.length)));

  // catégories d'analyse
  const fams = r?.families || [];
  const sel = new Set(r?.selected || []);
  const total = fams.filter(f => sel.has(f.id)).reduce((a, f) => a + f.tools, 0);
  const list = h("div", { class: "rea-fams" });
  for (const f of fams) {
    const cb = h("input", { type: "checkbox" });
    cb.checked = mode === "manual" ? sel.has(f.id) : mode === "auto";
    cb.disabled = mode !== "manual";
    cb.onchange = () => {
      const next = new Set(sel);
      cb.checked ? next.add(f.id) : next.delete(f.id);
      if (!next.size) { cb.checked = true; return toast("Garde au moins une catégorie.", "err"); }
      reaSetMode("manual", REA_FAMILIES_ORDER(fams).filter(id => next.has(id)));
    };
    list.append(h("label", { class: "rea-fam" }, cb, h("span", {}, REA_FAMILIES[f.id] || f.id), h("code", {}, f.id), h("span", { class: "k" }, I18N.f("{X} outil{s}", f.tools))));
  }
  const det = h("details", { class: "rea-cats" }, h("summary", {}, ico("list"), h("b", {}, "Catégories d'analyse"), h("span", { class: "badge" }, String(fams.length))),
    h("p", { class: "sub" }, mode === "manual" ? I18N.f("{X} outil{s} sélectionné{s}. Coche seulement ce dont tu as besoin : chaque outil prend du contexte au modèle.", total)
      : mode === "auto" ? "En Auto, toutes les catégories sont disponibles : le modèle charge les outils au besoin avec discover_tools."
      : "Choisis le mode Manuel pour cocher les catégories proposées au modèle."),
    mode === "manual" && total > 128 ? h("p", { class: "rea-warn" }, "Plus de 128 outils : certains modèles refusent autant d'outils. Décoche des catégories ou passe en Auto.") : null,
    list);
  if (reaCatsOpen) det.open = true;
  det.addEventListener("toggle", () => { reaCatsOpen = det.open; });
  card.append(det);
  return card;
}
let reaCatsOpen = false;
const REA_FAMILIES_ORDER = fams => fams.map(f => f.id);

/* ------------------------------------------------------------------ branchement : page Extensions, menu MCP, catalogue */
const _renderExtensions8 = renderExtensions;
renderExtensions = function () {
  _renderExtensions8();
  const inner = $("#ext-body .ext-inner");
  if (!inner) return;
  if (extTab === "mcp") {
    const anchor = inner.querySelector(".x-bar") || inner.querySelector(".sub");
    const card = reaCard();
    anchor ? anchor.after(card) : inner.prepend(card);
  }
  if (extTab === "plugins") {
    const r = S.rea;
    inner.append(h("div", { class: "skill-card" },
      h("div", { class: "top" }, ico("spark"), h("b", {}, "REA"), h("span", { class: "badge" }, "MCP"), r?.installed ? h("span", { class: "badge x-ok" }, r.mode !== "off" ? "activé" : "installé") : null),
      h("p", {}, "Rétro-ingénierie locale : binaires, Electron, JavaScript, .NET, Android, firmware, captures réseau."),
      h("div", { class: "acts" }, h("button", { class: "btn sm primary", onclick: () => { if (!r?.installed) reaSetup = true; openExtensions("mcp"); } }, r?.installed ? "Configurer" : "Installer"))));
  }
};
const _openExtensions8 = openExtensions;
openExtensions = function (tab) {
  _openExtensions8(tab);
  if (extTab === "mcp" || extTab === "plugins") refreshRea().then(() => { if (S.view === "extensions") renderExtensions(); });
};
const _mcpSubItems8 = mcpSubItems;
mcpSubItems = function () {
  const box = _mcpSubItems8();
  if (!(S.settings.mcpServers || []).some(s => s.name === "rea")) {
    const i = box.findIndex(b => b.textContent && b.textContent.includes("Ajouter un serveur avec CAMRA"));
    const item = h("button", { class: "mi", onclick: () => { closeMenus(); reaSetup = true; openExtensions("mcp"); } }, ico("plus"), "Installer REA");
    i >= 0 ? box.splice(i, 0, item) : box.push(item);
  }
  return box;
};
on("mcp.config", () => refreshRea().then(() => { if (S.view === "extensions" && extTab === "mcp") renderExtensions(); }));
on("mcp.status", st => { if (st) S.mcp = st; if (S.view === "extensions" && extTab === "mcp" && !S.rea?.installing) { const old = $(".rea-card"); if (old) old.replaceWith(reaCard()); } });
refreshRea();
