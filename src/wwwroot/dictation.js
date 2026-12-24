"use strict";
/* CAMRA Client — dictation: choice of the microphone, capture, live transcription (Whisper on this PC, then Windows).
   Shared by the message field (app3.js) and by the dictation into any application (dictate.html). The page gives
   $, rpc, toast, dictShow(final) and dictStop(cancel). */
const DICT_RATE = 16000, DICT_MAX_SEC = 300, DICT_PAUSE = 0.7, DICT_MAX_SEG = 25, DICT_TICK = 300;
const Dict = { on: false, busy: false, ctx: null, stream: null, node: null, src: null, rate: 48000, t0: 0, viaKey: false, total: 0, run: 0 };
const dictLive = () => localStorage.getItem("camra.dictLive") !== "0";

/* --- microphone choice. "" = the Windows default device. The label is kept too, because a device id can change
   when the mic is plugged into another USB port. */
const micPref = () => ({ id: localStorage.getItem("camra.dictMic") || "", label: localStorage.getItem("camra.dictMicLabel") || "" });
function setMicPref(id, label) {
  localStorage.setItem("camra.dictMic", id || "");
  localStorage.setItem("camra.dictMicLabel", id ? label || "" : "");
}
async function micList(askPermission) {
  const md = navigator.mediaDevices;
  if (!md?.enumerateDevices) return [];
  let mics = (await md.enumerateDevices()).filter(d => d.kind === "audioinput");
  // names are only given once the page has used a mic: open one for a moment to get them
  if (askPermission && mics.length && !mics.some(m => m.label)) {
    try { (await md.getUserMedia({ audio: true })).getTracks().forEach(t => t.stop()); } catch { }
    mics = (await md.enumerateDevices()).filter(d => d.kind === "audioinput");
  }
  // "default" and "communications" are aliases of a real device: the list shows the real ones only
  return mics.filter(m => m.deviceId && m.deviceId !== "default" && m.deviceId !== "communications")
    .map((m, i) => ({ id: m.deviceId, label: m.label || I18N.f("Micro {X}", i + 1) }));
}
async function micFind() {
  const p = micPref();
  if (!p.id) return null;
  const mics = await micList(false).catch(() => []);
  const m = mics.find(x => x.id === p.id) || (p.label && mics.find(x => x.label === p.label));
  if (m && m.id !== p.id) setMicPref(m.id, m.label);
  return m || { missing: true, label: p.label };
}
async function dictOpenStream() {
  const base = { channelCount: 1, echoCancellation: true, noiseSuppression: true, autoGainControl: true };
  const m = await micFind();
  if (m && m.missing) toast(I18N.f("Micro « {X} » introuvable : micro par défaut de Windows utilisé.", m.label || "?"));
  if (m && !m.missing) {
    try { return await navigator.mediaDevices.getUserMedia({ audio: { ...base, deviceId: { exact: m.id } } }); }
    catch (e) { if (e.name === "NotAllowedError") throw e; toast(I18N.f("Micro « {X} » inaccessible : micro par défaut de Windows utilisé.", m.label)); }
  }
  return navigator.mediaDevices.getUserMedia({ audio: base });
}

