#!/usr/bin/env bash
set -u

PORT="${1:-21800}"
DOMAIN="${2:-}"
SERVICE="remotedesk-relay"
BIN="/usr/local/bin/remotedesk-relay"
UNIT="/etc/systemd/system/${SERVICE}.service"
SHARE="/usr/local/share/remotedesk-relay"
STATE="/var/lib/remotedesk-relay"
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

say() { printf '\033[1;36m[RemoteDesk]\033[0m %s\n' "$*"; }
warn() { printf '\033[1;33m[RemoteDesk]\033[0m %s\n' "$*"; }
fail() { printf '\033[1;31m[RemoteDesk] Lỗi:\033[0m %s\n' "$*" >&2; exit 1; }

[ "$(id -u)" -eq 0 ] || fail "Cần quyền root. Hãy chạy: sudo bash $0 $PORT${DOMAIN:+ $DOMAIN}"
case "$PORT" in
  ''|*[!0-9]*) fail "Cổng không hợp lệ: $PORT" ;;
esac
{ [ "$PORT" -ge 1 ] && [ "$PORT" -le 65535 ]; } || fail "Cổng không hợp lệ: $PORT (phải từ 1 đến 65535)"

valid_domain() {
  local LC_ALL=C
  local label='[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?'
  [ "${#1}" -le 253 ] && [[ "$1" =~ ^($label\.)+[a-z][a-z0-9-]{0,61}[a-z0-9]$ ]]
}

if [ -n "$DOMAIN" ]; then
  DOMAIN="$(printf '%s' "$DOMAIN" | tr 'A-Z' 'a-z')"
  DOMAIN="${DOMAIN#http://}"
  DOMAIN="${DOMAIN#https://}"
  DOMAIN="${DOMAIN%%/*}"
  DOMAIN="${DOMAIN%.}"
  valid_domain "$DOMAIN" || fail "Tên miền không hợp lệ: $DOMAIN (ví dụ: relay.example.com; tên miền có dấu thì nhập dạng xn--...)"
  case "$PORT" in
    80|443) fail "Cổng $PORT dành cho giao diện web. Hãy chọn cổng khác cho máy chủ trung gian, ví dụ: sudo bash $0 21800 $DOMAIN" ;;
  esac
  [ -f "$HERE/web/index.html" ] || fail "Không thấy file web/index.html cạnh script này. Hãy chép cả thư mục web lên cùng chỗ."
fi

case "$(uname -m)" in
  x86_64|amd64) ARCH="amd64" ;;
  aarch64|arm64) ARCH="arm64" ;;
  *) fail "Chưa có bản dựng sẵn cho kiến trúc $(uname -m). Hãy cài Go rồi build từ main.go." ;;
esac

SRC=""
for candidate in "$HERE/relay-linux-$ARCH" "$HERE/dist/relay-linux-$ARCH" "$HERE/relay/relay-linux-$ARCH"; do
  if [ -f "$candidate" ]; then
    SRC="$candidate"
    break
  fi
done
[ -n "$SRC" ] || fail "Không thấy file relay-linux-$ARCH cạnh script này."

install_tools() {
  local file certificates=""
  for file in /etc/ssl/certs/ca-certificates.crt /etc/pki/tls/certs/ca-bundle.crt /etc/ssl/ca-bundle.pem /etc/ssl/cert.pem; do
    if [ -s "$file" ]; then
      certificates=1
    fi
  done
  if [ -n "$certificates" ] && command -v curl >/dev/null 2>&1; then
    return
  fi
  say "Đang cài thêm curl và ca-certificates (cần để lấy và kiểm tra chứng chỉ HTTPS)"
  if command -v apt-get >/dev/null 2>&1; then
    apt-get update >/dev/null 2>&1
    DEBIAN_FRONTEND=noninteractive apt-get install -y curl ca-certificates >/dev/null 2>&1
  elif command -v dnf >/dev/null 2>&1; then
    dnf install -y curl ca-certificates >/dev/null 2>&1
  elif command -v yum >/dev/null 2>&1; then
    yum install -y curl ca-certificates >/dev/null 2>&1
  fi
  command -v curl >/dev/null 2>&1 || warn "Chưa cài được curl nên script không tự kiểm tra được trang web lúc cuối."
}

