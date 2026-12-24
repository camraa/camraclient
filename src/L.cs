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
        ["Quitter"] = ["Quit", "Salir", "Beenden", "Sair", "Esci", "退出", "Выйти"],
        ["Recherche de mises à jour…"] = ["Checking for updates…", "Buscando actualizaciones…", "Suche nach Updates…", "Procurando atualizações…", "Ricerca di aggiornamenti…", "正在检查更新…", "Поиск обновлений…"],
        ["Mise à jour vers la version {0}…"] = ["Updating to version {0}…", "Actualizando a la versión {0}…", "Update auf Version {0}…", "Atualizando para a versão {0}…", "Aggiornamento alla versione {0}…", "正在更新到版本 {0}…", "Обновление до версии {0}…"],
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
        ["Choisir le dossier du projet"] = ["Choose the project folder", "Elegir la carpeta del proyecto", "Projektordner wählen", "Escolher a pasta do projeto", "Scegli la cartella del progetto", "选择项目文件夹", "Выбрать папку проекта"],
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
