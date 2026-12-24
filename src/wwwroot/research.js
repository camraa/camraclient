"use strict";
/* CAMRA Client — recherche approfondie : un rapport long avec ses sources (Research.cs). Elle utilise bien plus de tokens
   qu'une réponse : le coût estimé et le solde sont affichés avant de lancer. Textes traduits : i18n-research.js. */

const RESEARCH_ICON = { research_plan: "🧭", web_search: "🔎", web_fetch: "🌐" };
const ResearchSteps = new Map();   // session id -> steps of the research being made
const researchStep = s => h("div", { class: "raw" }, `${RESEARCH_ICON[s.tool] || "•"} ${s.text || ""}`);

/* ------------------------------------------------------------------ what was searched and read */
on("research.step", d => {
  if (!ResearchSteps.has(d.sessionId)) ResearchSteps.set(d.sessionId, []);
  ResearchSteps.get(d.sessionId).push(d);
  if (!S.cur || S.cur.id !== d.sessionId) return;
  const box = ensureLive().querySelector(".dr-steps");
  if (box) box.append(researchStep(d));
  scrollBottom();
});
on("turn.end", d => ResearchSteps.delete(d.sessionId));
const _ensureLiveResearch = ensureLive;
ensureLive = function () {
  const live = _ensureLiveResearch(), steps = S.cur && ResearchSteps.get(S.cur.id);
  if (steps && !live.querySelector(".dr-steps")) live.prepend(h("div", { class: "dr-steps" }, steps.slice(0, -1).map(researchStep)));
  return live;
};
const _appendMessageResearch = appendMessage;
appendMessage = function (m, index, animate = true) {
  const live = $("#live");
  _appendMessageResearch(m, index, animate);
  // the reports made on camra.fr have the same steps
  if (!m || m.role !== "assistant" || !m.content || !Array.isArray(m.steps) || !m.steps.some(s => s && s.tool === "research_plan" || s && s.tool === "web_fetch")) return;
  const now = $("#live"), el = now && now === live ? now.previousElementSibling : $("#timeline").lastElementChild;
  if (el && el.classList.contains("assistant")) el.prepend(h("details", { class: "dr-steps" }, h("summary", {}, I18N.f("Recherches et pages lues ({X})", m.steps.length)), m.steps.filter(Boolean).map(researchStep)));
};

