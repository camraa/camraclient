# CAMRA Client

Application de bureau Windows pour utiliser l'API IA **CAMRA** (`https://api.camra.fr/v1`, compatible OpenAI) : conversations en onglets, agent capable de lire et modifier les fichiers d'un projet et de lancer des commandes PowerShell, plus de 50 modèles (GPT, Claude, Gemini, Grok, DeepSeek…) avec une seule clé.

![icône](src/wwwroot/icon.png)

## Télécharger

`release/CamraClient.exe` : un seul exécutable autonome (Windows 10/11 x64). Aucune installation de .NET n'est nécessaire. Il utilise le runtime **WebView2** de Microsoft, déjà présent sur Windows 11 (sinon : https://go.microsoft.com/fwlink/p/?LinkId=2124703).

Au premier lancement, clique **Se connecter avec camra.fr** : le navigateur s'ouvre, tu valides avec ton compte et l'app récupère ta clé API toute seule. Tu peux aussi coller une clé à la main dans **Réglages → Compte & clé API**.

## Fonctionnalités

- **Onglets de conversations**, historique groupé par date (Ctrl+B), recherche (Ctrl+K), renommer, épingler, archiver, supprimer.
- **Sélecteur de modèle** avec recherche, modèles récents, familles et multiplicateur de consommation (×) de chaque modèle.
- **Mode Agent** : outils `list_dir`, `read_file`, `search`, `write_file`, `edit_file`, `run_command` (PowerShell) dans le dossier du projet choisi. Chaque écriture ou commande demande ton autorisation (Autoriser / Toujours pour cet outil / Refuser), sauf si « Accepter automatiquement les permissions » est activé.
- **Mode Chat** : conversation simple, sans outils.
- **Effort de raisonnement** (Rapide / Équilibré / Approfondi) pour les modèles qui le gèrent ; le raisonnement s'affiche s'il est streamé.
- **Streaming** des réponses, rendu Markdown (code coloré avec bouton Copier, tableaux, listes).
- **Pièces jointes** : images (coller, glisser-déposer, Ctrl+U) et fichiers texte.
- **Commandes** dans le champ de saisie : `/new`, `/clear`, `/compact`, `/model`, `/agent`, `/chat`, `/instructions`, `/cwd`, `/rename`, `/settings`, `/account`, `/help`, et `!commande` pour lancer une commande PowerShell dont la sortie est ajoutée au contexte.
- **Compaction automatique** : quand la conversation approche de la limite de contexte, un checkpoint (résumé) est créé. Les messages d'origine restent visibles. Limite, réserve, budget conservé et modèle de résumé sont réglables.
- **Liaison avec camra.fr** : connexion par code (comme une TV), liens directs vers l'espace client (acheter des tokens, clés, consommation, portefeuille, support), bouton « Acheter des tokens » quand le solde est épuisé (erreur 429). Spécification côté site : [docs/SITE_INTEGRATION.md](docs/SITE_INTEGRATION.md).
- **Solde** du compte affiché en haut (via `GET /v1/account`).
- **Instructions personnalisées**, couleur d'accent, fond animé, largeur du fil, disposition onglets / historique.
- La clé API est **chiffrée** avec Windows DPAPI (liée à ta session Windows) et n'est envoyée qu'à l'URL de l'API.

## Données locales

`%APPDATA%\CamraClient\` : `settings.json` (réglages, clé chiffrée) et `sessions\*.json` (une conversation par fichier).

## Compiler

Prérequis : SDK .NET 11.

```powershell
./build.ps1
```

Le script publie `release/CamraClient.exe` (fichier unique, autonome, compressé).

## Tester sans consommer de tokens

```powershell
python tools/mock_api.py 8787
$env:CAMRA_BASE_URL="http://127.0.0.1:8787/v1"; $env:CAMRA_API_KEY="test"; $env:CAMRA_DATA_DIR="$env:TEMP\camra-test"; ./release/CamraClient.exe
```

Pour tester la connexion au site, ne mets pas `CAMRA_API_KEY` et ajoute `$env:CAMRA_SITE_URL="http://127.0.0.1:8787"` : la fausse API simule aussi `/api/app/link/*`.

Variables reconnues : `CAMRA_BASE_URL`, `CAMRA_SITE_URL`, `CAMRA_API_KEY`, `CAMRA_DATA_DIR`.

## Architecture

| Fichier | Rôle |
|---|---|
| `src/Program.cs` | Fenêtre WinForms + WebView2, sert l'interface embarquée sur `https://app.camra.local/` |
| `src/Bridge.cs` | Pont JSON-RPC entre l'interface et .NET (réglages, sessions, dialogues, chat) |
| `src/Agent.cs` | Boucle de l'agent : appels streamés, outils, autorisations, compaction |
| `src/Tools.cs` | Implémentation des outils (fichiers, recherche, PowerShell) |
| `src/ApiClient.cs` | Client HTTP : `/models`, `/account`, `/chat/completions` (SSE) |
| `src/Store.cs` | Persistance des réglages et des conversations, chiffrement DPAPI de la clé |
| `src/wwwroot/` | Interface (HTML/CSS/JS sans dépendance) |
| `tools/` | Générateur d'icône, fausse API pour les tests |
