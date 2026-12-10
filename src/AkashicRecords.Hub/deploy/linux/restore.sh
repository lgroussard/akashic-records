#!/usr/bin/env bash
# Puts the hub back from the backup disk (GUIDE-REPRISE.md §6, steps 3 to 9), on a machine where install.sh has run.
#
#   sudo bash restore.sh STOCKAGE --dry-run     # first: what it would do, changes nothing
#   sudo bash restore.sh STOCKAGE               # then for real
#   sudo bash restore.sh /mnt/s                 # the disk already mounted somewhere (or a copy of akashic-sauvegarde)
#
# The argument: the disk's label (mounted read-only on /mnt/akashic-restauration), or a folder holding
# akashic-sauvegarde/ (or that folder itself). The disk is only ever read.
#
# What it does, in order:
#   3. stops the service akashic-hub
#   5. puts back the most recent databases (base/hub-AAAA-MM-JJ.db, downloads-…; --date=AAAA-MM-JJ: an older one),
#      without their -wal/-shm files
#      and gives the journal a new id, so the devices that survived start over with it (HubStore.Journal.cs)
#   6. copies the catalogue's files (blobs/), the sealed stores (cache/) and the mailbox state (reglages/mail-state.json),
#      one part after the other: a file the disk cannot read any more is skipped and listed, the rest carries on
#   7. gives the data folder back to the service's user (akashic)
#   8. puts back the server's settings (reglages/hub.local.json; the current one kept as hub.local.json.avant-restauration)
#   9. starts the service and compares its head_seq with the database put back
# Then prints a summary (also kept in <data>/restauration-AAAA-MM-JJ.txt) and what is left to do by hand (step 10).
#
# Safe by default: --dry-run first; a data folder that already holds data (files, or a journal that is not empty) is
# never overwritten without --force.
#
# Settings for a test away from a real server (never needed on the mini-PC):
#   AKASHIC_DATA (/var/lib/akashic-hub), AKASHIC_APP (/opt/akashic-hub), AKASHIC_USER (akashic),
#   AKASHIC_MOUNT (/mnt/akashic-restauration), AKASHIC_NO_ROOT=1 (run without sudo).
set -uo pipefail

DATA="${AKASHIC_DATA:-/var/lib/akashic-hub}"
APP="${AKASHIC_APP:-/opt/akashic-hub}"
SERVICE_USER="${AKASHIC_USER:-akashic}"
MOUNT="${AKASHIC_MOUNT:-/mnt/akashic-restauration}"
SERVICE=akashic-hub

usage() {
    echo "Usage : sudo bash restore.sh <etiquette du disque | dossier> [--dry-run] [--force] [--date=AAAA-MM-JJ]"
    echo "  --date : une copie plus ancienne de la base (voir les dates dans base/), au lieu de la plus recente"
    echo "  ex. : sudo bash restore.sh STOCKAGE --dry-run"
}

SOURCE_ARG=""
DRY=0
FORCE=0
WANT_DATE=""
for a in "$@"; do
    case "$a" in
        --dry-run|-n) DRY=1 ;;
        --force) FORCE=1 ;;
        --date=*) WANT_DATE=${a#--date=} ;;
        -h|--help) usage; exit 0 ;;
        -*) echo "Option inconnue : $a" >&2; usage >&2; exit 2 ;;
        *) if [ -n "$SOURCE_ARG" ]; then echo "Un seul disque ou dossier a la fois." >&2; exit 2; fi; SOURCE_ARG="$a" ;;
    esac
done
[ -n "$SOURCE_ARG" ] || { usage >&2; exit 2; }

if [ "$DRY" -eq 0 ] && [ "$(id -u)" -ne 0 ] && [ "${AKASHIC_NO_ROOT:-}" != 1 ]; then
    echo "A lancer avec sudo : sudo bash restore.sh $SOURCE_ARG   (ou --dry-run pour voir sans rien changer)" >&2
    exit 1
fi

