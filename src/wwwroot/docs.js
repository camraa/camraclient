"use strict";
/* CAMRA Client : fichiers Word, Excel, PowerPoint et PDF, tableaux joints et graphiques.
   Le travail est fait par files.js, tables.js, charts.js, office.js et pdfdoc.js, communs avec CAMRA Web : modifier les deux.
   Ici : le lien avec l'app (enregistrer, lire un fichier du projet) et les outils create_document et analyze_data (src/Documents.cs). */

const DOC_TEXT = {
  "making": "Mise en page…",
  "drawing": "Graphique en cours…",
  "chart": "Graphique",
  "table": "Tableau",
  "image": "Image",
  "explain": "Expliquer",
  "explainText": "Explique-moi ces chiffres, « {X} » :",
  "source": "Calculé depuis {X}",
  "join": "Joindre à nouveau {X}",
  "more": "{X} lignes de plus",
  "missing": "Fichier créé, mais il manque {X} graphique(s) : {X}",
  "errColumn": "La colonne « {X} » n'existe pas dans le fichier.",
  "errNumber": "La colonne « {X} » ne contient pas de nombres.",
  "errFile": "Le fichier « {X} » n'est pas sur cet appareil.",
  "errSheet": "La feuille « {X} » n'existe pas dans le fichier.",
  "errEmpty": "Aucune ligne ne correspond.",
  "errJson": "Ce graphique est mal écrit. Demande à Camra de le refaire.",
  "errChart": "Impossible de tracer ce graphique.",
  "errEmptyFile": "Ce document est vide.",
  "errFileMade": "Impossible de créer le fichier.",
  "errRead": "Impossible de lire « {X} ».",
  "w.other": "Autres",
  "w.count": "Nombre",
  "w.distinct": "valeurs différentes",
  "w.avg": "moyenne",
  "w.median": "médiane",
  "w.min": "minimum",
  "w.max": "maximum",
  "w.stdev": "écart type"
};
Object.assign(ART_TEXT, {"docx": "Document Word", "pdf": "Document PDF", "pptx": "Présentation PowerPoint", "xlsx": "Classeur Excel"});

const toB64 = bytes => { let s = ""; for (let i = 0; i < bytes.length; i += 32768) s += String.fromCharCode(...bytes.subarray(i, i + 32768)); return btoa(s); };
const fromB64 = s => Uint8Array.from(atob(s), c => c.charCodeAt(0)).buffer;
const saidIn = list => (list || []).filter(m => m && m.role === "user" && !m.shell).map(m => msgText(m.content));
// a spreadsheet of the project, by its name in a chart; job: a document made by the agent, whose folder is known by Documents.cs
async function projectTable(name, job = "") {
  if (!CAMRA_TABLES.RE_FILE.test(name)) return null;
  const data = await rpc("docs.read", { name, job, session: S.cur?.id || "" }).catch(() => null);
  return data ? CAMRA_TABLES.open(name.split(/[\\/]/).pop(), fromB64(data)) : null;
}

CAMRA_DOCS.attach({
  t: (k, v) => I18N.f(DOC_TEXT[k] || k, ...Object.values(v || {})),
  locale: () => I18N.locale, toast: text => toast(text),
  texts: () => saidIn(S.cur?.messages), scope: () => S.cur?.id || "",
  path: name => projectTable(name),
  font: async name => fromB64(await rpc("docs.font", { name })),
  save: async (name, bytes) => { try { const p = await rpc("docs.save", { name, data: toB64(bytes) }); if (p) toast("Exporté : " + p, "ok"); } catch (e) { toast(e.message, "err"); } },
  ask: text => { const i = $("#input"); if (!i) return; i.value = text; i.dispatchEvent(new Event("input", { bubbles: true })); i.focus(); },
});

/* ------------------------------------------------------------------ réponses */
const mdNode = text => { const d = document.createElement("div"); d.style.display = "contents"; d.innerHTML = MD.render(text); return d; };
// a text without artifact, its charts drawn
const chartsBody = (body, text, said) => { body.replaceChildren(...CAMRA_DOCS.rich(text, mdNode, said)); return body; };
// a copy of the conversation for an export or a public link: the charts with their numbers (freeze), or as tables (plain)
async function withCharts(s, how) {
  const messages = [];
  for (const [i, m] of (s.messages || []).entries()) {
    const text = m && m.role === "assistant" ? msgText(m.content) : "";
    messages.push(/(```|~~~)[ \t]*chart/.test(text) ? { ...m, content: await CAMRA_DOCS[how](text, saidIn(s.messages.slice(0, i))) } : m);
  }
  return { ...s, messages };
}

/* ------------------------------------------------------------------ tableaux joints */
// { name, path, data } (base64) or a File → an attachment with its exact totals; the file stays on this PC for the charts
async function attachTable(name, buf, path) {
  const room = 200000 - S.attachments.reduce((n, a) => n + (a.text || "").length, 0);
  try {
    const d = await CAMRA_TABLES.attach(name, buf, Math.max(0, room));
    CAMRA_TABLES.keep(d.id, name, buf, d.tables, !(S.cur || S.draft)?.private);         // private conversation: nothing is kept
    S.attachments.push({ name, path, text: d.text, rows: d.tables.reduce((n, x) => n + x.n, 0) });
  } catch {                                                   // not a table after all: read as any file
    try { const r = await rpc("doc.extract", { name, data: toB64(new Uint8Array(buf)) }); S.attachments.push({ name, path, text: r.text, truncated: r.truncated }); }
    catch (e) { toast(`${name} : ${I18N.t(e.message)}`, "err"); }
  }
}

/* ------------------------------------------------------------------ outils de l'agent (src/Documents.cs) */
on("docs.job", async d => {
  let r;
  try {
    if (d.kind === "analyze") r = { text: await CAMRA_DOCS.analyze(d.name, fromB64(d.data), d.queries) };
    else {
      const { bytes, errors } = await CAMRA_DOCS.make(d.type, d.title, d.content, name => projectTable(name, d.id));
      r = { data: toB64(bytes), errors: errors.map(e => CAMRA_DOCS.why(e)) };
    }
  } catch (e) { r = { error: e.code === "empty" && d.kind === "make" ? I18N.t(DOC_TEXT.errEmptyFile) : e.code ? CAMRA_DOCS.why(e) : "document impossible à créer (" + e.message + ")" }; }
  await rpc("docs.done", { ...r, id: d.id }).catch(() => {});
});
