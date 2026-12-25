"use strict";
/* Themes of the app (src/wwwroot/themes.css, themes.js), without a browser: node --test tests/themes/themes.test.js */
const test = require("node:test"), assert = require("node:assert"), fs = require("node:fs"), path = require("node:path");
const dir = path.join(__dirname, "../../src/wwwroot");
const read = f => fs.readFileSync(path.join(dir, f), "utf8");

/* the values of each theme: :root of app.css, then the blocks of themes.css that name it */
const vars = block => Object.fromEntries([...block.matchAll(/(--[\w-]+)\s*:\s*([^;}]+)/g)].map(m => [m[1], m[2].trim()]));
const root = vars(read("app.css").match(/:root\{([\s\S]*?)\n\}/)[1]);
const blocks = [...read("themes.css").replace(/\/\*[\s\S]*?\*\//g, "").matchAll(/([^{}]+)\{([^}]*)\}/g)].filter(m => !/\s\./.test(m[1].trim()));
const themeVars = id => Object.assign({}, root, ...blocks.filter(m => m[1].includes(`[data-theme=${id}]`)).map(m => vars(m[2])));

let light = false;
const doc = { documentElement: { dataset: {}, style: { v: {}, setProperty(k, v) { this.v[k] = v; } } } };
const kept = {};
const Themes = new Function("document", "matchMedia", "localStorage", "getComputedStyle", read("themes.js").replace('"use strict";', "") + "\n;return Themes;")(
  doc, () => ({ get matches() { return light; }, addEventListener() {} }), { getItem: k => kept[k] ?? null, setItem: (k, v) => kept[k] = v },
  el => ({ getPropertyValue: k => themeVars(el.dataset.theme)[k] || "" }));
const ids = Themes.LIST.map(([id]) => id).filter(id => id !== "system");

test("the default theme is the look the app always had", () => {
  assert.deepEqual([themeVars("camra")["--bg"], themeVars("camra")["--surface2"], themeVars("camra")["--text"]], ["#0b0a10", "#1a1824", "#f2f0f7"]);
  for (const k of ["--bg", "--panel", "--surface", "--surface2", "--surface3", "--code", "--text", "--muted", "--dim"]) assert.equal(themeVars("camra")[k], root[k], k);
  const a = Themes.apply({ accent: "#8b5cf6" });
  assert.deepEqual([a.theme, a.accent, doc.documentElement.style.v["--accent-ink"]], ["camra", "#8b5cf6", "#0b0a10"]);
});

test("texts can be read on every background of every theme", () => {
  const bad = [];
  for (const id of ids) {
    const v = themeVars(id);
    for (const bg of ["--bg", "--panel", "--surface", "--surface2", "--surface3", "--code"]) {
      for (const [k, min] of [["--text", 7], ["--muted", bg === "--surface3" ? 4 : 4.5], ["--ok", 4], ["--err", 4], ["--amber", 4]]) {
        const c = Themes.contrast(v[k], v[bg]);
        if (c < min) bad.push(`${id}: ${k} on ${bg} = ${c.toFixed(2)}`);
      }
    }
    for (const k of ["--code-text", "--tok-k", "--tok-s", "--tok-c"]) if (Themes.contrast(v[k], v["--code"]) < 4) bad.push(`${id}: ${k} on code = ${Themes.contrast(v[k], v["--code"]).toFixed(2)}`);
  }
  assert.deepEqual(bad, []);
});

test("any accent colour can be read, and so can the text of a button", () => {
  for (const theme of ids) for (const accent of ["#8b5cf6", "#22d3ee", "#f5a524", "#34d399", "#f472b6", "#60a5fa", "#f87171", "#000000", "#ffffff", "#ffff00", "#00007f", "#808080"]) {
    const a = Themes.apply({ theme, accent });
    assert.match(a.accent, /^#[0-9a-f]{6}$/i);
    assert.ok(Themes.contrast(a.accent, a.bg) >= 4, `${theme} ${accent} -> ${a.accent}`);
    assert.ok(Themes.contrast(a.accent, Themes.ink(a.accent)) >= 4.5, `${theme} ${accent}: button`);
  }
});

test("system follows the system, and a theme that does not exist is the default one", () => {
  light = true; assert.equal(Themes.apply({ theme: "system" }).theme, "light"); assert.equal(Themes.now.bg, "#f4f3f8");
  light = false; assert.equal(Themes.apply({ theme: "system" }).theme, "camra");
  assert.equal(Themes.apply({ theme: "x\"]", accent: "red;}" }).theme, "camra");
  assert.equal(Themes.now.accent, Themes.ACCENT);
  assert.equal(JSON.parse(kept["camra.theme"]).theme, "x\"]");   // only read back through apply()
});

test("the three windows load the themes before their page", () => {
  for (const f of ["index.html", "quick.html", "dictate.html"]) assert.match(read(f).split("</head>")[0], /app\.css[\s\S]*themes\.css[\s\S]*themes\.js/);
});
