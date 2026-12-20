#!/usr/bin/env bash
set -euo pipefail

sha=${1:?missing commit}
digest=${2:?missing archive digest}
attempt=${3:?missing workflow attempt}
[[ "$sha" =~ ^[a-f0-9]{40}$ && "$digest" =~ ^[a-f0-9]{64}$ && "$attempt" =~ ^[0-9]+\.[0-9]+$ ]]
base=/opt/makh-trading-dev
envfile=/etc/makh-trading-dev/runtime.env
migration_env=/etc/makh-trading-dev/migration.env
release="$base/releases/$sha"
archive="$base/releases/makh-trading-dev-$sha.tar.gz.$attempt"
active="$base/actions-current"
[[ "$(stat -c '%a:%u' "$envfile")" == 600:0 ]]
[[ -f "$migration_env" && ! -L "$migration_env" && "$(stat -c '%a:%u' "$migration_env")" == 600:0 ]]
exec 9>"$base/.actions-deploy.lock"
flock -n 9
printf '%s  %s\n' "$digest" "$archive" | sha256sum --check --status
if [[ ! -e "$release" ]]; then
  staging=$(mktemp -d "$base/releases/.incoming.XXXXXX")
  chmod 0755 "$staging"
  tar --no-same-owner -xzf "$archive" -C "$staging"
  [[ "$(<"$staging/COMMIT")" == "$sha" ]]
  mv -T -- "$staging" "$release"
fi
[[ "$(<"$release/COMMIT")" == "$sha" ]]
[[ -r "$release/api/MAKH.Api.dll" && -r "$release/worker/MAKH.Worker.dll" &&
   -r "$release/migrations/MAKH.Migrations.dll" &&
   -r "$release/angular/web-public/server/server.mjs" &&
   -r "$release/angular/trading-portal/browser/index.html" ]]

units=(makh-trading-dev-actions-api makh-trading-dev-actions-worker
       makh-trading-dev-actions-web makh-trading-dev-actions-portal)
stop_services() {
  local unit
  for unit in "${units[@]}"; do
    if systemctl is-active --quiet "$unit"; then systemctl stop "$unit" || return 1; fi
  done
}
start_services() {
  local dir=$1
  local dotnet="$base/dotnet/dotnet"
  local common=(--collect -p DynamicUser=yes)
  systemd-run "${common[@]}" --unit="${units[0]}" -p EnvironmentFile="$envfile" \
    -p StateDirectory=makh-trading-dev-keys -p StateDirectoryMode=0700 \
    --setenv=DataProtection__KeyRingPath=/var/lib/makh-trading-dev-keys \
    -p WorkingDirectory="$dir/api" "$dotnet" "$dir/api/MAKH.Api.dll" \
    --urls=http://127.0.0.1:18561 --Platform:EntryLocked=true \
    --Platform:AccountMode=synthetic --Identity:Enabled=false --Realtime:OutboxDispatcher:Enabled=false \
    --LocalIdentity:RegistrationEnabled=false || return 1
  systemd-run "${common[@]}" --unit="${units[1]}" -p PrivateNetwork=yes \
    -p WorkingDirectory="$dir/worker" "$dotnet" "$dir/worker/MAKH.Worker.dll" \
    --Platform:EntryLocked=true --Platform:AccountMode=synthetic \
    --Evidence:OutboxDispatcher:Enabled=false --Evidence:SocialRetentionCleanup:Enabled=false || return 1
  systemd-run "${common[@]}" --unit="${units[2]}" -p WorkingDirectory="$dir/angular/web-public" \
    --setenv=HOST=127.0.0.1 --setenv=PORT=18562 /usr/bin/node "$dir/angular/web-public/server/server.mjs" || return 1
  systemd-run "${common[@]}" --unit="${units[3]}" /usr/bin/python3 -m http.server 18563 \
    --bind 127.0.0.1 --directory "$dir/angular/trading-portal/browser" || return 1
}
smoke() {
  local url unit
  for url in http://127.0.0.1:18561/health http://127.0.0.1:18562/ http://127.0.0.1:18563/; do
    curl -fsS --retry 4 --retry-connrefused --retry-delay 1 --max-time 4 -o /dev/null "$url" || return 1
  done
  for unit in "${units[@]}"; do systemctl is-active --quiet "$unit" || return 1; done
}

previous=$(readlink "$active" || true)
if [[ -n "$previous" ]]; then
  [[ "$previous" =~ ^/opt/makh-trading-dev/releases/[a-f0-9]{40}$ && -d "$previous" ]]
fi
# Apply forward migrations only. Keep the existing services up if this fails.
# The protected file must point at the dedicated Trading database; never print it.
if [[ "$(grep -c '^MAKH_POSTGRES_MIGRATION_CONNECTION=' "$migration_env")" != 1 ]] ||
   ! grep -Eq '^MAKH_POSTGRES_MIGRATION_CONNECTION="Host=127\.0\.0\.1;Port=5432;Database=makh_trading_dev;Username=makh_trading_dev_migrator;Password=[^";]+"$' "$migration_env"; then
  echo 'Migration configuration does not match the expected Trading dev database.' >&2
  exit 2
fi
echo 'Checking for pending Trading dev database migrations.'
if ! systemd-run --wait --collect --quiet -p Type=oneshot -p DynamicUser=yes \
  -p TimeoutStartSec=180 -p "EnvironmentFile=$migration_env" \
  -p "WorkingDirectory=$release/migrations" "$base/dotnet/dotnet" "$release/migrations/MAKH.Migrations.dll"; then
  echo 'Trading database migration failed; existing services were not stopped.' >&2
  exit 1
fi
echo 'Trading dev database migrations are current.'
stop_services
if ! start_services "$release" || ! smoke; then
  stop_services
  if [[ -n "$previous" ]]; then start_services "$previous" && smoke || echo 'Previous release restart failed' >&2; fi
  exit 1
fi
ln -s -- "$release" "$base/.actions-current.$attempt"
mv -Tf -- "$base/.actions-current.$attempt" "$active"
rm -f -- "$archive"
printf 'Trading dev %s is running on loopback.\n' "$sha"
