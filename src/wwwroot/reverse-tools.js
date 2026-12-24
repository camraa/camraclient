"use strict";
/* CAMRA Client — outils de reverse (ReverseTools.cs, Frida.cs) : programmes que l'agent peut utiliser, activables un par un,
   demande d'autorisation avant chaque injection Frida, et « Observer un programme » (scripts tout prêts, sans appel au modèle). */

let revTools = null, revBusy = "";

const REV_TEXT = {
  frida: "Observe un programme pendant qu'il tourne. Chaque script t'est montré avant d'être injecté.",
  rizin: "Désassemble et explore un binaire en ligne de commande.",
  ilspy: "Retrouve le code C# d'un programme .NET.",
  jadx: "Retrouve le code Java d'une application Android.",
  apktool: "Lit le manifeste et les ressources d'une application Android.",
  adb: "Parle à un téléphone Android branché ou à un émulateur.",
  wireshark: "Lit des captures réseau (pcap) avec tshark.",
};

if (typeof Mock !== "undefined") {
  const tool = (id, name, licence, found, on, install, path = "") => ({ id, name, licence, found, on, install, path, site: "https://camra.fr", needsJdk: false });
  const st = { rea: true, reaOn: true, tools: [
    tool("frida", "Frida", "wxWindows", true, true, "rea"), tool("rizin", "Rizin / radare2", "LGPL-3.0", true, true, "winget", "C:\\Program Files\\Rizin\\bin\\rizin.exe"),
    tool("ilspy", "ILSpy", "MIT", false, true, "download"), tool("jadx", "JADX", "Apache-2.0", false, true, "download"), tool("apktool", "Apktool", "Apache-2.0", false, true, ""),
    tool("adb", "ADB", "Apache-2.0", true, false, "winget", "C:\\Android\\platform-tools\\adb.exe"), tool("wireshark", "Wireshark", "GPL-2.0", false, true, "winget")] };
  const call = Mock.call.bind(Mock);
  Mock.call = async function (m, p) {
    if (m === "reverse.status" || m === "reverse.refresh") return JSON.parse(JSON.stringify(st));
    if (m === "reverse.set") { st.tools.find(t => t.id === p.id).on = p.on; return JSON.parse(JSON.stringify(st)); }
    if (m === "reverse.install") { const t = st.tools.find(t => t.id === p.id); if (t.install === "download") t.found = true; return JSON.parse(JSON.stringify(st)); }
    if (m === "frida.processes") return [{ pid: 4120, name: "monapp.exe", path: "C:\\dev\\monapp\\monapp.exe", title: "Mon app", refused: "" }, { pid: 980, name: "chrome.exe", path: "C:\\Program Files\\Google\\Chrome\\chrome.exe", title: "", refused: "C'est un navigateur : il contient tes comptes et tes mots de passe." }];
    if (m === "frida.recipe") return "// Observation seulement : ce script lit, il ne change rien dans le programme.\n// Fichiers ouverts\nhook(\"kernelbase.dll\", \"CreateFileW\", { onEnter(a) { out(\"fichier\", wide(a[0])); } });\n";
    if (m === "frida.observe") { await new Promise(r => setTimeout(r, 600)); return { target: "monapp.exe (PID 4120)", path: "C:\\dev\\monapp\\monapp.exe", seconds: p.seconds, total: 15, truncated: false, rows: [{ kind: "fichier", text: "C:\\dev\\monapp\\config.json", count: 12 }, { kind: "fichier", text: "C:\\Users\\demo\\AppData\\Local\\monapp\\cache.db", count: 3 }] }; }
    return call(m, p);
  };
}

/* ------------------------------------------------------------------ carte dans Extensions → MCP */
async function revCall(method, params, id = "") {
  revBusy = id;
  if (id) renderExtOrSettings();
  try { revTools = await rpc(method, params); } catch (e) { toast(e.message, "err"); }
  revBusy = "";
  renderExtOrSettings();
}

function revRow(t) {
  const label = t.found ? null : t.needsJdk ? "Installer Java (JDK 21)" : t.install === "winget" ? "Installer avec winget" : t.install === "download" ? "Installer" : null;
  const install = async () => {
    await revCall("reverse.install", { id: t.id }, t.id);
    if (t.install === "winget") toast("Termine l'installation dans la fenêtre qui vient de s'ouvrir, puis clique sur Actualiser.");
  };
  const state = t.found ? h("span", { class: "rev-ok" }, "Trouvé") : h("span", {}, t.needsJdk ? "Il manque Java (JDK 17 ou plus récent)" : t.id === "frida" ? "À installer avec REA (bouton Réinstaller)" : "Pas installé");
  return h("div", { class: "rea-row rev-row" },
    h("div", {}, h("b", {}, h("span", { class: "raw" }, t.name), h("small", { class: "raw" }, t.licence)), h("span", {}, REV_TEXT[t.id]), state, t.path ? h("code", {}, t.path) : null),
    h("div", { class: "rea-btns" },
      revBusy === t.id ? h("button", { class: "btn sm", disabled: true }, "Installation…")
        : label ? h("button", { class: "btn sm", onclick: install }, label)
        : !t.found && t.id !== "frida" ? h("button", { class: "btn sm", onclick: () => rpc("open.external", { url: t.site }).catch(e => toast(e.message, "err")) }, "Site officiel") : null,
      t.id === "frida" && t.found && t.on ? h("button", { class: "btn sm primary", onclick: fridaDialog }, "Observer un programme") : null,
      sw(t.on, v => revCall("reverse.set", { id: t.id, on: v }))));
}

