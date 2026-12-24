# CAMRA for IDA and Ghidra

Right-click in a function, **Analyse with CAMRA…** (`Ctrl+Alt+Shift+C`), then **Analyse**: the CAMRA models explain the function and propose a name for it, names for its variables, and comments. Nothing changes in your database before you click **Apply**: uncheck or correct any proposal first. **Undo** takes the changes back.

- One analysis is one call to the model, counted on the balance of your [camra.fr](https://camra.fr) account. The window shows what it used. A result stays in the window until you close the program, so you can come back to it without paying again.
- A name or a comment you wrote yourself is never replaced unless you check it: comments are added under yours.
- Sent to `api.camra.fr`: the decompiled code of the function (the assembly if there is no decompiler), its name, its prototype, the names of the functions around it, the type of file. Never the file itself.
- The key is in `~/.config/camra/reverse/settings.json`, readable by you only, shared by the two plugins. The names you apply are also written in the analysis project of the CAMRA app (`~/.config/camra/analyses`).
- Only for software you have the right to study: malware analysis, defence, CTF, your own programs. Never to bypass an anti-cheat, a DRM or another protection (terms of camra.fr, section 9).

**IDA** 9.0 or later (IDA Pro or IDA Home: [IDA Free accepts neither IDAPython nor plugins](https://docs.hex-rays.com/editions-and-licenses/ida-features-by-edition), use Ghidra). Beta: tested in a simulated IDA only, not yet in the real one. Unzip `camra-ida.zip` in the `plugins` folder of your IDA user folder (`%APPDATA%\Hex-Rays\IDA Pro\plugins` on Windows, `~/.idapro/plugins` elsewhere), or run `hcli plugin install camra-ida.zip`, then restart IDA.

**Ghidra** 11.4 or later. In the project window: *File, Install Extensions*, the green `+`, `camra-ghidra.zip`, then restart Ghidra. If your version is not the one in the file, Ghidra asks: *Install Anyway*. If the menu is not there, check CamraPlugin in the CodeBrowser: *File, Configure, Ghidra Core*.

## En français

Clic droit dans une fonction, **Analyser avec CAMRA…**, puis **Analyser** : explication, nom de la fonction et des variables, commentaires. Rien ne change avant **Appliquer** : décochez ou corrigez d’abord ce que vous voulez. **Annuler** reprend tout. Une analyse = un seul appel au modèle, compté sur votre solde camra.fr.

- **IDA** 9.0 ou plus récent (IDA Pro ou IDA Home ; IDA Free n’accepte pas les plugins, prenez Ghidra). Bêta : testé seulement dans une IDA simulée, pas encore dans la vraie. Installation : décompresser `camra-ida.zip` dans le dossier `plugins` de votre dossier utilisateur IDA, puis redémarrer IDA.
- **Ghidra** 11.4 ou plus récent : *File, Install Extensions*, `+`, `camra-ghidra.zip`, puis redémarrer Ghidra. Si Ghidra signale une autre version : *Install Anyway*.

## Development

| Folder | What it is |
|---|---|
| `shared/` | Instructions given to the model and texts in 8 languages, put in both packages |
| `ida/` | Python, no dependency. `core.py`: account, API, answer. `database.py`: the IDA API. `panel.py`: the window |
| `ghidra/` | The same in Java: `Core`, `Programs`, `CamraProvider` |

`python -m unittest discover -s reverse/ida/tests` (needs PySide6, or PyQt5 with `CAMRA_TEST_IDA=9.1`) runs the IDA plugin against a fake IDA: the real one needs a licence, so **try each version by hand in IDA before publishing it**. `python reverse/package.py dist` makes `camra-ida.zip`.

`GHIDRA_INSTALL_DIR=<Ghidra> gradle buildExtension testJar` in `ghidra/`, then `tests/run.sh <Ghidra>`: installs the extension and tests it in this Ghidra, on Linux. Build with the oldest supported Ghidra, for Java 21: the same jar runs in the later ones.
