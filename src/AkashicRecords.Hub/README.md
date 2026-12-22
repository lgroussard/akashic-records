# Akashic Hub — le serveur de synchronisation

Le hub est la source de vérité décrite dans `MOBILITE-SYNC.md` : le PC et le téléphone lui poussent
leurs modifications et lui tirent celles des autres. Il tourne sur le mini-PC, en service, sans écran.

Il est autonome : aucune référence vers l'app de bureau, rien à installer sur le mini-PC (pas de .NET).

**État** : en service sur le mini-PC. Les apps PC et téléphone s'y synchronisent, et on le joint aussi hors de la maison par Tailscale.

---

## 1. Préparer les fichiers (sur le PC de développement)

Depuis la racine du dépôt :

```
.\build-hub.ps1
```

Le script lance les tests puis publie dans `D:\workspace\akashic-hub\` :

| Dossier | Pour |
|---|---|
| `win-x64\` (+ `akashic-hub-win-x64.zip`) | mini-PC sous Windows |
| `linux-x64\` (+ `akashic-hub-linux-x64.zip`) | mini-PC sous Linux |

Chaque dossier contient le hub, son script d'installation et ce fichier (`LISEZMOI.md`).

## 2. Installer sur le mini-PC

### Sous Windows 11

1. Copier le dossier `win-x64` sur le mini-PC (clé USB, partage réseau), n'importe où.
2. Ouvrir **PowerShell en administrateur**, aller dans ce dossier, puis :

   ```
   powershell -ExecutionPolicy Bypass -File .\install-service.ps1
   ```

3. Le script affiche l'adresse du hub (`http://192.168.x.x:5199`) et un premier code d'appairage.

Ce que fait le script : copie le hub dans `C:\Program Files\AkashicHub`, garde les données à part dans
`C:\ProgramData\AkashicHub`, crée le service `AkashicHub` (démarre avec Windows, redémarre en cas de
panne, compte à droits réduits « Service local »), ouvre le port 5199 dans le pare-feu **pour les
réseaux privés seulement**, vérifie que le hub répond.

