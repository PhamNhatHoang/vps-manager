#!/usr/bin/env bash
# Chuẩn bị máy chủ cho vps-bot. Chạy bằng root, trong thư mục deploy/. Chạy lại nhiều lần vẫn an toàn.
# Lần đầu truyền token của bot qua stdin:  ./setup-server.sh < token
set -euo pipefail
cd "$(dirname "$0")"
[ "$(id -u)" = 0 ] || { echo "Cần chạy bằng root" >&2; exit 1; }
ROOT=/opt/vps-bot

id vpsbot >/dev/null 2>&1 || useradd --system --home-dir /var/lib/apps/vpsbot --shell /usr/sbin/nologin vpsbot
install -d -o vpsbot -g vpsbot -m 755 "$ROOT" "$ROOT/releases"
install -d -o vpsbot -g vpsbot -m 750 "$ROOT/shared"

if [ ! -f "$ROOT/shared/.env" ]; then
  IFS= read -r token || true
  [ -n "${token:-}" ] || { echo "Thiếu token bot trên stdin" >&2; exit 1; }
  ( umask 077; printf 'BOT_TOKEN=%s\nLINK_SECRET=%s\n' "$token" "$(openssl rand -hex 32)" > "$ROOT/shared/.env" )
  chown vpsbot:vpsbot "$ROOT/shared/.env"
  echo "Đã tạo $ROOT/shared/.env"
fi

install -m 644 vps-bot.service /etc/systemd/system/vps-bot.service
install -m 644 app.conf /etc/apps/vps-bot.conf
install -m 644 backup.conf /etc/vps-backup/projects.d/vps-bot.conf
systemctl daemon-reload

install -m 644 nginx.conf /etc/nginx/sites-available/vps-bot
ln -sfn /etc/nginx/sites-available/vps-bot /etc/nginx/sites-enabled/vps-bot
if nginx -t; then
  systemctl reload nginx
else
  rm -f /etc/nginx/sites-enabled/vps-bot
  echo "Cấu hình nginx lỗi nên đã gỡ site vps-bot ra, các site khác không ảnh hưởng" >&2
  exit 1
fi
