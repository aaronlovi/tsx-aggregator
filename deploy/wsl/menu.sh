#!/usr/bin/env bash
# Menu for the tsx stack on the deploy laptop (Ubuntu on WSL). Every everyday task, by number.
#   bash deploy/wsl/menu.sh                  open the menu
#   bash deploy/wsl/menu.sh --install-alias  add "alias tsx=..." to ~/.bashrc, so typing "tsx" opens it
# Wraps deploy/wsl/stack.sh (Docker compose) and tsx-ops (dotnet run). See deploy/README.md.
set -uo pipefail

self=$(readlink -f "$0")
repo=$(git -C "$(dirname "$self")" rev-parse --show-toplevel)
stack="$repo/deploy/wsl/stack.sh"
backups="$HOME/backups"
snapshots="$repo/snapshots"

if [ "${1:-}" = "--install-alias" ]; then
    line="alias tsx='bash $self'"
    if grep -qxF "$line" "$HOME/.bashrc" 2>/dev/null; then
        echo "Already in ~/.bashrc. Type: tsx"
    else
        printf '\n# tsx stack menu (tsx-aggregator deploy/wsl/menu.sh)\n%s\n' "$line" >> "$HOME/.bashrc"
        echo "Added to ~/.bashrc. Open a new Ubuntu window (or run: source ~/.bashrc), then type: tsx"
    fi
    exit 0
fi

# Ctrl+C stops what a menu item is running (e.g. following logs) and comes back here. A handler, not an
# ignore: children get the default action back, so they stop; the menu just carries on.
trap ':' INT

tsx_ops() {
    if ! command -v dotnet >/dev/null 2>&1; then
        echo "dotnet not found. See deploy/README.md section 4.2 (and open a new Ubuntu window afterwards)."
        return 1
    fi
    (cd "$repo/src" && dotnet run --project tsx-ops -- "$@")
}

confirm() {
    local answer
    read -rp "$1 [y/N] " answer
    [ "$answer" = "y" ] || [ "$answer" = "Y" ]
}

pause_for_enter() {
    read -rp "Press Enter for the menu..." _
}

choose_service() {
    local s
    echo "  1 tsx-aggregator   2 tsx-webapi   3 tsx-web   4 postgres"
    read -rp "  Which? [1] " s
    case "${s:-1}" in
        2) echo tsx-webapi ;;
        3) echo tsx-web ;;
        4) echo postgres ;;
        *) echo tsx-aggregator ;;
    esac
}

recent_lines() {
    # $1 = grep pattern, $2 = since (docker logs --since)
    docker logs --since "$2" tsx-aggregator 2>&1 | grep -E "$1" | tail -20 | cut -c1-220
}

