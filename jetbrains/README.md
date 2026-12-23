# CAMRA for JetBrains IDEs

The CAMRA models (**camra-gpt**, **camra-arion**, **camra-beast**) in IntelliJ IDEA, PyCharm, WebStorm, PhpStorm, Rider, CLion, GoLand, RustRover, Android Studio… version 2024.3 or later.

- **Chat** in a tool window on the right, with the files or the selection you add to it.
- **Agent**: reads the project, edits files and runs commands. You see each change as a diff and each command before it happens, and you allow or refuse it. `Ctrl+Z` undoes an edit.
- **Edit the selection** (`Shift+Alt+W`): say what should change, check the diff, apply.
- **Right-click** on code, menu CAMRA: explain, fix, write tests, add to the chat (`Shift+Alt+Q`). `Alt+Enter` on an error offers "Fix with CAMRA".
- Project rules: `CAMRA.md`, `AGENTS.md` or `CLAUDE.md` at the root of the project is given to the agent.
- 8 languages: the one of the IDE, else the one of the system, or your choice in Settings, Tools, CAMRA.

**Install**: Settings, Plugins, gear, *Install Plugin from Disk…*, then choose `camra-jetbrains.zip` (do not unzip it).

You need a [camra.fr](https://camra.fr) account with tokens: click **Sign in with camra.fr**. Messages, the files you add and what the agent reads go to `api.camra.fr`. The API key is kept in the password store of the IDE. Conversations stay on this computer. The plugin sends no statistics.

## En français

Les modèles CAMRA dans les IDE JetBrains (2024.3 ou plus récent) : chat dans un panneau à droite, agent qui modifie les fichiers et lance des commandes avec ton accord, modification de la sélection (`Maj+Alt+W`), clic droit sur du code, menu CAMRA.

**Installer** : Settings, Plugins, roue dentée, *Install Plugin from Disk…*, puis choisir `camra-jetbrains.zip` (sans le décompresser).

## Development

The page of the chat (`chat.js`, `chat.css`, `md.js`) and the translations are those of `../vscode`, copied by the build: change them there. Texts that only exist here are in `src/main/resources/l10n/jetbrains.json`.

| Command | What it does |
|---|---|
| `./gradlew test` | Unit tests, then the plugin in a real project of the IDE with a fake API |
| `./gradlew runIde` | Opens an IDE with the plugin |
| `./gradlew buildPlugin` | `build/distributions/camra-jetbrains.zip` |
| `./gradlew verifyPlugin` | Looks for incompatibilities with the supported IDE versions |

Java 21 is needed. `-PlocalIde=<folder of an IDE>` uses an IDE that is already there instead of downloading one.