function revCard() {
  const r = revTools;
  return h("div", { class: "skill-card rea-card rev-card" },
    h("div", { class: "top" }, ico("list"), h("b", {}, "Outils de reverse"), h("span", { class: "spacer" }), h("button", { class: "btn sm", onclick: () => revCall("reverse.refresh") }, "Actualiser")),
    h("p", {}, "Logiciels libres que REA peut utiliser. Ce qui est coupé n'est plus proposé à l'agent."),
    r && !r.reaOn ? h("p", { class: "rea-warn" }, "REA est désactivé : l'agent n'utilise aucun de ces outils pour l'instant.") : null,
    h("div", { class: "rea-box" }, ...(r?.tools || []).map(revRow)));
}

const _renderExtensionsRev = renderExtensions;
renderExtensions = function () {
  _renderExtensionsRev();
  if (extTab !== "mcp") return;
  if (!revTools) { revTools = { tools: [], rea: false, reaOn: true }; revCall("reverse.status"); return; }
  if (S.rea) revTools.reaOn = S.rea.mode !== "off";
  $("#ext-body .rea-card")?.after(revCard());
};
on("rea.progress", () => { revTools = null; }); // Frida arrive avec REA

/* ------------------------------------------------------------------ accord avant une injection */
const _approvalCardRev = approvalCard;
approvalCard = function (d) {
  const f = d.frida;
  if (!f) return _approvalCardRev(d);
  const decide = decision => { rpc("tool.approve", { id: d.sessionId, callId: d.callId, decision }); card.remove(); };
  const card = h("div", { class: "approval frida-ask" },
    h("div", { class: "h" }, h("span", {}, f.spawn ? "L'agent veut lancer ce programme et l'observer avec Frida :" : f.script ? "L'agent veut injecter ce script Frida dans :" : f.target ? "L'agent veut ouvrir une session Frida dans :" : "L'agent veut utiliser Frida :"), " ", h("b", { class: "raw" }, f.target)),
    f.path ? h("code", { class: "frida-path" }, f.path + (f.argv ? " " + f.argv : "")) : null,
    h("p", { class: "ask-note warn" }, "Un script Frida peut lire et modifier ce programme. Accepte seulement si tu as le droit de l'étudier et si tu comprends le script."),
    f.script || f.raw ? h("pre", {}, f.script || f.raw) : null,
    f.seconds ? h("p", { class: "muted" }, I18N.f("Durée : {X} s, puis Frida se retire.", f.seconds)) : null,
    h("div", { class: "btns" },
      h("button", { class: "btn primary", onclick: () => decide("allow") }, "Autoriser cette fois"),
      h("button", { class: "btn danger", onclick: () => decide("deny") }, "Refuser")));
  return card;
};

/* ------------------------------------------------------------------ observer un programme, sans le modèle */
const FRIDA_RECIPES = [["files", "Fichiers ouverts"], ["network", "Connexions réseau"], ["registry", "Registre Windows"], ["processes", "Programmes lancés"], ["modules", "Bibliothèques chargées"], ["function", "Une fonction précise"]];