say() { echo "$*"; }
step() { echo; echo "== $* =="; }
# In a dry run, prints the command instead of running it.
run() { if [ "$DRY" -eq 1 ]; then echo "  [essai] $*"; else "$@"; fi; }
human() { # bytes -> "12 Mo"
    local b=${1:-0}
    if [ "$b" -ge 1073741824 ]; then awk -v b="$b" 'BEGIN { printf "%.1f Go", b / 1073741824 }'
    elif [ "$b" -ge 1048576 ]; then echo "$((b / 1048576)) Mo"
    else echo "$((b / 1024)) Ko"; fi
}
count_files() { # files under a folder, its own tmp/ (unfinished uploads) left out
    if [ -d "$1" ]; then (cd "$1" && find . -type f ! -path './tmp/*' 2>/dev/null | wc -l | tr -d ' '); else echo 0; fi
}
bytes_of() { [ -e "$1" ] && du -sb "$1" 2>/dev/null | cut -f1 || echo 0; }

# ---------------------------------------------------------------- where the backup is
if [ -d "$SOURCE_ARG" ]; then
    ROOT="$SOURCE_ARG"
else
    LABEL="$SOURCE_ARG"
    ROOT=""
    if command -v findmnt >/dev/null; then ROOT=$(findmnt -rn -o TARGET -S "LABEL=$LABEL" 2>/dev/null | head -1 || true); fi
    if [ -z "$ROOT" ]; then
        if [ "$DRY" -eq 1 ] && [ "$(id -u)" -ne 0 ]; then
            echo "Le disque $LABEL n'est pas monte, et le monter demande sudo : sudo bash restore.sh $LABEL --dry-run" >&2
            exit 1
        fi
        mkdir -p "$MOUNT"
        # Read-only: restoring never writes to the backup disk.
        if ! mount -t ntfs3 -o ro "LABEL=$LABEL" "$MOUNT" 2>/dev/null && ! mount -o ro "LABEL=$LABEL" "$MOUNT" 2>/dev/null; then
            echo "Disque '$LABEL' introuvable. Branche-le, puis : lsblk -f   (la colonne LABEL donne son nom)" >&2
            exit 1
        fi
        ROOT="$MOUNT"
        say "Disque $LABEL monte en lecture seule sur $MOUNT"
    fi
fi
if [ -d "$ROOT/akashic-sauvegarde/base" ]; then SRC="$ROOT/akashic-sauvegarde"
elif [ -d "$ROOT/base" ]; then SRC="$ROOT"
else
    echo "Pas de sauvegarde Akashic dans $ROOT (dossier akashic-sauvegarde/base attendu)." >&2
    exit 1
fi
SRC="$(cd "$SRC" && pwd)"

latest() { { ls -1 "$SRC/base/$1-"*.db 2>/dev/null || true; } | sort | tail -1; }
HUB_DB=$(latest hub)
DL_DB=$(latest downloads)
# --date: an older copy (backup.sh keeps each day of the last week, each week of the last 5, each month of the year).
if [ -n "$WANT_DATE" ]; then
    HUB_DB="$SRC/base/hub-$WANT_DATE.db"
    if [ ! -f "$HUB_DB" ]; then
        echo "Pas de copie du $WANT_DATE. Les dates gardees :" >&2
        ls -1 "$SRC/base/" | sed -n 's/^hub-\(.*\)\.db$/  \1/p' >&2
        exit 1
    fi
    # The downloads list of that day, or the closest one before it.
    DL_DB=$({ ls -1 "$SRC/base/downloads-"*.db 2>/dev/null || true; } | sort | awk -v max="$SRC/base/downloads-$WANT_DATE.db" '$0 <= max' | tail -1)
fi
[ -n "$HUB_DB" ] || { echo "Aucune base hub-AAAA-MM-JJ.db dans $SRC/base." >&2; exit 1; }