install_web() {
  mkdir -p "$SHARE" && chmod 0755 "$SHARE" || fail "Không tạo được thư mục $SHARE"
  rm -rf "$SHARE/web.new"
  cp -R "$HERE/web" "$SHARE/web.new" || fail "Không chép được giao diện web vào $SHARE"
  TOKEN="$(od -An -N12 -tx1 /dev/urandom | tr -d ' \n')"
  trap 'rm -f "$SHARE/web/$TOKEN.txt"' EXIT
  printf '%s' "$TOKEN" > "$SHARE/web.new/$TOKEN.txt"
  chown -R 0:0 "$SHARE/web.new"
  find "$SHARE/web.new" -type d -exec chmod 0755 {} +
  find "$SHARE/web.new" -type f -exec chmod 0644 {} +
  rm -rf "$SHARE/web"
  mv "$SHARE/web.new" "$SHARE/web" || fail "Không chép được giao diện web vào $SHARE/web"
}

port_busy() {
  local line
  OWNER=""
  if command -v ss >/dev/null 2>&1; then
    line="$(ss -ltnp "sport = :$1" 2>/dev/null | tail -n +2 | head -n 1)"
    [ -n "$line" ] || return 1
    case "$line" in
      *'users:(("'*)
        OWNER="${line#*users:((\"}"
        OWNER="${OWNER%%\"*}"
        ;;
    esac
    return 0
  fi
  (exec 3<>"/dev/tcp/127.0.0.1/$1") 2>/dev/null
}

say "Đang cài máy chủ trung gian RemoteDesk ($ARCH), cổng $PORT"
DROPPED=""
if [ -n "$DOMAIN" ]; then
  install_tools
  install_web
elif grep -q -- ' -web-' "$UNIT" 2>/dev/null; then
  DROPPED="$(sed -n 's#^Description=.* https://##p' "$UNIT" | head -n 1)"
  DROPPED="${DROPPED:-<tên-miền>}"
  warn "Lần cài trước có giao diện web cho điện thoại. Lần này không nhập tên miền nên giao diện web sẽ tắt."
fi
if command -v systemctl >/dev/null 2>&1 && systemctl is-active --quiet "$SERVICE"; then
  systemctl stop "$SERVICE"
fi
install -m 0755 "$SRC" "$BIN" || fail "Không chép được file vào $BIN"

WEB=""
BUSY=""
OWNERS=""
LOCAL=""
TITLE="RemoteDesk relay"
ARGS="-port $PORT"
if [ -n "$DOMAIN" ]; then
  WEB="direct"
  for number in 80 443; do
    if port_busy "$number"; then
      WEB="proxy"
      BUSY="${BUSY:+$BUSY, }$number${OWNER:+ ($OWNER)}"
      case " $OWNERS " in
        *" $OWNER "*) ;;
        *) OWNERS="${OWNERS:+$OWNERS }$OWNER" ;;
      esac
    fi
  done
  if [ "$WEB" = "proxy" ]; then
    LOCAL="$(sed -n 's/.* -web-listen 127\.0\.0\.1:\([0-9][0-9]*\).*/\1/p' "$UNIT" 2>/dev/null | head -n 1)"
    for number in $LOCAL 21880 21881 21882 21883 21884 21885 21886 21887 21888 21889; do
      if [ "$number" != "$PORT" ] && ! port_busy "$number"; then
        LOCAL="$number"
        break
      fi
      LOCAL=""
    done
    if [ -z "$LOCAL" ]; then
      [ ! -f "$UNIT" ] || systemctl start "$SERVICE" >/dev/null 2>&1
      fail "Không tìm được cổng trống từ 21880 đến 21889 cho giao diện web."
    fi
    ARGS="$ARGS -web-listen 127.0.0.1:$LOCAL -trust-proxy"
  else
    ARGS="$ARGS -web-domain $DOMAIN"
  fi
  TITLE="$TITLE, https://$DOMAIN"
fi

if ! command -v systemctl >/dev/null 2>&1; then
  warn "VPS này không dùng systemd nên không tự cài thành dịch vụ được. Đã chép máy chủ vào $BIN."
  warn "Hãy tự chạy: nohup $BIN $ARGS >/var/log/remotedesk-relay.log 2>&1 &"
  warn "Để tự chạy khi VPS khởi động, thêm vào crontab -e dòng: @reboot $BIN $ARGS"
  exit 1
fi

