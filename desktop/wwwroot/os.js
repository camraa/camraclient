/* macOS and Linux: what the interface says or does differently from Windows. Loaded after the other scripts. */
(() => {
  const MAC = window.CAMRA_OS === "mac";
  const OS = MAC ? "macOS" : "Linux", SHELL = MAC ? "zsh" : "bash";

  /* ---- texts. [fr, en, es, de, pt, it, zh, ru] when the Windows sentence would be wrong here… */
  const LANGS = ["fr", "en", "es", "de", "pt", "it", "zh", "ru"];
  const OWN = {
    "Automatique : Whisper sur ton PC (gratuit, hors ligne, rien n'est envoyé), puis la reconnaissance vocale de Windows en secours.":
      ["Whisper sur ton ordinateur : gratuit, hors ligne, rien n'est envoyé.", "Whisper on your computer: free, offline, nothing is sent.", "Whisper en tu ordenador: gratis, sin conexión, no se envía nada.", "Whisper auf deinem Computer: kostenlos, offline, nichts wird gesendet.", "Whisper no seu computador: grátis, offline, nada é enviado.", "Whisper sul tuo computer: gratis, offline, non viene inviato nulla.", "Whisper 在你的电脑上运行：免费、离线，不发送任何内容。", "Whisper на твоём компьютере: бесплатно, без интернета, ничего не отправляется."],
    "Les tâches ne tournent que si CAMRA est ouvert. Conseil : active « Fermer dans la zone de notification » (Préférences) et « Lancer au démarrage de Windows » (À propos).":
      ["Les tâches ne tournent que si CAMRA est ouvert. Conseil : active « Lancer à l'ouverture de session » (À propos) et réduis la fenêtre au lieu de la fermer.", "Tasks only run while CAMRA is open. Tip: turn on “Start at login” (About) and minimize the window instead of closing it.", "Las tareas solo se ejecutan si CAMRA está abierto. Consejo: activa «Abrir al iniciar sesión» (Acerca de) y minimiza la ventana en lugar de cerrarla.", "Aufgaben laufen nur, wenn CAMRA geöffnet ist. Tipp: Aktiviere „Bei der Anmeldung starten“ (Über) und minimiere das Fenster, statt es zu schließen.", "As tarefas só são executadas com o CAMRA aberto. Dica: ative “Abrir ao iniciar sessão” (Sobre) e minimize a janela em vez de fechá-la.", "Le attività vengono eseguite solo se CAMRA è aperto. Consiglio: attiva «Apri all'accesso» (Informazioni) e riduci la finestra invece di chiuderla.", "只有 CAMRA 打开时任务才会运行。建议：开启“登录时启动”（关于），并最小化窗口而不是关闭。", "Задачи выполняются, только пока CAMRA открыта. Совет: включи «Запускать при входе» («О программе») и сворачивай окно, а не закрывай."],
    "La tâche s'exécute pendant que CAMRA est ouvert (même réduit dans la zone de notification). Chaque exécution crée une conversation.":
      ["La tâche s'exécute pendant que CAMRA est ouvert (même réduit). Chaque exécution crée une conversation.", "The task runs while CAMRA is open (even minimized). Each run creates a conversation.", "La tarea se ejecuta mientras CAMRA está abierto (aunque esté minimizado). Cada ejecución crea una conversación.", "Die Aufgabe läuft, solange CAMRA geöffnet ist (auch minimiert). Jeder Lauf erstellt eine Unterhaltung.", "A tarefa é executada enquanto o CAMRA está aberto (mesmo minimizado). Cada execução cria uma conversa.", "L'attività viene eseguita mentre CAMRA è aperto (anche ridotto a icona). Ogni esecuzione crea una conversazione.", "任务在 CAMRA 打开时运行（最小化也可以）。每次运行都会创建一个对话。", "Задача выполняется, пока CAMRA открыта (даже свёрнута). Каждый запуск создаёт диалог."],
    "Installe automatiquement les nouvelles versions à chaque lancement":
      ["Signale les nouvelles versions en bas de la fenêtre, à installer en un clic", "Shows new versions at the bottom of the window, one click to install", "Muestra las nuevas versiones en la parte inferior de la ventana, se instalan con un clic", "Zeigt neue Versionen unten im Fenster an, Installation mit einem Klick", "Mostra as novas versões na parte inferior da janela, instaladas com um clique", "Mostra le nuove versioni in fondo alla finestra, da installare con un clic", "在窗口底部提示新版本，一键安装", "Сообщает о новых версиях внизу окна, установка одним щелчком"],
    "Ton compte CAMRA et les outils de code qui peuvent l'utiliser. La clé est chiffrée sur ce PC (Windows DPAPI).":
      ["Ton compte CAMRA et les outils de code qui peuvent l'utiliser. La clé est gardée sur cet ordinateur, dans un dossier lisible par toi seul.", "Your CAMRA account and the coding tools that can use it. The key is kept on this computer, in a folder only you can read.", "Tu cuenta CAMRA y las herramientas de código que pueden usarla. La clave se guarda en este ordenador, en una carpeta que solo tú puedes leer.", "Dein CAMRA-Konto und die Coding-Tools, die es nutzen können. Der Schlüssel bleibt auf diesem Computer, in einem Ordner, den nur du lesen kannst.", "Sua conta CAMRA e as ferramentas de código que podem usá-la. A chave fica neste computador, em uma pasta que só você pode ler.", "Il tuo account CAMRA e gli strumenti di codice che possono usarlo. La chiave resta su questo computer, in una cartella leggibile solo da te.", "你的 CAMRA 账户和可以使用它的编程工具。密钥保存在这台电脑上只有你能读取的文件夹中。", "Твой аккаунт CAMRA и инструменты для кода, которые могут его использовать. Ключ хранится на этом компьютере в папке, доступной только тебе."],
    "Gardé chiffré sur ce PC, jamais dans mcp.json.":
      ["Gardé sur cet ordinateur, dans un dossier lisible par toi seul, jamais dans mcp.json.", "Kept on this computer, in a folder only you can read, never in mcp.json.", "Se guarda en este ordenador, en una carpeta que solo tú puedes leer, nunca en mcp.json.", "Bleibt auf diesem Computer, in einem Ordner, den nur du lesen kannst, nie in mcp.json.", "Fica neste computador, em uma pasta que só você pode ler, nunca em mcp.json.", "Resta su questo computer, in una cartella leggibile solo da te, mai in mcp.json.", "保存在这台电脑上只有你能读取的文件夹中，绝不写入 mcp.json。", "Хранится на этом компьютере в папке, доступной только тебе, никогда не в mcp.json."],
  };
  I18N.add({
    "Lancer à l'ouverture de session": ["Start at login", "Abrir al iniciar sesión", "Bei der Anmeldung starten", "Abrir ao iniciar sessão", "Apri all'accesso", "登录时启动", "Запускать при входе"],
    "CAMRA démarre avec sa fenêtre réduite (utile pour les tâches programmées)": ["CAMRA starts with its window minimized (useful for scheduled tasks)", "CAMRA se abre con la ventana minimizada (útil para las tareas programadas)", "CAMRA startet mit minimiertem Fenster (nützlich für geplante Aufgaben)", "O CAMRA abre com a janela minimizada (útil para tarefas agendadas)", "CAMRA si avvia con la finestra ridotta a icona (utile per le attività pianificate)", "CAMRA 启动时窗口最小化（适合计划任务）", "CAMRA запускается со свёрнутым окном (удобно для задач по расписанию)"],
    "Menu des applications": ["Applications menu", "Menú de aplicaciones", "Anwendungsmenü", "Menu de aplicativos", "Menu delle applicazioni", "应用程序菜单", "Меню приложений"],
    "Ajoute CAMRA au menu des applications de ton bureau": ["Adds CAMRA to your desktop's applications menu", "Añade CAMRA al menú de aplicaciones de tu escritorio", "Fügt CAMRA zum Anwendungsmenü deines Desktops hinzu", "Adiciona o CAMRA ao menu de aplicativos da sua área de trabalho", "Aggiunge CAMRA al menu delle applicazioni del tuo desktop", "将 CAMRA 添加到桌面的应用程序菜单", "Добавляет CAMRA в меню приложений рабочего стола"],
  });
  /* …and a few words to change everywhere else, in the 8 languages at once. */
  I18N.system((key, text, lang) => {
    if (OWN[key]) return OWN[key][Math.max(0, LANGS.indexOf(lang))];
    text = text.replace(/Windows Terminal/g, "Terminal").replace(/Windows/g, OS).replace(/PowerShell/g, SHELL);
    return MAC ? text.replace(/\b(Ctrl|Strg)\+/g, "⌘") : text;
  }, MAC ? /^Ctrl\+\S+$/ : null);

  /* ---- settings that need the Windows notification area, its global shortcuts or its speech recognition */
  const HIDE = new Set(["Fermer dans la zone de notification", "Raccourci global", "Bulle flottante", "Dicter dans tous les logiciels", "Reconnaissance Windows (secours)", "Contrôle du navigateur", "Navigateur de l'agent"]);
  const _row = row, _sel = sel;
  row = (title, ...rest) => HIDE.has(title) ? document.createComment("") : _row(title, ...rest);
  sel = (value, opts, fn) => _sel(value, opts.filter(o => o[0] !== "windows"), fn);
  /* ---- the PDF export needs WebView2: Word, HTML and Markdown stay */
  const _buildMenu = buildMenu;
  buildMenu = (items, ...rest) => _buildMenu(items.filter(i => i?.label !== "Exporter en PDF…"), ...rest);
  aboutExtras = async function () {
    const st = await rpc("install.status").catch(() => null);
    const page = $("#set-body .set-page");
    if (!st || !page || setPage !== "about") return;
    const card = h("div", { class: "card" });
    if (st.menu === false) card.append(row("Menu des applications", "Ajoute CAMRA au menu des applications de ton bureau",
      h("button", { class: "btn primary", onclick: async e => { const b = e.target; try { await rpc("install.run"); toast("CAMRA est installé ✓", "ok"); b.disabled = true; } catch (x) { toast(x.message, "err"); } } }, "Installer")));
    card.append(row("Lancer à l'ouverture de session", "CAMRA démarre avec sa fenêtre réduite (utile pour les tâches programmées)",
      sw(st.autostart, async v => { try { S.settings.autoStart = await rpc("install.autostart", { on: v }); } catch (e) { toast(e.message, "err"); } })));
    page.append(h("h4", {}, "Installation"), card);
  };

  /* ---- WebKit draws the system's own light menus over the dark theme */
  document.head.append(h("style", {}, `select { -webkit-appearance: none; appearance: none; padding-right: 28px !important;
    background: var(--bg) url("data:image/svg+xml,%3Csvg xmlns='http://www.w3.org/2000/svg' width='10' height='6'%3E%3Cpath d='M1 1l4 4 4-4' fill='none' stroke='%23999' stroke-width='1.5'/%3E%3C/svg%3E") no-repeat right 10px center !important; }`));

  /* ---- terminal: "cd" for bash and zsh, their prompt */
  const _termRun = termRun, _termPrint = termPrint;
  termPrint = (text, cls) => _termPrint(cls === "cmd" ? text.replace(/^PS (.*?)> /, "$1 $ ") : text, cls);
  termRun = async function (cmd) {
    const cd = cmd.trim().match(/^cd(?:\s+([^;&|]+))?$/);
    if (!cd) return _termRun(cmd);
    Term.history.push(cmd); Term.hi = Term.history.length;
    termPrint(`PS ${termCwd()}> ${cmd}\n`, "cmd");
    try {
      const r = String(await rpc("terminal.run", { cwd: termCwd(), command: `cd ${cd[1] || "~"} && pwd` }));
      const dir = /\[code de sortie 0\]\s*$/.test(r) && r.split("\n").filter(l => l.startsWith("/")).pop();
      if (dir) { Term.cwd = dir; $("#term-cwd").textContent = dir; } else termPrint(r + "\n");
    } catch (e) { termPrint(e.message + "\n"); }
  };
  document.addEventListener("DOMContentLoaded", () => { const p = $(".term-in span"); if (p) p.textContent = "$"; });

  /* ---- Mac keyboards: ⌘ does what Ctrl does on Windows. The menu bar only has Copy and Paste. */
  if (!MAC) return;
  const _comboOf = comboOf;
  comboOf = e => _comboOf(e.metaKey ? { key: e.key, code: e.code, ctrlKey: true, altKey: e.altKey, shiftKey: e.shiftKey } : e);
  document.addEventListener("keydown", e => {
    if (!e.metaKey || e.ctrlKey || e.altKey || e.defaultPrevented) return;
    const k = e.key.toLowerCase(), cmd = k === "a" ? "selectAll" : k === "x" ? "cut" : k === "z" ? (e.shiftKey ? "redo" : "undo") : "";
    if (cmd) { e.preventDefault(); document.execCommand(cmd); }
  });
})();
