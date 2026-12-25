/* CAMRA Client — "Signaler un bug": Aide menu, À propos, /signaler. The message goes to the staff as a Discord ticket, with a
   picture of the window and the technical journal when the user keeps them. Both are shown first: rectangles drawn on the
   picture hide what is private (they are part of the image that is sent), and the journal can be edited. See BugReport.cs. */

let reportOpen = false;
const BUG_MIN = 10, BUG_MAX = 1500, BUG_SIDE = 1600;

/** The picture in a canvas. Rectangles are drawn with the mouse; value() is the image as shown. */
function bugShot() {
  const cv = h("canvas", { class: "report-shot", role: "img", "aria-label": "Capture de l'app" });
  const g = cv.getContext("2d");
  let img = null, boxes = [], from = null;
  const draw = () => { g.drawImage(img, 0, 0, cv.width, cv.height); g.fillStyle = "#000"; for (const b of boxes) g.fillRect(...b); };
  const at = e => { const r = cv.getBoundingClientRect(); return [(e.clientX - r.left) * cv.width / r.width, (e.clientY - r.top) * cv.height / r.height]; };
  cv.onpointerdown = e => { if (!img || e.button) return; cv.setPointerCapture(e.pointerId); from = at(e); boxes.push([...from, 0, 0]); };
  cv.onpointermove = e => { if (!from) return; const [x, y] = at(e); boxes[boxes.length - 1] = [Math.min(x, from[0]), Math.min(y, from[1]), Math.abs(x - from[0]), Math.abs(y - from[1])]; draw(); };
  cv.onpointerup = cv.onpointercancel = () => { from = null; boxes = boxes.filter(b => b[2] > 3 && b[3] > 3); if (img) draw(); };
  return {
    el: cv, has: () => !!img,
    undo() { boxes.pop(); if (img) draw(); },
    async load(src) {
      const i = new Image();
      await new Promise((ok, no) => { i.onload = ok; i.onerror = () => no(new Error("Cette image est illisible.")); i.src = src; });
      const k = Math.min(1, BUG_SIDE / Math.max(i.naturalWidth, i.naturalHeight));
      cv.width = Math.max(1, Math.round(i.naturalWidth * k)); cv.height = Math.max(1, Math.round(i.naturalHeight * k));
      img = i; boxes = []; draw();
    },
    value: () => cv.toDataURL("image/jpeg", .85),
  };
}

