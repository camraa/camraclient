"use strict";
/* CAMRA Client — UI translation. The UI is written in French; this layer translates
   visible text nodes and placeholder/title/aria-label attributes on the fly (MutationObserver).
   Entry: "fr": [en, es, de, pt, it, zh, ru]. More entries: i18n-more.js (I18N.add).
   Conversation content (.md, code, terminal, diffs) is never translated. */
const I18N = (() => {
  const LANGS = ["en", "es", "de", "pt", "it", "zh", "ru"];
  const D = {
    // top bar / general
    "Menu": ["Menu", "Menú", "Menü", "Menu", "Menu", "菜单", "Меню"],
    "Historique (Ctrl+B)": ["History (Ctrl+B)", "Historial (Ctrl+B)", "Verlauf (Strg+B)", "Histórico (Ctrl+B)", "Cronologia (Ctrl+B)", "历史 (Ctrl+B)", "История (Ctrl+B)"],
    "Rechercher (Ctrl+K)": ["Search (Ctrl+K)", "Buscar (Ctrl+K)", "Suchen (Strg+K)", "Pesquisar (Ctrl+K)", "Cerca (Ctrl+K)", "搜索 (Ctrl+K)", "Поиск (Ctrl+K)"],
    "Nouvelle conversation (Ctrl+N)": ["New conversation (Ctrl+N)", "Nueva conversación (Ctrl+N)", "Neue Unterhaltung (Strg+N)", "Nova conversa (Ctrl+N)", "Nuova conversazione (Ctrl+N)", "新对话 (Ctrl+N)", "Новый диалог (Ctrl+N)"],
    "Solde du compte": ["Account balance", "Saldo de la cuenta", "Kontostand", "Saldo da conta", "Saldo del conto", "账户余额", "Баланс"],
    "Skills et extensions": ["Skills and extensions", "Skills y extensiones", "Skills und Erweiterungen", "Skills e extensões", "Skill ed estensioni", "技能与扩展", "Навыки и расширения"],
    "Panneaux": ["Panels", "Paneles", "Bereiche", "Painéis", "Pannelli", "面板", "Панели"],
    "Modèles": ["Models", "Modelos", "Modelle", "Modelos", "Modelli", "模型", "Модели"],
    "Compte": ["Account", "Cuenta", "Konto", "Conta", "Account", "账户", "Аккаунт"],
    "Réglages (Ctrl+,)": ["Settings (Ctrl+,)", "Ajustes (Ctrl+,)", "Einstellungen (Strg+,)", "Configurações (Ctrl+,)", "Impostazioni (Ctrl+,)", "设置 (Ctrl+,)", "Настройки (Ctrl+,)"],
    "Réglages": ["Settings", "Ajustes", "Einstellungen", "Configurações", "Impostazioni", "设置", "Настройки"],
    "Archivées": ["Archived", "Archivadas", "Archiviert", "Arquivadas", "Archiviate", "已归档", "Архив"],
    "Les modèles Camra, taillés pour le reverse engineering.": ["Camra models, built for reverse engineering.", "Los modelos Camra, hechos para la ingeniería inversa.", "Die Camra-Modelle, gebaut für Reverse Engineering.", "Os modelos Camra, feitos para engenharia reversa.", "I modelli Camra, pensati per il reverse engineering.", "Camra 模型，专为逆向工程打造。", "Модели Camra, созданные для реверс-инжиниринга."],
    "Choisir un dossier": ["Choose a folder", "Elegir una carpeta", "Ordner wählen", "Escolher uma pasta", "Scegli una cartella", "选择文件夹", "Выбрать папку"],
    "Choisir un dossier de projet": ["Choose a project folder", "Elegir una carpeta de proyecto", "Projektordner wählen", "Escolher uma pasta de projeto", "Scegli una cartella di progetto", "选择项目文件夹", "Выбрать папку проекта"],
    "Récentes": ["Recent", "Recientes", "Zuletzt", "Recentes", "Recenti", "最近", "Недавние"],
    "Récents": ["Recent", "Recientes", "Zuletzt", "Recentes", "Recenti", "最近", "Недавние"],
    "Nouvelle conversation": ["New conversation", "Nueva conversación", "Neue Unterhaltung", "Nova conversa", "Nuova conversazione", "新对话", "Новый диалог"],
    "Demande n'importe quoi, / commandes, @ fichiers, $ skills, ! shell": ["Ask anything, / commands, @ files, $ skills, ! shell", "Pregunta lo que sea, / comandos, @ archivos, $ skills, ! shell", "Frag irgendwas, / Befehle, @ Dateien, $ Skills, ! Shell", "Pergunte qualquer coisa, / comandos, @ arquivos, $ skills, ! shell", "Chiedi qualsiasi cosa, / comandi, @ file, $ skill, ! shell", "随便问，/ 命令，@ 文件，$ 技能，! shell", "Спросите что угодно, / команды, @ файлы, $ навыки, ! shell"],
    "Ajouter": ["Add", "Añadir", "Hinzufügen", "Adicionar", "Aggiungi", "添加", "Добавить"],
    "Modèle": ["Model", "Modelo", "Modell", "Modelo", "Modello", "模型", "Модель"],
    "Par défaut": ["Default", "Predeterminado", "Standard", "Padrão", "Predefinito", "默认", "По умолчанию"],
    "Rapide": ["Fast", "Rápido", "Schnell", "Rápido", "Veloce", "快速", "Быстро"],
    "Équilibré": ["Balanced", "Equilibrado", "Ausgewogen", "Equilibrado", "Bilanciato", "均衡", "Сбалансировано"],
    "Approfondi": ["Thorough", "Profundo", "Gründlich", "Aprofundado", "Approfondito", "深入", "Глубоко"],
    "Effort de raisonnement": ["Reasoning effort", "Esfuerzo de razonamiento", "Denkaufwand", "Esforço de raciocínio", "Sforzo di ragionamento", "推理强度", "Глубина рассуждений"],
    "Envoyer (Entrée)": ["Send (Enter)", "Enviar (Intro)", "Senden (Eingabe)", "Enviar (Enter)", "Invia (Invio)", "发送 (Enter)", "Отправить (Enter)"],
    "Arrêter (Échap)": ["Stop (Esc)", "Detener (Esc)", "Stopp (Esc)", "Parar (Esc)", "Ferma (Esc)", "停止 (Esc)", "Стоп (Esc)"],
    "Contexte utilisé": ["Context used", "Contexto usado", "Genutzter Kontext", "Contexto usado", "Contesto usato", "已用上下文", "Использованный контекст"],
    "Fermer": ["Close", "Cerrar", "Schließen", "Fechar", "Chiudi", "关闭", "Закрыть"],
    "Annuler": ["Cancel", "Cancelar", "Abbrechen", "Cancelar", "Annulla", "取消", "Отмена"],
    "Enregistrer": ["Save", "Guardar", "Speichern", "Salvar", "Salva", "保存", "Сохранить"],
    "Confirmer": ["Confirm", "Confirmar", "Bestätigen", "Confirmar", "Conferma", "确认", "Подтвердить"],
    "Supprimer": ["Delete", "Eliminar", "Löschen", "Excluir", "Elimina", "删除", "Удалить"],
    "Renommer": ["Rename", "Renombrar", "Umbenennen", "Renomear", "Rinomina", "重命名", "Переименовать"],
    "Épingler": ["Pin", "Fijar", "Anheften", "Fixar", "Fissa", "置顶", "Закрепить"],
    "Désépingler": ["Unpin", "Desfijar", "Lösen", "Desafixar", "Sblocca", "取消置顶", "Открепить"],
    "Archiver": ["Archive", "Archivar", "Archivieren", "Arquivar", "Archivia", "归档", "В архив"],
    "Désarchiver": ["Unarchive", "Desarchivar", "Wiederherstellen", "Desarquivar", "Ripristina", "取消归档", "Из архива"],
    "Ouvrir le dossier du projet": ["Open project folder", "Abrir carpeta del proyecto", "Projektordner öffnen", "Abrir pasta do projeto", "Apri cartella progetto", "打开项目文件夹", "Открыть папку проекта"],
    "Aujourd'hui": ["Today", "Hoy", "Heute", "Hoje", "Oggi", "今天", "Сегодня"],
    "Hier": ["Yesterday", "Ayer", "Gestern", "Ontem", "Ieri", "昨天", "Вчера"],
    "Cette semaine": ["This week", "Esta semana", "Diese Woche", "Esta semana", "Questa settimana", "本周", "На этой неделе"],
    "Ce mois-ci": ["This month", "Este mes", "Diesen Monat", "Este mês", "Questo mese", "本月", "В этом месяце"],
    "Plus ancien": ["Older", "Más antiguo", "Älter", "Mais antigo", "Più vecchi", "更早", "Ранее"],
    "Épinglées": ["Pinned", "Fijadas", "Angeheftet", "Fixadas", "Fissate", "已置顶", "Закреплённые"],
    "Aucune conversation": ["No conversations", "Sin conversaciones", "Keine Unterhaltungen", "Nenhuma conversa", "Nessuna conversazione", "没有对话", "Нет диалогов"],
    // menu bar
    "Fichier": ["File", "Archivo", "Datei", "Arquivo", "File", "文件", "Файл"],
    "Édition": ["Edit", "Editar", "Bearbeiten", "Editar", "Modifica", "编辑", "Правка"],
    "Affichage": ["View", "Ver", "Ansicht", "Exibir", "Visualizza", "视图", "Вид"],
    "Aller à": ["Go", "Ir", "Gehe zu", "Ir", "Vai", "转到", "Переход"],
    "Fenêtre": ["Window", "Ventana", "Fenster", "Janela", "Finestra", "窗口", "Окно"],
    "Aide": ["Help", "Ayuda", "Hilfe", "Ajuda", "Aiuto", "帮助", "Справка"],
    "Ouvrir un dossier de projet…": ["Open project folder…", "Abrir carpeta de proyecto…", "Projektordner öffnen…", "Abrir pasta de projeto…", "Apri cartella progetto…", "打开项目文件夹…", "Открыть папку проекта…"],
    "Joindre des fichiers…": ["Attach files…", "Adjuntar archivos…", "Dateien anhängen…", "Anexar arquivos…", "Allega file…", "附加文件…", "Прикрепить файлы…"],
    "Joindre des fichiers": ["Attach files", "Adjuntar archivos", "Dateien anhängen", "Anexar arquivos", "Allega file", "附加文件", "Прикрепить файлы"],
    "Exporter en Markdown…": ["Export as Markdown…", "Exportar a Markdown…", "Als Markdown exportieren…", "Exportar em Markdown…", "Esporta in Markdown…", "导出为 Markdown…", "Экспорт в Markdown…"],
    "Exporter en Markdown": ["Export as Markdown", "Exportar a Markdown", "Als Markdown exportieren", "Exportar em Markdown", "Esporta in Markdown", "导出为 Markdown", "Экспорт в Markdown"],
    "Ouvrir le dossier des données": ["Open data folder", "Abrir carpeta de datos", "Datenordner öffnen", "Abrir pasta de dados", "Apri cartella dati", "打开数据文件夹", "Открыть папку данных"],
    "Quitter": ["Quit", "Salir", "Beenden", "Sair", "Esci", "退出", "Выход"],
    "Rétablir": ["Redo", "Rehacer", "Wiederholen", "Refazer", "Ripeti", "重做", "Повторить"],
    "Couper": ["Cut", "Cortar", "Ausschneiden", "Recortar", "Taglia", "剪切", "Вырезать"],
    "Copier": ["Copy", "Copiar", "Kopieren", "Copiar", "Copia", "复制", "Копировать"],
    "Coller": ["Paste", "Pegar", "Einfügen", "Colar", "Incolla", "粘贴", "Вставить"],
    "Tout sélectionner": ["Select all", "Seleccionar todo", "Alles auswählen", "Selecionar tudo", "Seleziona tutto", "全选", "Выделить всё"],
    "Rechercher…": ["Search…", "Buscar…", "Suchen…", "Pesquisar…", "Cerca…", "搜索…", "Поиск…"],
    "Rechercher": ["Search", "Buscar", "Suchen", "Pesquisar", "Cerca", "搜索", "Поиск"],
    "Instructions personnalisées…": ["Custom instructions…", "Instrucciones personalizadas…", "Eigene Anweisungen…", "Instruções personalizadas…", "Istruzioni personalizzate…", "自定义指令…", "Свои инструкции…"],
    "Instructions personnalisées": ["Custom instructions", "Instrucciones personalizadas", "Eigene Anweisungen", "Instruções personalizadas", "Istruzioni personalizzate", "自定义指令", "Свои инструкции"],
    "Historique": ["History", "Historial", "Verlauf", "Histórico", "Cronologia", "历史", "История"],
    "Fichiers & modifications": ["Files & changes", "Archivos y cambios", "Dateien & Änderungen", "Arquivos e alterações", "File e modifiche", "文件与更改", "Файлы и изменения"],
    "Terminal": ["Terminal", "Terminal", "Terminal", "Terminal", "Terminale", "终端", "Терминал"],
    "Barre d'état": ["Status bar", "Barra de estado", "Statusleiste", "Barra de status", "Barra di stato", "状态栏", "Строка состояния"],
    "Disposition": ["Layout", "Diseño", "Layout", "Layout", "Layout", "布局", "Макет"],
    "Onglets en haut": ["Tabs on top", "Pestañas arriba", "Tabs oben", "Abas no topo", "Schede in alto", "顶部标签", "Вкладки сверху"],
    "Onglets + historique": ["Tabs + history", "Pestañas + historial", "Tabs + Verlauf", "Abas + histórico", "Schede + cronologia", "标签 + 历史", "Вкладки + история"],
    "Boîte de réception": ["Inbox", "Bandeja de entrada", "Posteingang", "Caixa de entrada", "Posta in arrivo", "收件箱", "Входящие"],
    "Zoom avant": ["Zoom in", "Acercar", "Vergrößern", "Aumentar zoom", "Aumenta zoom", "放大", "Увеличить"],
    "Zoom arrière": ["Zoom out", "Alejar", "Verkleinern", "Diminuir zoom", "Riduci zoom", "缩小", "Уменьшить"],
    "Zoom par défaut": ["Reset zoom", "Zoom predeterminado", "Zoom zurücksetzen", "Zoom padrão", "Zoom predefinito", "重置缩放", "Сбросить масштаб"],
    "Plein écran": ["Full screen", "Pantalla completa", "Vollbild", "Tela cheia", "Schermo intero", "全屏", "Полный экран"],
    "Onglet suivant": ["Next tab", "Pestaña siguiente", "Nächster Tab", "Próxima aba", "Scheda successiva", "下一个标签", "Следующая вкладка"],
    "Onglet précédent": ["Previous tab", "Pestaña anterior", "Vorheriger Tab", "Aba anterior", "Scheda precedente", "上一个标签", "Предыдущая вкладка"],
    "Skills & extensions": ["Skills & extensions", "Skills y extensiones", "Skills & Erweiterungen", "Skills e extensões", "Skill ed estensioni", "技能与扩展", "Навыки и расширения"],
    "Fournisseurs & compte": ["Providers & account", "Proveedores y cuenta", "Anbieter & Konto", "Provedores e conta", "Provider e account", "服务商与账户", "Провайдеры и аккаунт"],
    "Projets": ["Projects", "Proyectos", "Projekte", "Projetos", "Progetti", "项目", "Проекты"],
    "Conversations récentes": ["Recent conversations", "Conversaciones recientes", "Letzte Unterhaltungen", "Conversas recentes", "Conversazioni recenti", "最近对话", "Недавние диалоги"],
    "Réduire": ["Minimize", "Minimizar", "Minimieren", "Minimizar", "Riduci a icona", "最小化", "Свернуть"],
    "Toujours au premier plan": ["Always on top", "Siempre visible", "Immer im Vordergrund", "Sempre visível", "Sempre in primo piano", "置顶窗口", "Поверх всех окон"],
    "Fermer l'onglet": ["Close tab", "Cerrar pestaña", "Tab schließen", "Fechar aba", "Chiudi scheda", "关闭标签", "Закрыть вкладку"],
    "Outils de développement": ["Developer tools", "Herramientas de desarrollo", "Entwicklertools", "Ferramentas de desenvolvedor", "Strumenti per sviluppatori", "开发者工具", "Инструменты разработчика"],
    "Raccourcis clavier": ["Keyboard shortcuts", "Atajos de teclado", "Tastenkürzel", "Atalhos de teclado", "Scorciatoie da tastiera", "键盘快捷键", "Горячие клавиши"],
    "Configurer Claude Code, Codex…": ["Set up Claude Code, Codex…", "Configurar Claude Code, Codex…", "Claude Code, Codex einrichten…", "Configurar Claude Code, Codex…", "Configura Claude Code, Codex…", "配置 Claude Code、Codex…", "Настроить Claude Code, Codex…"],
    "Documentation ↗": ["Documentation ↗", "Documentación ↗", "Dokumentation ↗", "Documentação ↗", "Documentazione ↗", "文档 ↗", "Документация ↗"],
    "Support ↗": ["Support ↗", "Soporte ↗", "Support ↗", "Suporte ↗", "Supporto ↗", "支持 ↗", "Поддержка ↗"],
    "Rechercher des mises à jour": ["Check for updates", "Buscar actualizaciones", "Nach Updates suchen", "Verificar atualizações", "Cerca aggiornamenti", "检查更新", "Проверить обновления"],
    "À propos de CAMRA": ["About CAMRA", "Acerca de CAMRA", "Über CAMRA", "Sobre o CAMRA", "Informazioni su CAMRA", "关于 CAMRA", "О CAMRA"],
    "Espace client camra.fr": ["camra.fr customer area", "Área de cliente camra.fr", "camra.fr Kundenbereich", "Área do cliente camra.fr", "Area clienti camra.fr", "camra.fr 客户中心", "Личный кабинет camra.fr"],
    "Acheter des tokens": ["Buy tokens", "Comprar tokens", "Tokens kaufen", "Comprar tokens", "Acquista token", "购买 tokens", "Купить токены"],
    "Mes clés API": ["My API keys", "Mis claves API", "Meine API-Schlüssel", "Minhas chaves API", "Le mie chiavi API", "我的 API 密钥", "Мои API-ключи"],
    "Consommation": ["Usage", "Consumo", "Verbrauch", "Consumo", "Consumo", "用量", "Расход"],
    "Portefeuille": ["Wallet", "Cartera", "Wallet", "Carteira", "Portafoglio", "钱包", "Кошелёк"],
    "Support": ["Support", "Soporte", "Support", "Suporte", "Supporto", "支持", "Поддержка"],
    // settings nav
    "← Retour à l'app": ["← Back to app", "← Volver a la app", "← Zurück zur App", "← Voltar ao app", "← Torna all'app", "← 返回应用", "← Назад"],
    "Préférences": ["Preferences", "Preferencias", "Einstellungen", "Preferências", "Preferenze", "偏好", "Предпочтения"],
    "Apparence": ["Appearance", "Apariencia", "Darstellung", "Aparência", "Aspetto", "外观", "Оформление"],
    "Notifications": ["Notifications", "Notificaciones", "Benachrichtigungen", "Notificações", "Notifiche", "通知", "Уведомления"],
    "Raccourcis": ["Shortcuts", "Atajos", "Tastenkürzel", "Atalhos", "Scorciatoie", "快捷键", "Сочетания клавиш"],
    "Extensions": ["Extensions", "Extensiones", "Erweiterungen", "Extensões", "Estensioni", "扩展", "Расширения"],
    "Serveur": ["Server", "Servidor", "Server", "Servidor", "Server", "服务器", "Сервер"],
    "Contexte": ["Context", "Contexto", "Kontext", "Contexto", "Contesto", "上下文", "Контекст"],
    "À propos": ["About", "Acerca de", "Über", "Sobre", "Informazioni", "关于", "О программе"],
    "Général": ["General", "General", "Allgemein", "Geral", "Generale", "常规", "Общие"],
    "Langue": ["Language", "Idioma", "Sprache", "Idioma", "Lingua", "语言", "Язык"],
    "Langue de l'interface": ["Interface language", "Idioma de la interfaz", "Sprache der Oberfläche", "Idioma da interface", "Lingua dell'interfaccia", "界面语言", "Язык интерфейса"],
    "Nouvelles conversations": ["New conversations", "Nuevas conversaciones", "Neue Unterhaltungen", "Novas conversas", "Nuove conversazioni", "新对话", "Новые диалоги"],
    "Fil de discussion": ["Conversation thread", "Hilo", "Verlauf", "Conversa", "Conversazione", "对话流", "Лента диалога"],
    "Fenêtre et système": ["Window & system", "Ventana y sistema", "Fenster & System", "Janela e sistema", "Finestra e sistema", "窗口与系统", "Окно и система"],
    "Mode": ["Mode", "Modo", "Modus", "Modo", "Modalità", "模式", "Режим"],
    "Couleur d'accent": ["Accent color", "Color de acento", "Akzentfarbe", "Cor de destaque", "Colore di accento", "强调色", "Цвет акцента"],
    "Fond animé": ["Animated background", "Fondo animado", "Animierter Hintergrund", "Fundo animado", "Sfondo animato", "动态背景", "Анимированный фон"],
    "Polices": ["Fonts", "Fuentes", "Schriftarten", "Fontes", "Caratteri", "字体", "Шрифты"],
    "Solde": ["Balance", "Saldo", "Guthaben", "Saldo", "Saldo", "余额", "Баланс"],
    "Outils connectés": ["Connected tools", "Herramientas conectadas", "Verbundene Tools", "Ferramentas conectadas", "Strumenti collegati", "已连接工具", "Подключённые инструменты"],
    "Clé API manuelle": ["Manual API key", "Clave API manual", "Manueller API-Schlüssel", "Chave API manual", "Chiave API manuale", "手动 API 密钥", "API-ключ вручную"],
    "Clé API": ["API key", "Clave API", "API-Schlüssel", "Chave API", "Chiave API", "API 密钥", "API-ключ"],
    "Configurer": ["Set up", "Configurar", "Einrichten", "Configurar", "Configura", "配置", "Настроить"],
    "Réappliquer": ["Reapply", "Volver a aplicar", "Erneut anwenden", "Reaplicar", "Riapplica", "重新应用", "Применить снова"],
    "Retirer": ["Remove", "Quitar", "Entfernen", "Remover", "Rimuovi", "移除", "Убрать"],
    "Aperçu": ["Preview", "Vista previa", "Vorschau", "Pré-visualizar", "Anteprima", "预览", "Просмотр"],
    "configuré": ["configured", "configurado", "eingerichtet", "configurado", "configurato", "已配置", "настроено"],
    "installé": ["installed", "instalado", "installiert", "instalado", "installato", "已安装", "установлено"],
    "non installé": ["not installed", "no instalado", "nicht installiert", "não instalado", "non installato", "未安装", "не установлено"],
    "connecté": ["connected", "conectado", "verbunden", "conectado", "connesso", "已连接", "подключено"],
    "non connecté": ["not connected", "no conectado", "nicht verbunden", "não conectado", "non connesso", "未连接", "не подключено"],
    "Se connecter": ["Sign in", "Iniciar sesión", "Anmelden", "Entrar", "Accedi", "登录", "Войти"],
    "Se connecter avec camra.fr": ["Sign in with camra.fr", "Iniciar sesión con camra.fr", "Mit camra.fr anmelden", "Entrar com camra.fr", "Accedi con camra.fr", "使用 camra.fr 登录", "Войти через camra.fr"],
    "Délier": ["Unlink", "Desvincular", "Trennen", "Desvincular", "Scollega", "解除绑定", "Отвязать"],
    "Recharger ↗": ["Top up ↗", "Recargar ↗", "Aufladen ↗", "Recarregar ↗", "Ricarica ↗", "充值 ↗", "Пополнить ↗"],
    "tokens restants": ["tokens left", "tokens restantes", "Tokens übrig", "tokens restantes", "token rimanenti", "剩余 tokens", "токенов осталось"],
    "Actualiser": ["Refresh", "Actualizar", "Aktualisieren", "Atualizar", "Aggiorna", "刷新", "Обновить"],
    "Actualiser la liste": ["Refresh list", "Actualizar lista", "Liste aktualisieren", "Atualizar lista", "Aggiorna elenco", "刷新列表", "Обновить список"],
    "Tout afficher": ["Show all", "Mostrar todo", "Alle anzeigen", "Mostrar tudo", "Mostra tutto", "全部显示", "Показать все"],
    "Gérer": ["Manage", "Gestionar", "Verwalten", "Gerenciar", "Gestisci", "管理", "Управлять"],
    "Voir": ["View", "Ver", "Ansehen", "Ver", "Vedi", "查看", "Смотреть"],
    "Ouvrir": ["Open", "Abrir", "Öffnen", "Abrir", "Apri", "打开", "Открыть"],
    "Ouvrir le dossier": ["Open folder", "Abrir carpeta", "Ordner öffnen", "Abrir pasta", "Apri cartella", "打开文件夹", "Открыть папку"],
    "Installer": ["Install", "Instalar", "Installieren", "Instalar", "Installa", "安装", "Установить"],
    "Version": ["Version", "Versión", "Version", "Versão", "Versione", "版本", "Версия"],
    "Tester la connexion": ["Test connection", "Probar conexión", "Verbindung testen", "Testar conexão", "Prova connessione", "测试连接", "Проверить соединение"],
    "URL de l'API": ["API URL", "URL de la API", "API-URL", "URL da API", "URL dell'API", "API 地址", "URL API"],
    "Adresse du site": ["Website address", "Dirección del sitio", "Website-Adresse", "Endereço do site", "Indirizzo del sito", "网站地址", "Адрес сайта"],
    "État": ["Status", "Estado", "Status", "Status", "Stato", "状态", "Статус"],
    "Tout rétablir": ["Reset all", "Restablecer todo", "Alle zurücksetzen", "Redefinir tudo", "Ripristina tutto", "全部重置", "Сбросить всё"],
    "Toujours actifs": ["Always active", "Siempre activos", "Immer aktiv", "Sempre ativos", "Sempre attivi", "始终有效", "Всегда активны"],
    "Dans le champ de saisie": ["In the input box", "En el campo de texto", "Im Eingabefeld", "No campo de texto", "Nel campo di testo", "在输入框中", "В поле ввода"],
    "Envoyer": ["Send", "Enviar", "Senden", "Enviar", "Invia", "发送", "Отправить"],
    "Nouvelle ligne": ["New line", "Nueva línea", "Neue Zeile", "Nova linha", "Nuova riga", "换行", "Новая строка"],
    "Arrêter la réponse": ["Stop the response", "Detener la respuesta", "Antwort stoppen", "Parar a resposta", "Ferma la risposta", "停止回答", "Остановить ответ"],
    // extensions
    "Skills": ["Skills", "Skills", "Skills", "Skills", "Skill", "技能", "Навыки"],
    "Outils": ["Tools", "Herramientas", "Tools", "Ferramentas", "Strumenti", "工具", "Инструменты"],
    "Serveurs MCP": ["MCP servers", "Servidores MCP", "MCP-Server", "Servidores MCP", "Server MCP", "MCP 服务器", "MCP-серверы"],
    "+ Nouveau skill": ["+ New skill", "+ Nuevo skill", "+ Neuer Skill", "+ Novo skill", "+ Nuova skill", "+ 新技能", "+ Новый навык"],
    "Utiliser": ["Use", "Usar", "Verwenden", "Usar", "Usa", "使用", "Использовать"],
    "Modifier": ["Edit", "Editar", "Bearbeiten", "Editar", "Modifica", "编辑", "Изменить"],
    "Personnaliser": ["Customize", "Personalizar", "Anpassen", "Personalizar", "Personalizza", "自定义", "Настроить"],
    "intégré": ["built-in", "integrado", "integriert", "integrado", "integrato", "内置", "встроенный"],
    "perso": ["custom", "personal", "eigen", "pessoal", "personale", "自定义", "свой"],
    "Voir les instructions": ["Show instructions", "Ver instrucciones", "Anweisungen anzeigen", "Ver instruções", "Mostra istruzioni", "查看指令", "Показать инструкции"],
    "Redémarrer": ["Restart", "Reiniciar", "Neu starten", "Reiniciar", "Riavvia", "重启", "Перезапустить"],
    "Journal": ["Log", "Registro", "Protokoll", "Log", "Log", "日志", "Журнал"],
    "+ Ajouter un serveur MCP": ["+ Add MCP server", "+ Añadir servidor MCP", "+ MCP-Server hinzufügen", "+ Adicionar servidor MCP", "+ Aggiungi server MCP", "+ 添加 MCP 服务器", "+ Добавить MCP-сервер"],
    "Outils de l'agent": ["Agent tools", "Herramientas del agente", "Agent-Tools", "Ferramentas do agente", "Strumenti dell'agente", "智能体工具", "Инструменты агента"],
    // panels / terminal / status
    "Changer de dossier": ["Change folder", "Cambiar carpeta", "Ordner wechseln", "Mudar pasta", "Cambia cartella", "切换文件夹", "Сменить папку"],
    "Ouvrir Windows Terminal": ["Open Windows Terminal", "Abrir Windows Terminal", "Windows Terminal öffnen", "Abrir Windows Terminal", "Apri Windows Terminal", "打开 Windows Terminal", "Открыть Windows Terminal"],
    "Effacer": ["Clear", "Borrar", "Leeren", "Limpar", "Pulisci", "清除", "Очистить"],
    "Commande PowerShell": ["PowerShell command", "Comando PowerShell", "PowerShell-Befehl", "Comando PowerShell", "Comando PowerShell", "PowerShell 命令", "Команда PowerShell"],
    "Annuler à partir d'ici": ["Undo from here", "Deshacer desde aquí", "Ab hier rückgängig", "Desfazer a partir daqui", "Annulla da qui", "从此处撤销", "Отменить начиная отсюда"],
    "Arrêter": ["Stop", "Detener", "Stoppen", "Parar", "Ferma", "停止", "Остановить"],
    "Autoriser": ["Allow", "Permitir", "Erlauben", "Permitir", "Consenti", "允许", "Разрешить"],
    "Refuser": ["Deny", "Rechazar", "Ablehnen", "Recusar", "Rifiuta", "拒绝", "Отклонить"],
    "Attend ton autorisation": ["Waiting for your approval", "Esperando tu permiso", "Wartet auf Freigabe", "Aguardando sua permissão", "In attesa di autorizzazione", "等待你的授权", "Ждёт разрешения"],
    "En cours": ["Running", "En curso", "Läuft", "Em andamento", "In corso", "进行中", "Выполняется"],
    "Non lues": ["Unread", "No leídas", "Ungelesen", "Não lidas", "Non lette", "未读", "Непрочитанные"],
    "Copié ✓": ["Copied ✓", "Copiado ✓", "Kopiert ✓", "Copiado ✓", "Copiato ✓", "已复制 ✓", "Скопировано ✓"],
    // welcome
    "Bienvenue sur CAMRA": ["Welcome to CAMRA", "Bienvenido a CAMRA", "Willkommen bei CAMRA", "Bem-vindo ao CAMRA", "Benvenuto in CAMRA", "欢迎使用 CAMRA", "Добро пожаловать в CAMRA"],
    "Coller une clé API": ["Paste an API key", "Pegar una clave API", "API-Schlüssel einfügen", "Colar uma chave API", "Incolla una chiave API", "粘贴 API 密钥", "Вставить API-ключ"],
    "Acheter des tokens ↗": ["Buy tokens ↗", "Comprar tokens ↗", "Tokens kaufen ↗", "Comprar tokens ↗", "Acquista token ↗", "购买 tokens ↗", "Купить токены ↗"],
    // longer descriptions (English only, others fall back to English)
    "Disposition, valeurs par défaut et comportement des conversations": "Layout, defaults and conversation behavior",
    "Accepter automatiquement les permissions": "Auto-accept permissions",
    "Correcteur orthographique": "Spell check",
    "Souligne les fautes pendant la saisie": "Underline mistakes while typing",
    "Fermer dans la zone de notification": "Close to system tray",
    "Raccourci global": "Global hotkey",
    "Mises à jour automatiques": "Automatic updates",
    "Installe automatiquement les nouvelles versions à chaque lancement": "Installs new versions automatically at every start",
    "Utilisé pour toute nouvelle conversation": "Used for every new conversation",
    "Largeur du fil": "Thread width",
    "Replier les longs messages": "Collapse long messages",
    "Étroit": "Narrow", "Confortable": "Comfortable", "Large": "Wide",
    "Grille lumineuse": "Glowing grid", "Constellation": "Constellation", "Aucun": "None",
    "Réduire les animations": "Reduce motion", "Comme Windows": "Same as Windows", "Oui": "Yes", "Non": "No",
    "Taille de l'interface": "Interface size", "Réinitialiser": "Reset",
    "Police de l'interface": "Interface font", "Police du code": "Code font",
    "Couleurs, polices et animations": "Colors, fonts and animations",
    "Réponse terminée": "Response finished", "Autorisation demandée": "Permission requested", "Erreur": "Error",
    "Alerte de solde bas": "Low balance alert",
    "Clignoter à la fin d'une réponse": "Flash when a response finishes",
    "Carillon": "Chime", "Bip": "Beep", "Pop": "Pop", "Grave": "Low",
    "Compaction automatique": "Automatic compaction",
    "Préparation en arrière-plan": "Background preparation",
    "Limite de contexte": "Context limit", "Tokens conservés": "Retained tokens", "Réserve de contexte": "Context reserve", "Modèle de résumé": "Summary model",
    "Contexte de conversation": "Conversation context",
    "Gestion automatique des longues conversations": "Automatic handling of long conversations",
    "Modèle de la conversation": "Conversation model",
    "Données locales": "Local data", "Code source": "Source code", "Site": "Website",
    "Adresse de l'API et du site": "API and website address",
    "Valeurs par défaut": "Defaults",
    "Les dossiers dans lesquels l'agent travaille": "Folders the agent works in",
    "Ton compte CAMRA et les outils de code qui peuvent l'utiliser. La clé est chiffrée sur ce PC (Windows DPAPI).": "Your CAMRA account and the coding tools that can use it. The key is encrypted on this PC (Windows DPAPI).",
    "Clique sur un raccourci puis appuie sur la nouvelle combinaison (Échap pour annuler)": "Click a shortcut, then press the new combination (Esc to cancel)",
    "Appuie sur les touches…": "Press keys…",
    "Skills et serveurs MCP": "Skills and MCP servers",
    "Nouveau skill": "New skill", "Modifier le skill": "Edit skill",
    "Nom": "Name", "Description": "Description", "Instructions": "Instructions", "Commande": "Command", "Arguments": "Arguments", "Variables d'environnement": "Environment variables",
    "Ajouter un serveur MCP": "Add MCP server", "Modifier le serveur MCP": "Edit MCP server",
    "Model Context Protocol : branche des outils externes à l'agent.": "Model Context Protocol: plug external tools into the agent.",
    "Des instructions réutilisables. Tape $ dans le champ de saisie pour en insérer un.": "Reusable instructions. Type $ in the input box to insert one.",
    "Fichiers du projet": "Project files",
    "Agent": "Agent", "Chat": "Chat",
    "Agent — fichiers, recherche et shell": "Agent — files, search and shell",
    "Chat — conversation simple": "Chat — simple conversation",
    "Commandes": "Commands", "Commande shell": "Shell command", "Images et fichiers": "Images and files", "Contexte (fichier du projet)": "Context (project file)",
    "Aucun processus": "No processes",
    "L'agent n'a encore modifié aucun fichier dans cette conversation.": "The agent hasn't changed any file in this conversation yet.",
    "Ouvre une conversation pour voir les fichiers modifiés par l'agent.": "Open a conversation to see the files the agent changed.",
    "modifié": "edited", "réécrit": "rewritten", "créé": "created", "Annulée": "Undone",
    "Aucun résultat": "No results", "Aucun modèle": "No models",
    "Rechercher un modèle": "Search models",
    "Rechercher des conversations, commandes…": "Search conversations, commands…",
    "Renommer la conversation": "Rename conversation",
    "Supprimer la conversation ?": "Delete conversation?",
    "Connexion à camra.fr": "Sign in to camra.fr",
    "Rouvrir la page": "Reopen page",
    "En attente de la confirmation…": "Waiting for confirmation…",
    "Espace client": "Customer area",
    "Mes clés ↗": "My keys ↗", "Consommation ↗": "Usage ↗",
    "Détails du compte": "Account details",
    "Chargement…": "Loading…",
    "Lire la suite": "Read more", "Réduire le message": "Collapse",
    "Raisonnement": "Reasoning", "Réflexion…": "Thinking…",
  };
  const PATTERNS = [
    [/^(\d+) conversations?$/, ["$1 conversation(s)", "$1 conversación(es)", "$1 Unterhaltung(en)", "$1 conversa(s)", "$1 conversazione/i", "$1 个对话", "Диалогов: $1"]],
    [/^Contexte (\d+)%$/, ["Context $1%", "Contexto $1%", "Kontext $1%", "Contexto $1%", "Contesto $1%", "上下文 $1%", "Контекст $1%"]],
    [/^(.+) tokens$/, ["$1 tokens", "$1 tokens", "$1 Tokens", "$1 tokens", "$1 token", "$1 tokens", "$1 токенов"]],
    [/^Boîte de réception · (\d+)$/, ["Inbox · $1", "Bandeja de entrada · $1", "Posteingang · $1", "Caixa de entrada · $1", "In arrivo · $1", "收件箱 · $1", "Входящие · $1"]],
    [/^Attend ton autorisation · (\d+)$/, ["Waiting for approval · $1", "Esperando tu autorización · $1", "Wartet auf deine Freigabe · $1", "Aguardando sua autorização · $1", "In attesa della tua autorizzazione · $1", "等待你的授权 · $1", "Ждёт разрешения · $1"]],
    [/^En cours · (\d+)$/, ["Running · $1", "En curso · $1", "Läuft · $1", "Em andamento · $1", "In corso · $1", "进行中 · $1", "Выполняется · $1"]],
    [/^Non lues · (\d+)$/, ["Unread · $1", "No leídas · $1", "Ungelesen · $1", "Não lidas · $1", "Non lette · $1", "未读 · $1", "Непрочитанные · $1"]],
  ];
  /* Keys containing {X} (a value inserted by the code) become patterns. In a translation,
     {X} takes the values in order; {1}, {2}… pick one explicitly. */
  const TPL = [], TK = {};
  /* The template with the most text of its own is tried first: "Téléchargement de la mise à jour… {X} %" also fits a vague
     one such as "{X} sur {X}" or "{X} à {X}", which would translate one word in the middle of the sentence. */
  const letters = key => key.replace(/\{(X|s)\}|[^\p{L}]/gu, "").length;
  const norm = s => s.replace(/\s+/g, " ");
  /* studied: these texts speak of the file being studied, not of this PC: "Windows" stays "Windows" on macOS and Linux. */
  const STUDIED = new Set();
  function add(dict, studied) {
    for (const [k, v] of Object.entries(dict)) {
      const key = norm(k.trim());
      if (studied) STUDIED.add(key);
      if (!key.includes("{X}")) { D[key] = v; continue; }
      TK[key] = v;
      const parts = key.split("{X}").map(x => x.replace(/[.*+?^${}()|[\]\\]/g, "\\$&"));
      TPL.unshift([new RegExp("^" + parts.join("([\\s\\S]*?)") + "$"), v, letters(key)]);
    }
    TPL.sort((a, b) => b[2] - a[2] || b[0].source.length - a[0].source.length);
  }
  /* {s} = "s" and {one|many} = the right form, after the first value (plural when > 1). */
  function fill(fmt, groups) {
    let i = 0;
    const many = Math.abs(parseFloat(groups[0])) > 1;
    return fmt.replace(/\{([^{}|]*)\|([^{}]*)\}/g, (_, one, more) => many ? more : one).replace(/\{s\}/g, many ? "s" : "").replace(/\{(X|\d)\}/g, (_, n) => groups[n === "X" ? i++ : +n - 1] ?? "");
  }
  function pick(e, li) { return typeof e === "string" ? e : (e[li] || e[0]); }
  /* Translate one whole string (null when unknown). */
  function lookup(t) {
    const li = LANGS.indexOf(lang);
    if (li < 0) return null;
    const k = norm(t);
    const e = D[k];
    if (e != null) return pick(e, li);
    for (const [re, v, n] of TPL) {
      const m = k.match(re);
      if (!m || n < 5 && !m.slice(1).every(g => /\d/.test(g))) continue; // "{X} sur {X}", "le {X}"…: numbers and dates only
      return fill(pick(v, li), m.slice(1).map(g => lookup(g) ?? g));
    }
    for (const [re, v] of PATTERNS) if (re.test(k)) return k.replace(re, pick(v, li));
    // "Libellé : détail" (error messages, file names…): translate the known label, keep the rest
    const c = k.match(/^(.+?\s?:)\s+([\s\S]+)$/);
    if (c && D[c[1]] != null) return pick(D[c[1]], li) + " " + (lookup(c[2]) ?? c[2]);
    return null;
  }
  let lang = "fr", obs = null, busy = false;
  const orig = new WeakMap();        // node -> original French text
  const attrOrig = new WeakMap();    // element -> {attr: original}
  /* What this layer wrote last: any other value comes from the app and becomes the original. Comparing with a new
     translation instead would take the text of the previous language for an original when the language changes. */
  const shown = new WeakMap(), attrShown = new WeakMap();
  /* Free text (conversation content, titles typed by the user, paths…) is never translated,
     except default titles written by the app itself. */
  const SKIP = "script,style,textarea,code,pre,.md,.term-out,.diff,.kv,.chat-head .t,.side-item .t,.tab .t,.recent-card,.art-title,.art-card strong,.art-err span,.ed-page,.ed-grid,.ed-bar,.mention-item,.act,.approval pre,.raw,.dict-test,.vo-text,.ch-box,.dv";
  const SAFE = new Set(["Nouvelle conversation", "Tâche programmée"]);

  /* macOS and Linux (desktop/wwwroot/os.js): last word on the app's own texts, in every language, French included.
     Never called on Windows, where nothing below changes. `keys`: shortcuts to pass through it too. */
  let sys = null, sysKeys = null;
  function system(fn, keys) { sys = (k, text, l) => STUDIED.has(k) ? text : fn(k, text, l); sysKeys = keys; }

  function tr(s) {
    if (lang === "fr" && !sys || !s) return s;
    const t = s.trim();
    if (!t) return s;
    let out = lookup(t);
    if (sys) {
      const k = norm(t);
      if (out != null || D[k] != null) out = sys(k, out ?? t, lang);
      else if (sysKeys && sysKeys.test(t)) out = sys(k, t, lang);
    }
    if (out == null) return s;
    return s.replace(t, () => out); // a function: "$&" in a text stays as it is
  }
  /* I18N.f("Il reste {X} tokens.", n): template + values, in the interface language. */
  function f(key, ...vals) {
    const k = norm(key), li = LANGS.indexOf(lang), e = TK[k] ?? D[k];
    const text = lang === "fr" || li < 0 || e == null ? k : pick(e, li);
    return fill(sys ? sys(k, text, lang) : text, vals.map(String));
  }
  const LOCALES = { fr: "fr-FR", en: "en-US", es: "es-ES", de: "de-DE", pt: "pt-BR", it: "it-IT", zh: "zh-CN", ru: "ru-RU" };
  /* For text the code puts in an input or sends (prompts, templates): translated with its line breaks. */
  function t(s) { if (lang === "fr" && !sys || !s) return s; const o = lookup(s.trim()); return sys ? sys(norm(s.trim()), o ?? s, lang) : o == null ? s : o; }
  function skip(el) { return !el || (el.closest && el.closest(SKIP)); }
  function doText(n) {
    if (skip(n.parentElement) && !n.parentElement?.matches("[data-copy]") && // the button of a code block is ours
       !SAFE.has((orig.get(n) ?? n.nodeValue).trim().replace(/^⏰ /, ""))) return;
    let o = orig.get(n);
    if (o == null || (n.nodeValue !== shown.get(n) && n.nodeValue !== o)) { o = n.nodeValue; orig.set(n, o); }
    const v = tr(o);
    shown.set(n, v);
    if (n.nodeValue !== v) n.nodeValue = v;
  }
  const ATTRS = ["placeholder", "title", "aria-label"];
  function doAttrs(el) {
    if (el.nodeType !== 1 || skip(el.parentElement) && el.tagName !== "TEXTAREA" && el.tagName !== "INPUT") return;
    for (const a of ATTRS) {
      if (!el.hasAttribute(a)) continue;
      const m = attrOrig.get(el) || {}, last = attrShown.get(el) || {};
      const cur = el.getAttribute(a);
      if (m[a] == null || (cur !== last[a] && cur !== m[a])) m[a] = cur;
      attrOrig.set(el, m);
      const v = last[a] = tr(m[a]);
      attrShown.set(el, last);
      if (cur !== v) el.setAttribute(a, v);
    }
  }
  function walk(root) {
    if (root.nodeType === 3) return doText(root);
    if (root.nodeType !== 1) return;
    doAttrs(root);
    const tw = document.createTreeWalker(root, NodeFilter.SHOW_TEXT | NodeFilter.SHOW_ELEMENT);
    let n;
    while ((n = tw.nextNode())) n.nodeType === 3 ? doText(n) : doAttrs(n);
  }
  function apply() { busy = true; try { walk(document.body); } finally { busy = false; } }
  function set(l) {
    l = l || "fr";
    if (l === lang && obs) return;
    lang = l;
    document.documentElement.lang = l;
    apply();
    if (!obs) {
      obs = new MutationObserver(muts => {
        if (busy) return;
        busy = true;
        try {
          for (const m of muts) {
            if (m.type === "characterData") doText(m.target);
            else if (m.type === "attributes") doAttrs(m.target);
            else m.addedNodes.forEach(walk);
          }
        } finally { busy = false; }
      });
      obs.observe(document.body, { childList: true, subtree: true, characterData: true, attributes: true, attributeFilter: ATTRS });
    }
  }
  return { set, tr, t, f, add, system, get lang() { return lang; }, get locale() { return LOCALES[lang] || "fr-FR"; } };
})();
