# Camra review for GitHub

Camra reads each pull request and comments on the lines that look wrong. It runs in GitHub Actions, on your repository, with your own Camra key: the tokens come out of the balance of your [camra.fr](https://camra.fr) account.

## Set up

1. On [camra.fr](https://camra.fr/panel/?tab=keys), create a key just for GitHub. You can then follow or revoke it on its own.
2. In your repository: **Settings > Secrets and variables > Actions > New repository secret**, name `CAMRA_KEY`, value = the key.
3. Add the file `.github/workflows/camra.yml` to the default branch:

```yaml
name: Camra
on:
  pull_request:
    types: [opened, ready_for_review]
  issue_comment:
    types: [created]
permissions:
  pull-requests: write
jobs:
  review:
    if: github.event_name == 'pull_request' || (github.event.issue.pull_request && startsWith(github.event.comment.body, '/camra'))
    runs-on: ubuntu-latest
    timeout-minutes: 15
    steps:
      - uses: camraa/camraclient/review@review-v1
        with:
          api-key: ${{ secrets.CAMRA_KEY }}
```

A review starts when a pull request is opened or leaves draft. To start another one, comment `/camra`, with a request if you want: `/camra look at the SQL queries`. For a review at every push, add `synchronize` to `types` (each review costs tokens).

## Options (`with:`)

| Name | Default | |
|---|---|---|
| `model` | `camra-gpt` | `camra-gpt`, `camra-arion` or `camra-beast` |
| `language` | the pull request's | For example `French` |
| `instructions` | | What matters in your project, what to ignore |
| `max-diff` | `120000` | Most characters of changes sent. Files that do not fit are listed in the review |

## Good to know

- **Camra only comments.** It never approves, blocks, merges or changes code. It can be wrong or miss a bug.
- **What is sent** to `api.camra.fr`: the title, the description and the changed lines. Not the rest of the repository. Lock files, minified files, `dist/`, `vendor/`, and files that usually hold secrets (`.env`, `*.pem`...) are not sent. A secret written in another file is sent like the rest.
- **The code of the pull request is never downloaded or run.**
- **Forks and Dependabot**: GitHub does not give them your key, so nothing starts by itself. Comment `/camra` to start the review.
- **Who can spend your tokens**: people who can push to the repository, and with `/camra` its owner, members and collaborators. Do not use `pull_request_target`, the action refuses it.
- Empty balance or outage: a warning in the run, the pull request does not turn red.

---

## En français

Camra relit chaque pull request et commente les lignes qui posent problème, avec ta propre clé : les tokens sont pris sur le solde de ton compte camra.fr.

1. Sur [camra.fr](https://camra.fr/panel/?tab=keys), crée une clé réservée à GitHub.
2. Dans ton dépôt : **Settings > Secrets and variables > Actions > New repository secret**, nom `CAMRA_KEY`, valeur = la clé.
3. Ajoute le fichier `.github/workflows/camra.yml` ci-dessus à la branche par défaut.

Une relecture part à l'ouverture d'une pull request. Pour en relancer une, commente `/camra`, avec une demande si tu veux : `/camra regarde les requêtes SQL`. Camra commente seulement : il n'approuve, ne bloque et ne modifie rien. Seuls le titre, la description et les lignes modifiées sont envoyés à `api.camra.fr`.