À régler une fois dans Windows, sinon le mini-PC s'endort et le téléphone ne trouve plus le hub :
*Paramètres > Système > Alimentation > Mise en veille : Jamais*. Et vérifier que le réseau de la
maison est bien classé « Privé » (le script prévient si ce n'est pas le cas).

Désinstaller : `powershell -ExecutionPolicy Bypass -File .\uninstall-service.ps1` (les données sont gardées).

### Sous Linux (Debian, Ubuntu… avec systemd)

1. Copier le dossier `linux-x64` sur le mini-PC.
2. Dans ce dossier :

   ```
   sudo bash install.sh
   ```

3. Le script affiche l'adresse du hub et un premier code d'appairage.

Ce que fait le script : copie le hub dans `/opt/akashic-hub`, garde les données dans
`/var/lib/akashic-hub`, crée l'utilisateur système `akashic` (sans connexion), installe le service
`akashic-hub` (démarre au boot, redémarre en cas de panne, accès disque limité à son dossier de données).

Si le pare-feu `ufw` est actif : `sudo ufw allow 5199/tcp`.
Journal du service : `journalctl -u akashic-hub -f`. Désinstaller : `sudo bash uninstall.sh` (les données sont gardées).

### Mettre à jour

Relancer `build-hub.ps1`, recopier le dossier, relancer le même script d'installation.
Les réglages (`hub.local.json`) et les données ne sont pas touchés.

## 3. Appairer un appareil

Le hub refuse tout appel de synchro sans jeton. Chaque appareil obtient le sien une fois, avec un
code à usage unique affiché **sur le mini-PC** :

| | Commande sur le mini-PC |
|---|---|
| Windows (PowerShell administrateur) | `& "C:\Program Files\AkashicHub\AkashicRecords.Hub.exe" pair` |
| Linux | `sudo -u akashic /opt/akashic-hub/AkashicRecords.Hub pair` |

Le code (8 chiffres) vaut 10 minutes et pour un seul appareil. L'appareil l'envoie avec son identifiant :

```
POST http://<adresse-du-hub>:5199/auth/pair
{ "code": "12345678", "device_id": "<GUID choisi par l'appareil>", "device_name": "Téléphone" }
→ { "device_id": "...", "token": "..." }
```

Le jeton est renvoyé une seule fois ; l'appareil le garde et l'envoie ensuite dans chaque appel :
`Authorization: Bearer <token>`. Cinq codes faux d'affilée grillent le code en attente.

Autres commandes (mêmes préfixes que ci-dessus) :

| Commande | Effet |
|---|---|
| `devices` | liste les appareils appairés et leur dernière visite |
| `revoke <device_id>` | coupe l'accès d'un appareil (téléphone perdu) |
| `config` | affiche les réglages réellement pris en compte |
| `status` | l'état du hub en un écran : le service répond-il (version, `head_seq`), version du programme, taille du dossier de données et place libre, dernière bonne sauvegarde, dernier problème de la boite mail (`LastProblem`), version de yt-dlp, appareils appairés et leur dernière visite. Code de sortie 1 si quelque chose demande un coup d'œil (service muet, sauvegarde de plus de 2 jours, disque presque plein) |

Pour vérifier le hub depuis un autre poste :
`http://<adresse-du-hub>:5199/health` dans un navigateur doit répondre `{"status":"ok",…}`.

## 4. Réglages

Par ordre de priorité croissante :

1. `hub.json` — valeurs livrées (remplacé à chaque mise à jour) ;
2. `hub.local.json` — réglages de cette machine, écrit par le script d'installation, jamais écrasé ;
3. variables d'environnement `AKASHIC_HUB_PORT`, `AKASHIC_HUB_LISTEN`, `AKASHIC_HUB_DATA`, `AKASHIC_HUB_ENTITY_TYPES` (liste séparée par des virgules), `AKASHIC_HUB_BLENDER` ;
4. ligne de commande `--Hub:Port=…`, `--Hub:Listen=…`, `--Hub:DataDir=…`.

| Clé (`Hub:`) | Défaut | Rôle |
|---|---|---|
| `Listen` | `0.0.0.0` | adresse d'écoute (toutes les interfaces : le téléphone doit l'atteindre) |
| `Port` | `5199` | port |
| `DataDir` | `hub-data` à côté de l'exécutable | dossier des données (les scripts d'installation le placent ailleurs) |
| `EntityTypes` | `["*"]` (dans `hub.json`) | types d'entités acceptés ; `"*"` accepte tout nom bien formé. Une liste dans `hub.local.json` remplace celle de `hub.json` |
| `MaxBlobMegabytes` | `16384` | taille maximale d'un média (vidéos comprises) |
| `PairCodeMinutes` | `10` | durée de vie d'un code d'appairage |
| `Downloads` | `true` | téléchargements de musique faits par le hub (tableau partagé `/downloads`) |
| `YtDlp` | vide | yt-dlp à lancer ; vide = le hub garde sa propre copie dans `<DataDir>/bin`, récupérée sur GitHub au premier usage et mise à jour chaque jour (variable `AKASHIC_HUB_YTDLP`) |
| `Ffmpeg` | vide | ffmpeg (fichier ou dossier) ; vide = celui du PATH (installé par `install.sh` sous Linux ; variable `AKASHIC_HUB_FFMPEG`) |
| `Blender` | `blender` | exécutable Blender pour convertir un `.blend` sélectionné en GLB à la demande ; variable `AKASHIC_HUB_BLENDER` |
| `DownloadArgs` | `-x --audio-format mp3 --embed-thumbnail --add-metadata` | arguments yt-dlp d'un téléchargement |

Après un changement : redémarrer le service (`Restart-Service AkashicHub` / `sudo systemctl restart akashic-hub`).

Dossier de données :

