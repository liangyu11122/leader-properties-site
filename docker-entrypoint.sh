#!/bin/sh
# Container entrypoint. A freshly mounted volume (Fly.io, a new Docker bind mount) is owned by root, but the site runs as the unprivileged
# "app" user. Started as root, this script fixes the ownership of /data and then drops to that user before starting the site.
# Started as a normal user (for example `docker run --user ...`), it just starts the site.
# Extra arguments go to the site: `docker-entrypoint.sh import-school-data`, `docker-entrypoint.sh hash-password "<password>"`.
set -eu

uid="${APP_UID:-1654}"
data="${Storage__DataPath:-/data}"

if [ "$(id -u)" = "0" ]; then
  mkdir -p "$data"
  # Only entries that are not already the app user's are touched, so a restart with a big image folder is quick. This also repairs files
  # created as root by `fly ssh console` (which logs in as root).
  find "$data" -xdev ! -uid "$uid" -exec chown "$uid:$uid" {} +
  export HOME=/home/app
  exec setpriv --reuid="$uid" --regid="$uid" --clear-groups dotnet PropertySite.Api.dll "$@"
fi

exec dotnet PropertySite.Api.dll "$@"
