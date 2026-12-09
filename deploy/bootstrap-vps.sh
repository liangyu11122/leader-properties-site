#!/usr/bin/env bash
# One-time setup of a fresh Ubuntu/Debian server for the Leader Properties website. UNTESTED until a real server exists.
# Safe to run again: every step checks first and nothing that exists is overwritten (the .env file is never replaced).
#
#   sudo bash bootstrap-vps.sh "ssh-ed25519 AAAA... deploy-key-public-part"
#
# The argument is the PUBLIC half of the key pair whose private half you save in GitHub as DEPLOY_SSH_KEY.
set -euo pipefail

DEPLOY_USER="${DEPLOY_USER:-deploy}"
APP_DIR="${APP_DIR:-/opt/leader-properties-site}"
PUBKEY="${1:-}"

if [ "$(id -u)" -ne 0 ]; then echo "Run this with sudo (as root)." >&2; exit 1; fi
if ! command -v apt-get >/dev/null; then echo "This script supports Ubuntu/Debian only." >&2; exit 1; fi

echo "==> Docker"
if ! command -v docker >/dev/null; then
  apt-get update -y
  apt-get install -y ca-certificates curl
  curl -fsSL https://get.docker.com | sh
fi
systemctl enable --now docker
docker compose version >/dev/null || { echo "docker compose plugin is missing" >&2; exit 1; }

echo "==> Deploy user '$DEPLOY_USER'"
if ! id "$DEPLOY_USER" >/dev/null 2>&1; then
  adduser --disabled-password --gecos "" "$DEPLOY_USER"
fi
usermod -aG docker "$DEPLOY_USER"
install -d -m 700 -o "$DEPLOY_USER" -g "$DEPLOY_USER" "/home/$DEPLOY_USER/.ssh"
if [ -n "$PUBKEY" ]; then
  auth="/home/$DEPLOY_USER/.ssh/authorized_keys"
  touch "$auth"
  grep -qxF "$PUBKEY" "$auth" || echo "$PUBKEY" >> "$auth"
  chown "$DEPLOY_USER:$DEPLOY_USER" "$auth"
  chmod 600 "$auth"
else
  echo "   (no public key given: add it later to /home/$DEPLOY_USER/.ssh/authorized_keys)"
fi

echo "==> Folder $APP_DIR"
install -d -m 755 -o "$DEPLOY_USER" -g "$DEPLOY_USER" "$APP_DIR"

echo "==> .env template"
if [ ! -f "$APP_DIR/.env" ]; then
  cat > "$APP_DIR/.env" <<'EOF'
# Settings and passwords for the website. Only this file on the server holds them. Never commit or share it.
# Values that contain a dollar sign MUST be wrapped in single quotes.
# After editing, apply with:  cd /opt/leader-properties-site && docker compose up -d

SITE_DOMAIN=www.example.com.au
AllowedHosts=www.example.com.au

# Staff login. Make the hash with: docker compose run --rm --no-deps app hash-password 'your long passphrase'
Admin__Username=admin
Admin__PasswordHash=

Feed__Source=Sftp
Feed__Sftp__Host=ftp.cluster151.hosting.ovh.net
Feed__Sftp__Port=22
Feed__Sftp__Username=
Feed__Sftp__RemotePath=www/In
Feed__Sftp__Password=

Mail__Mode=Smtp
Mail__FromAddress=noreply@example.com.au
Mail__FromName=Leader Properties Website
Mail__DefaultTo=reception@example.com.au
Mail__PublicSiteUrl=https://www.example.com.au
Mail__Smtp__Host=
Mail__Smtp__Port=587
Mail__Smtp__Security=StartTls
Mail__Smtp__Username=
Mail__Smtp__Password=
Mail__RedirectAllTo=

Nearby__TileUrl=https://tiles.example.com/{z}/{x}/{y}.png
Nearby__TileAttribution=&copy; OpenStreetMap contributors
Applications__TurnstileSecret=
Production__FailOnUnsafeDefaults=false
EOF
  chown "$DEPLOY_USER:$DEPLOY_USER" "$APP_DIR/.env"
  chmod 600 "$APP_DIR/.env"
  echo "   created $APP_DIR/.env : fill it in before the first deploy"
else
  echo "   $APP_DIR/.env already exists: left untouched"
fi

echo "==> Firewall (22, 80, 443 only)"
if ! command -v ufw >/dev/null; then apt-get install -y ufw; fi
ufw allow 22/tcp >/dev/null
ufw allow 80/tcp >/dev/null
ufw allow 443/tcp >/dev/null
ufw allow 443/udp >/dev/null
ufw --force enable >/dev/null
ufw status | sed 's/^/   /'

echo
echo "Done. Next: edit $APP_DIR/.env, point the domain's DNS at this server, then run the Deploy workflow in GitHub."