async function openReport(text = "") {
  if (reportOpen) return;
  if (!S.settings.hasKey) return showWelcome();   // the ticket is opened for an account
  reportOpen = true;
  let info;
  try { info = await rpc("bug.open"); } catch { info = { image: "", journal: "" }; }

  const what = h("textarea", { class: "what", maxlength: BUG_MAX, placeholder: "Ce qui s'est passé, et ce que tu faisais juste avant." });
  what.value = text;
  const count = h("div", { class: "report-count" });
  const err = h("p", { class: "report-err hidden", role: "alert" });
  const send = h("button", { class: "btn primary" }, "Envoyer");
  const sayErr = m => { err.textContent = m || ""; err.classList.toggle("hidden", !m); };

  const shot = bugShot(), pick = h("input", { type: "file", accept: "image/*", class: "hidden" });
  const useShot = h("input", { type: "checkbox" }), useJournal = h("input", { type: "checkbox" });
  const journal = h("textarea", { class: "report-journal", spellcheck: "false" });
  journal.value = info.journal;
  const change = h("button", { class: "btn sm", onclick: () => pick.click() }, "Choisir une image");
  const shotExtra = h("div", { class: "extra" }, shot.el,
    h("p", { class: "muted" }, "Trace un rectangle sur ce qui doit rester caché. ", h("button", { class: "btn sm", onclick: () => shot.undo() }, "Annuler le dernier")));
  const shotPart = h("div", { class: "report-part" }, h("div", { class: "head" }, h("label", {}, useShot, h("span", {}, "Joindre la capture de l'app")), change, pick), shotExtra);
  const journalPart = h("div", { class: "report-part" }, h("div", { class: "head" }, h("label", {}, useJournal, h("span", {}, "Joindre le journal technique"))),
    h("div", { class: "extra" }, h("p", { class: "muted" }, "Démarrages, outils utilisés et erreurs. Jamais tes messages ni tes fichiers."),
      h("details", {}, h("summary", {}, "Lire ou modifier le journal"), journal)));

  const refresh = () => {
    useShot.disabled = !shot.has();
    shotPart.classList.toggle("off", !useShot.checked);
    journalPart.classList.toggle("off", !useJournal.checked);
    count.textContent = `${what.value.trim().length} / ${BUG_MAX}`;
    send.disabled = what.value.trim().length < BUG_MIN;
  };
  const loadImage = async src => { try { await shot.load(src); useShot.checked = true; sayErr(""); } catch (e) { sayErr(e.message); } refresh(); };
  const loadFile = f => { const r = new FileReader(); r.onload = () => loadImage(r.result); r.onerror = () => sayErr("Cette image est illisible."); r.readAsDataURL(f); };
  pick.onchange = () => { if (pick.files[0]) loadFile(pick.files[0]); pick.value = ""; };
  useShot.onchange = useJournal.onchange = what.oninput = refresh;
  useJournal.checked = !!info.journal;
  if (!info.journal) journalPart.classList.add("hidden");

  const dlg = h("div", { class: "dialog report", role: "dialog", "aria-modal": "true", "aria-labelledby": "report-title" },
    h("h3", { id: "report-title" }, "Signaler un bug"),
    h("p", {}, "Ton message ouvre un ticket sur le Discord de CAMRA, lié à ton compte. Seuls l'équipe et toi pouvez le lire."),
    h("div", { class: "report-body" }, what, count, shotPart, journalPart, err),
    h("div", { class: "btns" }, h("button", { class: "btn", onclick: () => close() }, "Annuler"), send));
  dlg.addEventListener("paste", e => { const f = [...e.clipboardData.files].find(x => x.type.startsWith("image/")); if (f) { e.preventDefault(); loadFile(f); } });
  dlg.addEventListener("keydown", e => { if (e.key === "Escape") { e.stopPropagation(); close(); } });
  const close = modal(dlg, () => { reportOpen = false; });

  send.onclick = async () => {
    send.disabled = true; send.textContent = "Envoi en cours…"; sayErr("");
    try {
      const r = await rpc("bug.send", { message: what.value.trim(), image: useShot.checked && shot.has() ? shot.value() : "", journal: useJournal.checked ? journal.value : "" });
      dlg.replaceChildren(h("h3", { id: "report-title" }, "Merci, c'est envoyé"),
        h("p", {}, r?.url ? "L'équipe te répond dans ton ticket Discord."
          : "L'équipe a reçu ton signalement. Ton compte n'est pas relié à notre serveur Discord : si besoin, elle te répond par e-mail."),
        h("div", { class: "btns" }, h("button", { class: "btn", onclick: () => close() }, "Fermer"),
          r?.url ? h("button", { class: "btn primary", onclick: () => { rpc("open.external", { url: r.url }); close(); } }, "Ouvrir le ticket ↗") : null));
    } catch (e) { sayErr(e.message); send.textContent = "Envoyer"; refresh(); }
  };
  refresh();
  setTimeout(() => what.focus(), 10);
  if (info.image) {
    await loadImage(info.image);
    if (inPrivate()) { useShot.checked = false; refresh(); }   // a private conversation is on it: only if the user asks for it
  }
}

COMMANDS.push({ n: "/signaler", d: "Signaler un bug à l'équipe CAMRA" });
const _runCommandReport = runCommand;
runCommand = async function (cmd, arg) { return cmd === "/signaler" ? openReport(arg) : _runCommandReport(cmd, arg); };

const _renderSettingsReport = window.renderSettings;
window.renderSettings = function () {
  _renderSettingsReport();
  if (setPage !== "about") return;
  $("#set-body .set-page .card")?.append(row("Un problème ?", "Écris à l'équipe, avec une capture et le journal technique si tu veux", h("button", { class: "btn", onclick: () => openReport() }, "Signaler un bug")));
};

/* browser preview (outside the app) */
const _mockCallReport = Mock.call;
Mock.call = async function (m, p) {
  if (m === "bug.open") return { image: this.shot || "", journal: "2026-12-25 14:02:11 démarrage 0.21.0 : Microsoft Windows 10.0.26100 X64\n2026-12-25 14:03:40 turn.start\n2026-12-25 14:03:52 tool.running read_file\n2026-12-25 14:03:53 erreur git.status IOException : <path>\n" };
  if (m === "bug.send") { this.bug = p; await new Promise(r => setTimeout(r, 300)); if (this.bugError) throw new Error(this.bugError); return { ok: true, private: !!this.bugPrivate, url: this.bugPrivate ? null : "https://discord.com/channels/1/2" }; }
  if (m === "crash.pending") return this.crash || { count: 0, items: [] };
  return _mockCallReport.call(this, m, p);
};