/* --- capture: 16 kHz buffer + a simple voice detector (adaptive noise floor) */
function dictReset() {
  Object.assign(Dict, { pcm: new Float32Array(DICT_RATE * 30), len: 0, pos: 0, next: 0, acc: 0, cnt: 0,
    segStart: 0, lastVoice: -1, segVoice: false, anyVoice: false, noise: 0.002,
    committed: "", partial: "", lastPartial: 0, job: null, pending: false, total: 0, run: Dict.run + 1 });
}
function dictPush(d) {
  const ratio = Dict.rate / DICT_RATE;
  if (Dict.len + d.length / ratio + 2 > Dict.pcm.length) {
    const n = new Float32Array(Dict.pcm.length * 2); n.set(Dict.pcm.subarray(0, Dict.len)); Dict.pcm = n;
  }
  if (!Dict.next) Dict.next = ratio;
  for (let i = 0; i < d.length; i++) {
    Dict.acc += d[i]; Dict.cnt++; Dict.pos++;
    if (Dict.pos >= Dict.next) { Dict.pcm[Dict.len++] = Dict.acc / Dict.cnt; Dict.acc = 0; Dict.cnt = 0; Dict.next += ratio; }
  }
  Dict.total += d.length;
  let s = 0; for (let i = 0; i < d.length; i += 4) s += d[i] * d[i];
  const rms = Math.sqrt(s / (d.length / 4));
  // the floor follows the room noise: quickly down, slowly up
  Dict.noise = rms < Dict.noise ? Dict.noise * 0.8 + rms * 0.2 : Dict.noise * 0.995 + rms * 0.005;
  Dict.noise = Math.min(0.03, Math.max(0.0004, Dict.noise));
  if (rms > Math.max(0.006, Dict.noise * 2.5)) { Dict.lastVoice = Dict.len; Dict.segVoice = true; Dict.anyVoice = true; }
  return Math.min(1, rms * 5);
}
function dictBindStream() {
  Dict.ctx = new AudioContext();
  Dict.rate = Dict.ctx.sampleRate;
  Dict.next = 0; Dict.pos = 0; Dict.acc = 0; Dict.cnt = 0;
  Dict.src = Dict.ctx.createMediaStreamSource(Dict.stream);
  Dict.node = Dict.ctx.createScriptProcessor(4096, 1, 1);
  Dict.node.onaudioprocess = e => {
    if (!Dict.on) return;
    const lvl = dictPush(e.inputBuffer.getChannelData(0));
    Dict.levels && (Dict.levels.push(lvl), Dict.levels.length > 400 && Dict.levels.splice(0, 200));
    const btn = $("#btn-mic");
    btn && btn.style.setProperty("--lvl", lvl.toFixed(2));
    Dict.onLevel && Dict.onLevel(lvl);
    if (Dict.len / DICT_RATE > DICT_MAX_SEC) dictStop(false);
  };
  Dict.src.connect(Dict.node); Dict.node.connect(Dict.ctx.destination);
  const tr = Dict.stream.getAudioTracks()[0];
  if (tr) tr.onended = () => { if (Dict.on && Dict.stream?.getAudioTracks()[0] === tr) { toast("Le micro a été débranché.", "err"); dictStop(false); } };
}
function dictCloseStream() {
  try { Dict.src.disconnect(); Dict.node.disconnect(); } catch { }
  Dict.stream && Dict.stream.getTracks().forEach(t => { t.onended = null; t.stop(); });
  Dict.ctx && Dict.ctx.close().catch(() => {});
  Dict.stream = Dict.ctx = Dict.src = Dict.node = null;
}

