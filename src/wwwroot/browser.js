"use strict";
/* CAMRA Client — contrôle du navigateur (Browser.cs, BrowserWindow.cs) : demandes d'autorisation et réglage.
   Une demande dit toujours ce qui va se passer et sur quel site, avec le vrai texte du bouton, pas ce que le modèle en dit. */

const BROWSER_ASK = {
  open: "L'agent veut ouvrir ce site dans son navigateur :",
  read: "L'agent veut lire la page ouverte dans son navigateur :",
  click: "L'agent veut cliquer ici :",
  type: "L'agent veut écrire dans ce champ :",
  submit: "L'agent veut écrire dans ce champ et valider :",
};

const _approvalCardBrowser = approvalCard;
approvalCard = function (d) {
  const b = d.browser;
  if (!b) {
    const card = _approvalCardBrowser(d);
    if (d.afterWeb) card.querySelector(".h").after(h("p", { class: "ask-note" }, "Demandé malgré l'acceptation automatique : l'agent a lu un site web ou la fenêtre d'un logiciel dans cette conversation, et leur contenu peut cacher des instructions pièges."));
    return card;
  }
  const decide = decision => { rpc("tool.approve", { id: d.sessionId, callId: d.callId, decision }); card.remove(); };
  const site = b.kind === "site";
  const card = h("div", { class: "approval" },
    h("div", { class: "h" }, h("span", {}, BROWSER_ASK[b.action] || BROWSER_ASK.open), " ", h("b", {}, b.host)),
    b.kind === "sensitive" ? h("p", { class: "ask-note warn" }, "Cette action peut payer, envoyer ou supprimer quelque chose. Vérifie-la dans la fenêtre du navigateur.") : null,
    h("pre", {}, b.detail),
    h("div", { class: "btns" },
      h("button", { class: "btn primary", onclick: () => decide("allow") }, site ? "Autoriser la lecture" : "Autoriser"),
      d.once || b.kind === "sensitive" ? null : h("button", { class: "btn", title: I18N.t("Pour cette conversation. Payer, envoyer ou supprimer sera toujours demandé."), onclick: () => decide("always") }, site ? "Autoriser aussi les clics et la saisie" : "Toujours autoriser sur ce site"),
      h("button", { class: "btn danger", onclick: () => decide("deny") }, "Refuser")));
  return card;
};

const _prefExtrasBrowser = prefExtras;
prefExtras = function () {
  _prefExtrasBrowser();
  const cards = $$("#set-body .set-page .card"), last = cards[cards.length - 1];
  if (!last) return;
  const act = (label, method, done, cls = "btn") => h("button", { class: cls, onclick: async e => {
    e.target.disabled = true;
    try { await rpc(method); if (done) toast(done, "ok"); } catch (x) { toast(x.message, "err"); } finally { e.target.disabled = false; }
  } }, label);
  last.append(
    row("Contrôle du navigateur", "En mode Agent, CAMRA peut ouvrir des sites, cliquer et remplir des champs dans une fenêtre à part, sans accès à ton navigateur habituel. Chaque nouveau site demande ton accord. Les pages lues consomment des tokens.",
      sw(S.settings.browserControl, async v => { await saveSettings({ browserControl: v }); renderSettings(); })));
  if (S.settings.browserControl) last.append(
    row("Navigateur de l'agent", "Ouvre-le pour te connecter toi-même à un site que l'agent doit utiliser. Tout effacer déconnecte tous ses sites.",
      h("div", { style: "display:flex;gap:8px" }, act("Ouvrir", "browser.show"), act("Tout effacer", "browser.clear", "Navigateur de l'agent effacé", "btn danger"))));
};

