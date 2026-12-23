# CAMRA in the terminal

The CAMRA models (**camra-gpt**, **camra-arion**, **camra-beast**) in your terminal, on Windows, Mac and Linux. Needs Node.js 20 or later and a [camra.fr](https://camra.fr) account with tokens.

```sh
cd my-project
camra                                   # conversation, with the agent
camra "why does the build fail?"        # the same, with a first message
git diff | camra -p "review this"       # one answer, then leaves
camra -p "fix the tests" --allow-edits  # for a script: edits allowed, commands refused
```

The first start opens camra.fr to sign in. `camra --help` and `/help` list everything.

- **Agent**: reads the folder, edits files and runs commands. You see each change and each command before it happens, and you allow or refuse it. `/undo` undoes the last change to a file.
- **`@file`** in a message sends the file with it (Tab completes the name).
- **Conversations** are kept for each folder: `camra -c` goes on with the last one, `/resume` lists them.
- **`camra -p`** never asks: without `--allow-edits` or `--allow-commands`, changes and commands are refused. Only the answer goes to the standard output.
- Project rules: `CAMRA.md`, `AGENTS.md` or `CLAUDE.md` in the folder is given to the agent.
- 8 languages, following the system (`CAMRA_LANG=fr` to choose).

**Your data**: messages, the files you name and what the agent reads go to `api.camra.fr`. The key, the settings and the conversations stay in `~/.config/camra/cli`, in files only your user can read; the key is not encrypted. No statistics are sent.

Variables: `CAMRA_API_KEY` (used instead of the account signed in), `CAMRA_LANG`, `CAMRA_CLI_DIR` (another folder for the data), `CAMRA_BASE_URL` and `CAMRA_SITE_URL` (tests), `NO_COLOR`.

---

## En français

Les modèles CAMRA (**camra-gpt**, **camra-arion**, **camra-beast**) dans ton terminal, sous Windows, Mac et Linux. Il faut Node.js 20 ou plus et un compte [camra.fr](https://camra.fr) avec des tokens.

```sh
cd mon-projet
camra                                          # conversation, avec l'agent
camra "pourquoi la compilation échoue ?"       # pareil, avec un premier message
git diff | camra -p "relis ces changements"    # une réponse, puis quitte
camra -p "corrige les tests" --allow-edits     # pour un script : modifications permises, commandes refusées
```

Le premier lancement ouvre camra.fr pour te connecter. `camra --help` et `/help` donnent toute la liste.

- **Agent** : lit le dossier, modifie les fichiers et lance des commandes. Tu vois chaque modification et chaque commande avant, et tu autorises ou refuses. `/undo` annule la dernière modification d'un fichier.
- **`@fichier`** dans un message envoie le fichier avec (Tab complète le nom).
- **Conversations** gardées pour chaque dossier : `camra -c` continue la dernière, `/resume` les liste.
- **`camra -p`** ne pose jamais de question : sans `--allow-edits` ou `--allow-commands`, les modifications et les commandes sont refusées. Seule la réponse va sur la sortie standard.
- Règles du projet : `CAMRA.md`, `AGENTS.md` ou `CLAUDE.md` dans le dossier est donné à l'agent.

**Tes données** : les messages, les fichiers que tu nommes et ce que lit l'agent partent vers `api.camra.fr`. La clé, les réglages et les conversations restent dans `~/.config/camra/cli`, dans des fichiers lisibles par ton seul utilisateur ; la clé n'est pas chiffrée. Aucune statistique n'est envoyée.
