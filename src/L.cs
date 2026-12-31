using System.Globalization;

namespace CamraClient;

/// <summary>Native texts (tray menu, start window, Windows dialogs) in the interface language.
/// The web interface has its own translations (wwwroot/i18n.js + i18n-more.js).</summary>
static class L
{
    public static readonly string[] Langs = ["fr", "en", "es", "de", "pt", "it", "zh", "ru"];

    /// <summary>Language for a new install: the Windows display language when CAMRA has it, else English.</summary>
    public static string SystemDefault()
    {
        try
        {
            var two = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            return Array.IndexOf(Langs, two) >= 0 ? two : "en";
        }
        catch { return "fr"; }
    }

    static string Lang
    {
        get { try { return Store.Instance.Settings.Language is { Length: > 0 } l ? l : "fr"; } catch { return "fr"; } }
    }

    /// <summary>A number of tokens in millions, "0,94 M", with the decimal sign of the interface language.</summary>
    public static string Millions(long n) => (n / 1e6).ToString("0.##", CultureInfo.InvariantCulture).Replace(".", Lang is "en" or "zh" ? "." : ",") + " M";

    // "French": [en, es, de, pt, it, zh, ru]
    static readonly Dictionary<string, string[]> D = new()
    {
        ["(autre version)"] = ["(other version)", "(otra versión)", "(andere Version)", "(outra versão)", "(altra versione)", "（另一版本）", "(другая версия)"],
        ["C'est connecté. Tu peux fermer cet onglet et revenir dans CAMRA."] = ["You are signed in. You can close this tab and go back to CAMRA.", "Ya estás conectado. Puedes cerrar esta pestaña y volver a CAMRA.", "Du bist angemeldet. Du kannst diesen Tab schließen und zu CAMRA zurückkehren.", "Conectado. Você pode fechar esta aba e voltar ao CAMRA.", "Accesso effettuato. Puoi chiudere questa scheda e tornare a CAMRA.", "已登录。你可以关闭此标签页并返回 CAMRA。", "Вход выполнен. Можно закрыть вкладку и вернуться в CAMRA."],
        ["Connexion refusée. Tu peux fermer cet onglet et revenir dans CAMRA."] = ["Sign-in refused. You can close this tab and go back to CAMRA.", "Conexión rechazada. Puedes cerrar esta pestaña y volver a CAMRA.", "Anmeldung abgelehnt. Du kannst diesen Tab schließen und zu CAMRA zurückkehren.", "Login recusado. Você pode fechar esta aba e voltar ao CAMRA.", "Accesso rifiutato. Puoi chiudere questa scheda e tornare a CAMRA.", "登录被拒绝。你可以关闭此标签页并返回 CAMRA。", "Вход отклонён. Можно закрыть вкладку и вернуться в CAMRA."],
        ["Ouvrir CAMRA"] = ["Open CAMRA", "Abrir CAMRA", "CAMRA öffnen", "Abrir o CAMRA", "Apri CAMRA", "打开 CAMRA", "Открыть CAMRA"],
        ["Nouvelle conversation"] = ["New conversation", "Nueva conversación", "Neue Unterhaltung", "Nova conversa", "Nuova conversazione", "新对话", "Новый диалог"],
        ["Conversation privée"] = ["Private conversation", "Conversación privada", "Private Unterhaltung", "Conversa privada", "Conversazione privata", "私密对话", "Приватный чат"],
        ["Question rapide"] = ["Quick question", "Pregunta rápida", "Schnelle Frage", "Pergunta rápida", "Domanda rapida", "快速提问", "Быстрый вопрос"],
        ["La dictée dans les autres logiciels n'a pas pu s'ouvrir."] = ["Dictation in other applications could not open.", "No se ha podido abrir el dictado en otros programas.", "Das Diktat in andere Programme konnte nicht geöffnet werden.", "Não foi possível abrir o ditado em outros programas.", "Impossibile aprire la dettatura negli altri programmi.", "无法打开在其他软件中的听写。", "Не удалось открыть диктовку в других программах."],
        ["Bulle flottante"] = ["Floating bubble", "Burbuja flotante", "Schwebende Blase", "Bolha flutuante", "Bolla fluttuante", "悬浮球", "Плавающая кнопка"],
        ["Capturer l'écran"] = ["Capture the screen", "Capturar la pantalla", "Bildschirm aufnehmen", "Capturar a tela", "Cattura lo schermo", "截取屏幕", "Снимок экрана"],
        ["Masquer la bulle"] = ["Hide the bubble", "Ocultar la burbuja", "Blase ausblenden", "Ocultar a bolha", "Nascondi la bolla", "隐藏悬浮球", "Скрыть кнопку"],
        ["Bulle masquée. Pour la retrouver : clic droit sur l'icône CAMRA près de l'heure."] = ["Bubble hidden. To get it back: right-click the CAMRA icon near the clock.", "Burbuja oculta. Para recuperarla: clic derecho en el icono de CAMRA junto al reloj.", "Blase ausgeblendet. Zurückholen: Rechtsklick auf das CAMRA-Symbol neben der Uhr.", "Bolha oculta. Para recuperá-la: clique com o botão direito no ícone do CAMRA perto do relógio.", "Bolla nascosta. Per riaverla: clic destro sull'icona di CAMRA vicino all'orologio.", "悬浮球已隐藏。要重新显示：右键点击时钟旁的 CAMRA 图标。", "Кнопка скрыта. Чтобы вернуть её, щёлкни правой кнопкой по значку CAMRA рядом с часами."],
        ["Entoure la zone à montrer, ou clique pour tout l'écran. Échap : annuler."] = ["Draw around the area to show, or click for the whole screen. Esc: cancel.", "Rodea la zona que quieres mostrar, o haz clic para toda la pantalla. Esc: cancelar.", "Bereich aufziehen oder für den ganzen Bildschirm klicken. Esc: abbrechen.", "Contorne a área a mostrar ou clique para a tela inteira. Esc: cancelar.", "Disegna l'area da mostrare o fai clic per tutto lo schermo. Esc: annulla.", "框选要展示的区域，或单击截取整个屏幕。Esc：取消。", "Обведи нужную область или щёлкни, чтобы снять весь экран. Esc: отмена."],
        ["La capture d'écran n'a pas marché."] = ["The screen capture did not work.", "La captura de pantalla no ha funcionado.", "Die Bildschirmaufnahme hat nicht funktioniert.", "A captura de tela não funcionou.", "La cattura dello schermo non è riuscita.", "截屏失败。", "Не удалось сделать снимок экрана."],
        ["Quitter"] = ["Quit", "Salir", "Beenden", "Sair", "Esci", "退出", "Выйти"],
        ["Recherche de mises à jour…"] = ["Checking for updates…", "Buscando actualizaciones…", "Suche nach Updates…", "Procurando atualizações…", "Ricerca di aggiornamenti…", "正在检查更新…", "Поиск обновлений…"],
        ["Mise à jour vers la version {0}…"] = ["Updating to version {0}…", "Actualizando a la versión {0}…", "Update auf Version {0}…", "Atualizando para a versão {0}…", "Aggiornamento alla versione {0}…", "正在更新到版本 {0}…", "Обновление до версии {0}…"],
        ["Vérification impossible. La version {0} démarre."] = ["Unable to check for updates. Starting version {0}.", "No se pueden comprobar las actualizaciones. Se inicia la versión {0}.", "Suche nach Updates nicht möglich. Version {0} startet.", "Não foi possível verificar. Iniciando a versão {0}.", "Verifica non riuscita. Avvio della versione {0}.", "无法检查更新。正在启动版本 {0}。", "Не удалось проверить обновления. Запускается версия {0}."],
        ["Mise à jour échouée. La version {0} démarre."] = ["Update failed. Starting version {0}.", "La actualización ha fallado. Se inicia la versión {0}.", "Update fehlgeschlagen. Version {0} startet.", "Falha na atualização. Iniciando a versão {0}.", "Aggiornamento non riuscito. Avvio della versione {0}.", "更新失败。正在启动版本 {0}。", "Обновление не удалось. Запускается версия {0}."],
        ["Plus tard"] = ["Later", "Más tarde", "Später", "Mais tarde", "Più tardi", "稍后", "Позже"],
        ["Annulation…"] = ["Canceling…", "Cancelando…", "Wird abgebrochen…", "Cancelando…", "Annullamento…", "正在取消…", "Отмена…"],
        ["Désinstaller CAMRA de ce PC ?"] = ["Uninstall CAMRA from this PC?", "¿Desinstalar CAMRA de este PC?", "CAMRA von diesem PC deinstallieren?", "Desinstalar o CAMRA deste PC?", "Disinstallare CAMRA da questo PC?", "从此电脑卸载 CAMRA？", "Удалить CAMRA с этого ПК?"],
        ["Supprimer aussi tes conversations et réglages (dossier %APPDATA%\\CamraClient) ?\n\nNon = les garder pour une réinstallation."] = [
            "Also delete your conversations and settings (%APPDATA%\\CamraClient folder)?\n\nNo = keep them for a reinstall.",
            "¿Eliminar también tus conversaciones y ajustes (carpeta %APPDATA%\\CamraClient)?\n\nNo = conservarlos para una reinstalación.",
            "Auch deine Unterhaltungen und Einstellungen löschen (Ordner %APPDATA%\\CamraClient)?\n\nNein = für eine Neuinstallation behalten.",
            "Excluir também suas conversas e configurações (pasta %APPDATA%\\CamraClient)?\n\nNão = mantê-las para uma reinstalação.",
            "Eliminare anche le tue conversazioni e impostazioni (cartella %APPDATA%\\CamraClient)?\n\nNo = conservarle per una reinstallazione.",
            "同时删除你的对话和设置（%APPDATA%\\CamraClient 文件夹）？\n\n否 = 保留以便重新安装。",
            "Удалить также диалоги и настройки (папка %APPDATA%\\CamraClient)?\n\nНет — сохранить для переустановки."],
        ["CAMRA a été désinstallé."] = ["CAMRA has been uninstalled.", "CAMRA se ha desinstalado.", "CAMRA wurde deinstalliert.", "O CAMRA foi desinstalado.", "CAMRA è stato disinstallato.", "CAMRA 已卸载。", "CAMRA удалён."],
        ["WebView2 Runtime introuvable. Installe-le depuis https://go.microsoft.com/fwlink/p/?LinkId=2124703"] = [
            "WebView2 Runtime not found. Install it from https://go.microsoft.com/fwlink/p/?LinkId=2124703",
            "No se encuentra WebView2 Runtime. Instálalo desde https://go.microsoft.com/fwlink/p/?LinkId=2124703",
            "WebView2 Runtime nicht gefunden. Installiere es von https://go.microsoft.com/fwlink/p/?LinkId=2124703",
            "WebView2 Runtime não encontrado. Instale-o em https://go.microsoft.com/fwlink/p/?LinkId=2124703",
            "WebView2 Runtime non trovato. Installalo da https://go.microsoft.com/fwlink/p/?LinkId=2124703",
            "找不到 WebView2 Runtime。请从 https://go.microsoft.com/fwlink/p/?LinkId=2124703 安装",
            "WebView2 Runtime не найден. Установи его отсюда: https://go.microsoft.com/fwlink/p/?LinkId=2124703"],
        ["Exporter la conversation"] = ["Export the conversation", "Exportar la conversación", "Unterhaltung exportieren", "Exportar a conversa", "Esporta la conversazione", "导出对话", "Экспорт диалога"],
        ["Page web"] = ["Web page", "Página web", "Webseite", "Página web", "Pagina web", "网页", "Веб-страница"],
        ["Navigateur de l'agent"] = ["Agent's browser", "Navegador del agente", "Browser des Agenten", "Navegador do agente", "Browser dell'agente", "Agent 的浏览器", "Браузер агента"],
        ["Page précédente"] = ["Previous page", "Página anterior", "Vorherige Seite", "Página anterior", "Pagina precedente", "上一页", "Предыдущая страница"],
        ["Recharger"] = ["Reload", "Recargar", "Neu laden", "Recarregar", "Ricarica", "重新加载", "Обновить"],
        ["Arrêter"] = ["Stop", "Detener", "Stoppen", "Parar", "Ferma", "停止", "Остановить"],
        ["Échap"] = ["Esc", "Esc", "Esc", "Esc", "Esc", "Esc", "Esc"],
        ["CAMRA utilise"] = ["CAMRA is using", "CAMRA está usando", "CAMRA benutzt", "O CAMRA está usando", "CAMRA sta usando", "CAMRA 正在使用", "CAMRA использует"],
        ["Arrêter l'agent"] = ["Stop the agent", "Detener el agente", "Agent stoppen", "Parar o agente", "Ferma l'agente", "停止 Agent", "Остановить агента"],
        ["L'agent se sert de cette page"] = ["The agent is using this page", "El agente está usando esta página", "Der Agent nutzt diese Seite", "O agente está usando esta página", "L'agente sta usando questa pagina", "Agent 正在使用此页面", "Агент использует эту страницу"],
        ["Prêt"] = ["Ready", "Listo", "Bereit", "Pronto", "Pronto", "就绪", "Готово"],
        ["Texte"] = ["Text", "Texto", "Text", "Texto", "Testo", "文本", "Текст"],
        ["Choisir le fichier à étudier"] = ["Choose the file to study", "Elegir el archivo que estudiar", "Zu untersuchende Datei wählen", "Escolher o arquivo a estudar", "Scegli il file da studiare", "选择要研究的文件", "Выбрать файл для изучения"],
        ["Choisir un dossier de fichiers"] = ["Choose a folder of files", "Elegir una carpeta de archivos", "Ordner mit Dateien wählen", "Escolher uma pasta de arquivos", "Scegli una cartella di file", "选择文件夹", "Выбрать папку с файлами"],
        ["Premier essai"] = ["First try", "Primera prueba", "Erster Versuch", "Primeiro teste", "Prima prova", "首次试用", "Первая проба"],
        ["Choisir le dossier du projet"] = ["Choose the project folder", "Elegir la carpeta del proyecto", "Projektordner wählen", "Escolher a pasta do projeto", "Scegli la cartella del progetto", "选择项目文件夹", "Выбрать папку проекта"],
        ["Dépôt créé."] = ["Repository created.", "Repositorio creado.", "Repository erstellt.", "Repositório criado.", "Repository creato.", "仓库已创建。", "Репозиторий создан."],
        ["Rien à committer."] = ["Nothing to commit.", "Nada que confirmar.", "Nichts zu committen.", "Nada para commit.", "Niente di cui fare il commit.", "没有可提交的内容。", "Коммитить нечего."],
        ["Laissé de côté, car il peut contenir des mots de passe ou des clés : {0}"] = ["Left out, because it may contain passwords or keys: {0}", "Se ha dejado fuera porque puede contener contraseñas o claves: {0}", "Ausgelassen, weil Passwörter oder Schlüssel enthalten sein können: {0}", "Deixado de fora, pois pode conter senhas ou chaves: {0}", "Lasciato fuori perché può contenere password o chiavi: {0}", "已排除，可能包含密码或密钥：{0}", "Пропущено, так как может содержать пароли или ключи: {0}"],
        ["CAMRA travaille encore : une réponse ou une commande est en cours. Fermer quand même ? Ce qui est déjà écrit sera gardé."] = ["CAMRA is still working: an answer or a command is running. Close anyway? What is already written will be kept.", "CAMRA sigue trabajando: hay una respuesta o un comando en curso. ¿Cerrar de todos modos? Lo ya escrito se conservará.", "CAMRA arbeitet noch: Eine Antwort oder ein Befehl läuft. Trotzdem schließen? Bereits Geschriebenes bleibt erhalten.", "O CAMRA ainda está trabalhando: há uma resposta ou um comando em andamento. Fechar mesmo assim? O que já foi escrito será mantido.", "CAMRA sta ancora lavorando: una risposta o un comando è in corso. Chiudere comunque? Quanto già scritto sarà conservato.", "CAMRA 仍在工作：有回答或命令正在进行。仍要关闭吗？已写出的内容会保留。", "CAMRA ещё работает: выполняется ответ или команда. Всё равно закрыть? Уже написанное сохранится."],
        ["Je me suis arrêté avant de dépasser ton plafond de dépense : environ {0} tokens de ton solde utilisés sur {1}. Le travail n'est peut-être pas fini. Si tu continues, je pourrai dépenser autant une nouvelle fois."] = ["I stopped before going over your spending limit: about {0} tokens of your balance used out of {1}. The work may not be finished. If you continue, I can spend as much again.", "Me he detenido antes de superar tu límite de gasto: unos {0} tokens de tu saldo usados de {1}. Puede que el trabajo no esté terminado. Si continúas, podré gastar otro tanto.", "Ich habe angehalten, bevor dein Ausgabenlimit überschritten wird: etwa {0} von {1} Tokens deines Guthabens verbraucht. Die Arbeit ist vielleicht noch nicht fertig. Wenn du fortfährst, kann ich noch einmal so viel ausgeben.", "Parei antes de ultrapassar o teu limite de gasto: cerca de {0} tokens do teu saldo usados de {1}. O trabalho talvez não esteja concluído. Se continuares, poderei gastar outro tanto.", "Mi sono fermato prima di superare il tuo limite di spesa: circa {0} token del tuo saldo usati su {1}. Il lavoro potrebbe non essere finito. Se continui, potrò spendere altrettanto.", "我在超出你的花费上限之前停下了：已使用余额约 {0} / {1} 个 token。工作可能尚未完成。如果继续，我可以再花费同样多。", "Я остановился, не превысив твой лимит расхода: израсходовано около {0} токенов баланса из {1}. Возможно, работа не закончена. Если продолжить, я смогу потратить ещё столько же."],
        ["Rien n'a été envoyé : cette réponse demanderait environ {0} tokens de ton solde rien que pour commencer, plus que ton plafond de {1}. Monte le plafond, ou résume la conversation avec /compact."] = ["Nothing was sent: this answer would need about {0} tokens of your balance just to start, more than your limit of {1}. Raise the limit, or summarize the conversation with /compact.", "No se ha enviado nada: esta respuesta necesitaría unos {0} tokens de tu saldo solo para empezar, más que tu límite de {1}. Sube el límite o resume la conversación con /compact.", "Es wurde nichts gesendet: Diese Antwort bräuchte allein für den Anfang etwa {0} Tokens deines Guthabens, mehr als dein Limit von {1}. Erhöhe das Limit oder fasse die Unterhaltung mit /compact zusammen.", "Nada foi enviado: esta resposta precisaria de cerca de {0} tokens do teu saldo só para começar, mais do que o teu limite de {1}. Aumenta o limite ou resume a conversa com /compact.", "Non è stato inviato nulla: questa risposta richiederebbe circa {0} token del tuo saldo solo per iniziare, più del tuo limite di {1}. Alza il limite o riassumi la conversazione con /compact.", "未发送任何内容：仅开始这次回答就需要约 {0} 个余额 token，超过你的上限 {1}。请提高上限，或用 /compact 摘要对话。", "Ничего не отправлено: только чтобы начать этот ответ, нужно около {0} токенов баланса — больше твоего лимита {1}. Подними лимит или сократи диалог командой /compact."],
        ["Je me suis arrêté après {0} étapes, la limite pour une seule réponse. Le travail n'est peut-être pas fini."] = ["I stopped after {0} steps, the limit for a single answer. The work may not be finished.", "Me he detenido tras {0} pasos, el límite para una sola respuesta. Puede que el trabajo no esté terminado.", "Ich habe nach {0} Schritten angehalten, der Grenze für eine einzelne Antwort. Die Arbeit ist vielleicht noch nicht fertig.", "Parei após {0} etapas, o limite para uma única resposta. O trabalho talvez não esteja concluído.", "Mi sono fermato dopo {0} passaggi, il limite per una sola risposta. Il lavoro potrebbe non essere finito.", "我在 {0} 步后停止，这是单次回答的上限。工作可能尚未完成。", "Я остановился после {0} шагов — это предел для одного ответа. Возможно, работа не закончена."],
        ["Connexion perdue : plus rien reçu depuis {0} minutes. Réessaie."] = ["Connection lost: nothing received for {0} minutes. Try again.", "Conexión perdida: no se ha recibido nada en {0} minutos. Inténtalo de nuevo.", "Verbindung verloren: seit {0} Minuten nichts empfangen. Versuche es erneut.", "Conexão perdida: nada recebido há {0} minutos. Tente novamente.", "Connessione persa: nulla ricevuto da {0} minuti. Riprova.", "连接已断开：{0} 分钟内未收到任何内容。请重试。", "Соединение потеряно: уже {0} минут ничего не поступает. Попробуй ещё раз."],
        ["Téléchargement interrompu : plus rien reçu depuis {0} secondes."] = ["Download interrupted: nothing received for {0} seconds.", "Descarga interrumpida: no se ha recibido nada en {0} segundos.", "Download unterbrochen: seit {0} Sekunden nichts empfangen.", "Download interrompido: nada recebido há {0} segundos.", "Download interrotto: nulla ricevuto da {0} secondi.", "下载中断：{0} 秒内未收到任何内容。", "Загрузка прервана: уже {0} секунд ничего не поступает."],
        ["Réponse coupée avant la fin par le réseau. Réessaie."] = ["The answer was cut by the network before its end. Try again.", "La red cortó la respuesta antes del final. Inténtalo de nuevo.", "Die Antwort wurde vom Netzwerk vor dem Ende abgeschnitten. Versuche es erneut.", "A resposta foi cortada pela rede antes do fim. Tente novamente.", "La risposta è stata interrotta dalla rete prima della fine. Riprova.", "回答在结束前被网络中断。请重试。", "Ответ оборвался из-за сети. Попробуй ещё раз."],
        ["La conversation n'a pas pu être enregistrée sur ce PC : {0}"] = ["The conversation could not be saved on this PC: {0}", "No se pudo guardar la conversación en este PC: {0}", "Die Unterhaltung konnte auf diesem PC nicht gespeichert werden: {0}", "Não foi possível salvar a conversa neste PC: {0}", "Impossibile salvare la conversazione su questo PC: {0}", "无法在此电脑上保存对话：{0}", "Не удалось сохранить диалог на этом ПК: {0}"],
        ["L'affichage de CAMRA s'est arrêté plusieurs fois. Ferme CAMRA et rouvre-le."] = ["The CAMRA display stopped several times. Close CAMRA and open it again.", "La pantalla de CAMRA se ha detenido varias veces. Cierra CAMRA y vuelve a abrirlo.", "Die Anzeige von CAMRA wurde mehrmals beendet. Schließe CAMRA und öffne es erneut.", "A exibição do CAMRA parou várias vezes. Feche o CAMRA e abra-o novamente.", "La visualizzazione di CAMRA si è interrotta più volte. Chiudi CAMRA e riaprilo.", "CAMRA 的界面多次停止运行。请关闭 CAMRA 后重新打开。", "Окно CAMRA несколько раз переставало работать. Закрой CAMRA и открой снова."],
        ["Ajouter des images"] = ["Add images", "Añadir imágenes", "Bilder hinzufügen", "Adicionar imagens", "Aggiungi immagini", "添加图片", "Добавить изображения"],
        ["Ajouter des fichiers"] = ["Add files", "Añadir archivos", "Dateien hinzufügen", "Adicionar arquivos", "Aggiungi file", "添加文件", "Добавить файлы"],
        ["Choisir le fichier à analyser"] = ["Choose the file to analyse", "Elegir el archivo que analizar", "Zu analysierende Datei wählen", "Escolher o arquivo a analisar", "Scegli il file da analizzare", "选择要分析的文件", "Выберите файл для анализа"],
        ["Choisir un fichier de crash"] = ["Choose a crash file", "Elegir un archivo de fallo", "Absturzdatei wählen", "Escolher um arquivo de falha", "Scegli un file di crash", "选择崩溃文件", "Выбрать файл сбоя"],
        ["Tous les fichiers"] = ["All files", "Todos los archivos", "Alle Dateien", "Todos os arquivos", "Tutti i file", "所有文件", "Все файлы"],
        ["CAMRA — les modèles d'IA Camra pour le reverse engineering"] = ["CAMRA — Camra AI models for reverse engineering", "CAMRA — los modelos de IA Camra para ingeniería inversa", "CAMRA — die Camra-KI-Modelle für Reverse Engineering", "CAMRA — os modelos de IA Camra para engenharia reversa", "CAMRA — i modelli di IA Camra per il reverse engineering", "CAMRA — 专为逆向工程打造的 Camra AI 模型", "CAMRA — ИИ-модели Camra для реверс-инжиниринга"],
    };

    /// <summary>The French text in the interface language; {0}… are filled like string.Format.</summary>
    public static string T(string fr, params object[] args)
    {
        var s = fr;
        var i = Array.IndexOf(Langs, Lang) - 1;
        if (i >= 0 && D.TryGetValue(fr, out var tr) && i < tr.Length) s = tr[i];
        return args.Length > 0 ? string.Format(s, args) : s;
    }
}
