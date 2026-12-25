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
  await check("theme and first launch", async () => { await saveSettings({ theme: "sand" }); for (let i = 0; i < 50 && (await rpc("settings.get")).windowColor !== "#f6f0e4"; i++) await wait(100); const color = (await rpc("settings.get")).windowColor, bg = getComputedStyle(document.body).backgroundColor; await saveSettings({ theme: "camra" });
    Guide.close?.(); openGuide("folder"); await wait(200); const cards = $$(".first-run-card").length; Guide.close(); return color === "#f6f0e4" && bg === "rgb(246, 240, 228)" && cards >= 2 || [color, bg, cards]; });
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
  for (let i = 0; i < 200 && !got.some(m => /^(fetch blocked|LEAK)/.test(m)); i++) await wait(100);
  await wait(2000);   // the page then tries to leave its frame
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
  // goal, list of tasks, own plugin, MCP rules: from the page to the files and back. The fake model never says that a goal is reached,
  // and asks for a command, which is refused.
  const dir = `/tmp/camra-smoke-${Date.now()}/projet`;   // a new one each time: git keeps the copies of the last run
  await rpc("terminal.run", { cwd: S.home, command: `mkdir -p "${dir}"` });
  const ended = async g => { const t = Date.now(); while (S.running.has(g) && Date.now() - t < 40000) { $(".approval .btn.danger")?.click(); await wait(100); } const why = S.sessions.get(g)?.messages?.findLast(m => m.error)?.error; testLog(`turn: ${Date.now() - t} ms${why ? `, error: ${why}` : ""}`); return !S.running.has(g); };   // 40 s: an Intel Mac of the CI needs more than 10
  await check("goal", async () => { newTab(); S.draft.cwd = dir; await wait(100); await runCommand("/goal", "Essai"); await wait(1200);
    $(".guided-dialog .btn.primary").click(); await wait(500); const g = S.cur?.id; if (!g || !(await ended(g))) return "not ended"; await wait(200);
    const goal = S.sessions.get(g).goal, bar = $("#goal-bar").textContent; return goal?.state === "paused" && goal.why === "idle" && !!$("#goal-bar .btn.primary") || [goal, bar, S.cur.messages.map(m => m.error || m.role)]; });
  await check("spending limit", async () => { newTab(); S.draft.cwd = dir; await wait(100); await runCommand("/goal", "Essai"); await wait(1200); const pick = $(".guided-dialog .cap-pick select"); pick.value = "1000000"; pick.dispatchEvent(new Event("change"));
    $(".guided-dialog .btn.primary").click(); await wait(500); const g = S.cur?.id; if (!g || !(await ended(g))) return "not ended"; await wait(200); localStorage.removeItem("camra.cap.goal");
    const goal = S.sessions.get(g).goal; await rpc("goal.clear", { id: g }); return goal.cap === 1000000 && goal.spent > 0 && goal.spent <= 1000000 || goal; });
  await check("todo", async () => { await runCommand("/todo", "Relire"); await runCommand("/todo", "Publier"); const m = (await rpc("session.get", { id: S.cur.id })).messages, t = lastTasks(m); return t?.items.length === 2 && m.length === S.cur.messages.length && $("#tasklist").textContent.includes("Publier") || [t, m.length, S.cur.messages.length]; });
  await check("own plugin", async () => { const p = await rpc("plugins.write", { id: "", plugin: { name: "essai", description: "", skills: [], mcp: "", commands: [{ name: "salut", description: "dit bonjour", content: "Salue $ARGUMENTS." }] } });
    S.settings = await rpc("plugins.install", { token: p.token, hooks: [], servers: [], values: {} }); const x = S.settings.plugins[0]; if (!isMine(x) || !pluginCommands().some(c => c.n === "/salut")) return x;
    await runCommand("/salut", "Zoé"); await wait(300); await ended(S.cur.id); const u = S.cur.messages.filter(m => m.role === "user").pop().content; const src = await rpc("plugins.source", { id: x.id });
    S.settings = await rpc("plugins.remove", { id: x.id }); return msgText(u).includes("/salut Zoé") && msgText(u).includes("Salue Zoé.") && src.commands[0].name === "salut" && !S.settings.plugins.length || [u, src]; });
  await check("team without git", async () => { try { await rpc("swarm.start", { cwd: dir, text: "x", lead: "camra-gpt", worker: "camra-gpt", audit: "camra-gpt" }); return "started"; } catch (e) { return /pas un dépôt git/i.test(e.message) || e.message; } });
  await check("team", async () => { await rpc("terminal.run", { cwd: dir, command: "git init -q -b main && git config user.name t && git config user.email t@example.com && echo a > a && git add a && git commit -qm un" });
    const s = await rpc("swarm.start", { cwd: dir, text: "x", lead: "camra-gpt", worker: "camra-gpt", audit: "camra-gpt", files: true }); S.sessions.set(s.id, s); S.running.add(s.id); await activate(s.id); await ended(s.id); await wait(300);
    const ok = s.swarm?.role === "lead" && !$("#swarm-bar").classList.contains("hidden") && S.sessions.get(s.id).swarm.phase === "split"; await rpc("worktree.discard", { id: s.id }); return ok || s; });
  await check("mcp rules", async () => { const r = await rpc("mcp.rules", { cwd: dir }); try { await rpc("mcp.allow", { cwd: dir, server: "absent", tools: null, on: true }); return "allowed"; } catch { } return !!r.servers && r.others.length === 0 || r; });
  await check("files of the agent", async () => { const r = await rpc("history.list", { kind: "", q: "", project: null, offset: 0 }); await runCommand("/fichiers", ""); await wait(500);
    const d = $(".it-dialog"), rows = d?.querySelectorAll(".fh-file").length; d?.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape" })); return rows === r.files.length && !$(".it-dialog") || [rows, r]; });
  await check("bug report", async () => { await openReport("La fenêtre reste blanche"); const j = $(".report-journal").value; if (!/démarrage \d/.test(j) || !/tool\.running/.test(j)) return j.slice(-400);
    const png = document.createElement("canvas"); png.width = png.height = 40; const data = png.toDataURL(); const r = await rpc("bug.send", { message: "La fenêtre reste blanche", image: data, journal: j });
    $(".dialog.report .btn.primary").click(); for (let i = 0; i < 50 && $(".dialog.report textarea"); i++) await wait(100); const end = $(".dialog.report").textContent; $(".dialog.report .btn").click(); return r.ok && /ticket/.test(end) && !$(".dialog.report") || [r, end]; });
  await rpc("session.delete", { id });
  testLog("done");
})();