# Tools: sqlite3 to read the journal's head, rsync to copy (cp otherwise). A fresh server may lack them.
if [ "$DRY" -eq 0 ] && command -v apt-get >/dev/null && { ! command -v sqlite3 >/dev/null || ! command -v rsync >/dev/null; }; then
    say "Installation de sqlite3 et rsync..."
    apt-get install -y -qq sqlite3 rsync >/dev/null 2>&1 || say "  (pas pu : la suite fait sans)"
fi
head_of() { # the journal's last seq in a hub database, or "?" without sqlite3
    if command -v sqlite3 >/dev/null; then sqlite3 "$1" "select coalesce(max(seq),0) from sync_log" 2>/dev/null || echo "?"; else echo "?"; fi
}
BACKUP_HEAD=$(head_of "$HUB_DB")

say "Sauvegarde : $SRC"
[ -f "$SRC/DERNIERE-SAUVEGARDE.txt" ] && sed 's/^/  /' "$SRC/DERNIERE-SAUVEGARDE.txt"
say "Base $([ -n "$WANT_DATE" ] && echo "choisie (--date)" || echo "la plus recente") : $(basename "$HUB_DB") ($(human "$(bytes_of "$HUB_DB")"), head_seq $BACKUP_HEAD)"
[ -n "$DL_DB" ] && say "Telechargements : $(basename "$DL_DB")"
say "Fichiers du catalogue : $(count_files "$SRC/blobs") ($(human "$(bytes_of "$SRC/blobs")"))"
[ -d "$SRC/cache" ] && say "Coffres chiffres : $(count_files "$SRC/cache") fichiers"
say "Vers : $DATA (programme et reglages : $APP)"
[ "$DRY" -eq 1 ] && say "ESSAI (--dry-run) : rien ne sera change."

# ---------------------------------------------------------------- never over existing data without --force
existing=""
if [ "$(count_files "$DATA/blobs")" -gt 0 ]; then
    existing="$(count_files "$DATA/blobs") fichiers dans $DATA/blobs"
fi
if [ -f "$DATA/hub.db" ]; then
    here=$(head_of "$DATA/hub.db")
    if [ "$here" != "?" ] && [ "$here" != 0 ]; then existing="${existing:+$existing, }un journal de $here lignes dans $DATA/hub.db"
    elif [ "$here" = "?" ] && [ "$(bytes_of "$DATA/hub.db")" -gt 1048576 ]; then existing="${existing:+$existing, }$DATA/hub.db ($(human "$(bytes_of "$DATA/hub.db")"))"
    fi
fi
if [ -n "$existing" ]; then
    if [ "$FORCE" -eq 1 ]; then
        say "ATTENTION : le dossier de donnees n'est pas vide ($existing) : --force, il sera remplace."
    elif [ "$DRY" -eq 1 ]; then
        say "ATTENTION : le dossier de donnees n'est pas vide ($existing) : la vraie restauration refusera sans --force."
    else
        echo "Le dossier de donnees n'est pas vide : $existing." >&2
        echo "Rien n'a ete touche. Si c'est bien ce serveur-ci qu'il faut remplacer par la sauvegarde : ajoute --force." >&2
        exit 1
    fi
fi

# ---------------------------------------------------------------- 3. stop the service
have_systemctl() { command -v systemctl >/dev/null; }
step "3. Arret du service"
if have_systemctl && systemctl is-active --quiet "$SERVICE" 2>/dev/null; then run systemctl stop "$SERVICE"
elif have_systemctl; then say "  deja arrete"
else say "  systemctl absent : le service n'est pas gere ici"; fi

