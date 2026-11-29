#!/usr/bin/env bash
#
# Remote side of the VS 2026 one-click deployment for YXS-NES-Blazor.
#
# Runs as root on the Linux server. The data/ directory is never copied: it is
# moved (same-filesystem rename) into the new version and moved back on
# rollback. Server-local appsettings.Production.json and helper scripts are
# preserved so a deployment does not silently drop server-only settings.
#
# Usage:
#   remote-deploy.sh preflight APP_DIR SERVICE HEALTH_URL DEPLOY_ROOT KEEP TIMEOUT [ARCHIVE_NAME]
#   remote-deploy.sh deploy    APP_DIR SERVICE HEALTH_URL DEPLOY_ROOT KEEP TIMEOUT ARCHIVE_NAME BACKUP_DATA
#   remote-deploy.sh rollback  APP_DIR SERVICE HEALTH_URL DEPLOY_ROOT KEEP TIMEOUT

set -euo pipefail

log() { printf '[remote] %s\n' "$*"; }

die() {
  local msg="$*"
  printf '[remote] ERROR: %s\n' "$msg" >&2
  if [ "${TXN:-0}" = "0" ] && [ -n "${STAGE:-}" ] && [ -d "$STAGE" ]; then
    rm -rf -- "$STAGE" 2>/dev/null || true
  fi
  if [ "${TXN:-0}" = "1" ] && [ "${ROLLING_BACK:-0}" = "0" ]; then
    ROLLING_BACK=1
    do_rollback
  fi
  exit 1
}

MODE="${1:-}"
APP_DIR_RAW="${2:-}"
SERVICE="${3:-}"
HEALTH_URL="${4:-}"
DEPLOY_ROOT="${5:-}"
KEEP="${6:-3}"
HEALTH_TIMEOUT="${7:-90}"
ARCHIVE_NAME="${8:-}"
BACKUP_DATA="${9:-0}"

[ -n "$MODE" ] || die "mode is required"
case "$MODE" in
  preflight|deploy|rollback) ;;
  *) die "unknown mode: $MODE" ;;
esac
[ -n "$APP_DIR_RAW" ] || die "APP_DIR is required"
[ -n "$SERVICE" ] || die "SERVICE is required"
[ -n "$HEALTH_URL" ] || die "HEALTH_URL is required"
[[ "$KEEP" =~ ^[1-9][0-9]*$ ]] || die "KEEP must be a positive integer"
[[ "$HEALTH_TIMEOUT" =~ ^[1-9][0-9]*$ ]] || die "TIMEOUT must be a positive integer"

APP_DIR="$(readlink -f -- "$APP_DIR_RAW" 2>/dev/null || true)"
[ -n "$APP_DIR" ] && [ -d "$APP_DIR" ] || die "APP_DIR not found: $APP_DIR_RAW"
PARENT_DIR="$(dirname -- "$APP_DIR")"
[ -n "$DEPLOY_ROOT" ] || DEPLOY_ROOT="$PARENT_DIR/.yxs-nes-deploy"
DEPLOY_ROOT="${DEPLOY_ROOT%/}"
[ -n "$DEPLOY_ROOT" ] || die "DEPLOY_ROOT is required"

SERVICE_USER="$(systemctl show -p User --value "$SERVICE" 2>/dev/null || true)"
[ -n "$SERVICE_USER" ] || SERVICE_USER="root"
SERVICE_GROUP="$(systemctl show -p Group --value "$SERVICE" 2>/dev/null || true)"
[ -n "$SERVICE_GROUP" ] || SERVICE_GROUP="$(id -gn "$SERVICE_USER" 2>/dev/null || printf '%s' "$SERVICE_USER")"
WORKDIR="$(systemctl show -p WorkingDirectory --value "$SERVICE" 2>/dev/null || true)"
MAIN_PID="$(systemctl show -p MainPID --value "$SERVICE" 2>/dev/null || true)"
RESTART="$(systemctl show -p Restart --value "$SERVICE" 2>/dev/null || true)"
ACTIVE="$(systemctl is-active "$SERVICE" 2>/dev/null || true)"
ASSET_URL="${HEALTH_URL%/}/_framework/blazor.web.js"

