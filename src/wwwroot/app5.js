/* CAMRA Client v0.5 — loaded after app4.js:
   1. "Revenir ici" on each message you sent: cuts the conversation there (the text comes back in the input box)
      and, if you want, restores the files the agent changed since then (Rewind.cs + Changes.cs).
   2. Crash reports, opt-in: asked once when a report is waiting, then Settings → Préférences (Crash.cs). */

/* ------------------------------------------------------------------ 1. rewind */
const _appendMessage5 = appendMessage;
appendMessage = function (m, index, animate) {
  _appendMessage5(m, index, animate);
  if (!m || m.role !== "user" || m.shell || CAMRA_ARTIFACTS.isManual(msgText(m.content)) || typeof index !== "number") return;
  const els = $$("#timeline .msg.user:not(.shell)");
  const el = els[els.length - 1];
  if (!el || el.dataset.index) return;
  el.dataset.index = String(index);
  const btn = h("button", { class: "rewind", title: "Revenir à ce message : la suite de la conversation est retirée et tu peux le modifier" }, "↺ Revenir ici");
  btn.onclick = () => rewindTo(index);
  el.firstElementChild ? el.firstElementChild.append(btn) : el.append(btn);
};

async function rewindTo(index) {
  if (!S.cur) return;
  if (S.running.has(S.cur.id)) return toast("Arrête d'abord la réponse en cours.", "err");
  let info;
  try { info = await rpc("session.rewindInfo", { id: S.cur.id, index }); } catch (e) { return toast(e.message, "err"); }
  const restore = h("input", { type: "checkbox" });
  restore.checked = info.fileCount > 0;
  const files = info.fileCount
    ? h("div", { class: "rw-files" },
        h("label", { class: "rw-check" }, restore, " " + I18N.f("Restaurer aussi {X} fichier{s} modifié{s} par l'agent depuis ce message", info.fileCount)),
        h("ul", {}, ...info.files.slice(0, 8).map(f => h("li", { class: "mono" }, f)), info.fileCount > 8 ? h("li", {}, I18N.f("… et {X} autre(s)", info.fileCount - 8)) : null))
    : h("p", { class: "rw-note" }, "Aucun fichier n'a été modifié par l'agent depuis ce message.");
  const warn = info.commands ? h("p", { class: "rw-warn" }, I18N.f("⚠ {X} commande{s} lancée{s} par l'agent (installations, git, scripts…) ne {peut|peuvent} pas être annulée{s} : seuls les fichiers écrits par l'agent sont restaurés.", info.commands)) : null;
  const ok = await new Promise(res => {
    let done = false;
    const finish = v => { if (done) return; done = true; close(); res(v); };
    const dlg = h("div", { class: "dialog rw-dialog" },
      h("h3", {}, "Revenir à ce message ?"),
      h("p", {}, I18N.f("{X} message{s} (celui-ci compris) {sera retiré|seront retirés} de la conversation. Ton message revient dans le champ de saisie pour que tu puisses le modifier et le renvoyer.", info.messages)),
      files, warn,
      h("div", { class: "btns" }, h("button", { class: "btn", onclick: () => finish(false) }, "Annuler"), h("button", { class: "btn primary", onclick: () => finish(true) }, "Revenir ici")));
    const close = modal(dlg, () => finish(false));
  });
  if (!ok) return;
  let r;
  try { r = await rpc("session.rewind", { id: S.cur.id, index, restoreFiles: restore.checked }); } catch (e) { return toast(e.message, "err"); }
  try { S.cur = await rpc("session.get", { id: S.cur.id }); } catch { }
  renderTimeline();
  const ta = $("#input");
  if (ta) {
    ta.value = msgText(r.content);
    ta.dispatchEvent(new Event("input"));
    ta.focus();
    ta.setSelectionRange(ta.value.length, ta.value.length);
  }
  toast(r.restored ? I18N.f("Conversation reprise ici · {X} fichier{s} restauré{s}", r.restored) : "Conversation reprise ici", "ok");
}

/* ------------------------------------------------------------------ 2. crash reports (opt-in) */
// interface errors are kept like the app's own crashes (a few per run); nothing is sent without consent
window.addEventListener("error", e => { if (e.error || e.message) rpc("crash.js", { message: String(e.message || e.error), stack: String(e.error?.stack || `${e.filename}:${e.lineno}:${e.colno}`) }).catch(() => {}); });
window.addEventListener("unhandledrejection", e => { const r = e.reason; rpc("crash.js", { message: String(r?.message || r), stack: String(r?.stack || "") }).catch(() => {}); });

async function crashCheck() {
  let p;
  try { p = await rpc("crash.pending"); } catch { return; }
  if (!p.count) return;
  if (p.mode === "never") return rpc("crash.discard").catch(() => {});
  if (p.mode === "always") return rpc("crash.send").catch(() => {});
  const first = p.items[0] || {};
  const choice = await new Promise(res => {
    let done = false;
    const finish = v => { if (done) return; done = true; close(); res(v); };
    const dlg = h("div", { class: "dialog" },
      h("h3", {}, "CAMRA a rencontré une erreur"),
      h("p", {}, I18N.f("Veux-tu envoyer {X} à CAMRA pour nous aider à corriger le problème ? C'est anonyme : la version de l'app, celle de Windows et le message technique de l'erreur, sans ton compte. Jamais tes conversations ni tes fichiers ; les chemins, ton nom d'utilisateur, tes clés et e-mails sont masqués.", I18N.f(p.count > 1 ? "les {X} rapports d'erreur" : "le rapport d'erreur", p.count))),
      first.message ? h("pre", { class: "rw-pre" }, first.message) : null,
      h("details", { class: "crash-full" }, h("summary", {}, "Voir tout ce qui sera envoyé"), h("pre", { class: "rw-pre" }, p.items.map(r => JSON.stringify(r, null, 1).replace(/\\r?\\n|\\n/g, "\n")).join("\n\n"))),
      h("div", { class: "btns" },
        h("button", { class: "btn", onclick: () => finish("never") }, "Ne jamais envoyer"),
        h("button", { class: "btn", onclick: () => finish("once") }, "Envoyer cette fois"),
        h("button", { class: "btn primary", onclick: () => finish("always") }, "Toujours envoyer")));
    const close = modal(dlg, () => finish(null));
  });
  if (!choice) return;                                       // closed: ask again next start
  if (choice !== "once") await saveSettings({ crashReports: choice });
  if (choice === "never") return rpc("crash.discard").catch(() => {});
  try { const n = await rpc("crash.send"); if (n) toast("Merci, rapport envoyé.", "ok"); } catch { }
}

const _renderSettings5 = window.renderSettings;
window.renderSettings = function () {
  _renderSettings5();
  if (setPage !== "preferences") return;
  const page = $("#set-body .set-page");
  const cards = page ? $$(".card", page) : [];
  const last = cards[cards.length - 1];
  if (last) last.append(row("Rapports d'erreur", "Envoyer à CAMRA les erreurs de l'app (anonyme : version, Windows, message technique ; jamais tes conversations)",
    sel(S.settings.crashReports || "ask", [["ask", "Me demander"], ["always", "Toujours envoyer"], ["never", "Ne jamais envoyer"]], v => saveSettings({ crashReports: v }))));
};

const _init5 = init;
init = async function () {
  await _init5();
  setTimeout(crashCheck, 4000);
};
