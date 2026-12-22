# Executed via the selected SSH client. Only an explicit reply releases the write phase.
monitor_setup() {
    export LC_ALL=C
    has() { command -v "$1" >/dev/null 2>&1; }
    python_ok() { python3 -c 'import sys;sys.exit(sys.version_info < (3,8))' >/dev/null 2>&1; }
    geo_ok() { python3 -c 'import geoip2.database' >/dev/null 2>&1; }
    local admin=0 apt=0 py=0 geo=0 db=0 vpn=0 fw=0 pg=0 answer month
    local -a elevate=() packages=() geo_packages=()
    if (( EUID == 0 )); then admin=1
    elif sudo -n true </dev/null 2>/dev/null; then admin=1; elevate=(sudo -n); fi
    if has apt-get && grep -Eq '^ID="?(ubuntu|debian)"?$' /etc/os-release; then apt=1; fi
    if python_ok; then py=1; else packages+=(python3); fi
    if geo_ok; then geo=1; else geo_packages+=(python3-geoip2); fi
    if [[ -f /usr/share/GeoIP/GeoLite2-City.mmdb || -f /usr/share/GeoIP/dbip-city-lite.mmdb || -f /usr/share/GeoIP/GeoLite2-Country.mmdb ]]; then db=1; fi
    has ss || packages+=(iproute2)
    has ps || packages+=(procps)
    if has psql; then pg=1
    elif compgen -G '/var/run/postgresql/.s.PGSQL.[0-9]*' >/dev/null; then packages+=(postgresql-client); fi
    if (( !db )); then
        has curl || geo_packages+=(curl)
        [[ -s /etc/ssl/certs/ca-certificates.crt ]] || geo_packages+=(ca-certificates)
        has gzip || geo_packages+=(gzip)
    fi
    if (( admin )) && "${elevate[@]}" env LC_ALL=C ufw status </dev/null 2>/dev/null | grep -q '^Status: active'; then fw=1; fi
    if ss -Hlun 'sport = :1194' 2>/dev/null | grep -q .; then vpn=1; fi
    local peer src addr port web=0 tls=0 extra=0 docker=0 canvpn=0 canfw=0
    read -r peer src addr port <<< "$SSH_CONNECTION"
    if [[ ! $port =~ ^[0-9]{1,5}$ ]]; then port=0; fi
    detect_ports() {
        local proto state rx tx bind rest num
        web=0; tls=0; extra=0
        local sockets
        sockets=$(ss -Hlnut) || { extra=1; return; }
        while read -r proto state rx tx bind rest; do
            [[ -n $proto ]] || continue
            case "$bind" in 127.*:*|'[::1]:'*|'[fe80:'*) continue;; esac
            num=${bind##*:}
            case "$proto/$num" in
                tcp/"$port") ;;
                tcp/80) web=1;;
                tcp/443) tls=1;;
                udp/68|udp/546) ;;
                *) extra=1;;
            esac
        done <<< "$sockets"
    }
    if (( admin && apt && port )) && [[ -d /run/systemd/system ]] && has systemd-run; then
        if has docker; then docker=1; fi
        if [[ -z $peer || -z $src ]]; then return 13; fi
        if has ss; then detect_ports; else extra=1; fi
        if (( !fw && !extra )) && ! systemctl is-active --quiet firewalld nftables; then
            if ! "${elevate[@]}" test -x /usr/sbin/ufw ||
               { "${elevate[@]}" env LC_ALL=C ufw status | grep -qx "Status: inactive" &&
                 ! "${elevate[@]}" ufw show added | grep -q "^ufw "; }; then canfw=1; fi
        fi
        if [[ -c /dev/net/tun && $addr =~ ^[0-9.]+$ ]] && has ss && (( !vpn )) &&
           ! "${elevate[@]}" test -e /opt/drako-vpn &&
           ! systemctl is-active --quiet firewalld &&
           { (( docker )) || { ! has containerd && ! has podman; }; }; then canvpn=1; fi
    fi
    if [[ ! $addr =~ ^[0-9.]+$ ]]; then addr=0; fi
    local cansample=0 sampling=0
    if [[ -d /run/systemd/system ]] && has systemctl;then
        cansample=1
        if systemctl is-active --quiet drako-minute.timer;then sampling=1;fi
    fi
    monitor_nginx(){
        "${elevate[@]}" /usr/bin/python3 -I - "$1" <<'NGINXSETUP'
@NGINX_SETUP@
NGINXSETUP
    }
    local ng=0 wantng rc
    if (( admin && apt && py )) && [[ -x /usr/sbin/nginx && -d /run/systemd/system ]];then
        ng=$(monitor_nginx probe 2>/dev/null) || ng=0
        [[ $ng =~ ^[12]$ ]] || ng=0
    fi
    echo "DM44 $admin$apt$py$geo$db$pg$fw$vpn$canvpn$canfw$web$tls$docker$cansample$sampling$ng $addr $port ${packages[*]}" >&3
    local wantvpn wantfw wantgeo wantminute wantng mdb mrole mport token
    IFS=' ' read -r -t 300 answer wantvpn wantfw wantgeo wantminute wantng mdb mrole mport token || return 13
    [[ $answer == APPLY && $admin$apt == 11 && $wantvpn$wantfw$wantgeo$wantminute$wantng =~ ^[01]{5}$ && $token =~ ^[a-f0-9]{32}$ ]] || return 13
    (( ( !wantng || ng == 1 ) && wantminute <= cansample && wantvpn <= canvpn && wantfw <= canfw )) || return 13
    if (( wantvpn && !docker )); then packages+=(docker.io); fi
    if (( wantvpn )) && [[ ! $addr =~ ^[0-9]+\.[0-9]+\.[0-9]+\.[0-9]+$ ]]; then return 22; fi
    if (( wantfw )) && ! "${elevate[@]}" test -x /usr/sbin/ufw; then packages+=(ufw); fi
    if (( wantgeo )); then packages+=("${geo_packages[@]}"); fi
    exec 4<&0
    exec </dev/null 2>/dev/null
    if (( ${#packages[@]} )); then
        "${elevate[@]}" apt-get -o Acquire::Retries=0 update || return 10
        "${elevate[@]}" env DEBIAN_FRONTEND=noninteractive NEEDRESTART_MODE=l apt-get -y --no-remove --no-install-recommends install "${packages[@]}" || return 10
    fi
    python_ok || return 11
    if (( wantgeo )); then
    geo_ok || return 12
    if (( !db )); then
        tmp=$(mktemp -d) || return 12
        trap 'rm -f -- "$tmp/db.gz" "$tmp/db"; rmdir -- "$tmp"' EXIT
        month=$(date -u +%Y-%m)
        curl -q -fsS --proto '=https' --max-time 120 --max-filesize 180000000 -o "$tmp/db.gz" "https://download.db-ip.com/free/dbip-city-lite-$month.mmdb.gz" || return 12
        (ulimit -f 512000; gzip -dc "$tmp/db.gz" >"$tmp/db") || return 12
        python3 -I -c 'import sys,geoip2.database as g
with g.Reader(sys.argv[1]) as r:
    if "City" not in r.metadata().database_type: sys.exit(1)' "$tmp/db" || return 12
        "${elevate[@]}" mkdir -p /usr/share/GeoIP || return 12
        "${elevate[@]}" python3 -I -c 'import os,sys,tempfile,shutil
dest="/usr/share/GeoIP/dbip-city-lite.mmdb"
with tempfile.NamedTemporaryFile(dir=os.path.dirname(dest)) as f:
    shutil.copyfileobj(sys.stdin.buffer,f)
    f.flush()
    os.fchmod(f.fileno(),0o644)
    os.link(f.name,dest)' <"$tmp/db" || return 12
    fi
    fi
    if (( wantng )); then
        monitor_nginx apply || { rc=$?; if (( rc==31 )); then return 31; fi;return 30; }
    fi
    if (( wantfw )); then
        local seen=$web$tls
        detect_ports
        [[ $web$tls == "$seen" && $extra == 0 ]] || return 20
        "${elevate[@]}" bash -se -- "$port" "$web" "$tls" "$wantvpn" "$token" <<'FIREWALL' || return 20
export LC_ALL=C
exec 8>/run/drako-ufw.lock
flock -n 8
[[ $(ufw status) == "Status: inactive" ]]
# Never activate dormant custom policy.
[[ -z $(ufw show added | grep '^ufw ') ]]
grep -q '^DEFAULT_INPUT_POLICY="DROP"' /etc/default/ufw
grep -q '^DEFAULT_OUTPUT_POLICY="ACCEPT"' /etc/default/ufw
unit="drako-fw-$5"
systemd-run --quiet --unit="$unit" --on-active=100s /usr/sbin/ufw --force disable
ufw allow "$1/tcp"
if [[ $2 == 1 ]]; then ufw allow 80/tcp; fi
if [[ $3 == 1 ]]; then ufw allow 443/tcp; fi
if [[ $4 == 1 ]]; then ufw allow 1194/udp; fi
ufw logging low
ufw --force enable
ufw status | grep -q '^Status: active'
systemctl is-active --quiet "$unit.timer"
FIREWALL
        echo "FIREWALL $token" >&3
        read -r -t 60 answer <&4 || return 21
        [[ $answer == VERIFIED ]] || return 21
    fi
    if (( wantvpn )); then
        "${elevate[@]}" bash -se -- "$addr" "pc-${token:0:20}" >&3 <<'GATEWAY' || return 22
exec 3>&1 >/dev/null
umask 077
exec 8>/run/drako-gateway.lock
flock -n 8
[[ ! -e /opt/drako-vpn && ! -L /opt/drako-vpn ]]
ip -o -4 addr show | grep -F " $1/" >/dev/null
[[ -z $(ss -Hlun 'sport = :1194') ]]
unset DOCKER_HOST DOCKER_CONTEXT
systemctl is-active --quiet docker || systemctl start docker
[[ $(docker context inspect --format '{{.Endpoints.docker.Host}}') == unix:///var/run/docker.sock ]]
! docker container inspect drako-vpn >/dev/null 2>&1 || exit 1
work=$(mktemp -d)
profile="/opt/drako-vpn/$2.ovpn"
trap 'rm -f -- "$work/vpn-server.sh" "$work/vpn-gateway.go" "$profile"; rmdir -- "$work"' EXIT
base64 -d >"$work/vpn-server.sh" <<'INSTALLER'
@INSTALLER@
INSTALLER
base64 -d >"$work/vpn-gateway.go" <<'SOURCE'
@SOURCE@
SOURCE
sh "$work/vpn-server.sh" "$1" "$2" </dev/null
timeout 45 bash -c 'exec 7< <(docker logs -f drako-vpn 2>&1); grep -m1 "Initialization Sequence Completed" <&7'
docker inspect -f '{{.State.Running}}' drako-vpn | grep -qx true
printf 'PROFILE ' >&3
base64 -w0 "$profile" >&3
printf '\n' >&3
GATEWAY
    fi
    if (( wantminute )); then
        "${elevate[@]}" bash -se -- "$mdb" "$mrole" "$mport" <<'MINUTESH' || return 27
@MINUTE_SETUP@
MINUTESH
    fi
    echo "DONE $token" >&3
}
( monitor_setup 3>&1 >/dev/null ); exit $?
