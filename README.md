# CAMRA Client

Application de bureau Windows pour utiliser l'API IA **CAMRA** (`https://api.camra.fr/v1`, compatible OpenAI) : conversations en onglets, agent capable de lire et modifier les fichiers d'un projet et de lancer des commandes PowerShell, avec les modèles Camra (camra-gpt, camra-arion, camra-beast). Depuis le 15/12/2026, l'app ne propose plus que ces trois modèles : une ancienne conversation, tâche ou config Claude Code sur un autre modèle passe à camra-gpt.

![icône](src/wwwroot/icon.png)

## Télécharger

https://camra.fr/download/CamraClient.exe : un seul exécutable autonome (Windows 10/11 x64). Aucune installation de .NET n'est nécessaire. Il utilise le runtime **WebView2** de Microsoft, déjà présent sur Windows 11 (sinon : https://go.microsoft.com/fwlink/p/?LinkId=2124703).

Au premier lancement, clique **Se connecter avec camra.fr** : le navigateur s'ouvre, tu valides avec ton compte et l'app récupère ta clé API toute seule. Tu peux aussi coller une clé à la main dans **Réglages → Compte & clé API**.

## Fonctionnalités

- **Onglets de conversations**, historique groupé par date (Ctrl+B), recherche (Ctrl+K), renommer, épingler, archiver, supprimer.
- **Sélecteur de modèle** avec recherche, modèles récents et multiplicateur de consommation (×) de chaque modèle.
- **Mode Agent** : outils `list_dir`, `read_file`, `search`, `write_file`, `edit_file`, `run_command` (PowerShell) dans le dossier du projet choisi. Chaque écriture ou commande demande ton autorisation (Autoriser / Toujours pour cet outil / Refuser), sauf si « Accepter automatiquement les permissions » est activé.
- **Mode Chat** : conversation simple, sans outils.
- **Effort de raisonnement** (Rapide / Équilibré / Approfondi) pour les modèles qui le gèrent ; le raisonnement s'affiche s'il est streamé.
- **Streaming** des réponses, rendu Markdown (code coloré avec bouton Copier, tableaux, listes).
- **Pièces jointes** : images (coller, glisser-déposer, Ctrl+U) et fichiers texte.
- **Commandes** dans le champ de saisie : `/new`, `/clear`, `/compact`, `/model`, `/agent`, `/chat`, `/instructions`, `/cwd`, `/rename`, `/settings`, `/account`, `/help`, et `!commande` pour lancer une commande PowerShell dont la sortie est ajoutée au contexte.
- **Compaction automatique** : quand la conversation approche de la limite de contexte, un checkpoint (résumé) est créé. Les messages d'origine restent visibles. Limite, réserve, budget conservé et modèle de résumé sont réglables.
- **Liaison avec camra.fr** : connexion par code (comme une TV), liens directs vers l'espace client (acheter des tokens, clés, consommation, portefeuille, support), bouton « Acheter des tokens » quand le solde est épuisé (erreur 429). Spécification côté site : [docs/SITE_INTEGRATION.md](docs/SITE_INTEGRATION.md).
- **Solde** du compte affiché en haut (via `GET /v1/account`).
- **Instructions personnalisées**, couleur d'accent, fond animé, polices, zoom, largeur du fil.

### Premier lancement et thèmes (prochaine version)

