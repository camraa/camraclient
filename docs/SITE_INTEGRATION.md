# Liaison camra.fr ↔ CAMRA Client (spécification côté site)

À implémenter sur le site (Pi). L'application de bureau est déjà prête : elle attend exactement ce qui suit.
Base du site : `https://camra.fr` (modifiable dans l'app : Réglages → Compte & clé API → Adresse du site).

## 1. Connexion « Se connecter avec camra.fr » (flux à code, type device-code)

### `POST /api/app/link/start`
Pas d'authentification. Corps JSON envoyé par l'app :
```json
{ "client": "camra-desktop", "version": "0.1.0", "device_name": "NOM-DU-PC" }
```
Réponse `200` :
```json
{
  "code": "secret long aléatoire (≥ 32 caractères), jamais affiché",
  "user_code": "WXYZ-4821",
  "verify_url": "https://camra.fr/app/link?code=WXYZ-4821",
  "interval": 3,
  "expires_in": 600
}
```
- `code` : secret de l'appareil, utilisé seulement pour `poll`. Stocker son **hash**.
- `user_code` : 8 caractères lisibles (sans 0/O/1/I), affiché dans l'app ET sur la page web pour que le client vérifie que c'est le même.
- L'app ouvre `verify_url` dans le navigateur. Si `verify_url` est absent, l'app ouvre `/app/link?code=<user_code>`.
- Limiter : 10 démarrages / IP / 10 min (sinon `429`).

### Page `GET /app/link?code=XXXX-XXXX`
- Sans session → redirection vers `/login` (Discord) puis retour ici.
- Affiche : « L'application CAMRA sur **NOM-DU-PC** demande l'accès à ton compte », le `user_code` en grand, et la **liste des clés API du client** (nom + clé masquée + solde si connu) pour choisir laquelle donner à l'app. S'il n'a aucune clé : message + bouton vers `/panel?tab=subscriptions` (acheter un pack) ou `/panel?tab=keys` (demander une clé).
- Boutons **Autoriser** / **Refuser** → marquent la demande `approved` (avec l'id de la clé choisie) ou `denied`.
- Code inconnu ou expiré → message d'erreur.

### `POST /api/app/link/poll`
Corps : `{ "code": "<code>" }`. L'app appelle toutes les `interval` secondes, au plus 15 minutes.
Réponses `200` :
```json
{ "status": "pending" }
{ "status": "denied" }
{ "status": "expired" }
{ "status": "approved", "api_key": "<clé API complète du client>", "key_name": "PC bureau",
  "user": { "name": "pseudo Discord", "avatar": "https://cdn.discordapp.com/avatars/…png" } }
```
- La réponse `approved` n'est donnée **qu'une seule fois**, puis la demande est supprimée (un second poll renvoie `expired`).
- Code inconnu → `404 {"error":"unknown code"}`. Erreurs 5xx/429 : l'app réessaie.
- L'app stocke la clé chiffrée (DPAPI) et ne l'envoie qu'à `api.camra.fr`.
- Journaliser dans l'admin : date, client, clé donnée, `device_name` (pour pouvoir révoquer).

Table suggérée : `app_links(id, code_hash, user_code, device_name, client_version, status, user_id, key_id, created_at, expires_at)`.

## 2. Liens profonds ouverts par l'app

L'app ouvre ces adresses dans le navigateur (elles doivent exister et rediriger vers `/login` sans session) :

| Bouton dans l'app | URL |
|---|---|
| Acheter des tokens (menu, solde, erreur 429, accueil) | `/panel?tab=subscriptions` |
| Mes clés API | `/panel?tab=keys` |
| Consommation | `/panel?tab=logs` |
| Portefeuille | `/panel?tab=wallet` |
| Support | `/panel?tab=support` |
| camra.fr (À propos) | `/` |

## 3. Onglet « Installation » (`/panel?tab=setup`)

Ajouter une entrée **« App de bureau »** en tête de liste (le document initial disait « sans l'app de bureau » : c'est maintenant à inclure) :
1. Télécharger : https://github.com/camraa/camraclient/raw/main/release/CamraClient.exe (Windows 10/11 x64, aucune installation).
2. Lancer `CamraClient.exe` → « Se connecter avec camra.fr » → valider sur la page qui s'ouvre.
3. Alternative : Réglages → Compte & clé API → coller la clé (pré-remplie avec la clé choisie dans le sélecteur de l'onglet).

Ajouter aussi un bouton « Télécharger l'app de bureau » sur la page d'accueil (section Comment ça marche ou CTA final) et dans le footer (Ressources).

### Retour après paiement (v0.3)
Quand l'app ouvre `/panel?tab=subscriptions` ou `/panel?tab=wallet`, elle ajoute `&from=app` et surveille le solde (`GET /v1/account` toutes les 15 s pendant 15 min, et au retour dans la fenêtre). Dès que le solde augmente, l'app affiche « Solde rechargé ✓ ». Côté site, **il suffit que le solde de `/v1/account` soit crédité dès la confirmation du paiement**. Optionnel : si `from=app`, la page de succès peut afficher « Tu peux retourner dans l'app CAMRA ».

## 4. Partage de conversation (v0.3) — `POST /api/app/share`

Bouton « Partager » de l'app. Authentifié par la clé API du client :

```
POST https://camra.fr/api/app/share
Authorization: Bearer <clé API camra du client>
Content-Type: application/json

{ "title": "Titre de la conversation", "model": "gpt-6.2-astra", "markdown": "# Titre\n\n**Toi :** …\n\n**GPT-6.2 Astra :** …" }
```

Réponse `200` : `{ "url": "https://camra.fr/s/<id>" }`.

À faire côté site :
- vérifier la clé (même table que l'API), lier le partage au compte ; limiter la taille (`markdown` ≤ 1 Mo) et le débit (ex. 30 partages / heure / compte) ;
- stocker `title`, `model`, `markdown`, date ; id aléatoire non devinable (≥ 10 caractères) ;
- page publique `GET /s/<id>` : rendu Markdown **assaini** (pas de HTML brut ni de scripts), `noindex`, titre, modèle, date, CTA « Essayer CAMRA » ;
- dans le panel : liste « Mes partages » avec bouton Supprimer (→ 404 ensuite).

Tant que la route renvoie 404/405, l'app affiche « Le partage n'est pas encore disponible » et propose l'export en page web.

## 5. API utilisée par l'app
- `GET /v1/account` (solde) et `GET /v1/models` avec la clé du client.
- `POST /v1/audio/transcriptions` (v0.3, dictée vocale) : format OpenAI multipart — `file` (WAV 16 kHz mono), `model` (`whisper-1` par défaut, modifiable dans l'app), `language`, `response_format=json` → `{ "text": "…" }`. À router vers un modèle de transcription en amont et facturer selon la durée. Si la route n'existe pas, l'app utilise la reconnaissance vocale de Windows.
- Recherche web de l'agent : faite directement par l'app (DuckDuckGo), rien côté site.
