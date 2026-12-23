/* CAMRA Client — what the agent's browser (Browser.cs) runs inside a page to read it and to find its buttons and fields.
   It runs in an isolated world of the page: the scripts of the site can neither see it nor change its functions.
   Not loaded by the interface. The value of this file is one expression: the object { snapshot, info, point, focus, choose }. */
(() => {
  const INTERACTIVE = "a[href],button,input,textarea,select,summary,[contenteditable=''],[contenteditable='true'],[onclick]," +
    ["button", "link", "checkbox", "radio", "tab", "menuitem", "option", "switch", "combobox", "textbox", "searchbox"].map(r => `[role='${r}']`).join(",");
  const SKIP = new Set(["SCRIPT", "STYLE", "NOSCRIPT", "TEMPLATE", "SVG", "HEAD", "CANVAS", "OBJECT", "EMBED"]);
  const BLOCK = new Set(["P", "DIV", "LI", "TR", "H1", "H2", "H3", "H4", "H5", "H6", "SECTION", "ARTICLE", "HEADER", "FOOTER", "MAIN", "NAV", "ASIDE", "UL", "OL", "TABLE", "FORM", "FIELDSET", "PRE", "BLOCKQUOTE", "DL", "DT", "DD", "BR", "HR", "DETAILS", "FIGURE"]);
  const MAX = 200000;
  const byId = new Map(), ids = new WeakMap();
  let next = 1;
  const idOf = el => { let i = ids.get(el); if (!i) { i = next++; ids.set(el, i); byId.set(i, new WeakRef(el)); } return i; };
  const get = ref => { const el = byId.get(ref)?.deref(); return el && el.isConnected ? el : null; };
  const clean = (s, n = 160) => { s = String(s || "").replace(/\s+/g, " ").trim(); return s.length > n ? s.slice(0, n) + "…" : s; };
  const attr = (el, a) => el.getAttribute(a) || "";

  /* What a person cannot see is not given to the agent either: hidden text is the usual place for trap instructions. */
  const seen = el => {
    if (!el.checkVisibility({ opacityProperty: true, visibilityProperty: true })) return false;
    const r = el.getBoundingClientRect();
    return !(r.right + scrollX <= 0 || r.bottom + scrollY <= 0);
  };
  const readable = el => parseFloat(getComputedStyle(el).fontSize) >= 5;

  const typeOf = el => el.tagName === "INPUT" ? (el.type || "text").toLowerCase() : el.tagName.toLowerCase();
  const NOT_TEXT = new Set(["button", "submit", "reset", "image", "checkbox", "radio", "file", "hidden", "range", "color"]);
  const editable = el => (el.tagName === "INPUT" && !NOT_TEXT.has(typeOf(el))) || el.tagName === "TEXTAREA" || el.isContentEditable;
  /* Passwords, bank cards and one-time codes: never read, never typed by the agent. */
  const secret = el => {
    if (el.tagName !== "INPUT" && el.tagName !== "TEXTAREA" && el.tagName !== "SELECT") return false;
    if (typeOf(el) === "password") return true;
    const auto = attr(el, "autocomplete").toLowerCase();
    if (/(^|\s)(cc-|one-time-code|current-password|new-password)/.test(auto)) return true;
    const names = [el.name, el.id, attr(el, "placeholder"), attr(el, "aria-label"), ...[...(el.labels || [])].map(l => l.textContent)].join(" ");
    return /card.?(number|num|no\b)|cc.?(num|exp|csc|cvc)|\bcvv\b|\bcvc\b|security.?code|num[ée]ro de (la )?carte|cryptogramme|\biban\b|\botp\b|\b2fa\b|passwor[dt]|mot de passe|contrase[ñn]a|passwort|\bsenha\b|密码|пароль/i.test(names);
  };

  /* innerText keeps transparent and tiny text, and the options of a list: not this one. */
  const visibleText = el => {
    const tw = document.createTreeWalker(el, NodeFilter.SHOW_TEXT);
    let s = "";
    for (let n = tw.nextNode(); n && s.length < 2000; n = tw.nextNode()) {
      const p = n.parentElement;
      if (!p.closest("select,textarea,script,style") && seen(p) && readable(p)) s += n.nodeValue + " ";
    }
    return clean(s);
  };
  const label = el => {
    if (el.tagName === "INPUT" && ["submit", "button", "reset"].includes(typeOf(el))) return clean(el.value || typeOf(el));
    if (editable(el) || ["INPUT", "SELECT"].includes(el.tagName))
      return clean([...(el.labels || [])].map(visibleText).join(" ") || attr(el, "aria-label") || attr(el, "placeholder") || attr(el, "title") || el.name || attr(el, "alt"));
    return visibleText(el) || clean(attr(el, "aria-label") || attr(el, "title") || el.querySelector("img[alt]")?.alt || "");
  };
  const kind = el => {
    const role = attr(el, "role"), t = typeOf(el);
    if (el.tagName === "A" || role === "link") return "lien";
    if (t === "checkbox" || role === "checkbox" || role === "switch") return "case";
    if (t === "radio" || role === "radio") return "choix";
    if (t === "select") return "liste";
    if (t === "file") return "fichier";
    if (editable(el)) return "champ";
    return "bouton";
  };
  const line = el => {
    const k = kind(el);
    let s = `[${idOf(el)}] ${k} « ${label(el)} »`;
    if (k === "lien") { const h = attr(el, "href"); if (h && !/^javascript:/i.test(h)) s += ` → ${clean(h, 200)}`; }
    if (k === "champ") s += secret(el) ? ` (secret${el.value ? ", rempli" : ""})` : ` (${typeOf(el)})` + (clean(el.value ?? el.innerText) ? ` = « ${clean(el.value ?? el.innerText)} »` : "");
    if (k === "liste") s += secret(el) ? " (secret)" : ` = « ${clean(el.selectedOptions[0]?.text)} » parmi : ${[...el.options].slice(0, 40).map(o => clean(o.text, 60)).join(" | ")}`;
    if (k === "case" || k === "choix") s += el.checked || attr(el, "aria-checked") === "true" ? " (coché)" : " (non coché)";
    if (el.disabled || attr(el, "aria-disabled") === "true") s += " (désactivé)";
    return s;
  };
  const clickable = el => el.matches(INTERACTIVE) || (getComputedStyle(el).cursor === "pointer" && (!el.parentElement || getComputedStyle(el.parentElement).cursor !== "pointer"));

  function snapshot() {
    let out = "";
    const nl = () => { if (out && !out.endsWith("\n")) out += "\n"; };
    const walk = node => {
      if (out.length > MAX) return;
      if (node.nodeType === 3) {
        // a page may write "[12] bouton" in its text to pass for a real button
        const s = node.nodeValue.replace(/\s+/g, " ").replace(/\[(\d+)\]/g, "($1)");
        if (s.trim()) out += out.endsWith("\n") || out.endsWith(" ") ? s.trimStart() : s;
        return;
      }
      if (node.nodeType !== 1 || SKIP.has(node.tagName.toUpperCase())) return;
      const el = node, contents = getComputedStyle(el).display === "contents";
      if (!contents && !seen(el)) return;
      if (el.tagName === "IFRAME" || el.tagName === "FRAME") {
        let host = ""; try { host = new URL(el.src).host; } catch { }
        nl(); out += `(cadre intégré${host ? " de " + host : ""}, contenu non lu)\n`; return;
      }
      if (!contents && clickable(el) && el !== document.body) {
        const inner = el.querySelector(INTERACTIVE);
        nl(); out += line(el) + "\n";
        if (!inner || el.matches("a[href],button,select,textarea,input")) return; // a big clickable box keeps its own buttons below
      }
      if (!readable(el)) return;
      if (el.tagName === "IMG") { if (el.alt) out += ` (image : ${clean(el.alt)}) `; return; }
      const block = BLOCK.has(el.tagName);
      if (block) nl();
      if (/^H[1-6]$/.test(el.tagName)) out += "#".repeat(+el.tagName[1]) + " ";
      if (el.tagName === "LI") out += "- ";
      if (el.tagName === "SLOT" && el.assignedNodes().length) el.assignedNodes().forEach(walk);
      else (el.shadowRoot || el).childNodes.forEach(walk);
      if (el.tagName === "TD" || el.tagName === "TH") out += " | ";
      if (block) nl();
    };
    if (document.body) walk(document.body);
    return { url: location.href, title: clean(document.title, 200), text: out.trim(), cut: out.length > MAX };
  }

  /* What an element really is, for the authorization shown to the user. */
  function info(ref) {
    const el = get(ref);
    if (!el || !seen(el)) return { url: location.href, error: "gone" };
    const form = el.form || el.closest("form"), a = el.closest("a[href]"), t = typeOf(el);
    const submits = !!el.form && (t === "submit" || t === "image" || (t === "button" && el.tagName === "BUTTON" && el.type === "submit"));
    return {
      url: location.href, kind: kind(el), type: t, label: label(el), secret: secret(el), editable: editable(el),
      disabled: !!el.disabled, href: a ? a.href : "",
      // everything the element says about itself, even where the user cannot see it
      words: clean([visibleText(el), attr(el, "aria-label"), attr(el, "title"), attr(el, "value"), attr(el, "alt"), attr(el, "name"), el.id, a ? attr(a, "href") : ""].join(" "), 600),
      submits, post: !!form && form.method === "post", formSecret: !!form && [...form.elements].some(secret),
      formWords: form ? clean([...form.querySelectorAll("button:not([type=button]):not([type=reset]),input[type=submit]")].map(b => b.value || b.innerText).join(" "), 300) : "",
      action: form ? form.action && String(form.action) : "",
    };
  }

  const wait = ms => new Promise(r => setTimeout(r, ms));
  const at = (x, y) => { let e = document.elementFromPoint(x, y); while (e && e.shadowRoot) { const d = e.shadowRoot.elementFromPoint(x, y); if (!d || d === e) break; e = d; } return e; };
  const holds = (a, b) => { for (let n = b; n; n = n.parentNode || n.host) if (n === a) return true; return false; };

  /* Where to click. Refused when something else lies on top: the click would land on it. */
  async function point(ref) {
    const el = get(ref);
    if (!el) return { error: "gone" };
    el.scrollIntoView({ block: "center", inline: "center", behavior: "instant" });
    await wait(80);
    let r = [...el.getClientRects()].find(x => x.width > 0 && x.height > 0);
    let target = el;
    if ((!r || getComputedStyle(el).opacity === "0") && el.labels?.length) { target = el.labels[0]; r = target.getClientRects()[0]; }
    if (!r) return { error: "gone" };
    const x = Math.min(Math.max(r.left + r.width / 2, 1), innerWidth - 1), y = Math.min(Math.max(r.top + r.height / 2, 1), innerHeight - 1);
    const top = at(x, y);
    if (!top || !(holds(target, top) || holds(top, target) && !top.matches("iframe") || [...(el.labels || [])].some(l => holds(l, top))))
      return { error: "covered", by: top ? clean(top.innerText || top.tagName, 80) : "" };
    return { x, y };
  }

  async function focus(ref, allowSecret) {
    const el = get(ref);
    if (!el) return { error: "gone" };
    if (el.disabled || el.readOnly) return { error: "disabled" };
    el.scrollIntoView({ block: "center", behavior: "instant" });
    el.focus();
    await wait(30);
    const root = el.getRootNode();
    if (root.activeElement !== el) return { error: "focus" };
    if (secret(el) && !allowSecret) return { error: "secret" };
    if (el.isContentEditable) getSelection().selectAllChildren(el); else if (el.select) el.select();
    return { ok: true };
  }

  const fire = el => { el.dispatchEvent(new Event("input", { bubbles: true, composed: true })); el.dispatchEvent(new Event("change", { bubbles: true })); };
  const PICKERS = new Set(["date", "time", "month", "week", "datetime-local", "color", "range"]);
  /* Lists and date pickers: typing does not work there. Returns { typed: false } for an ordinary field. */
  function choose(ref, text) {
    const el = get(ref);
    if (!el) return { error: "gone" };
    if (el.disabled) return { error: "disabled" };
    if (el.tagName === "SELECT") {
      const want = clean(text, 1000).toLowerCase(), opts = [...el.options];
      const o = opts.find(x => clean(x.text, 1000).toLowerCase() === want) || opts.find(x => x.value.toLowerCase() === want) || opts.find(x => want && clean(x.text, 1000).toLowerCase().includes(want));
      if (!o) return { error: "option" };
      el.value = o.value; o.selected = true; fire(el);
      return { typed: true };
    }
    if (PICKERS.has(typeOf(el))) { el.value = text; if (text && !el.value) return { error: "format" }; fire(el); return { typed: true }; }
    return { typed: false };
  }

  const clear = () => document.execCommand("delete");
  const down = async () => { for (let i = 0; i < 3; i++) { scrollTo(0, document.documentElement.scrollHeight); await wait(500); } return true; };
  return { snapshot, info, point, focus, choose, clear, down };
})()