- **Premier lancement guidé** (`first-run.js`, `Welcome.cs`) : compte ou clé, dossier (ou un dossier d'essai vide dans Documents), puis un premier essai prêt à lancer. Le guide reprend où il s'est arrêté (`firstRun` dans les réglages). À revoir dans Réglages → À propos.
- **Thèmes** (`themes.css`, `themes.js`) : Camra, Noir profond, Bleu nuit, Forêt, Café, Clair, Sable, ou comme Windows, et une couleur d'accent libre, ajustée si elle est illisible. Dans une feuille de style, utiliser les variables (`--bg`, `--panel`, `--surface`, `--code`, `--text`…) et jamais une couleur écrite en dur : elle serait fausse dans un thème clair. Test : `node --test tests/themes/themes.test.js`.

### Nouveautés v0.2

- **Barre de menus** (logo en haut à gauche) : Fichier, Édition, Affichage, Aller à, Fenêtre, Aide.
- **Skills** (bouton en haut à droite, Ctrl+Shift+K) : blocs d'instructions réutilisables, insérés avec `$nom` (autocomplétion). 5 skills intégrés (`$review`, `$tests`, `$explain`, `$commit`, `$fix`), modifiables.
- **Serveurs MCP** (stdio) : leurs outils deviennent disponibles pour l'agent, avec autorisation à chaque appel. État, journal, redémarrage.
- **Menu Extensions** (bouton de la barre du haut, v0.9) : MCP (interrupteur par serveur), Plugins (catalogue), Skills. « Ajouter un serveur avec CAMRA » ouvre une conversation Agent avec la demande de configuration déjà collée. Les serveurs sont dans `%USERPROFILE%\.config\camra\mcp.json` (format `mcpServers` standard, relu automatiquement) ; l'activation reste dans l'app, jamais dans le fichier.
- **Hooks** (Extensions > Hooks, `/hooks`) : une commande à toi, lancée avant une action de l'agent (elle peut la refuser), après, ou quand il a fini. Elle lit `CAMRA_TOOL`, `CAMRA_FILE`, `CAMRA_DETAIL` et `CAMRA_PROJECT` dans son environnement. Les hooks sont dans les réglages de l'app seulement : ouvrir un projet n'en ajoute jamais.
- **Fichiers modifiés** (barre latérale, `/fichiers`, `src/FileHistory.cs`) : tous les fichiers créés, modifiés ou déplacés par l'agent, tous projets réunis, avec recherche, comparaison et retour à la conversation. La liste vient des modifications déjà gardées par conversation (`src/Changes.cs`) : rien de plus n'est enregistré, rien n'y vient d'une conversation privée, et les fichiers touchés par une commande n'y sont pas.
- **Objectif** (`/goal`, `src/Goal.cs`) : l'agent travaille seul jusqu'à ce que l'objectif soit atteint, ou qu'il ait besoin de l'utilisateur. Pause, reprise, et pause automatique après 30, 60 ou 120 appels au modèle. Le coût au plus est affiché avant de lancer.
- **Équipe** (`/swarm`, `src/Swarm.cs`) : un coordinateur découpe la tâche, deux agents la font en même temps dans leurs copies git, CAMRA réunit leur travail, un vérificateur relit tout (deux fois au plus). Le projet ne change que quand l'utilisateur fusionne.
- **Tâches** (`/todo`) : la liste de tâches de la conversation, modifiable à la main ; `/todo texte` en ajoute une.
- **Autorisations MCP par projet** (Extensions > MCP, `src/McpRules.cs`) : un outil, ou tous les outils actuels d'un serveur, autorisés pour de bon dans un dossier, et retirables à tout moment. Jamais pour une demande venue de camra.fr ni pour le plugin d'une autre personne.
- **Plugins** (Extensions > Plugins, `/plugins`) : commandes, skills, agents en lecture seule, serveurs MCP et hooks installés ensemble depuis GitHub ou un dossier, ou créés dans l'app, après un écran qui montre chaque commande. Le plugin d'une autre personne demande l'accord à chaque action. Format : [docs/PLUGINS.md](docs/PLUGINS.md).
- **Analyse REA** (v0.10, Extensions > MCP) : moteur local de rétro-ingénierie [REA](https://github.com/morluto/rea) branché comme serveur MCP `rea`. « Installer REA » télécharge `rea-agents` 7.1.0 dans `%LOCALAPPDATA%\CamraClient\rea` (avec un Node 24 privé, vérifié par SHA-256, si celui du PC manque ou a moins de 22.23.4 / 24.22.1) et écrit l'entrée `rea` dans mcp.json avec des chemins absolus (pas de npx). Modes : Off, Auto (catalogue réduit `REA_MCP_TOOL_CATALOG_PROFILE=hot-cold`, le modèle charge les outils avec `discover_tools`) et Manuel (catégories cochées, `REA_MCP_TOOL_FAMILIES`). Le client relit la liste d'outils quand un serveur envoie `notifications/tools/list_changed`.
- **Autocomplétion `@fichier`** : cherche dans le projet et joint le contenu du fichier au message.
- **Panneau Fichiers & modifications** (Ctrl+Alt+B) : chaque fichier écrit ou modifié par l'agent, avec diff ligne à ligne et **« Annuler à partir d'ici »** (restaure l'état d'avant).
- **Retour arrière** : sous chaque réponse qui a modifié des fichiers, **« Annuler les modifications »** les remet tous comme avant, et **« Rétablir »** revient dessus tant que l'agent n'a rien modifié d'autre. L'agent en est informé. Un fichier changé entre-temps est signalé avant d'être remplacé. Les commandes lancées par l'agent ne sont pas annulées.
- **Terminal** intégré en bas (Ctrl+\`), historique des commandes, `cd`, bouton Windows Terminal.
- **Barre d'état** : conversations en cours / en attente, processus en arrière-plan, coût estimé de la conversation, contexte utilisé, modèle actif.
- **Activité en arrière-plan** : les commandes qui tournent s'affichent au-dessus du champ de saisie, avec bouton Arrêter.
- **Préparation en arrière-plan** : le prochain checkpoint est préparé à 70 % du contexte pour une compaction instantanée.
- **Sélecteur d'effort** à côté du modèle (Par défaut / Rapide / Équilibré / Approfondi).
- **Disposition « Boîte de réception »** : conversations rangées par état (attend ton autorisation, en cours, non lues).
- **Fournisseurs & compte** : configuration en un clic de **Claude Code**, **Codex CLI** et des variables `OPENAI_BASE_URL` / `OPENAI_API_KEY` (Cursor, scripts, SDK) avec ta clé CAMRA. Aperçu avant écriture, sauvegarde automatique, bouton Retirer.
- **Notifications** Windows et sons (fin de réponse, autorisation, erreur), **alerte de solde bas**.
- **Raccourcis modifiables** (Réglages → Raccourcis).
- **8 langues** : français, anglais, espagnol, allemand, portugais, italien, chinois, russe.
- **Export Markdown** d'une conversation (Ctrl+Shift+E).
- **Zone de notification** : fermer dans la barre des tâches, raccourci global (Ctrl+Alt+Espace par défaut, modifiable).
- **Mises à jour automatiques** depuis camra.fr (`https://camra.fr/download/version.json`, vérification SHA-256), GitHub en secours.
- **Dictée vocale hors ligne** avec Whisper (whisper.cpp) : le modèle (60 à 575 Mo) est téléchargé une fois dans `%LOCALAPPDATA%\CamraClient\whisper`, la reconnaissance Windows sert de secours.
- Pages **Modèles** (masquer des modèles du sélecteur), **Projets**, **Serveur** (test de connexion), **Extensions**.
- La clé API est **chiffrée** avec Windows DPAPI (liée à ta session Windows) et n'est envoyée qu'à l'URL de l'API.

### Nouveautés v0.20

- **Outils de reverse** (Extensions > MCP, sous REA) : Frida, Rizin / radare2, ILSpy, JADX, Apktool, ADB et Wireshark, activables un par un et détectés s'ils sont déjà sur le PC. Rien n'est embarqué dans l'exe : ILSpy et JADX se téléchargent à la demande (SHA-256 fixé), les autres s'installent avec winget dans une fenêtre visible. **Frida** est coupé par défaut. Le client voit le programme visé et le script complet, et donne son accord avant chaque injection, même quand l'agent accepte tout automatiquement ; refusé dans les tâches planifiées et depuis camra.fr. Les programmes protégés par un anti-cheat, les navigateurs, les gestionnaires de mots de passe et la sécurité du système sont refusés. « Observer un programme » montre fichiers, réseau, registre, programmes, bibliothèques ou une fonction, sans appel de modèle. Test réel : `CAMRA_FRIDA_E2E=1`.
- **Mode Reverse** (onglet Reverse de l'accueil, `/reverse`, ou un .exe / .dll déposé dans une conversation) : étudier un programme **sans jamais le lancer**. Rapport (empreintes, signature, protections, sections, imports, exports, chaînes, ressources, .NET), code des fonctions x86, x64 et .NET, comparaison de deux versions fonction par fonction, schéma d'un format ou d'un protocole vérifié sur les vrais octets, projet d'analyse gardé sur le PC, rapport Word ou PDF. Tout est calculé sur le PC, sans tokens ; « Expliquer avec CAMRA » prépare un message que la personne envoie elle-même. L'agent a les mêmes outils (`binary_report`, `binary_read`, `binary_diff`, `analysis_save`), et ce qui vient d'un fichier est traité comme des données, jamais comme des consignes. Format du projet : [docs/ANALYSIS_PROJECT.md](docs/ANALYSIS_PROJECT.md).
- **Fiche malware** (`/malware`, onglet du mode Reverse) : un fichier suspect est lu sur le PC, jamais lancé ni envoyé. La fiche sépare ce qui est constaté (empreintes, adresses, clés de registre, commandes, avec leur position) de ce qui est supposé (comportements et techniques MITRE ATT&CK v20, avec la force de l'indice et ses preuves). Aucun appel de modèle ; « Synthèse par Camra » prépare un seul message, à relire avant l'envoi. La fiche peut rejoindre le projet d'analyse.
- **Règles YARA et Sigma** (`/regles`, bouton « Tester la règle » sous une règle écrite par Camra) : on choisit des fichiers à détecter et des fichiers sains, l'essai montre ce qui manque et les fausses alertes. YARA : moteur officiel YARA-X en WebAssembly (`yara-x.js`, `yara-x.wasm`, paquet npm `@virustotal/yara-x` 1.25.0, BSD-3), dans un worker arrêté après 30 secondes. Sigma : journaux JSON, JSONL, CSV, XML, texte, et .evtx sur Windows ; les conditions avec `| count()` ne sont pas prises en charge.
- **Crashs** (`/crash`, ou un `.dmp` déposé dans le champ de saisie) : écran bleu ou programme planté, lu sur le PC (`src/Dump.cs`, `src/CrashCauses.cs`), avec la cause probable, un degré de confiance et quoi faire. Gratuit, rien n'est envoyé. Copier les écrans bleus de `C:\Windows\Minidump` passe par la demande d'accord de Windows. « Analyser avec WinDbg » utilise `cdb.exe` de Microsoft s'il est installé, et télécharge les symboles chez Microsoft.
- **Débogueur** (`/debogueur`) : lit les registres, la pile et le code d'un programme déjà arrêté dans x64dbg, WinDbg ou Visual Studio. `cdb.exe` s'y attache en lecture (`-pv`), et seules les commandes de lecture d'une liste fermée sont acceptées (`src/Debugger.cs`).
- **Drivers** (`/driver`) : compile avec Visual Studio et le WDK, explique les erreurs, vérifie le `.inf` et relit les points sensibles (`src/DriverKit.cs`). Les commandes de Driver Verifier sont affichées à copier, jamais lancées. L'app ne charge et ne signe aucun driver.
- **Envoi au modèle, crashs et drivers** : seul le texte affiché, modifiable, part au modèle, jamais le fichier. Les noms d'utilisateur et de PC, les e-mails et les clés reconnues en sont retirés. L'outil `windows_debug` de l'agent demande l'accord à chaque fois ; il n'est pas proposé au pilotage à distance ni aux tâches qui agissent seules.
- **Exercices de reverse et coach CTF** : « Exercices de reverse ↗ » (Skills et menu Espace client) ouvre camra.fr/exercices ; le skill officiel `$coach-ctf` donne des indices à ouvrir un par un, la solution en dernier.
- **Reproduire un bug** (`/bug`, `src/Guided.cs`) : l'agent écrit un test, CAMRA vérifie qu'il échoue bien à cause du bug (3 essais), et seulement alors le programme se déverrouille. Le même test doit ensuite passer (3 corrections au plus), puis ceux du projet. Le test qui prouve le bug est verrouillé.
- **Traduire du code** (`/traduire`, `src/Guided.cs`) : par exemple de C++ vers Rust. CAMRA lance l'original et la traduction sur les mêmes cas (8 au moins) et compare réponses et codes de sortie, 5 comparaisons en échec au plus. L'original n'est pas modifiable par l'agent. Pour ces deux parcours, le coût estimé et le solde s'affichent avant de lancer, et le nombre d'appels au modèle est plafonné (30 et 40).
- **Audit de sécurité** (`/securite`, `src/Audit.cs`) : une première analyse sur le PC, sans tokens, repère les secrets écrits dans le code et les endroits à risque. L'audit par le modèle est facultatif, tient en un seul appel et montre son prix avant de partir. Il rend un rapport et des correctifs à cocher, appliqués sans nouvel appel, avec les tests du projet avant et après. Les secrets sont masqués avant l'envoi.
- **Dépendances vulnérables** (`/dependances`, `src/Deps.cs` et `src/Vulns.cs`) : les paquets du projet sont comparés à la base publique osv.dev, sans modèle. CAMRA montre les commandes, puis met à jour, teste et peut tout annuler. npm, pnpm, yarn, bun, pip, Poetry, uv, Pipenv, Cargo, Go, Composer, Bundler, Maven et NuGet.

### Nouveautés v0.19

- **Fichiers Word, Excel, PowerPoint et PDF** : dans le chat, un artifact `docx`, `xlsx`, `pptx` ou `pdf` s'ouvre à droite avec un aperçu et se télécharge. En mode Agent, `create_document` l'écrit dans le projet (autorisation demandée, annulable).
- **Analyse de tableaux** : un CSV ou un classeur joint donne un résumé avec des totaux exacts, puis des graphiques calculés sur toutes les lignes (bouton Tableau, Image, Excel). `analyze_data` fait la même chose sur un fichier du projet, en lecture seule.
- Le modèle n'écrit que du texte : aucun code n'est exécuté, tout est fait dans la page. `tables.js`, `charts.js`, `office.js`, `pdfdoc.js`, `files.js`, `docx.js` et `artifacts.js` sont communs avec camra-web : modifier les deux. `docs.js` et `src/Documents.cs` font le lien avec l'app.
- **Partage en équipe** (offre équipe de camra.fr) : un projet peut être ouvert à l'équipe, pour l'utiliser ou aussi le modifier (Réglages → Projets), et une conversation montrée aux collègues (« Partager la conversation »). Rien n'est partagé par défaut. Chacun garde ses propres conversations ; celle d'un collègue se lit et se continue dans une copie. Un membre retiré de l'équipe perd l'accès tout de suite, mais garde les copies qu'il avait déjà faites.
  - Les consignes d'un collègue et la copie de sa conversation ne sont pas traitées comme les tiennes : pas de mémoire, et une autorisation avant chaque action de l'agent (`Spaces.Foreign`).
- **Mode Travail** (onglet Travail de l'accueil, `/travail`), pour ceux qui ne codent pas : un but, un dossier, et l'agent rend les fichiers finis. Il montre d'abord ses étapes (à valider ou corriger), range sans rien supprimer ni écraser (`organize_files`, annulable) et termine par une carte « Tes fichiers sont prêts » (`deliver_files`). On peut l'autoriser au départ à créer et modifier les fichiers de ce dossier ; une commande demande toujours l'accord.
- **Utiliser les logiciels du PC** (`pc_apps`, `pc_open`, `pc_read`, `pc_click`, `pc_type`, `pc_key` ; Windows, modes Agent et Travail, désactivé par défaut : Réglages → Préférences) : l'agent lit les fenêtres par l'accessibilité de Windows (du texte, pas de capture d'écran), clique et écrit. Accord par logiciel et par conversation ; envoyer, payer, supprimer ou installer est redemandé à chaque fois. Navigateurs, terminaux et gestionnaires de mots de passe exclus, champs de mot de passe jamais lus ni remplis. Un bandeau reste affiché : **Arrêter** ou `Ctrl+Alt+Échap` stoppe tout. Un logiciel qui n'expose rien à l'accessibilité (jeux, dessin) ne peut pas être piloté.

### Nouveautés v0.18

- **Contrôle du navigateur** (`browser_open`, `browser_read`, `browser_click`, `browser_type`, mode Agent, désactivé par défaut : Réglages → Préférences) : l'agent ouvre des sites, clique et remplit des champs dans une fenêtre à part, avec son propre profil. Il n'a pas accès à ton navigateur ni à tes comptes ; pour un site avec connexion, connecte-toi toi-même dans cette fenêtre.
  - Chaque nouveau site demande ton accord, pour la conversation en cours. Un clic ou une saisie aussi, sauf si tu fais confiance au site ; payer, envoyer ou supprimer est redemandé à chaque fois (reconnu aux mots du bouton : une aide, pas une garantie). « Accepter automatiquement » ne compte que pour un site local (`localhost`).
  - L'agent ne lit ni n'écrit les mots de passe, cartes bancaires et codes, n'envoie pas de fichier, ne télécharge rien, et ne suit pas un lien vers un autre site sans ton accord.
  - Une page peut contenir des instructions pièges : une fois un site public lu, « Accepter automatiquement » ne couvre plus les commandes, les fichiers, les outils MCP ni `web_fetch` dans cette conversation.
- **Dossiers, épingles et favoris** (clic droit sur une conversation) : ceux du compte, les mêmes que dans CAMRA Web. Sans compte, seule l'épingle marche.
- **Recherche dans les messages** (historique et Ctrl+K) : sur le PC, sans tenir compte des accents ni des majuscules. Un clic ouvre la conversation au bon message.
- **Importer de ChatGPT ou Claude** (menu Fichier, ou `/importer`) : à partir du fichier d'export de ces services, lu sur le PC. Dates gardées, rien en double, sans les images.
- **Branches** : « Modifier dans une branche » sur un message, « Repartir d'ici » sur une réponse. La conversation d'origine ne change pas, les fichiers du projet non plus.
- **Export PDF et Word**, en plus de Markdown et de la page web. Le PDF est fait par WebView2, le Word par `docx.js`, le même fichier que dans camra-web : modifier les deux.
- **Comparer des modèles** : « Continuer avec ce modèle » garde la question et la réponse, sans la redemander ni la payer à nouveau.
- **Conversation vocale** (bouton onde du champ de saisie, ou Ctrl+Shift+Y) : tu parles, le message part après un silence, Camra répond à voix haute, puis t'écoute de nouveau. L'écoute est celle de la dictée (Whisper sur le PC, puis Windows), la voix est une de celles installées dans Windows : rien à payer. Voix et vitesse au choix dans la barre. Le code n'est pas lu, et les autorisations de l'agent se donnent toujours à l'écran. `src/wwwroot/voice.js` est commun avec CAMRA Web, `app13.js` fait le lien avec l'app.

### Nouveautés v0.17

- **Artifacts** : une page, une mini-app ou un dessin écrit par le modèle (bloc ```` ```artifact ````) s'ouvre dans le panneau de droite, avec versions, code, téléchargement et demande de correction. Le code tourne dans `artifact.html`, un cadre isolé sans réseau ni accès à l'app. `artifacts.js` et `artifact.html` sont les mêmes que dans camra-web : modifier les deux.
- **Artifacts qui utilisent l'IA** : `camra.ask(…)` dans un artifact demande d'abord l'accord (20 questions à la fois), puis passe par `Artifacts.Ask` avec la clé de l'app, sans outil ni mémoire. Son `localStorage` est gardé sur le compte (`/api/artifacts/data`), ou sur ce PC sans compte.
- **Documents modifiables** : « Modifier » dans un artifact Word, PDF, PowerPoint ou Excel (`artifact-edit.js`, `artifact-calc.js`, communs avec camra-web). La version modifiée est un message `[Modifié à la main]` suivi du bloc complet (`Artifacts.Manual`, même format que camra-api).
- **Bibliothèque** : tous les artifacts, fichiers et images des conversations de ce PC (`Items.cs`, `items.js`), avec les fichiers des projets et assistants du compte.
- **Ouvrir une page web demande l'accord** (`web_fetch`), une fois par site et par conversation : une adresse peut emporter le contenu d'un fichier. Une redirection vers un autre site est rendue à l'agent, qui doit redemander. Les sous-agents cherchent sur le web mais n'ouvrent plus de page. « Accepter automatiquement » et les tâches programmées réglées pour agir seules ne demandent toujours rien.
- **Réponse interrompue gardée** : le texte reçu avant Arrêter ou une coupure réseau reste dans la conversation.
- **Pilotage** : seules les conversations du dossier de pilotage (et les chats synchronisés) sont envoyées à camra.fr.

### Nouveautés v0.16

- **Questions à choix** (`ask_user`, modes Agent et Plan) : quand un choix te revient, l'agent pose une à quatre questions avec des options, et attend. Tu peux aussi écrire ta propre réponse, ou passer. Répondre depuis camra.fr/app/ marche pour un message envoyé de là-bas. Une tâche programmée qui agit seule ne pose pas de question.
- **Liste de tâches** (`update_tasks`, mode Agent) : pour un travail en plusieurs étapes, l'avancement s'affiche au-dessus du champ de saisie. C'est toujours la liste du dernier appel dans la conversation (`src/Ask.cs`), sans stockage à part.
- Une demande d'autorisation arrivée pendant que tu regardais une autre conversation réapparaît quand tu ouvres la sienne.

### Nouveautés v0.15

- **PDF, Word, Excel, PowerPoint** : joints à un message ou lus par l'agent (`read_file`), le texte est extrait sur le PC (`src/DocText.cs`). Un PDF scanné ou protégé par mot de passe est signalé.
- **Mémoire entre conversations** : l'agent retient et oublie des informations (`remember`, `forget`), les mêmes que dans CAMRA Web. Réglages → Mémoire pour tout voir, corriger, supprimer ou couper.
- **Skills automatiques** : le modèle reçoit seulement le nom et la description des skills, et charge le bon avec `use_skill` sans qu'on tape `$nom`.
- **Carte du projet** (`project_map`, `src/ProjectMap.cs`) : sur un projet d'au moins 20 fichiers de code, l'agent reçoit un court extrait des fichiers principaux et de ce qu'ils définissent, puis demande le plan d'un fichier ou l'endroit où un symbole est défini et utilisé, au lieu de lire des fichiers entiers. Faite sur le PC, en mémoire, sans envoi à part ; respecte `.gitignore`. Réglages → Préférences pour la couper.
- **Recherche approfondie** (`/recherche` ou bouton +) : un rapport long avec ses sources à partir d'une question. L'app lit 10 ou 20 pages elle-même et n'appelle le modèle que 2 ou 3 fois ; le coût estimé est affiché avant de lancer. Même fonctionnement que Camra Web.
- **Sous-agents** (`run_subagent`) : l'agent confie des recherches à des sous-agents en lecture seule (4 en même temps au plus) et ne garde que leur résumé.
- **Serveurs MCP en ligne** : une entrée `url` (et `headers`) dans mcp.json, connexion au compte dans le navigateur (OAuth avec PKCE, jetons chiffrés par DPAPI). Extensions → Plugins : Notion, Linear, Atlassian, Canva, Gmail, Google Drive, Slack. Gmail, Drive et Slack demandent un identifiant client créé par l'utilisateur chez eux. Modifier ou envoyer quelque chose dans un service en ligne demande toujours l'accord, même avec « Accepter automatiquement » ; une fois un service lu, les commandes et les fichiers de la conversation aussi.
- **Commandes en arrière-plan** : `run_command` avec `background`, puis `command_output` et `stop_command`. Elles s'arrêtent avec l'app.
- **« Toujours autoriser » par commande** (par exemple `npm run *`), limité au dossier du projet et retirable dans Extensions → Outils.

### Nouveautés v0.14

- **Pilotage du PC depuis le téléphone, plus complet** (camra.fr/app/, installable sur l'écran d'accueil) : fichiers du dossier de pilotage, modifications de l'agent et annulation, git (diff, commit, branches), processus, tâches programmées, mise à jour de l'app, photos jointes aux messages, choix du mode et de l'effort. Tout reste limité au dossier de pilotage.
- **Terminal à distance** : interrupteur séparé dans Réglages → Compte → Pilotage depuis le web, désactivé par défaut.

### Nouveautés v0.4

- **Synchronisation des conversations** avec le compte camra.fr : connecte-toi avec ton compte sur chaque PC et retrouve toutes tes conversations (créées, continuées ou supprimées). Depuis un Mac, Linux ou un téléphone, elles sont lisibles sur camra.fr (« Mes conversations »). Toutes les 45 s, après chaque réponse, au retour sur la fenêtre, ou via `/sync` et la barre d'état. Réglages → Fournisseurs & compte → Synchronisation. Les conversations d'un autre compte utilisé sur le même PC ne sont jamais envoyées.

### Nouveautés v0.3

- **Dictée vocale** : bouton micro dans le champ de saisie, ou maintenir **Ctrl+Shift+Espace** pendant qu'on parle (appui court = marche/arrêt, Échap = annuler). Transcription par Whisper sur le PC (voir v0.2), avec repli automatique sur la reconnaissance vocale de Windows (hors ligne). Le moteur « API » a été retiré en v0.11.1 (le fournisseur n'a pas de `/audio/transcriptions`). Réglages → Dictée vocale (micro, transcription en direct, moteur, modèle, langue, envoi automatique, test du micro).
- **Dictée en direct + choix du micro (v0.13.0)** : les mots s'affichent dans le champ pendant qu'on parle (passe rapide de Whisper toutes les ~0,6 s, puis phrase recorrigée en précision complète à chaque pause). Le micro se choisit dans Réglages → Dictée vocale ou par clic droit sur le bouton micro, même en pleine dictée ; s'il est débranché, l'app repasse sur le micro par défaut de Windows.
- **Dictée peaufinée (v0.14.1)** : bandeau d'enregistrement dans le champ (onde en direct, chrono, état), modèle Whisper chargé dès le début de la dictée (premiers mots plus rapides), Entrée ou le bouton Envoyer pendant la dictée = finir la phrase puis envoyer.
- **Dicter dans tous les logiciels** (Windows) : **Ctrl+Alt+D** dans Word, un mail ou un site ouvre un bandeau en bas de l'écran (`src/DictateWindow.cs`, `wwwroot/dictate.html`) sans prendre le clavier. Appuyer de nouveau, ou relâcher si le raccourci était maintenu, écrit le texte là où est le curseur ; Échap annule. Même micro, même Whisper local et même langue que la dictée (`wwwroot/dictation.js`). Le micro n'est ouvert que tant que le bandeau est affiché : il se ferme après 30 s de silence, et ne s'ouvre pas pendant un jeu en plein écran, qui cacherait le bandeau. Le texte est tapé touche par touche : le presse-papiers n'est jamais utilisé, sauf avec le bouton Copier. Rien n'est écrit si tu changes de fenêtre entre-temps, et Windows interdit d'écrire dans un logiciel lancé en administrateur. Réglages → Dictée vocale pour changer le raccourci ou couper.
- **Mode Plan** : l'agent explore le projet en lecture seule et propose un plan ; bouton **« Exécuter ce plan »** pour passer en mode Agent.
- **Règles du projet** : `CAMRA.md` (ou `AGENTS.md` / `CLAUDE.md`) à la racine du dossier est lu automatiquement par l'agent. `/rules` pour l'éditer, `/init` pour le faire écrire par l'agent.
- **Comparer des modèles** (`/compare`) : la même question à 2 à 4 modèles côte à côte, avec temps de réponse, tokens et coût estimé, puis « Continuer avec ce modèle ».
- **Panneau Git** : statut, diff par fichier, message de commit généré par l'IA, commit, branches, initialisation du dépôt.
- **Aperçu web** : navigateur intégré pour un site local (détection des serveurs de dev sur les ports courants).
- **Outils web pour l'agent** : `web_search` et `web_fetch` (désactivables, autorisation optionnelle).
- **Consommation** : graphique sur 30 jours, détail par modèle et par conversation, estimation des jours restants avec le solde actuel.
- **Recharge depuis l'app** : après « Acheter des tokens », l'app surveille le solde et confirme dès que le paiement est arrivé.
- **Plan à valider** : en mode Plan, l'agent explore sans rien modifier puis présente son plan (`submit_plan`, `src/Plan.cs`). Tu le valides, tu le corriges à la main ou tu demandes des changements ; une fois validé, il l'exécute dans la foulée.
- **Tester et corriger seul** (`src/AutoTest.cs`) : quand l'agent termine après avoir modifié du code, CAMRA lance les tests du projet, lui renvoie les échecs, et recommence (3 corrections au plus). La commande est détectée (npm, pnpm, yarn, bun, dotnet, cargo, go, pytest, Gradle, Maven, composer) ou choisie avec `/tests`. Le premier lancement demande l'autorisation, comme toute commande. Réglages → Préférences pour couper.
- **Tâches programmées** : prompts lancés tous les jours, en semaine, certains jours, à une date précise ou toutes les N heures (CAMRA doit être ouvert ; un bouton active le lancement avec Windows et la fermeture dans la zone de notification). L'agent peut en créer une à ta demande (`schedule_task`, `src/Schedule.cs`) : il demande toujours l'autorisation, et la tâche n'agit jamais sans demander tant que tu ne l'as pas permis dans les Réglages.
- **Agents en parallèle** (`/parallel`) : jusqu'à 4 agents, chacun dans sa copie du projet (git worktree), avec une tâche chacun ou la même pour tous. Une barre montre où en est chacun et ce qu'il a changé (`src/ParallelAgents.cs`).
- **Commit et pull request** : panneau Git, `/commit` et `/pr` (`src/GitPublish.cs`). Branche, messages et description sont écrits par CAMRA. La pull request est créée avec `gh` s'il est installé et connecté, sinon la page GitHub, GitLab ou Bitbucket s'ouvre déjà remplie. Jamais d'envoi forcé ; les nouveaux fichiers qui ressemblent à des secrets (`.env`, clés…) sont laissés de côté.
- **Question rapide** : le raccourci global (Ctrl+Alt+Espace) ouvre une petite fenêtre par-dessus les autres applications (`src/QuickWindow.cs`, `wwwroot/quick.html`). Le presse-papiers n'est envoyé que si tu cliques sur son bouton. Réglages → Préférences pour rouvrir plutôt CAMRA en entier. Le bouton en bas à gauche capture une partie de l'écran : l'image est montrée avant d'être envoyée.
- **Bulle flottante** (Windows, désactivée par défaut : Réglages → Préférences, ou clic droit sur l'icône près de l'heure) : un bouton rond reste par-dessus les autres logiciels (`src/Bubble.cs`). Clic : question rapide à côté. Clic droit : capturer une zone ou tout l'écran, ouvrir CAMRA, masquer. Elle se déplace à la souris, ne prend jamais le clavier et disparaît quand un logiciel est en plein écran (jeu, film, présentation).
- **Partager une conversation** : lien public sur camra.fr, ou export en page web autonome / Markdown.
- **Modèles de demandes** sur l'écran d'accueil.
- **Installation** : bandeau « Installer CAMRA » (dans `%LOCALAPPDATA%\Programs\CAMRA`, sans droits admin), raccourci menu Démarrer (+ Bureau en option), désinstallation depuis Paramètres Windows → Applications, une seule instance à la fois.

## Mac et Linux

Le dossier [`desktop/`](desktop/) contient la version macOS (14 et plus, Apple Silicon et Intel) et Linux (x64). Elle compile les fichiers de `src/` et la même interface, avec une autre fenêtre : [Photino](https://github.com/tryphotino/photino.NET) (WKWebView sur macOS, WebKitGTK sur Linux) à la place de WinForms et WebView2. L'app Windows n'utilise rien de ce dossier.

- `desktop/Program.cs` : la fenêtre (mêmes membres que `src/Native.cs`). `desktop/System.cs` : clé API, instance unique, mise à jour, démarrage à l'ouverture de session. `desktop/wwwroot/os.js` : ce que l'interface dit ou fait autrement. `src/Platform.cs` : les différences entre systèmes hors de la fenêtre.
- **Quand tu ajoutes une fonction** : un appel propre à Windows dans `src/` va dans `src/Native.cs` ou `src/Platform.cs`, sinon la CI Mac et Linux échoue. Un texte qui dit « Windows » ou « PowerShell » est adapté tout seul s'il est dans `i18n-more.js`.
- **Pas de zone de notification ni de raccourci global** sur ces systèmes, donc pas de dictée dans les autres logiciels, et la dictée utilise seulement Whisper.
- **Clé API** : chiffrée avec une clé gardée dans le dossier de données, fermé aux autres utilisateurs (pas de DPAPI). Dossier : `~/Library/Application Support/CamraClient` ou `~/.config/CamraClient`.
- **Mise à jour** : proposée en bas de la fenêtre. Le manifeste a une partie `platforms` par système ; sans elle, ces apps ne voient pas de mise à jour. Le `.deb` se met à jour en réinstallant le nouveau.
- **Mac sans signature payante** : au premier lancement, macOS bloque l'app. Il faut aller dans Réglages Système > Confidentialité et sécurité > « Ouvrir quand même ». Une mise à jour faite par l'app elle-même ne redemande rien.

```sh
dotnet test desktop/tests                         # tests
dotnet build desktop -c Debug && sh desktop/smoke.sh   # l'app dans une vraie fenêtre, avec une fausse API
sh desktop/package.sh osx-arm64                   # ou osx-x64, linux-x64 : paquets dans desktop/out/
```

## Données locales

`%APPDATA%\CamraClient\` : `settings.json` (réglages, clé chiffrée), `sessions\*.json` (une conversation par fichier) et `changes\` (copies des fichiers avant modification par l'agent, pour pouvoir annuler).

## Extension VS Code

Le dossier [`vscode/`](vscode/) contient l'extension CAMRA pour VS Code (chat, agent, modification de la sélection), en JavaScript sans dépendance ni compilation. Elle a sa propre version (`vscode/package.json`), indépendante de celle de l'app. L'agent est réécrit en JavaScript : il ne partage pas de code avec `src/Agent.cs`.

```powershell
cd vscode
npm install
npm test                # tests rapides
npm run test:vscode     # dans un vrai VS Code, avec une fausse API
npm run package         # camra-vscode.vsix
```

Pour l'essayer : `code --install-extension camra-vscode.vsix`. La CI joint le `.vsix` à la release GitHub, et `tools/publish-update.ps1` le met sur `https://camra.fr/download/camra-vscode.vsix`. `vscode/media/md.js` est une copie de `src/wwwroot/md.js` (un test vérifie qu'elles sont identiques).

## Extension JetBrains

Le dossier [`jetbrains/`](jetbrains/) contient la même extension pour IntelliJ IDEA, PyCharm, WebStorm, Rider, etc. (2024.3 ou plus récent), en Kotlin, avec sa propre version (`jetbrains/build.gradle.kts`). Sa page de chat et ses traductions sont celles de `vscode/`, copiées à la compilation : une modification de `vscode/media` ou de `vscode/l10n` change les deux extensions.

```powershell
cd jetbrains
./gradlew test          # tests, avec une fausse API, dans un projet ouvert par l'IDE
./gradlew runIde        # ouvre un IDE avec l'extension
./gradlew buildPlugin   # build/distributions/camra-jetbrains.zip
```

Pour l'essayer : Settings, Plugins, roue dentée, *Install Plugin from Disk…*. La CI joint `camra-jetbrains.zip` à la release GitHub, et `tools/publish-update.ps1` le met sur `https://camra.fr/download/camra-jetbrains.zip`.

## Extension Chrome

Le dossier [`chrome/`](chrome/) contient l'extension Chrome : résumer ou expliquer la page ouverte et poser des questions dessus, dans le panneau latéral ([présentation](chrome/README.md)). Manifest V3, JavaScript sans dépendance ni compilation, version propre (`chrome/manifest.json`), même connexion « Se connecter avec camra.fr » que l'app.

```
cd chrome
npm test                        # API, messages, traductions
npm ci && npm run test:browser  # dans un vrai Chromium (npx playwright install chromium la première fois)
```

Pour l'essayer : `chrome://extensions`, activer le mode développeur, « Charger l'extension non empaquetée », choisir le dossier `chrome`. La CI garde le zip prêt pour le Chrome Web Store dans ses artifacts (`camra-chrome-…`) : **rien n'est publié**, ni sur camra.fr ni sur le Web Store. `chrome/lib/md.js` est une copie de `src/wwwroot/md.js` (un test vérifie qu'elles sont identiques).

## CAMRA en ligne de commande

Le dossier [`cli/`](cli/) contient la commande `camra` : conversation et agent dans un terminal (Windows, Mac, Linux), en JavaScript sans dépendance, avec Node 20 ou plus. Elle a sa propre version (`cli/package.json`). L'agent, l'API et la connexion à camra.fr sont ceux de l'extension (`vscode/lib`) : `npm pack` en met une copie dans le paquet.

```powershell
cd cli
npm test                # avec une fausse API
npm pack                # camra-0.1.0.tgz
npm install -g ./camra-0.1.0.tgz
```

Elle n'est publiée nulle part pour l'instant (`"private": true` empêche un `npm publish` par erreur). La CI (`cli.yml`) joint le paquet à chaque exécution. Mode d'emploi : [`cli/README.md`](cli/README.md).

## Relecture des pull requests sur GitHub

Le dossier [`review/`](review/) est une action GitHub : le client l'ajoute à son dépôt avec sa clé CAMRA en secret, et Camra commente ses pull requests ([mode d'emploi](review/README.md)). JavaScript sans dépendance, l'appel au modèle est celui de l'extension (`vscode/lib/api.js`). Tests : `node --test review/test/review.test.js`.

Les clients utilisent le tag `review-v1` : **rien n'est en ligne tant qu'il n'existe pas**. Le créer, ou le déplacer après une correction (il ne déclenche pas de release de l'app) :

```
git tag -f review-v1 origin/main && git push -f origin review-v1
```

## Compiler

Prérequis : SDK .NET 11.

```powershell
./build.ps1
```

Le script produit `release/CamraClient.exe` (fichier unique, autonome, compressé).

Publier une version : augmenter `<Version>` dans `src/CamraClient.csproj` et fusionner dans `main`, puis au choix :
- avec GitHub : la fusion dans `main` suffit (la CI crée la release `v<Version>` avec l'exe si elle n'existe pas ; un tag `v*` marche aussi), puis `./tools/publish-update.ps1` ;
- sans GitHub : `./build.ps1` puis `./tools/publish-update.ps1 -Local`.

`tools/publish-update.ps1` envoie l'exe sur le Pi (`/var/www/html/download/CamraClient-<version>.exe` et `CamraClient.exe`) et écrit `version.json` (version, URL camra.fr, miroir GitHub éventuel, SHA-256, notes) sur le Pi et à la racine du dépôt : committer ce fichier sur `main` pour que le secours GitHub soit à jour. L'app lit d'abord `https://camra.fr/download/version.json`, puis `version.json` sur `main` si camra.fr ne répond pas. Lien de téléchargement stable pour le site : `https://camra.fr/download/CamraClient.exe`.

**Sortie progressive** : `./tools/publish-update.ps1 -Rollout 20 -Notes … -NotesEn …` ne donne la version qu'à 20 % des clients, puis camra.fr passe à 50 % et à tous, un jour par étape (`rollout.js` de camra-api). Elle s'arrête et prévient le salon des alertes si des ordinateurs reviennent d'eux-mêmes à la version d'avant ou si l'app plante trop ; avec moins de 3 ouvertures réussies, elle attend une décision. Suivi et commandes sur le Pi : `node rollout.js` (`percent 50`, `hold`, `all`, `cancel`). Dans `version.json`, la version en cours de sortie est dans `next` et celle de tous reste en haut : le site, l'annonce Discord et les apps d'avant la 0.22 ne changent qu'à la fin. Chaque ordinateur tire son groupe au hasard, sans rien envoyer ; Réglages > « Recevoir les nouvelles versions en premier » pour en être toujours. À la fin, committer sur `main` le `version.json` de camra.fr.

**Retour à la version d'avant** (`src/UpdateGuard.cs`) : l'ancienne version reste à côté de la nouvelle, la lance et la surveille, jusqu'à ce que la page de la nouvelle réponde. Si elle plante, ne démarre pas ou n'est toujours pas prête après 2 minutes, l'ancienne reprend sa place, le dit au client et n'installe plus cette version d'elle-même. C'est l'ancienne qui surveille : cela protège les mises à jour faites à partir de la 0.22. Pour une version en sortie progressive, l'app envoie à camra.fr son numéro et « ok » ou « rollback », sans clé ni identifiant (rien si les rapports de plantage sont sur « Ne jamais envoyer »). `tests/update-e2e.py` rejoue tout cela entre de vrais programmes, dont la 0.20.1 qui se figeait.

**Mise à jour au lancement (≥ 0.7.0)** : à chaque démarrage, avant d'ouvrir la fenêtre, l'app lit le manifeste (4 s max). Si une version plus récente existe, une petite fenêtre « Mise à jour vers la version X… » la télécharge, vérifie le SHA-256, remplace l'exe et relance CAMRA (bouton « Plus tard » pour passer). Hors ligne, camra.fr lent, dossier en lecture seule ou erreur : la version actuelle démarre normalement. Au démarrage automatique (`--hidden`), la mise à jour se fait sans fenêtre. Désactivable dans Réglages (« Mises à jour automatiques »), avec `--no-update` ou `CAMRA_NO_UPDATE=1` ; jamais pour les builds de dev (`bin\`, `dist\`). Publier une version mineure = `publish-update.ps1`, les clients la reçoivent au lancement suivant.

## Tester sans consommer de tokens

```powershell
python tools/mock_api.py 8787
$env:CAMRA_BASE_URL="http://127.0.0.1:8787/v1"; $env:CAMRA_API_KEY="test"; $env:CAMRA_DATA_DIR="$env:TEMP\camra-test"; ./release/CamraClient.exe
```

Pour tester la connexion au site, ne mets pas `CAMRA_API_KEY` et ajoute `$env:CAMRA_SITE_URL="http://127.0.0.1:8787"` : la fausse API simule aussi `/api/app/link/*`.

Variables reconnues : `CAMRA_BASE_URL`, `CAMRA_SITE_URL`, `CAMRA_API_KEY`, `CAMRA_DATA_DIR`, `CAMRA_UPDATE_URL` (manifeste de mise à jour), `CAMRA_HOME` (dossier utilisé à la place de ton profil pour tester la configuration de Claude Code / Codex) et `CAMRA_DRYRUN_ENV=1` (ne modifie pas les vraies variables d'environnement).

`CAMRA_OSV_URL` remplace la base de failles osv.dev. `CAMRA_SEARCH_URL` remplace le moteur de recherche web (la fausse API en fournit un sur `/search`). La fausse API simule aussi `/api/app/share` et `/api/app/shares`. Le message « CHERCHE … » déclenche `web_search` puis `web_fetch`.

Le message « ECRIS … » fait écrire puis modifier `notes.txt` par la fausse API (test du panneau des modifications et de l'annulation). `tools/mcp_echo.py` est un petit serveur MCP de test (outil `echo`).

## Architecture

| Fichier | Rôle |
|---|---|
| `src/Program.cs` | Fenêtre WinForms + WebView2, sert l'interface embarquée sur `https://app.camra.local/` |
| `src/Bridge.cs` | Pont JSON-RPC entre l'interface et .NET (réglages, sessions, dialogues, chat) |
| `src/Agent.cs` | Boucle de l'agent : appels streamés, outils, autorisations, compaction |
| `src/Tools.cs` | Implémentation des outils (fichiers, recherche, PowerShell), registre des processus |
| `src/Browser.cs` | Navigateur de l'agent : outils, autorisations, règles de sécurité (`wwwroot/browser-page.js` : lecture de la page, `wwwroot/browser.js` : demandes et réglage) |
| `src/BrowserWindow.cs` | Fenêtre du navigateur de l'agent (WebView2, profil séparé) |
| `src/Reverse.cs` | Mode Reverse : outils de l'agent et demandes de la page (interface : `wwwroot/reverse.js`) |
| `src/Binary.cs`, `Authenticode.cs`, `Code.cs`, `Managed.cs` | Lecture d'un programme : en-têtes et listes, signature, fonctions x86 et x64, .NET |
| `src/BinaryDiff.cs`, `Structure.cs`, `Analysis.cs` | Comparaison de deux versions, schéma d'un format, projet d'analyse |
| `src/Work.cs` | Mode Travail : consignes, rangement et remise des fichiers |
| `src/Pc.cs`, `src/PcWindows.cs` | Logiciels du PC : règles et accords, puis lecture et actions par l'accessibilité de Windows |
| `src/Changes.cs` | Copies avant modification, diff, annulation et rétablissement des changements de l'agent (interface : `wwwroot/undo.js`) |
| `src/Rewind.cs` | « Revenir ici » et branches d'une conversation |
| `src/Research.cs` | Recherche approfondie : plan, recherches, lecture des pages, rapport (interface : `wwwroot/research.js`) |
| `src/Search.cs` | Recherche dans les messages des conversations du PC |
| `src/Pdf.cs` | Export PDF par un second WebView2, invisible et sans réseau |
| `src/wwwroot/library.js` | Dossiers, favoris, recherche, branches, export (interface) |
| `src/Items.cs`, `src/wwwroot/items.js` | Bibliothèque : artifacts, fichiers et images |
| `src/ProjectMap.cs` | Carte du projet : définitions par langage, classement des fichiers, outil `project_map` |
| `src/Security.cs`, `src/Audit.cs`, `src/Deps.cs`, `src/Vulns.cs` | Sécurité du projet : audit du code, dépendances vulnérables (interface : `wwwroot/security.js`) |
| `src/Import.cs`, `src/wwwroot/import.js`, `import-ui.js` | Import des conversations de ChatGPT et de Claude (`import.js` est le même fichier que dans camra-web : modifier les deux) |
| `src/Mcp.cs` | Client MCP (stdio JSON-RPC) |
| `src/Hooks.cs`, `src/Plugins.cs` | Hooks et plugins ; ceux de Camra sont dans `plugins/` |
| `src/Malware.cs` | Fiche malware : textes, indicateurs, comportements MITRE, brouillon YARA (interface : `wwwroot/malware.js`) |
| `src/Sigma.cs`, `src/Logs.cs`, `src/Rules.cs` | Moteur Sigma, lecture des journaux, essai des règles sur les fichiers choisis (interface : `wwwroot/rules.js`, `yara.js`) |
| `src/Rea.cs` | Analyse REA : installation (Node privé + npm), modes, entrée mcp.json |
| `src/ReverseTools.cs` | Outils de reverse : catalogue, détection, installation, interrupteurs |
| `src/Frida.cs` | Frida : programmes refusés, accord avant chaque injection, scripts d'observation |
| `src/McpConfig.cs` | Fichier mcp.json (lecture, écriture, surveillance) et prérequis (Bun, Chrome) |
| `src/Integrations.cs` | Configuration de Claude Code, Codex et des variables OpenAI |
| `src/Features.cs` | Statistiques, git et worktrees, règles du projet, outils web, dictée (API + Windows) |
| `src/Sync.cs` | Synchronisation des conversations avec le compte camra.fr |
| `src/Extras.cs` | Comparaison de modèles, tâches programmées, installation/désinstallation, instance unique |
| `src/Updater.cs` | Mise à jour automatique (camra.fr, GitHub en secours) |
| `src/UpdateGuard.cs` | Retour à la version d'avant quand la nouvelle ne s'ouvre pas |
| `src/Launcher.cs` | Vérification et installation de la mise à jour à chaque lancement |
| `src/LocalWhisper.cs` | Dictée vocale hors ligne (Whisper.net, DLL intégrées à l'exe, modèle téléchargé au premier usage) |
| `src/DictateWindow.cs` | Dictée dans n'importe quel logiciel : bandeau, raccourci, écriture au clavier |
| `tools/publish-update.ps1` | Publication d'une version sur camra.fr/download |
| `src/ApiClient.cs` | Client HTTP : `/models`, `/account`, `/chat/completions` (SSE) |
| `src/Store.cs` | Persistance des réglages et des conversations, chiffrement DPAPI de la clé |
| `src/wwwroot/` | Interface (HTML/CSS/JS sans dépendance) |
| `vscode/` | Extension VS Code |
| `jetbrains/` | Extension JetBrains |
| `chrome/` | Extension Chrome |
| `cli/` | Commande `camra` pour le terminal |
| `review/` | Action GitHub : relecture des pull requests |
| `tools/` | Générateur d'icône, fausse API et serveur MCP de test |
