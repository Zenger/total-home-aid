#!/usr/bin/env bash
# One-time setup of a fresh Debian server for TotalHomeAid staging. Run as root:
#   ssh root@<server> 'bash -s' < backend/deploy/provision.sh
# Safe to run again.
set -euo pipefail

APP_DIR=/opt/totalhomeaid
REPO=https://github.com/Zenger/total-home-aid.git
DEPLOY_USER=deploy

export DEBIAN_FRONTEND=noninteractive
apt-get update -qq
apt-get upgrade -y -qq
apt-get install -y -qq ca-certificates curl git ufw unattended-upgrades

# ---- Swap: 1 GB of RAM isn't enough to build the .NET image ----
if ! swapon --show | grep -q /swapfile; then
  fallocate -l 2G /swapfile && chmod 600 /swapfile && mkswap /swapfile >/dev/null && swapon /swapfile
  grep -q /swapfile /etc/fstab || echo '/swapfile none swap sw 0 0' >> /etc/fstab
  echo 'vm.swappiness=10' > /etc/sysctl.d/99-swappiness.conf && sysctl -q -p /etc/sysctl.d/99-swappiness.conf
fi

# ---- Docker Engine + Compose ----
if ! command -v docker >/dev/null; then
  install -m 0755 -d /etc/apt/keyrings
  curl -fsSL https://download.docker.com/linux/debian/gpg -o /etc/apt/keyrings/docker.asc
  chmod a+r /etc/apt/keyrings/docker.asc
  . /etc/os-release
  echo "deb [arch=$(dpkg --print-architecture) signed-by=/etc/apt/keyrings/docker.asc] https://download.docker.com/linux/debian ${VERSION_CODENAME} stable" \
    > /etc/apt/sources.list.d/docker.list
  apt-get update -qq
  apt-get install -y -qq docker-ce docker-ce-cli containerd.io docker-buildx-plugin docker-compose-plugin
fi
cat > /etc/docker/daemon.json <<'JSON'
{ "log-driver": "local", "log-opts": { "max-size": "20m", "max-file": "5" } }
JSON
systemctl restart docker

# ---- Deploy user (SSH keys copied from root) ----
id "$DEPLOY_USER" >/dev/null 2>&1 || adduser --disabled-password --gecos "" "$DEPLOY_USER" >/dev/null
usermod -aG docker "$DEPLOY_USER"
install -d -m 700 -o "$DEPLOY_USER" -g "$DEPLOY_USER" /home/$DEPLOY_USER/.ssh
install -m 600 -o "$DEPLOY_USER" -g "$DEPLOY_USER" /root/.ssh/authorized_keys /home/$DEPLOY_USER/.ssh/authorized_keys

# ---- SSH: keys only (root keeps key login; the DigitalOcean console relies on it) ----
cat > /etc/ssh/sshd_config.d/10-hardening.conf <<'CONF'
PasswordAuthentication no
KbdInteractiveAuthentication no
PermitRootLogin prohibit-password
CONF
sshd -t && systemctl reload ssh

# ---- Firewall: SSH, HTTP, HTTPS (HTTP/3) only ----
# Note: ports published by Docker bypass ufw, so the staging compose file publishes only 80/443.
ufw --force reset >/dev/null
ufw default deny incoming >/dev/null
ufw default allow outgoing >/dev/null
ufw allow OpenSSH >/dev/null
ufw allow 80/tcp >/dev/null
ufw allow 443/tcp >/dev/null
ufw allow 443/udp >/dev/null
ufw --force enable >/dev/null

# ---- Automatic security updates ----
echo 'APT::Periodic::Update-Package-Lists "1";
APT::Periodic::Unattended-Upgrade "1";' > /etc/apt/apt.conf.d/20auto-upgrades

# ---- App checkout ----
install -d -o "$DEPLOY_USER" -g "$DEPLOY_USER" "$APP_DIR"
if [ ! -d "$APP_DIR/.git" ]; then
  sudo -u "$DEPLOY_USER" git clone -q "$REPO" "$APP_DIR"
fi

# ---- .env with freshly generated secrets (only created once) ----
ENV_FILE="$APP_DIR/backend/.env"
if [ ! -f "$ENV_FILE" ]; then
  sudo -u "$DEPLOY_USER" cp "$APP_DIR/backend/.env.staging.example" "$ENV_FILE"
  sed -i \
    -e "s|^POSTGRES_PASSWORD=.*|POSTGRES_PASSWORD=$(openssl rand -hex 24)|" \
    -e "s|^JWT_SIGNING_KEY=.*|JWT_SIGNING_KEY=$(openssl rand -base64 48 | tr -d '\n')|" \
    -e "s|^S3_ACCESS_KEY=.*|S3_ACCESS_KEY=$(openssl rand -hex 10)|" \
    -e "s|^S3_SECRET_KEY=.*|S3_SECRET_KEY=$(openssl rand -hex 24)|" \
    "$ENV_FILE"
  chmod 600 "$ENV_FILE"
fi

# ---- Nightly database backup at 03:30 ----
install -d -m 700 -o "$DEPLOY_USER" -g "$DEPLOY_USER" /var/backups/totalhomeaid
echo "30 3 * * * $DEPLOY_USER $APP_DIR/backend/deploy/backup.sh >> /var/log/totalhomeaid-backup.log 2>&1" > /etc/cron.d/totalhomeaid-backup
touch /var/log/totalhomeaid-backup.log && chown "$DEPLOY_USER" /var/log/totalhomeaid-backup.log

echo "Provisioned. Next: edit $ENV_FILE if needed, then run deploy.sh as $DEPLOY_USER."