UNREADABLE=()
REPORT=()
# Copies a folder file by file; never stops on a file it cannot read: those are listed afterwards by comparing
# both sides (name and size), whatever the copy tool said.
copy_tree() { # label src dest
    local label=$1 from=$2 to=$3 log
    if [ ! -d "$from" ]; then say "  $label : absent de la sauvegarde"; return; fi
    local n; n=$(count_files "$from")
    if [ "$DRY" -eq 1 ]; then
        say "  [essai] copier $label : $n fichiers ($(human "$(bytes_of "$from")")) -> $to"
        return
    fi
    mkdir -p "$to"
    log=$(mktemp)
    if command -v rsync >/dev/null; then rsync -rt --exclude /tmp/ "$from/" "$to/" 2>"$log"
    else cp -rp "$from/." "$to/" 2>"$log"; fi
    local missing
    missing=$(comm -23 \
        <(cd "$from" && find . -type f ! -path './tmp/*' -printf '%P\t%s\n' 2>/dev/null | sort) \
        <(cd "$to" && find . -type f ! -path './tmp/*' -printf '%P\t%s\n' 2>/dev/null | sort) | cut -f1)
    local bad=0
    if [ -n "$missing" ]; then
        while IFS= read -r f; do UNREADABLE+=("$label/$f"); bad=$((bad + 1)); done <<< "$missing"
    fi
    say "  $label : $((n - bad)) fichiers sur $n copies" "$([ "$bad" -gt 0 ] && echo "- $bad illisibles (liste a la fin)")"
    REPORT+=("$label : $((n - bad))/$n fichiers")
    if [ "$bad" -gt 0 ] && [ -s "$log" ]; then sed -n '1,5s/^/    /p' "$log"; fi
    rm -f "$log"
}

copy_file() { # label src dest
    local label=$1 from=$2 to=$3
    if [ ! -f "$from" ]; then say "  $label : absent de la sauvegarde"; return 1; fi
    if [ "$DRY" -eq 1 ]; then say "  [essai] copier $label ($(human "$(bytes_of "$from")")) -> $to"; return 0; fi
    if cp -f "$from" "$to.part" 2>/dev/null && mv -f "$to.part" "$to"; then
        say "  $label -> $to"; REPORT+=("$label : remis"); return 0
    fi
    rm -f "$to.part"
    UNREADABLE+=("$label ($from)")
    say "  $label : ILLISIBLE ($from)"
    return 1
}

# ---------------------------------------------------------------- 5. databases
step "5. Bases de donnees"
run mkdir -p "$DATA"
for f in hub.db-wal hub.db-shm downloads.db-wal downloads.db-shm; do
    [ -e "$DATA/$f" ] && run rm -f "$DATA/$f"
done
copy_file "base $(basename "$HUB_DB")" "$HUB_DB" "$DATA/hub.db"
[ -n "$DL_DB" ] && copy_file "base $(basename "$DL_DB")" "$DL_DB" "$DATA/downloads.db"
if [ "$DRY" -eq 0 ] && command -v sqlite3 >/dev/null && [ -f "$DATA/hub.db" ]; then
    check=$(sqlite3 "$DATA/hub.db" "pragma quick_check" 2>&1 | head -1)
    say "  controle de la base : $check"
    [ "$check" = ok ] || REPORT+=("controle de hub.db : $check")
fi
# A new journal id (HubStore.Journal.cs): the restored journal hands out again numbers the surviving devices have
# already read past; seeing a new id, each of them starts over with this server on its own (everything sent again,
# merged, nothing deleted) instead of carrying on with holes. With it, where the backup's journal ends (journal_base):
# a row at or below it is older than what the devices hold, so they send theirs on top instead of merging it in.
if [ "$DRY" -eq 1 ]; then
    say "  [essai] nouvel identifiant du journal (les appareils repartiront d'eux-memes)"
elif [ -f "$DATA/hub.db" ]; then
    journal=$(cat /proc/sys/kernel/random/uuid 2>/dev/null | tr -d '-')
    [ -n "$journal" ] || journal=$(date +%s%N)
    if command -v sqlite3 >/dev/null &&
        sqlite3 "$DATA/hub.db" "CREATE TABLE IF NOT EXISTS hub_meta(key TEXT PRIMARY KEY, value TEXT NOT NULL); INSERT INTO hub_meta(key, value) VALUES ('journal_id', '$journal') ON CONFLICT(key) DO UPDATE SET value = excluded.value; INSERT INTO hub_meta(key, value) SELECT 'journal_base', CAST(COALESCE(MAX(seq), 0) AS TEXT) FROM sync_log WHERE true ON CONFLICT(key) DO UPDATE SET value = excluded.value;" 2>/dev/null; then
        say "  nouvel identifiant du journal : $journal (les appareils repartiront d'eux-memes)"
    elif [ -x "$APP/AkashicRecords.Hub" ] && "$APP/AkashicRecords.Hub" new-journal "--Hub:DataDir=$DATA" >/dev/null 2>&1; then
        say "  nouvel identifiant du journal donne (les appareils repartiront d'eux-memes)"
    else
        say "  identifiant du journal PAS change : apres le demarrage, sudo -u $SERVICE_USER $APP/AkashicRecords.Hub new-journal (service arrete)"
        REPORT+=("identifiant du journal non change")
    fi
