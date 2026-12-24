"use strict";
/* CAMRA Client — v0.4: conversation sync with the camra.fr account (all devices + website). Loaded after app3.js. */

const Sync = { st: null, lastFocus: 0, manual: false };
const syncAgo = ts => { const d = Date.now() - ts, t = timeAgo(ts); return d < 60000 ? t : d >= 7 * 86400000 ? I18N.f("le {X}", t) : I18N.f("il y a {X}", t); };

function syncLabel(st) {
  if (!st || !st.available || !st.enabled) return null;
  if (st.running) return { t: "☁ Synchronisation…", c: "" };
  if (st.unavailable) return { t: "☁ Synchro bientôt disponible", c: "dim" };
  if (st.error) return { t: "☁ Synchro en erreur", c: "err" };
  if (!st.lastRun) return { t: "☁ Pas encore synchronisé", c: "dim" };
  return { t: "☁ Synchronisé" + (st.pending ? ` · ${st.pending} en attente` : ""), c: "ok" };
}
function renderSyncStatus() {
  const b = $("#sb-sync");
  if (!b) return;
  const l = syncLabel(Sync.st);
  b.classList.toggle("hidden", !l);
  if (!l) return;
  b.textContent = l.t;
  b.dataset.state = l.c;
  const st = Sync.st;
  b.title = st.error ? st.error : st.lastRun ? `Dernière synchronisation : ${syncAgo(st.lastRun)} — ${st.remote} conversation(s) sur ton compte. Clic : synchroniser maintenant.` : "Synchronisation des conversations avec ton compte camra.fr";
}
async function syncNow(quiet) {
  try {
    Sync.st = { ...(Sync.st || {}), running: true }; renderSyncStatus();
    Sync.manual = true;
    const r = await rpc("sync.run").finally(() => { Sync.manual = false; });
    Sync.st = r; renderSyncStatus();
    if (!quiet) {
      if (r.unavailable) toast("La synchronisation n'est pas encore disponible sur camra.fr.");
      else if (r.error) toast(r.error, "err");
      else toast(I18N.f("Synchronisé ✓") + (r.pulled ? I18N.f(" · {X} reçue(s)", r.pulled) : "") + (r.pushed ? I18N.f(" · {X} envoyée(s)", r.pushed) : ""), "ok");
    }
    return r;
  } catch (e) { if (!quiet) toast(e.message, "err"); }
}

on("sync.status", st => {
  Sync.st = st;
  renderSyncStatus();
  if (st.pulled && !Sync.manual) toast(`${st.pulled} conversation(s) reçue(s) depuis tes autres appareils`, "ok");
  if (S.view === "settings" && setPage === "account") refreshSyncCard();
});

// conversation deleted on another device
on("session.removed", d => {
  S.sessions.delete(d.id);
  if (S.tabs.includes(d.id)) closeTab(d.id);
  renderTabs(); renderSidebar(); updateStatus();
});

// conversation updated on another device while it is open here: reload it
on("session.updated", async sum => {
  if (!S.cur || S.cur.id !== sum.id || S.running.has(sum.id)) return;
  if ((S.cur.messages || []).length === sum.messageCount) return;
  try {
    const full = await rpc("session.get", { id: sum.id });
    if (S.cur && S.cur.id === sum.id && !S.running.has(sum.id)) { S.cur = full; renderTimeline(); }
  } catch { }
});

on("link.status", d => { if (d.status === "approved") toast("Compte relié ✓ Tes conversations se synchronisent sur tous tes appareils.", "ok"); });

window.addEventListener("focus", () => {
  if (Date.now() - Sync.lastFocus < 60000) return;
  Sync.lastFocus = Date.now();
  if (Sync.st && Sync.st.enabled && Sync.st.available) syncNow(true);
});

/* ------------------------------------------------------------------ account page card */
let syncCard = null;
function refreshSyncCard() {
  if (!syncCard || !syncCard.isConnected) return;
  const st = Sync.st || {};
  const info = syncCard.querySelector(".sync-info");
  if (!info) return;
  info.textContent = !st.available ? "Connecte ton compte camra.fr (ou colle ta clé) pour activer la synchronisation."
    : !st.enabled ? "Désactivée : tes conversations restent uniquement sur ce PC."
    : st.unavailable ? "Le site camra.fr ne propose pas encore la synchronisation : elle démarrera automatiquement dès qu'elle sera en ligne."
    : st.error ? "⚠ " + I18N.t(st.error)
    : st.lastRun ? I18N.f("Dernière synchronisation {X} · {X} conversation(s) sur ton compte", syncAgo(st.lastRun), st.remote) + (st.pending ? I18N.f(" · {X} en attente d'envoi", st.pending) : "") + "."
    : "En attente de la première synchronisation…";
}
function syncCardEl() {
  const st = Sync.st || {};
  syncCard = h("div", { class: "card" },
    row("Synchroniser mes conversations", "Retrouve tes conversations sur tous tes PC et sur camra.fr (depuis un Mac, Linux ou un téléphone), avec le même compte.",
      sw(S.settings.syncEnabled !== false, async v => { await saveSettings({ syncEnabled: v }); if (v) await syncNow(true); Sync.st = await rpc("sync.status"); renderSyncStatus(); refreshSyncCard(); })),
    row("État", h("span", { class: "sync-info" }), h("div", { style: "display:flex;gap:6px" },
      h("button", { class: "btn sm", disabled: !st.available, onclick: () => syncNow(false).then(refreshSyncCard) }, "Synchroniser maintenant"),
      h("button", { class: "btn sm", onclick: () => site("/panel?tab=conversations") }, "Voir sur camra.fr ↗"))),
    row("Ce qui est synchronisé", "Messages, titres, modèles et réglages de chaque conversation. Pas les fichiers de tes projets : le dossier de travail reste propre à chaque PC. Les conversations supprimées ici sont supprimées partout.", h("span", {})));
  setTimeout(refreshSyncCard, 0);
  return syncCard;
}
const _renderSettings4 = window.renderSettings;
window.renderSettings = function () {
  _renderSettings4();
  if (setPage !== "account") return;
  const page = $("#set-body .set-page");
  if (!page) return;
  const title = h("h4", {}, "Synchronisation");
  const card = syncCardEl();
  const next = page.querySelector("h4"); // right after the CAMRA account card, before "Outils connectés"
  if (next) { next.before(title); title.after(card); } else page.append(title, card);
};

/* ------------------------------------------------------------------ commands, menus, boot */
COMMANDS.push({ n: "/sync", d: "Synchroniser les conversations avec ton compte" });
const _runCommand4 = runCommand;
runCommand = async function (cmd, arg) { if (cmd === "/sync") return syncNow(false); return _runCommand4(cmd, arg); };
const _appMenu4 = appMenu;
appMenu = function () {
  const items = _appMenu4();
  const file = items.find(x => x && x.label === "Fichier");
  if (file) file.sub.splice(2, 0, { label: "Synchroniser les conversations", disabled: !(Sync.st && Sync.st.available), run: () => syncNow(false) });
  return items;
};
const _init4 = init;
init = async function () {
  await _init4();
  $("#sb-sync").onclick = () => syncNow(false);
  try { Sync.st = await rpc("sync.status"); renderSyncStatus(); } catch { }
  setInterval(renderSyncStatus, 30000);
};
