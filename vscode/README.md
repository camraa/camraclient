# CAMRA for VS Code

The CAMRA models (**camra-gpt**, **camra-arion**, **camra-beast**) in your editor.

- **Chat** in the side bar, with the files or the selection you add to it.
- **Agent**: reads the project, edits files and runs commands. You see each change as a diff and each command before it happens, and you allow or refuse it. `Ctrl+Z` undoes an edit.
- **Edit the selection** (`Shift+Alt+E`): say what should change, check the diff, apply.
- **Right-click** on code: explain, fix, write tests, add to the chat (`Shift+Alt+Q`). The light bulb on an error offers "Fix with CAMRA".
- Project rules: `CAMRA.md`, `AGENTS.md` or `CLAUDE.md` at the root of the project is given to the agent.
- 8 languages, following the language of VS Code.

You need a [camra.fr](https://camra.fr) account with tokens: click **Sign in with camra.fr** in the CAMRA view. It is the same account and balance as the desktop app.

**Your data**: messages, the files you add and what the agent reads go to `api.camra.fr`. The API key is kept in the secret storage of your system. Conversations stay on this computer. The extension sends no statistics.

---

## En français

Les modèles CAMRA (**camra-gpt**, **camra-arion**, **camra-beast**) dans ton éditeur.

- **Chat** dans la barre latérale, avec les fichiers ou la sélection que tu y ajoutes.
- **Agent** : lit le projet, modifie les fichiers et lance des commandes. Tu vois chaque modification (différences) et chaque commande avant, et tu autorises ou refuses. `Ctrl+Z` annule une modification.
- **Modifier la sélection** (`Maj+Alt+E`) : dis ce qu'il faut changer, vérifie les différences, applique.
- **Clic droit** sur du code : expliquer, corriger, écrire des tests, ajouter au chat (`Maj+Alt+Q`). L'ampoule sur une erreur propose « Corriger avec CAMRA ».
- Règles du projet : `CAMRA.md`, `AGENTS.md` ou `CLAUDE.md` à la racine est donné à l'agent.

Il faut un compte [camra.fr](https://camra.fr) avec des tokens : clique **Se connecter avec camra.fr** dans la vue CAMRA. C'est le même compte et le même solde que l'app de bureau.

**Tes données** : les messages, les fichiers ajoutés et ce que lit l'agent partent vers `api.camra.fr`. La clé API est gardée dans le stockage sécurisé de ton système. Les conversations restent sur cet ordinateur. L'extension n'envoie aucune statistique.
