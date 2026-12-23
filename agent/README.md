# Camra agent for GitHub

Ask for a change in an issue, turn your computer off, and read the pull request later. Camra works in GitHub Actions, on your repository, with your own Camra key: the tokens come out of the balance of your [camra.fr](https://camra.fr) account.

## Set up

1. On [camra.fr](https://camra.fr/panel/?tab=keys), create a key just for GitHub.
2. In your repository: **Settings > Secrets and variables > Actions > New repository secret**, name `CAMRA_KEY`, value = the key.
3. **Settings > Actions > General**: tick **Allow GitHub Actions to create and approve pull requests**. Without it, Camra gives you a link to open the pull request yourself.
4. Add the file `.github/workflows/camra-agent.yml` to the default branch:

```yaml
name: Camra agent
on:
  issue_comment:
    types: [created]
  workflow_dispatch:
    inputs:
      request:
        description: What should Camra do?
        required: true
permissions:
  contents: write
  issues: write
  pull-requests: write
concurrency: camra-${{ github.event.issue.number || github.run_id }}-${{ startsWith(github.event.comment.body, '/camra') || github.run_id }}
jobs:
  agent:
    if: github.event_name == 'workflow_dispatch' || (!github.event.issue.pull_request && startsWith(github.event.comment.body, '/camra'))
    runs-on: ubuntu-latest
    timeout-minutes: 45
    steps:
      - uses: camraa/camraclient/agent@agent-v1
        with:
          api-key: ${{ secrets.CAMRA_KEY }}
```

## Use

- **In an issue**, comment `/camra` to have it done, or add details: `/camra fix it and add a test`. It works from the GitHub app on a phone. Camra answers in the issue when the pull request is ready.
- **To correct the result**, comment `/camra ...` again in the same issue: the open pull request is updated.
- **Without an issue**: Actions > Camra agent > Run workflow.
- **For a question**, `/camra how does the login work?` gets an answer and changes nothing.

On a pull request, `/camra` asks for a [review](../review/README.md) if you installed it.

## Options (`with:`)

| Name | Default | |
|---|---|---|
| `model` | `camra-gpt` | `camra-gpt`, `camra-arion` or `camra-beast` |
| `effort` | the model's | `low`, `medium` or `high` |
| `language` | the request's | For example `French` |
| `instructions` | | Rules of the project: how to run the tests, what not to touch |
| `image` | chosen from your files | Docker image the commands run in, for example `python:3.13` |
| `max-minutes` | `30` | Longest time for one request. Keep the `timeout-minutes` of the workflow about 15 minutes higher |
| `max-tokens` | `2000000` | Most tokens read and written for one request, before the rate of the model |

## Good to know

- **Nothing is merged.** Read the pull request before you merge it: AI can be wrong.
- **Who can start it**: only people who can write to the repository.
- **Cost**: tokens of your Camra balance, plus the minutes of GitHub Actions. They are free for public repositories; private ones have a [monthly allowance](https://docs.github.com/en/billing/concepts/product-billing/github-actions).
- **When it stops early** (time, tokens, empty balance), the work done so far is kept in a pull request marked `[unfinished]`.
- **What is sent** to `api.camra.fr`: the issue, the comments of the people of the repository, the files Camra reads and the output of its commands. A secret written in a file of the repository can be read too.
- **Protection**: each command runs in its own Docker container, which only has a copy of the project. It has neither your Camra key, nor the GitHub token, nor the secrets of the repository. It does have Internet access, to install packages.
- **Limits**: Linux only. Services such as a database are not started. Files in `.github/workflows` are never changed. Git LFS files and submodules are not downloaded.
- **Your own checks** may wait for your approval on a pull request opened by GitHub Actions: this is a rule of GitHub.

---

## En français

Demande une modification dans une issue, éteins ton ordinateur et lis la pull request plus tard. Camra travaille dans GitHub Actions, avec ta propre clé : les tokens sont pris sur le solde de ton compte camra.fr.

1. Sur [camra.fr](https://camra.fr/panel/?tab=keys), crée une clé réservée à GitHub.
2. Dans ton dépôt : **Settings > Secrets and variables > Actions > New repository secret**, nom `CAMRA_KEY`, valeur = la clé.
3. **Settings > Actions > General** : coche **Allow GitHub Actions to create and approve pull requests**.
4. Ajoute le fichier `.github/workflows/camra-agent.yml` ci-dessus à la branche par défaut.

Dans une issue, commente `/camra`, avec des détails si tu veux : `/camra corrige et ajoute un test`. Camra répond dans l'issue quand la pull request est prête. Commente de nouveau pour la faire corriger. Rien n'est fusionné sans toi, et seules les personnes qui peuvent écrire dans le dépôt peuvent lancer Camra.

---

## Publish (Camra team)

After the merge into `main`: `git tag -f agent-v1 && git push -f origin agent-v1`. The tag does not start a release. Tests: `node --test agent/test/agent.test.js` on Linux with Docker.
