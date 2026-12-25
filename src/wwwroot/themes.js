"use strict";
/* CAMRA Client — themes (themes.css) and accent colour. Loaded in the <head> of the three windows (index, quick, dictate), so that a light theme
   does not start with a dark flash: the last choice is kept in localStorage, the settings of the app decide as soon as they arrive. */
const Themes = (() => {
  // in the order of the settings; "system" follows Windows
  const LIST = [["camra", "Camra"], ["black", "Noir profond"], ["night", "Bleu nuit"], ["forest", "Forêt"], ["coffee", "Café"], ["light", "Clair"], ["sand", "Sable"], ["system", "Comme Windows"]];
  const ACCENT = "#8b5cf6", KEPT = "camra.theme";
  const lightSystem = matchMedia("(prefers-color-scheme: light)");
  const now = { theme: "camra", accent: ACCENT, bg: "#0b0a10", text: "#f2f0f7" };   // what is on screen, for the canvas of the home page

  const rgb = hex => { const n = parseInt(hex.slice(1), 16); return [(n >> 16) & 255, (n >> 8) & 255, n & 255]; };
  const isHex = c => /^#[0-9a-f]{6}$/i.test(c || "");
  const luminance = hex => { const [r, g, b] = rgb(hex).map(v => (v /= 255) <= .03928 ? v / 12.92 : ((v + .055) / 1.055) ** 2.4); return .2126 * r + .7152 * g + .0722 * b; };
  const contrast = (a, b) => { const x = luminance(a), y = luminance(b); return (Math.max(x, y) + .05) / (Math.min(x, y) + .05); };
  const isLight = hex => luminance(hex) > .4;
  const resolve = theme => theme === "system" ? (lightSystem.matches ? "light" : "camra") : LIST.some(([id]) => id === theme) ? theme : "camra";

  /* The accent is also the colour of links and buttons: any colour can be chosen, it is made darker (light theme) or lighter (dark theme) until it can be read. */
  function readable(accent, bg) {
    if (!isHex(accent)) accent = ACCENT;
    const to = isLight(bg) ? 0 : 255, min = isLight(bg) ? 4.5 : 4;
    let c = accent;
    for (let k = 1; k <= 20 && contrast(c, bg) < min; k++) c = "#" + rgb(accent).map(v => Math.round(v + (to - v) * k / 20).toString(16).padStart(2, "0")).join("");
    return c;
  }
  const ink = accent => contrast(accent, "#0b0a10") >= contrast(accent, "#ffffff") ? "#0b0a10" : "#ffffff";

  function apply(settings) {
    const root = document.documentElement;
    root.dataset.theme = now.theme = resolve(settings.theme);
    const css = getComputedStyle(root);
    now.bg = css.getPropertyValue("--bg").trim() || now.bg;
    now.text = css.getPropertyValue("--text").trim() || now.text;
    now.accent = readable(settings.accent, now.bg);
    root.style.setProperty("--accent", now.accent);
    root.style.setProperty("--accent-ink", ink(now.accent));
    try { localStorage.setItem(KEPT, JSON.stringify({ theme: settings.theme, accent: settings.accent })); } catch { /* storage refused: only the flash comes back */ }
    return now;
  }
  try { apply(JSON.parse(localStorage.getItem(KEPT)) || {}); } catch { /* first start */ }

  return { LIST, ACCENT, now, apply, resolve, readable, ink, contrast, rgb, isLight, onSystem: fn => lightSystem.addEventListener("change", fn) };
})();
