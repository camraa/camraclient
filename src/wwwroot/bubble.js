"use strict";
/* The setting of the floating bubble (Windows only: Bubble.cs). It is also switched from the tray icon and from the bubble. */
const bubbleRow = st => row("Bulle flottante", "Un petit bouton rond reste par-dessus les autres logiciels tant que CAMRA est ouvert. Clic : poser une question. Clic droit : capturer l'écran. Il se déplace à la souris et disparaît pendant un jeu ou un film en plein écran.",
  sw(st.bubble, async v => { await saveSettings({ bubble: v }); rpc("window.bubble"); }));
on("bubble.changed", v => { S.settings.bubble = v; if (S.view === "settings") renderSettings(); });
