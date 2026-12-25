# Guide de reprise : tout réinstaller autour du serveur

**Pour qui** : toi, si un jour tu changes de maison, d'ordinateur et de téléphone, et que **seul le serveur** (le
mini-PC) a survécu. Tu n'as pas écrit le code : ce guide ne suppose rien, il dit quoi faire, dans quel ordre, et quoi
faire quand ça casse.

**État décrit** : 1er décembre 2026 (branche `dev`). Les autres documents (`README.md`, `HANDOFF.md`,
`MOBILITE-SYNC.md`, `src/AkashicRecords.Hub/README.md`) entrent dans le détail ; celui-ci est la carte.

**Les valeurs entre chevrons** (`<IP-TAILSCALE>`, `<ADRESSE-IK.ME>`, `<MAC-WIFI>`) sont personnelles et volontairement
absentes du dépôt. Les vraies sont dans ta fiche privée (`D:\workspace\guide-reprise-valeurs.md`, hors de git) : recopie-la
dans ton gestionnaire de mots de passe, c'est là qu'elle survivra à la perte du PC.

---

## 0. À faire MAINTENANT, avant toute catastrophe

Ces points-là, aucune réparation ne les rattrape après coup. Coche-les tant que tout marche.

| ✔ | Quoi | Pourquoi |
|---|---|---|
| ☐ | **Écrire la phrase des Documents sur papier**, rangée chez toi (ou dans un gestionnaire de mots de passe). | Les papiers scellés (Archives › Documents) ne s'ouvrent qu'avec elle. Phrase oubliée = documents perdus pour toujours, sur tous les appareils. Le doigt ou Windows Hello ne font que la retenir *sur un appareil donné*. |
| ☐ | **Avoir une 3ᵉ copie de la clé de signature du téléphone** (`debug.keystore`). Elle est sur ce PC (`C:\Users\<toi>\.android\debug.keystore`) et sur Drive (`Mon Drive\Akashic\cle-signature\`). Ajoute une copie sur le disque STOCKAGE ou une clé USB. | Sans elle, une nouvelle version de l'appli ne peut pas s'installer par-dessus l'ancienne : il faut désinstaller, ce qui efface les données du téléphone qui ne sont pas encore sur le serveur. |
| ☐ | **Noter tes identifiants** de : GitHub (`lgroussard`), Tailscale, Infomaniak (et le mot de passe d'appareil « Akashic hub »), Google Drive, la box internet, le mini-PC (utilisateur `lgroussard` + son mot de passe). | Voir §2. Ce sont les clés de toute la chaîne. |
| ☐ | **Garder les codes de secours de la double authentification** (GitHub, Google, Tailscale, Infomaniak…), sur le même papier que la phrase. | Si le téléphone perdu était ton second facteur, sans ces codes tu ne rentres plus dans les comptes dont la reprise a besoin. |
| ☐ | **Relancer `build-restore-kit.cmd` après un gros changement** (nouvelle appli PC ou téléphone). Fait le 9 décembre 2026. | Le disque de sauvegarde garde le dernier kit envoyé (§6, « Le kit de reprise ») : c'est lui qui servira. |
| ☐ | **Noter la clé TMDB** (dans `config\config.json` du PC, champ `TmdbApiKey`), ou savoir la recréer sur themoviedb.org. | Les réglages du PC (clé comprise) passent par le serveur depuis le 9 décembre 2026 et reviennent en un clic (§3.3 e) ; la noter ne sert que si le serveur est perdu aussi. |
| ☐ | **Pousser le travail non envoyé sur GitHub** (§7, risque 5). | Du code qui n'existe que sur ce PC disparaît avec lui. |
| ✔ | **Installer la sauvegarde corrigée sur le serveur** (§7, risque 1). Fait : la copie du 2 décembre 2026 contient `cache/` et `reglages/`. | Avant lui, la copie de nuit oubliait les Documents scellés. |
| ☐ | **Choisir des phrases longues** (plusieurs mots sans lien) pour les Documents et pour tout ce qui est scellé. | Quelqu'un qui volerait le disque de sauvegarde peut essayer des phrases sur son propre ordinateur aussi longtemps qu'il veut : une phrase longue reste hors de portée, un mot court non. |

---

## 1. Comment c'est organisé

```
                 ┌──────────────── Internet ────────────────┐
                 │  GitHub (le code)   Google Drive (APK)    │
                 │  Infomaniak (boite des réservations)      │
                 │  Tailscale (le tunnel privé)              │
                 └───────────────────────────────────────────┘
                                   │
   ┌────────────┐   synchro    ┌───┴──────────────────┐   synchro    ┌──────────────┐
   │  PC        │◀────────────▶│  SERVEUR (mini-PC)   │◀────────────▶│  Téléphone   │
   │  appli     │  toutes les  │  « le hub »          │  15 min +    │  appli       │
   │  Windows   │    30 s      │  la copie de         │  à chaque    │  Android     │
   └────────────┘              │  référence de tout   │  ouverture   └──────────────┘
                               └───┬──────────────────┘
                                   │ chaque nuit 03:30 (UTC)
                               ┌───┴──────────────────┐
                               │ disque USB STOCKAGE  │
                               │ (la sauvegarde)      │
                               └──────────────────────┘
```

- **Le serveur est la vérité.** Le PC et le téléphone gardent chacun une copie pour marcher hors ligne, mais tout part
  au serveur et revient de lui. Un appareil neuf, une fois relié, récupère tout tout seul.
- **Le PC** garde tout (y compris toute la musique, ~18 Go). **Le téléphone** garde ce que tu choisis (musique et
  albums photo « gardés »), le reste est lu en ligne depuis le serveur.
- **Rien ne se trouve automatiquement** : chaque appareil connaît l'adresse du serveur parce qu'on la lui a tapée une
  fois (« appairage »), avec un code donné par le serveur.

---

## 2. Comptes, secrets et clés : l'inventaire

| Élément | Où il vit | Sert à | Si tu le perds |
|---|---|---|---|
| **Phrase des Documents** | Ta tête / ton papier. Rien ne la stocke en clair. | Ouvrir les papiers scellés sur un nouvel appareil. | **Irrécupérable.** Les documents restent scellés pour toujours. |
| **Clé de signature APK** (`debug.keystore`) | PC + Drive `Akashic\cle-signature\` | Signer l'appli téléphone pour pouvoir la mettre à jour. | Nouvelle clé = désinstaller/réinstaller l'appli (données du téléphone non synchronisées perdues ; le reste revient du serveur). Sans téléphone à mettre à jour, aucune importance. |
| **Mot de passe du mini-PC** (utilisateur `lgroussard`) | Ta tête | SSH et `sudo` sur le serveur. | Il faut un écran + clavier sur le mini-PC et le mode de récupération d'Ubuntu. Pénible mais faisable, rien n'est perdu. |
| **Compte GitHub** `lgroussard` | En ligne | Le code source : `github.com/lgroussard/akashic-records` | Récupération par e-mail chez GitHub. Sans le code, les applis installées continuent de marcher, mais plus de nouvelles versions. |
| **Compte Tailscale** | En ligne | Joindre le serveur hors de la maison, à l'adresse fixe `<IP-TAILSCALE>`. | Recréer un compte, réinstaller Tailscale sur le serveur (`sudo tailscale up`) et sur les appareils. |
| **Infomaniak** `<ADRESSE-IK.ME>` + mot de passe d'appareil « Akashic hub » | En ligne ; copie sur le serveur dans `/var/lib/akashic-hub/mail.json` | Les réservations reçues par mail deviennent des événements du calendrier. | Créer un nouveau mot de passe d'appareil chez Infomaniak, puis `mail` sur le serveur (§4.9). |
| **Google Drive** | En ligne | Passer l'APK du PC au téléphone ; une copie de la clé de signature. | Utile, pas vital : l'APK peut passer par câble USB. |
| **Clé TMDB** | `config\config.json` du PC (le téléphone n'a pas de champ pour elle) ; copie dans les réglages du PC gardés par le serveur (depuis le 9 décembre 2026) | Affiches de films et séries. | Reprendre les réglages de l'ancien PC depuis le serveur (§3.3 e), sinon nouvelle clé gratuite sur themoviedb.org. |
| **Jeton d'appairage** de chaque appareil | `config\sync.json` (PC), réglages internes (téléphone) | Prouver au serveur que l'appareil est à toi. | Rien : on appaire à nouveau (§3.2). Les jetons des appareils morts se révoquent (§3.2). |
| **Box internet** | Étiquette de la box | Wi-Fi, bail fixe du serveur. | Celle de la nouvelle maison remplace l'ancienne. |

---

## 3. Le scénario : nouvelle maison, nouveau PC, nouveau téléphone

Ordre conseillé : **serveur d'abord** (tout dépend de lui), puis PC, puis téléphone.

### 3.1 Remettre le serveur sur le réseau

Le mini-PC n'a pas d'écran. Il faut d'abord qu'il rejoigne le réseau de la nouvelle maison.

**Le plus simple : un câble Ethernet** entre le mini-PC et la box. Il prend une adresse tout seul, sans réglage.
(C'est aussi ce que recommande `MOBILITE-SYNC.md` : un serveur est plus fiable en câble qu'en Wi-Fi.)

**Si tu veux rester en Wi-Fi** : le mini-PC connaît seulement le Wi-Fi de l'ancienne maison. Pour lui donner le
nouveau, il faut une première connexion (câble Ethernet, ou un écran HDMI + clavier branchés dessus), puis :

1. Se connecter (voir plus bas pour trouver son adresse) : `ssh lgroussard@<adresse>`
2. Trouver le fichier du réseau : `ls /etc/netplan/`
3. L'ouvrir : `sudo nano /etc/netplan/<le-fichier>.yaml` ; dans la partie `wifis:`, remplacer le nom de l'ancien
   Wi-Fi et son mot de passe par ceux de la nouvelle box. Enregistrer (Ctrl+O, Entrée, Ctrl+X).
4. Appliquer : `sudo netplan apply`

**Trouver l'adresse du serveur** sur le nouveau réseau :
- dans l'interface de la box, liste des appareils connectés : il s'appelle `akashic-hub` ;
- ou, plus simple, **par Tailscale** : dès que le serveur a internet, il rejoint le tunnel tout seul et répond à
  `<IP-TAILSCALE>`, quelle que soit la maison. Sur le nouveau PC, installe Tailscale (§3.3) et connecte-toi : tu
  atteins le serveur sans connaître son adresse locale.

**Fixer son adresse locale** (facultatif si tu passes par Tailscale) : dans la box, « bail statique » / « baux DHCP »,
associer l'appareil `akashic-hub` à une adresse fixe. Attention : la carte Wi-Fi et la prise Ethernet ont deux
identifiants (MAC) différents ; celle de la carte Wi-Fi est `<MAC-WIFI>`.

**Vérifier** : dans un navigateur, `http://<IP-TAILSCALE>:5199/health` (ou l'adresse locale) doit répondre
`{"status":"ok",…}`. Le serveur redémarre tout seul à chaque allumage, rien à lancer.

**Le disque de sauvegarde STOCKAGE** : rebranche-le sur le mini-PC. Inutile de redémarrer : la sauvegarde de nuit le
monte elle-même (pour copier tout de suite : `sudo systemctl start akashic-backup.service`). (Si tu l'as
branché sur un PC Windows entre-temps, éjecte-le proprement avant : sinon Linux ne peut plus écrire dessus.)

### 3.2 Faire le ménage des anciens appareils, appairer les nouveaux

Sur le serveur (en SSH) :

```
sudo -u akashic /opt/akashic-hub/AkashicRecords.Hub devices        # liste les appareils connus
sudo -u akashic /opt/akashic-hub/AkashicRecords.Hub revoke <id>    # pour l'ancien PC, puis l'ancien téléphone
sudo -u akashic /opt/akashic-hub/AkashicRecords.Hub pair           # un code à 8 chiffres, 10 minutes, un appareil
```

Révoquer les anciens appareils les coupe du serveur (utile si un ancien téléphone traîne quelque part). Pour chaque
nouvel appareil, un nouveau code `pair`.

**Quelle adresse taper dans les applis ?** Préfère l'adresse **Tailscale** `http://<IP-TAILSCALE>:5199` : elle marche
à la maison comme dehors et ne change pas au prochain déménagement. L'adresse locale (`http://192.168.x.x:5199`) ne
marche qu'à la maison et change avec la box.

### 3.3 Le nouveau PC

**a. Installer les outils** (une fois)

| Outil | Pour | Où |
|---|---|---|
| **Git** | récupérer le code | git-scm.com |
| **.NET 10 SDK** | construire l'appli PC et le serveur | dotnet.microsoft.com (version 10.0 ; `winget install Microsoft.DotNet.SDK.10`) |
| **Tailscale** | joindre le serveur partout | tailscale.com, se connecter avec ton compte |
| **Google Drive pour ordinateur** | passer l'APK au téléphone (facultatif) | google.com/drive/download |
| **Android Studio** (+ JDK 17) | seulement pour reconstruire l'appli téléphone | developer.android.com/studio |

**b. Récupérer le code**

```powershell
git clone https://github.com/lgroussard/akashic-records.git D:\workspace\akashic-records
cd D:\workspace\akashic-records
git switch dev
```

(GitHub demande de se connecter la première fois : une fenêtre de navigateur s'ouvre.)

**c. Construire et lancer l'appli**

```powershell
& "C:\Program Files\dotnet\dotnet.exe" build AkashicRecords.sln
& "C:\Program Files\dotnet\dotnet.exe" run --project src\AkashicRecords.App\AkashicRecords.App.csproj
```

L'appli s'installe « à côté d'elle-même » : ses données vont dans
`src\AkashicRecords.App\bin\Debug\net8.0-windows\` (`data\`, `media\`, `music\`, `config\`…). Elle démarre vide. (Ce dossier garde le nom `net8.0-windows` même depuis .NET 10 : c'est voulu.)

**d. La relier au serveur**

Réglages → bloc **Synchronisation** : adresse du serveur (§3.2) + code `pair` → **Appairer**. Tout revient tout seul :
journaux, recettes, photos, livres, musique (~18 Go : compter une bonne heure en Wi-Fi), calendrier, budget… Laisse
l'appli ouverte pendant ce temps.

**e. Ce qui revient du serveur en un clic, et ce qui est à refaire à la main**

- **Réglages** (`config\config.json`) : ils reviennent du serveur **en un clic** (depuis le 9 décembre 2026). Juste après
  **Appairer**, le bloc Synchronisation montre « Reprendre les réglages d'un autre PC » : choisir l'ancien PC (avec sa
  date) → Akashic redémarre avec ses modules, son style, ses widgets, ses rappels, ses téléchargements et ses clés
  (TMDB, Pinterest). Seule la page où tu étais dans chaque section ne revient pas.
- **Démarrage avec Windows** : clic droit sur l'icône près de l'horloge → cocher « Start with Windows ».
- **Documents** : Archives › Documents → taper **la phrase**. Les papiers reviennent du serveur ; Windows Hello la
  retient ensuite pour ce PC.
- **Téléchargeur de musique local** (si non relié au serveur) : `setup-tools.ps1` dans le dossier de l'appli. Relié au
  serveur, ce n'est pas nécessaire : c'est le serveur qui télécharge.
- **Retouches d'images par IA** (facultatif, propres au profil) : ComfyUI portable + ses modèles (des dizaines de Go,
  une carte NVIDIA puissante). Son dossier se choisit dans la fenêtre « Agrandir des images » (« Outils ▾ » →
  Agrandir des images → « Choisir le dossier ComfyUI… »). Voir `HANDOFF.md` §11. Sans lui, tout le reste marche ;
  l'agrandissement d'images, lui, marche sans ComfyUI (le serveur le fait, plus lentement).
- **Versions mises de côté** après un conflit de synchro (liste dans Réglages → Synchronisation) : elles restent sur
  l'ancien PC.

### 3.4 Le nouveau téléphone

**a. Installer l'appli** : l'APK est sur Drive (`Mon Drive\Akashic\akashic-records.apk`). Sur le téléphone : appli
Drive → ouvrir le fichier → autoriser « installer des applis inconnues » pour Drive → Installer. (Sinon : câble USB,
copier l'APK dans « Téléchargements ».)

Si l'APK n'existe plus nulle part, il faut le reconstruire sur le PC (§3.5). Si Android refuse de l'installer
(« développeur non vérifié » ou équivalent), passer par le câble USB : §3.7.

**b. Autorisations** : notifications (demandées au démarrage) ; musique (écran Musique) ; photos/vidéos (Plus →
Corbeille du téléphone). Pour les Documents, il faut une empreinte ou un verrouillage d'écran configuré.

**c. Relier au serveur** : Plus → Réglages → **Synchronisation** : adresse (de préférence Tailscale, §3.2) + code
`pair` → **Appairer**. Installer aussi **Tailscale** depuis le Play Store et s'y connecter, sinon l'adresse
`100.x` ne répond pas.

**d. Après** :
- **Réglages** : juste après **Appairer**, le bloc Synchronisation montre « Reprendre les réglages d'un autre
  téléphone » : choisir l'ancien → Akashic redémarre avec ses modules, son style, la lecture, la barre du bas, les
  rappels et les clés (depuis le 9 décembre 2026).
- **Documents** : ouvrir, taper la phrase une fois ; l'empreinte prend le relais.
- **Musique / albums hors ligne** : rechoisir ce que tu veux garder sur le téléphone (onglet « Hors ligne »). Ces
  choix sont propres à chaque appareil et ne reviennent pas.
- **Samsung** : Réglages Android → Applis → Akashic → Batterie → « Sans restriction », sinon la synchro en arrière-plan
  peut être retardée.

**⚠ Ne pas utiliser** l'ancien « import des données du PC » (`akashic-data-latest.zip`) sur un téléphone relié au
serveur : il remplace les données du téléphone. Avec le serveur, il ne sert plus à rien.

### 3.5 (Facultatif) Reconstruire l'appli téléphone sur le nouveau PC

Seulement si tu veux une nouvelle version, ou si l'APK est introuvable.

1. Installer Android Studio, l'ouvrir une fois sur le dossier `android\` (il installe le SDK Android 34 et crée
   `android\local.properties`).
2. **Remettre la clé de signature AVANT le premier build** : copier `Mon Drive\Akashic\cle-signature\debug.keystore`
   vers `C:\Users\<toi>\.android\debug.keystore`. Sinon Android Studio en crée une nouvelle sans prévenir (§2).
3. À la racine du dépôt : `.\build-mobile.ps1` (ou double-clic sur `build-mobile.cmd`). L'APK arrive dans
   `D:\workspace\akashic-mobile\` et sur Drive ; le script finit en disant quoi toucher sur le téléphone (App Google
   Drive → dossier Akashic → `akashic-records.apk` → Installer). Pas besoin de régler `JAVA_HOME` : il prend le Java
   fourni avec Android Studio. `.\build-mobile.ps1 -DryRun` dit ce qu'il ferait (Java trouvé, dossier Drive) sans rien
   construire. (L'ancien paquet des données du PC ne se fait plus qu'avec `-WithData` : il s'arrête si l'appli PC
   tourne, et dépose sur Drive `akashic-data-latest.zip`, à ne jamais importer sur un téléphone relié au serveur.
   L'ancienne option `-SkipData` est encore acceptée, elle ne change plus rien.)

Le script refuse de construire si ta branche `dev` n'est pas à jour avec GitHub : c'est voulu (une version construite
sur un code incomplet effacerait des fonctions du téléphone).

### 3.6 Vérifier que tout est revenu

- PC et téléphone : Réglages → Synchronisation affiche une synchro récente, sans erreur.
- Ouvrir quelques recettes, un journal, une photo, une musique, le calendrier.
- PC ou téléphone : écran **Serveur** (PC : « Outils ▾ » → Serveur ; téléphone : Plus → Serveur) : disque,
  dernière sauvegarde, appareils.
- Sur le serveur : `sudo -u akashic /opt/akashic-hub/AkashicRecords.Hub devices` montre les deux nouveaux appareils.

### 3.7 Si Android refuse l'APK (plan B, depuis le 9 décembre 2026)

Google fait refuser par Android les applis installées hors du Play Store quand leur développeur n'est pas
enregistré chez lui : à partir du 30 septembre 2026 au Brésil, en Indonésie, à Singapour et en Thaïlande, puis
partout en 2027 (pas encore de date pour la France au 9 décembre 2026). Akashic est dans ce cas. Deux chemins
restent ouverts, dans l'ordre :

1. **Installer depuis un PC Windows par câble USB (adb)** : Google laisse cette voie ouverte (c'est celle des
   développeurs). Une fois sur le téléphone : Réglages → À propos du téléphone → Informations sur le logiciel →
   toucher 7 fois « Numéro de version » ; puis Réglages → Options de développement → **Débogage USB** activé.
   Brancher le câble (un câble de données, pas seulement de charge), puis double-clic sur
   **`installer-telephone-par-cable.cmd`** : à la racine du dépôt, ou dans `kit/pc/` du disque de sauvegarde (il y
   a aussi `outils-android-adb.zip`, l'outil adb lui-même : pas besoin d'Android Studio). Accepter « Autoriser le
   débogage USB » sur le téléphone. C'est une mise à jour : les données du téléphone restent. Le débogage USB peut
   être désactivé après.
2. **Si un jour même adb ne suffit plus** : un compte développeur Android **gratuit** à « diffusion limitée »
   (sans pièce d'identité, jusqu'à 20 appareils) permet de faire reconnaître l'appli par Android. Il se crée sur la
   console développeur Android de Google ; l'APK doit alors être signé avec la clé enregistrée (`debug.keystore`,
   §2). Voir developer.android.com/developer-verification au moment venu : les règles bougent encore.

Le PC Windows reste l'appli complète dans tous les cas, et le serveur n'est pas concerné.

**Ne jamais installer un APK plus ancien que celui du téléphone.** Une appli plus ancienne ne sait pas lire une base
déjà passée à la version d'après : elle plante en boucle à l'ouverture. Depuis le 9 décembre 2026, le numéro de
version de l'APK monte à chaque commit (`git rev-list --count HEAD`) : Android refuse alors l'installation
(`INSTALL_FAILED_VERSION_DOWNGRADE`, que l'installeur par câble explique). Prendre l'APK le plus récent (Drive,
`kit/` du disque, ou `build-mobile.ps1` depuis `dev` à jour) ; **ne pas désinstaller pour forcer**, ce qui effacerait
ce que le téléphone n'a pas encore envoyé au serveur. Les APK d'avant cette date portent tous le numéro 1 : le premier
APK numéroté s'installe par-dessus sans souci. `build-mobile.ps1` et `build-restore-kit.ps1` s'arrêtent aussi si la
clé de signature du PC manque ou n'est pas celle du Drive (§2).

---

## 4. Les outils extérieurs, un par un

Pour chacun : à quoi il sert, où il est, ce qui le menace, et comment réparer.

### 4.1 Le serveur lui-même (mini-PC GMKtec G3 Ultra, Ubuntu Server 24.04)
- **Où** : programme `/opt/akashic-hub`, données `/var/lib/akashic-hub`, service `akashic-hub`, port 5199,
  utilisateur système `akashic`. Réglages de la machine : `/opt/akashic-hub/hub.local.json`. Le serveur accepte
  d'office tous les types de données (`"EntityTypes": ["*"]` dans `hub.json`, fourni avec le programme). Sur une
  ancienne installation, `hub.local.json` peut encore contenir sa propre liste `EntityTypes` : elle passe avant, donc
  elle doit être `["*"]` (ou retirée), sinon le serveur refuse les types qui n'y sont pas.
- **Tâches automatiques** : sauvegarde 03:30 UTC (`akashic-backup.timer`), mesure du disque 04:15
  (`akashic-disk-index.timer`), santé du SSD 04:45 et au démarrage (`akashic-disk-health.timer`), ménage des
  fichiers inutilisés (une fois par jour, effacés 30 jours après).
- **Menaces** : panne du SSD (voir §6), coupure de courant (redémarre seul), Wi-Fi instable (préférer le câble).
- **Mise à jour du serveur** : sur le PC `.\build-hub.ps1`, puis copier le dossier `linux-x64` sur le serveur **dans un
  dossier neuf** (`scp -r D:\workspace\akashic-hub\linux-x64 lgroussard@<serveur>:~/hub-AAAA-MM-JJ`) et lancer
  `sudo bash install.sh` dedans. Les données et réglages sont gardés.
  (L'ancien dossier `~/linux-x64` du serveur n'est pas modifiable par ton utilisateur : d'où le dossier neuf.)

### 4.2 Le disque de sauvegarde STOCKAGE
- **Quoi** : disque USB Toshiba ~930 Go (NTFS), monté sur `/mnt/akashic-sauvegarde`. Chaque nuit : copie des bases
  (gardées comme un calendrier : chaque jour de la dernière semaine, chaque semaine des 5 dernières, chaque mois de
  la dernière année), de tous les fichiers du catalogue (ceux que le serveur efface pour de bon passent dans
  `effaces/` et y restent 6 mois), des coffres chiffrés (`cache/`), des réglages du serveur
  (`reglages/`, sans le mot de passe de la boite mail), de `~/fichiers` et du **kit de reprise** (`kit/` : le hub
  prêt à installer, et ce que le PC a envoyé : appli Windows, APK, clé de signature, code ; §6). Résumé lisible depuis
  n'importe quel ordinateur : `akashic-sauvegarde/DERNIERE-SAUVEGARDE.txt`.
- **Menaces** : débranché (la sauvegarde ne se fait pas ; après 2 jours sans copie, le PC et le téléphone préviennent : §7, risque 15), usé (un endroit
  illisible trouvé le 2 décembre 2026 : §7, risque 16), branché sur Windows puis arraché (devient en
  lecture seule pour Linux : le rebrancher sur Windows, l'éjecter proprement), plein, **même lieu que le serveur**
  (incendie, vol, surtension : les deux disparaissent ensemble ; §7 risque 3).
- **Retrouver une chose perdue**, dans cet ordre :
  1. **Corbeille Akashic** (d'abord, et sans rien toucher au serveur) : l'écran « Corbeille Akashic » du PC et du
     téléphone. Une chose supprimée y reste 30 jours, sur tous les appareils, avec ses fichiers, puis part pour de
     bon ; **Restaurer** la remet partout. Y vont : entrées de journal et leurs photos, notes rapides, événements,
     anniversaires, recettes, recueils et poèmes, œuvres et leurs observations, « À voir », photos et albums, images
     de référence, projets et tâches, transitions et étapes, livres et passages surlignés, billets, mots à apprendre,
     projets artistiques (avec leur toile). Une appli reliée au serveur ne vide sa corbeille qu'après une synchro
     réussie (depuis le 9 décembre 2026) : restaurer sur un appareil gagne toujours. Les **Documents** ont leur propre
     corbeille, dans le coffre ouvert (« Corbeille des documents », 30 jours aussi), pour que leurs titres n'en sortent
     jamais. **Passent encore à côté** (supprimés tout de suite, partout) : retirer une couverture ou une affiche, le
     budget (opérations, catégories, règles, plans), les morceaux de musique et les téléchargements, les humeurs et
     les styles, une case ou une flèche seule de la toile et un lien du Fil, les axes et notes d'évaluation, les
     essais du jeu de profil. Pour ceux-là : point 2 ou 3.
  2. **Sauvegarde locale du PC** (si la chose venait du PC et que la corbeille n'y peut rien) :
     `.github\rules\backup-data.ps1` garde les 3 dernières copies datées du dossier de l'appli dans
     `.github\data-backup\` (base, médias, livres, références, réglages ; la musique en une seule copie tenue à jour).
     Ouvrir la base de la copie avec sqlite3 et recopier ce qui manque.
  3. **Disque STOCKAGE** (une erreur remarquée tard : import raté, suppression en masse, une recette écrasée) : les
     dates gardées sont dans `akashic-sauvegarde/base/`. Pour **regarder** une ancienne copie sans rien
  changer, l'ouvrir avec sqlite3 (sur le serveur ou un PC : `sqlite3 hub-2026-11-30.db`, tables `entities`) et
  recopier à la main ce qui manque. Pour **remettre tout le serveur** à une date (seulement quand aucun appareil n'a
  survécu : sinon ils renvoient leurs données actuelles au serveur remis, voir §6) :
  `sudo bash restore.sh STOCKAGE --date=2026-11-30 --dry-run`, puis sans `--dry-run` ; les fichiers effacés depuis
  reviennent de `effaces/`. Le plus simple : demander à Claude de chercher dans l'ancienne copie.
- **Vérifier** : écran Serveur des applis (« Dernière sauvegarde : hier à 03:31 »), sur le serveur
  `sudo -u akashic /opt/akashic-hub/AkashicRecords.Hub status`, ou `systemctl status akashic-backup.service`.
- **Alerte** : plus de 2 jours sans bonne copie (ou jamais), l'écran Serveur affiche un avertissement, et une fois
  par jour le PC (petite carte en bas à droite, comme les rappels du calendrier) et le téléphone (notification
  « Serveur ») disent « La sauvegarde du serveur n'a pas eu lieu depuis N jours (disque débranché ?) ».
- **Vérification mensuelle** (depuis le 8 décembre 2026) : le 1er de chaque mois à 05:30, le serveur remet la
  dernière copie dans un dossier jetable et la compare au hub en service, relit chaque fichier du disque et lit la
  santé du disque (§6, « La vérification mensuelle »). Un problème : l'écran Serveur l'affiche, et le PC et le
  téléphone le disent une fois.

### 4.3 Tailscale (le tunnel privé)
- **Quoi** : un réseau privé chiffré entre tes appareils. Le serveur y a l'adresse fixe `<IP-TAILSCALE>` ; l'expiration
  de sa clé est désactivée (il ne se déconnecte jamais tout seul).
- **Menaces** : compte perdu ; changement des conditions de l'offre gratuite.
- **Réparer** : sur le serveur `sudo tailscale up` (affiche un lien à ouvrir pour le reconnecter) ; `tailscale status`
  liste les appareils. Si l'adresse `100.x` change, il faut retaper la nouvelle dans les deux applis (réappairer).
- **Sans Tailscale** : tout marche quand même à la maison, avec l'adresse locale.

### 4.4 GitHub (le code)
- **Quoi** : `github.com/lgroussard/akashic-records`, branche principale `dev`. Le code n'existe ailleurs que sur ton PC.
- **Menaces** : travail jamais envoyé (§7 risque 5) ; compte perdu.
- **À vérifier une fois** : que le dépôt est bien **privé** (page du dépôt → Settings).

### 4.5 Google Drive
- **Quoi** : `Mon Drive\Akashic\` reçoit l'APK, une copie de la clé de signature, et d'anciens exports. Utilisé seulement
  par `build-mobile.ps1` ; l'appli elle-même ne parle pas à Google.
- **Sans lui** : passer l'APK par câble USB ; garder la clé de signature ailleurs.

### 4.6 yt-dlp et ffmpeg (téléchargement de musique)
- **Quoi** : yt-dlp télécharge, ffmpeg convertit en mp3. Sur le **serveur** : yt-dlp se télécharge et se met à jour
  tout seul chaque jour depuis GitHub ; ffmpeg vient d'Ubuntu (`apt`). Sur le **téléphone** : inclus dans l'appli, mis
  à jour tout seul. Sur le **PC** : copie locale via `setup-tools.ps1`, **jamais mise à jour seule**.
- **Menaces** : les sites changent souvent, et un yt-dlp trop vieux ne marche plus. C'est la panne la plus fréquente.
- **Réparer** : serveur `sudo -u akashic /var/lib/akashic-hub/bin/yt-dlp -U` ; PC relancer `setup-tools.ps1` ;
  ffmpeg `sudo apt install --reinstall ffmpeg`.

### 4.7 Les aperçus de photos et vidéos (serveur)
- `vipsthumbnail` (paquet `libvips-tools`) et `libheif-plugin-libde265` pour les photos iPhone (HEIC) ; ffmpeg pour
  les vidéos et les copies lisibles par le téléphone. Installés par `install.sh`.
- **Réparer** : `sudo apt install libvips-tools libheif-plugin-libde265 ffmpeg`, puis `sudo systemctl restart
  akashic-hub` (le serveur se souvient des aperçus ratés jusqu'au redémarrage).

### 4.8 L'agrandissement d'images (modèle NomosWebPhoto)
- **Quoi** : un seul modèle, `nomos-webphoto-4x.onnx`, gardé par le serveur dans
  `/var/lib/akashic-hub/compute/models/`. Le PC l'utilise sur sa carte graphique (~15 s par photo), le serveur seul
  sur son processeur (~2 min), le téléphone demande et regarde.
- **Le remettre** : sur le PC `.\build-compute-seed.ps1` (le retélécharge depuis GitHub), copier `compute-seed` sur le
  serveur, `sudo bash ~/compute-seed/setup-compute.sh ~/compute-seed`.

### 4.9 Infomaniak (réservations par mail → calendrier)
- **Quoi** : la boite `<ADRESSE-IK.ME>`. Le serveur la lit toutes les 10 minutes (sans rien y effacer) ; un mail de
  réservation (train, avion, hôtel, restaurant, concert, location, invitation .ics) devient un événement du calendrier,
  un billet PDF joint devient un billet. **Pas d'IA** : seules les données cachées standard des sites de réservation
  et les invitations .ics sont lues ; un mail en texte libre ne donne rien.
- **Où** : `/var/lib/akashic-hub/mail.json` (identifiants), `mail-state.json` (dernier passage, dernier problème,
  réservations déjà ajoutées).
- **Menaces** : mot de passe changé ou mot de passe d'appareil révoqué chez Infomaniak. Infomaniak **refuse le mot de
  passe normal** pour les programmes (erreur « Invalid login or password ») : il faut un **mot de passe d'appareil**
  (Manager Infomaniak → Mail → configurer un appareil → Mes e-mails → nouvel appareil → « Afficher le mot de passe »).
- **Réparer** : `sudo -u akashic /opt/akashic-hub/AkashicRecords.Hub mail` (redemande adresse et mot de passe ;
  Entrée garde les valeurs proposées). Doit répondre « Connexion réussie ».
- **Tester** : `test-mails/` contient 12 faux mails de réservation et la commande `mail-test` les lit sans rien
  envoyer (`mail-test`), les dépose dans la boite (`mail-test deposer`) ou les envoie vraiment (`mail-test envoyer
  <adresse>`). Résultat attendu : 10 événements, 2 billets.

### 4.10 Les services web gratuits utilisés par les applis
TMDB (affiches de films, clé gratuite), iTunes Search et MusicBrainz (suggestions musicales, extraits), OpenLibrary,
MangaDex, Steam (couvertures), Wikimedia Commons et le Cleveland Museum of Art (images de référence), Gutenberg,
Wikisource et archive.org (livres du téléphone). **Si l'un ferme**, seule la fonction de recherche concernée s'arrête ;
rien de ce qui est déjà enregistré n'est perdu.

### 4.11 La banque (budget)
Le relevé PDF est exporté à la main depuis le site de la banque et lu par l'appli. **Le lecteur est réglé sur la mise
en page actuelle des relevés** : si la banque la change, l'import peut se tromper ou échouer. L'appli vérifie ses
totaux contre ceux du relevé et le signale.

### 4.12 ComfyUI (retouches par IA, PC seulement, propres au profil, facultatif)
Programme portable dans `D:\workspace\tools\ComfyUI_windows_portable`, avec des modèles de plusieurs dizaines de Go
(FLUX Kontext, Qwen, LaMa, SAM…). Pas sauvegardé, pas sur le serveur : à retélécharger sur un nouveau PC. En mode
normal, seul l'agrandissement reste : ComfyUI ne sert qu'au profil. Son dossier se choisit dans la fenêtre
« Agrandir des images » (« Outils ▾ » → Agrandir des images → « Choisir le dossier ComfyUI… »). La liste exacte des
fichiers attendus est dans `src/AkashicRecords.App/Sync/ComfyUi.cs` ; cette fenêtre dit lesquels manquent.

---

## 5. Quand ça ne marche pas

| Symptôme | Cause probable | Quoi faire |
|---|---|---|
| Tu ne sais pas d'où vient le problème | — | **Sur le serveur, une commande dit tout** : `sudo -u akashic /opt/akashic-hub/AkashicRecords.Hub status` (service, versions, place, dernière sauvegarde, boite mail, yt-dlp, appareils et leur dernière visite). Les lignes « ATTENTION » ou « NE REPOND PAS » disent où regarder. |
| Une appli dit qu'elle ne joint pas le serveur | Serveur éteint, mauvais réseau, Tailscale déconnecté | Navigateur : `http://<serveur>:5199/health`. Rien ? Le mini-PC est-il allumé, sur le réseau ? Tailscale connecté sur l'appareil ? |
| Les changements n'arrivent pas d'un appareil à l'autre | Une erreur précise est affichée | **Lire la ligne dans Réglages → Synchronisation** : elle donne la vraie cause (frein anti-suppression, fichier illisible…). Ne pas deviner. |
| « …ont disparu… rien envoyé au serveur » | Frein de sécurité : la synchro refuse d'effacer presque tout d'un coup | Voulu ? (ex. tout effacer d'une liste.) Sinon c'est qu'il protège tes données : ne rien forcer, regarder ce qui a disparu. |
| Rien n'arrive dans le calendrier depuis les mails | Boite pas configurée ou mot de passe refusé | Serveur : `sudo cat /var/lib/akashic-hub/mail-state.json` → `LastProblem`. Mot de passe : §4.9. |
| Les téléchargements de musique échouent | yt-dlp trop vieux | §4.6. |
| Pas d'aperçu pour les photos iPhone | Paquet HEIC manquant | §4.7. |
| La sauvegarde de nuit ne se fait plus (alerte « … n'a pas eu lieu depuis N jours ») | Disque débranché, plein ou en lecture seule | Écran Serveur ; `… AkashicRecords.Hub status` ; `systemctl status akashic-backup.service` ; §4.2. |
| La mise à jour de l'appli téléphone refuse de s'installer | APK signé avec une autre clé | Retrouver la bonne clé (§2). Sinon désinstaller puis installer (les données synchronisées reviennent). |
| `dotnet build` : erreur MSB3027 (fichier verrouillé) | L'appli PC tourne | La quitter (clic droit sur l'icône près de l'horloge → « Exit »), relancer le build. |
| Build Android : « Unable to establish loopback connection » | Bizarrerie Java/Windows | Toujours passer par `build-mobile.ps1`, qui contourne. |
| Commande du serveur : « Impossible d'ouvrir les données » | Lancée sans `sudo -u akashic` | Toujours préfixer `sudo -u akashic`. |
| `sudo` refusé sur le PC Windows | Les commandes `sudo …` sont pour le serveur | Les taper **dans une session SSH sur le mini-PC**. |

**Où regarder sur le serveur** :

```
journalctl -u akashic-hub -f                       # le journal du service, en direct
sudo ls /var/lib/akashic-hub/logs/                 # une ligne par requête, 30 jours (heures UTC)
systemctl list-timers 'akashic-*'                  # les tâches automatiques et leur prochain passage
sudo -u akashic /opt/akashic-hub/AkashicRecords.Hub status     # l'état de tout, en une fois
sudo -u akashic /opt/akashic-hub/AkashicRecords.Hub config     # les réglages réellement pris en compte
```

---

## 6. Si le serveur lui-même meurt : repartir du disque de sauvegarde

Aujourd'hui c'est la seule autre copie. Le dépôt ne documentait pas encore cette restauration ; voici les étapes,
déduites des fichiers de sauvegarde. **Répétées le 2 décembre 2026** sur une copie (voir « La répétition » plus bas) :
elles marchent, avec les précisions ajoutées ci-dessous.

**Si tu as tout perdu (serveur, PC, téléphone)** : le disque suffit. Ouvre `akashic-sauvegarde/kit/LISEZ-MOI.txt`
(lisible depuis n'importe quel ordinateur) : il donne les commandes dans l'ordre, sans PC, sans GitHub, sans rien
construire. Voir « Le kit de reprise » plus bas.

1. Nouvelle machine sous **Ubuntu Server 24.04**, connectée au réseau, SSH activé.
2. Le hub à installer : **sur le disque**, `akashic-sauvegarde/kit/hub-linux-x64` (la version qui tournait, celle qui
   va avec les données) : le copier sur la machine (`cp -r`), puis `sudo bash install.sh` dedans. (Sinon, sur un PC :
   `.\build-hub.ps1`, copier `linux-x64` sur la machine, `sudo bash install.sh`.)
3. à 9. **Avec le script** (dans le même dossier `linux-x64`), STOCKAGE branché sur la machine :
   ```
   sudo bash restore.sh STOCKAGE --dry-run     # d'abord : ce qu'il ferait, sans rien changer
   sudo bash restore.sh STOCKAGE               # puis pour de vrai
   ```
   Il monte le disque **en lecture seule** (il n'écrit jamais dessus), arrête le service, remet la base la plus récente,
   les fichiers, les coffres chiffrés, l'état de la boite mail et `hub.local.json` (l'ancien gardé en
   `hub.local.json.avant-restauration`), rend le tout à l'utilisateur `akashic`, redémarre le service et compare son
   `head_seq` à celui de la base remise. Un fichier que le disque ne relit plus est sauté et listé à la fin, la copie
   continue. Le résumé est gardé dans `/var/lib/akashic-hub/restauration-AAAA-MM-JJ.txt`.
   - Disque déjà monté ailleurs, ou copie de `akashic-sauvegarde` sur un autre disque : donner le dossier à la place
     de l'étiquette (`sudo bash restore.sh /mnt/s`).
   - Il **refuse** si le dossier de données contient déjà des données (des fichiers, ou un journal non vide) : c'est
     voulu, pour ne jamais écraser un serveur vivant par erreur. Si c'est bien celui-là qu'il faut remplacer : `--force`.
   - Fin : « head_seq … = base remise : OK » ; code de sortie 0 = tout est revenu, 3 = des fichiers illisibles
     (listés, voir plus bas), 1 = le service ne répond pas ou le `head_seq` diffère.
   - Le script a été essayé sur des dossiers jetables (faux disque avec un fichier rendu illisible, faux `systemctl`
     qui lance un vrai hub), pas encore sur une vraie machine vierge.

   **Si le script ne marche pas**, les mêmes étapes à la main :

3. Arrêter le service : `sudo systemctl stop akashic-hub`
4. Brancher STOCKAGE et le monter : `sudo mkdir -p /mnt/s && sudo mount -t ntfs3 LABEL=STOCKAGE /mnt/s`
5. Remettre la base la plus récente (sans ses fichiers temporaires) :
   ```
   sudo rm -f /var/lib/akashic-hub/hub.db-wal /var/lib/akashic-hub/hub.db-shm
   sudo cp /mnt/s/akashic-sauvegarde/base/hub-<dernière date>.db /var/lib/akashic-hub/hub.db
   sudo cp /mnt/s/akashic-sauvegarde/base/downloads-<dernière date>.db /var/lib/akashic-hub/downloads.db
   sudo /opt/akashic-hub/AkashicRecords.Hub new-journal      # À NE PAS OUBLIER : voir « Les appareils qui ont survécu » plus bas
   ```
6. Remettre les fichiers, les coffres chiffrés (Documents…) et l'état de la boite mail. Lance ces lignes **une par une** :
   si la copie des fichiers (`blobs`) affiche « Input/output error » sur un fichier, les lignes suivantes restent à
   faire (voir « Si un fichier ne se lit plus » plus bas) :
   ```
   sudo rsync -rt /mnt/s/akashic-sauvegarde/blobs/ /var/lib/akashic-hub/blobs/
   sudo mkdir -p /var/lib/akashic-hub/compute/models
   sudo rsync -rt /mnt/s/akashic-sauvegarde/cache/ /var/lib/akashic-hub/compute/models/.cache/
   sudo cp /mnt/s/akashic-sauvegarde/reglages/mail-state.json /var/lib/akashic-hub/
   ```
7. Rendre le tout au service : `sudo chown -R akashic:akashic /var/lib/akashic-hub`
8. Remettre les réglages du serveur : `sudo cp /mnt/s/akashic-sauvegarde/reglages/hub.local.json /opt/akashic-hub/`
   (s'il contient une liste `EntityTypes`, elle doit être `["*"]`, sinon le serveur refuse les types qui n'y sont pas ;
   sans liste, le serveur accepte tout).
9. `sudo systemctl start akashic-hub`, puis vérifier `/health` : le `head_seq` doit être grand, pas 0, et égal à
   celui de la base remise : `sudo sqlite3 /var/lib/akashic-hub/hub.db "select max(seq) from sync_log"`.
10. Refaire : modèle d'agrandissement (§4.8), boite mail (§4.9 : le mot de passe n'est volontairement pas sur le
    disque), sauvegarde (`sudo bash setup-backup.sh` dans le dossier copié à l'étape 2), Tailscale (`sudo tailscale up`).
    Les appareils qui ont survécu repartent d'eux-mêmes (plus bas) ; un appareil neuf s'appaire avec un code.
11. `~/fichiers` (tes fichiers personnels) : `rsync -rt /mnt/s/akashic-sauvegarde/fichiers/ ~/fichiers/`

**Si un fichier ne se lit plus** sur le disque (« Input/output error » : le disque a un endroit abîmé) : seul ce
fichier manque, le reste est bon. Le nom du fichier est son empreinte ; pour savoir ce que c'était :
`sudo sqlite3 /var/lib/akashic-hub/hub.db "select payload from entities where payload like '%<nom du fichier>%'"`.
Le PC garde tous les fichiers : retrouve-le là-bas, au chemin indiqué.

**Vérifier que tous les fichiers sont revenus intacts** (chaque fichier porte l'empreinte de son contenu ; quelques
minutes pour 27 Go ; n'affiche que les fichiers abîmés) :
```
cd /var/lib/akashic-hub/blobs && sudo find . -type f ! -path './tmp/*' -exec sha256sum {} + | awk '{n=split($2,a,"/"); if ($1 != a[n]) print "ABIME", $2}'
```

**Ce que la sauvegarde ne contient pas** (volontairement) :
- `mail.json` : il contient le mot de passe de la boite en clair ; on le refait avec `mail` (étape 10) ;
- les aperçus, journaux, copies vidéo (se refabriquent seuls), le modèle d'agrandissement (se retélécharge, §4.8).

**Ce que contient le disque, et qui peut le lire** : les coffres (dossier `cache/`) sont chiffrés par les appareils ;
quelqu'un qui volerait le disque n'en tirerait rien sans la phrase. Les bases (`base/`) et les fichiers (`blobs/`),
eux, ne sont pas chiffrés : ce sont tes journaux, photos, musique… en clair. Garde le disque chez toi.

Si le PC est encore vivant, lui aussi a presque tout (toutes les données et tous les fichiers) : un serveur neuf et
vide, une fois le PC réappairé, se remplit depuis le PC. Le disque de sauvegarde sert quand les deux sont perdus.

**Les appareils qui ont survécu** (depuis le 9 décembre 2026) : un serveur remis depuis la sauvegarde a « oublié » ce
qui s'est passé après la dernière copie, et redonne les mêmes numéros de journal à d'autres changements. Pour que
le PC et le téléphone ne continuent pas avec des trous, chaque restauration donne au journal un **nouvel
identifiant** (`restore.sh` le fait ; à la main, c'est la ligne `new-journal` de l'étape 5, serveur arrêté). En le
voyant, chaque appareil repart tout seul avec ce serveur : il renvoie tout ce qu'il a (ce que la sauvegarde avait
manqué revient ainsi), reçoit le reste, rien n'est effacé. Réglages → Synchronisation dit alors « serveur remis depuis
une sauvegarde : tout renvoyé ». Pas besoin de « Réinitialiser la synchro », ni de réappairer : les appareils
gardent leur jeton (il est dans la base remise). Vérifié par le test de synchro (scénario 25) et celui du téléphone.

### Le kit de reprise (depuis le 9 décembre 2026)

Pour que le disque suffise seul, même sans PC ni GitHub, la sauvegarde de nuit y range aussi
`akashic-sauvegarde/kit/` :

| Dans `kit/` | D'où | Sert à |
|---|---|---|
| `LISEZ-MOI.txt` | écrit par la sauvegarde | les commandes de la reprise, dans l'ordre |
| `hub-linux-x64/` | le hub qui tourne sur le serveur, recopié chaque nuit (sans `hub.local.json`, qui est dans `reglages/`) | réinstaller le serveur (`install.sh`, `restore.sh`, `setup-backup.sh` y sont) |
| `pc/appli-pc-win-x64.zip` | `build-restore-kit.ps1` sur le PC | l'appli Windows, autonome : décompresser, lancer `AkashicRecords.App.exe`, rien à installer. Elle garde ses données **à côté de son exe** (`data`, `media`, `config`…) : décompresser dans un dossier qui restera (pas Téléchargements ni un dossier temporaire), et la sauvegarder avec `backup-data.ps1 -AppDir <ce dossier>` |
| `pc/akashic-records.apk` | idem (la dernière faite par `build-mobile.ps1`) | l'appli du téléphone |
| `pc/debug.keystore` | idem | la clé de signature de l'APK (§2) |
| `pc/akashic-records.bundle` | idem | tout le code et son historique : `git clone akashic-records.bundle akashic-records` |
| `pc/GUIDE-REPRISE.md`, `CONTENU.txt`, `SHA256SUMS` | idem | ce guide ; dates et versions ; l'empreinte de chaque fichier |

- **Le mettre à jour** : sur le PC, `build-restore-kit.cmd` (double-clic) ou `.\build-restore-kit.ps1`. Il construit
  le kit (environ 180 Mo, quelques minutes), l'envoie par SSH dans `~/kit-reprise` sur le serveur (il ne remplace
  l'ancien qu'une fois le nouveau arrivé entier et vérifié), et la sauvegarde de la nuit suivante le met sur le disque.
  À refaire après un gros changement des applis. Il refuse de partir d'un dossier qui n'a pas tout `dev`.
- **Vérifié chaque mois** par la vérification automatique (point 7) : le hub du disque doit être celui en service, et
  chaque fichier du kit du PC se relire avec la bonne empreinte. Kit du PC jamais envoyé ou abîmé : l'écran Serveur et
  les notifications le disent.
- **Ce qu'il ne contient pas** : la phrase des Documents, les mots de passe et comptes (§2), les réglages des appareils.
- Le disque n'est pas chiffré : la clé de signature y est lisible, comme tes photos. Garde le disque chez toi.

### La vérification mensuelle (automatique)

La copie de nuit ne relit jamais ce qu'elle a déjà écrit. Une fois par mois (le 1er à 05:30, ou au démarrage suivant
si le serveur était éteint), `backup-check.sh` fait une petite répétition tout seul, sans rien écrire sur le disque :
1. l'âge de la dernière copie (plus de 2 jours : la copie de nuit ne tourne plus) ;
2. les bases remises dans un dossier jetable (`/var/tmp/akashic-verification.…`, effacé à la fin) : contrôle
   d'intégrité SQLite, puis chaque ligne du hub en service qui n'a pas changé depuis la copie doit y être, à la même
   révision ;
3. un hub d'essai lancé sur ces bases (`127.0.0.1:5299`, rien téléchargé ni calculé) doit répondre avec le
   `head_seq` de la copie ;
4. chaque fichier du catalogue relu en entier (son nom est l'empreinte de son contenu), et chaque fichier du hub plus
   ancien que la copie doit y être ;
5. les coffres (chaque fichier relu, chaque index contrôlé), `reglages/`, et `fichiers/` (chaque fichier relu, chaque
   fichier de `~/fichiers` plus ancien que la copie présent) ;
6. la santé du disque (SMART) : les endroits remplacés et illisibles ne doivent pas augmenter d'un mois à l'autre ;
7. le kit de reprise (`kit/`) : le hub présent et identique à celui en service, chaque fichier du kit du PC relu
   contre son empreinte.

Environ 7 minutes pour 26 Go. Le résultat va dans `/var/lib/akashic-hub/backup-check.json` (lu par l'écran Serveur :
« Vérification du disque : le 01/12 à 05:31, tout est complet et se relit ») et le rapport complet dans
`backup-check.txt` à côté. Un problème : l'écran Serveur l'affiche, et le PC (petite carte) et le téléphone
(notification) le disent une fois par vérification. Pas de vérification depuis 40 jours : ils le disent aussi.

- La lancer tout de suite : `sudo systemctl start akashic-backup-check.service`, puis
  `sudo cat /var/lib/akashic-hub/backup-check.txt`.
- Installée par `sudo bash setup-backup.sh` (avec la sauvegarde de nuit) ; elle ne tourne jamais en même temps que
  la copie de nuit (les deux prennent le même verrou).
- Essayée le 8 décembre 2026 sur le vrai disque (sans `sudo`, contre une copie de la base) : bases intactes, hub
  d'essai au bon `head_seq` (12061), 3184 fichiers du catalogue et 4540 fichiers personnels relus sans erreur.

### La répétition du 2 décembre 2026

Faite sur le serveur lui-même, sans toucher au vrai : la sauvegarde remise dans un dossier d'essai (`~/repetition`),
un second hub lancé dessus sur un autre port, puis le tout effacé. Pour la refaire, aucune commande `sudo` n'est
nécessaire : `/opt/akashic-hub/AkashicRecords.Hub --Hub:DataDir=$HOME/repetition/data --Hub:Port=5299
--Hub:Listen=127.0.0.1 --Hub:Downloads=false --Hub:Compute=false`.

**Ce qui est revenu, vérifié** :
- les deux bases, intactes (contrôle d'intégrité SQLite), au même `head_seq` que le vrai serveur (11490) ;
- 3175 fichiers sur 3176, chacun avec exactement son contenu (empreinte recalculée) ;
- les coffres scellés : 305 fichiers sur 305, index intacts et identiques au disque ;
- les réglages du serveur (`hub.local.json`, identique à celui en service) et l'état de la boite mail ;
- **un appareil neuf et vide, appairé au hub remis, s'est reconstruit en entier** : 32 sortes de données, les mêmes
  lignes que sur le PC, à deux écarts près qui ne viennent pas de la sauvegarde (une recette ajoutée au PC après la
  copie, et 3 notes rapides du téléphone que le PC n'avait jamais reçues).

**Ce qu'elle a trouvé** :
- le disque était débranché depuis la coupure de courant : une nuit sans sauvegarde, sans alerte (§7, risque 15) ;
- un endroit illisible sur STOCKAGE : un morceau de musique n'a pas pu être relu (§7, risque 16) ;
- une commande de copie qui s'arrête au premier fichier illisible saute les étapes suivantes : d'où « une par une »
  à l'étape 6.

**Pas couvert** (un seul serveur, et il est en service) : l'installation sur une machine vierge (`install.sh`, le
service, les droits `chown`), l'ouverture des coffres (elle demande ta phrase, sur un appareil), la boite mail,
Tailscale.

---

## 7. Les points à risque, classés

À discuter ensemble ; aucun n'est corrigé dans ce document.

| # | Risque | Gravité | Proposition |
|---|---|---|---|
| 1 | ~~La sauvegarde de nuit oublie les Documents scellés~~ **Corrigé le 1er décembre 2026** (branche `feat/backup-sealed`) : la copie de nuit prend aussi les coffres chiffrés, `hub.local.json` et `mail-state.json` (pas `mail.json`). Vérifié le 2 décembre 2026 : le disque contient `cache/` et `reglages/`, et ils se remettent (§6, « La répétition »). | — | — |
| 2 | ~~La restauration n'a jamais été essayée.~~ **Répétée le 2 décembre 2026** (§6, « La répétition ») : bases, fichiers, coffres et reconstruction d'un appareil neuf vérifiés. | — | La refaire de temps en temps (une fois par an, ou après un gros changement du serveur). Depuis le 8 décembre 2026, une petite répétition se fait seule chaque mois (§6, « La vérification mensuelle »). |
| 3 | **Aucune copie hors de la maison.** Serveur et disque au même endroit : incendie, vol, surtension. L'archive vers Drive prévue au départ n'existe pas. | Haute | Une copie chiffrée hors site (Drive, ou un disque chez quelqu'un), au moins des bases et des Documents. |
| 4 | **Phrase des Documents** : un seul point de défaillance, par conception. | Haute (si oubli) | La noter (§0). |
| 5 | **Mis à jour le 2 décembre 2026 : `dev` est entièrement sur GitHub**, toutes les branches d'essai y sont fusionnées et aucun dossier de travail n'a de changement non enregistré. Restent hors de tout dépôt : `D:\workspace\akashic records.md` (le document de vision), `projets.txt`, `poemes\`. *Avant :* 2 commits de `dev` non envoyés, ~17 sur des branches d'essai de refonte, des changements non enregistrés dans 6 dossiers de travail ; et hors de tout dépôt : `D:\workspace\akashic records.md` (le document de vision), `projets.txt`, `poemes\`. | Moyenne | Pousser `dev` ; décider pour chaque branche d'essai (garder → pousser, abandonner → supprimer) ; mettre le document de vision dans le dépôt ou sur Drive. |
| 6 | **Clé de signature APK** : deux copies (PC + Drive). | Moyenne | Une 3ᵉ copie (§0). |
| 7 | ~~.NET 8 n'est plus maintenu depuis le 10 novembre 2026.~~ **Corrigé le 9 décembre 2026** : l'appli PC, le serveur et les outils sont passés à .NET 10 (version longue durée, maintenue jusqu'en novembre 2028). Le dossier de l'appli garde son nom `net8.0-windows`, pour que les données ne bougent pas. Le serveur n'a rien à installer (le hub emporte son .NET). | — | — |
| 8 | ~~MailKit 4.8.0 a une faille connue~~ **Corrigé le 2 décembre 2026** : MailKit 4.18.2 ; plus aucune faille connue dans les bibliothèques du serveur (`dotnet list package --vulnerable`), les mails de test se lisent à l'identique. | — | Actif sur le serveur après la prochaine installation du hub. |
| 9 | **Le jeton des appareils circule en clair** sur le Wi-Fi de la maison (pas de HTTPS). Par Tailscale, c'est chiffré. | Faible | Utiliser l'adresse Tailscale partout (§3.2). |
| 10 | ~~Les réglages du PC et du téléphone ne sont sauvegardés nulle part.~~ **Corrigé le 9 décembre 2026** : chaque appareil envoie ses réglages au serveur (table `device_settings` de `hub.db`, donc dans la sauvegarde de nuit), clés comprises ; un appareil réinstallé les reprend depuis Réglages → Synchronisation (« Reprendre les réglages de… »). Jamais depuis un profil à part, jamais mélangés entre appareils. | Faible | Rien. |
| 11 | ~~La liste des colonnes de fichiers du ménage du serveur doit rester alignée à la main avec les applis.~~ **Corrigé le 9 décembre 2026** : le test de synchronisation (partie 0) compare les listes du serveur, du PC et du téléphone, et vérifie que chaque colonne qui ressemble à un fichier dans le schéma du PC y figure. Il a trouvé un écart le jour même (deux colonnes du jeu de profil absentes du serveur), corrigé. | — | — |
| 12 | ~~Bibliothèques Android vieillissantes (Kotlin 1.9).~~ **Corrigé le 9 décembre 2026** : Kotlin 2.5, outil de build Android 9.5, Room 2.8, Compose et Media3 à jour. La cible reste Android 14 exprès : au-delà, Android 15+ dessine l'appli sous les barres du haut et du bas, à reprendre écran par écran le jour venu. | Faible | Rien, sauf si un futur Android refuse l'installation. |
| 13 | ~~`uninstall.sh` laisse la sauvegarde de nuit pointer vers un script effacé~~ **Corrigé le 2 décembre 2026** : il arrête aussi la sauvegarde de nuit (les copies sur le disque restent) ; après une réinstallation, `sudo bash setup-backup.sh` dans le dossier copié (`~/hub-AAAA-MM-JJ`). | — | — |
| 14 | **Les relevés de banque** dépendent de leur mise en page. | Faible | Rien à faire avant que ça casse ; l'appli prévient. |
| 15 | ~~Un disque débranché ne prévient personne.~~ **Corrigé le 3 décembre 2026** (branche `r2/server`) : après 2 jours sans bonne copie (ou jamais), l'écran Serveur affiche un avertissement et le PC et le téléphone le disent une fois par jour (§4.2). Actif quand le hub, le PC et le téléphone ont la nouvelle version (un ancien hub : pas de notification, l'écran Serveur avertit quand même). *Avant :* après la coupure de courant du 1er décembre 2026, STOCKAGE n'était plus branché : la nuit suivante n'a rien copié, et seul l'écran Serveur le montrait. | — | — |
| 16 | **STOCKAGE s'use** (vu le 2 décembre 2026 : « Medium Error » sur un fichier de musique). Son bilan de santé (`sudo smartctl -H -A -d sat /dev/sdb`, outil installé ce jour-là) : verdict « PASSED » mais **144 endroits déjà remplacés et 192 illisibles en attente** (un disque sain : 0 et 0). La copie de nuit ne relit jamais ce qu'elle a déjà copié ; depuis le 8 décembre 2026 la vérification mensuelle relit tout le disque et suit ces deux nombres (§6), et prévient s'ils montent ou si un fichier ne se relit plus. Le disque porte aussi tes films et fichiers. | Haute | Le fichier abîmé a été recopié (il se relit juste). **Remplacer le disque de sauvegarde** ; d'ici là, mettre ailleurs tout fichier personnel qui n'existe que sur STOCKAGE, et relire le bilan de temps en temps (les deux nombres ne doivent pas monter). |
| 17 | ~~Le disque de sauvegarde ne suffit pas seul~~ **Corrigé le 9 décembre 2026** : sans PC, il fallait un nouveau PC Windows, GitHub et un build pour réinstaller le serveur et les applis. Le disque porte maintenant le kit de reprise (§6, « Le kit de reprise ») : hub prêt à installer, appli Windows, APK, clé de signature, code. Actif sur le serveur après la prochaine installation du hub. | — | Relancer `build-restore-kit.cmd` après un gros changement des applis. |
| 18 | ~~Un serveur remis depuis la sauvegarde pouvait désynchroniser en silence les appareils restés en vie~~ **Corrigé le 9 décembre 2026** : le journal remis redonnait les mêmes numéros ; dès qu'un appareil renvoyait ses changements, l'autre ne voyait plus que le serveur était « en retard » et continuait avec des trous (reproduit par le test de synchro, scénario 25 : 18 recettes au lieu de 21 sur le téléphone, sans erreur). Chaque restauration donne maintenant un nouvel identifiant au journal, et chaque appareil repart de lui-même (§6, « Les appareils qui ont survécu »). Actif quand le serveur, le PC et le téléphone ont la nouvelle version. | — | Restauration à la main : ne pas oublier `new-journal` (§6, étape 5). |
| 19 | ~~Le SSD du serveur s'use sans que personne le voie~~ **Corrigé le 9 décembre 2026** : smartd tournait, mais ses alertes partaient dans une boîte mail root que personne ne lit. Le serveur relève maintenant la santé de son propre disque chaque jour à 04:45 et à chaque démarrage (`akashic-disk-health.timer`, en root, lecture seule) : usure, température, endroits remplacés ou illisibles. L'écran Serveur l'affiche sous « Disque du serveur » ; le PC et le téléphone préviennent si le disque se dit en panne, est presque usé, chauffe, a des endroits illisibles, ou si un compteur d'erreurs monte (l'avertissement reste une semaine), et aussi si le relevé n'a pas eu lieu depuis 3 jours. `AkashicRecords.Hub status` le dit aussi. | — | Si l'avertissement apparaît : faire une sauvegarde à la main (`sudo systemctl start akashic-backup.service`), puis préparer le remplacement du SSD (§6 et la reprise complète). |
| 20 | ~~La sauvegarde n'avait que 7 jours de mémoire~~ **Corrigé le 9 décembre 2026** : une erreur synchronisée partout (import raté, suppression en masse) et remarquée après 8 jours était déjà dans toutes les copies, et un fichier effacé quittait le disque la nuit même où le serveur l'effaçait. Les bases sont maintenant gardées comme un calendrier (chaque jour de la semaine, chaque semaine du mois, chaque mois de l'année, ~25 copies de ~11 Mo) et les fichiers effacés restent 6 mois dans `effaces/` ; `restore.sh --date=AAAA-MM-JJ` remet une copie plus ancienne avec ses fichiers (§4.2). | — | — |
| 21 | ~~Pas de plan si Android refuse l'APK~~ **Corrigé le 9 décembre 2026** : Google exige un développeur enregistré pour les applis hors Play Store (2026 dans quelques pays, partout en 2027). `installer-telephone-par-cable.cmd` installe l'appli depuis un PC par câble USB (adb, qui reste permis), et le kit de reprise emporte adb lui-même ; en dernier recours, un compte développeur gratuit à diffusion limitée (§3.7). | Moyenne (2027) | Rien avant que ça arrive ; à ce moment-là, §3.7. |

---

## 8. Mémo des commandes

**Sur le serveur** (après `ssh lgroussard@<IP-TAILSCALE>`, ou l'adresse locale) :

| Pour | Commande |
|---|---|
| Le serveur va bien ? | `curl http://127.0.0.1:5199/health` |
| Redémarrer le serveur | `sudo systemctl restart akashic-hub` |
| Appareils connus / en couper un | `sudo -u akashic /opt/akashic-hub/AkashicRecords.Hub devices` / `… revoke <id>` |
| Code d'appairage | `sudo -u akashic /opt/akashic-hub/AkashicRecords.Hub pair` |
| Boite des réservations | `sudo -u akashic /opt/akashic-hub/AkashicRecords.Hub mail` |
| Tout l'état d'un coup (service, place, sauvegarde, boite mail, appareils) | `sudo -u akashic /opt/akashic-hub/AkashicRecords.Hub status` |
| Dernière sauvegarde | `systemctl status akashic-backup.service` (ou la ligne « Sauvegarde » de `status`) |
| Lancer une sauvegarde tout de suite | `sudo systemctl start akashic-backup.service` |
| Vérifier le disque de sauvegarde tout de suite (§6) | `sudo systemctl start akashic-backup-check.service`, puis `sudo cat /var/lib/akashic-hub/backup-check.txt` |
| Remettre le serveur depuis le disque (§6) | `sudo bash restore.sh STOCKAGE --dry-run`, puis sans `--dry-run` |
| Tailscale | `tailscale status` / `sudo tailscale up` |
| Mettre à jour Ubuntu | `sudo apt update && sudo apt upgrade` |

**Sur le PC** (dans `D:\workspace\akashic-records`) :

| Pour | Commande |
|---|---|
| **Tout le quotidien** (PC, APK, serveur, tests, état) | double-clic dans le dossier `taches\` (voir `taches\LISEZ-MOI.md`) |
| Construire l'appli PC | `& "C:\Program Files\dotnet\dotnet.exe" build AkashicRecords.sln` |
| Construire l'appli téléphone | `.\build-mobile.ps1` (`-DryRun` : voir sans rien faire ; `-WithData` : aussi l'ancien paquet des données) |
| Construire le serveur | `.\build-hub.ps1` |
| Préparer le modèle d'agrandissement | `.\build-compute-seed.ps1` |
| Mettre à jour le kit de reprise sur le disque (§6) | `.\build-restore-kit.ps1` (ou double-clic sur `build-restore-kit.cmd`) |
| Récupérer le dernier code | `git pull` |
