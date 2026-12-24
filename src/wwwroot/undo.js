"use strict";
/* CAMRA Client — retour arrière de l'agent : sous chaque réponse qui a modifié des fichiers, un résumé avec « Annuler »
   (Changes.UndoAfter), puis « Rétablir » (Changes.Redo) tant que l'agent n'a rien modifié d'autre.
   « Annuler » n'est proposé que sur la dernière réponse encore en place : on remonte réponse par réponse. */

const isAsk = m => m && m.role === "user" && !m.shell && !CAMRA_ARTIFACTS.isManual(msgText(m.content));

/* The answers that changed files, in order. A change belongs to the last message you sent before it. */
function changedAnswers(messages, list) {
  const turns = [];
  messages.forEach((m, i) => { if (isAsk(m)) turns.push({ index: i, end: messages.length, changes: [] }); });
  turns.forEach((t, k) => { if (turns[k + 1]) t.end = turns[k + 1].index; });
  for (const c of list) {
    if (c.dropped || (c.reverted && !c.undo)) continue;
    turns.findLast(t => t.index < c.msgIndex)?.changes.push(c);
  }
  return turns.filter(t => t.changes.length);
}
const countFiles = changes => new Set(changes.map(c => c.path.toLowerCase())).size;

let undoAsk = 0;
async function renderUndo() {
  const s = S.cur, n = ++undoAsk;
  if (!s) return;
  let list;
  try { list = await rpc("changes.list", { id: s.id }) || []; } catch { return; }
  if (n !== undoAsk || S.cur !== s || !$("#timeline .chat-head")) return;   // another conversation was opened meanwhile
  $$("#timeline .undo-card").forEach(x => x.remove());
  const running = S.running.has(s.id), follow = isNearBottom();
  const turns = changedAnswers(s.messages || [], list);
  const last = turns.findLast(t => t.changes.some(c => !c.reverted));
  for (const t of turns) {
    if (running && t.end === s.messages.length) continue;                   // still being written
    const next = $(`#timeline .msg.user[data-index="${t.end}"]`) || $("#live");
    const card = undoCard(s, t, { undo: !running && t === last, redo: !running });
    next ? next.before(card) : $("#timeline").append(card);
  }
  if (follow) scrollBottom(true);
}

function undoCard(s, t, can) {
  const live = t.changes.filter(c => !c.reverted);
  const undone = !live.length;
  const shown = undone ? t.changes : live;
  const redo = t.changes.find(c => c.canRedo);
  const names = [...new Map(shown.map(c => [c.path.toLowerCase(), c.path])).values()];
  const commands = s.messages.slice(t.index, t.end).reduce((k, m) => k + (m?.tool_calls || []).filter(c => c.function?.name === "run_command").length, 0);
  const busy = (label, title, run) => {
    const b = h("button", { class: "btn sm", title }, label);
    b.onclick = async () => { b.disabled = true; try { await run(); } catch (e) { toast(e.message, "err"); } renderUndo(); renderChanges(); };
    return b;
  };
  return h("div", { class: "undo-card" + (undone ? " undone" : "") },
    h("div", { class: "undo-text" },
      h("b", {}, undone ? I18N.f("{X} fichier{s} remis comme avant", names.length) : I18N.f("{X} fichier{s} modifié{s}", names.length)),
      h("span", { class: "undo-files raw", title: names.join("\n") }, names.slice(0, 3).map(baseName).join(", ") + (names.length > 3 ? "…" : "")),
      undone && commands ? h("small", {}, I18N.f("{X} commande{s} lancée{s} par l'agent {n'a pas été annulée|n'ont pas été annulées}.", commands)) : null),
    h("button", { class: "btn sm", onclick: () => { toggleRightPanel(true); setRpTab("changes"); } }, "Voir"),
    can.undo && !undone ? busy("Annuler les modifications", "Remettre les fichiers comme avant cette réponse", () => undoAnswer(s, t)) : null,
    can.redo && undone && redo ? busy("Rétablir", "Remettre les modifications de l'agent", () => redoAnswer(s, redo.undo)) : null);
}

const touchedDialog = (touched, title, text, ok) => confirmDialog(title, h("span", {}, text, h("span", { class: "undo-list mono raw" }, touched.slice(0, 8).join("\n") + (touched.length > 8 ? "\n…" : ""))), ok);

async function undoAnswer(s, t) {
  const { touched } = await rpc("changes.undoInfo", { id: s.id, index: t.index });
  if (touched.length && !(await touchedDialog(touched, "Annuler quand même ?",
    "Ces fichiers ont changé depuis que l'agent les a écrits. Ils reviendront à leur état d'avant la réponse. « Rétablir » les remettra comme maintenant.", "Annuler les modifications"))) return;
  report(await rpc("changes.undo", { id: s.id, index: t.index }), "{X} fichier{s} remis comme avant");
}
async function redoAnswer(s, undo) {
  let r = await rpc("changes.redo", { id: s.id, undo });
  if (r.touched) {
    if (!(await touchedDialog(r.touched, "Rétablir quand même ?", "Ces fichiers ont changé depuis l'annulation. Ce que tu y as écrit sera remplacé par la version de l'agent.", "Rétablir"))) return;
    r = await rpc("changes.redo", { id: s.id, undo, force: true });
  }
  report(r, "{X} fichier{s} rétabli{s}");
}
function report(r, done) {
  if (r.files) toast(I18N.f(done, r.files), "ok");
  if (r.failed.length) toast(I18N.f("Impossible d'écrire {X}. Ferme le programme qui l'utilise et réessaie.", r.failed.map(baseName).join(", ")), "err");
  if (r.kept.length) toast(I18N.f("{X} : trop gros pour être annulé, laissé tel quel.", r.kept.map(baseName).join(", ")), "err");
}

const _renderTimelineUndo = renderTimeline;
renderTimeline = function () { _renderTimelineUndo(); renderUndo(); };
const _revertFromUndo = revertFrom;
revertFrom = async function (c, list) { await _revertFromUndo(c, list); renderUndo(); };
for (const ev of ["turn.start", "turn.end"]) on(ev, d => { if (S.cur && d.sessionId === S.cur.id) renderUndo(); });
