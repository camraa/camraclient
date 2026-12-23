"use strict";
/* Dictation into any application. DictateWindow.cs opens this strip over it when the shortcut is pressed, without taking
   the keyboard, and types the text into the application at the end. The microphone is only open in the "listen" phase,
   and this strip is on screen all that time. The text never goes through the clipboard, except with the Copy button. */
const $ = s => document.querySelector(s);
const host = window.chrome.webview, waiting = new Map();
let seq = 0;
const rpc = (method, params = {}) => new Promise((resolve, reject) => { waiting.set(++seq, { resolve, reject }); host.postMessage({ id: seq, method, params }); });

const SILENCE = 30, NOBODY = 15;   // seconds: silence that ends the dictation; nothing said at all
let phase = "idle", turn = 0, settings = {}, shortcut = "", hideTimer = 0;

function setPhase(p, state) {
  phase = p;
  $("#d").dataset.phase = p;
  $("#d-state").textContent = state;
  $("#d-ok").hidden = p !== "listen";
  $("#d-copy").hidden = true;
  $("#d-close").title = I18N.t(p === "done" || p === "error" ? "Fermer" : "Annuler");
}
const setText = t => { $("#d-text").textContent = t; };
// a remark of dictation.js: another microphone used, Whisper replaced by Windows…
function toast(message) { if (phase === "listen" || phase === "opening") setText(I18N.t(message)); }
function dictShow() { setText(dictText()); }
function dictStop(cancel) { cancel ? stop() : finish(); }

function closeMic() {
  Dict.on = false;
  clearInterval(Dict.timer);
  cancelAnimationFrame(Dict.raf);
  Dict.levels = null;
  dictCloseStream();
}
function hideIn(seconds) { clearTimeout(hideTimer); hideTimer = setTimeout(() => $("#d").matches(":hover") ? hideIn(2) : stop(), seconds * 1000); }
/* Nothing is written, nothing is kept */
function stop() {
  turn++;
  clearTimeout(hideTimer);
  if (Dict.on) closeMic();
  dictReset();
  setPhase("idle", "");
  setText("");
  rpc("dictate.hide");
}
function fail(message, text = "") {
  if (Dict.on) closeMic();
  setPhase("error", message);
  setText(text);
  $("#d-copy").hidden = !text;
  rpc("dictate.idle");
  hideIn(text ? 20 : 6);
}

async function start(d) {
  const mine = ++turn;
  clearTimeout(hideTimer);
  if (Dict.on) closeMic();
  dictReset();
  setPhase("opening", "");                      // at once: the shortcut can be released before the settings are read
  setText("");
  settings = await rpc("settings.get");
  I18N.set(settings.language || "fr");
  document.documentElement.style.setProperty("--accent", settings.accent || "#8b5cf6");
  if (mine !== turn) return;
  shortcut = d.shortcut;
  setPhase("opening", I18N.t("Ouverture du micro…"));
  if (d.blocked) return fail(I18N.t("Ce logiciel tourne en administrateur : Windows empêche CAMRA d'y écrire."));
  let stream;
  try { stream = await dictOpenStream(); }
  catch (e) {
    if (mine === turn) fail(I18N.t("Micro inaccessible :") + " " + (e.name === "NotAllowedError" ? I18N.t("accès refusé (Paramètres Windows > Confidentialité > Microphone).") : e.message));
    return;
  }
  if (mine !== turn) return stream.getTracks().forEach(t => t.stop());   // cancelled meanwhile
  Dict.stream = stream;
  Dict.on = true;
  dictBindStream();
  setPhase("listen", I18N.f("{X} pour écrire, Échap pour annuler", shortcut));
  dictWave($("#d-wave"), $("#d-time"));
  rpc("dictation.warmup").catch(() => {});
  const t0 = Date.now();
  Dict.timer = setInterval(() => {
    const sec = Dict.len / DICT_RATE;
    if (!Dict.len && Date.now() - t0 > 3000) return fail(I18N.t("Le micro n'envoie aucun son."));
    if (Dict.anyVoice ? sec - Dict.lastVoice / DICT_RATE > SILENCE : sec > NOBODY) return finish();
    dictStep();
  }, DICT_TICK);
}

async function finish() {
  if (phase === "opening") return stop();       // released before the microphone was open: nothing was heard
  if (phase !== "listen") return;
  const mine = turn;
  setPhase("busy", I18N.t("Transcription…"));
  closeMic();
  await rpc("dictate.mark");                    // the application in front now is the one that gets the text
  if (mine !== turn) return;
  if (!Dict.anyVoice || Dict.len / DICT_RATE < 0.5) return fail(I18N.t("Je n'ai rien entendu. Parle plus près du micro ?"));
  try { await dictFinish(); } catch (e) { if (mine === turn) fail(I18N.t(e.message), Dict.committed); return; }
  if (mine !== turn) return;
  const text = Dict.committed;
  Dict.pcm = new Float32Array(0);
  if (!text) return fail(I18N.t("Je n'ai rien entendu. Parle plus près du micro ?"));
  setText(text);
  // a space after it, so that the next dictation does not stick to this one
  const spaced = (settings.dictationLang || settings.language) === "zh" ? text : text + " ";
  const r = await rpc("dictate.write", { text: spaced }).catch(e => e.message);
  if (mine !== turn) return;
  if (r !== "ok") return fail(I18N.t(r === "moved" ? "Tu as changé de fenêtre : le texte n'a pas été écrit en entier." : "Windows a empêché CAMRA d'écrire dans ce logiciel."), text);
  setPhase("done", I18N.t("Texte écrit ✓"));
  $("#d-copy").hidden = false;                  // no text field was selected there: it is not lost
  hideIn(4);
}

// first dictation: the model is being downloaded
function progress(p) {
  const text = p >= 1 ? I18N.t("Modèle installé.") : I18N.f("Téléchargement du modèle de dictée… {X} %", Math.round(p * 100));
  if (phase === "busy") $("#d-state").textContent = text;
  else if (phase === "listen" && !dictText()) setText(text);
}

const on = { "dictate.start": start, "dictate.finish": finish, "dictate.cancel": stop, "dictation.progress": progress };
host.addEventListener("message", ({ data: m }) => {
  if (m.event) return void on[m.event]?.(m.data);
  const w = waiting.get(m.id);
  waiting.delete(m.id);
  if (w) m.error ? w.reject(new Error(m.error)) : w.resolve(m.result);
});
$("#d-ok").onclick = finish;
$("#d-close").onclick = stop;
$("#d-copy").onclick = async () => { await rpc("clipboard.set", { text: $("#d-text").textContent }); $("#d-copy").textContent = I18N.t("Copié"); setTimeout(() => { $("#d-copy").textContent = "Copier"; }, 1500); hideIn(2); };
rpc("dictate.ready");
