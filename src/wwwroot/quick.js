"use strict";
/* The small question window: one question, its answer, and a follow-up if needed. Each one is a normal Chat conversation
   (no access to files or commands), found later in CAMRA. The clipboard is only sent when its button is on. */
(() => {
  const $ = s => document.querySelector(s);
  const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };
  const host = window.chrome.webview, waiting = new Map();
  let seq = 0;
  const rpc = (method, params = {}) => new Promise((resolve, reject) => { waiting.set(++seq, { resolve, reject }); host.postMessage({ id: seq, method, params }); });

  const input = $("#q-input"), log = $("#q-log"), clipBtn = $("#q-clip"), acts = $("#q-acts"), model = $("#q-model");
  const FRESH = 2 * 60e3;       // hidden for longer: the next opening starts a new question
  let settings = {}, session = null, running = false, sending = false, clip = null, answer = null, text = "", frame = 0, used = 0;
  let shots = []; // screen captures, seen here before they are sent

  /* ---------------- height: the window follows its content ---------------- */
  function fit() {
    input.style.height = "auto";
    input.style.height = Math.min(input.scrollHeight, 160) + "px";
    const inner = [...log.children].reduce((h, c) => h + c.offsetHeight + 22, 0);
    rpc("quick.fit", { height: Math.ceil($(".q-bar").offsetHeight + $(".q-foot").offsetHeight + $("#q-shots").offsetHeight + (log.hidden ? 0 : Math.max(inner, 60) + 20) + 4) }).catch(() => {});
  }

  /* ---------------- state ---------------- */
  function reset() {
    if (running) return;
    session = null; answer = null; text = "";
    log.replaceChildren(); log.hidden = true;
    input.value = "";
    shots = []; paintShots();
    buttons();
  }
  function button(label, run) { const b = el("button", "btn sm", label); b.onclick = run; return b; }
  function buttons() {
    $("#q-stop").hidden = !running;
    acts.replaceChildren(...(session && !running ? [button("Copier", copy), button("Nouvelle question", () => { reset(); clipboard(); fit(); input.focus(); })] : []),
      ...(session ? [button("Ouvrir dans CAMRA", open)] : []));
    model.hidden = !!session;
    input.placeholder = I18N.t(session ? "Autre question…" : "Pose ta question…");
  }
  const open = () => rpc("quick.open", { id: session });
  async function copy(e) { const b = e.currentTarget; await navigator.clipboard.writeText(text); b.textContent = "Copié"; setTimeout(() => { b.textContent = "Copier"; }, 1500); }

  async function clipboard() {
    clip = await rpc("quick.clipboard").catch(() => null);
    clipBtn.hidden = !clip;
    clipBtn.setAttribute("aria-pressed", "false");
    if (clip) clipBtn.textContent = clip.image ? I18N.t("+ Image copiée") : I18N.f("+ Texte copié ({X} caractères)", clip.text.length);
  }
  const MAX_SHOTS = 4;
  function paintShots() {
    $("#q-shots").hidden = !shots.length;
    $("#q-shot").disabled = shots.length >= MAX_SHOTS;
    $("#q-shots").replaceChildren(...shots.map(s => {
      const b = el("button", "q-pic"), img = el("img");
      b.title = I18N.t("Retirer la capture"); img.src = s; img.alt = I18N.t("Capture d'écran");
      img.onload = fit;
      b.append(img, el("i", "", "✕"));
      b.onclick = () => { shots = shots.filter(x => x !== s); paintShots(); fit(); input.focus(); };
      return b;
    }));
  }
  const addShot = r => { if (r && shots.length < MAX_SHOTS) shots.push(r.image); paintShots(); fit(); input.focus(); };
  const clipOn = () => clip && clipBtn.getAttribute("aria-pressed") === "true";

  /* ---------------- answer ---------------- */
  function paint() {
    frame = 0;
    if (!answer) return;
    const low = log.scrollHeight - log.scrollTop - log.clientHeight < 60;
    answer.replaceChildren();
    for (const p of CAMRA_ARTIFACTS.has(text) ? CAMRA_ARTIFACTS.parse(text) : [{ text }]) {
      if (p.art) answer.append(button(I18N.f("{X} : ouvrir dans CAMRA", p.art.title || "Artifact"), open)); // shown by the main window
      else p.text.split(/(?:^|\n)[ \t]*```[ \t]*chart[^\n]*\n[\s\S]*?(?:\n[ \t]*```|$)/).forEach((part, i) => {
        if (i) answer.append(button(I18N.t("Graphique : ouvrir dans CAMRA"), open));   // drawn by the main window
        answer.insertAdjacentHTML("beforeend", MD.render(part));
      });
    }
    if (low) log.scrollTop = log.scrollHeight;
    fit();
  }
  function fail(message) {
    const box = el("div", "err", message);
    if (/^429|solde/i.test(message)) box.append(button("Acheter des tokens ↗", () => rpc("site.open", { path: "/panel?tab=subscriptions" })));
    answer ? answer.replaceWith(box) : log.append(box);
    answer = null; log.hidden = false;
    fit(); log.scrollTop = log.scrollHeight;
  }

  async function send() {
    const q = input.value.trim();
    if ((!q && !clipOn() && !shots.length) || running || sending) return;
    if (!settings.hasKey) { log.hidden = false; log.replaceChildren(el("div", "err", "Connecte d'abord ton compte camra.fr."), button("Ouvrir CAMRA", () => rpc("quick.open", { id: "" }))); return fit(); }
    sending = true;
    const withText = clipOn() && clip.text, images = [...shots, ...(clipOn() && clip.image ? [clip.image] : [])];
    // a fence longer than any in the text, so that it cannot close it
    const fence = withText ? "`".repeat(Math.max(3, ...(withText.match(/`+/g) || []).map(x => x.length + 1))) : "";
    const full = [q, withText ? `${fence}\n${withText}\n${fence}` : ""].filter(Boolean).join("\n\n");
    log.hidden = false;
    log.append(el("div", "me", q || (clipOn() ? clipBtn.textContent.replace(/^\+ /, "") : I18N.t("Capture d'écran"))));
    answer = el("div", "md"); answer.innerHTML = '<span class="q-wait"><i></i><i></i><i></i></span>';
    log.append(answer);
    text = "";
    input.value = ""; clipBtn.hidden = true; clip = null; shots = []; paintShots();
    fit(); log.scrollTop = log.scrollHeight;
    try {
      if (!session) session = (await rpc("session.create", { cwd: "", mode: "chat", model: model.value })).id;
      running = true; buttons();
      await rpc("chat.send", { id: session, text: full, images: images.length ? images : null });
    } catch (e) { running = false; fail(e.message); }
    sending = false; used = Date.now();
    buttons();
  }

  const on = {
    "msg.delta": d => { text += d.text; if (!frame) frame = requestAnimationFrame(paint); },
    "msg.append": d => {
      const m = d.message;
      if (m.role !== "assistant") return;
      if (m.error) return fail(m.error);
      if (typeof m.content === "string" && m.content) { text = m.content; paint(); }
      if ((m.tool_calls || []).length) text = ""; // memory or a skill: the answer comes next
    },
    "turn.end": d => { running = false; used = Date.now(); if (d.error && !text) fail(d.error); buttons(); fit(); },
  };
  host.addEventListener("message", ({ data: m }) => {
    if (!m.event) { const w = waiting.get(m.id); waiting.delete(m.id); if (w) m.error ? w.reject(new Error(m.error)) : w.resolve(m.result); return; }
    if (m.event === "quick.show") return shown();
    if (session && m.data && m.data.sessionId === session) on[m.event]?.(m.data);
  });

  /* ---------------- opening ---------------- */
  async function shown() {
    const shot = await rpc("quick.shot").catch(() => null); // captured from the bubble
    if (!running && Date.now() - used > FRESH) reset();
    settings = await rpc("settings.get");
    I18N.set(settings.language || "fr");
    document.documentElement.style.setProperty("--accent", settings.accent || "#8b5cf6");
    const list = Models.normalize(Models.FALLBACK);
    model.replaceChildren(...list.map(m => new Option(m.name, m.id, false, m.id === settings.defaultModel)));
    buttons();
    await clipboard();
    addShot(shot);
  }
  input.addEventListener("input", fit);
  input.addEventListener("keydown", e => { if (e.key === "Enter" && !e.shiftKey && !e.isComposing) { e.preventDefault(); send(); } });
  document.addEventListener("keydown", e => { if (e.key === "Escape") rpc("quick.hide"); });
  clipBtn.onclick = () => { clipBtn.setAttribute("aria-pressed", String(!clipOn())); input.focus(); };
  $("#q-shot").onclick = () => rpc("quick.capture").then(addShot, () => { if (!running) fail(I18N.t("La capture d'écran n'a pas marché.")); });
  $("#q-close").onclick = () => rpc("quick.hide");
  $("#q-stop").onclick = () => rpc("chat.stop", { id: session });
  shown();
})();