RUN_USER="$SERVICE"
if ! id -u "$RUN_USER" >/dev/null 2>&1; then
  NOLOGIN="/usr/sbin/nologin"
  [ -x "$NOLOGIN" ] || NOLOGIN="/sbin/nologin"
  [ -x "$NOLOGIN" ] || NOLOGIN="/bin/false"
  useradd --system --no-create-home --shell "$NOLOGIN" "$RUN_USER" >/dev/null 2>&1 || useradd -r -M -s "$NOLOGIN" "$RUN_USER" >/dev/null 2>&1
fi
id -u "$RUN_USER" >/dev/null 2>&1 || RUN_USER="nobody"

CAPS=""
if [ "$PORT" -lt 1024 ] || [ "$WEB" = "direct" ]; then
  CAPS="AmbientCapabilities=CAP_NET_BIND_SERVICE
CapabilityBoundingSet=CAP_NET_BIND_SERVICE"
fi
if [ "$WEB" = "direct" ]; then
  CAPS="$CAPS
StateDirectory=$SERVICE
StateDirectoryMode=0700"
  mkdir -p "$STATE" && chown -R "$RUN_USER" "$STATE" && chmod 0700 "$STATE" || warn "Không chuẩn bị được thư mục chứng chỉ $STATE"
fi

cat > "$UNIT" <<EOF
[Unit]
Description=$TITLE
After=network-online.target
Wants=network-online.target

[Service]
ExecStart=$BIN $ARGS
User=$RUN_USER
Restart=always
RestartSec=3
LimitNOFILE=65535
NoNewPrivileges=true
ProtectSystem=full
ProtectHome=true
PrivateTmp=true
$CAPS

[Install]
WantedBy=multi-user.target
EOF

open_port() {
  local PORT="$1"
  if command -v ufw >/dev/null 2>&1 && ufw status 2>/dev/null | grep -qi "status: active"; then
    if ufw allow "$PORT/tcp" >/dev/null 2>&1; then
      say "Đã mở cổng $PORT/tcp trong tường lửa ufw"
    else
      warn "Không mở được cổng trong ufw. Hãy chạy: ufw allow $PORT/tcp"
    fi
    return
  fi
  if command -v firewall-cmd >/dev/null 2>&1 && firewall-cmd --state >/dev/null 2>&1; then
    if firewall-cmd --permanent --add-port="$PORT/tcp" >/dev/null 2>&1 && firewall-cmd --reload >/dev/null 2>&1; then
      say "Đã mở cổng $PORT/tcp trong tường lửa firewalld"
    else
      warn "Không mở được cổng trong firewalld. Hãy chạy: firewall-cmd --permanent --add-port=$PORT/tcp && firewall-cmd --reload"
    fi
    return
  fi
  if command -v iptables >/dev/null 2>&1; then
    iptables -C INPUT -p tcp --dport "$PORT" -j ACCEPT >/dev/null 2>&1 || iptables -I INPUT -p tcp --dport "$PORT" -j ACCEPT >/dev/null 2>&1
    if command -v ip6tables >/dev/null 2>&1; then
      ip6tables -C INPUT -p tcp --dport "$PORT" -j ACCEPT >/dev/null 2>&1 || ip6tables -I INPUT -p tcp --dport "$PORT" -j ACCEPT >/dev/null 2>&1
    fi
    if command -v netfilter-persistent >/dev/null 2>&1; then
      netfilter-persistent save >/dev/null 2>&1
    elif [ -d /etc/iptables ]; then
      iptables-save > /etc/iptables/rules.v4 2>/dev/null
      command -v ip6tables-save >/dev/null 2>&1 && ip6tables-save > /etc/iptables/rules.v6 2>/dev/null
    elif [ -f /etc/sysconfig/iptables ] && command -v service >/dev/null 2>&1; then
      service iptables save >/dev/null 2>&1
    fi
    say "Đã cho phép cổng $PORT/tcp trong iptables"
  fi
}

relay_answers() {
  (
    exec 3<>"/dev/tcp/127.0.0.1/$PORT" || exit 1
    printf 'STAT\n' >&3
    IFS= read -r -t 3 reply <&3 || exit 1
    [ "${reply%$'\r'}" = "STAT" ]
  ) 2>/dev/null
}

relay_reached() {
  timeout 8 bash -c 'exec 3<>"/dev/tcp/$1/$2" && printf "STAT\n" >&3 && IFS= read -r -t 3 reply <&3 && [ "${reply:0:4}" = "STAT" ]' check "$DOMAIN" "$PORT" 2>/dev/null
}

