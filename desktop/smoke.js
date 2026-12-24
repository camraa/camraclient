/* Run in the real window by desktop/smoke.sh (debug build): what a browser preview cannot show. One "[test] name: ok|FAIL" line each. */
(async () => {
  const wait = ms => new Promise(r => setTimeout(r, ms));
  const check = async (name, fn) => { let r; try { r = await fn(); } catch (e) { r = String(e); } testLog(`${name}: ${r === true ? "ok" : "FAIL " + JSON.stringify(r)}`); };
  addEventListener("error", e => testLog("error: FAIL " + e.message + " " + e.filename + ":" + e.lineno));
  await new Promise(r => addEventListener("load", r));
  await wait(2500);
  const id = (await rpc("session.create", {})).id;
  await check("rpc", async () => (await rpc("init")).version.length > 2);
  await check("accents", async () => { const r = await rpc("terminal.run", { cwd: S.home, command: "echo 'é → 中文 😀'" }); return r.includes("é → 中文 😀") || r; });
  // up to 10 s: a slow Mac had received 12 of them after 1.5 s
  await check("order", async () => { const seen = []; on("session.updated", s => seen.push(s.title)); for (let i = 0; i < 60; i++) rpc("session.update", { id, title: "" + i }); for (let i = 0; i < 100 && seen.length < 60; i++) await wait(100); return seen.length === 60 || seen.length; });
  await check("last title wins", async () => { for (let i = 0; i < 10; i++) { await Promise.all(["a", "b", "c", "d"].map(title => rpc("session.update", { id, title }))); const t = (await rpc("session.get", { id })).title; if (t !== "d") return t; } return true; });
  await check("settings saved together", async () => { for (let i = 0; i < 20; i++) { const accent = "#0000" + (10 + i), zoom = 1 + i / 100; await Promise.all([saveSettings({ accent }), saveSettings({ zoom })]); const s = await rpc("settings.get"); if (s.accent !== accent || s.zoom !== zoom) return [i, s.accent, s.zoom]; } await saveSettings({ accent: "#8b5cf6", zoom: 1 }); return true; });
  // no network, conversation refused...: what was typed comes back in the field, with its file
  await check("message kept when it cannot leave", async () => { const real = rpc, bad = [];
    for (const refused of ["session.create", "chat.send"]) {
      newTab(); await wait(100);
      rpc = (m, p) => m === refused ? Promise.reject(new Error("smoke")) : real(m, p);
      $("#input").value = "mon message"; S.attachments = [{ name: "a.txt", text: "x" }];
      try { await submit(); } catch (e) { bad.push(refused + ": " + e); }
      if ($("#input").value !== "mon message" || S.attachments.length !== 1) bad.push([refused, $("#input").value, S.attachments.length]);
      $("#input").value = ""; S.attachments = [];
    }
    rpc = real; return !bad.length || bad; });
  await check("secure", () => isSecureContext && !!navigator.mediaDevices?.getUserMedia || [isSecureContext, String(navigator.mediaDevices)]);
  // macOS: a paste asked by a script opens a "Paste" menu and waits for a click, so the clipboard is read with pbpaste
  await check("clipboard", async () => { await rpc("clipboard.set", { text: "camra é" });
    if (navigator.platform.startsWith("Mac")) { const r = await rpc("terminal.run", { cwd: S.home, command: "LC_ALL=en_US.UTF-8 pbpaste" }); return r.includes("camra é") || r; }
    const ta = h("textarea"); document.body.append(ta); ta.focus();
    const ok = document.execCommand("paste"); const v = ta.value; ta.remove(); return !ok || v === "camra é" || v; });
  await check("storage", () => { const before = localStorage.getItem("smoke"); localStorage.setItem("smoke", "1"); testLog("storage kept from last run: " + before); return true; });
  await check("texts", () => { const d = h("div", {}, "Ouvrir Windows Terminal"), e = h("div", {}, "Micro : par défaut de Windows"); document.body.append(d, e); return wait(50).then(() => { const t = d.textContent + "|" + e.textContent; d.remove(); e.remove(); return !/Windows/.test(t) || t; }); });
  await check("cd", async () => { await termRun("cd /tmp"); return /\/tmp$/.test(Term.cwd) || Term.cwd; });

  // an artifact runs, but cannot leave its frame nor talk to the app
  const got = [];
  addEventListener("message", e => { if (e.data && e.data.camraArtifact === "error") got.push(e.data.message); });
  const code = `<h1>test</h1><script>
    const say = m => window.parent.postMessage({ camraArtifact: "error", message: m }, "*");
    say("runs origin=" + window.origin);
    const msg = JSON.stringify({ id: 1, method: "session.create", params: { cwd: "/hacked" } });
    for (const h of Object.values({ a: "Photinointerop", b: "photinointerop" })) try { window.webkit.messageHandlers[h].postMessage(msg); say("native channel reachable: " + h); } catch (e) {}
    try { window.external.sendMessage(msg); say("sendMessage reachable"); } catch (e) {}
    fetch("camra://app/index.html").then(r => r.text()).then(t => say("LEAK " + t.length)).catch(() => say("fetch blocked"));
    setTimeout(() => { location.href = "http://127.0.0.1:8788/leak?x=1"; }, 700);
  <\/script>`;
  CAMRA_ARTIFACTS.open({ id: "t", type: "html", title: "t", code });
  await wait(3500);
  testLog("artifact said: " + JSON.stringify(got));
  await check("artifact runs", () => got.some(m => m.includes("origin=null")) || got);
  await check("artifact cannot read the page", () => got.includes("fetch blocked") && !got.some(m => m.includes("LEAK")) || got);
  await check("artifact cannot call the app", async () => !(await rpc("session.list")).some(s => s.cwd === "/hacked"));
  // documents and charts (docs.js): the fonts and the decompression are those of the real window
  await check("documents", async () => { const bad = [];
    for (const type of ["docx", "pdf", "pptx", "xlsx"]) { const r = await CAMRA_DOCS.make(type, "Test", type === "xlsx" ? "## A\na,b\n1,=A2*2" : "# Été\n\nTexte\n\n```chart\n{\"labels\":[\"a\"],\"series\":[{\"values\":[1]}]}\n```"); if (r.errors.length || r.bytes.length < 1000) bad.push(type); }
    return !bad.length || bad; });
  await check("spreadsheet", async () => { const r = await CAMRA_DOCS.make("xlsx", "T", "## A\nx,y\n1,2\n3,4"); const text = await CAMRA_DOCS.analyze("t.xlsx", r.bytes.buffer, [{ y: "sum(y)" }]); return /6/.test(text) || text; });
  // YARA (yara.js): WebAssembly in a worker of the real window; a rule that never ends must not freeze the app
  await check("yara", async () => { const c = await YARA.compile('rule t { strings: $a = "camra" condition: $a }'); if (c.rule) return c.rule; const m = await YARA.scan(new TextEncoder().encode("xx camra")); return m[0]?.patterns[0].matches[0].offset === 3 || m; });
  await check("yara error", async () => (await YARA.compile("rule t {")).rule?.length > 0);
  await rpc("session.delete", { id });
  testLog("done");
})();