```
hub.db            journal (sync_log), état courant (entities), appareils (jetons hachés)
blobs\ab\abcd…    médias, un fichier par empreinte SHA-256
downloads.db      tableau des téléchargements (zones, titres demandés)
bin\yt-dlp        la copie de yt-dlp du hub
logs\hub-AAAA-MM-JJ.log   une ligne par requête (30 jours gardés)
```

**Sauvegarde** : chaque nuit, `deploy/linux/backup.sh` copie les bases et les fichiers du hub sur le disque externe branché au mini-PC (mise en place, une fois : `sudo bash setup-backup.sh`) et écrit son résultat dans `backup-status.json` ; les applis préviennent quand la dernière bonne copie a plus de 2 jours. Détails : `GUIDE-REPRISE.md` §4.2.

**Restauration**, sur une machine où `install.sh` a tourné : `sudo bash restore.sh STOCKAGE --dry-run`, puis sans `--dry-run` (le disque est lu en lecture seule ; refuse d'écraser des données déjà là sans `--force` ; saute et liste les fichiers illisibles ; compare le `head_seq` du service relancé à celui de la base remise). Détails et étapes à la main : `GUIDE-REPRISE.md` §6 (à la racine du dépôt).

## 5. API

Tout sauf `/health` et `/auth/pair` exige `Authorization: Bearer <token>` (sinon `401`). JSON en `snake_case`.

| Endpoint | Effet |
|---|---|
| `GET /health` | `{ status, version, head_seq, journal_id }`, sans jeton |
| `GET /server` | l'écran « Serveur » des applis : disque, place par catégorie, dernière sauvegarde (`backup`), appareils, travaux du hub (`ServerStatus.cs`) |
| `GET /server/backup` | seulement la dernière copie vers le disque externe, sans parcourir de dossier : `{ state, at, last_ok_at, message, bytes, files, disk_total, disk_free, seconds, days, alert }`. `alert` : pas de bonne copie depuis plus de 2 jours, ou jamais ; `days` : jours entiers depuis la dernière bonne copie. Un hub plus ancien répond `404` : les applis se taisent |
| `POST /auth/pair` | `{ code, device_id?, device_name? }` → `{ device_id, token }` ; `403` si le code est faux, expiré ou déjà utilisé |
| `POST /sync/push` | `{ mutations: [{ mutation_id, entity_type, entity_id, base_rev, payload, deleted }] }`. Par mutation : `accepted` (nouvelle `rev`, `seq`), `duplicate` (même `mutation_id` déjà validé : même réponse, aucune écriture) ou `conflict` (`base_rev` périmée, `current` = état du hub). L'auteur est l'appareil du jeton. |
| `GET /sync/pull?since=<seq>&limit=n` | lignes du journal après le curseur, dans l'ordre de `seq`, tombales comprises ; `next_cursor` est le prochain `since` |
| `GET /snapshot?limit=n[&entity_type=…][&after_type=…&after_id=…]` | état courant complet, paginé, tombales comprises. Prendre `head_seq` de la **première** page, lire toutes les pages (`next_after_type` / `next_after_id`), puis reprendre `pull` à ce `head_seq`. |
| `POST /media[?hash=<sha256>]` | corps = octets bruts. `201` si nouveau, `200` si déjà connu ; `400 hash_mismatch` si le contenu ne correspond pas à l'empreinte annoncée ; `413` au-delà de la limite |
| `GET /media/{hash}` (et `HEAD`) | le média ; immuable, `Range` accepté (reprise, lecture audio) |
| `POST /media/purge` | `{ items: [{ entity?, sync_id?, hash? }] }` : retrait immédiat, sans le délai du ménage. Supprime la ligne et ce que les apps suppriment avec elle (photos et observations d'une entrée, observations d'une photo, références, liens d'agenda), les listages `MediaFile` de ses fichiers (versions `.edit-` comprises) et des empreintes données si plus rien ne les utilise, puis les contenus et leurs aperçus. → `{ rows, files, blobs, bytes }` ; sans effet la seconde fois (voir `ContentRemoval.cs`) |
| `GET /downloads` | le tableau partagé : `{ enabled, tool, zones, jobs, folders }` (`folders` = dossiers de musique déjà au catalogue) |
| `POST /downloads/jobs` | `{ query, label, zone_id? }` ; `query` = un lien http(s) ou une recherche `ytsearch1:…`. Le hub attend 10 s (le temps de changer de zone), télécharge, garde le fichier et ajoute `MediaFile` + `MusicTrack` au catalogue (appareil `hub`) |
| `POST /downloads/jobs/{id}/zone`, `…/retry`, `DELETE /downloads/jobs/{id}`, `POST /downloads/clear-done` | ranger ailleurs, réessayer, retirer, vider les terminés |
| `POST /downloads/zones` | `{ name?, folder }` → la zone de ce dossier (réutilisée si elle existe) ; `POST /downloads/zones/{id}` `{ name }` renomme, `DELETE` retire. Une zone dont tous les titres sont téléchargés quitte le tableau d.elle-même. |

### Modèles 3D (optionnel)

Les Archives du PC peuvent lister les `.blend` et `.glb` d'un dossier du mini-PC. Un `.blend` est converti en GLB uniquement quand il est choisi : le hub lance Blender sans interface et sans exécution automatique de scripts, garde l'original intact, sert le résultat puis supprime le fichier temporaire. Le PC garde en cache le modèle sélectionné. Les GLB déjà présents sont servis directement.

Le service reste protégé par `ProtectHome=true` : un bind mount en lecture seule n'expose que le dossier choisi à son espace privé, et les ACL donnent à `akashic` le droit de lire les seuls `.blend` et `.glb`. Le script installe le paquet Blender avec apt s'il manque, puis configure le montage et redémarre le hub.

Après la mise à jour du hub, lancer une fois sur le mini-PC :

```sh
sudo bash setup-3d-models.sh "/home/lgroussard/fichiers/Documents/Créations personelles/blender"
```

Le dossier apparait dans `/var/lib/akashic-hub/3d-models-source` à l'intérieur du service. Relancer le script après l'ajout de nouveaux fichiers Blender ou GLB pour mettre à jour leurs ACL. Dans Archives, seules les conversions choisies sont téléchargées ; la conversion et l'aperçu sont limités à 512 Mo et 3 minutes.

## 6. Tester

```
& "C:\Program Files\dotnet\dotnet.exe" run --project src\AkashicRecords.Hub.SmokeTest
```

Démarre le vrai hub sur un port libre avec un dossier jetable et fait jouer des appareils simulés,
chacun appairé avec son jeton : idempotence, conflit, tombales, convergence (40 tirages aléatoires),
horloges, redémarrage, appairage et refus sans jeton, snapshot, blobs, second type d'entité, journal
de requêtes. Code de sortie 0 si tout passe.

## 7. Choix pris par défaut (section 9 du design, tous révisables)

1. Fusion : dernier gagnant **par entité** (le client en conflit repousse sa version entière sur la révision courante).
2. Rétention : 30 jours (annoncée ; aucune purge codée).
3. Langage : ASP.NET minimal API, .NET 8.
4. Hébergement : mini-PC à la maison (testé sur le PC d'abord).

## 8. Ce qui manque encore, volontairement

- HTTPS : le hub parle HTTP en clair. Sur le réseau de la maison le jeton protège l'accès mais circule en clair ; par Tailscale (l'accès hors de la maison, en place), c'est chiffré.
- Purge des tombales : aucune (elles restent dans le journal ; l'ancien réglage `RetentionDays`, jamais appliqué, a été retiré). Les fichiers que plus rien n'utilise, eux, sont déjà effacés après `DeleteAfterDays` jours (`BlobCleaner.cs`).
- Refus d'un curseur trop ancien (`pull` → « repars du snapshot ») : inutile tant qu'aucune purge n'existe.

## Écarts par rapport au design

- `sync_log` a une colonne en plus, `mutation_id` (unique) : c'est elle qui rend le renvoi d'un lot sans effet.
- `entity_id` est une chaîne émise par le client (un GUID), pas le `Id` entier auto-incrémenté des tables actuelles.
- Le hub ne valide pas le contenu des payloads ni l'intégrité des graphes (canevas) : il stocke du JSON par type.

## Calcul partagé (agrandissement d'images)

Le hub garde le modèle d'agrandissement (un seul : NomosWebPhoto, fichier `.onnx`) dans
`<DataDir>/compute/models`, et la liste des demandes dans `compute.db`. Le moteur (ONNX Runtime) est intégré au
hub et à l'app PC : rien d'autre à installer. Un PC appairé qui fait tourner Akashic demande du travail
(`POST /compute/claim`), récupère le modèle auprès du hub la première fois, calcule sur sa carte graphique et
renvoie le résultat, qui reste sur le hub. Le hub calcule lui-même (sur son processeur, beaucoup plus lentement)
les modèles listés dans `ComputeHubModels` (par défaut `nomos-webphoto-4x`), seulement quand aucun appareil
capable n'est là. Le téléphone demande et regarde, il ne calcule jamais.

Mise en place (une fois, puis si le modèle change) :

1. Sur le PC : `.\build-compute-seed.ps1` (prépare `D:\workspace\akashic-hub\compute-seed`).
2. Copier ce dossier sur le mini-PC, puis `sudo bash ~/compute-seed/setup-compute.sh ~/compute-seed`.

Réglages : `"Compute": false` coupe tout, `"ComputeHubModels": ""` empêche le hub de calculer lui-même.

## Réservations par mail → calendrier

Une boite mail à part (par exemple une adresse Infomaniak gratuite), où arrivent les mails de réservation (transférés,
ou donnés directement aux compagnies). Toutes les 10 minutes le hub lit les nouveaux mails (IMAP chiffré, rien n'est
supprimé ni modifié dans la boite) et chaque réservation reconnue devient un événement du calendrier pour tous les
appareils ; un billet PDF joint devient un billet (Billets) relié à l'événement. Reconnu : les données schema.org que
mettent les sites de réservation (train, car, avion, hôtel, restaurant, location de voiture, événement), sinon une
invitation .ics jointe. Un mail sans l'un ni l'autre ne donne rien. Une même réservation n'est jamais ajoutée deux fois.

Mise en place, une fois (le mot de passe est tapé sur le mini-PC, jamais affiché ni envoyé ailleurs) :

| Linux | `sudo -u akashic /opt/akashic-hub/AkashicRecords.Hub mail` |
|---|---|

Au premier passage, les mails des 60 derniers jours sont lus. Réglages : `<données>/mail.json` (lisible par le service
seulement) ; état : `<données>/mail-state.json` (dernier mail lu, réservations ajoutées, dernier problème).

**Tester avec des mails de test** : le dossier `test-mails/` (livré à côté du hub) contient 12 mails de réservation
fictifs, tous marqués `[TEST]` (train avec billet PDF, rappel en double, aller-retour, vol, hôtel, restaurant, location
de voiture, concert, invitations .ics, train annulé, newsletter sans données).

| | Commande sur le mini-PC (Linux) |
|---|---|
| Lire les mails ici, sans rien envoyer ni ajouter | `sudo -u akashic /opt/akashic-hub/AkashicRecords.Hub mail-test` |
| Les déposer aussi dans la boite (IMAP, rien n'est envoyé à personne) | `sudo -u akashic /opt/akashic-hub/AkashicRecords.Hub mail-test deposer` |
| Les envoyer vraiment, de cette adresse à elle-même (SMTP Infomaniak, mot de passe tapé sur place, jamais gardé) | `sudo -u akashic /opt/akashic-hub/AkashicRecords.Hub mail-test envoyer <adresse>` |

Attendu : 10 événements, 2 billets. Au passage suivant du hub (10 min au plus) ils apparaissent dans le calendrier de
tous les appareils ; `mail-state.json` doit montrer `LastProblem: null`. Les événements de test se suppriment ensuite à la
main dans l'app, et les mails dans la boite. Une réservation déjà ajoutée ne l'est jamais deux fois : redéposer les mêmes
mails n'ajoute rien.
