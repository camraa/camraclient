"use strict";
/* CAMRA Client — la bibliothèque : tous les artifacts, fichiers et images des conversations de ce PC (Items.cs), avec les fichiers des
   projets et des assistants du compte. Même liste que dans CAMRA Web (webitems.js). Les dossiers et favoris sont dans library.js. */

const ITEM_KINDS = [["", "Tout"], ["art", "Artifacts"], ["file", "Fichiers"], ["img", "Images"]];
const ITEM_ICON = { html: "🧩", svg: "🎨", docx: "📄", pdf: "📕", pptx: "📊", xlsx: "📈" };

const spaceItems = () => [[S.spaces, "project"], [(S.assistants || []).filter(a => a.mine), "assistant"]].flatMap(([list, of]) =>
  (list || []).flatMap(p => (p.files || []).map(f => ({ k: "file", name: f.name, size: f.size, at: Number(p.updated) || 0, space: p.id, of, file: f.id, title: p.name }))));
const itemGet = x => x.space ? libApi(`/item?space=${x.space}&file=${x.file}`) : rpc("items.get", { conversation: x.conversation, index: x.i, kind: x.k, n: x.n || 0 });

function openItems() {
  let kind = "", q = "", asked = 0, timer = 0, shown = 0;
  const chips = h("div", { class: "it-chips", role: "group", "aria-label": "Bibliothèque" });
  const list = h("div", { class: "it-list" }), state = h("p", { class: "muted", role: "status" });
  const more = h("button", { class: "btn sm hidden", onclick: () => load(true) }, "Afficher plus");
  const search = h("input", { type: "text", placeholder: "Chercher un nom", oninput: () => { clearTimeout(timer); timer = setTimeout(() => { q = search.value.trim(); load(); }, 200); } });
  search.addEventListener("keydown", e => { if (e.key === "Escape") close(); });

  // an image is read when it comes into view, one after the other: they are big
  let line = Promise.resolve();
  const seen = new IntersectionObserver(all => { for (const e of all) if (e.isIntersecting) { seen.unobserve(e.target); line = line.then(() => e.target.isConnected && e.target._load()).catch(() => {}); } }, { rootMargin: "200px" });

  const drawChips = () => chips.replaceChildren(...ITEM_KINDS.map(([k, name]) => h("button", { class: "lib-chip", "aria-pressed": String(kind === k), onclick: () => { kind = k; load(); } }, name)));
  async function load(next) {
    const n = ++asked;
    drawChips();
    if (!next) { shown = 0; state.textContent = I18N.t("Chargement…"); state.hidden = false; }
    let r;
    try { r = await rpc("items.list", { kind, q, offset: shown, extra: spaceItems() }); } catch (e) { if (n === asked) state.textContent = I18N.t(e.message); return; }
    if (n !== asked) return;
    shown += r.items.length;
    state.textContent = shown ? "" : I18N.t(q || kind ? "Rien ne correspond." : "Rien pour le moment. Les artifacts créés par CAMRA et les fichiers que tu joins arriveront ici.");
    state.hidden = !!shown;
    const rows = r.items.map(row);
    if (next) list.append(...rows); else list.replaceChildren(...rows);
    more.classList.toggle("hidden", !r.more);
  }
  const act = (label, name, run) => {
    const b = h("button", { class: "btn sm", "aria-label": I18N.t(label) + " : " + name }, label);
    b.onclick = async () => { b.disabled = true; try { await run(); } catch (e) { libErr(e); } b.disabled = false; };
    return b;
  };
  function row(x) {
    const name = x.k === "img" ? I18N.t("Image") : x.name;
    const from = x.space ? I18N.f(x.of === "assistant" ? "Assistant {X}" : "Projet {X}", x.title) : x.title;
    const sub = [from, x.v > 1 ? "v" + x.v : "", x.size ? `≈ ${fmtNum(Math.max(1, Math.round(x.size / 4)))} tokens` : "", x.at ? new Date(x.at).toLocaleDateString(I18N.locale, { dateStyle: "medium" }) : ""].filter(Boolean).join(" · ");
    const pic = h("span", { class: "it-pic", "aria-hidden": "true" }, x.k === "img" ? "🖼️" : x.k === "art" ? ITEM_ICON[x.type] || "🧩" : "📄");
    if (x.k === "img") { pic._load = async () => { const r = await itemGet(x); pic.replaceChildren(h("img", { src: r.url, alt: "" })); }; seen.observe(pic); }
    const go = async () => {
      close();
      await openAt(x.conversation, x.i);
      if (x.k !== "art" || S.cur?.id !== x.conversation) return;
      const art = CAMRA_ARTIFACTS.parse(msgText(S.cur.messages[x.i]?.content)).filter(p => p.art?.id === x.id).pop()?.art;
      if (art) CAMRA_ARTIFACTS.open(art);
    };
    const use = async () => {
      if (!$("#input")) throw new Error("Ouvre d'abord une conversation.");
      const r = await itemGet(x), room = 200000 - S.attachments.reduce((n, a) => n + (a.text || "").length, 0);
      S.attachments.push(x.k === "img" ? { name: "image.png", image: r.url } : { name: x.name, text: r.text.slice(0, Math.max(0, room)), truncated: r.text.length > room });
      renderAttachments();
      close();
      $("#input").focus();
      toast("Élément ajouté au message.", "ok");
    };
    return h("div", { class: "it-row" }, pic,
      h("div", { class: "it-main raw" }, h("strong", {}, name), h("span", { class: "muted" }, sub)),
      h("div", { class: "it-acts" },
        x.k === "art" ? act("Ouvrir", name, go) : act("Utiliser", name, use),
        x.k !== "art" && x.conversation ? act("Voir la conversation", name, go) : null));
  }
  const close = modal(h("div", { class: "dialog it-dialog", role: "dialog", "aria-label": "Bibliothèque" },
    h("h3", {}, "Bibliothèque"), h("p", {}, "Tout ce que tu as créé ou joint, dans toutes tes conversations, tes projets et tes assistants."),
    search, chips, state, list, more, h("div", { class: "btns" }, h("button", { class: "btn", onclick: () => close() }, "Fermer"))), () => seen.disconnect());
  load();
  setTimeout(() => search.focus(), 10);
}
$("#side-items").onclick = openItems;
COMMANDS.push({ n: "/bibliotheque", d: "Voir tous ses fichiers et artifacts" });
const _runCommandItems = runCommand;
runCommand = async function (cmd, arg) { return cmd === "/bibliotheque" ? openItems() : _runCommandItems(cmd, arg); };