# Fills the array "files" with the newest 12 files in $1 matching the name pattern $2 and prints them numbered,
# 1 = newest. Newest by name: snapshots and backups both start with the date and time. Returns 1 if there are none.
list_files() {
    mapfile -t files < <(find "$1" -maxdepth 1 -type f -name "$2" -printf '%f\n' 2>/dev/null | sort -r | head -12)
    if [ ${#files[@]} -eq 0 ]; then
        echo "No $2 files in $1."
        return 1
    fi
    local i
    for i in "${!files[@]}"; do
        printf '  %2d  %s\n' $((i + 1)) "${files[i]}"
    done
}

# Asks for one of the files from list_files ($1 = the default number, $2 = the question) and prints its full path
# (in directory $3). Returns 1 for a number not in the list.
choose_file() {
    local choice
    read -rp "$2 [$1] " choice
    choice=${choice:-$1}
    if ! [[ $choice =~ ^[0-9]+$ ]] || [ "$choice" -lt 1 ] || [ "$choice" -gt ${#files[@]} ]; then
        echo "No file $choice in the list." >&2
        return 1
    fi
    echo "$3/${files[choice - 1]}"
}

# Diffs snapshot $1 (older) against $2 (newer) and saves the Markdown beside the newer one, named after both.
diff_snapshots() {
    local out
    out="${2%.csv}.vs-$(basename "$1" | cut -c1-15).diff.md"
    if tsx_ops diff "$1" "$2" | tee "$out"; then
        echo
        echo "Saved: $out"
    else
        rm -f "$out"
        return 1
    fi
}

compare_snapshots() {
    list_files "$snapshots" '*.csv' || return 1
    if [ ${#files[@]} -lt 2 ]; then
        echo "Need two snapshots to compare."
        return 1
    fi
    local older newer
    older=$(choose_file 2 "Older snapshot (before):" "$snapshots") || return 1
    newer=$(choose_file 1 "Newer snapshot (after):" "$snapshots") || return 1
    if [ "$older" = "$newer" ]; then
        echo "That is the same snapshot twice."
        return 1
    fi
    echo
    diff_snapshots "$older" "$newer"
}

# Takes a snapshot ($1 = processed or raw, $2 = label); its summary goes to stderr and into the variable
# "snapshot_summary", its file path into "snapshot_file". Returns 1 if the snapshot fails.
take_snapshot() {
    local log
    log=$(mktemp)
    snapshot_file=$(tsx_ops snapshot --source "$1" --label "$2" 2>"$log" | tail -1)
    local status=$?
    cat "$log" >&2
    snapshot_summary=$(grep -o 'Wrote .*' "$log" | tail -1)
    rm -f "$log"
    [ "$status" -eq 0 ] && [ -f "$snapshot_file" ]
}

# Runbook 5 step 7 and 7.4 after a rebuild: waits for the Aggregator's queue, counts the core's rejections, takes
# a processed and a raw snapshot, compares them, and diffs against an earlier snapshot (default: the newest one
# before these two). $1 (optional) = when the rebuild was queued, for the rejection count (docker logs --since);
# without it, the whole log since tsx-aggregator started. Ends with a summary to paste.
check_rebuild() {
    local since=${1:-} rejected label processed raw identical baseline="" diff_file="" default="" i
    echo "== waiting for the Aggregator's queue"
    if ! tsx_ops events --wait; then
        echo "The queue hasn't drained. Look at menu 12, then run this again (20)."
        return 1
    fi

    echo
    if ! docker container inspect tsx-aggregator >/dev/null 2>&1; then
        rejected="not counted (no tsx-aggregator container)"
    elif [ -n "$since" ]; then
        rejected="$(docker logs --since "$since" tsx-aggregator 2>&1 | grep -c 'the scoring core rejected') (since $since)"
    else
        rejected="$(docker logs tsx-aggregator 2>&1 | grep -c 'the scoring core rejected') (since tsx-aggregator started)"
    fi
    echo "Rejected by the scoring core: $rejected"

    echo
    read -rp "Label for the two snapshots [rebuild]: " label
    label=${label:-rebuild}
    take_snapshot processed "$label" || { echo "The processed snapshot failed."; return 1; }
    processed=$snapshot_file
    local processed_summary=$snapshot_summary
    take_snapshot raw "$label-raw" || { echo "The raw snapshot failed."; return 1; }
    raw=$snapshot_file
    local raw_summary=$snapshot_summary
    if cmp -s "$processed" "$raw"; then identical="IDENTICAL"; else identical="DIFFERENT (rerun 21 on the two for the rows)"; fi
    echo "processed = raw: $identical"

    echo
    echo "Baseline to diff against (Enter: the newest before these two):"
    list_files "$snapshots" '*.csv' || return 1
    # Not one of the pair: taken in the same second, "-raw" sorts before ".csv"
    for i in "${!files[@]}"; do
        if [[ ${files[i]} < $(basename "$processed") ]] && [ "${files[i]}" != "$(basename "$raw")" ]; then
            default=$((i + 1))
            break
        fi
    done
    if [ -n "$default" ] && baseline=$(choose_file "$default" "Baseline:" "$snapshots"); then
        echo
        diff_snapshots "$baseline" "$processed" && diff_file="${processed%.csv}.vs-$(basename "$baseline" | cut -c1-15).diff.md"
    else
        echo "No baseline: no diff."
    fi

    echo
    echo "== rebuild check (paste from here)"
    echo "Rejected by the scoring core: $rejected"
    echo "processed: $(basename "$processed"): $processed_summary"
    echo "raw:       $(basename "$raw"): $raw_summary"
    echo "processed = raw: $identical"
    if [ -n "$diff_file" ]; then
        echo "Against $(basename "$baseline"): $(grep -m1 'changed score' "$diff_file")"
        grep -E '^- \*\*(14\+|15\+|16/16)\*\*' "$diff_file"
    fi
}

# psql in the database container: $1 = database, $2 = SQL; unaligned, tuples only.
db_query() {
    docker exec tsx-postgres psql -U postgres -d "$1" -Atc "$2"
}

# One line of counts for database $1, to set a restored copy beside live. fx_rates is counted on its own: a dump
# from before the shared scoring core has no scoring_shared schema.
db_counts() {
    local fx
    fx=$(db_query "$1" "select count(*) from scoring_shared.fx_rates" 2>/dev/null) || fx="none"
    printf '%s, fx_rates %s\n' "$(db_query "$1" "select 'instruments ' || (select count(*) from instruments where obsoleted_date is null)
        || ', processed reports ' || (select count(*) from processed_instrument_reports where obsoleted_date is null)
        || ', raw reports ' || (select count(*) from instrument_reports where is_current)")" "$fx"
}

# Runbook 5 step 3 and runbook 4: restores a backup (menu 15's) into a scratch database, sets its counts and
# processed snapshot beside live's, then drops it, also after Ctrl+C or a failed restore. Live is "postgres",
# the database menu 15 backs up.
check_restore() {
    local live=postgres copy=restore_check dump work status=0
    list_files "$backups" 'tsx-*.dump' || return 1
    dump=$(choose_file 1 "Backup to check:" "$backups") || return 1
    if [ "$(db_query postgres "select 1 from pg_database where datname = '$copy'")" = 1 ]; then
        confirm "A database $copy is left from an earlier check. Drop it and go on?" || return 1
        db_query postgres "drop database $copy with (force)" >/dev/null || return 1
    fi
    db_query postgres "create database $copy" >/dev/null || return 1

    echo "== restoring $(basename "$dump") into $copy"
    if docker exec -i tsx-postgres pg_restore -U postgres -d "$copy" --no-owner <"$dump"; then
        echo "Restored."
    else
        status=1
        echo "pg_restore reported errors (above); the counts below show what got in."
    fi
    echo
    echo "live: $(db_counts "$live")"
    echo "copy: $(db_counts "$copy")"

    # Both snapshots go to a scratch folder, not snapshots/, so they never become a rebuild check's baseline
    work=$(mktemp -d)
    echo
    if tsx_ops snapshot --source processed --database "$copy" --out "$work/copy.csv" >/dev/null 2>"$work/copy.log" \
        && tsx_ops snapshot --source processed --database "$live" --out "$work/live.csv" >/dev/null 2>"$work/live.log"; then
        echo "live snapshot: $(grep -o 'Wrote .*' "$work/live.log")"
        echo "copy snapshot: $(grep -o 'Wrote .*' "$work/copy.log")"
        echo "rows different from live: $(diff <(sort "$work/live.csv") <(sort "$work/copy.csv") | grep -c '^<')" \
            "(0 = the same; live moves about 15 companies an hour)"
    else
        status=1
        cat "$work/copy.log" "$work/live.log" 2>/dev/null | grep -v '^   at ' | head -8
        echo "A snapshot failed (above)."
    fi

    db_query postgres "drop database if exists $copy with (force)" >/dev/null && echo "Dropped $copy."
    [ "$status" -eq 0 ] && echo "Rollback point: $dump"
    return "$status"
}

# The top-score alert's switch as the running tsx-aggregator has it (from RUN_TOP_SCORE_ALERT_SERVICE in local.env).
alert_state() {
    local value
    value=$(docker exec tsx-aggregator printenv HostedServices__RunTopScoreAlertService 2>/dev/null) || {
        echo "top-score alert: unknown (tsx-aggregator is not running)"
        return
    }
    if [ "${value,,}" = "false" ]; then  # .NET reads the flag ignoring case
        echo "top-score alert: OFF (RUN_TOP_SCORE_ALERT_SERVICE=false in docker-scripts/local.env; remove the line, then 5)"
    else
        echo "top-score alert: on"
    fi
}

address() {
    ip -4 -o addr show scope global 2>/dev/null | awk '{print $4}' | cut -d/ -f1 | grep -v '^172\.' | head -1
}

while :; do
    cat <<EOF

= TSX STACK ==============================================================
   site: http://localhost:5080   phone/wifi: http://$(address || echo '?'):5080

  Look
   1  Status (containers, memory)
   2  Follow a log (Ctrl+C to stop)
   3  Errors in the last 24 hours
   4  Quote fetches in the last 24 hours

  Control
   5  Start everything
   6  Stop the app (database keeps running)
   7  Restart tsx-aggregator
   8  Update to the latest code (git pull, rebuild, restart)

  Scraper and data (tsx-ops)
   9  Service status (running / paused)
  10  Pause scraping
  11  Resume scraping
  12  Event queue
  13  Take a score snapshot
  14  Rebuild all processed reports (dry run first, then the check of 20)
  20  Check a rebuild (wait, rejections, snapshots, diff)
  21  Compare two snapshots (saved as .diff.md)

  Maintenance
  15  Back up the database
  16  Start-up check (after a reboot)
  22  Check a backup restores (into a scratch database, then dropped)

  Priority companies (scraped next; the read-only site cannot change them)
  17  Show the priority queue
  18  Set the priority queue
  19  Clear the priority queue

   q  Quit
EOF
    read -rp "Choice: " choice
    echo
    case "$choice" in
        1) bash "$stack" status; echo; alert_state; pause_for_enter ;;
        2) svc=$(choose_service); bash "$stack" logs "$svc" ;;
        3) recent_lines ' (ERR|FTL)\]' 24h || echo "No errors."; pause_for_enter ;;
        4) recent_lines 'new quotes|old quotes|Not time to fetch' 24h || echo "Nothing in the last 24 hours."; pause_for_enter ;;
        5) bash "$stack" up; pause_for_enter ;;
        6) confirm "Stop tsx-aggregator, tsx-webapi and tsx-web?" && bash "$stack" down; pause_for_enter ;;
        7) docker restart tsx-aggregator && sleep 10 && docker ps --filter name=tsx-aggregator --format '{{.Names}} {{.Status}}'; pause_for_enter ;;
        8) confirm "Pull the latest code, rebuild (several minutes) and restart?" && bash "$stack" update; pause_for_enter ;;
        9) tsx_ops service status; pause_for_enter ;;
        10) tsx_ops service pause RawCollector --execute; pause_for_enter ;;
        11) tsx_ops service resume RawCollector --execute; pause_for_enter ;;
        12) tsx_ops events; pause_for_enter ;;
        13) read -rp "Label (e.g. before-change): " label
            tsx_ops snapshot --source processed --label "${label:-manual}"; pause_for_enter ;;
        14) tsx_ops requeue --all
            echo
            if confirm "Queue them all for a rebuild? Back up first (15) if unsure."; then
                since=$(date -u +%Y-%m-%dT%H:%M:%SZ)
                tsx_ops requeue --all --execute && echo && check_rebuild "$since"
            fi
            pause_for_enter ;;
        15) mkdir -p "$backups"
            f="$backups/tsx-$(date +%Y%m%d-%H%M).dump"
            docker exec tsx-postgres pg_dump -U postgres -Fc postgres > "$f" && ls -la "$f"
            echo "Copy it off this laptop now and then (e.g. to OneDrive under /mnt/c/Users/...)."
            pause_for_enter ;;
        16) bash "$repo/deploy/wsl/check-startup.sh" tsx-web 5080; pause_for_enter ;;
        17) tsx_ops priority show; pause_for_enter ;;
        18) read -rp "Company symbols, comma-separated (e.g. RY,TD): " symbols
            if [ -n "${symbols// /}" ]; then
                tsx_ops priority set "$symbols"
                echo
                confirm "Replace the queue with these?" && tsx_ops priority set "$symbols" --execute
            fi
            pause_for_enter ;;
        19) confirm "Empty the priority queue?" && tsx_ops priority clear --execute; pause_for_enter ;;
        20) check_rebuild; pause_for_enter ;;
        21) compare_snapshots; pause_for_enter ;;
        22) check_restore; pause_for_enter ;;
        q|Q) exit 0 ;;
        *) echo "Unknown choice: $choice" ;;
    esac
done
