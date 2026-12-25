# Les tâches d'Akashic

Un double-clic sur un fichier de ce dossier, et la tâche se fait. La fenêtre reste ouverte à la fin pour lire le résultat.

| Fichier | Ce que ça fait | Durée | À savoir |
|---|---|---|---|
| `etat.cmd` | Montre où en sont le code, l'appli PC, l'APK, la sauvegarde et le serveur | quelques secondes | Ne change rien |
| `usage.cmd` | Montre ce qui sert vraiment dans l'appli (nombres et dates, jamais le contenu) | quelques secondes | Ne change rien |
| `tests.cmd` | Lance tous les tests | quelques minutes | `-SansTelephone` : sans ceux du téléphone |
| `sauvegarde.cmd` | Sauvegarde les données du PC | moins d'une minute | Garde les 3 dernières copies |
| `pc.cmd` | Sauvegarde, ferme Akashic, le reconstruit et le relance | 1 à 2 minutes | Demande avant de fermer |
| `apk.cmd` | Construit l'appli téléphone, la met sur le Drive et sur le serveur | environ 5 minutes | Reste à l'installer sur le téléphone |
| `serveur.cmd` | Reconstruit le serveur, l'envoie sur le mini-PC et l'installe | quelques minutes | Demande le mot de passe du serveur |
| `tout.cmd` | Tests, APK, appli PC puis serveur | une dizaine de minutes | S'arrête à la première erreur |

`pc`, `apk`, `serveur` et `tout` construisent toujours la branche `dev` du dossier principal, après avoir récupéré ce qui
est publié sur GitHub. `tests` teste le dossier où il se trouve.

Si le serveur est envoyé mais pas installé : `ssh -t <serveur> "bash ~/maj-hub"` (la commande exacte est affichée).

## Les tâches plus rares (à la racine du dépôt)

| Fichier | Pour quoi |
|---|---|
| `build-restore-kit.cmd` | Mettre à jour le kit de reprise sur le serveur |
| `installer-telephone-par-cable.cmd` | Installer l'APK par câble USB |
| `check-budget.ps1` | Vérifier le budget avec les vrais relevés |
| `build-compute-seed.ps1` | Préparer le modèle d'agrandissement du serveur |
| `build-crossword-words.ps1` | Refaire les listes de mots croisés et de cuisine |
| `merge-phone.ps1` | Ancienne fusion téléphone → PC (remplacée par la synchro) |
| `clean-free-space.ps1` | Effacer les traces des fichiers supprimés sur un disque |

## Ajouter une tâche

Le code va dans `scripts\<nom>.ps1` (il commence par charger `commun.ps1`), avec un `<nom>.cmd` copié sur les autres.
Ajoute une ligne au tableau ci-dessus et une à `AGENTS.md`.