site_answers() {
  local address="$1"
  case "$address" in
    *:*) address="[$address]" ;;
  esac
  set -- --resolve "$DOMAIN:443:$address" --connect-timeout 5
  [ "$(curl -s --max-time 10 "$@" "https://$DOMAIN/$TOKEN.txt" 2>/dev/null | head -c 100 | tr -d '\0')" = "$TOKEN" ] || return 1
  curl -s -i --http1.1 --max-time 4 "$@" -H 'Connection: Upgrade' -H 'Upgrade: websocket' -H 'Sec-WebSocket-Version: 13' \
    -H 'Sec-WebSocket-Key: UmVtb3RlRGVzay1jaGVjaw==' -H "Origin: https://$DOMAIN" "https://$DOMAIN/ws" 2>/dev/null | head -n 1 | grep -q ' 101'
}

try_addresses() {
  local address
  GOOD=""
  BAD=""
  for address in $FOUND; do
    if site_answers "$address"; then
      GOOD="${GOOD:+$GOOD }$address"
    else
      BAD="${BAD:+$BAD }$address"
    fi
  done
  [ -n "$GOOD" ]
}

web_trouble() {
  journalctl -u "$SERVICE" --since "@$STARTED" --no-pager -o cat 2>/dev/null | grep -F -e 'Chưa lấy được chứng chỉ' -e 'Lỗi: không mở được' | tail -n 1
}

record_kind() {
  case "$(hostname -I 2>/dev/null)" in
    *.*|'') echo "A" ;;
    *) echo "AAAA" ;;
  esac
}

explain_missing_name() {
  local own
  own="$(hostname -I 2>/dev/null)"
  own="${own% }"
  if [ "$KNOWN" -ne 0 ]; then
    warn "VPS này chưa tra được bản ghi DNS của $DOMAIN. Hãy kiểm tra mạng của VPS."
    return
  fi
  warn "Tên miền $DOMAIN chưa trỏ về đâu cả nên chưa mở được https://$DOMAIN."
  echo "  Ở trang quản lý tên miền, thêm bản ghi $(record_kind) cho $DOMAIN, giá trị là IP công cộng của VPS${own:+ (VPS này có IP: $own)}."
}

explain_nginx() {
  local six=""
  if ss -ltn "sport = :80" 2>/dev/null | grep -qF '[::]:80'; then
    six="
    listen [::]:80;"
  fi
  cat <<EOF

Với nginx, tạo file /etc/nginx/conf.d/remotedesk.conf có nội dung:

server {
    listen 80;$six
    server_name $DOMAIN;

    location / {
        proxy_pass http://127.0.0.1:$LOCAL;
        proxy_http_version 1.1;
        proxy_set_header Host \$http_host;
        proxy_set_header X-Forwarded-For \$remote_addr;
        proxy_set_header Upgrade \$http_upgrade;
        proxy_set_header Connection "upgrade";
        proxy_read_timeout 1h;
        proxy_send_timeout 1h;
    }
}

rồi chạy lần lượt (chưa có certbot thì cài trước gói certbot và python3-certbot-nginx):
  nginx -t && systemctl reload nginx
  certbot --nginx -d $DOMAIN
EOF
}

explain_apache() {
  local file="/etc/httpd/conf.d/remotedesk.conf" check="httpd -t && systemctl reload httpd"
  if [ "$1" = "apache2" ]; then
    file="/etc/apache2/sites-available/remotedesk.conf"
    check="a2enmod proxy proxy_http proxy_wstunnel && a2ensite remotedesk
  apache2ctl configtest && systemctl restart apache2"
  fi
  cat <<EOF

Với Apache, tạo file $file có nội dung:

<VirtualHost *:80>
    ServerName $DOMAIN
    ProxyPreserveHost On
    ProxyTimeout 3600
    ProxyPass /ws ws://127.0.0.1:$LOCAL/ws
    ProxyPass / http://127.0.0.1:$LOCAL/
</VirtualHost>

rồi chạy lần lượt (chưa có certbot thì cài trước gói certbot và python3-certbot-apache):
  $check
  certbot --apache -d $DOMAIN
EOF
}

