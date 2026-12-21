/* CAMRA Client v0.8 — loaded after app5.js:
   "Piloter ce PC depuis camra.fr" (Remote.cs): from camra.fr/app/ on a phone, send messages to this PC's agent,
   watch the answer live and allow or refuse each file change and command. Off by default, Settings → Compte. */

const Remote = { st: null };
async function remoteStatus() { try { Remote.st = await rpc("remote.status"); } catch { Remote.st = null; } return Remote.st; }

let remoteCard = null;
function refreshRemoteCard() {
  if (!remoteCard || !remoteCard.isConnected) return;
  const st = Remote.st || {};
  const info = remoteCard.querySelector(".remote-info");
  const folder = remoteCard.querySelector(".remote-folder");
  if (folder) folder.textContent = st.folder || "Aucun dossier choisi";
  if (!info) return;
  info.textContent = !st.available ? "Connecte ton compte camra.fr pour utiliser le pilotage."
    : !st.enabled ? "Désactivé : personne ne peut envoyer de message à ce PC depuis le web."
    : st.state === "online" ? `Connecté : ouvre camra.fr/app/ sur ton téléphone et choisis « ${st.device} ».`
    : st.state === "error" ? "⚠ " + st.error
    : "Connexion à camra.fr…";
}
function remoteCardEl() {
  const st = Remote.st || {};
  remoteCard = h("div", { class: "card" },
    row("Piloter ce PC depuis camra.fr", "Depuis camra.fr/app/ (sur ton téléphone par exemple), envoie des messages à l'agent de ce PC et suis la réponse en direct. L'application doit rester ouverte.",
      sw(!!S.settings.remoteEnabled, async v => {
        if (v && !confirm(I18N.t("Activer le pilotage depuis camra.fr ?\n\nToute personne connectée à ton compte camra.fr pourra envoyer des messages à l'agent de ce PC. Chaque modification de fichier et chaque commande devra quand même être autorisée, sur le téléphone ou ici. La double authentification (2FA) est obligatoire sur ton compte."))) { renderSettings(); return; }
        await saveSettings({ remoteEnabled: v, remoteChoice: v ? "on" : "off" });
        await remoteStatus(); refreshRemoteCard();
      })),
    row("Dossier de travail", "Les nouvelles conversations lancées depuis le web travaillent uniquement dans ce dossier. Les conversations existantes gardent le leur.",
      h("div", { style: "display:flex;gap:6px;align-items:center" },
        h("code", { class: "remote-folder", style: "max-width:260px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap" }, st.folder || "Aucun dossier choisi"),
        h("button", { class: "btn sm", onclick: async () => {
          const p = await rpc("dialog.folder", { initial: S.settings.remoteFolder || S.home });
          if (p) { await saveSettings({ remoteFolder: p }); await remoteStatus(); refreshRemoteCard(); }
        } }, "Choisir"))),
    row("Terminal à distance", "Permet de taper des commandes PowerShell depuis camra.fr/app/, exécutées tout de suite sur ce PC. Elles démarrent dans le dossier de travail mais ne s'y limitent pas. À n'activer que si tu en as besoin.",
      sw(!!S.settings.remoteTerminal, async v => {
        if (v && !confirm(I18N.t("Activer le terminal à distance ?\n\nToute personne connectée à ton compte camra.fr pourra exécuter des commandes sur ce PC sans autre confirmation ici."))) { renderSettings(); return; }
        await saveSettings({ remoteTerminal: v });
      })),
    row("État", h("span", { class: "remote-info" }), h("button", { class: "btn sm", onclick: () => site("/app/") }, "Ouvrir camra.fr/app ↗")),
    row("Sécurité", "Rien n'écoute sur ce PC : c'est l'application qui se connecte à camra.fr. « Toujours autoriser » n'est jamais proposé depuis le web, et l'arrêt de cette option coupe tout de suite la connexion.", h("span", {})));
  setTimeout(refreshRemoteCard, 0);
  return remoteCard;
}
const _renderSettings6 = window.renderSettings;
window.renderSettings = function () {
  _renderSettings6();
  if (setPage !== "account") return;
  const page = $("#set-body .set-page");
  if (!page) return;
  const title = h("h4", {}, "Pilotage depuis le web");
  const card = remoteCardEl();
  const after = syncCard && syncCard.isConnected ? syncCard : null;
  if (after) after.after(title, card); else page.append(title, card);
  remoteStatus().then(refreshRemoteCard);
};

on("remote.status", st => { Remote.st = st; refreshRemoteCard(); });
on("remote.command", d => {
  if (d.type === "send") toast(`📱 Message reçu depuis camra.fr : « ${d.text} »`);
  else if (d.type === "stop") toast("📱 Arrêt demandé depuis camra.fr.");
  else if (d.type === "call") toast(`📱 Action depuis camra.fr : ${d.text.length > 120 ? d.text.slice(0, 120) + "…" : d.text}`);
  if (!document.hasFocus()) rpc("notify").catch(() => {});
});
remoteStatus();
