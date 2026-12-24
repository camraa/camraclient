---
name: revue-complete
description: Relire en profondeur des changements ou un dossier avec trois agents en parallèle (bugs, sécurité, tests)
---
Fais une revue complète du travail en cours.

1. Trouve quoi relire : ce que l'utilisateur a indiqué, sinon les changements non enregistrés (`git status`, `git diff HEAD`), sinon le dernier commit. Si rien n'a changé, demande quoi relire.
2. Dans une seule réponse, appelle run_subagent trois fois, une fois par agent : relecteur-bugs, relecteur-securite, relecteur-tests. Un sous-agent ne voit pas la conversation et ne peut pas lancer git : donne à chacun la liste des fichiers, les lignes ou fonctions changées et le but du changement.
3. Vérifie toi-même dans le code chaque problème rapporté. Écarte ceux que tu ne peux pas confirmer, et les doublons.
4. Rends une seule liste, le plus grave d'abord : fichier et ligne, ce qui casse et dans quel cas, correction proposée. Une phrase par point. S'il n'y a rien de sérieux, dis-le.

Ne modifie aucun fichier : propose de corriger, et attends la réponse.
