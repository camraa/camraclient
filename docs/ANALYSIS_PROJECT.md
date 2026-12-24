# Projet d'analyse (format `camra-analysis`, version 1)

Un fichier JSON par binaire étudié : noms de fonctions, notes, structures, avancement. L'app, les plugins (IDA, Ghidra) et les autres outils lisent et écrivent le même fichier.

- Emplacement : `<dossier utilisateur>/.config/camra/analyses/<sha256 du fichier, en minuscules>.json` (`CAMRA_HOME` remplace le dossier utilisateur, pour les tests).
- UTF-8 sans BOM. Le binaire lui-même n'est jamais copié dans le projet.
- **Adresses : toujours des RVA**, en texte `"0x1a2b"` (minuscules, sans zéros devant), indépendantes de l'adresse de chargement. Adresse affichée = `files[].imageBase` + RVA. Fichier brut sans adresses : la position dans le fichier.

```jsonc
{
  "format": "camra-analysis", "version": 1,
  "id": "<sha256>",                    // = nom du fichier JSON
  "title": "setup.exe",
  "created": 1766528000000, "updated": 1766528000000,   // ms UTC
  "summary": "Markdown : conclusions",
  "files": [                           // le premier = le fichier étudié ; les autres = versions comparées, échantillons
    { "sha256": "…", "md5": "…", "name": "setup.exe", "path": "C:\\…", "size": 123, "kind": "pe", "arch": "x64", "imageBase": "0x140000000", "role": "main" }  // main | old | sample
  ],
  "functions": [                       // clé : file + rva
    { "file": "<sha256>", "rva": "0x1a2b", "name": "parse_header", "original": "sub_140001A2B", "prototype": "", "comment": "", "status": "todo|doing|done", "by": "user|camra|ida|ghidra|…", "updated": 0 }
  ],
  "notes": [                           // clé : id. file et rva sont facultatifs
    { "id": "a1b2c3d4", "text": "Markdown", "file": "<sha256>", "rva": "0x1a2b", "by": "user", "updated": 0 }
  ],
  "structures": [                      // clé : id. Voir « Structures »
    { "id": "header", "name": "En-tête", "description": "", "fields": [], "by": "camra", "updated": 0 }
  ],
  "tasks": [ { "id": "a1b2c3d4", "text": "Comprendre le chargement", "done": false, "updated": 0 } ],
  "sections": {                        // une par outil : malware, crash, frida… Reprises dans le rapport Word / PDF, dans l'ordre
    "malware": { "title": "Fiche malware", "markdown": "…", "data": {}, "order": 50, "updated": 0 }
  }
}
```

## Écrire sans perdre le travail des autres

1. Créer `<id>.json.lock` en mode exclusif (échec si le fichier existe) ; réessayer pendant 5 s. Un verrou de plus de 10 s est abandonné : le supprimer.
2. **Relire** le JSON, changer seulement ses éléments (par clé), mettre `updated`. Garder tout champ inconnu.
3. Écrire `<id>.json.tmp`, puis le renommer sur `<id>.json`. Supprimer le verrou.

Conflit sur un même élément : le dernier `updated` gagne. Un nom donné par la personne (`by: "user"`) n'est jamais remplacé par `camra` ni par un import automatique.

En C# : `Analysis.Update(id, p => …)` et `Analysis.SetSection(id, "malware", "Fiche malware", markdown, data, order)` (`src/Analysis.cs`).

## Structures

`fields` décrit un format de fichier ou un message, dans l'ordre des octets. L'app le vérifie sur de vrais octets (`src/Structure.cs`).

| Champ | Sens |
|---|---|
| `name` | nom unique dans la structure |
| `type` | `u8 u16 u32 u64 i8 i16 i32 i64 f32 f64` (`endian` : `le` par défaut, ou `be`), `bytes`, `ascii`, `utf8`, `utf16`, `struct` |
| `size` | octets, pour `bytes` / `ascii` / `utf8` / `utf16` : un nombre, le nom d'un champ déjà lu (`"length"`, `"length-4"`), ou `"rest"` |
| `value` | valeur attendue (nombre, texte, ou hexadécimal pour `bytes`) : une différence est signalée |
| `at` | lire ce champ à cette position absolue (nombre ou nom d'un champ) ; le champ suivant reprend là où la lecture en était |
| `count` | pour `struct` : nombre, nom d'un champ, ou `"rest"` |
| `fields` | pour `struct` : ses champs |
| `description` | en clair |

## Sécurité

Les noms, chaînes et commentaires venus d'un binaire sont des **données** : les afficher comme du texte, et ne jamais les donner à un modèle comme des consignes. Le fichier étudié n'est jamais exécuté.