explain_proxy() {
  local name stop=""
  for name in $OWNERS; do
    if systemctl cat "$name" >/dev/null 2>&1; then
      stop="${stop:+$stop }$name"
    fi
  done
  warn "Cổng $BUSY trên VPS này đã có chương trình khác dùng, nên RemoteDesk không tự mở HTTPS được."
  say "Nếu không cần chương trình đó, hãy tắt nó rồi chạy lại script này, RemoteDesk sẽ tự lo HTTPS."
  [ -z "$stop" ] || echo "  Lệnh tắt: systemctl disable --now $stop"
  say "Nếu vẫn cần: giao diện web đang chạy nội bộ ở http://127.0.0.1:$LOCAL, hãy để web server sẵn có chuyển tiếp $DOMAIN vào đó."
  [ -n "$FOUND" ] || explain_missing_name
  case " $OWNERS " in
    *" apache2 "*) explain_apache apache2 ;;
    *" httpd "*) explain_apache httpd ;;
    *) explain_nginx ;;
  esac
  cat <<EOF

Web server khác: chuyển tiếp mọi đường dẫn về http://127.0.0.1:$LOCAL, giữ nguyên Host, gửi X-Forwarded-For, bật WebSocket cho /ws.
(Caddy chỉ cần một dòng trong khối $DOMAIN: reverse_proxy 127.0.0.1:$LOCAL)
EOF
  if [ "$(getenforce 2>/dev/null)" = "Enforcing" ]; then
    echo "VPS này bật SELinux, cần chạy thêm: setsebool -P httpd_can_network_connect 1"
  fi
  echo "Làm xong, chạy lại script này để kiểm tra: sudo bash $0 $PORT $DOMAIN"
}

explain_site() {
  local own address mine="" other="" reason
  own="$(hostname -I 2>/dev/null)"
  own="${own% }"
  reason="$(web_trouble)"
  if [ -z "$FOUND" ]; then
    explain_missing_name
    if [ "$KNOWN" -ne 0 ]; then
      [ -z "$reason" ] || echo "  $reason"
    else
      echo "  Không cần cài lại: khoảng 2 phút sau khi thêm xong, máy chủ tự xin chứng chỉ."
    fi
    return
  fi
  for address in $FOUND; do
    case " $own " in
      *" $address "*) mine="${mine:+$mine, }$address" ;;
      *) other="${other:+$other, }$address" ;;
    esac
  done
  if [ -n "$mine" ]; then
    warn "Tên miền $DOMAIN đã trỏ về VPS này nhưng https://$DOMAIN chưa mở được."
  else
    warn "Tên miền $DOMAIN đang trỏ về $other, chưa thấy trỏ về VPS này (VPS có IP: $own)."
  fi
  [ -z "$reason" ] || echo "  $reason"
  if [ -n "$mine" ] && [ -n "$other" ]; then
    echo "  Tên miền còn trỏ cả về $other. Nếu đó không phải IP của VPS này, hãy xóa bản ghi A hoặc AAAA đó."
  elif [ -n "$other" ]; then
    echo "  Nếu đó không phải IP công cộng của VPS, sửa bản ghi $(record_kind) của $DOMAIN. Khoảng 2 phút sau, máy chủ tự xin chứng chỉ."
    echo "  Nếu dùng Cloudflare, để biểu tượng đám mây màu xám (DNS only)."
  fi
  echo "  Nếu IP đã đúng, mở TCP 80 và 443 ở tường lửa của nhà cung cấp VPS, rồi mở https://$DOMAIN trên điện thoại và đợi khoảng 1 phút."
  echo "  Muốn máy chủ xin lại chứng chỉ ngay: systemctl restart $SERVICE"
}

check_site() {
  local limit
  SITE=""
  GOOD=""
  BAD=""
  FOUND="$("$BIN" -lookup "$DOMAIN" 2>/dev/null)"
  KNOWN=$?
  command -v curl >/dev/null 2>&1 || return
  if try_addresses; then
    SITE="public"
    return
  fi
  [ "$WEB" = "direct" ] && [ -n "$FOUND" ] || return
  say "Đang xin chứng chỉ HTTPS cho $DOMAIN (tối đa khoảng 1 phút)"
  limit=$(( $(date +%s) + 60 ))
  while [ "$(date +%s)" -lt "$limit" ]; do
    if site_answers 127.0.0.1; then
      SITE="local"
      if try_addresses; then
        SITE="public"
      fi
      return
    fi
    [ -z "$(web_trouble)" ] || return
    sleep 3
  done
}

open_port "$PORT"
if [ "$WEB" = "direct" ]; then
  open_port 80
  open_port 443
fi
STARTED="$(date +%s)"
systemctl daemon-reload
systemctl enable "$SERVICE" >/dev/null 2>&1
systemctl restart "$SERVICE"