async function fridaDialog() {
  let procs = [], picked = null, result = null, recipeTurn = 0;
  const filter = h("input", { type: "text", placeholder: "Chercher un programme ouvert" });
  const list = h("div", { class: "frida-list", role: "listbox" });
  const program = h("input", { type: "text", placeholder: "Ou le chemin complet d'un programme à lancer" });
  const recipe = h("select", { "aria-label": "Quoi observer" }, ...FRIDA_RECIPES.map(([v, l]) => h("option", { value: v }, l)));
  const seconds = h("select", { "aria-label": "Durée" }, ...[5, 10, 30, 60].map(n => h("option", { value: n }, n + " s")));
  seconds.value = "10";
  const module = h("input", { type: "text", placeholder: "Module (vide = le programme)" });
  const fn = h("input", { type: "text", placeholder: "Fonction exportée ou 0x1a2b" });
  const fnRow = h("div", { class: "frida-fn" }, module, fn);
  const script = h("textarea", { spellcheck: "false", "aria-label": "Script" });
  const go = h("button", { class: "btn primary" }, "Injecter et observer");
  const out = h("div", { class: "frida-out" });

  const ready = () => { go.disabled = !(picked || program.value.trim()) || !script.value.trim(); };
  const draw = () => {
    const q = filter.value.trim().toLowerCase();
    const found = procs.filter(p => !q || `${p.name} ${p.title} ${p.pid}`.toLowerCase().includes(q)).sort((a, b) => !!b.title - !!a.title).slice(0, 100);
    list.replaceChildren(...found.map(p => h("button", { type: "button", role: "option", class: picked?.pid === p.pid ? "on" : "", "aria-selected": String(picked?.pid === p.pid), disabled: !!p.refused, title: p.refused ? I18N.t(p.refused) : p.path,
      onclick: () => { picked = p; program.value = ""; draw(); ready(); } }, h("b", { class: "raw" }, p.name), h("small", { class: "raw" }, `${p.pid}${p.title ? " · " + p.title : ""}`))));
    if (!found.length) list.append(h("p", { class: "muted" }, "Aucun programme trouvé."));
  };
  const write = async () => {
    fnRow.hidden = recipe.value !== "function";
    const turn = ++recipeTurn;
    let text = "";
    if (recipe.value !== "function" || fn.value.trim())
      try { text = await rpc("frida.recipe", { recipe: recipe.value, module: module.value, function: fn.value }); } catch (e) { toast(e.message, "err"); }
    if (turn === recipeTurn) { script.value = text; ready(); }
  };
  const lines = r => r.rows.map(x => `${x.kind} : ${x.text}${x.count > 1 ? ` (×${x.count})` : ""}`);
  const show = r => {
    result = r;
    const kept = r.rows.slice(0, 300);
    out.replaceChildren(...[
      h("b", {}, I18N.f("{X} événement{s} en {X} s", r.total, r.seconds)), r.truncated ? h("p", { class: "rea-warn" }, "Trop d'événements : seuls les premiers sont affichés.") : null,
      kept.length ? h("table", {}, h("tbody", {}, ...kept.map(x => h("tr", {}, h("td", {}, x.kind), h("td", { class: "raw" }, x.text), h("td", { class: "raw" }, x.count > 1 ? "×" + x.count : ""))))) : h("p", { class: "muted" }, "Rien vu pendant ce temps. Utilise le programme pendant l'observation."),
      kept.length ? h("div", { class: "rea-btns" },
        h("button", { class: "btn sm", onclick: () => rpc("clipboard.set", { text: lines(result).join("\n") }).then(() => toast("Copié", "ok"), e => toast(e.message, "err")) }, "Copier"),
        h("button", { class: "btn sm", onclick: () => { close(); fridaToChat(result, lines(result)); } }, "Demander à Camra")) : null].filter(Boolean));
  };
  go.onclick = async () => {
    const wait = +seconds.value;
    go.disabled = true; go.textContent = I18N.t("Observation en cours…");
    out.replaceChildren(h("p", { class: "muted" }, "Utilise le programme maintenant : ce qu'il fait s'affichera ici."));
    try { show(await rpc("frida.observe", { pid: program.value.trim() ? null : picked.pid, program: program.value, source: script.value, seconds: wait })); }
    catch (e) { out.replaceChildren(h("p", { class: "rea-warn" }, e.message)); }
    go.textContent = I18N.t("Injecter et observer"); ready();
  };
  filter.oninput = draw;
  program.oninput = () => { if (program.value.trim()) picked = null; draw(); ready(); };
  recipe.onchange = write; module.onchange = write; fn.onchange = write; script.oninput = ready;

  const close = modal(h("div", { class: "dialog frida-dialog" }, h("h3", {}, "Observer un programme"),
    h("p", {}, "Frida regarde le programme pendant quelques secondes, puis se retire. Aucun token n'est dépensé. Choisis un programme que tu as le droit d'étudier."),
    h("div", { class: "frida-grid" }, h("div", {}, h("h4", {}, "1. Le programme"), filter, list, program),
      h("div", {}, h("h4", {}, "2. Quoi observer"), h("div", { class: "frida-fn" }, recipe, seconds), fnRow, script)),
    out, h("div", { class: "btns" }, h("button", { class: "btn", onclick: () => close() }, "Fermer"), go)));
  ready(); write();
  try { procs = await rpc("frida.processes"); } catch (e) { toast(e.message, "err"); }
  draw();
}

/* prépare la question dans une conversation : rien n'est envoyé tant que l'utilisateur n'a pas relu */
async function fridaToChat(r, all) {
  let text = "";
  for (const l of all) { if (text.length + l.length > 6000) { text += "…\n"; break; } text += l + "\n"; }
  await activate("new");
  S.draft.mode = "chat"; // pas d'outils à envoyer : la question coûte moins cher
  renderHome(); updateComposer();
  const ta = $("#input");
  if (!ta) return;
  ta.value = I18N.f("Explique ce que fait ce programme d'après cette observation Frida de {X} s ({X}) :", r.seconds, r.target) + "\n\n```\n" + text.replaceAll("```", "'''") + "```\n";
  ta.dispatchEvent(new Event("input"));
  ta.focus();
}