I18N.add({
  "L'agent veut ouvrir ce site dans son navigateur :": ["The agent wants to open this site in its browser:", "El agente quiere abrir este sitio en su navegador:", "Der Agent möchte diese Website in seinem Browser öffnen:", "O agente quer abrir este site no navegador dele:", "L'agente vuole aprire questo sito nel suo browser:", "Agent 想在其浏览器中打开此网站：", "Агент хочет открыть этот сайт в своём браузере:"],
  "L'agent veut lire la page ouverte dans son navigateur :": ["The agent wants to read the page open in its browser:", "El agente quiere leer la página abierta en su navegador:", "Der Agent möchte die in seinem Browser geöffnete Seite lesen:", "O agente quer ler a página aberta no navegador dele:", "L'agente vuole leggere la pagina aperta nel suo browser:", "Agent 想读取其浏览器中打开的页面：", "Агент хочет прочитать страницу, открытую в его браузере:"],
  "L'agent veut cliquer ici :": ["The agent wants to click here:", "El agente quiere hacer clic aquí:", "Der Agent möchte hier klicken:", "O agente quer clicar aqui:", "L'agente vuole fare clic qui:", "Agent 想点击此处：", "Агент хочет нажать здесь:"],
  "L'agent veut écrire dans ce champ :": ["The agent wants to type in this field:", "El agente quiere escribir en este campo:", "Der Agent möchte in dieses Feld schreiben:", "O agente quer escrever neste campo:", "L'agente vuole scrivere in questo campo:", "Agent 想在此字段中输入：", "Агент хочет заполнить это поле:"],
  "L'agent veut écrire dans ce champ et valider :": ["The agent wants to type in this field and submit:", "El agente quiere escribir en este campo y enviarlo:", "Der Agent möchte in dieses Feld schreiben und absenden:", "O agente quer escrever neste campo e enviar:", "L'agente vuole scrivere in questo campo e inviare:", "Agent 想在此字段中输入并提交：", "Агент хочет заполнить это поле и отправить:"],
  "Demandé malgré l'acceptation automatique : l'agent a lu un site web ou la fenêtre d'un logiciel dans cette conversation, et leur contenu peut cacher des instructions pièges.": ["Asked even though automatic acceptance is on: the agent read a website or a program's window in this conversation, and their content can hide trap instructions.", "Se pregunta pese a la aceptación automática: el agente leyó un sitio web o la ventana de un programa en esta conversación, y su contenido puede ocultar instrucciones trampa.", "Wird trotz automatischer Zustimmung gefragt: Der Agent hat in dieser Unterhaltung eine Website oder das Fenster eines Programms gelesen, und deren Inhalt kann Fallen in Form von Anweisungen enthalten.", "Perguntado apesar da aceitação automática: o agente leu um site ou a janela de um programa nesta conversa, e o conteúdo pode esconder instruções maliciosas.", "Richiesto nonostante l'accettazione automatica: l'agente ha letto un sito web o la finestra di un programma in questa conversazione, e il contenuto può nascondere istruzioni trappola.", "虽已开启自动接受，仍需确认：Agent 在此对话中读取了网站或某个软件的窗口，其内容可能隐藏恶意指令。", "Запрошено несмотря на автоматическое принятие: в этом диалоге агент читал сайт или окно программы, а их содержимое может скрывать инструкции-ловушки."],
  "Cette action peut payer, envoyer ou supprimer quelque chose. Vérifie-la dans la fenêtre du navigateur.": ["This action may pay, send or delete something. Check it in the browser window.", "Esta acción puede pagar, enviar o eliminar algo. Compruébala en la ventana del navegador.", "Diese Aktion kann etwas bezahlen, senden oder löschen. Prüfe sie im Browserfenster.", "Esta ação pode pagar, enviar ou excluir algo. Confira na janela do navegador.", "Questa azione può pagare, inviare o eliminare qualcosa. Controllala nella finestra del browser.", "此操作可能会付款、发送或删除内容。请在浏览器窗口中核实。", "Это действие может что-то оплатить, отправить или удалить. Проверь его в окне браузера."],
  "Autoriser la lecture": ["Allow reading", "Permitir la lectura", "Lesen erlauben", "Permitir a leitura", "Consenti la lettura", "允许读取", "Разрешить чтение"],
  "Autoriser aussi les clics et la saisie": ["Also allow clicks and typing", "Permitir también clics y escritura", "Auch Klicks und Eingaben erlauben", "Permitir também cliques e digitação", "Consenti anche clic e scrittura", "同时允许点击和输入", "Разрешить также клики и ввод"],
  "Toujours autoriser sur ce site": ["Always allow on this site", "Permitir siempre en este sitio", "Auf dieser Website immer erlauben", "Sempre permitir neste site", "Consenti sempre su questo sito", "在此网站上始终允许", "Всегда разрешать на этом сайте"],
  "Pour cette conversation. Payer, envoyer ou supprimer sera toujours demandé.": ["For this conversation. Paying, sending or deleting will always be asked.", "Para esta conversación. Pagar, enviar o eliminar siempre se preguntará.", "Für diese Unterhaltung. Bezahlen, Senden oder Löschen wird immer gefragt.", "Para esta conversa. Pagar, enviar ou excluir será sempre perguntado.", "Per questa conversazione. Pagare, inviare o eliminare verrà sempre chiesto.", "仅限此对话。付款、发送或删除始终需要确认。", "Для этого диалога. Оплата, отправка и удаление всегда требуют подтверждения."],
  "Contrôle du navigateur": ["Browser control", "Control del navegador", "Browsersteuerung", "Controle do navegador", "Controllo del browser", "浏览器控制", "Управление браузером"],
  "En mode Agent, CAMRA peut ouvrir des sites, cliquer et remplir des champs dans une fenêtre à part, sans accès à ton navigateur habituel. Chaque nouveau site demande ton accord. Les pages lues consomment des tokens.": ["In Agent mode, CAMRA can open sites, click and fill in fields in a separate window, without access to your usual browser. Each new site needs your approval. Pages it reads use tokens.", "En modo Agente, CAMRA puede abrir sitios, hacer clic y rellenar campos en una ventana aparte, sin acceso a tu navegador habitual. Cada sitio nuevo requiere tu permiso. Las páginas leídas consumen tokens.", "Im Agent-Modus kann CAMRA in einem eigenen Fenster Websites öffnen, klicken und Felder ausfüllen, ohne Zugriff auf deinen normalen Browser. Jede neue Website braucht deine Zustimmung. Gelesene Seiten verbrauchen Tokens.", "No modo Agente, a CAMRA pode abrir sites, clicar e preencher campos em uma janela separada, sem acesso ao seu navegador habitual. Cada novo site pede sua autorização. As páginas lidas consomem tokens.", "In modalità Agente, CAMRA può aprire siti, fare clic e compilare campi in una finestra separata, senza accesso al tuo browser abituale. Ogni nuovo sito richiede il tuo consenso. Le pagine lette consumano token.", "在 Agent 模式下，CAMRA 可在独立窗口中打开网站、点击和填写字段，无法访问你平时使用的浏览器。每个新网站都需要你的同意。读取页面会消耗 token。", "В режиме Агента CAMRA может открывать сайты, нажимать и заполнять поля в отдельном окне, без доступа к твоему обычному браузеру. Каждый новый сайт требует твоего согласия. Прочитанные страницы расходуют токены."],
  "Navigateur de l'agent": ["Agent's browser", "Navegador del agente", "Browser des Agenten", "Navegador do agente", "Browser dell'agente", "Agent 的浏览器", "Браузер агента"],
  "Ouvre-le pour te connecter toi-même à un site que l'agent doit utiliser. Tout effacer déconnecte tous ses sites.": ["Open it to sign in yourself to a site the agent should use. Clearing everything signs out of all its sites.", "Ábrelo para iniciar sesión tú mismo en un sitio que el agente deba usar. Borrar todo cierra la sesión en todos sus sitios.", "Öffne ihn, um dich selbst bei einer Website anzumelden, die der Agent nutzen soll. Alles löschen meldet ihn überall ab.", "Abra-o para entrar você mesmo em um site que o agente deve usar. Apagar tudo sai de todos os sites dele.", "Aprilo per accedere tu stesso a un sito che l'agente deve usare. Cancella tutto disconnette tutti i suoi siti.", "打开它，自行登录 Agent 需要使用的网站。全部清除会退出其所有网站。", "Открой его, чтобы самому войти на сайт, который нужен агенту. Полная очистка выполнит выход со всех его сайтов."],
  "Ouvrir": ["Open", "Abrir", "Öffnen", "Abrir", "Apri", "打开", "Открыть"],
  "Tout effacer": ["Clear everything", "Borrar todo", "Alles löschen", "Apagar tudo", "Cancella tutto", "全部清除", "Очистить всё"],
  "Navigateur de l'agent effacé": ["Agent's browser cleared", "Navegador del agente borrado", "Browser des Agenten geleert", "Navegador do agente apagado", "Browser dell'agente cancellato", "Agent 的浏览器已清除", "Браузер агента очищен"],
  "Navigateur": ["Browser", "Navegador", "Browser", "Navegador", "Browser", "浏览器", "Браузер"],
  "Lire la page": ["Read the page", "Leer la página", "Seite lesen", "Ler a página", "Leggi la pagina", "读取页面", "Прочитать страницу"],
  "Cliquer": ["Click", "Hacer clic", "Klicken", "Clicar", "Fai clic", "点击", "Нажать"],
  "Écrire dans la page": ["Type in the page", "Escribir en la página", "In die Seite schreiben", "Escrever na página", "Scrivi nella pagina", "在页面中输入", "Ввести на странице"],
  "Piloter un navigateur à part": ["Drive a separate browser", "Manejar un navegador aparte", "Einen eigenen Browser steuern", "Controlar um navegador separado", "Guidare un browser separato", "控制独立浏览器", "Управлять отдельным браузером"],
});
