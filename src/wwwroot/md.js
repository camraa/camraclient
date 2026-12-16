// Minimal, safe Markdown renderer (no external deps). Everything is escaped first.
(function () {
  const escCode = s => s.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;");
  const esc = s => s.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;").replace(/"/g, "&quot;");

  const KW = /\b(function|return|const|let|var|if|else|for|while|class|new|import|from|export|async|await|def|public|private|static|void|using|namespace|true|false|null|None|True|False|try|catch|except|throw|in|of|switch|case|break|continue|interface|type|string|int|bool|fn|let|mut|struct|impl|echo|param|foreach)\b/g;

  function highlight(code) {
    // code is already escaped
    const out = [];
    const re = /(\/\/[^\n]*|#[^\n{]*$|\/\*[\s\S]*?\*\/)|("(?:[^"\\\n]|\\.)*"|'(?:[^'\\\n]|\\.)*'|`(?:[^`\\]|\\.)*`)|(\b\d+(?:\.\d+)?\b)/gm;
    let last = 0, m;
    while ((m = re.exec(code))) {
      out.push(code.slice(last, m.index).replace(KW, '<span class="tok-k">$1</span>'));
      const cls = m[1] ? "tok-c" : m[2] ? "tok-s" : "tok-n";
      out.push(`<span class="${cls}">${m[0]}</span>`);
      last = re.lastIndex;
    }
    out.push(code.slice(last).replace(KW, '<span class="tok-k">$1</span>'));
    return out.join("");
  }

  function inline(s) {
    // s is raw; escape and then apply inline rules, protecting code spans
    const codes = [];
    s = s.replace(/`([^`\n]+)`/g, (_, c) => { codes.push(c); return "\u0000" + (codes.length - 1) + "\u0000"; });
    s = esc(s);
    // only embedded images are shown: a remote image would be fetched without a click and could carry data out of the PC
    // (a page read by the agent can ask the model to write one), so it becomes a link opened in the browser
    s = s.replace(/!\[([^\]]*)\]\((data:image\/[^)\s]+)\)/g, '<img alt="$1" src="$2" style="max-width:100%;border-radius:8px">');
    s = s.replace(/!\[([^\]]*)\]\((https?:\/\/[^)\s]+)\)/g, '<a href="$2" target="_blank" rel="noreferrer">🖼 $1</a>');
    s = s.replace(/\[([^\]]+)\]\((https?:\/\/[^)\s]+)\)/g, '<a href="$2" target="_blank" rel="noreferrer">$1</a>');
    s = s.replace(/(^|[\s(])(https?:\/\/[^\s<)]+)/g, '$1<a href="$2" target="_blank" rel="noreferrer">$2</a>');
    s = s.replace(/\*\*([^*]+)\*\*/g, "<strong>$1</strong>").replace(/__([^_]+)__/g, "<strong>$1</strong>");
    s = s.replace(/(^|[^*])\*([^*\n]+)\*/g, "$1<em>$2</em>").replace(/(^|[\s(])_([^_\n]+)_/g, "$1<em>$2</em>");
    s = s.replace(/~~([^~]+)~~/g, "<del>$1</del>");
    s = s.replace(/\u0000(\d+)\u0000/g, (_, i) => "<code>" + esc(codes[+i]) + "</code>");
    return s;
  }

  function render(src) {
    const lines = (src || "").replace(/\r\n/g, "\n").split("\n");
    const html = [];
    let i = 0;
    let para = [];
    const flush = () => { if (para.length) { html.push("<p>" + inline(para.join("\n")).replace(/\n/g, "<br>") + "</p>"); para = []; } };

    while (i < lines.length) {
      const line = lines[i];
      let m;
      if ((m = line.match(/^\s*(```|~~~)\s*([\w+#.-]*)/))) {
        flush();
        const fence = m[1], lang = m[2] || "";
        const buf = [];
        i++;
        while (i < lines.length && !lines[i].trim().startsWith(fence)) buf.push(lines[i++]);
        i++;
        const code = buf.join("\n");
        html.push(`<div class="codeblock"><div class="cb-head"><span>${esc(lang || "code")}</span><button data-copy>Copier</button></div><pre><code>${highlight(escCode(code))}</code></pre></div>`);
        continue;
      }
      if (/^\s*$/.test(line)) { flush(); i++; continue; }
      if ((m = line.match(/^(#{1,6})\s+(.*)$/))) { flush(); const n = Math.min(m[1].length, 4); html.push(`<h${n}>${inline(m[2])}</h${n}>`); i++; continue; }
      if (/^\s*([-*_])\s*\1\s*\1[\s\1]*$/.test(line)) { flush(); html.push("<hr>"); i++; continue; }
      if (/^\s*>/.test(line)) {
        flush();
        const buf = [];
        while (i < lines.length && /^\s*>/.test(lines[i])) buf.push(lines[i++].replace(/^\s*>\s?/, ""));
        html.push("<blockquote>" + render(buf.join("\n")) + "</blockquote>");
        continue;
      }
      if (/^\s*\|.*\|\s*$/.test(line) && i + 1 < lines.length && /^\s*\|?\s*:?-{2,}/.test(lines[i + 1])) {
        flush();
        const cells = l => l.trim().replace(/^\||\|$/g, "").split("|").map(c => c.trim());
        const head = cells(line);
        i += 2;
        let t = "<table><thead><tr>" + head.map(h => `<th>${inline(h)}</th>`).join("") + "</tr></thead><tbody>";
        while (i < lines.length && /^\s*\|.*\|\s*$/.test(lines[i])) t += "<tr>" + cells(lines[i++]).map(c => `<td>${inline(c)}</td>`).join("") + "</tr>";
        html.push(t + "</tbody></table>");
        continue;
      }
      if ((m = line.match(/^(\s*)([-*+]|\d+[.)])\s+/))) {
        flush();
        const ordered = /\d/.test(m[2]);
        const items = [];
        while (i < lines.length) {
          const l = lines[i];
          const mm = l.match(/^(\s*)([-*+]|\d+[.)])\s+(.*)$/);
          if (mm && mm[1].length <= m[1].length + 1) { items.push([mm[3]]); i++; continue; }
          if (items.length && /^\s{2,}\S/.test(l)) { items[items.length - 1].push(l.trim()); i++; continue; }
          break;
        }
        const tag = ordered ? "ol" : "ul";
        html.push(`<${tag}>` + items.map(it => {
          let first = it[0];
          let box = "";
          const cb = first.match(/^\[([ xX])\]\s+(.*)/);
          if (cb) { box = cb[1].trim() ? "☑ " : "☐ "; first = cb[2]; }
          const rest = it.slice(1);
          const nested = rest.length && /^([-*+]|\d+[.)])\s/.test(rest[0]) ? render(rest.join("\n")) : (rest.length ? "<br>" + inline(rest.join("\n")) : "");
          return `<li>${box}${inline(first)}${nested}</li>`;
        }).join("") + `</${tag}>`);
        continue;
      }
      para.push(line);
      i++;
    }
    flush();
    return html.join("");
  }

  window.MD = { render, esc };
})();