ok=0
for attempt in 1 2 3 4 5 6 7 8 9 10; do
  sleep 1
  if relay_answers; then
    ok=1
    break
  fi
done

if [ "$ok" -ne 1 ]; then
  journalctl -u "$SERVICE" -n 20 --no-pager 2>/dev/null
  fail "Máy chủ trung gian chưa trả lời trên cổng $PORT. Xem nhật ký ở trên."
fi

say "Xong! Máy chủ trung gian đang chạy trên cổng $PORT và tự khởi động lại cùng VPS."
say "Địa chỉ IP của VPS: $(hostname -I 2>/dev/null)"
if [ -n "$DOMAIN" ]; then
  check_site
  if [ -n "$SITE" ]; then
    say "Giao diện web đã chạy: https://$DOMAIN"
    if [ "$SITE" = "local" ]; then
      warn "VPS chưa tự mở được trang này qua địa chỉ công cộng. Hãy mở thử trên điện thoại."
      warn "Nếu điện thoại cũng không mở được, kiểm tra bản ghi $(record_kind) của $DOMAIN và mở TCP 80, 443 ở tường lửa của nhà cung cấp VPS."
    else
      [ -z "$BAD" ] || warn "Tên miền còn trỏ về $BAD nhưng địa chỉ đó chưa mở được trang. Nếu đó không phải IP của VPS này, hãy xóa bản ghi A hoặc AAAA đó, nếu không sẽ có điện thoại không vào được."
      if ! relay_reached; then
        warn "Trang web đã mở được nhưng máy Windows chưa nối được tới $DOMAIN:$PORT."
        warn "Nếu tên miền dùng Cloudflare, hãy để biểu tượng đám mây màu xám (DNS only). Nếu không, mở TCP $PORT ở tường lửa của nhà cung cấp VPS."
      fi
    fi
    echo
    echo "Trên iPhone: mở https://$DOMAIN bằng Safari, bấm nút Chia sẻ rồi chọn Thêm vào MH chính. Từ iOS 26: menu ••• cạnh thanh địa chỉ, Chia sẻ, Thêm vào Màn hình chính."
  elif [ "$WEB" = "proxy" ]; then
    explain_proxy
  elif ! command -v curl >/dev/null 2>&1 && [ -n "$FOUND" ]; then
    warn "Hãy tự mở https://$DOMAIN để kiểm tra giao diện web."
  else
    explain_site
  fi
  echo
  echo "Trong RemoteDesk: Cài đặt > Kết nối > Máy chủ trung gian = $DOMAIN:$PORT > Kiểm tra > Lưu cài đặt."
  if [ "$WEB" = "direct" ]; then
    echo "Nếu trang quản lý VPS có tường lửa riêng (Firewall, Security Group), mở cổng TCP $PORT, 80 và 443 ở đó."
  else
    echo "Nếu trang quản lý VPS có tường lửa riêng (Firewall, Security Group), mở cổng TCP $PORT ở đó."
  fi
  echo
  echo "Xem nhật ký:  journalctl -u $SERVICE -f"
  echo "Gỡ bỏ:       systemctl disable --now $SERVICE && rm -rf $UNIT $BIN $SHARE $STATE"
  exit 0
fi
echo
echo "Việc còn lại:"
echo "  1. Nếu trang quản lý VPS có tường lửa riêng (Firewall, Security Group), mở cổng TCP $PORT ở đó."
echo "  2. Ở trang quản lý tên miền, thêm bản ghi A: tên relay, giá trị là IP công cộng của VPS."
echo "     Nếu dùng Cloudflare, để biểu tượng đám mây màu xám (DNS only)."
echo "  3. Trong RemoteDesk: Cài đặt > Kết nối > Máy chủ trung gian = relay.<tên-miền-của-bạn>:$PORT > Kiểm tra > Lưu cài đặt."
echo
echo "Xem nhật ký:  journalctl -u $SERVICE -f"
echo "Gỡ bỏ:       systemctl disable --now $SERVICE && rm -f $UNIT $BIN"
if [ -n "$DROPPED" ]; then
  echo
  warn "Giao diện web cho điện thoại đã tắt. Muốn bật lại, chạy lại lệnh cài kèm tên miền: thêm $DROPPED vào cuối lệnh install-relay.sh, hoặc thêm -Domain $DROPPED khi dùng deploy-relay.ps1."
fi
