# Liaison camra.fr ↔ CAMRA Client (spécification côté site)

À implémenter sur le site (Pi). L'application de bureau est déjà prête : elle attend exactement ce qui suit.
Base du site : `https://camra.fr` (modifiable dans l'app : Réglages → Compte & clé API → Adresse du site).

## 1. Connexion « Se connecter avec camra.fr » (flux à code, type device-code)

### `POST /api/app/link/start`
Pas d'authentification. Corps JSON envoyé par l'app :
```json
{ "client": "camra-desktop", "version": "0.1.0", "device_name": "NOM-DU-PC" }
```
Réponse `200` :
```json
{
  "code": "secret long aléatoire (≥ 32 caractères), jamais affiché",
  "user_code": "WXYZ-4821",
  "verify_url": "https://camra.fr/app/link?code=WXYZ-4821",
  "interval": 3,
  "expires_in": 600
}
```
- `code` : secret de l'appareil, utilisé seulement pour `poll`. Stocker son **hash**.
- `user_code` : 8 caractères lisibles (sans 0/O/1/I), affiché dans l'app ET sur la page web pour que le client vérifie que c'est le même.
- L'app ouvre `verify_url` dans le navigateur. Si `verify_url` est absent, l'app ouvre `/app/link?code=<user_code>`.
- Limiter : 10 démarrages / IP / 10 min (sinon `429`).

### Page `GET /app/link?code=XXXX-XXXX`
- Sans session → redirection vers `/login` (Discord) puis retour ici.
- Affiche : « L'application CAMRA sur **NOM-DU-PC** demande l'accès à ton compte », le `user_code` en grand, et la **liste des clés API du client** (nom + clé masquée + solde si connu) pour choisir laquelle donner à l'app. S'il n'a aucune clé : message + bouton vers `/panel?tab=subscriptions` (acheter un pack) ou `/panel?tab=keys` (demander une clé).
- Boutons **Autoriser** / **Refuser** → marquent la demande `approved` (avec l'id de la clé choisie) ou `denied`.
- Code inconnu ou expiré → message d'erreur.

### `POST /api/app/link/poll`
Corps : `{ "code": "<code>" }`. L'app appelle toutes les `interval` secondes, au plus 15 minutes.
Réponses `200` :
```json
{ "status": "pending" }
{ "status": "denied" }
{ "status": "expired" }
{ "status": "approved", "api_key": "<clé API complète du client>", "key_name": "PC bureau",
  "user": { "name": "pseudo Discord", "avatar": "https://cdn.discordapp.com/avatars/…png" } }
```
- La réponse `approved` n'est donnée **qu'une seule fois**, puis la demande est supprimée (un second poll renvoie `expired`).
- Code inconnu → `404 {"error":"unknown code"}`. Erreurs 5xx/429 : l'app réessaie.
- L'app stocke la clé chiffrée (DPAPI) et ne l'envoie qu'à `api.camra.fr`.
- Journaliser dans l'admin : date, client, clé donnée, `device_name` (pour pouvoir révoquer).

Table suggérée : `app_links(id, code_hash, user_code, device_name, client_version, status, user_id, key_id, created_at, expires_at)`.

## 2. Liens profonds ouverts par l'app

L'app ouvre ces adresses dans le navigateur (elles doivent exister et rediriger vers `/login` sans session) :

| Bouton dans l'app | URL |
|---|---|
| Acheter des tokens (menu, solde, erreur 429, accueil) | `/panel?tab=subscriptions` |
| Mes clés API | `/panel?tab=keys` |
| Consommation | `/panel?tab=logs` |
| Portefeuille | `/panel?tab=wallet` |
| Support | `/panel?tab=support` |
| camra.fr (À propos) | `/` |

## 3. Onglet « Installation » (`/panel?tab=setup`)

Ajouter une entrée **« App de bureau »** en tête de liste (le document initial disait « sans l'app de bureau » : c'est maintenant à inclure) :
1. Télécharger : https://camra.fr/download/CamraClient.exe (Windows 10/11 x64, aucune installation ; miroir : release GitHub).
2. Lancer `CamraClient.exe` → « Se connecter avec camra.fr » → valider sur la page qui s'ouvre.
3. Alternative : Réglages → Compte & clé API → coller la clé (pré-remplie avec la clé choisie dans le sélecteur de l'onglet).

Ajouter aussi un bouton « Télécharger l'app de bureau » sur la page d'accueil (section Comment ça marche ou CTA final) et dans le footer (Ressources).

### Retour après paiement (v0.3)
Quand l'app ouvre `/panel?tab=subscriptions` ou `/panel?tab=wallet`, elle ajoute `&from=app` et surveille le solde (`GET /v1/account` toutes les 15 s pendant 15 min, et au retour dans la fenêtre). Dès que le solde augmente, l'app affiche « Solde rechargé ✓ ». Côté site, **il suffit que le solde de `/v1/account` soit crédité dès la confirmation du paiement**. Optionnel : si `from=app`, la page de succès peut afficher « Tu peux retourner dans l'app CAMRA ».

## 4. Liens publics : une conversation ou un artifact (camra-api, `shares.js`)

Toutes les routes utilisent `Authorization: Bearer <clé API camra>`, sauf la lecture publique.

| Route | Rôle |
|---|---|
| `POST /api/app/share` corps `{ "source": "<id de la conversation>", "model", "messages": [ { "role", "content", "model" } ] }` | Publie la conversation → `{ "id", "url": "https://camra.fr/s/?id=<id>" }`. Republier la même conversation met à jour son lien. |
| `POST /api/app/share` corps `{ "source", "title", "artifact": { "id", "type": "html" ou "svg", "code" } }` | Publie un artifact seul (un lien par artifact). |
| `GET /api/app/shares?source=<id>` | Liens déjà créés depuis cette conversation. |
| `DELETE /api/app/shares/<id>` | Arrête le partage (404 ensuite). |
| `GET /api/app/share/<id>` | Lecture publique (page `/s/`). |

- L'app n'envoie ni appels d'outils, ni résultats, ni raisonnement, ni images. Le site retire aussi le contenu des fichiers joints et des skills : seul leur nombre est publié.
- Limites : 1 Mo par lien, 200 liens et 50 Mo par compte, 30 partages par heure.
- Supprimer la conversation supprime ses liens.
- Les versions jusqu'à la 0.17 envoyaient `markdown`, qui contenait aussi les commandes, leurs résultats et le dossier du projet : le site les retire à la lecture.

## 6. Synchronisation des conversations (v0.4)

Le client se connecte avec son compte (« Se connecter avec camra.fr », §1) sur chaque PC. Ses conversations le suivent sur tous ses appareils **et sur le site** (lecture depuis un Mac, Linux ou un téléphone). Toutes les routes sont authentifiées par `Authorization: Bearer <clé API camra>`. Le serveur retrouve le **compte** à partir de la clé : deux PC avec deux clés différentes du même compte voient les mêmes conversations. Le header `X-Camra-Device` (identifiant aléatoire de l'installation) est informatif.

Table conseillée `app_conversations` : `account_id`, `id` (≤ 32 caractères alphanumériques, choisi par l'app), `rev` (entier **global croissant par compte**, attribué par le serveur à chaque écriture ou suppression), `updated_at` (ms, horloge du client), `deleted` (bool), `title`, `model`, `device`, `data` (JSON, ≤ 8 Mo), `created_at`. Clé unique `(account_id, id)`, index `(account_id, rev)`.

| Route | Réponse |
|---|---|
| `GET /api/app/sync/status` | `{ "account": "<id stable du compte>", "total": <conversations non supprimées>, "rev": <rev max> }` |
| `GET /api/app/sync/changes?since=<rev>&limit=200` | `{ "items": [ { "id", "rev", "updated_at", "deleted", "title" } ], "rev": <rev du dernier item renvoyé, ou since>, "more": <bool>, "total": <int> }` — items avec `rev > since`, triés par `rev` croissant, `data` non inclus. |
| `GET /api/app/sync/sessions/<id>` | `{ "id", "updated_at", "rev", "data": { …conversation… } }` ; 404 si inconnue ou supprimée. |
| `PUT /api/app/sync/sessions/<id>` corps `{ "updated_at", "title", "model", "device", "data" }` | Si la version stockée a un `updated_at` **plus grand** : ne rien écrire, `{ "ok": true, "stored": false, "rev": <rev actuel> }` (avec `"deleted": true` si cette version est une suppression). Sinon écrire avec `rev = rev_max_du_compte + 1` (et `deleted = false`) → `{ "ok": true, "stored": true, "rev": <nouveau rev> }`. |
| `DELETE /api/app/sync/sessions/<id>` | Marque supprimée (tombstone, garder la ligne, `data = null`, `updated_at = now`, nouveau `rev`) → `{ "ok": true, "rev": … }`. Purger les tombstones après 90 jours. |

Règles :
- Le `rev` doit être attribué de façon atomique (transaction / `SELECT … FOR UPDATE` sur un compteur par compte) : l'app s'en sert comme curseur pour ne jamais rater une modification.
- Réponses d'erreur en JSON `{ "error": "message lisible" }` : 401 clé invalide, 413 trop gros, 429 trop de requêtes. Sans route (404 sans JSON), l'app considère que la synchro n'est pas encore en ligne et réessaie toutes les 30 min.
- Limites conseillées : 8 Mo par conversation, 200 Mo par compte (valeur en ligne, `MAX_ACCOUNT` de camra-api ; au-delà : 413, l'app arrête d'envoyer pendant 1 h ou jusqu'à « Synchroniser »), 120 requêtes / minute / compte. L'app synchronise toutes les 45 s, après chaque réponse, au retour sur la fenêtre et sur demande.
- Conflits (v0.11.1) : si une conversation a changé sur ce PC **et** ailleurs depuis la dernière synchro, l'app garde les deux versions ; la plus ancienne devient une nouvelle conversation « (autre version) ». Une conversation où l'agent travaille n'est jamais sautée pour de bon : l'app y revient au passage suivant.
- Import de ChatGPT ou Claude : chaque message importé porte `via` = `chatgpt` ou `claude`. Le site importe par `POST /api/web/import`, l'app sur le PC (`Import.cs`) puis par la synchro. Une 429 n'est pas une erreur : l'app continue au passage suivant. `POST /api/library/file` `{ conversations: [200 id au plus], folder }` range en une fois celles qui n'ont pas encore de dossier.
- Ne jamais renvoyer les conversations d'un autre compte. L'app, de son côté, n'envoie jamais à un compte les conversations venues d'un autre compte.
- Format de `data` : la conversation telle que l'app la stocke. Champs utiles pour l'affichage web : `title`, `model`, `createdAt`, `updatedAt` et `messages[]`. Chaque message a `role` (`user` | `assistant` | `tool`) et `content`, qui est soit une chaîne Markdown, soit un tableau de parts `{type:"text",text}` / `{type:"image_url",image_url:{url}}`. Les messages `assistant` peuvent avoir `tool_calls` ; les messages `tool` sont des résultats d'outils, à replier ou masquer.

### Page web « Mes conversations » (`/panel?tab=conversations`) — pour Mac, Linux et téléphone
- Liste des conversations du compte (titre, modèle, date, appareil), recherche et suppression (→ même tombstone que `DELETE`, l'app la supprimera aussi).
- Lecture d'une conversation : rendu Markdown **assaini**, blocs de code avec bouton Copier, appels d'outils repliés.
- Plus tard : continuer la conversation depuis le site (même format, `PUT` avec un nouvel `updated_at`), ce qui la fera apparaître à jour dans l'app.
- Lien « Télécharger l'app de bureau (Windows) ».

## 5. API utilisée par l'app
- `GET /v1/account` (solde) et `GET /v1/models` avec la clé du client.
- Dictée vocale : faite sur le PC (Whisper local, puis Windows). L'app n'appelle plus `/v1/audio/transcriptions` depuis la v0.11.1.
- Recherche web de l'agent : faite directement par l'app (DuckDuckGo), rien côté site.

## 7. Rapports d'erreur (v0.5) — `POST /api/app/crash`

Envoyés seulement avec l'accord du client (réglage « Rapports d'erreur » : `ask` par défaut, `always`, `never`). Corps JSON, ≤ 64 Ko. Anonyme depuis la 0.22 : l'app n'envoie pas la clé API et le site n'enregistre aucun compte :

```json
{ "version": "0.5.0", "os": "Microsoft Windows NT 10.0.26100.0 x64", "kind": "ui | fatal | task | js | webview | abrupt | update | …", "message": "…", "stack": "…", "at": 1765000000000 }
```

`abrupt` : l'app s'est arrêtée sans se fermer (`src/LastRun.cs`), vu au démarrage suivant ; `version` est celle qui s'est arrêtée. `webview` : la page a planté.

L'app masque avant l'envoi : chemins, adresses des sites autres que camra.fr, nom d'utilisateur et de PC, clés (`sk-…`), `Bearer …`, e-mails, `token=`/`key=`/`password=`. Jamais de contenu de conversation. Réponse `200 {"ok":true}` ; `400` (vide) et `413` : l'app jette le rapport ; `404`/`429`/`5xx` : elle le garde pour le prochain démarrage (20 au plus).

## 7 bis. Signaler un bug — `POST /api/app/bug` (clé API)

`{ "message": "10 à 1 500 caractères", "version": "…", "os": "…", "image": "data:image/jpeg;base64,…", "journal": "…" }`, 7 Mo au plus. `image` (PNG ou JPEG, 4 Mo) et `journal` seulement si le client les garde. Le site ouvre un ticket Discord (camra-api `bugs.js`) et répond `{ "ok": true, "private": false, "url": "https://discord.com/channels/…" }`. `private: true` et `url: null` si le compte n'est pas sur le serveur Discord : seule l'équipe voit le ticket. Erreur : `{ "error": "phrase en français" }`, traduite par l'app (`i18n-report.js`).

## État côté camra.fr (2026-12-05)

Tout ce document est implémenté côté site (camra-api `app-routes.js`, tests `test/app.test.js`) :
- §1 : `verify_url` = `https://camra.fr/app/link/?code=XXXX-XXXX` (page de validation avec choix de la clé, retour automatique après connexion).
- §4 : l'URL renvoyée est `https://camra.fr/s/?id=<16 caractères>` ; liste « Mes partages » dans l'onglet Conversations du panel.
- §6 : routes de synchro + onglet `/panel/?tab=conversations` (liste, lecture, suppression → tombstone). Le serveur vérifie lui-même `stored:false` : un client doit **ne pas** avancer son curseur `rev` quand `stored` vaut `false`.
- §7 : rapports d'erreur, conservés 90 jours.


## Pilotage depuis camra.fr/app/ (v0.8.0, `src/Remote.cs`)

Option « Piloter ce PC depuis camra.fr » (Réglages → Compte), désactivée par défaut. L'application ouvre une requête
sortante vers le site : rien n'écoute sur le PC. Le site refuse si le compte n'a pas la 2FA ou moins de 50 € d'achats.

- `POST /api/app/remote/poll` (clé) `{ device, name, version, folder, running, boot }` → attend jusqu'à 25 s et renvoie `{ boot, commands: [...] }`.
  `running` = les conversations en cours ici : le site débloque les autres. `boot` = le démarrage du site que l'app connaît ; s'il a changé, le
  site répond tout de suite et l'app renvoie les réponses en cours et les demandes d'accord en attente. Commandes :
  `{ type: "send", session, text, model? }`, `{ type: "stop", session }`, `{ type: "approve", session, call_id, decision: "allow"|"deny" }`.
  Erreurs : 403 `ERR_REMOTE_2FA`, 403 `ERR_WEB_LOCKED`.
- `POST /api/app/remote/events` (clé) `{ device, events: [{ ev, data }] }` : les événements de l'interface
  (`turn.start`, `turn.end`, `msg.delta`, `msg.reasoning`, `msg.append`, `tool.approval`, `tool.running`, `notice`, `session.updated`),
  envoyés par lots toutes les 400 ms, renvoyés si l'envoi échoue, textes d'outils coupés à 4000 caractères, images retirées.
- Un tour demandé depuis le web demande toujours l'autorisation pour `write_file`, `edit_file` et `run_command`, même si
  « Toujours autoriser » ou l'acceptation automatique sont actifs sur le PC. « Toujours autoriser » n'existe pas côté web.
- Une conversation inconnue de ce PC est d'abord cherchée sur le compte (elle a pu commencer sur le web) avant d'être traitée comme nouvelle.
- Une conversation nouvelle lancée depuis le web travaille dans `RemoteFolder` (refusée s'il n'est pas choisi).

### Appels directs (v0.14.0, `src/RemoteCalls.cs`)

- `send` accepte aussi `images` (3 au plus, `data:image/png|jpeg|webp;base64,…`), `mode` et `effort` (nouvelles conversations).
- Commande `{ type: "call", id, method, params }` ; l'app répond par un événement `remote.result` `{ command: id, ok, data | error }`
  envoyé seul (1 Mo au plus). Le site le remet à la page qui attend (`POST /api/web/remote/call`, 25 s) et ne le garde pas.
- Méthodes : `state`, `session.get|update|compact`, `changes.list|diff|revert`, `files.list|read`, `git.status|diff|commit|branch`,
  `proc.kill`, `tasks.run|toggle`, `shell.run|get`, `update.check|install`. Une nouvelle méthode s'ajoute dans les deux listes
  (`RemoteCalls.Run` et `CALLS` de `remote-routes.js`).
- Tout passe par `Tools.Confine(RemoteFolder)` : fichiers, modifications, conversations, processus, tâches, et le dépôt git **en entier**
  (un dépôt qui commence au-dessus du dossier est refusé, car `git add -A` prendrait des fichiers de l'extérieur).
- `shell.run` exige l'interrupteur « Terminal à distance » (`RemoteTerminal`), désactivé par défaut et réglable seulement sur le PC.
- Jamais accessibles depuis le web : réglages, clé, choix du dossier, « Toujours autoriser », serveurs MCP, activation d'une tâche qui agit sans demander.

## Skills du compte (v0.12.0, `src/wwwroot/app9.js`, camra-api `skills.js`)
- `$nom` dans un message ajoute les instructions du skill **à ce message seulement**. Rien n'est ajouté au contexte de base.
- L'app charge l'index du compte (`GET /api/skills` : nom, description, serveurs MCP, portée `mine`/`official`, sans contenu) au démarrage, à la liaison du compte puis toutes les 30 min. Le contenu (`GET /api/skills/item/:nom`) n'est téléchargé qu'à l'envoi d'un message qui cite le skill, puis gardé en cache tant que `updated` ne change pas.
- Skills perso du compte : `POST /api/skills/mine` (création ou remplacement), `POST /api/skills/mine/delete`. Import d'un SKILL.md : `POST /api/skills/import` `{ url }` (liens GitHub seulement) ou `{ text }` ; la réponse n'est pas enregistrée, l'app l'affiche d'abord. Bibliothèques : `GET /api/skills/libraries`, `GET /api/skills/library/:id`.
- Toutes ces requêtes passent par le bridge `skills.call` (`SiteClient.Skills`), qui n'accepte que ces chemins et utilise la clé liée.
- Priorité des noms : skill de ce PC (`settings.skills`) > skill perso du compte > skill officiel > skill intégré.
- MCP : un skill peut lister ses serveurs MCP (`mcp:` dans le front matter). La page Skills affiche ✓/✕ selon `mcpServers` activés, et l'envoi prévient s'il en manque.
- Les skills officiels sont écrits par le staff dans camra.fr → Admin → Skills officiels.

## Projets du compte (`src/Spaces.cs`, `src/wwwroot/spaces.js`, camra-api `spaces.js`)
- Un projet = nom, consignes, fichiers (leur texte seulement) et conversations, communs à CAMRA Web et à l'app. Rien à voir avec les dossiers de travail (Réglages → Dossiers).
- Le lien conversation → projet est gardé par le site, à part de la synchro : une conversation pas encore synchronisée peut être dans un projet, et une ancienne version de l'app ne l'efface pas.
- À chaque tour, l'app appelle `GET /api/spaces/context?conversation=ID` → `{ space: null | { id, name, prompt, tools } }`. `prompt` s'ajoute aux instructions système. Hors ligne, la dernière réponse sert encore.
- Jusqu'à 40 000 caractères au total, les fichiers sont dans `prompt`. Au-delà, le modèle reçoit leurs noms et deux outils, `search_project_files` et `read_project_file`, exécutés par le site (`POST /api/spaces/tool`). L'app n'accepte du site aucun autre nom d'outil.
- La page passe par le bridge `spaces.call` (`SiteClient.Spaces`), qui n'accepte que `/api/spaces` (avec ou sans `?team=1`), `/delete`, `/file`, `/file/delete`, `/move` et `/team`, `/api/team/shared`, `/api/team/shared/ID` et `/api/team/shared/delete`, plus les chemins des assistants et des prompts ci-dessous.

## Partage en équipe (`src/wwwroot/team.js`, camra-api `team-share.js` et `spaces.js`)

- `GET /api/spaces?team=1` ajoute les projets des collègues : `mine`, `by`, `team` (`null`, `read`, `edit`), `can_edit`, `can_stop`, `touched`. Sans `team=1` (versions précédentes), ils n'y sont pas. `POST /api/spaces/team { id, share }` choisit l'accès.
- `was` (consignes affichées à l'ouverture) accompagne une modification : si quelqu'un d'autre les a changées entre-temps, le site répond 409 `ERR_SPACE_CHANGED`.
- `GET /api/team/shared` → `{ team, items }`, `GET /api/team/shared/ID` → les messages nettoyés, `POST /api/team/shared { source, title, model, messages }` crée ou met à jour, `POST /api/team/shared/delete { id }` arrête. Le site vérifie à chaque lecture que les deux personnes sont encore dans l'équipe.
- « Continuer dans ma copie » passe par `session.import` avec la source `team` : chaque message garde `via: "team"`, et la conversation suit les limites de `Spaces.Foreign`.

## Assistants et prompts du compte (`src/wwwroot/assistants.js`, `prompts.js`, camra-api `assistants.js`, `prompts.js`)

- Un assistant = nom, émoji, description, consignes, 4 messages de départ au plus et fichiers (par `/api/spaces/file*`, avec `space` = id de l'assistant). Une conversation peut avoir un projet et un assistant.
- `GET /api/assistants` liste ceux du compte et ceux ajoutés par un lien (`mine: false`). `POST /api/assistants` (créer, modifier), `/delete`, `/share {id, on}`, `/add {share}`, `/use {conversation, assistant}`. L'aperçu avant ajout lit `GET /api/app/share/ID`.
- `GET /api/spaces/context?shared=1&conversation=ID` donne aussi les consignes de l'assistant. `shared=1` annonce que l'app limite l'assistant d'une autre personne ; sans lui, le site ne donne pas ses consignes (app 0.17 et avant).
- `foreign: true` = assistant écrit par une autre personne. L'agent demande alors l'accord avant chaque action et chaque page web, quels que soient les réglages et les « Toujours autoriser ». Il ne reçoit pas la mémoire, et ses sous-agents ne lisent pas de page web.
- `GET /api/prompts?lang=fr` → `{ library, mine }`, `POST /api/prompts/mine`, `/mine/delete`. Un prompt est placé dans la zone de message, jamais envoyé.
- Données d'un artifact : `GET /api/artifacts/data?conversation=…&ref=…` → `{ data }`, `POST /api/artifacts/data` `{ conversation, ref, data }` (200 000 caractères au plus, `{}` efface).
- Fichier d'un projet ou d'un assistant, pour la bibliothèque : `GET /api/library/item?space=…&file=…` → `{ name, text }`.

## Boutique de skills et d'assistants (camra-api `shop.js`, page camra.fr/boutique/)

- La page du site sert à chercher, lire, ajouter et publier. L'app l'ouvre dans le navigateur ; ce qui est ajouté au compte arrive dans l'app par les listes habituelles.
- Skills : `GET /api/skills?shared=1` et `/api/skills/item/NOM?shared=1` donnent aussi ceux de la boutique (`scope: "shop"`, `shop` = id de la publication). Sans `shared=1`, le site ne les donne pas (app 0.17 et avant). `POST /api/shop/install {id, on: false}` retire un skill.
- Le contenu d'un skill de la boutique commence par une ligne `[Boutique Camra : …]`. `Spaces.Foreign` la cherche dans les messages : la conversation suit alors les mêmes règles qu'avec l'assistant d'une autre personne (accord avant chaque action, pas de mémoire), jusqu'à sa fin. Le modèle ne choisit jamais un skill de la boutique tout seul.
- Assistants : ceux de la boutique sont dans `GET /api/assistants` avec `mine: false` et `shop`, et `foreign: true` dans le contexte.