function dictText() {
  return [Dict.committed, Dict.partial].map(x => (x || "").trim()).filter(Boolean).join(" ");
}
function wavFrom(samples) {
  const buf = new ArrayBuffer(44 + samples.length * 2), v = new DataView(buf);
  const w = (p, s) => { for (let i = 0; i < s.length; i++) v.setUint8(p + i, s.charCodeAt(i)); };
  w(0, "RIFF"); v.setUint32(4, 36 + samples.length * 2, true); w(8, "WAVE"); w(12, "fmt ");
  v.setUint32(16, 16, true); v.setUint16(20, 1, true); v.setUint16(22, 1, true); v.setUint32(24, DICT_RATE, true);
  v.setUint32(28, DICT_RATE * 2, true); v.setUint16(32, 2, true); v.setUint16(34, 16, true); w(36, "data"); v.setUint32(40, samples.length * 2, true);
  const pcm = new Int16Array(buf, 44);
  for (let i = 0; i < samples.length; i++) { const s = Math.max(-1, Math.min(1, samples[i])); pcm[i] = s < 0 ? s * 0x8000 : s * 0x7fff; }
  return new Blob([buf], { type: "audio/wav" });
}
const blobToDataUrl = b => new Promise((res, rej) => { const r = new FileReader(); r.onload = () => res(r.result); r.onerror = rej; r.readAsDataURL(b); });
async function dictTranscribe(start, end, partial) {
  const wav = await blobToDataUrl(wavFrom(Dict.pcm.slice(start, end)));
  const r = await rpc("dictation.transcribe", { wav, partial, prompt: Dict.committed.slice(-200) });
  if (r.pending && !Dict.pending) { Dict.pending = true; }
  if (r.engine === "windows" && r.localError && !Dict.warned) { Dict.warned = true; toast(I18N.f("Transcription faite par Windows (Whisper : {X}).", r.localError), ""); }
  return (r.text || "").trim();
}
// one transcription at a time: either a live preview of the current phrase, or the final pass of a finished phrase
function dictStep() {
  if (!Dict.on || Dict.job || !dictLive()) return;
  const run = Dict.run, mine = () => run === Dict.run;   // a cancelled recording never writes into the next one
  const R = DICT_RATE, now = Dict.len, segLen = (now - Dict.segStart) / R;
  if (!Dict.segVoice) {
    if (segLen > 2) Dict.segStart = Math.max(Dict.segStart, now - Math.round(R * 0.3)); // drop silence, keep a short lead-in
    return;
  }
  const silence = (now - Math.max(Dict.lastVoice, Dict.segStart)) / R;
  if ((silence >= DICT_PAUSE && segLen > 1) || segLen >= DICT_MAX_SEG) {
    const start = Dict.segStart;
    Dict.segStart = now; Dict.segVoice = false; Dict.lastPartial = now;
    Dict.job = dictTranscribe(start, now, false)
      .then(t => { if (!mine()) return; if (t) Dict.committed = (Dict.committed + " " + t).trim(); Dict.partial = ""; })
      .catch(e => { if (mine()) toast(e.message, "err"); })
      .finally(() => { if (!mine()) return; Dict.job = null; if (Dict.on) dictShow(false); });
    return;
  }
  if (now - Dict.lastPartial < R * 0.5) return; // wait for more audio
  Dict.lastPartial = now;
  const seg = Dict.segStart;
  Dict.job = dictTranscribe(seg, now, true)
    .then(t => { if (mine() && Dict.on && seg === Dict.segStart) { Dict.partial = t; dictShow(false); } })
    .catch(() => {})
    .finally(() => { if (mine()) Dict.job = null; });
}
// after the microphone is closed: what was not transcribed yet, with full accuracy
async function dictFinish() {
  const run = Dict.run;
  if (Dict.job) await Dict.job.catch(() => {});
  if (run !== Dict.run) return;
  if (!dictLive() || !Dict.anyVoice) {
    // live preview off, or nothing loud enough for the detector: transcribe the whole recording once
    const t = await dictTranscribe(0, Dict.len, false);
    if (run === Dict.run) Dict.committed = t;
  } else if (Dict.len - Dict.segStart > DICT_RATE * 0.2 && (Dict.segVoice || Dict.partial)) {
    const t = await dictTranscribe(Dict.segStart, Dict.len, false);
    if (t && run === Dict.run) Dict.committed = (Dict.committed + " " + t).trim();
  }
  if (run === Dict.run) Dict.partial = "";
}

/* --- live waveform and timer, until Dict.levels is emptied */
function dictWave(cv, time) {
  Dict.levels = [];
  const draw = () => {
    if (!Dict.levels) return;
    const w = cv.clientWidth, H = 28, dpr = devicePixelRatio || 1;
    if (cv.width !== Math.round(w * dpr)) { cv.width = Math.round(w * dpr); cv.height = Math.round(H * dpr); }
    const g = cv.getContext("2d");
    g.setTransform(dpr, 0, 0, dpr, 0, 0);
    g.clearRect(0, 0, w, H);
    g.fillStyle = getComputedStyle(cv).color;
    const step = 4, n = Math.floor(w / step), L = Dict.levels;
    for (let i = 0; i < n; i++) {
      const v = L[L.length - n + i] ?? 0;
      const bh = Math.max(2, Math.min(H, v * H * 1.6));
      g.fillRect(i * step, (H - bh) / 2, 2, bh);
    }
    const sec = Math.floor((Dict.len || 0) / DICT_RATE);
    time.textContent = Math.floor(sec / 60) + ":" + String(sec % 60).padStart(2, "0");
    Dict.raf = requestAnimationFrame(draw);
  };
  Dict.raf = requestAnimationFrame(draw);
}
