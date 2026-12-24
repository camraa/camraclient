"use strict";
/* CAMRA Client — YARA-X, le moteur officiel de VirusTotal, compilé en WebAssembly (yara-x.js, yara-x.wasm).
   Il tourne dans un worker : il ne reçoit que des octets, n'a accès ni au disque ni à l'app, et s'arrête d'un coup si une règle
   n'en finit pas (la limite de temps du moteur ne suffit pas dans une boucle). */
const YARA = (() => {
  const LIMIT = 30000;
  let w = null, files = null, waiting = null;

  const WORK = `
let rules = null;
onmessage = async ({ data: m }) => {
  try {
    if (m.wasm) { await __wbg_init({ module_or_path: m.wasm }); return postMessage({}); }
    if (m.source != null) {
      if (rules) rules.free();
      rules = null;
      const c = new Compiler();
      try { c.addSource(m.source); const warnings = c.warnings; rules = c.build(); postMessage({ warnings }); }
      catch (e) { postMessage({ rule: c.errors.length ? c.errors : [String(e && e.message || e)] }); }
      finally { c.free(); }
      return;
    }
    const s = rules.scanner();
    try { s.setMaxMatchesPerPattern(20); postMessage({ matches: s.scan(m.bytes).matches }); } finally { s.free(); }
  } catch (e) { postMessage({ error: String(e && e.message || e) }); }
};`;

  function stop(message) {
    if (w) w.terminate();
    w = null;
    if (waiting) { const x = waiting; waiting = null; clearTimeout(x.timer); x.ko(new Error(message)); }
  }
  const ask = (m, move) => new Promise((ok, ko) => {
    waiting = { ok, ko, timer: setTimeout(() => stop("La règle est trop lente sur ce fichier : arrêtée après 30 secondes."), LIMIT) };
    w.postMessage(m, move || []);
  });
  async function start() {
    if (w) return;
    // lus par la page puis passés au worker : un worker ne peut pas toujours lire les fichiers de l'app lui-même
    files ||= Promise.all([fetch("yara-x.js").then(r => r.text()), fetch("yara-x.wasm").then(r => r.arrayBuffer())]).catch(e => { files = null; throw e; });
    const [js, wasm] = await files;
    const url = URL.createObjectURL(new Blob([js, WORK], { type: "text/javascript" }));
    w = new Worker(url, { type: "module" });
    w.onmessage = e => { const x = waiting; waiting = null; if (!x) return; clearTimeout(x.timer); e.data.error ? x.ko(new Error(e.data.error)) : x.ok(e.data); };
    w.onerror = e => stop(e.message || "Le moteur YARA n'a pas démarré.");
    try { await ask({ wasm }); } finally { URL.revokeObjectURL(url); }
  }
  return {
    stop,
    /* { warnings } ou { rule: [erreurs] } */
    async compile(source) { stop(""); await start(); return ask({ source }); },
    async scan(bytes) { if (!w) throw new Error("La règle est trop lente sur ce fichier : arrêtée après 30 secondes."); return (await ask({ bytes }, [bytes.buffer])).matches; },
  };
})();