/* ------------------------------------------------------------------ dialog */
async function openResearch(question) {
  if (!S.settings.hasKey) return showWelcome();
  if (S.settings.webTools === false) return toast("La recherche web est coupée dans les réglages.", "err");
  if (S.cur && S.running.has(S.cur.id)) return toast("Une réponse est en cours.", "err");
  const ta = $("#input"), files = S.attachments.filter(a => a.text != null), images = S.attachments.filter(a => a.image).map(a => a.image);
  const joined = files.map(f => `Fichier joint : ${f.path || f.name}\n\`\`\`\n${f.text}\n\`\`\``).join("\n\n"), model = ctxModel();
  const text = h("textarea", { class: "dr-text", placeholder: "Que veux-tu savoir ?" });
  text.value = question || (ta ? ta.value.trim() : "");
  let costs = null, balance = null, timer = 0, asked = 0;
  const saved = localStorage.getItem("camra.research") === "deep" ? "deep" : "standard";
  const opts = [["standard", "Standard", "10 pages lues, rapport de quelques minutes de lecture"], ["deep", "Approfondie", "20 pages lues, vérifie ce qui manque, rapport plus long"]].map(([depth, name, sub]) => {
    const input = h("input", { type: "radio", name: "dr-depth", value: depth, onchange: () => draw() }), cost = h("em", {}, "…");
    input.checked = depth === saved;
    return { depth, input, cost, el: h("label", { class: "dr-opt" }, input, h("span", {}, h("b", {}, name), h("small", {}, sub)), cost) };
  });
  const left = h("p", { class: "muted" }), low = h("div", { class: "dr-low hidden" }, h("span", {}, "Ton solde ne suffit pas pour cette recherche."), h("button", { class: "btn", onclick: () => site("packs") }, "Acheter des tokens ↗"));
  const go = h("button", { class: "btn primary", onclick: start }, "Lancer la recherche");
  const depth = () => opts.find(o => o.input.checked).depth;
  function draw() {
    for (const o of opts) o.cost.textContent = costs ? I18N.f("≈ {X} tokens", fmtNum(costs[o.depth])) : "…";
    left.classList.toggle("hidden", balance == null);
    if (balance != null) left.textContent = I18N.f("Il te reste {X} tokens.", fmtNum(balance));
    const lacking = !!costs && balance != null && costs[depth()] > balance;
    low.classList.toggle("hidden", !lacking);
    go.disabled = !costs || lacking;   // never started without its price
  }
  async function price() {
    const n = ++asked;
    try {
      const r = await rpc("research.estimate", { model, chars: text.value.trim().length + joined.length });
      if (n !== asked) return;
      const rate = Models.RATES[model] || 4.2;
      costs = Object.fromEntries(Object.entries(r).map(([k, v]) => [k, Math.round(v.tokens * rate / 10000) * 10000]));
    } catch (e) { toast(e.message, "err"); }
    draw();
  }
  async function start() {
    const q = text.value.trim();
    if (!q) { text.focus(); return toast("Écris d'abord ta question."); }
    if (go.disabled) return;
    const d = depth();
    localStorage.setItem("camra.research", d);
    go.disabled = true;
    let id;
    try {
      id = await ensureSession();
      S.running.add(id); updateComposer(); renderTabs();
      await rpc("chat.send", { id, text: joined ? q + "\n\n" + joined : q, images, research: d });
    } catch (e) {
      if (id) { S.running.delete(id); updateComposer(); renderTabs(); }
      go.disabled = false;
      return toast(e.message, "err");
    }
    const box = $("#input");
    if (box) { box.value = ""; box.dispatchEvent(new Event("input")); }
    S.attachments = []; renderAttachments();
    close();
  }
  text.addEventListener("input", () => { clearTimeout(timer); timer = setTimeout(price, 500); });
  text.addEventListener("keydown", e => { if (e.key === "Enter" && (e.ctrlKey || e.metaKey)) { e.preventDefault(); start(); } });
  const n = files.length + images.length;
  const close = modal(h("div", { class: "dialog", style: "width:min(560px,94vw)" },
    h("h3", {}, "Recherche approfondie"), text, n ? h("p", { class: "muted" }, I18N.f("{X} fichier(s) ou photo(s) joint(s) à la question", n)) : null,
    h("div", { class: "dr-opts", role: "radiogroup", "aria-label": I18N.t("Profondeur") }, opts.map(o => o.el)), left, low,
    h("p", { class: "muted", style: "font-size:12px" }, "Coût estimé, pris sur ton solde : le montant exact dépend de la réponse. Garde CAMRA ouvert pendant la recherche."),
    h("div", { class: "btns" }, h("button", { class: "btn", onclick: () => close() }, "Annuler"), go)));
  setTimeout(() => text.focus(), 20);
  draw();
  price();
  rpc("account.get").then(a => { const b = findBalance(a); if (b) { balance = Math.max(0, b.value); draw(); } }).catch(() => { });
}
COMMANDS.push({ n: "/recherche", d: "Rapport long avec ses sources, à partir d'une question" });
const _runCommandResearch = runCommand;
runCommand = async function (cmd, arg) { return cmd === "/recherche" ? openResearch(arg) : _runCommandResearch(cmd, arg); };

/* browser preview (outside the app) */
const _mockCallResearch = Mock.call;
Mock.call = async function (m, p) {
  if (m === "research.estimate") return { standard: { tokens: 95500 }, deep: { tokens: 152000 } };
  if (m !== "chat.send" || !p.research) return _mockCallResearch.call(this, m, p);
  const s = this.sessions[p.id], um = { role: "user", content: p.text }, steps = [
    { tool: "research_plan", text: "prix · autonomie · aides" }, { tool: "web_search", text: "prix vélo électrique 2026" }, { tool: "web_search", text: "electric bike range test" },
    { tool: "web_fetch", text: "https://example.com/prix" }, { tool: "web_fetch", text: "https://example.org/autonomie" }];
  s.messages.push(um); s.title = p.text.slice(0, 40);
  dispatch({ event: "msg.append", data: { sessionId: s.id, index: s.messages.length - 1, message: um } });
  dispatch({ event: "turn.start", data: { sessionId: s.id } });
  steps.forEach((x, i) => setTimeout(() => dispatch({ event: "research.step", data: { sessionId: s.id, ...x } }), 300 * (i + 1)));
  setTimeout(() => {
    const am = { role: "assistant", model: s.model, steps, usage: { prompt: 104000, completion: 5200 }, content: "# Vélos électriques en 2026\n\nLes prix baissent [(1)](https://example.com/prix) et l'autonomie progresse [(2)](https://example.org/autonomie).\n\n| Gamme | Prix | Autonomie |\n|---|---|---|\n| Entrée | 900 € | 50 km |\n| Milieu | 2 000 € | 90 km |\n\n## Sources\n\n1. [Prix des vélos](https://example.com/prix) · example.com\n2. [Test d'autonomie](https://example.org/autonomie) · example.org" };
    s.messages.push(am);
    dispatch({ event: "msg.append", data: { sessionId: s.id, index: s.messages.length - 1, message: am } });
    dispatch({ event: "turn.end", data: { sessionId: s.id } });
  }, 3500);
  return true;
};