fi

# ---------------------------------------------------------------- 6. files, sealed stores, mailbox state
step "6. Fichiers, coffres chiffres, etat de la boite mail"
copy_tree blobs "$SRC/blobs" "$DATA/blobs"
# An older database may point at files the hub has deleted since: those the backup kept aside (effaces/) come back too.
# The ones nothing uses any more leave again by themselves (BlobCleaner, 30 days).
if [ -n "$WANT_DATE" ] && [ -d "$SRC/effaces" ]; then
    for kept in "$SRC/effaces"/*/blobs; do
        [ -d "$kept" ] && copy_tree "effaces/$(basename "$(dirname "$kept")")" "$kept" "$DATA/blobs"
    done
fi
copy_tree cache "$SRC/cache" "$DATA/compute/models/.cache"
copy_file "reglages/mail-state.json" "$SRC/reglages/mail-state.json" "$DATA/mail-state.json" || true

# ---------------------------------------------------------------- 7. ownership
step "7. Droits du service"
if id "$SERVICE_USER" >/dev/null 2>&1; then run chown -R "$SERVICE_USER:$SERVICE_USER" "$DATA"
else say "  utilisateur '$SERVICE_USER' absent (install.sh pas encore lance ?) : droits non changes"; REPORT+=("droits : utilisateur $SERVICE_USER absent"); fi

# ---------------------------------------------------------------- 8. server settings
step "8. Reglages du serveur"
if [ -f "$SRC/reglages/hub.local.json" ]; then
    [ -f "$APP/hub.local.json" ] && run cp -f "$APP/hub.local.json" "$APP/hub.local.json.avant-restauration"
    copy_file "reglages/hub.local.json" "$SRC/reglages/hub.local.json" "$APP/hub.local.json" || true
    settings="$SRC/reglages/hub.local.json"
    if grep -q '"EntityTypes"' "$settings" && ! tr -d ' \n\r\t' < "$settings" | grep -q '"EntityTypes":\["\*"\]'; then
        say "  ATTENTION : ce hub.local.json a sa propre liste EntityTypes : elle doit etre [\"*\"] (ou retiree), sinon le serveur refuse des types (GUIDE-REPRISE §4.1)."
        REPORT+=("hub.local.json : liste EntityTypes a verifier")
    fi
    saved_data=$(grep -o '"DataDir"[^"]*"[^"]*"' "$settings" | sed 's/.*"\([^"]*\)"$/\1/' || true)
    if [ -n "$saved_data" ] && [ "$saved_data" != "$DATA" ]; then
        say "  ATTENTION : ce hub.local.json dit DataDir = $saved_data, pas $DATA : corrige-le dans $APP/hub.local.json."
        REPORT+=("hub.local.json : DataDir $saved_data different de $DATA")
    fi
else
    say "  pas de reglages/hub.local.json dans la sauvegarde : ceux de install.sh restent"
fi

# ---------------------------------------------------------------- 9. start and compare
step "9. Demarrage et verification"
PORT=$(grep -o '"Port"[^0-9]*[0-9]*' "$APP/hub.local.json" 2>/dev/null | grep -o '[0-9]*$' || true)
PORT=${PORT:-5199}
HEALTH="http://127.0.0.1:$PORT/health"
LIVE_HEAD="?"
if [ "$DRY" -eq 1 ]; then
    run systemctl start "$SERVICE"
    say "  [essai] puis comparer le head_seq de $HEALTH avec celui de la base remise ($BACKUP_HEAD)"
else
    if have_systemctl; then systemctl start "$SERVICE"; fi
    for _ in $(seq 1 30); do
        answer=$(curl -fsS -m 2 "$HEALTH" 2>/dev/null || true)
        if [ -n "$answer" ]; then LIVE_HEAD=$(echo "$answer" | grep -o '"head_seq": *[0-9]*' | grep -o '[0-9]*$' || echo "?"); break; fi
        sleep 1
    done
    if [ "$LIVE_HEAD" = "?" ]; then say "  le service ne repond pas sur $HEALTH : journalctl -u $SERVICE -n 50"
    else say "  le service repond : head_seq $LIVE_HEAD (base remise : $BACKUP_HEAD)"; fi
fi

# ---------------------------------------------------------------- summary
if [ "$DRY" -eq 1 ]; then
    echo
    say "Essai termine : rien n'a ete change. Pour de vrai : sudo bash restore.sh $SOURCE_ARG$([ "$FORCE" -eq 1 ] && echo " --force")"
    exit 0
fi
SUMMARY="$DATA/restauration-$(date +%F).txt"
status=0
{
    echo "Restauration du $(date '+%F %T') depuis $SRC"
    echo "Base : $(basename "$HUB_DB"), head_seq $BACKUP_HEAD"
    for r in "${REPORT[@]}"; do echo "  $r"; done
    if [ "$LIVE_HEAD" = "?" ]; then echo "SERVICE : ne repond pas"
    elif [ "$BACKUP_HEAD" = "?" ]; then echo "Service : head_seq $LIVE_HEAD (sqlite3 absent : pas de comparaison)"
    elif [ "$LIVE_HEAD" = "$BACKUP_HEAD" ] && [ "$LIVE_HEAD" != 0 ]; then echo "Service : head_seq $LIVE_HEAD = base remise : OK"
    else echo "SERVICE : head_seq $LIVE_HEAD, base remise $BACKUP_HEAD : DIFFERENT"; fi
    if [ "${#UNREADABLE[@]}" -gt 0 ]; then
        echo "Fichiers illisibles sur le disque (${#UNREADABLE[@]}) : ils manquent, le reste est bon."
        echo "  Le nom d'un fichier de blobs est son empreinte ; ce que c'etait :"
        echo "  sudo sqlite3 $DATA/hub.db \"select payload from entities where payload like '%<nom>%'\""
        echo "  Le PC garde tous les fichiers : retrouve-le la-bas (GUIDE-REPRISE §6)."
        for f in "${UNREADABLE[@]}"; do echo "    $f"; done
    fi
} > "$SUMMARY.part" 2>/dev/null && mv -f "$SUMMARY.part" "$SUMMARY" || SUMMARY=""
echo
echo "================ Resume ================"
if [ -n "$SUMMARY" ]; then cat "$SUMMARY"; echo "(garde dans $SUMMARY)"; fi
[ "${#UNREADABLE[@]}" -gt 0 ] && status=3
{ [ "$LIVE_HEAD" = "?" ] || { [ "$BACKUP_HEAD" != "?" ] && [ "$LIVE_HEAD" != "$BACKUP_HEAD" ]; }; } && status=1
echo
echo "Reste a faire a la main (GUIDE-REPRISE §6, etapes 10-11) :"
echo "  - modele d'agrandissement (§4.8), boite mail : sudo -u $SERVICE_USER $APP/AkashicRecords.Hub mail (§4.9)"
echo "  - sauvegarde de nuit : sudo bash setup-backup.sh (dans le dossier copie a l'etape 2), Tailscale : sudo tailscale up"
echo "  - reappairer les appareils ; tes fichiers : rsync -rt $SRC/fichiers/ ~/fichiers/"
echo "  - tout verifier d'un coup : sudo -u $SERVICE_USER $APP/AkashicRecords.Hub status"
exit $status
