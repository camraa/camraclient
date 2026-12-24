"use strict";
/* CAMRA Client — conversation vocale : tu parles, Camra répond à voix haute, puis t'écoute de nouveau.
   Le déroulement et la barre sont communs avec CAMRA Web (voice.js). Ici : l'écoute passe par la dictée de l'app
   (app3.js, Whisper sur le PC, puis Windows) et la voix est une de celles installées dans Windows. */

const VOICE_TEXT = {
  title: "Conversation vocale", listen: "Je t'écoute…", think: "Camra réfléchit…", speak: "Camra parle", pause: "En pause", wait: "Réponds à l'écran",
  send: "Envoyer", skip: "Passer", resume: "Reprendre", stop: "Quitter la conversation vocale", voice: "Voix de Camra", auto: "Voix automatique",
  speed: "Vitesse", code: "Le code est affiché à l'écran.",
};
const VOICE_LOCALE = { fr: "fr-FR", en: "en-US", es: "es-ES", de: "de-DE", pt: "pt-BR", it: "it-IT", zh: "zh-CN", ru: "ru-RU" };
const voiceLang = () => { const l = S.settings.dictationLang || I18N.lang; return VOICE_LOCALE[l] || l; };
const VOICE_PAUSE = 1.4, VOICE_IDLE = 45;   // seconds: silence that ends what you say; nothing said at all

/* One sentence with the dictation, written in a box of its own instead of the message field */
function voiceListen(on) {
  let over = false, timer = 0;
  const box = h("span", {});
  const finish = async () => {
    if (over) return;
    over = true;
    clearInterval(timer);
    if (!Dict.anyVoice) { await dictStop(true); return on.done(""); }
    Dict.quiet = true;                              // a noise taken for a voice: no message, it listens again
    await dictStop(false);
    Dict.quiet = false;
    on.done(Dict.committed);
  };
  (async () => {
    while (Dict.busy) await wait(100);
    if (over) return;
    if (Dict.on) await dictStop(true);
    await dictStart(false, box);
    if (over) return void dictStop(true);          // left while the microphone was opening
    if (!Dict.on) { over = true; return on.fail(""); }   // dictStart has said why
    timer = setInterval(async () => {
      if (!Dict.on) {                               // ended by itself: 5 minutes, or the microphone unplugged
        over = true;
        clearInterval(timer);
        while (Dict.busy) await wait(100);
        return on.done(Dict.committed);
      }
      on.partial(dictText());
      const sec = Dict.len / DICT_RATE;
      if (!Dict.anyVoice) { if (sec > VOICE_IDLE) { over = true; clearInterval(timer); dictStop(true); on.idle(); } }
      else if (sec - Dict.lastVoice / DICT_RATE > VOICE_PAUSE) finish();
    }, 150);
  })();
  return { finish, cancel() { if (over) return; over = true; clearInterval(timer); if (Dict.on && Dict.target === box) dictStop(true); } };
}

/* Sent like a typed message; what is already in the field stays there */
async function voiceSend(text) {
  const ta = $("#input");
  if (!ta || (S.cur && S.running.has(S.cur.id))) return false;
  const draft = ta.value;
  ta.value = text;
  const sent = submit();                            // reads and empties the field at once
  ta.value = draft;
  ta.dispatchEvent(new Event("input"));
  await sent;
  return !!S.cur && (S.running.has(S.cur.id) || voiceEnded === S.cur.id);
}
let voiceEnded = null;

CAMRA_VOICE.attach({
  t: k => I18N.t(VOICE_TEXT[k]), lang: voiceLang, toast, listen: voiceListen, send: text => { voiceEnded = null; return voiceSend(text); },
  mount: bar => $("#composer")?.prepend(bar),
  onToggle: on => { document.body.classList.toggle("voice-on", on); $("#btn-voice")?.setAttribute("aria-pressed", String(on)); },
});

const voiceHere = d => !!S.cur && d.sessionId === S.cur.id;
on("turn.start", d => { if (voiceHere(d)) CAMRA_VOICE.begin(); });
on("msg.delta", d => { if (voiceHere(d)) CAMRA_VOICE.delta(d.text || ""); });
on("msg.append", d => { if (voiceHere(d) && d.message.role === "assistant") CAMRA_VOICE.part(); });
on("tool.approval", d => { if (voiceHere(d)) CAMRA_VOICE.wait(true); });
on("tool.question", d => { if (voiceHere(d)) CAMRA_VOICE.wait(true); });
on("tool.running", d => { if (voiceHere(d)) CAMRA_VOICE.wait(false); });
on("turn.end", d => {
  voiceEnded = d.sessionId;
  if (!voiceHere(d)) return;
  if (d.error === "Arrêté.") CAMRA_VOICE.hush();
  CAMRA_VOICE.end(!!d.error && d.error !== "Arrêté.");
});

// another conversation is opened: its answer is not the one being read
let voiceSession = null;
const voiceLeave = () => { const id = S.cur?.id || null; if (id !== voiceSession) { if (voiceSession) CAMRA_VOICE.reset(); voiceSession = id; } };
const _renderTimeline13 = renderTimeline;
renderTimeline = function () { voiceLeave(); _renderTimeline13(); };
const _renderHome13 = renderHome;
renderHome = function () { voiceLeave(); _renderHome13(); };

// the dictation button and its shortcut act on the conversation while it is on
const _dictToggle13 = dictToggle;
dictToggle = function (viaKey) { CAMRA_VOICE.on ? CAMRA_VOICE.action() : _dictToggle13(viaKey); };

async function voiceToggle() {
  if (CAMRA_VOICE.on) return CAMRA_VOICE.stop();
  if (!S.settings.hasKey) return showWelcome();
  if (Dict.on) await dictStop(false);
  CAMRA_VOICE.start();
}
ACTIONS.push({ id: "voice", label: "Conversation vocale", def: "Ctrl+Shift+Y", run: voiceToggle });
document.addEventListener("click", e => { if (e.target.closest("#btn-voice")) { e.preventDefault(); voiceToggle(); } });

/* The shortcut that dictates into any application (DictateWindow.cs): in CAMRA it uses the message field, elsewhere it
   takes the microphone over from what CAMRA was listening to. */
on("dictate.here", () => dictToggle(true));
on("dictate.start", () => { if (CAMRA_VOICE.on) CAMRA_VOICE.stop(); else if (Dict.on) dictStop(false); });
