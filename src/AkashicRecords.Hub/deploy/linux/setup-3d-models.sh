#!/usr/bin/env bash
# Exposes one existing folder read-only to the hub. Blend files are converted to GLB on demand.
set -euo pipefail

if [ "$(id -u)" -ne 0 ]; then
    echo "A lancer avec sudo : sudo bash setup-3d-models.sh '/chemin/du/dossier'" >&2
    exit 1
fi
if [ "$#" -ne 1 ]; then
    echo "Usage : sudo bash setup-3d-models.sh '/chemin/du/dossier'" >&2
    exit 1
fi
if ! systemctl is-enabled akashic-hub >/dev/null 2>&1; then
    echo "Le service akashic-hub n'est pas installe." >&2
    exit 1
fi
if ! command -v setfacl >/dev/null 2>&1; then
    echo "setfacl est requis (paquet acl). Installe-le puis relance ce script." >&2
    exit 1
fi
SOURCE="$(realpath -e -- "$1")"
if [ ! -d "$SOURCE" ]; then echo "Le chemin source n'est pas un dossier." >&2; exit 1; fi
case "$SOURCE" in *:*|*\\*) echo "Le chemin ne peut pas contenir deux-points ou antislash." >&2; exit 1 ;; esac
case "$SOURCE" in *$'\n'*) echo "Le chemin ne peut pas contenir de retour a la ligne." >&2; exit 1 ;; esac

DATA=/var/lib/akashic-hub
TARGET="$DATA/3d-models-source"
SOURCE_LINK=/etc/akashic-3d-models-source
DROPIN_DIR=/etc/systemd/system/akashic-hub.service.d
DROPIN="$DROPIN_DIR/3d-models.conf"
if [ ! -d "$DATA" ]; then echo "Dossier de donnees introuvable : $DATA" >&2; exit 1; fi
if [ -e "$TARGET" ] && [ ! -d "$TARGET" ]; then echo "La destination existe et n'est pas un dossier : $TARGET" >&2; exit 1; fi
if [ -d "$TARGET" ] && [ -n "$(find "$TARGET" -mindepth 1 -maxdepth 1 -print -quit)" ]; then
    echo "La destination n'est pas vide : $TARGET. Aucun fichier ne sera remplace." >&2
    exit 1
fi

if ! command -v blender >/dev/null 2>&1; then
    if ! command -v apt-get >/dev/null 2>&1; then
        echo "Blender est requis pour convertir les fichiers .blend. Installe-le puis relance ce script." >&2
        exit 1
    fi
    echo "Installation de Blender pour les apercus 3D a la demande..."
    apt-get update -qq
    DEBIAN_FRONTEND=noninteractive apt-get install -y -qq blender
fi

escape_systemd() {
    sed -e 's/\\/\\x5c/g' -e 's/ /\\x20/g' -e 's/\t/\\x09/g'
}
SOURCE_ESCAPED="$(printf '%s' "$SOURCE" | escape_systemd)"
TARGET_ESCAPED="$(printf '%s' "$TARGET" | escape_systemd)"
LEGACY_EXPECTED="$(printf '[Service]\nBindReadOnlyPaths=%s:%s' "$SOURCE_ESCAPED" "$TARGET_ESCAPED")"
EXPECTED="$(printf '[Service]\nBindReadOnlyPaths=%s:%s' "$SOURCE_LINK" "$TARGET")"

EXISTING=""
if [ -e "$DROPIN" ]; then
    EXISTING="$(cat "$DROPIN")"
    if [ "$EXISTING" != "$EXPECTED" ] && [ "$EXISTING" != "$LEGACY_EXPECTED" ]; then
        echo "Configuration existante differente : $DROPIN. Aucun fichier de configuration n'a ete remplace." >&2
        exit 1
    fi
fi

if [ -L "$SOURCE_LINK" ]; then
    if ! LINKED_SOURCE="$(realpath -e -- "$SOURCE_LINK")"; then
        echo "Alias de source existant invalide : $SOURCE_LINK" >&2
        exit 1
    fi
    if [ "$LINKED_SOURCE" != "$SOURCE" ]; then
        echo "Alias de source existant pointe vers un autre dossier : $SOURCE_LINK" >&2
        exit 1
    fi
elif [ -e "$SOURCE_LINK" ]; then
    echo "L'alias de source existe et n'est pas un lien symbolique : $SOURCE_LINK" >&2
    exit 1
else
    ln -s -- "$SOURCE" "$SOURCE_LINK"
fi

if [ -e "$DROPIN" ]; then
    if [ "$EXISTING" = "$LEGACY_EXPECTED" ]; then
        printf '%s\n' "$EXPECTED" > "$DROPIN"
    fi
else
    mkdir -p "$DROPIN_DIR"
    printf '%s\n' "$EXPECTED" > "$DROPIN"
    chmod 644 "$DROPIN"
fi

if [ ! -d "$TARGET" ]; then install -d -o akashic -g akashic -m 750 "$TARGET"; fi

# The service can traverse parent directories, enumerate folders, and read Blender and GLB files only.
parent="$(dirname "$SOURCE")"
while [ "$parent" != "/" ]; do
    setfacl -n -m u:akashic:--x -- "$parent"
    parent="$(dirname "$parent")"
done
find "$SOURCE" -type d -exec setfacl -n -m u:akashic:rx -- {} +
find "$SOURCE" -type f \( -iname '*.blend' -o -iname '*.glb' \) -exec setfacl -n -m u:akashic:r-- -- {} +
if sudo -u akashic find "$SOURCE" -type f \( -iname '*.blend' -o -iname '*.glb' \) ! -readable -print -quit | grep -q .; then
    echo "Le compte akashic n'a pas acces effectif a tous les fichiers Blender/GLB. Verifie les masques ACL du dossier." >&2
    exit 1
fi

systemctl daemon-reload
systemctl restart akashic-hub
systemctl is-active --quiet akashic-hub || {
    echo "Le hub ne redemarre pas. Voir : journalctl -u akashic-hub -n 50" >&2
    exit 1
}
echo "Dossier de modeles expose en lecture seule : $SOURCE"
echo "Destination privee du hub : $TARGET"
echo "Les fichiers .blend sont convertis en GLB uniquement quand un modele est choisi dans Archives."
echo "Relance ce script apres l'ajout de nouveaux fichiers .blend ou .glb pour leur donner l'acces de lecture."
