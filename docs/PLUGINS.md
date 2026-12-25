# Écrire un plugin CAMRA

Un plugin est un dossier, publié sur GitHub (dépôt public) ou gardé sur le PC. On l'installe dans **Extensions → Plugins**, avec le lien du dépôt ou du dossier.

Le plus simple : **Extensions → Plugins → Créer un plugin**. Un formulaire pour les commandes, les skills et les serveurs MCP, et l'app écrit les fichiers ci-dessous. « Ouvrir le dossier » les montre, pour les compléter (agents, hooks) ou les publier.

```
mon-plugin/
  camra-plugin.json          obligatoire
  skills/<nom>/SKILL.md      des instructions, appelées avec $nom ou choisies par l'agent
  commands/<nom>.md          des commandes, tapées /nom dans le champ de saisie
  agents/<nom>.md            des rôles pour les sous-agents, qui peuvent seulement lire
  .mcp.json                  des serveurs MCP (ou « mcpServers » dans camra-plugin.json)
```

`SKILL.md`, les commandes et les agents commencent par un en-tête :

```
---
name: relecteur
description: quand l'utiliser, en une ligne
---
Les instructions…
```

Dans une commande, `$ARGUMENTS` est remplacé par ce qui est tapé après `/nom` (sans lui, ce texte est ajouté à la fin). Si l'app ou un autre plugin a déjà ce nom, la commande devient `/plugin-nom`.

`camra-plugin.json` :

```json
{
  "name": "mon-plugin",
  "version": "1.0.0",
  "author": "Moi",
  "description": "Ce que fait le plugin.",
  "mcpServers": {
    "exemple": { "command": "node", "args": ["${CAMRA_PLUGIN_ROOT}/serveur.js"], "env": { "CLE": "${CLE_API}" } }
  },
  "hooks": [
    {
      "name": "Mettre en forme",
      "when": "after",
      "on": "files",
      "files": "*.py",
      "command": { "windows": "ruff format $env:CAMRA_FILE", "unix": "ruff format \"$CAMRA_FILE\"" },
      "timeout": 60
    }
  ]
}
```

- `${CAMRA_PLUGIN_ROOT}` devient le dossier du plugin installé. Un autre `${NOM}` dans un serveur MCP est demandé à l'installation ; `${NOM:-valeur}` a une valeur par défaut.
- Un dossier fait pour un autre agent, avec `.claude-plugin/plugin.json`, s'installe aussi : ses skills, commandes, agents et serveurs MCP sont repris, pas ses hooks.

## Hooks

| Champ | Valeurs |
|---|---|
| `when` | `before` : avant l'action, un code de sortie autre que 0 la refuse. `after` : après l'action, un échec est montré à l'agent. `end` : quand l'agent a fini, s'il a fait au moins une action. |
| `on` | `all`, `files` (écrire, modifier), `commands`, `mcp`, `browser`. Lire et chercher ne lancent aucun hook. |
| `files` | Pour `files` seulement : `*.py, src/*.js`. Vide = tous. |
| `command` | Une commande PowerShell (Windows), zsh (macOS) ou bash (Linux), ou `{ "windows", "unix" }`. Lancée dans le dossier du projet. |
| `timeout` | En secondes, 60 par défaut, 600 au plus. |

La commande reçoit `CAMRA_HOOK`, `CAMRA_TOOL`, `CAMRA_FILE` (chemin complet), `CAMRA_DETAIL` (commande, adresse…), `CAMRA_PROJECT` et `CAMRA_PLUGIN_ROOT`. Elle les lit comme des variables : rien n'est écrit dans son texte.

Un hook `before` sur `files` ne voit que les outils de fichiers : une commande peut aussi écrire un fichier.

## Sécurité

- CAMRA montre chaque commande et chaque adresse avant l'installation, et n'installe que ce qui a été montré. Une mise à jour repasse par le même écran.
- Ouvrir un projet n'installe jamais rien, et l'agent ne peut ni installer un plugin ni ajouter un hook.
- Une conversation qui charge un skill, une commande ou un agent d'un plugin écrit par une autre personne demande l'accord avant chaque action. Chaque appel à ses serveurs MCP aussi, sans autorisation permanente possible.
- Un plugin écrit dans l'app est considéré comme celui de l'utilisateur. L'agent ne peut pas modifier ses fichiers.
- Un hook accepté se lance ensuite sans redemander, avec les droits de l'utilisateur.

Les plugins livrés avec l'app sont dans [`plugins/`](../plugins).