ARCHIVE=""
if [ -n "$ARCHIVE_NAME" ]; then
  case "$ARCHIVE_NAME" in
    /*) ARCHIVE="$ARCHIVE_NAME" ;;
    *)  ARCHIVE="$HOME/$ARCHIVE_NAME" ;;
  esac
fi

TXN=0
ROLLING_BACK=0
STAGE=""
OLD=""
FAILED=""

check_root() {
  [ "$(id -u)" -eq 0 ] || die "this deployment script must run as root on the server"
}

check_tools() {
  local c
  for c in tar curl systemctl flock sort awk sed chown readlink stat df id dirname date seq sleep head grep mv cp rm mkdir chmod; do
    command -v "$c" >/dev/null 2>&1 || die "missing required command on server: $c"
  done
}

check_service() {
  systemctl cat "$SERVICE" >/dev/null 2>&1 || die "systemd service not found: $SERVICE"
  if [ -n "$WORKDIR" ]; then
    local wd
    wd="$(readlink -f -- "$WORKDIR" 2>/dev/null || printf '%s' "$WORKDIR")"
    [ "$wd" = "$APP_DIR" ] || die "service WorkingDirectory is '$wd', expected '$APP_DIR'"
  else
    die "service $SERVICE has no WorkingDirectory; refusing to swap an unknown directory"
  fi
  systemctl show "$SERVICE" -p Restart >/dev/null 2>&1 || die "cannot read service properties; run as root"
}

check_dirs() {
  [ -w "$PARENT_DIR" ] || die "parent directory is not writable: $PARENT_DIR"
  [ -w "$APP_DIR" ] || die "APP_DIR is not writable: $APP_DIR"
  if [ -e "$APP_DIR/data" ] && [ ! -d "$APP_DIR/data" ]; then
    log "WARN: $APP_DIR/data exists but is not a directory"
  fi
  if [ ! -d "$APP_DIR/data" ]; then
    log "WARN: data directory not found: $APP_DIR/data (the app will create it)"
  fi
  local root_parent
  root_parent="$(dirname -- "$DEPLOY_ROOT")"
  if [ -d "$DEPLOY_ROOT" ]; then
    [ -w "$DEPLOY_ROOT" ] || die "DEPLOY_ROOT is not writable: $DEPLOY_ROOT"
  else
    [ -w "$root_parent" ] || die "DEPLOY_ROOT parent is not writable: $root_parent"
  fi
}

check_disk() {
  local avail need=204800
  avail="$(df -Pk "$PARENT_DIR" | awk 'NR==2 {print $4}')"
  if [ -n "$ARCHIVE" ] && [ -f "$ARCHIVE" ]; then
    local sz
    sz="$(stat -c %s "$ARCHIVE" 2>/dev/null || printf '0')"
    need=$(( need + (sz / 1024) * 3 ))
  fi
  if [ -n "$avail" ] && [ "$avail" -lt "$need" ]; then
    die "not enough disk space: ${avail}KB available, ${need}KB required"
  fi
}

check_health_baseline() {
  local code
  code="$(curl -fsS --max-time 5 -o /dev/null -w '%{http_code}' "$HEALTH_URL" 2>/dev/null || true)"
  [ -n "$code" ] || code="000"
  if [ "$code" != "000" ] && [ "$code" -ge 200 ] && [ "$code" -lt 400 ]; then
    log "current health: HTTP $code"
  else
    log "WARN: current health check returned $code (service may be down or still starting)"
  fi
}

validate_archive() {
  [ -n "$ARCHIVE" ] || die "archive name is required for deploy"
  [ -f "$ARCHIVE" ] || die "archive not found: $ARCHIVE"
  tar -tzf "$ARCHIVE" >/dev/null 2>&1 || die "archive is not a valid .tar.gz: $ARCHIVE"
  local list
  list="$(tar -tzf "$ARCHIVE" | sed 's|^\./||')"
  printf '%s\n' "$list" | grep -qx 'YXS-NES-Blazor.Web.dll' || die "archive is missing YXS-NES-Blazor.Web.dll"
  printf '%s\n' "$list" | grep -q '^wwwroot/' || die "archive is missing wwwroot/"
  if printf '%s\n' "$list" | grep -qE '^data(/|$)'; then
    die "archive must not contain data/"
  fi
}

wait_healthy() {
  local deadline=$((SECONDS + HEALTH_TIMEOUT))
  while [ "$SECONDS" -lt "$deadline" ]; do
    local code
    code="$(curl -fsS --max-time 5 -o /dev/null -w '%{http_code}' "$HEALTH_URL" 2>/dev/null || true)"
    if [ -n "$code" ] && [ "$code" != "000" ] && [ "$code" -ge 200 ] && [ "$code" -lt 400 ]; then
      if curl -fsS --max-time 5 -o /dev/null "$ASSET_URL" 2>/dev/null; then
        return 0
      fi
    fi
    sleep 1
  done
  return 1
}

write_history() {
  local result="$1"
  mkdir -p -- "$DEPLOY_ROOT" 2>/dev/null || true
  printf '%s\t%s\t%s\t%s\n' "$(date -u +%Y-%m-%dT%H:%M:%SZ)" "$result" "$SERVICE" "$APP_DIR" >> "$DEPLOY_ROOT/deploy-history.log" 2>/dev/null || true
}

prune_old() {
  shopt -s nullglob
  local dirs=( "$APP_DIR".old-* )
  shopt -u nullglob
  [ "${#dirs[@]}" -gt "$KEEP" ] || return 0
  local i=0 d
  while IFS= read -r d; do
    i=$((i + 1))
    if [ "$i" -gt "$KEEP" ]; then
      rm -rf -- "$d"
      log "pruned old version: $d"
    fi
  done < <(printf '%s\n' "${dirs[@]}" | sort -r)
}

preserve_server_files() {
  local f
  for f in appsettings.Production.json start.sh stop.sh clear.sh; do
    if [ -f "$APP_DIR/$f" ]; then
      cp -a -- "$APP_DIR/$f" "$STAGE/$f"
      log "preserved server-local file: $f"
    fi
  done
}

do_rollback() {
  set +e
  TXN=0
  log "rolling back to the previous version"
  systemctl stop "$SERVICE" >/dev/null 2>&1
  if [ -n "${OLD:-}" ] && [ -d "$OLD" ]; then
    if [ -e "$APP_DIR/data" ]; then
      if ! mv -- "$APP_DIR/data" "$OLD/data"; then
        log "ERROR: cannot move data/ back; refusing to swap versions"
        systemctl start "$SERVICE" >/dev/null 2>&1
        write_history "rollback-data-move-failed"
        set -e
        return 1
      fi
      log "moved data back to the previous version"
    elif [ -n "${STAGE:-}" ] && [ -e "$STAGE/data" ]; then
      if ! mv -- "$STAGE/data" "$OLD/data"; then
        log "ERROR: cannot move data/ back from staging; refusing to swap versions"
        systemctl start "$SERVICE" >/dev/null 2>&1
        write_history "rollback-data-move-failed"
        set -e
        return 1
      fi
      log "moved data back from staging"
    fi
    if [ -d "$APP_DIR" ]; then
      local failed_dir="${FAILED:-${APP_DIR}.failed-$(date -u +%Y%m%dT%H%M%SZ)}"
      if mv -- "$APP_DIR" "$failed_dir"; then
        log "kept failed version: $failed_dir"
      else
        log "ERROR: cannot move the failed version aside; restoring data into APP_DIR"
        if [ -e "$OLD/data" ] && [ ! -e "$APP_DIR/data" ]; then
          mv -- "$OLD/data" "$APP_DIR/data" && log "moved data/ back into APP_DIR"
        fi
      fi
    fi
    if [ -d "$APP_DIR" ]; then
      log "ERROR: APP_DIR still exists; refusing to overwrite it"
    else
      mv -- "$OLD" "$APP_DIR" && log "restored the previous version"
    fi
    [ -n "${STAGE:-}" ] && rm -rf -- "$STAGE"
  else
    if [ -n "${STAGE:-}" ] && [ -d "$STAGE" ]; then
      if [ -e "$STAGE/data" ] && [ ! -e "$APP_DIR/data" ]; then
        mv -- "$STAGE/data" "$APP_DIR/data" && log "moved data back from staging"
      fi
      rm -rf -- "$STAGE"
    fi
    log "swap was not completed; starting the existing version"
  fi
  systemctl reset-failed "$SERVICE" >/dev/null 2>&1
  systemctl start "$SERVICE" >/dev/null 2>&1
  if wait_healthy; then
    log "rollback health check passed"
  else
    log "rollback started, but the health check is still failing"
    systemctl status --no-pager -l "$SERVICE" 2>&1 | head -n 30 || true
    journalctl -u "$SERVICE" -n 50 --no-pager 2>&1 || true
  fi
  write_history "rolled-back"
  set -e
}

do_preflight() {
  check_root
  check_tools
  check_service
  check_dirs
  check_disk
  if [ -n "$ARCHIVE" ]; then
    validate_archive
  fi
  log "APP_DIR=$APP_DIR"
  log "SERVICE=$SERVICE"
  log "SERVICE_USER=$SERVICE_USER"
  log "SERVICE_GROUP=$SERVICE_GROUP"
  log "WORKDIR=${WORKDIR:-<unset>}"
  log "ACTIVE=${ACTIVE:-unknown}"
  log "RESTART=${RESTART:-unknown}"
  log "MAIN_PID=${MAIN_PID:-0}"
  log "DEPLOY_ROOT=$DEPLOY_ROOT"
  log "KEEP=$KEEP"
  log "TIMEOUT=${HEALTH_TIMEOUT}s"
  log "ARCHIVE=${ARCHIVE:-<none>}"
  log "ASSET_URL=$ASSET_URL"
  check_health_baseline
  log "preflight OK"
}

do_deploy() {
  check_root
  check_tools
  check_service
  check_dirs
  check_disk
  validate_archive

  mkdir -p -- "$DEPLOY_ROOT" || die "cannot create $DEPLOY_ROOT"
  exec 9>"$DEPLOY_ROOT/deploy.lock" || die "cannot open deploy lock"
  flock -n 9 || die "another deployment is already running"

  local stamp
  stamp="$(date -u +%Y%m%dT%H%M%SZ)-$$"
  STAGE="${APP_DIR}.stage-$stamp"
  OLD="${APP_DIR}.old-$stamp"
  FAILED="${APP_DIR}.failed-$stamp"

  log "extracting the new version into $STAGE"
  mkdir -p -- "$STAGE" || die "cannot create staging directory"
  tar -xzf "$ARCHIVE" -C "$STAGE" || die "failed to extract $ARCHIVE"
  [ -f "$STAGE/YXS-NES-Blazor.Web.dll" ] || die "staging directory is missing YXS-NES-Blazor.Web.dll"
  [ -d "$STAGE/wwwroot" ] || die "staging directory is missing wwwroot/"

  preserve_server_files
  chown -R -- "${SERVICE_USER}:${SERVICE_GROUP}" "$STAGE" || die "failed to chown staging directory"

  log "stopping $SERVICE"
  TXN=1
  systemctl stop "$SERVICE" || die "failed to stop $SERVICE"
  local i
  for i in $(seq 1 30); do
    if ! systemctl is-active --quiet "$SERVICE"; then
      break
    fi
    sleep 1
  done
  if systemctl is-active --quiet "$SERVICE"; then
    die "service did not stop within 30s"
  fi

  if [ "$BACKUP_DATA" = "1" ] && [ -d "$APP_DIR/data" ]; then
    log "backing up data/ (this can take a while)"
    mkdir -p -- "$DEPLOY_ROOT/data-backups"
    chmod 700 "$DEPLOY_ROOT/data-backups" 2>/dev/null || true
    ( umask 077; tar -C "$APP_DIR" -czf "$DEPLOY_ROOT/data-backups/data-$stamp.tar.gz" data ) || die "data backup failed"
  fi

  log "swapping the application directory (data/ is moved, not copied)"
  if [ -e "$APP_DIR/data" ]; then
    mv -- "$APP_DIR/data" "$STAGE/data" || die "failed to move data into staging"
  fi
  mv -- "$APP_DIR" "$OLD" || die "failed to move the current version"
  mv -- "$STAGE" "$APP_DIR" || die "failed to move the new version into place"

  log "starting $SERVICE"
  systemctl reset-failed "$SERVICE" >/dev/null 2>&1 || true
  systemctl start "$SERVICE" || die "failed to start $SERVICE"

  if wait_healthy; then
    TXN=0
    log "deployment healthy; the new version is live"
    set +e
    prune_old
    write_history "success"
    rm -f -- "$ARCHIVE" 2>/dev/null
    log "done"
    exit 0
  fi

  die "health check failed after deploy"
}

do_rollback_mode() {
  check_root
  check_tools
  check_service
  check_dirs

  shopt -s nullglob
  local dirs=( "$APP_DIR".old-* )
  shopt -u nullglob
  [ "${#dirs[@]}" -gt 0 ] || die "no previous version found ($APP_DIR.old-*)"
  OLD="$(printf '%s\n' "${dirs[@]}" | sort -r | head -n 1)"
  [ -d "$OLD" ] || die "previous version not found: $OLD"
  FAILED="${APP_DIR}.failed-$(date -u +%Y%m%dT%H%M%SZ)-$$"

  mkdir -p -- "$DEPLOY_ROOT" || die "cannot create $DEPLOY_ROOT"
  exec 9>"$DEPLOY_ROOT/deploy.lock" || die "cannot open deploy lock"
  flock -n 9 || die "another deployment is already running"

  log "rolling back to $OLD"
  systemctl stop "$SERVICE" || die "failed to stop $SERVICE"
  if [ -e "$APP_DIR/data" ]; then
    if ! mv -- "$APP_DIR/data" "$OLD/data"; then
      log "ERROR: cannot move data/ to the previous version; starting the current version"
      systemctl start "$SERVICE" >/dev/null 2>&1
      die "failed to move data to the previous version"
    fi
  fi
  if ! mv -- "$APP_DIR" "$FAILED"; then
    log "ERROR: cannot move the current version aside; restoring data/ and starting it"
    if [ -e "$OLD/data" ] && [ ! -e "$APP_DIR/data" ]; then
      mv -- "$OLD/data" "$APP_DIR/data" || true
    fi
    systemctl start "$SERVICE" >/dev/null 2>&1
    die "failed to move the current version aside"
  fi
  mv -- "$OLD" "$APP_DIR" || die "failed to restore the previous version"

  systemctl reset-failed "$SERVICE" >/dev/null 2>&1 || true
  systemctl start "$SERVICE" || die "failed to start $SERVICE after rollback"
  if wait_healthy; then
    log "rollback healthy"
    set +e
    write_history "rollback-success"
    log "the previous version is live; failed version kept at $FAILED"
    exit 0
  fi
  die "rollback started but the health check failed"
}

on_error() {
  local rc="${1:-$?}"
  log "unexpected failure or signal (rc=$rc)"
  if [ "${TXN:-0}" = "1" ] && [ "${ROLLING_BACK:-0}" = "0" ]; then
    ROLLING_BACK=1
    do_rollback
  fi
  exit "$rc"
}

trap on_error ERR
trap 'on_error 130' INT
trap 'on_error 143' TERM

case "$MODE" in
  preflight) do_preflight ;;
  deploy) do_deploy ;;
  rollback) do_rollback_mode ;;
esac
